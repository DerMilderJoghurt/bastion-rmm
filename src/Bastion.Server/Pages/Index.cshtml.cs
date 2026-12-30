using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

/// <summary>
/// Geräteübersicht (ab 0.26.0 nach Vorlage): Schnellfilter, Spaltenfilter, Sortierung, Seiten und Aktionen für
/// markierte Geräte. Die Tabelle baut wwwroot/js/devices.js aus den Zeilen, die der Server als JSON mitgibt.
/// </summary>
public sealed partial class IndexModel(
    BastionDbContext db,
    AgentConnectionTracker tracker,
    IOptions<BastionOptions> options,
    OfflineSettings offline,
    RebootRules reboots,
    Geo.GeoData geo,
    InterfaceSettings interfaces,
    RustDesk.RustDeskService rustDesk,
    Chat.ChatService chats,
    CertificateProvider certificates,
    UserAccess userAccess,
    AuditLog audit,
    AgentActionService actions,
    AgentReleases releases,
    AgentUpdateOffers offers,
    AgentRestarts restarts,
    Uninstalls uninstalls,
    NetworkDevices.NetworkDeviceService networkDevices,
    Bastion.Server.Assignments.ScheduleZones zones,
    Vulnerabilities.VulnScans scans,
    Remote.RemoteRules remoteRules,
    Checks.AlarmBoard alarms,
    MaintenanceService maintenance,
    Bastion.Server.Patching.PatchGuard patches,
    IHubContext<AgentHub, IAgentHubClient> hub) : PageModel
{
    public const int MaxBulk = 500;

    public bool SelfSigned => certificates.IsSelfSigned;
    public string Thumbprint => certificates.Thumbprint;

    /// <summary>Eine Tabellenzeile, so wie devices.js sie bekommt.</summary>
    public sealed record DeviceRow(
        Guid Id, string Name, IReadOnlyList<string> Tags, string? Customer, Guid? CustomerId, string? Site, Guid? SiteId,
        string? User, string? Class, bool Online, bool Maintenance, bool Removing, string Os, string? Ip, string? PublicIp,
        string Agent, bool Outdated, int Problems, DateTimeOffset? Seen, int? Updates = null,
        string Platform = "", IReadOnlyList<string>? Acts = null, IReadOnlyDictionary<string, string>? X = null, DeviceState? State = null, NetworkDevices.NetworkDeviceLink? Net = null, int? SystemUpdates = null, NetworkDevices.DeviceIcon? Look = null, string? Computer = null, SessionView? Session = null, IReadOnlyDictionary<string, string>? TagFrom = null, Checks.CheckCounts? Checks = null, RemovalState? Removal = null);

    /// <summary>Aktionen im Rechtsklickmenü und das Recht dafür (pro Kunde geprüft).</summary>
    private static readonly (string Key, string Permission)[] RowActions =
    [
        ("remote", Permissions.RemoteView), ("rustdesk", Permissions.RustDeskConnect), ("files", Permissions.FilesView), ("shell", Permissions.RemoteShell), ("script", Permissions.LibraryRun), ("workflows", Permissions.WorkflowsView),
        ("events", Permissions.EventsView), ("registry", Permissions.RegistryView), ("autostart", Permissions.AutostartView), ("tasks", Permissions.AutostartViewTasks), ("speedtest", Permissions.DevicesSpeedTestView),
        ("checks", Permissions.ChecksEditRun), ("tunnel", Permissions.RemoteTunnel), ("ports", Permissions.VpnDevicePorts), ("vpn", Permissions.VpnDeviceTunnel), ("vpnnet", Permissions.VpnNetworkTunnel), ("scan", Permissions.VpnNetworkScan),
        ("restart", Permissions.DevicesPowerRestart), ("shutdown", Permissions.DevicesPowerShutdown), ("schedule", Permissions.DevicesPowerSchedule), ("wake", Permissions.DevicesPowerWake),
        ("maintenance", Permissions.DevicesMaintenanceSwitch), ("move", Permissions.DevicesEditSite), ("bitlocker", Permissions.Any.BitLockerView), ("bitlocker", Permissions.Any.BitLockerManage),
    ];

    /// <summary>Aktionen, die der Benutzer im Rechtsklickmenü für Geräte dieses Kunden sieht.</summary>
    internal static IReadOnlyList<string> ActsFor(EffectiveAccess access, Guid? customerId, AgentEntity agent, Remote.RemoteSource rule, bool rustDesk = false)
        => [.. RowActions.Where(x => access.Has(x.Permission, customerId) && (x.Key != "remote" || AgentFeatures.HasRemoteDesktop(agent)) && (x.Key != "bitlocker" || agent.OsPlatform == "windows") && (x.Key != "rustdesk" || rustDesk) && SmallAgents.Offers(agent, x.Key)).Select(x => x.Key).Distinct(), .. rule.Acts(Remote.RemoteFunctions.GroupOf(agent))];

    [TempData] public string? Message { get; set; }

    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<SiteOption> SiteOptions { get; private set; } = [];
    /// <summary>Standorte, auf die der Benutzer Geräte verschieben darf.</summary>
    public IReadOnlyList<SiteOption> EditSites { get; private set; } = [];

    /// <summary>Filter-Vorlagen des Benutzers (Profil).</summary>
    public IReadOnlyList<Recent.DeviceViews.View> Views { get; private set; } = [];
    /// <summary>Gewählte Spalten (Profil); null = Standard.</summary>
    public Recent.ColumnLayout Columns { get; private set; } = new(Columns: null);
    public bool CanSeeUnassigned { get; private set; }

    /// <summary>Rechte für die Aktionsleiste (mindestens bei einem Kunden).</summary>
    public IReadOnlyDictionary<string, bool> Can { get; private set; } = new Dictionary<string, bool>();

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView)) return Redirect(StartModel.Target(access));
        await LoadAsync(access, ct);
        if (userAccess.UserId is { } uid)
        {
            Views = await Recent.DeviceViews.LoadAsync(db, uid, ct);
            Columns = Recent.ColumnLayouts.Devices(await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => u.DeviceColumnsJson).FirstOrDefaultAsync(ct));
        }
        return Page();
    }

    /// <summary>Geräte hinter einer Cockpit-Kachel (ab 0.55.0).</summary>
    public async Task<IActionResult> OnGetTileAsync(string? key, string? extra, [FromServices] Dashboard.CockpitMetrics metrics, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (Dashboard.CockpitCatalog.Find(key) is not { } tile || !access.HasAny(Permissions.DevicesView) || !Dashboard.CockpitCatalog.Allowed(tile, access)) return NotFound();
        var values = await metrics.ComputeAsync(await metrics.DevicesAsync(access, ct), [tile.Key], access, ct);
        var value = values.GetValueOrDefault(tile.Key);
        if (!string.IsNullOrEmpty(extra)) return value?.Extras.FirstOrDefault(e => e.Key == extra) is { } more ? new JsonResult(new { title = more.Title, ids = more.Devices }) : new JsonResult(new { title = tile.Title, ids = Array.Empty<Guid>() });
        // Kacheln mit einem Anteil zeigen die Geräte, die nicht dazugehören.
        return new JsonResult(new { title = tile.Title + (value?.Text.EndsWith('%') == true ? " (nicht erfüllt)" : ""), ids = value?.Devices ?? [] });
    }

    /// <summary>Zeilen für das Nachladen alle 15 Sekunden.</summary>
    public async Task<IActionResult> OnGetRowsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView)) return Forbid();
        await LoadAsync(access, ct);
        return new JsonResult(Devices);
    }

    private async Task LoadAsync(EffectiveAccess access, CancellationToken ct)
    {
        CanSeeUnassigned = access.HasGlobal(Permissions.DevicesView);
        var allowed = access.CustomerIds(Permissions.DevicesView);
        var allSites = await SiteOption.LoadAsync(db, ct);
        SiteOptions = allSites.Where(s => allowed is null || allowed.Contains(s.CustomerId)).ToList();
        EditSites = allSites.Where(s => access.Has(Permissions.DevicesEditSite, s.CustomerId)).ToList();
        var sitesById = allSites.ToDictionary(s => s.SiteId);
        Can = new Dictionary<string, bool>
        {
            ["addnetwork"] = access.HasAny(Permissions.DevicesEditNetcreate),
            ["tags"] = access.HasAny(Permissions.DevicesEditTags),
            ["site"] = access.HasAny(Permissions.DevicesEditSite),
            ["field"] = access.HasAny(Permissions.DevicesEditFields),
            ["workflow"] = access.HasAny(Permissions.WorkflowsRun),
            ["script"] = access.HasAny(Permissions.LibraryRun),
            ["compare"] = access.HasAny(Permissions.DevicesViewCompare),
            ["remove"] = access.HasAny(Permissions.DevicesRemoveDevice) || access.HasAny(Permissions.AgentsUninstall),
            ["uninstall"] = access.HasAny(Permissions.AgentsUninstall),
            ["maintenance"] = access.HasAny(Permissions.DevicesMaintenanceSwitch),
            ["inventory"] = access.HasAny(Permissions.DevicesInventoryFull),
            ["restart"] = access.HasAny(Permissions.DevicesPowerRestart),
            ["shutdown"] = access.HasAny(Permissions.DevicesPowerShutdown),
            ["agentupdate"] = access.HasAny(Permissions.AgentsUpdateInstall),
            ["rustdesk"] = access.HasAny(Permissions.RustDeskManageInstall),
            ["message"] = access.HasAny(Permissions.DevicesMessageMany),
            ["scan"] = access.HasAny(Permissions.VulnerabilitiesManageScan),
            ["checks"] = access.HasAny(Permissions.ChecksView),
            ["unassign"] = access.HasGlobal(Permissions.DevicesEditSite),
        };

        var query = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var network = NetworkDevices.NetworkDeviceService.Filter(NetworkDevices.NetworkDeviceLink.WithDetails(db.NetworkDevices.AsNoTracking()), access);
        var agents = await query.WithoutInventory().ToListAsync(ct);
        var withoutAgent = await network.ToListAsync(ct);
        var extras = await ExtraColumns.LoadAsync(db, agents, ct, reboots, withoutAgent);
        CustomColumns = extras.Catalog;
        var now = DateTimeOffset.UtcNow;
        var cutoff = now - options.Value.OfflineAfter;
        var inherited = await Maintenance.SitesAsync(db, now, ct);
        var setup = await Commissioning.SitesAsync(db, ct);
        var usable = await rustDesk.UsableAsync(db, ct);
        var locks = await remoteRules.ResolveAsync(db, agents, ct);
        var networkLocks = await remoteRules.NetworkLocksAsync(db, withoutAgent, ct);
        var checks = Can["checks"] ? await alarms.CountsAsync(db, agents.Select(a => a.Id).ToHashSet(), network, ct) : [];
        Devices = agents
            .Select(a =>
            {
                var s = a.SiteId is { } sid ? sitesById.GetValueOrDefault(sid) : null;
                var online = tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff;
                var maintenance = Maintenance.Covers(a, inherited, now);
                var updates = UpdateCounts(patches.Open(a.Id, HealthStore.Parse(a.HealthJson)));
                var tags = extras.TagsOf(a.Id, a.Tags);
                return new DeviceRow(
                    a.Id, a.Hostname, tags.Tags, s?.CustomerName, s?.CustomerId, s?.SiteName, s?.SiteId,
                    DeviceSessions.Last(a), a.EffectiveDeviceType,
                    online, maintenance, a.RemovalRequestedUtc != null,
                    a.OsDescription, LanIp(a.NetworkJson), DeviceOverview.PublicIpOf(a) ?? a.LastRemoteIp, a.AgentVersion, releases.PendingFor(a.Id, a.AgentVersion, AgentPackageCatalog.RidOf(a)) is not null, ProblemCount(a.HealthJson) + (online && AgentUpdateStatus.BlockedFor(a.AgentUpdateJson, a.AgentVersion, now) is not null ? 1 : 0),
                    a.LastSeenUtc, updates.Total, a.OsPlatform,
                    ActsFor(access, s?.CustomerId, a, locks[a.Id], usable.Contains(a.Id)),
                    extras.Values(a, s?.CustomerId, online, geo.ProviderOf(DeviceOverview.PublicIpOf(a) ?? a.LastRemoteIp)?.Name),
                    DeviceState.For(a, online, maintenance || a.SiteId is { } at && setup.Contains(at), now, offline.Current), SystemUpdates: updates.System, Look: NetworkDevices.NetworkDeviceKinds.ForAgent(a).View, Computer: a.SystemHostname, TagFrom: tags.From, Session: DeviceSessions.View(a, online), Removal: RemovalState.Of(a));
            })
            .Concat(withoutAgent.Select(d => NetworkRow(d, access, extras, networkLocks[d.Id])))
            .Select(d => checks.TryGetValue(d.Id, out var counts) && access.Has(Permissions.ChecksView, d.CustomerId) ? d with { Checks = counts } : d)
            .OrderByDescending(d => d.Online).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Erste private IPv4 eines aktiven Adapters, ohne APIPA.</summary>
    internal static string? LanIp(string? networkJson)
    {
        if (string.IsNullOrEmpty(networkJson)) return null;
        try
        {
            var nics = System.Text.Json.JsonSerializer.Deserialize<List<NetworkAdapterDto>>(networkJson) ?? [];
            return nics.OrderByDescending(n => n.Up).SelectMany(n => n.IPv4).FirstOrDefault(DeviceOverview.IsPrivateV4);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Ausstehende Updates aus dem Inventar (ab 0.27.0) mit dem Anteil des Systems (ab 0.70.1), der Rest sind Anwendungen. null = unbekannt.</summary>
    internal static (int? Total, int? System) UpdateCounts(string? healthJson) => UpdateCounts(HealthStore.Parse(healthJson));

    internal static (int? Total, int? System) UpdateCounts(AgentHealthDto? h)
    {
        if (h is null || (h.OsUpdates is null && h.AppUpdates is null)) return default;
        // Ohne eigene Zahl für Anwendungen (Linux, Mac) stecken sie in der des Systems: Homebrew, Snap und Flatpak.
        var apps = h.AppUpdates is null ? h.AppUpdateList?.Count ?? 0 : 0;
        return ((h.OsUpdates ?? 0) + (h.AppUpdates ?? 0), h.OsUpdates is { } os ? Math.Max(0, os - apps) : null);
    }

    internal static int ProblemCount(string? healthJson)
    {
        if (string.IsNullOrEmpty(healthJson)) return 0;
        try { return System.Text.Json.JsonSerializer.Deserialize<AgentHealthDto>(healthJson) is { } h ? AgentProblems.Current(h, DateTimeOffset.UtcNow).Count : 0; }
        catch (System.Text.Json.JsonException) { return 0; }
    }

    /// <summary>Standort für Geräte ohne ausdrückliche Wahl: der Hauptsitz, sonst der erste nach Name.</summary>
    internal static async Task<Guid?> DefaultSiteAsync(BastionDbContext db, Guid customerId, CancellationToken ct)
        => await db.Sites.AsNoTracking().Where(s => s.CustomerId == customerId)
            .OrderByDescending(s => s.IsHeadquarters).ThenBy(s => s.Name).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);

    /// <summary>Kunden und Standorte, zu denen der Benutzer Geräte verschieben darf (js/move.js).</summary>
    public async Task<IActionResult> OnGetMoveTargetsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesEditSite)) return Forbid();
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.DevicesEditSite).OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, Sites = c.Sites.OrderByDescending(s => s.IsHeadquarters).ThenBy(s => s.Name).Select(s => new { s.Id, s.Name, Main = s.IsHeadquarters }).ToList() })
            .ToListAsync(ct);
        return new JsonResult(new { customers, unassign = access.Has(Permissions.DevicesEditSite, null) });
    }

    /// <summary>
    /// Aktion für markierte Geräte. Jedes Gerät wird einzeln gegen das Recht seines Kunden geprüft,
    /// Geräte ohne Recht werden übersprungen und gezählt.
    /// </summary>
    public async Task<IActionResult> OnPostBulkAsync(string? op, string? ids, int hours, DateTime? until, string? note, string? add, string? remove,
        string? site, Guid? customer, bool uninstall, string? confirm, int delay, string? message, CancellationToken ct)
    {
        var idList = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().Take(MaxBulk).ToList();
        if (idList.Count == 0) return Result(false, "Keine Geräte markiert.");
        if (BulkPermission(op) is not null) return await BulkRunAsync(op!, idList, delay, message, ct);
        var permission = op switch
        {
            "maintenance" => Permissions.DevicesMaintenanceSwitch,
            "tags" => Permissions.DevicesEditTags,
            "site" => Permissions.DevicesEditSite,
            "remove" => uninstall ? Permissions.AgentsUninstall : Permissions.DevicesRemoveDevice,
            "agentupdate" => Permissions.AgentsUpdateInstall,
            "rdinstall" or "rdremove" => Permissions.RustDeskManageInstall,
            _ => null,
        };
        if (permission is null) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var agents = await db.Agents.Include(a => a.Site).Where(a => idList.Contains(a.Id)).ToListAsync(ct);
        var allowed = agents.Where(a => access.Has(Permissions.DevicesView, a.Site?.CustomerId) && access.Has(permission, a.Site?.CustomerId)).ToList();
        // Netzwerkgeräte haben keinen Agent: Nur Tags, Verschieben und Entfernen gelten auch für sie.
        var found = await db.NetworkDevices.Where(d => idList.Contains(d.Id)).ToListAsync(ct);
        var forNetwork = op is "tags" or "site" or "remove";
        var network = found.Where(d => forNetwork && access.Has(Permissions.DevicesViewNetdevices, d.CustomerId) && access.Has(op == "remove" ? Permissions.DevicesRemoveNetdevice : permission, d.CustomerId)).ToList();
        var noAgent = forNetwork ? 0 : found.Count;
        var skipped = idList.Count - allowed.Count - network.Count - noAgent;
        if (noAgent > 0 && allowed.Count == 0 && skipped == 0) return Result(false, "Das geht nur bei Geräten mit Agent.");
        if (allowed.Count == 0 && network.Count == 0) return Result(false, "Für die markierten Geräte fehlt das Recht.");
        var user = User.Identity?.Name ?? "unbekannt";
        int done = 0, failed = 0;
        string what;

        switch (op)
        {
            case "maintenance":
            {
                var by = User.FindFirst("bastion:display")?.Value ?? user;
                var now = DateTimeOffset.UtcNow;
                var ends = allowed.ToDictionary(a => a.Id, a => Maintenance.End(hours, until, now, zones.Of(a.Id)));
                if (ends.Values.Select(e => e.Error).OfType<string>().FirstOrDefault() is { } error) return Result(false, error);
                // Je Kunde ein Fenster, sonst sähe jemand mit Rechten für nur einen Kunden, dass es noch andere gibt.
                foreach (var group in allowed.GroupBy(a => (a.Site?.CustomerId, ends[a.Id].End)).ToList())
                {
                    var details = await maintenance.SetAsync(db, [.. group.Select(a => new MaintenanceWindows.Target(MaintenanceWindows.Level.Agent, a.Id))], group.Key.End, note, by, ct);
                    foreach (var a in group) await audit.WriteAsync("device.maintenance", a, details, ct);
                }
                await maintenance.RunAsync(false, CancellationToken.None);
                done = allowed.Count;
                what = hours == 0 ? "Wartungsmodus beendet" : "in Wartung";
                break;
            }
            case "tags":
            {
                var plus = Devices_ParseTags(add).ToList();
                var minus = Devices_ParseTags(remove).ToList();
                if (plus.Count == 0 && minus.Count == 0) return Result(false, "Keine Tags angegeben.");
                foreach (var a in allowed) a.Tags = MergeTags(a.Tags, plus, minus);
                await db.SaveChangesAsync(ct);
                foreach (var a in allowed)
                    await audit.WriteAsync("device.tags", a, TagChange(plus, minus), ct);
                await BulkNetworkAsync(op, network, plus, minus, null, null, "", ct);
                done = allowed.Count + network.Count;
                what = "Tags geändert";
                break;
            }
            case "site":
            {
                Guid? siteId = site is null or "" or "none" ? null : Guid.TryParse(site, out var g) ? g : throw new BadHttpRequestException("site");
                var chosenSite = siteId;
                if (siteId is null && customer is null && network.Count > 0) return Result(false, NoCustomer);
                // Netzwerkgeräte dürfen auch ohne Standort beim Kunden stehen.
                if (siteId is null && customer is { } cid && allowed.Count > 0)
                {
                    // Ohne Ziel-Standort landet das Gerät am Hauptsitz des Kunden.
                    siteId = await DefaultSiteAsync(db, cid, ct);
                    if (siteId is null) return Result(false, "Der Kunde hat noch keinen Standort. Lege zuerst einen an.");
                }
                var target = siteId is { } sid ? await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == sid, ct) : null;
                if (siteId is not null && target is null) return Result(false, "Standort nicht gefunden.");
                var owner = target?.CustomerId ?? customer;
                if (!access.Has(Permissions.DevicesEditSite, owner)) return Result(false, "Für den Ziel-Standort fehlt das Recht.");
                var ownerName = target?.Customer?.Name ?? (owner is { } o ? await db.Customers.Where(c => c.Id == o).Select(c => c.Name).FirstOrDefaultAsync(ct) : null);
                if (owner is not null && ownerName is null) return Result(false, "Kunde nicht gefunden.");
                if (await Bastion.Server.Customers.PlaceDeletion.BlockedAsync(db, owner, siteId, ct) is { } blocked) return Result(false, blocked);
                var from = allowed.Select(a => a.SiteId).ToList() is var old ? await db.Sites.Where(s => old.Contains(s.Id)).Select(s => new { s.Id, Name = s.Customer!.Name + " · " + s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct) : [];
                var before = allowed.ToDictionary(a => a.Id, a => a.SiteId is { } s ? from.GetValueOrDefault(s) : null);
                foreach (var a in allowed) a.SiteId = siteId;
                await db.SaveChangesAsync(ct);
                var moved = allowed.Select(a => a.Id).ToList();
                await interfaces.PushAsync(db, db.Agents.Where(a => moved.Contains(a.Id)), ct);
                await rustDesk.PushAsync(db, db.Agents.Where(a => moved.Contains(a.Id)), ct);
                await chats.PushAsync(db, db.Agents.Where(a => moved.Contains(a.Id)), ct);
                foreach (var a in allowed)
                    await audit.Compare("Standort", before[a.Id], target is null ? null : $"{target.Customer?.Name} · {target.Name}").WriteAsync("device.site", a, target is null ? "nicht zugeordnet" : $"{target.Customer?.Name} · {target.Name}", ct);
                await BulkNetworkAsync(op, network, [], [], owner, chosenSite, chosenSite is null ? $"{ownerName}" : $"{ownerName} · {target?.Name}", ct);
                done = allowed.Count + network.Count;
                what = target is not null ? $"nach {ownerName} · {target.Name} verschoben" : ownerName is not null ? $"zu {ownerName} verschoben" : "nicht mehr zugeordnet";
                break;
            }
            case "remove":
            {
                if (!Pages.Devices.DetailsModel.Confirms(confirm))
                    return Result(false, $"Nicht entfernt: Zum Bestätigen „{Pages.Devices.DetailsModel.ShownWord}“ eintippen.");
                foreach (var a in allowed)
                {
                    // Ist der Agent schon weg und nur ein Rest geblieben, gibt es nichts mehr zu deinstallieren.
                    var gone = Agents.UninstallFailure.IsGone(a);
                    if (!uninstall || gone)
                    {
                        db.Agents.Remove(a);
                        await db.SaveChangesAsync(ct);
                        tracker.Abort(a.Id);
                        await audit.WriteAsync("device.remove", a, gone ? Agents.RemovalState.Of(a)!.Label : "Agent bleibt installiert", ct);
                    }
                    else
                    {
                        await audit.WriteAsync("device.uninstall", a, tracker.IsConnected(a.Id) ? "sofort" : "sobald das Gerät online ist", ct);
                        await uninstalls.RequestAsync(a, ct);
                    }
                    done++;
                }
                await BulkNetworkAsync("remove", network, [], [], null, null, "", ct);
                done += network.Count;
                what = !uninstall || allowed.Count == 0 ? "entfernt" : network.Count == 0 ? "zum Deinstallieren vorgemerkt" : "entfernt oder zum Deinstallieren vorgemerkt";
                break;
            }
            case "agentupdate":
            {
                foreach (var a in allowed)
                {
                    var pending = releases.PendingFor(a.Id, a.AgentVersion, AgentPackageCatalog.RidOf(a));
                    if (pending is null) { failed++; continue; }
                    if (!tracker.IsConnected(a.Id))
                    {
                        failed++;
                        await audit.WriteAsync("agent.update", a, ct: ct, error: "Das Gerät ist offline.");
                        continue;
                    }
                    if (AgentUpdateStatus.StuckFor(a, DateTimeOffset.UtcNow) is not null) restarts.Start(a, userAccess.UserId, User.Identity?.Name ?? "", HttpContext.Connection.RemoteIpAddress?.ToString());
                    else if (!await offers.PushAsync(a)) await hub.RequestInventoryAsync(tracker, a.Id);
                    await audit.WriteAsync("agent.update", a, $"{a.AgentVersion} → {pending}", ct);
                    done++;
                }
                what = "aktualisieren den Agent";
                break;
            }
            default: // rdinstall, rdremove
            {
                var chosen = allowed.Select(a => a.Id).ToList();
                // Mit Kunde, denn dessen Regel entscheidet mit.
                var devices = await db.Agents.Include(a => a.Site!.Customer).Where(a => chosen.Contains(a.Id)).ToListAsync(ct);
                List<Guid> changed = [];
                foreach (var a in devices)
                {
                    var row = await db.RustDeskDevices.FirstOrDefaultAsync(r => r.AgentId == a.Id, ct);
                    if (op == "rdinstall" ? rustDesk.InstallProblem(a, row) is not null : row?.Choice == RustDesk.RustDeskService.Leave || RustDesk.RustDeskService.RemoveProblem(a, row) is not null) { failed++; continue; }
                    row ??= await RustDesk.RustDeskService.RowAsync(db, a.Id, ct);
                    if (op == "rdinstall") RustDesk.RustDeskService.Install(row); else RustDesk.RustDeskService.Remove(row);
                    changed.Add(a.Id);
                }
                await db.SaveChangesAsync(ct);
                foreach (var a in devices.Where(a => changed.Contains(a.Id))) await audit.WriteAsync(op == "rdinstall" ? "rustdesk.install" : "rustdesk.remove", a, "", ct);
                await rustDesk.PushAsync(db, db.Agents.Where(a => changed.Contains(a.Id)), ct);
                done = changed.Count;
                what = "";
                break;
            }
        }
        var n = $"{done} {(done == 1 ? "Gerät" : "Geräte")}";
        var msg = done == 0 ? "Bei keinem der markierten Geräte ausgeführt." : op switch
        {
            "agentupdate" => $"Agent-Update bei {n} angefordert.",
            "rdinstall" => $"RustDesk-Installation bei {n} gestartet. Offline-Geräte folgen beim nächsten Verbinden.",
            "rdremove" => $"RustDesk-Entfernung bei {n} gestartet. Offline-Geräte folgen beim nächsten Verbinden.",
            _ => $"{n} {what}.",
        };
        if (failed > 0) msg += $" {failed} {(op switch { "agentupdate" => "offline oder schon aktuell", "rdinstall" => "übersprungen, weil RustDesk dort schon da, aus oder nicht möglich ist", "rdremove" => "ohne RustDesk von Bastion übersprungen", _ => "offline" })}.";
        if (noAgent > 0) msg += $" {noAgent} ohne Agent übersprungen.";
        if (skipped > 0) msg += $" {skipped} ohne Recht übersprungen.";
        return Result(done > 0, msg);
    }

    private static IEnumerable<string> Devices_ParseTags(string? input) => Pages.Devices.DetailsModel.ParseTags(input);

    /// <summary>Größe in GB, unter 1 GB in MB. Zahlen schreibt der Server deutsch, die Übersetzung setzt sie um.</summary>
    public static string FormatBytes(long bytes)
        => bytes <= 0 ? "–" : (bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB" : $"{Math.Max(1, bytes / 1024)} KB").Replace('.', ',');

    private JsonResult Result(bool ok, string message) => new(new { ok, message });
}
