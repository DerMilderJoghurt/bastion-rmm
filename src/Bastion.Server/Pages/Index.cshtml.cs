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
    NetworkDevices.NetworkDeviceService networkDevices,
    Bastion.Server.Assignments.ScheduleZones zones,
    Vulnerabilities.VulnScans scans,
    Remote.RemoteRules remoteRules,
    IHubContext<AgentHub, IAgentHubClient> hub,
    Queue.ActionQueue queue) : PageModel
{
    public const int MaxBulk = 500;

    public bool SelfSigned => certificates.IsSelfSigned;
    public string Thumbprint => certificates.Thumbprint;

    /// <summary>Eine Tabellenzeile, so wie devices.js sie bekommt.</summary>
    public sealed record DeviceRow(
        Guid Id, string Name, IReadOnlyList<string> Tags, string? Customer, Guid? CustomerId, string? Site, Guid? SiteId,
        string? User, string? Class, bool Online, bool Maintenance, bool Removing, string Os, string? Ip, string? PublicIp,
        string Agent, bool Outdated, int Problems, DateTimeOffset? Seen, int? Updates = null,
        string Platform = "", IReadOnlyList<string>? Acts = null, IReadOnlyDictionary<string, string>? X = null, DeviceState? State = null, NetworkDevices.NetworkDeviceLink? Net = null, int? SystemUpdates = null, NetworkDevices.DeviceIcon? Look = null, string? Computer = null, SessionView? Session = null, IReadOnlyDictionary<string, string>? TagFrom = null);

    /// <summary>Aktionen im Rechtsklickmenü und das Recht dafür (pro Kunde geprüft).</summary>
    private static readonly (string Key, string Permission)[] RowActions =
    [
        ("remote", Permissions.RemoteView), ("rustdesk", Permissions.RustDeskConnect), ("files", Permissions.FilesView), ("shell", Permissions.RemoteShell),
        ("events", Permissions.EventsView), ("registry", Permissions.RegistryView), ("autostart", Permissions.AutostartView), ("speedtest", Permissions.DevicesSpeedTest), ("tunnel", Permissions.RemoteTunnel),
        ("vpn", Permissions.VpnDevice), ("vpnnet", Permissions.VpnNetwork),
        ("power", Permissions.DevicesPower), ("maintenance", Permissions.DevicesMaintenance), ("edit", Permissions.DevicesEdit), ("bitlocker", Permissions.BitLockerView), ("bitlocker", Permissions.BitLockerManage),
    ];

    /// <summary>Aktionen, die der Benutzer im Rechtsklickmenü für Geräte dieses Kunden sieht.</summary>
    internal static IReadOnlyList<string> ActsFor(EffectiveAccess access, Guid? customerId, AgentEntity agent, Remote.RemoteSource rule, bool rustDesk = false)
        => [.. RowActions.Where(x => access.Has(x.Permission, customerId) && (x.Key != "remote" || AgentFeatures.HasRemoteDesktop(agent)) && (x.Key != "bitlocker" || agent.OsPlatform == "windows") && (x.Key != "rustdesk" || rustDesk)).Select(x => x.Key).Distinct(), .. rule.Acts(Remote.RemoteFunctions.GroupOf(agent))];

    [TempData] public string? Message { get; set; }

    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<SiteOption> SiteOptions { get; private set; } = [];
    /// <summary>Standorte, auf die der Benutzer Geräte verschieben darf.</summary>
    public IReadOnlyList<SiteOption> EditSites { get; private set; } = [];

    public string Filter { get; private set; } = "";
    /// <summary>Filter-Vorlagen des Benutzers (Profil).</summary>
    public IReadOnlyList<Recent.DeviceViews.View> Views { get; private set; } = [];
    /// <summary>Gewählte Spalten (Profil); null = Standard.</summary>
    public Recent.ColumnLayout Columns { get; private set; } = new(Columns: null);
    public string? FilterLabel { get; private set; }
    public bool CanSeeUnassigned { get; private set; }

    /// <summary>Rechte für die Aktionsleiste (mindestens bei einem Kunden).</summary>
    public IReadOnlyDictionary<string, bool> Can { get; private set; } = new Dictionary<string, bool>();

    public async Task<IActionResult> OnGetAsync(Guid? customer, string? site, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView))
        {
            // Startseite ohne Geräterecht: zur ersten Seite, die der Benutzer sehen darf.
            var target = access.HasAny(Permissions.CustomersView) ? "/customers"
                : access.HasGlobal(Permissions.UsersView) ? "/users"
                : access.HasGlobal(Permissions.AuditView) ? "/audit" : "/account";
            return Redirect(target);
        }
        await LoadAsync(access, customer, site, ct);
        if (userAccess.UserId is { } uid)
        {
            Views = await Recent.DeviceViews.LoadAsync(db, uid, ct);
            Columns = Recent.ColumnLayouts.Devices(await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => u.DeviceColumnsJson).FirstOrDefaultAsync(ct));
        }
        return Page();
    }

    /// <summary>Geräte hinter einer Cockpit-Kachel (ab 0.55.0).</summary>
    public async Task<IActionResult> OnGetTileAsync(string? key, [FromServices] Dashboard.CockpitMetrics metrics, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (Dashboard.CockpitCatalog.Find(key) is not { } tile || !access.HasAny(Permissions.DevicesView) || !Dashboard.CockpitCatalog.Allowed(tile, access)) return NotFound();
        var values = await metrics.ComputeAsync(await metrics.DevicesAsync(access, ct), [tile.Key], access, ct);
        // Kacheln mit einem Anteil zeigen die Geräte, die nicht dazugehören.
        return new JsonResult(new { title = tile.Title + (values.GetValueOrDefault(tile.Key)?.Text.EndsWith('%') == true ? " (nicht erfüllt)" : ""), ids = values.GetValueOrDefault(tile.Key)?.Devices ?? [] });
    }

    /// <summary>Zeilen für das Nachladen alle 15 Sekunden.</summary>
    public async Task<IActionResult> OnGetRowsAsync(Guid? customer, string? site, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView)) return Forbid();
        await LoadAsync(access, customer, site, ct);
        return new JsonResult(Devices);
    }

    private async Task LoadAsync(EffectiveAccess access, Guid? customer, string? site, CancellationToken ct)
    {
        CanSeeUnassigned = access.HasGlobal(Permissions.DevicesView);
        var allowed = access.CustomerIds(Permissions.DevicesView);
        var allSites = await SiteOption.LoadAsync(db, ct);
        SiteOptions = allSites.Where(s => allowed is null || allowed.Contains(s.CustomerId)).ToList();
        EditSites = allSites.Where(s => access.Has(Permissions.DevicesEdit, s.CustomerId)).ToList();
        var sitesById = allSites.ToDictionary(s => s.SiteId);
        Can = new Dictionary<string, bool>
        {
            ["edit"] = access.HasAny(Permissions.DevicesEdit),
            ["remove"] = access.HasAny(Permissions.DevicesRemove),
            ["uninstall"] = access.HasAny(Permissions.AgentsUninstall),
            ["maintenance"] = access.HasAny(Permissions.DevicesMaintenance),
            ["inventory"] = access.HasAny(Permissions.DevicesInventory),
            ["power"] = access.HasAny(Permissions.DevicesPower),
            ["agentupdate"] = access.HasAny(Permissions.AgentsUpdate),
            ["rustdesk"] = access.HasAny(Permissions.RustDeskManage),
            ["message"] = access.HasAny(Permissions.DevicesMessage),
            ["scan"] = access.HasAny(Permissions.VulnerabilitiesManage),
            ["unassign"] = access.HasGlobal(Permissions.DevicesEdit),
        };

        var query = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var network = NetworkDevices.NetworkDeviceService.Filter(NetworkDevices.NetworkDeviceLink.WithDetails(db.NetworkDevices.AsNoTracking()), access);
        if (site == "none")
        {
            query = query.Where(a => a.SiteId == null);
            network = network.Where(d => false);
            Filter = "none";
            FilterLabel = "Nicht zugeordnet";
        }
        else if (Guid.TryParse(site, out var siteId))
        {
            query = query.Where(a => a.SiteId == siteId);
            network = network.Where(d => d.SiteId == siteId);
            Filter = $"s:{siteId}";
            FilterLabel = sitesById.TryGetValue(siteId, out var s) ? s.Label : "Unbekannter Standort";
        }
        else if (customer is { } customerId)
        {
            query = query.Where(a => a.Site != null && a.Site.CustomerId == customerId);
            network = network.Where(d => d.CustomerId == customerId);
            Filter = $"c:{customerId}";
            FilterLabel = SiteOptions.FirstOrDefault(s => s.CustomerId == customerId)?.CustomerName
                          ?? await db.Customers.Where(c => c.Id == customerId).Select(c => c.Name).FirstOrDefaultAsync(ct)
                          ?? "Unbekannter Kunde";
        }

        var agents = await query.ToListAsync(ct);
        var withoutAgent = await network.ToListAsync(ct);
        var extras = await ExtraColumns.LoadAsync(db, agents, ct, reboots, withoutAgent);
        CustomColumns = extras.Catalog;
        var now = DateTimeOffset.UtcNow;
        var cutoff = now - options.Value.OfflineAfter;
        var inherited = await Maintenance.SitesAsync(db, now, ct);
        var usable = await rustDesk.UsableAsync(db, ct);
        var locks = await remoteRules.ResolveAsync(db, agents, ct);
        var networkLocks = await remoteRules.NetworkLocksAsync(db, withoutAgent, ct);
        Devices = agents
            .Select(a =>
            {
                var s = a.SiteId is { } sid ? sitesById.GetValueOrDefault(sid) : null;
                var online = tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff;
                var maintenance = Maintenance.Covers(a, inherited, now);
                var updates = UpdateCounts(a.HealthJson);
                var tags = extras.TagsOf(a.Id, a.Tags);
                return new DeviceRow(
                    a.Id, a.Hostname, tags.Tags, s?.CustomerName, s?.CustomerId, s?.SiteName, s?.SiteId,
                    DeviceSessions.Last(a), a.EffectiveDeviceType,
                    online, maintenance, a.RemovalRequestedUtc != null,
                    a.OsDescription, LanIp(a.NetworkJson), DeviceOverview.PublicIpOf(a) ?? a.LastRemoteIp, a.AgentVersion, PendingVersion(a.Id, a.AgentVersion, a.OsPlatform, a.Architecture) is not null, ProblemCount(a.HealthJson) + (online && AgentUpdateStatus.BlockedFor(a.AgentUpdateJson, a.AgentVersion, now) is not null ? 1 : 0),
                    a.LastSeenUtc, updates.Total, a.OsPlatform,
                    ActsFor(access, s?.CustomerId, a, locks[a.Id], usable.Contains(a.Id)),
                    extras.Values(a, s?.CustomerId, online, geo.ProviderOf(DeviceOverview.PublicIpOf(a) ?? a.LastRemoteIp)?.Name),
                    DeviceState.For(a, online, maintenance, now, offline.Current), SystemUpdates: updates.System, Look: NetworkDevices.NetworkDeviceKinds.ForAgent(a).View, Computer: a.SystemHostname, TagFrom: tags.From, Session: DeviceSessions.View(a, online));
            })
            .Concat(withoutAgent.Select(d => NetworkRow(d, access, extras, networkLocks[d.Id])))
            .OrderByDescending(d => d.Online).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Erste IPv4 eines aktiven Adapters, ohne APIPA.</summary>
    internal static string? LanIp(string? networkJson)
    {
        if (string.IsNullOrEmpty(networkJson)) return null;
        try
        {
            var nics = System.Text.Json.JsonSerializer.Deserialize<List<NetworkAdapterDto>>(networkJson) ?? [];
            return nics.OrderByDescending(n => n.Up).SelectMany(n => n.IPv4).FirstOrDefault(ip => !ip.StartsWith("169.254.", StringComparison.Ordinal) && ip != "127.0.0.1");
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Neuere Agent-Version, die dieses Gerät bekommen darf, sonst null.</summary>
    private string? PendingVersion(Guid id, string version, string os, string architecture) => releases.PendingFor(id, version, AgentPackageCatalog.RidOf(os, architecture));

    /// <summary>Ausstehende System- plus Anwendungs-Updates aus dem Inventar (ab 0.27.0), null = unbekannt.</summary>
    internal static int? UpdateCount(string? healthJson) => UpdateCounts(healthJson).Total;

    /// <summary>Dasselbe mit dem Anteil des Systems (ab 0.70.1), der Rest sind Anwendungen.</summary>
    internal static (int? Total, int? System) UpdateCounts(string? healthJson)
    {
        if (string.IsNullOrEmpty(healthJson)) return default;
        try
        {
            var h = System.Text.Json.JsonSerializer.Deserialize<AgentHealthDto>(healthJson);
            return h is null || (h.OsUpdates is null && h.AppUpdates is null) ? (null, null) : ((h.OsUpdates ?? 0) + (h.AppUpdates ?? 0), h.OsUpdates);
        }
        catch (System.Text.Json.JsonException) { return default; }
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
        if (!access.HasAny(Permissions.DevicesEdit)) return Forbid();
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.DevicesEdit).OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, Sites = c.Sites.OrderByDescending(s => s.IsHeadquarters).ThenBy(s => s.Name).Select(s => new { s.Id, s.Name, Main = s.IsHeadquarters }).ToList() })
            .ToListAsync(ct);
        return new JsonResult(new { customers, unassign = access.Has(Permissions.DevicesEdit, null) });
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
            "maintenance" => Permissions.DevicesMaintenance,
            "tags" or "site" => Permissions.DevicesEdit,
            "remove" => uninstall ? Permissions.AgentsUninstall : Permissions.DevicesRemove,
            "agentupdate" => Permissions.AgentsUpdate,
            "rdinstall" or "rdremove" => Permissions.RustDeskManage,
            _ => null,
        };
        if (permission is null) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var agents = await db.Agents.Include(a => a.Site).Where(a => idList.Contains(a.Id)).ToListAsync(ct);
        var allowed = agents.Where(a => access.Has(Permissions.DevicesView, a.Site?.CustomerId) && access.Has(permission, a.Site?.CustomerId)).ToList();
        // Netzwerkgeräte haben keinen Agent: Nur Tags, Verschieben und Entfernen gelten auch für sie.
        var found = await db.NetworkDevices.Where(d => idList.Contains(d.Id)).ToListAsync(ct);
        var forNetwork = op is "tags" or "site" or "remove";
        var network = found.Where(d => forNetwork && access.Has(Permissions.DevicesView, d.CustomerId) && access.Has(op == "remove" ? Permissions.DevicesRemove : permission, d.CustomerId)).ToList();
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
                string details = "";
                foreach (var a in allowed)
                {
                    var (text, error) = Maintenance.Set(a, hours, until, note, by, DateTimeOffset.UtcNow, zones.Of(a.Id));
                    if (error is not null) return Result(false, error);
                    details = text!;
                }
                await db.SaveChangesAsync(ct);
                foreach (var a in allowed) await audit.WriteAsync("device.maintenance", a, details, ct);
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
                if (!access.Has(Permissions.DevicesEdit, owner)) return Result(false, "Für den Ziel-Standort fehlt das Recht.");
                var ownerName = target?.Customer?.Name ?? (owner is { } o ? await db.Customers.Where(c => c.Id == o).Select(c => c.Name).FirstOrDefaultAsync(ct) : null);
                if (owner is not null && ownerName is null) return Result(false, "Kunde nicht gefunden.");
                var from = allowed.Select(a => a.SiteId).ToList() is var old ? await db.Sites.Where(s => old.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Customer!.Name + " · " + s.Name, ct) : [];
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
                if (!string.Equals(confirm?.Trim(), Pages.Devices.DetailsModel.ConfirmWord, StringComparison.OrdinalIgnoreCase))
                    return Result(false, $"Nicht entfernt: Zum Bestätigen „{Pages.Devices.DetailsModel.ConfirmWord}“ eintippen.");
                foreach (var a in allowed)
                {
                    if (!uninstall)
                    {
                        db.Agents.Remove(a);
                        await db.SaveChangesAsync(ct);
                        tracker.Abort(a.Id);
                        await audit.WriteAsync("device.remove", a, "Agent bleibt installiert", ct);
                    }
                    else
                    {
                        a.RemovalRequestedUtc ??= DateTimeOffset.UtcNow;
                        await db.SaveChangesAsync(ct);
                        var online = tracker.IsConnected(a.Id);
                        await audit.WriteAsync("device.uninstall", a, online ? "sofort" : "sobald das Gerät online ist", ct);
                        if (online) await hub.Clients.Group(AgentHub.GroupFor(a.Id)).Uninstall();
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
                    var pending = PendingVersion(a.Id, a.AgentVersion, a.OsPlatform, a.Architecture);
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

    public static string FormatBytes(long bytes)
        => bytes <= 0 ? "–" : $"{bytes / 1024d / 1024 / 1024:0.#} GB";

    private JsonResult Result(bool ok, string message) => new(new { ok, message });
}
