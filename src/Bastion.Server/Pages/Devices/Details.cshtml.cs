using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Devices;

public sealed partial class DetailsModel(
    BastionDbContext db,
    AgentConnectionTracker tracker,
    RemoteSessionStore remoteSessions,
    IHubContext<AgentHub, IAgentHubClient> hub,
    ILogger<DetailsModel> logger,
    UserAccess userAccess,
    AuditLog audit,
    AgentActionService actions,
    Updates.InstallQueues installs,
    InterfaceSettings interfaces,
    RustDesk.RustDeskService rustDesk,
    Chat.ChatService chats,
    Ai.AiStore aiStore,
    RemoteRules remoteRules,
    AdminPasswords.PasswordRules passwordRules,
    Bastion.Server.Assignments.ScheduleZones zones,
    Bastion.Server.Assignments.AvailabilityRules availability,
    AvailabilityWindow window,
    LogRetention retention,
    AgentToolCatalog toolCatalog,
    IOptions<BastionOptions> options,
    AgentReleases releases,
    AgentUpdateOffers offers,
    AgentRestarts restarts,
    AgentSwitches switches,
    OfflineSettings offline,
    RebootRules reboots,
    InventorySettings inventorySettings,
    DeviceReturn deviceReturn,
    Uninstalls uninstalls,
    OfficeVersions office,
    ExtensionCatalog extensions,
    Packages.PackageMemory packageMemory,
    Queue.DeviceActions deviceActions,
    LocalGroups.GroupRules groupRules,
    Bastion.Server.Defender.DefenderRules defenderRules,
    Queue.ActionQueue queue,
    Notices.NoticeService notices,
    SpeedTests speedTests, Topology.Dependencies dependencies, MaintenanceService maintenance) : PageModel
{
    // Rechte des Benutzers für dieses Gerät (Kunde des Standorts).
    /// <summary>Eigene Regel für das Agent-Fenster, nur mit dem Recht für die Einstellungen (ab 0.64.0).</summary>
    public Shared.InterfaceDialog? InterfaceDialog { get; private set; }
    /// <summary>Eigene Regel für Admin-Kennwörter (ab 0.70.0).</summary>
    public Shared.PasswordRuleDialog? PasswordRuleDialog { get; private set; }
    public bool CanLocalGroups { get; private set; }
    /// <summary>Woher die Regel für das Admin-Konto kommt, auch wenn sie ausgeschaltet ist.</summary>
    public string AdminAccountRule { get; private set; } = "";
    /// <summary>Eigene Regel für Frage und Meldung bei der Fernwartung (ab 0.65.0).</summary>
    public Shared.RemoteDialog? RemoteDialog { get; private set; }
    /// <summary>Hat der Benutzer an diesem Gerät ein Recht (ab 0.107.0)? Für Knöpfe und Felder, die ein eigenes haben.</summary>
    public Func<string, bool> May { get; private set; } = _ => false;
    private bool CanEditAdopt => May(Permissions.DevicesEditAdopt);
    public bool CanEdit { get; private set; }
    public bool CanRemove { get; private set; }
    public bool CanUninstall { get; private set; }
    public bool CanRemote { get; private set; }
    /// <summary>Ein Linux ohne grafische Oberfläche: Kommt eine dazu, erscheint der Knopf auf der offenen Seite von selbst (ab 0.82.0).</summary>
    public bool AwaitsDesktop { get; private set; }
    public bool CanEvents { get; private set; }
    public bool CanTunnel { get; private set; }
    public bool CanRegistry { get; private set; }
    public bool IsWindows => Device.OsPlatform.Contains("Windows", StringComparison.OrdinalIgnoreCase);
    public bool CanControl { get; private set; }
    public bool CanSeeCustomers { get; private set; }
    /// <summary>Tags vom Standort, vom Kunden und von Zuweisungen (ab 0.70.2).</summary>
    public IReadOnlyList<InheritedTag> InheritedTags { get; private set; } = [];

    /// <summary>
    /// Lädt das Gerät und prüft das Recht für seinen Kunden. Ohne Leserecht gibt es das Gerät für den Benutzer
    /// nicht (404), mit Leserecht aber ohne das verlangte Recht 403.
    /// </summary>
    private async Task<(AgentEntity? Agent, IActionResult? Denied)> AuthorizeAsync(Guid id, string permission, bool track, CancellationToken ct)
    {
        var query = track ? db.Agents : db.Agents.AsNoTracking();
        var agent = await query.Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return (null, NotFound());
        var access = await userAccess.GetAsync(ct);
        var customer = agent.Site?.CustomerId;
        if (!access.Has(Permissions.DevicesView, customer)) return (null, NotFound());
        if (!access.Has(permission, customer)) return (null, Forbid());
        return await Gate.RefuseAsync(this, agent, permission, ct) is { } locked ? (null, locked) : (agent, null);
    }

    private RemoteGate Gate => HttpContext.RequestServices.GetRequiredService<RemoteGate>();
    /// <summary>Was an diesem Gerät gilt. Gesperrtes steht ausgegraut im Menü.</summary>
    public RemoteSource Remote { get; private set; } = new(new(), "");
    /// <summary>Warum eine Funktion gesperrt ist, null = erlaubt.</summary>
    public string? Lock(string function) => Remote.Lock(RemoteFunctions.GroupOf(Device), function);
    /// <summary>Gesperrte Funktionen mit Grund für die Knöpfe mit data-fn (js/popup.js).</summary>
    public string? LocksJson => RemoteFunctions.All.Select(f => (f.Key, Why: Lock(f.Key))).Where(l => l.Why is not null).ToDictionary(l => l.Key, l => l.Why) is { Count: > 0 } locks ? System.Text.Json.JsonSerializer.Serialize(locks) : null;

    public AgentEntity Device { get; private set; } = new();
    public bool Online { get; private set; }
    public OfflineRules OfflineRules => offline.Current;
    public DeviceState State { get; private set; } = new("offline", "Offline", OfflineLevel.None, null);
    public SiteOption? CurrentSite { get; private set; }
    /// <summary>Wirksame Wartungen: eigene, vom Standort, vom Kunden.</summary>
    public IReadOnlyList<Maintenance.Entry> Maintenances { get; private set; } = [];
    public Shared.DependsOnBox DependsOn { get; private set; } = null!;
    /// <summary>Kunde oder Standort ist in Einrichtung (ab 0.80.0), null = scharfgeschaltet.</summary>
    public string? SetupFrom { get; private set; }

    /// <summary>Wake-on-LAN (ab 0.24.0): Geräte, die gerade online sind und das Weckpaket senden können (alle Standorte des Kunden).</summary>
    public IReadOnlyList<(Guid Id, string Hostname, string Site, bool SameSite)> WakeHelpers { get; private set; } = [];

    private async Task LoadWakeHelpersAsync(AgentEntity agent, IReadOnlyList<SiteOption> sites, CancellationToken ct)
    {
        var customer = CurrentSite?.CustomerId;
        var siteIds = customer is null ? [] : sites.Where(x => x.CustomerId == customer).Select(x => x.SiteId).ToList();
        var list = await db.Agents.AsNoTracking()
            .Where(a => a.Id != agent.Id && ((a.SiteId != null && siteIds.Contains(a.SiteId.Value)) || (agent.LastRemoteIp != null && a.LastRemoteIp == agent.LastRemoteIp)))
            .Select(a => new { a.Id, a.Hostname, a.SiteId })
            .ToListAsync(ct);
        WakeHelpers = list.Where(a => tracker.IsConnected(a.Id))
            .Select(a => (a.Id, a.Hostname, sites.FirstOrDefault(x => x.SiteId == a.SiteId)?.SiteName ?? "Nicht zugeordnet", a.SiteId == agent.SiteId && a.SiteId != null))
            .OrderByDescending(a => a.Item4).ThenBy(a => a.Item3).ThenBy(a => a.Hostname, StringComparer.OrdinalIgnoreCase).ToList();
    }
    public IReadOnlyList<SiteOption> SiteOptions { get; private set; } = [];

    /// <summary>Gewählter Standort, leer = nicht zugeordnet.</summary>
    [BindProperty] public Guid? SiteId { get; set; }

    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    /// <summary>Aktiver Reiter: "overview" oder "hardware".</summary>
    public string Tab { get; private set; } = "overview";
    /// <summary>Danach richten sich eingegebene Uhrzeiten (ab 0.70.2).</summary>
    public Bastion.Server.Assignments.ScheduleZone Zone { get; private set; } = new(TimeZoneInfo.Local, "");
    /// <summary>Ausgeblendet kommt der Verlauf gar nicht erst in die Seite (ab 0.70.2).</summary>
    public bool ShowsAvailability { get; private set; }
    public int AvailabilityHours => window.Hours;
    public int AvailabilityDays => window.Days;
    public AvailabilityReport Availability { get; private set; } = AvailabilityReport.Build(Array.Empty<(DateTimeOffset, DateTimeOffset?)>(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
    public IReadOnlyList<DriveDto> Drives { get; private set; } = [];
    /// <summary>Zustand aus dem letzten Inventar (Windows-Update, Neustart, wiederkehrende Fehler).</summary>
    public AgentHealthDto? Health { get; private set; }
    public bool RebootPending => reboots.Pending(Health) == true;
    public IReadOnlyList<string> RebootReasons => [.. reboots.Counting(Health).Select(RebootRules.LabelOf)];
    public string? RebootTip => reboots.Tip(Health);
    /// <summary>Gemeldet, aber in den Einstellungen ausgeblendet.</summary>
    public IReadOnlyList<string> HiddenRebootReasons => [.. reboots.Hidden(Health).Select(RebootRules.LabelOf)];
    /// <summary>Mögliche Ansprechpartner: aktive Bastion-Benutzer.</summary>
    public IReadOnlyList<(Guid Id, string Name)> ContactOptions { get; private set; } = [];
    public string? ContactName { get; private set; }

    /// <summary>Gerade wird inventarisiert, oder es ist angefordert und der Agent hat noch nicht begonnen.</summary>
    public InventoryPhase InventoryPhase => tracker.InventoryPhaseOf(Device.Id, DateTimeOffset.UtcNow);
    /// <summary>Stand für die Skripte der Seite; null, wenn nichts ansteht.</summary>
    public static string? PhaseKey(InventoryPhase phase) => phase switch { InventoryPhase.Requested => "requested", InventoryPhase.Running => "running", _ => null };
    /// <summary>Ist das Gerät aus, kann nichts überfällig sein.</summary>
    public (string Style, string Text) InventoryBadge => !Online ? ("", "Wartet") : inventorySettings.StateOf(Device.LastInventoryUtc, tracker.ConnectedSince(Device.Id), Device.AgentVersion, DateTimeOffset.UtcNow) switch
    {
        InventoryState.Soon => ("info", "Läuft gleich"), InventoryState.Overdue => ("warn", "Überfällig"), _ => ("ok", "Bereit"),
    };
    public string InventoryEvery => InventorySettings.Text((int)inventorySettings.For(Device.AgentVersion).TotalMinutes);

    /// <summary>Anzeigename eines Laufwerks oder einer Partition ohne Buchstaben.</summary>
    public static string DriveTitle(DriveDto d) => d.Kind switch
    {
        "efi" => d.Label ?? "EFI-Systempartition",
        "recovery" => d.Label ?? "Wiederherstellungspartition",
        "volume" => d.Label ?? "Volume ohne Laufwerksbuchstaben",
        _ => d.Label ?? (d.Name.EndsWith(':') ? d.Name + "\\" : d.Name),
    };

    /// <summary>Windows-Update-Einstellung als Text und Badge-Stil.</summary>
    public static (string Text, string Style)? WindowsUpdateText(string? mode) => mode switch
    {
        "default" => ("Automatisch", "ok"),
        "scheduled" => ("Automatisch nach Plan", "ok"),
        "download" => ("Nur herunterladen", "warn"),
        "notify" => ("Nur benachrichtigen", "warn"),
        "local" => ("Lokal festgelegt", "warn"),
        "blocked" => ("Windows-Automatik gesperrt", "info"),
        "disabled" => ("Update-Dienst deaktiviert", "bad"),
        _ => null,
    };

    /// <summary>Was Windows bei dieser Einstellung von selbst tut und woher sie kommt (ab 0.108.0 bei jedem Wert).</summary>
    public string? WindowsUpdateTip => WindowsUpdateHint(Health, Device.LastInventoryUtc);

    internal static string? WindowsUpdateHint(AgentHealthDto? health, DateTimeOffset? reported) => health?.WindowsUpdate switch
    {
        "default" => "Windows sucht, lädt und installiert Updates von selbst. Das ist der Standard von Windows, niemand hat etwas anderes festgelegt.",
        "scheduled" => "Windows lädt Updates von selbst und installiert sie zu einem festen Termin." + NotBastion,
        "download" => "Windows lädt Updates von selbst herunter, installiert sie aber erst, wenn jemand am Gerät zustimmt." + NotBastion,
        "notify" => "Windows meldet neue Updates nur. Laden und installieren muss sie jemand am Gerät." + NotBastion,
        "local" => "Wer am Gerät Administrator ist, legt in Windows selbst fest, wie Updates kommen." + NotBastion,
        "disabled" => "Der Dienst „Windows Update“ ist abgeschaltet. Das Gerät bekommt keine Updates von Windows, auch nicht über Bastion. Das hat nicht Bastion eingestellt, sondern jemand am Gerät, eine Gruppenrichtlinie oder ein Programm. Im Reiter „Dienste“ lässt sich der Starttyp wieder ändern.",
        "blocked" when health.UpdatesHeld == true => "Windows installiert auf diesem Gerät nichts von selbst. Updates kommen über die aktive Patch-Richtlinie zu ihren Terminen oder von Hand. Welche Richtlinie gilt, steht im Reiter „Updates“. Ohne aktive Richtlinie stellt Bastion die Automatik von Windows wieder ein wie vorher.",
        "blocked" => "Windows installiert auf diesem Gerät nichts von selbst. Das hat nicht Bastion abgeschaltet, sondern eine Einstellung am Gerät oder eine Gruppenrichtlinie. Updates kommen dann nur von Hand oder über eine andere Verwaltung.",
        _ => null,
    } is { } text ? $"{text}\nGemeldet {Ago(reported)}" : null;

    private const string NotBastion = " Das ist keine Richtlinie von Bastion: Die Einstellung steht in Windows selbst oder kommt aus einer Gruppenrichtlinie.";

    /// <summary>Reiter „Eigene Felder“ (ab 0.29.0).</summary>
    public Bastion.Server.CustomFields.CustomFieldPanel? Fields { get; private set; }
    /// <summary>Pflichtfelder ohne Wert.</summary>
    public IReadOnlyList<string> MissingFields { get; private set; } = [];

    /// <summary>Reiter „Verknüpfungen“ (ab 0.70.2).</summary>
    public IReadOnlyList<DeviceLinkEntity> Links { get; private set; } = [];
    public int LinkCount { get; private set; }

    /// <summary>Reiter „Zuweisungen“ (ab 0.70.2).</summary>
    public bool CanAssignments { get; private set; }
    public int AssignmentCount { get; private set; }

    /// <summary>Reiter „Jobs“ (ab 0.100.0), <see cref="CanNewJob"/> dazu „Neuer Job“ nur für dieses Gerät.</summary>
    public bool CanJobs { get; private set; }
    public bool CanNewJob { get; private set; }
    /// <summary>Skripte aus der Bibliothek: ausführen, und ihre Läufe im Reiter „Jobs“ sehen (ab 0.111.0).</summary>
    public bool CanRunScript { get; private set; }
    public bool CanWorkflows { get; private set; }
    public bool CanScripts { get; private set; }
    /// <summary>Karte „Vorgaben“ im Reiter „Jobs“ (ab 0.113.0).</summary>
    public bool CanBaselines { get; private set; }
    /// <summary>Ein eingeschalteter Job ist hier zuletzt gescheitert, und niemand hat sich darum gekümmert.</summary>
    public bool JobsFailed { get; private set; }

    public const int MaxTags = 20;
    public const int MaxTagLength = 40;

    public async Task<IActionResult> OnGetAsync(Guid id, string? tab, CancellationToken ct)
    {
        Tab = NormalizeTab(tab);
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesView, track: false, ct);
        // Ein Link auf ein archiviertes Gerät führt ins Archiv.
        if (denied is NotFoundResult && await UserAccess.FilterDevices(DeviceArchive.Archived(db).AsNoTracking(), await userAccess.GetAsync(ct), Permissions.DevicesView).Where(a => a.Id == id).Select(a => a.Hostname).FirstOrDefaultAsync(ct) is { } archived)
        {
            TempData[Web.GoneEntries.Key] = "Dieses Gerät ist im Archiv. Hol es zurück, um es zu öffnen.";
            return Redirect($"/devices/old?view=archive&q={Uri.EscapeDataString(archived)}");
        }
        if (agent is null) return denied!;
        SiteId = agent.SiteId;
        await LoadAsync(agent, ct);
        LinkCount = await db.DeviceLinks.CountAsync(l => l.AgentId == id, ct);
        var access = await userAccess.GetAsync(ct);
        CanAssignments = access.HasGlobal(Permissions.AssignmentsView);
        if (CanAssignments) AssignmentCount = await HttpContext.RequestServices.GetRequiredService<Bastion.Server.Assignments.AssignmentReview>().CountForDeviceAsync(id, ct);
        (CanJobs, CanNewJob) = (access.Has(Permissions.JobsView, agent.Site?.CustomerId), access.Has(Permissions.JobsManageEdit, agent.Site?.CustomerId));
        (CanScripts, CanWorkflows) = (access.HasAny(Permissions.LibraryView), access.HasGlobal(Permissions.WorkflowsView));
        CanBaselines = access.Has(Permissions.BaselinesView, agent.Site?.CustomerId);
        CanRunScript = access.Has(Permissions.LibraryRun, agent.Site?.CustomerId) && Bastion.Server.Agents.SmallAgents.Can(agent, AgentActions.ScriptRun);
        if (CanJobs) JobsFailed = await HttpContext.RequestServices.GetRequiredService<Bastion.Server.Jobs.JobService>().FailedOnAsync(db, id, ct);
        // Eine feste Adresse für den Reiter, der Eintrag dahinter wechselt mit dem Zustand.
        if (Tab == Bastion.Server.ServerRoles.ServerRoleBook.AnyKey && ServerRoles.Count > 0) return RedirectToPage(new { id, tab = RoleTab });
        if (OpenRole is null && !VisibleTabs().Any(t => t.Key == Tab)) Tab = "overview";
        OneRowTabs = await userAccess.GetOneRowTabsAsync(ct);
        if (CanAdopt) Predecessors = await deviceReturn.FindAsync(agent, ct);
        // Zuletzt verwendete Geräte im Profil merken (ab 0.39.0, auf jedem Rechner gleich).
        // Das Aktualisieren der offenen Seite ist kein neuer Besuch.
        if (!Bastion.Server.Web.FreshRequests.IsFresh(Request) && Bastion.Server.Users.UserAccess.GetUserId(User) is { } uid) await Bastion.Server.Recent.RecentDevices.RecordVisitAsync(db, uid, agent.Id, ct);
        if (CanVpnDevice && Bastion.Server.Users.UserAccess.GetUserId(User) is { } me) VpnNames = await Bastion.Server.Recent.RemotePrefs.VpnNamesAsync(db, me, ct);
        if (Tab == "overview" && Bastion.Server.NetworkDevices.AgentPortMonitor.Applies(agent)) Ports = await Bastion.Server.NetworkDevices.AgentPortMonitor.ViewAsync(db, id, retention, ct);
        if (Tab == "links") Links = await db.DeviceLinks.AsNoTracking().Where(l => l.AgentId == id).OrderBy(l => l.Title).ToListAsync(ct);
        var custom = HttpContext.RequestServices.GetRequiredService<Bastion.Server.CustomFields.CustomFieldService>();
        var kind = Bastion.Server.CustomFields.CustomFieldRules.KindOf(agent);
        MissingFields = await custom.MissingAsync(agent.Id, kind, ct);
        if (Tab == "custom") Fields = await custom.PanelAsync("device", agent.Id, kind, May(Permissions.DevicesEditFields), ct);
        return Page();
    }

    /// <summary>Netzwerkverkehr und Schnittstellen, nur bei einem Netzwerkgerät mit Agent (ab 0.83.0).</summary>
    public Bastion.Server.NetworkDevices.PortsView? Ports { get; private set; }

    public async Task<IActionResult> OnGetTrafficAsync(Guid id, int index, int hours, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesViewTraffic, track: false, ct);
        if (agent is null) return denied!;
        return new JsonResult(await Bastion.Server.NetworkDevices.NetworkTraffic.ChartAsync(retention, index, hours, (int)Bastion.Server.NetworkDevices.AgentPortMonitor.Every.TotalMinutes, async from => [.. (await db.AgentTraffic.AsNoTracking().Where(s => s.AgentId == id && s.AtUtc >= from).OrderBy(s => s.AtUtc).Select(s => new { s.AtUtc, s.RatesJson }).ToListAsync(ct)).Select(s => (s.AtUtc, s.RatesJson))]));
    }

    public async Task<IActionResult> OnPostAssignAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditSite, track: true, ct);
        if (agent is null) return denied!;
        var target = SiteId is { } siteId ? await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == siteId, ct) : null;
        if (SiteId is not null && target is null)
        {
            Error = "Standort nicht gefunden.";
            await LoadAsync(agent, ct);
            return Page();
        }
        if (agent.Site is { } current && target?.CustomerId != current.CustomerId)
        {
            Error = "Hier wechselst du nur den Standort beim selben Kunden. Für einen anderen Kunden nimm im Menü „…“ den Punkt „Zu anderem Kunden verschieben“.";
            await LoadAsync(agent, ct);
            return Page();
        }
        if (SiteId != agent.SiteId && await Bastion.Server.Customers.PlaceDeletion.BlockedAsync(db, null, SiteId, ct) is { } blocked)
        {
            Error = blocked;
            await LoadAsync(agent, ct);
            return Page();
        }
        // Auch beim Ziel-Kunden muss der Benutzer Geräte bearbeiten dürfen.
        if (!(await userAccess.GetAsync(ct)).Has(Permissions.DevicesEditSite, target?.CustomerId)) return Forbid();
        var before = agent.SiteId is { } old ? await db.Sites.Where(s => s.Id == old).Select(s => s.Customer!.Name + " · " + s.Name).FirstOrDefaultAsync(ct) : null;
        agent.SiteId = SiteId;
        await db.SaveChangesAsync(ct);
        await interfaces.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await rustDesk.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await chats.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await audit.Compare("Standort", before, target is null ? null : $"{target.Customer?.Name} · {target.Name}").WriteAsync("device.site", agent, target is null ? "nicht zugeordnet" : $"{target.Customer?.Name} · {target.Name}", ct);
        Message = SiteId is null ? "Zuordnung entfernt." : "Standort gespeichert.";
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    /// <summary>Wort, das zum Bestätigen des Entfernens eingetippt werden muss.</summary>
    public const string ConfirmWord = "entfernen";

    /// <summary>Das Wort in der Sprache der Oberfläche. Nur das liest der Benutzer im Dialog.</summary>
    public static string ShownWord => Languages.Texts.Say(ConfirmWord);

    /// <summary>Gilt in der Sprache der Oberfläche und auf Deutsch, das schicken API und ältere Seiten.</summary>
    public static bool Confirms(string? typed) => typed?.Trim() is { } word
        && (string.Equals(word, ConfirmWord, StringComparison.OrdinalIgnoreCase) || string.Equals(word, ShownWord, StringComparison.OrdinalIgnoreCase));

    public double RemovalDeadlineDays => Math.Round(options.Value.RemovalGracePeriod.TotalDays);

    public DateTimeOffset? RemovalDeadline => RemovalState.Deadline(Device, options.Value.RemovalGracePeriod);

    /// <summary>Wie weit das Entfernen mit Deinstallation ist (ab 0.98.0).</summary>
    public RemovalState? Removal => RemovalState.Of(Device);

    public UninstallFailure? RemovalFailure => Device.UninstallFailedUtc is null ? null : UninstallFailure.Parse(Device.UninstallFailureJson);

    /// <summary>Befehl zum Entfernen direkt am Gerät, wenn es über Bastion nicht klappt.</summary>
    public string ManualUninstall
    {
        get
        {
            var os = Device.SmallJson is not null ? Bastion.Server.Customers.InstallTokens.Small : UninstallScripts.Systems.Contains(Device.OsPlatform) ? Device.OsPlatform : "linux";
            return UninstallScripts.OneLiner(os, UninstallScripts.Url(PublicServerUrl.Resolve(options, Request).Url, os), quiet: false);
        }
    }

    /// <summary>Entfernt das Gerät, auf Wunsch mit Deinstallation des Agents.</summary>
    public async Task<IActionResult> OnPostRemoveAsync(Guid id, bool uninstall, string? confirm, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, uninstall ? Permissions.AgentsUninstall : Permissions.DevicesRemoveDevice, track: true, ct);
        if (agent is null) return denied!;
        if (!Confirms(confirm))
        {
            Message = $"Nicht entfernt: Zum Bestätigen „{ShownWord}“ eintippen.";
            return RedirectToPage(new { id, tab = ReturnTab });
        }

        var user = User.Identity?.Name ?? "unbekannt";
        // Ist der Agent schon weg und nur ein Rest geblieben, gibt es nichts mehr zu deinstallieren.
        var gone = UninstallFailure.IsGone(agent);
        if (!uninstall || gone)
        {
            db.Agents.Remove(agent);
            await db.SaveChangesAsync(ct);
            tracker.Abort(id);
            // Nach einer Deinstallation, die nicht zu Ende kam, weiß Bastion nicht sicher, ob der Agent noch da ist.
            var state = RemovalState.Of(agent) is { Key: RemovalState.Failed } failed ? failed.Label : "Agent bleibt installiert";
            await audit.WriteAsync("device.remove", agent, state, ct);
            logger.LogInformation("Gerät {Host} ({AgentId}) entfernt von {User}: {State}", agent.Hostname, id, user, state);
            TempData["Message"] = gone ? $"{agent.Hostname} wurde entfernt."
                : agent.RemovalRequestedUtc is null ? $"{agent.Hostname} wurde entfernt. Der Agent ist noch installiert und meldet sich neu an, solange er läuft."
                : $"{agent.Hostname} wurde entfernt. Ist der Agent noch installiert, meldet er sich neu an.";
            return Redirect("/devices");
        }

        return await UninstallAsync(agent, "", ct);
    }

    /// <summary>„Erneut versuchen“, wenn die Deinstallation nicht geklappt hat (ab 0.98.0).</summary>
    public async Task<IActionResult> OnPostRetryUninstallAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AgentsUninstall, track: false, ct);
        if (agent is null) return denied!;
        if (UninstallFailure.IsGone(agent))
        {
            TempData["ActionError"] = "Der Agent ist schon weg, nur ein Rest ist geblieben. Lösche den Eintrag.";
            return RedirectToPage(new { id, tab = ReturnTab });
        }
        if (RemovalState.Of(agent)?.Key == RemovalState.Failed) return await UninstallAsync(agent, "erneut, ", ct);
        TempData["ActionError"] = "Es gibt keine fehlgeschlagene Deinstallation. Lade die Seite neu.";
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    private async Task<IActionResult> UninstallAsync(AgentEntity agent, string note, CancellationToken ct)
    {
        // Vorher festhalten: Ältere Agents bestätigen so schnell, dass der Eintrag danach schon weg sein kann.
        await audit.WriteAsync("device.uninstall", agent, note + (tracker.IsConnected(agent.Id) ? "sofort" : "sobald das Gerät online ist"), ct);
        logger.LogInformation("Gerät {Host} ({AgentId}) zum Entfernen mit Deinstallation vorgemerkt von {User}", agent.Hostname, agent.Id, User.Identity?.Name ?? "unbekannt");
        if (await uninstalls.RequestAsync(agent, ct))
        {
            TempData["Message"] = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.UninstallReportMinVersion)
                ? $"{agent.Hostname} deinstalliert den Agent. Das Gerät verschwindet aus der Liste, sobald der Agent wirklich weg ist."
                : $"{agent.Hostname} deinstalliert den Agent und verschwindet in wenigen Sekunden aus der Liste.";
            return Redirect("/devices");
        }

        Message = "Das Gerät ist offline. Der Agent deinstalliert sich, sobald er sich wieder meldet.";
        return RedirectToPage(new { id = agent.Id, tab = ReturnTab });
    }

    /// <summary>Seite des Kunden oder Standorts, der gerade samt diesem Gerät gelöscht wird, sonst null.</summary>
    public static string? PlaceOf(AgentEntity agent) => agent.Site is not { } site ? null
        : site.Customer?.DeletionRequestedUtc is not null ? $"/customers/{site.CustomerId}" : site.DeletionRequestedUtc is not null ? $"/sites/{site.Id}" : null;

    /// <summary>Hebt ein vorgemerktes Entfernen wieder auf.</summary>
    public async Task<IActionResult> OnPostCancelRemovalAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesRemoveCancel, track: false, ct);
        if (agent is null) return denied!;
        // Sonst bliebe der Kunde oder Standort für immer auf „Wird gelöscht“ stehen.
        var kept = PlaceOf(agent) is not null
            ? "Hier wird der ganze Kunde oder Standort gelöscht. Brich das auf dessen Seite ab, dann bleibt auch dieses Gerät." : null;
        if ((kept ?? await uninstalls.CancelAsync(agent, ct)) is { } problem)
        {
            TempData["ActionError"] = problem;
            return RedirectToPage(new { id, tab = ReturnTab });
        }
        await audit.WriteAsync("device.remove.cancel", agent, ct: ct);
        Message = "Entfernen abgebrochen.";
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    /// <summary>Startet eine Fernwartungssitzung und öffnet die Ansicht.</summary>
    /// <param name="vm">Über „Konsole“ einer Hyper-V-VM geöffnet: Strg+V tippt dann die Zwischenablage.</param>
    public async Task<IActionResult> OnPostRemoteAsync(Guid id, int? monitor, bool vm, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.RemoteView, track: false, ct);
        if (agent is null) return denied!;
        if (!AgentFeatures.HasRemoteDesktop(agent)) return NotFound();
        if (!tracker.IsConnected(id))
        {
            await audit.WriteAsync("remote.start", agent, ct: ct, error: "Das Gerät ist offline.");
            return Shared.OfflineView.Result(this, "Fernwartung", agent.Hostname, id, Url.Page("Details", "Remote", new { id })!, ("monitor", monitor?.ToString()), ("vm", vm ? "true" : null));
        }

        var rule = await remoteRules.AccessAsync(db, agent, ct);
        if (rule.Ask && !RemoteRules.Supports(agent))
        {
            var problem = $"Hier muss der Benutzer am Gerät zustimmen. Fragen kann erst Agent {AgentFeatures.RemoteUnixMinVersion}, installiert ist {agent.AgentVersion}.";
            await audit.WriteAsync("remote.start", agent, ct: ct, error: problem);
            return Shared.OfflineView.Blocked(this, "Fernwartung", agent.Hostname, id, Url.Page("Details", "Remote", new { id })!, problem, ("monitor", monitor?.ToString()), ("vm", vm ? "true" : null));
        }

        var user = User.Identity?.Name ?? "unbekannt";
        var rights = await userAccess.GetAsync(ct);
        var viewOnly = !rights.Has(Permissions.RemoteControl, agent.Site?.CustomerId);
        var session = remoteSessions.Create(id, user, userAccess.UserId, viewOnly, deviceName: agent.Hostname, noDeclutter: rule.Rule.Declutter == false,
            inputLock: !viewOnly && rights.Has(Permissions.RemoteInputLock, agent.Site?.CustomerId), record: rights.Has(Permissions.RemoteRecord, agent.Site?.CustomerId),
            screenshot: rights.Has(Permissions.RemoteScreenshot, agent.Site?.CustomerId), e2e: AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.RemoteSealMinVersion));
        var client = hub.Clients.Group(AgentHub.GroupFor(id));
        // Für Frage und Meldung braucht das Gerät „Bastion Connect“. Hat es das schon, ändert das Angebot nichts.
        if ((rule.Ask || rule.Rule.Notice) && RemoteRules.Supports(agent) && AgentPackageCatalog.RidOf(agent) is { } rid && toolCatalog.Offer(AgentToolCatalog.Connect, rid) is { } tool)
            await client.OfferTools([tool]);
        await client.StartRemoteDesktop(new RemoteDesktopRequest(session.Id, user, viewOnly, await remoteRules.ForUserAsync(db, agent, rule, ct), Sealed: session.Sealed, Deny: session.Deny));
        await audit.WriteAsync("remote.start", agent, (viewOnly ? "nur ansehen" : "mit Steuerung") + (rule.Ask ? ", mit Abfrage" : ""), ct);
        logger.LogInformation("Fernwartung {Session} für {Host} ({AgentId}) gestartet von {User}", session.Id, agent.Hostname, id, user);
        return RedirectToPage("Remote", new { id, session = session.Id, monitor = monitor is >= -1 and < 16 ? monitor : null, vm = vm ? "true" : null });
    }

    /// <summary>Funktionen, für die der Agent dieses Geräts zu alt ist (ab 0.48.0).</summary>
    public IReadOnlyList<AgentFeatures.Feature> MissingFeatures => AgentFeatures.MissingFor(Device);

    /// <summary>Nur dann holt sich der Agent das Update ohne Zutun.</summary>
    public bool AutoUpdate => options.Value.AgentAutoUpdate;

    /// <summary>Angebotene Update-Version, falls eine neuere freigegeben ist oder das Gerät sie testet.</summary>
    /// <summary>Freigegebene Version, auf die das Gerät laut Reihenfolge noch wartet.</summary>
    public string? PlannedUpdate => releases.PlannedFor(Device.Id, Device.AgentVersion, AgentPackageCatalog.RidOf(Device)) is { } plan
        ? $"Update auf {plan.Release.Version} geplant{(plan.Wait.From is { } from ? $" ab {from.ToLocalTime():dd.MM. HH:mm}" : "")}." : null;
    /// <summary>Linux und macOS: Worauf der Umstieg auf den neuen Agent wartet (ab 0.82.0).</summary>
    public AgentSwitchWait SwitchWait => releases.SwitchWait(Device.Id, Device.AgentVersion, AgentPackageCatalog.RidOf(Device));
    public string? PendingUpdate => releases.PendingFor(Device.Id, Device.AgentVersion, AgentPackageCatalog.RidOf(Device));

    /// <summary>Meldung des Agents zu einem gescheiterten Update auf die angebotene Version (ab 0.59.0).</summary>
    public AgentUpdateStatus? FailedUpdate => AgentUpdateStatus.Parse(Device.AgentUpdateJson) is { Failed: true } last && last.Version == PendingUpdate ? last : null;
    /// <summary>Hängendes Update, das auch ein Neustart des Agents nicht gelöst hat (ab 0.68.8).</summary>
    public AgentUpdateStatus? BlockedUpdate => Online ? AgentUpdateStatus.BlockedFor(Device.AgentUpdateJson, Device.AgentVersion, DateTimeOffset.UtcNow) : null;

    public async Task<IActionResult> OnPostContactAsync(Guid id, Guid? contact, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditContact, track: true, ct);
        if (agent is null) return denied!;
        var user = contact is { } uid ? await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct) : null;
        if (contact is not null && user is null) return RedirectToPage(new { id, tab = ReturnTab });
        agent.ContactUserId = user?.Id;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("device.contact", agent,
            user is null ? "kein fester Ansprechpartner" : (user.DisplayName.Length > 0 ? user.DisplayName : user.Username), ct);
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    public async Task<IActionResult> OnPostNotesAsync(Guid id, string? notes, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditNotes, track: false, ct);
        if (agent is null) return denied!;
        var text = (notes ?? "").Trim();
        if (text.Length > 8000) text = text[..8000];
        var updated = await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Notes, text), ct);
        if (updated > 0 && text != agent.Notes) await audit.WriteAsync("device.notes", agent, text.Length == 0 ? "geleert" : "", ct);
        return updated == 0 ? NotFound() : RedirectToPage(new { id, tab = ReturnTab });
    }

    public async Task<IActionResult> OnPostAddTagAsync(Guid id, string? tag, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditTags, track: true, ct);
        if (agent is null) return denied!;
        var added = new List<string>();
        foreach (var t in ParseTags(tag))
        {
            if (agent.Tags.Count >= MaxTags) break;
            if (!agent.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)) { agent.Tags.Add(t); added.Add("+" + t); }
        }
        // Liste neu zuweisen, damit EF die Änderung sicher erkennt.
        agent.Tags = agent.Tags.ToList();
        await db.SaveChangesAsync(ct);
        if (added.Count > 0) await audit.WriteAsync("device.tags", agent, string.Join(", ", added), ct);
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    public async Task<IActionResult> OnPostRemoveTagAsync(Guid id, string? tag, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditTags, track: true, ct);
        if (agent is null) return denied!;
        agent.Tags = agent.Tags.Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)).ToList();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("device.tags", agent, "−" + tag, ct);
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    /// <summary>Tags: durch Komma getrennt, ohne Steuerzeichen, gekürzt.</summary>
    internal static IEnumerable<string> ParseTags(string? input)
        => (input ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => new string(t.Where(c => !char.IsControl(c)).ToArray()).Trim())
            .Where(t => t.Length > 0)
            .Select(t => t.Length > MaxTagLength ? t[..MaxTagLength] : t)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private async Task LoadAsync(AgentEntity agent, CancellationToken ct)
    {
        Device = agent;
        Online = tracker.IsConnected(agent.Id) && agent.LastSeenUtc >= DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var access = await userAccess.GetAsync(ct);
        var customer = agent.SiteId is { } sid ? await db.Sites.Where(s => s.Id == sid).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct) : null;
        May = right => access.Has(right, customer);
        ViewData[RightsView.Customer] = customer;
        CanEdit = access.Has(Permissions.Any.DevicesEdit, customer);
        CanRemove = access.Has(Permissions.Any.DevicesRemove, customer);
        CanUninstall = access.Has(Permissions.AgentsUninstall, customer);
        CanRemote = AgentFeatures.HasRemoteDesktop(agent) && access.Has(Permissions.RemoteView, customer);
        AwaitsDesktop = !CanRemote && agent is { OsPlatform: "linux", SmallJson: null } && access.Has(Permissions.RemoteView, customer);
        CanControl = access.Has(Permissions.RemoteControl, customer);
        Remote = await Gate.SourceAsync(agent, ct);
        await LoadRustDeskAsync(agent, access, customer, ct);
        CanSeeCustomers = access.HasAny(Permissions.CustomersView);
        InheritedTags = [.. (await TagInheritance.LoadAsync(db, "device", [agent.Id], ct))[agent.Id]];
        CanInventory = access.Has(Permissions.Any.DevicesInventory, customer);
        CanPower = access.Has(Permissions.Any.DevicesPower, customer);
        // Bei jedem Windows, auch Home und Server ohne das Feature (ab 0.70.2). Geht etwas nicht, steht der Grund im Fenster.
        var bitLocker = agent.OsPlatform == "windows";
        CanBitLockerKeys = bitLocker && access.Has(Permissions.BitLockerViewKeys, customer);
        CanBitLockerManage = bitLocker && access.Has(Permissions.Any.BitLockerManage, customer);
        HasM365 = await HasM365Async(customer, access, ct);
        CanMessage = access.Has(Permissions.Any.DevicesMessage, customer);
        CanConfigure = access.Has(Permissions.Any.DevicesConfigure, customer);
        CanComputerName = access.Has(Permissions.DevicesComputerName, customer);
        CanMaintenance = access.Has(Permissions.Any.DevicesMaintenance, customer);
        DependsOn = await Shared.DependsOnBox.ForAsync(dependencies, db, agent.Id, agent.DependsOnId, $"/devices/{agent.Id}?handler=DependsOn", CanConfigure, ct);
        if (access.HasGlobal(Permissions.SettingsRemote)) RemoteDialog = Shared.RemoteDialog.ForDevice(agent, await remoteRules.ResolveAsync(db, agent, ct, inherited: true));
        if (access.HasGlobal(Permissions.SettingsAgentui) && (agent.OsPlatform is "windows" or "macos" || agent.OsPlatform == "linux" && AgentFeatures.HasDesktop(agent))) InterfaceDialog = Shared.InterfaceDialog.ForDevice(agent, await interfaces.ResolveAsync(db, agent, ct, inherited: true));
        CanUpdateAgent = access.Has(Permissions.Any.AgentsUpdate, customer);
        CanLog = access.Has(Permissions.AgentsLogView, customer);
        CanBackground = agent.OsPlatform == "windows" && access.Has(Permissions.RemoteBackground, customer);
        CanShell = access.Has(Permissions.RemoteShell, customer);
        CanCommands = agent.OsPlatform is "windows" or "linux" or "macos" && access.Has(Permissions.CommandsRunStart, customer);
        CanEvents = access.Has(Permissions.EventsView, customer);
        CanProcesses = access.Has(Permissions.ProcessesView, customer);
        CanKill = access.Has(Permissions.ProcessesKill, customer);
        CanServices = access.Has(Permissions.ServicesView, customer);
        CanSystem = access.Has(Permissions.Any.ServicesView, customer);
        CanControlServices = access.Has(Permissions.Any.ServicesControl, customer) && Lock(RemoteFunctions.Services) is null;
        CanDeleteServices = access.Has(Permissions.Any.ServicesDelete, customer) && Lock(RemoteFunctions.Services) is null;
        SystemRights = string.Join(' ', Bastion.Server.Queue.SystemOps.All.Select(o => o.Area).Append("sys.drives").Distinct().SelectMany(a => Bastion.Server.Queue.SystemOps.Allowed(a, p => access.Has(p, customer)).Select(op => $"{a}:{op}")));
        AntivirusRights = string.Join(' ', new[] { (Permissions.DefenderConfigure, "set"), (Permissions.DefenderWeakenPause, "pause"), (Permissions.DefenderWeakenRules, "weaken"), (Permissions.DefenderWeakenAllow, "allow"), (Permissions.DefenderManage, "exclude") }.Where(r => access.Has(r.Item1, customer)).Select(r => r.Item2));
        CanAutostart = access.Has(Permissions.Any.AutostartView, customer);
        CanSpeedTest = access.Has(Permissions.Any.DevicesSpeedTest, customer);
        await LoadChecksAsync(agent, access, ct);
        CanFirewall = access.Has(Permissions.FirewallView, customer);
        CanVulnerabilities = access.Has(Permissions.VulnerabilitiesView, customer);
        CanManageVulnerabilities = access.Has(Permissions.Any.VulnerabilitiesManage, customer);
        CanHideEverywhere = access.HasGlobal(Permissions.VulnerabilitiesManageHide);
        CanManageFirewall = access.Has(Permissions.Any.FirewallManage, customer);
        CanSoftware = access.Has(Permissions.SoftwareView, customer);
        CanUninstallSoftware = access.Has(Permissions.SoftwareUninstall, customer);
        CanInstallSoftware = access.Has(Permissions.Any.SoftwareInstall, customer);
        SeesInstalls = CanInstallSoftware || access.Has(Permissions.SoftwareView, customer) || access.Has(Permissions.UpdatesView, customer);
        CanHyperV = access.Has(Permissions.HyperVView, customer);
        CanLogoff = access.Has(Permissions.TerminalLogoff, customer);
        CanControlVms = access.Has(Permissions.Any.HyperVControl, customer);
        CanCheckpoints = access.Has(Permissions.Any.HyperVCheckpoints, customer);
        CanControlContainers = access.Has(Permissions.Any.DockerControl, customer);
        CanProxmox = access.Has(Permissions.ProxmoxView, customer);
        CanControlGuests = access.Has(Permissions.Any.ProxmoxControl, customer);
        CanPveSnapshots = access.Has(Permissions.Any.ProxmoxSnapshots, customer);
        await LoadVmAsync(customer, ct);
        CanPveConsole = access.Has(Permissions.ProxmoxConsole, customer) && Lock(RemoteFunctions.Console) is null;
        CanHyperVConsole = access.Has(Permissions.HyperVConsole, customer) && Lock(RemoteFunctions.Console) is null;
        CanLocalUsers = access.Has(Permissions.LocalUsersView, customer);
        CanLocalGroups = LocalGroups.LocalGroupService.MinVersion(agent.OsPlatform) is not null && access.Has(Permissions.Any.LocalGroupsManage, customer)
            && !await db.LocalGroupStates.AnyAsync(s => s.AgentId == agent.Id && s.State == GroupStates.DomainController, ct);
        // Auch ohne Regel, sonst ließe sich im Reiter keine festlegen (ab 0.70.2).
        CanAdminAccount = agent.OsPlatform is "windows" or "linux" or "macos" && (access.Has(Permissions.Any.AdminPasswordsView, customer) || access.Has(Permissions.Any.AdminPasswordsRotate, customer));
        if (CanAdminAccount) AdminAccountRule = (await passwordRules.ForAsync(db, agent.Id, ct)).From;
        if (access.HasGlobal(Permissions.SettingsPasswords))
            PasswordRuleDialog = new(AdminPasswords.PasswordRules.Device, agent.Id, agent.Hostname, passwordRules.Own(AdminPasswords.PasswordRules.Device, agent.Id), await passwordRules.ForAsync(db, agent.Id, ct, inherited: true), $"/devices/{agent.Id}");
        CanUserPassword = access.Has(Permissions.Any.LocalUsersPassword, customer);
        CanManageUsers = access.Has(Permissions.Any.LocalUsersManage, customer);
        CanUpdates = access.Has(Permissions.UpdatesView, customer);
        LoadDirectoryRights(access, customer);
        CanInstallUpdates = access.Has(Permissions.UpdatesInstallNow, customer);
        CanTunnel = access.Has(Permissions.RemoteTunnel, customer);
        CanVpnDevice = access.Has(Permissions.Any.VpnDevice, customer);
        CanVpnNetwork = access.Has(Permissions.Any.VpnNetwork, customer);
        CanRegistry = access.Has(Permissions.RegistryView, customer);
        CanFiles = access.Has(Permissions.FilesView, customer);
        CanAskAi = aiStore.Ready && access.HasAny(Permissions.AiChat);
        CanChat = access.Has(Permissions.ChatView, customer);
        CanEditFiles = access.Has(Permissions.Any.FilesEdit, customer);
        CanConfigBackup = ConfigBackups.Supports(agent) && access.Has(Permissions.Any.ConfigBackup, customer);
        if (CanRemove && ConfigBackups.Supports(agent)) ConfigBackupCount = await db.ConfigBackups.CountAsync(b => b.AgentId == agent.Id, ct);
        Restrict(agent);
        try
        {
            Network = string.IsNullOrEmpty(agent.NetworkJson) ? []
                : System.Text.Json.JsonSerializer.Deserialize<List<NetworkAdapterDto>>(agent.NetworkJson) ?? [];
        }
        catch (System.Text.Json.JsonException) { Network = []; }
        try
        {
            Hardware = string.IsNullOrEmpty(agent.HardwareJson) ? null
                : System.Text.Json.JsonSerializer.Deserialize<HardwareDto>(agent.HardwareJson, System.Text.Json.JsonSerializerOptions.Web);
        }
        catch (System.Text.Json.JsonException) { Hardware = null; }
        var allSites = await SiteOption.LoadAsync(db, ct);
        CurrentSite = allSites.FirstOrDefault(s => s.SiteId == agent.SiteId);
        Maintenances = Maintenance.For(agent, agent.Site, agent.Site?.Customer, DateTimeOffset.UtcNow);
        SetupFrom = Commissioning.Origin(agent.Site, agent.Site?.Customer);
        State = DeviceState.For(agent, Online, Maintenances.Count > 0 || SetupFrom is not null, DateTimeOffset.UtcNow, offline.Current);
        // Zugeordnete Geräte wechseln hier nur innerhalb ihres Kunden (ab 0.64.0), zu einem anderen führt „Zu anderem Kunden verschieben“.
        // Ohne Zuordnung stehen alle Standorte zur Wahl, bei deren Kunden der Benutzer Geräte bearbeiten darf.
        SiteOptions = allSites.Where(s => CurrentSite is { } site ? s.CustomerId == site.CustomerId : access.Has(Permissions.DevicesEditSite, s.CustomerId)).ToList();
        if (CanRemove && agent.OsPlatform == "windows") StoredBitLockerKeys = await db.BitLockerKeys.CountAsync(k => k.AgentId == agent.Id && k.Secret != null, ct);
        if (agent.OsPlatform == "windows")
            SuspendedDrives = await db.BitLockerKeys.Where(k => k.AgentId == agent.Id && k.Current && k.State == BitLockerStates.Suspended).Select(k => k.Drive).Distinct().OrderBy(d => d).ToListAsync(ct);
        if (CanPower && !Online) await LoadWakeHelpersAsync(agent, allSites, ct);

        var now = DateTimeOffset.UtcNow;
        var from = now - TimeSpan.FromHours(Math.Max((window.Days + 1) * 24, window.Hours));
        Zone = zones.For(agent);
        ShowsAvailability = May(Permissions.DevicesViewUptime) && availability.Shows(agent);
        var intervals = await AvailabilityLog.Since(db, from)
            .Where(a => ShowsAvailability && a.AgentId == agent.Id)
            .Select(a => new { a.StartUtc, a.EndUtc, a.EndKind })
            .ToListAsync(ct);
        // Was die Aufbewahrung schon gelöscht hat, war nicht offline, es ist nur nicht mehr bekannt.
        var known = retention.Limit(LogRetention.Availability, now) is { } kept && kept > agent.CreatedUtc ? kept : agent.CreatedUtc;
        Availability = AvailabilityReport.Build(intervals.Select(i => (i.StartUtc, i.EndUtc, i.EndKind)), known, now, TimeZoneInfo.Local, window.Days, window.Hours, (await MaintenanceLog.ForAsync(db, db.Agents.Where(a => a.Id == agent.Id), from, ct))[agent.Id]);

        try
        {
            Drives = string.IsNullOrEmpty(agent.DrivesJson) ? []
                : System.Text.Json.JsonSerializer.Deserialize<List<DriveDto>>(agent.DrivesJson) ?? [];
        }
        catch (System.Text.Json.JsonException) { Drives = []; }
        try
        {
            Health = string.IsNullOrEmpty(agent.HealthJson) ? null : System.Text.Json.JsonSerializer.Deserialize<AgentHealthDto>(agent.HealthJson);
        }
        catch (System.Text.Json.JsonException) { Health = null; }
        ServerRoles = await Bastion.Server.ServerRoles.ServerRoleBook.ForAsync(db, agent, p => access.Has(p, customer), ct);
        var directory = await db.AgentSnapshots.AsNoTracking().Where(x => x.AgentId == agent.Id && (x.Kind == AdKinds.Base || x.Kind == AdKinds.GpoResult)).Select(x => x.Kind).ToListAsync(ct);
        (HasDirectory, HasGpoResult) = (CanAd && directory.Contains(AdKinds.Base), directory.Contains(AdKinds.GpoResult));

        var users = await db.Users.AsNoTracking().Where(u => !u.Disabled || u.Id == agent.ContactUserId)
            .OrderBy(u => u.DisplayName == "" ? u.Username : u.DisplayName)
            .Select(u => new { u.Id, u.Username, u.DisplayName }).ToListAsync(ct);
        ContactOptions = users.Select(u => (u.Id, u.DisplayName.Length > 0 ? u.DisplayName : u.Username)).ToList();
        ContactName = ContactOptions.FirstOrDefault(u => u.Id == agent.ContactUserId).Name;
    }

    /// <summary>
    /// Beim kleinen Agent in Go (ab 0.81.0) bleibt nur übrig, was er auf diesem System auch kann. Der Rest erscheint gar nicht erst, statt nach dem
    /// Klick zu scheitern.
    /// </summary>
    private void Restrict(AgentEntity agent)
    {
        if (agent.SmallJson is null) return;
        bool Can(string kind) => SmallAgents.Can(agent, kind);
        bool Channel(string kind) => SmallAgents.HasChannel(agent, kind);
        var tunnel = Channel(RemoteChannelKinds.Tunnel);
        CanCommands = CanCommands && Can(AgentActions.ScriptRun);
        (CanShell, CanFiles, CanEditFiles) = (CanShell && Channel(RemoteChannelKinds.Shell), CanFiles && Channel(RemoteChannelKinds.Files), CanEditFiles && Channel(RemoteChannelKinds.Files));
        (CanTunnel, CanVpnDevice, CanVpnNetwork) = (CanTunnel && tunnel, CanVpnDevice && Channel(RemoteChannelKinds.Net), CanVpnNetwork && Channel(RemoteChannelKinds.Net));
        (CanInventory, CanMessage, CanLog, CanPower) = (CanInventory, CanMessage && Can(AgentActions.Message), CanLog && Can(AgentActions.Log), CanPower && Can(AgentActions.Restart));
        (CanProcesses, CanKill) = (CanProcesses && Can(AgentActions.Processes), CanKill && Can(AgentActions.ProcessKill));
        CanSystem = CanSystem && Can(AgentActions.Services);
        (CanServices, CanControlServices, CanDeleteServices) = (CanServices && Can(AgentActions.Services), CanControlServices && Can(AgentActions.ServiceControl), false);
        (CanSoftware, CanUninstallSoftware, CanInstallSoftware) = (CanSoftware && Can(AgentActions.Software), CanUninstallSoftware && Can(AgentActions.SoftwareUninstall), CanInstallSoftware && Can(AgentActions.AppSearch));
        (CanUpdates, CanInstallUpdates) = (CanUpdates && Can(AgentActions.Updates), CanInstallUpdates && Can(AgentActions.UpdateAction));
        SeesInstalls = SeesInstalls && Can(AgentActions.UpdateAction);
        (CanLocalUsers, CanManageUsers, CanUserPassword) = (CanLocalUsers && Can(AgentActions.LocalUsers), CanManageUsers && Can(AgentActions.LocalUserAction), CanUserPassword && Can(AgentActions.LocalUserAction));
        (CanSpeedTest, CanAutostart, CanComputerName) = (CanSpeedTest && Can(AgentActions.SpeedTest), CanAutostart && Can(AgentActions.Autostart), CanComputerName && Can(AgentActions.ComputerName));
        if (!Can(AgentActions.SystemAction)) SystemRights = "";
        if (CanConfigBackup) SystemRights = $"{SystemRights} {SystemAreas.FirewallHistory}:config".Trim();
        CanHyperV = CanProxmox = CanFirewall = false;
        if (!SmallAgents.Measures(agent.SmallJson)) CanChecks = CanEditChecks = false;
        if (!Vulnerabilities.VulnMatcher.Covers(agent)) CanVulnerabilities = CanManageVulnerabilities = false;
        CanAdminAccount = CanLocalGroups = CanChat = CanBackground = CanEvents = CanRegistry = false;
        (InterfaceDialog, PasswordRuleDialog) = (null, null);
    }

    /// <summary>„seit 6 Stunden“. Ist das Gerät nicht verbunden, läuft es womöglich nicht mehr: dann, wie lange es bis zum letzten Kontakt lief.</summary>
    public string UpSince(DateTimeOffset boot) => UpText(boot, Online ? null : Device.ShutdownUtc ?? Device.LastSeenUtc, Device.ShutdownKind == ShutdownKind.Shutdown);

    internal static string UpText(DateTimeOffset boot, DateTimeOffset? end, bool down)
        => end is not { } last ? Ago(boot).Replace("vor ", "seit ") : last <= boot ? "Gerät ist offline" : down ? $"lief {HoursMinutes(last - boot)}, dann heruntergefahren" : $"lief beim letzten Kontakt seit {HoursMinutes(last - boot)}";

    /// <summary>"vor 57 Sekunden", "vor 3 Minuten", …</summary>
    public static string Ago(DateTimeOffset? time)
    {
        if (time is null) return "nie";
        var d = DateTimeOffset.UtcNow - time.Value;
        if (d < TimeSpan.FromSeconds(5)) return "gerade eben";
        if (d < TimeSpan.FromMinutes(1)) return $"vor {(int)d.TotalSeconds} Sekunden";
        if (d < TimeSpan.FromHours(1)) return (int)d.TotalMinutes == 1 ? "vor 1 Minute" : $"vor {(int)d.TotalMinutes} Minuten";
        if (d < TimeSpan.FromDays(1)) return (int)d.TotalHours == 1 ? "vor 1 Stunde" : $"vor {(int)d.TotalHours} Stunden";
        return (int)d.TotalDays == 1 ? "vor 1 Tag" : $"vor {(int)d.TotalDays} Tagen";
    }

    private static readonly string[] WeekDays = ["Sonntag", "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag"];
    private static readonly string[] Months = ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];

    /// <summary>"Mittwoch, 9. Dezember 2026" – ohne Abhängigkeit von installierten Kulturdaten.</summary>
    public static string LongDate(DateOnly d) => $"{WeekDays[(int)d.DayOfWeek]}, {d.Day}. {Months[d.Month - 1]} {d.Year}";

    /// <summary>"Mi., 09.12."</summary>
    public static string ShortDate(DateOnly d) => $"{WeekDays[(int)d.DayOfWeek][..2]}., {d:dd.MM.}";

    public static string HoursMinutes(TimeSpan t)
    {
        t = TimeSpan.FromMinutes(Math.Round(t.TotalMinutes));
        return t.TotalHours >= 1
            ? (t.Minutes == 0 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalHours} h {t.Minutes} min")
            : $"{(int)t.TotalMinutes} min";
    }

    private static string Percent(double p) => p.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',') + " %";

    /// <summary>Hinweis beim Darüberfahren über einen Tagesbalken: "Mo., 07.12. · 100 % · 24 h online · 10 min Ausfall".</summary>
    public static string DayTip(AvailabilityReport.Day day)
    {
        var (down, care) = ($"{HoursMinutes(day.DownTime)} heruntergefahren", $"{HoursMinutes(day.CareTime)} in Wartung nicht verbunden");
        if (day.Percent is not { } p) return $"{ShortDate(day.Date)} · {(day.DownTime > TimeSpan.Zero ? down : day.CareTime > TimeSpan.Zero ? care : "keine Daten")}";
        var tip = $"{ShortDate(day.Date)} · {Percent(p)} · {HoursMinutes(day.OnlineTime)} online";
        if (day.OfflineTime >= TimeSpan.FromMinutes(1)) tip += $" · {HoursMinutes(day.OfflineTime)} Ausfall";
        if (day.DownTime >= TimeSpan.FromMinutes(1)) tip += " · " + down;
        if (day.CareTime >= TimeSpan.FromMinutes(1)) tip += " · " + care;
        return tip;
    }

    /// <summary>Hinweis für einen Abschnitt der Zeitleiste: Status, Von–Bis (Ortszeit) und Dauer, je eine Zeile.</summary>
    public static string SegmentTip(AvailabilityReport.Segment seg, TimeZoneInfo zone, bool dated = false)
    {
        var status = seg.Down ? "Heruntergefahren" : seg.Care ? "Offline im Wartungsmodus" : seg.Online switch { true => "Online", false => "Offline", null => "Keine Daten" };
        string T(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).ToString(dated ? "dd.MM., HH:mm" : "HH:mm");
        return $"{status}\n{T(seg.Start)} – {T(seg.End)}\n{HoursMinutes(seg.End - seg.Start)}";
    }

    /// <summary>Eingeschaltete Paketquellen aus Erweiterungen für die Skripte der Reiter „Software“ und „Updates“.</summary>
    public string SourcesJson => Texts.Json(extensions.Sources);

    /// <summary>Abschnitt für js/timeline.js, mit echten Zeitpunkten, weil sich die Leiste zoomen lässt.</summary>
    /// <summary>„Jetzt“ und der Anfang der Leiste rücken nur jede Minute weiter. Sonst wäre die Leiste bei jedem Aktualisieren im Hintergrund eine andere.</summary>
    private long Moment(DateTimeOffset t)
    {
        var ms = t.ToUnixTimeMilliseconds();
        return t == Availability.Now || t == Availability.Now - TimeSpan.FromHours(window.Hours) ? (ms + 59_999) / 60_000 * 60_000 : ms;
    }

    private object TimelinePart(AvailabilityReport.Segment seg, bool dated) => new
    {
        from = Moment(seg.Start),
        to = Moment(seg.End),
        cls = seg.Down ? "down" : seg.Care ? "care" : seg.Online switch { true => "good", false => "bad", null => "none" },
        tip = SegmentTip(seg, TimeZoneInfo.Local, dated),
    };

    public string RecentJson() => System.Text.Json.JsonSerializer.Serialize(new
    {
        from = Moment(Availability.Now - TimeSpan.FromHours(window.Hours)),
        to = Moment(Availability.Now),
        segments = Availability.Recent.Select(s => TimelinePart(s, window.Hours > 24)),
    });

    /// <summary>Tagesdetails als JSON für den Dialog beim Klick auf einen Tagesbalken.</summary>
    public string DayDetailsJson()
    {
        string L(DateTimeOffset t) => t.ToLocalTime().ToString("dd.MM., HH:mm");
        var days = Availability.DayBars.Select(day => new
        {
            title = LongDate(day.Date),
            shortTitle = ShortDate(day.Date),
            percent = day.Percent is { } p ? p.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',') + " %" : null,
            online = day.Percent is null ? null : HoursMinutes(day.OnlineTime),
            down = day.DownTime >= TimeSpan.FromMinutes(1) ? HoursMinutes(day.DownTime) : null,
            care = day.CareTime >= TimeSpan.FromMinutes(1) ? HoursMinutes(day.CareTime) : null,
            cls = day.Class,
            from = day.Segments[0].Start.ToUnixTimeMilliseconds(),
            to = day.Segments[^1].End.ToUnixTimeMilliseconds(),
            segments = day.Segments.Select(s => TimelinePart(s, false)),
            outages = day.Outages.Select(o => new
            {
                from = o.Start.ToUnixTimeMilliseconds(),
                to = Moment(o.End ?? Availability.Now),
                text = $"{L(o.Start)} – {(o.End is { } e ? L(e) : "jetzt")}",
                duration = Duration(o.Duration) + (o.End is null ? ", dauert an" : ""),
            }),
        });
        return System.Text.Json.JsonSerializer.Serialize(days);
    }

    public static string Duration(TimeSpan d)
        => d.TotalDays >= 1 ? $"{(int)d.TotalDays} d {d.Hours} h"
         : d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes} min"
         : $"{Math.Max(1, (int)d.TotalMinutes)} min";
}
