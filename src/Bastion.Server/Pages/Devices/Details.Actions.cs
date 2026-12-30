using Bastion.Server.Customers;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Aktionen aus dem „…“-Menü der Geräteseite. Jede hat ihr eigenes Recht und einen Protokolleintrag.</summary>
public sealed partial class DetailsModel
{
    public bool CanInventory { get; private set; }
    public bool CanPower { get; private set; }
    public bool CanMessage { get; private set; }
    public bool CanConfigure { get; private set; }
    public bool CanComputerName { get; private set; }
    /// <summary>Zeitzone des Geräts umstellen.</summary>
    public bool CanSetClock => CanConfigure && SmallAgents.Can(Device, AgentActions.TimeZone);
    public bool CanMaintenance { get; private set; }
    public bool CanUpdateAgent { get; private set; }
    public bool CanLog { get; private set; }
    public bool CanBackground { get; private set; }
    public bool CanShell { get; private set; }
    /// <summary>KI-Befehle an diesem Gerät ausführen (ab 0.96.0).</summary>
    public bool CanCommands { get; private set; }
    public bool CanFiles { get; private set; }
    /// <summary>„KI fragen“ zu diesem Gerät (ab 0.113.0).</summary>
    public bool CanAskAi { get; private set; }
    public bool CanChat { get; private set; }
    public bool CanEditFiles { get; private set; }

    /// <summary>Öffnet den Dateibrowser im eigenen Fenster (ohne „Dateien bearbeiten“ nur lesend).</summary>
    /// <param name="account">Angemeldeter Benutzer, mit dessen Rechten er läuft (nur Windows). Leer = Dienst.</param>
    public async Task<IActionResult> OnPostFilesAsync(Guid id, string? account, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.FilesView, track: false, ct);
        if (agent is null) return denied!;
        account = account?.Trim() is { Length: > 0 and <= 256 } name ? name : null;
        if (account is not null)
        {
            if (!(await userAccess.GetAsync(ct)).Has(Permissions.FilesSession, agent.Site?.CustomerId)) return Forbid();
            if (!FilesModel.HasSessions(agent)) return BadRequest();
        }
        var details = account is null ? "" : $"als {account}";
        if (!tracker.IsConnected(id))
        {
            await audit.WriteAsync("files.start", agent, details, ct, "Das Gerät ist offline.");
            return Shared.OfflineView.Result(this, "Dateibrowser", agent.Hostname, id, Url.Page("Details", "Files", new { id })!, ("account", account));
        }
        var rights = FileRights.Of(await userAccess.GetAsync(ct), agent.Site?.CustomerId);
        var readOnly = FileRights.ReadOnly(rights);
        var option = account is null ? null : RemoteFilesProtocol.UserOption(account);
        var session = remoteSessions.Create(id, CurrentUser, userAccess.UserId, readOnly, RemoteChannelKinds.Files, agent.Hostname, option, files: rights);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(session.Id, RemoteChannelKinds.Files, CurrentUser, option));
        await audit.WriteAsync("files.start", agent, string.Join(", ", new[] { details, readOnly ? "nur lesen" : "" }.Where(d => d.Length > 0)), ct);
        return RedirectToPage("Files", new { id, session = session.Id });
    }
    public IReadOnlyList<NetworkAdapterDto> Network { get; private set; } = [];
    /// <summary>Hardware aus der Inventarisierung (ab 0.21.0), null bei älteren Agents.</summary>
    public HardwareDto? Hardware { get; private set; }

    /// <summary>Gibt es überhaupt etwas im „…“-Menü?</summary>
    public bool HasMenu => CanAskAi || CanRemove || CanInventory || CanPower || CanMessage || CanComputerName || CanConfigure || CanMaintenance || CanUpdateAgent || CanLog || CanEdit || CanBitLocker || CanRustDeskManage || CanRustDeskPasswords;

    public static readonly (string Value, string Label)[] DeviceTypes =
        [("", "Automatisch erkennen"), ("Server", "Server"), ("Workstation", "Workstation"), (NetworkDevices.NetworkDeviceKinds.AgentClass, NetworkDevices.NetworkDeviceKinds.AgentClass)];

    /// <summary>Gängige Zeitzonen (IANA).</summary>
    public static readonly string[] TimeZones =
    [
        "Europe/Berlin", "Europe/Vienna", "Europe/Zurich", "Europe/London", "Europe/Dublin", "Europe/Lisbon",
        "Europe/Paris", "Europe/Amsterdam", "Europe/Brussels", "Europe/Luxembourg", "Europe/Copenhagen", "Europe/Stockholm",
        "Europe/Oslo", "Europe/Helsinki", "Europe/Warsaw", "Europe/Prague", "Europe/Budapest", "Europe/Rome", "Europe/Madrid",
        "Europe/Athens", "Europe/Istanbul", "Europe/Kiev", "Europe/Moscow", "UTC", "America/New_York", "America/Chicago",
        "America/Denver", "America/Los_Angeles", "America/Sao_Paulo", "Asia/Dubai", "Asia/Kolkata", "Asia/Shanghai",
        "Asia/Tokyo", "Asia/Singapore", "Australia/Sydney", "Pacific/Auckland",
    ];

    /// <summary>Was die Auswahl vorgibt: die Zone des Geräts, auch wenn sie nicht zu den gängigen gehört.</summary>
    public string? DeviceTimeZoneIana => Bastion.Server.Assignments.ZoneNames.Of(Device.TimeZone);

    private string CurrentUser => User.Identity?.Name ?? "unbekannt";

    private IActionResult Done(Guid id, AgentActionResult result)
    {
        if (result.Ok) Message = result.Message;
        else TempData["ActionError"] = result.Message;
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    /// <summary>Meldung auf der Seite und Eintrag im Activity Feed für eine Aktion, die gar nicht erst starten konnte.</summary>
    private async Task<IActionResult> FailedAsync(string action, AgentEntity agent, string message, CancellationToken ct)
    {
        await audit.WriteAsync(action, agent, ct: ct, error: message);
        return Done(agent.Id, new(false, message));
    }

    public async Task<IActionResult> OnPostInventoryAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesInventoryFull, track: false, ct);
        if (agent is null) return denied!;
        // Vormerken ist hier nicht nötig: Nach jedem Verbinden inventarisiert der Agent von selbst.
        if (!tracker.IsConnected(id)) return new JsonResult(new { ok = true, waiting = true, message = "Das Gerät ist offline. Sobald es sich meldet, inventarisiert es sich von selbst.", at = agent.LastInventoryUtc });
        await hub.RequestInventoryAsync(tracker, id);
        await audit.WriteAsync("device.inventory", agent, ct: ct);
        return new JsonResult(new { ok = true, message = "Inventarisierung angefordert.", at = agent.LastInventoryUtc });
    }

    /// <summary>Zeitpunkt des letzten Inventars; die Seite wartet damit auf das angeforderte.</summary>
    public async Task<IActionResult> OnGetInventoryStateAsync(Guid id, CancellationToken ct)
    {
        // Vor dem Zeitpunkt gelesen: Sonst sähe ein eben fertiger Lauf aus wie ein ausgefallener.
        var phase = tracker.InventoryPhaseOf(id, DateTimeOffset.UtcNow);
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesView, track: false, ct);
        return agent is null ? denied! : new JsonResult(new { at = agent.LastInventoryUtc, online = tracker.IsConnected(id), state = PhaseKey(phase) });
    }

    public async Task<IActionResult> OnPostPowerAsync(Guid id, string? mode, int delay, string? message, CancellationToken ct)
    {
        var restart = mode != "shutdown";
        var permission = restart ? Permissions.DevicesPowerRestart : Permissions.DevicesPowerShutdown;
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        delay = Math.Clamp(delay, 0, 24 * 3600);
        var args = new Dictionary<string, string> { ["delay"] = delay.ToString() };
        if (!string.IsNullOrWhiteSpace(message)) args["message"] = message.Trim();
        return Done(id, await deviceActions.RunAsync(agent, permission, restart ? AgentActions.Restart : AgentActions.Shutdown, args, restart ? "device.restart" : "device.shutdown", delay > 0 ? $"in {delay} s" : "sofort", ct));
    }

    public async Task<IActionResult> OnPostScheduleRestartAsync(Guid id, DateTime? when, string? message, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesPowerSchedule, track: true, ct);
        if (agent is null) return denied!;
        if (when is null) return Done(id, new(false, "Bitte Datum und Uhrzeit wählen."));
        var zone = await ZoneAsync(id, ct);
        var utc = Bastion.Server.Assignments.ScheduleZones.ToUtc(when.Value, zone.Zone);
        if (utc < DateTimeOffset.UtcNow.AddMinutes(1)) return Done(id, new(false, "Der Zeitpunkt muss in der Zukunft liegen."));
        if (utc > DateTimeOffset.UtcNow.AddDays(60)) return Done(id, new(false, "Höchstens 60 Tage im Voraus."));
        agent.ScheduledRestartUtc = utc;
        agent.ScheduledRestartBy = CurrentUser;
        agent.ScheduledRestartMessage = string.IsNullOrWhiteSpace(message) ? null : message.Trim()[..Math.Min(message.Trim().Length, 500)];
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("device.restart.schedule", agent, Text(utc), ct);
        return Done(id, new(true, $"Neustart für {Text(utc)} geplant. Angemeldete Benutzer werden {ScheduledRestartService.WarningSeconds / 60} Minuten vorher gewarnt."));

        // Zeiten zeigt Bastion überall in seiner eigenen Zeitzone. Weicht die eingegebene ab, steht sie dabei.
        string Text(DateTimeOffset t) => $"{t.ToLocalTime():dd.MM.yyyy HH:mm}" + (zone.Differs ? $" ({TimeZoneInfo.ConvertTime(t, zone.Zone):dd.MM. HH:mm} {zone.Label})" : "");
    }

    private async Task<Bastion.Server.Assignments.ScheduleZone> ZoneAsync(Guid id, CancellationToken ct)
        => zones.For(await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).FirstAsync(a => a.Id == id, ct));

    public async Task<IActionResult> OnPostCancelRestartAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesPowerSchedule, track: true, ct);
        if (agent is null) return denied!;
        agent.ScheduledRestartUtc = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("device.restart.cancel", agent, ct: ct);
        return Done(id, new(true, "Geplanter Neustart abgebrochen."));
    }

    /// <summary>
    /// Wake-on-LAN: Ein anderes Gerät, das online ist, sendet das Weckpaket. Ohne Auswahl wie bisher automatisch
    /// (Geräte am selben Standort, sonst mit derselben öffentlichen IP), mit Auswahl über das gewählte Gerät, auch von
    /// einem anderen Standort desselben Kunden. Dann geht das Paket zusätzlich gerichtet an die letzten IPs des Zielgeräts.
    /// </summary>
    public async Task<IActionResult> OnPostWakeAsync(Guid id, Guid? via, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesPowerWake, track: false, ct);
        if (agent is null) return denied!;
        List<NetworkAdapterDto> nics;
        try { nics = string.IsNullOrEmpty(agent.NetworkJson) ? [] : System.Text.Json.JsonSerializer.Deserialize<List<NetworkAdapterDto>>(agent.NetworkJson) ?? []; }
        catch (System.Text.Json.JsonException) { nics = []; }
        var macs = string.Join(',', nics.Select(n => n.Mac).Distinct());
        if (macs.Length == 0) return await FailedAsync("device.wol", agent, "Keine MAC-Adresse bekannt. Der Agent meldet sie ab Version 0.9.0 beim Inventar.", ct);
        var ips = string.Join(',', nics.SelectMany(n => n.IPv4).Where(DeviceOverview.IsPrivateV4).Distinct().Take(8));

        List<(Guid Id, string Hostname)> helpers;
        if (via is { } chosen)
        {
            // Nur Geräte desselben Kunden (oder derselben öffentlichen IP), die online sind, wie im Dialog angeboten.
            var customer = agent.Site?.CustomerId;
            var helper = await db.Agents.AsNoTracking().Include(a => a.Site)
                .Where(a => a.Id == chosen && a.Id != id && ((customer != null && a.Site != null && a.Site.CustomerId == customer) || (agent.LastRemoteIp != null && a.LastRemoteIp == agent.LastRemoteIp)))
                .Select(a => new { a.Id, a.Hostname }).FirstOrDefaultAsync(ct);
            if (helper is null) return await FailedAsync("device.wol", agent, "Das gewählte Gerät darf das Weckpaket nicht senden.", ct);
            if (!tracker.IsConnected(helper.Id)) return await FailedAsync("device.wol", agent, $"„{helper.Hostname}“ ist gerade offline.", ct);
            helpers = [(helper.Id, helper.Hostname)];
        }
        else
        {
            var candidates = await db.Agents.AsNoTracking()
                .Where(a => a.Id != id && ((agent.SiteId != null && a.SiteId == agent.SiteId) || (agent.LastRemoteIp != null && a.LastRemoteIp == agent.LastRemoteIp)))
                .OrderByDescending(a => a.SiteId == agent.SiteId)
                .Select(a => new { a.Id, a.Hostname })
                .ToListAsync(ct);
            helpers = candidates.Where(c => tracker.IsConnected(c.Id)).Take(3).Select(c => (c.Id, c.Hostname)).ToList();
            if (helpers.Count == 0)
                return await FailedAsync("device.wol", agent, "Kein anderes Gerät am selben Standort oder im selben Netz ist online. Wähle im Dialog ein Gerät an einem anderen Standort.", ct);
        }

        var sentBy = new List<string>();
        foreach (var helper in helpers)
        {
            var args = new Dictionary<string, string> { ["macs"] = macs };
            if (via is not null && ips.Length > 0) args["ips"] = ips;
            var result = await actions.RunAsync(helper.Id, AgentActions.WakeOnLan, args, CurrentUser, ct);
            if (result.Ok) sentBy.Add(helper.Hostname);
        }
        if (sentBy.Count == 0) return await FailedAsync("device.wol", agent, "Das Weckpaket ließ sich nicht senden. Sind die Agents aktuell?", ct);
        await audit.WriteAsync("device.wol", agent, $"über {string.Join(", ", sentBy)}", ct);
        return Done(id, new(true, $"Weckpaket über {string.Join(", ", sentBy)} gesendet. Wake-on-LAN muss im BIOS bzw. an der Netzwerkkarte aktiv sein."
            + (via is not null ? " Über Standortgrenzen hinweg muss der Router gerichtete Broadcasts weiterleiten." : "")));
    }

    public async Task<IActionResult> OnPostAgentUpdateAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AgentsUpdateInstall, track: false, ct);
        if (agent is null) return denied!;
        Device = agent;
        if (!options.Value.AgentAutoUpdate) return Done(id, new(false, "Agent-Updates sind auf dem Server abgeschaltet (BASTION_AGENT_AUTO_UPDATE)."));
        if (PendingUpdate is null) return Done(id, new(true, $"Der Agent ist aktuell ({agent.AgentVersion})."));
        if (!tracker.IsConnected(id)) return await FailedAsync("agent.update", agent, "Das Gerät ist offline. Es aktualisiert sich beim nächsten Verbinden von selbst.", ct);
        // Ein hängender Agent nimmt kein Angebot an. Nach dem Neustart bekommt er es von selbst.
        if (AgentUpdateStatus.StuckFor(agent, DateTimeOffset.UtcNow) is not null)
        {
            await audit.WriteAsync("agent.update", agent, $"{agent.AgentVersion} → {PendingUpdate}", ct);
            restarts.Start(agent, userAccess.UserId, CurrentUser, HttpContext.Connection.RemoteIpAddress?.ToString());
            return Done(id, new(true, $"Das letzte Update hängt. Bastion startet den Agent neu, danach versucht er es mit {PendingUpdate} noch einmal."));
        }
        // Ohne passendes Paket löst das nächste Inventar das Angebot aus.
        if (!await offers.PushAsync(agent)) await hub.RequestInventoryAsync(tracker, id);
        await audit.WriteAsync("agent.update", agent, $"{agent.AgentVersion} → {PendingUpdate}", ct);
        return Done(id, new(true, $"Update auf {PendingUpdate} angefordert. Der Agent testet die neue Version neben der alten, startet danach neu und ist kurz offline."));
    }

    /// <summary>„Zurückstellen“ (ab 0.82.0): Linux und macOS wechseln auf den bisherigen .NET-Agent und bleiben dort.</summary>
    public async Task<IActionResult> OnPostAgentOldAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AgentsUpdateSwitch, track: false, ct);
        if (agent is null) return denied!;
        if (agent.OldAgentVersion is not { } old) return await FailedAsync("agent.old", agent, "Der bisherige Agent liegt auf diesem Gerät nicht mehr.", ct);
        if (!tracker.IsConnected(id)) return await FailedAsync("agent.old", agent, "Das Gerät ist offline.", ct);
        var result = await actions.RunAsync(id, AgentActions.OldAgent, new Dictionary<string, string>(), CurrentUser, ct);
        if (!result.Ok) return await FailedAsync("agent.old", agent, result.Message, ct);
        // Erst danach: Sonst bliebe ein Gerät ohne Updates, das gar nicht gewechselt hat.
        await switches.SetAsync(db, [id], AgentSwitch.Old, CancellationToken.None);
        await audit.WriteAsync("agent.old", agent, $"{agent.AgentVersion} → {old}", CancellationToken.None);
        return Done(id, new(true, $"Das Gerät wechselt zurück auf Agent {old} und ist kurz offline. Es bleibt dabei, bis du es wieder umstellst."));
    }

    /// <summary>„Auf den neuen Agent umstellen“ (ab 0.82.0): gibt den Umstieg für dieses Gerät frei.</summary>
    public async Task<IActionResult> OnPostAgentGoAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AgentsUpdateSwitch, track: false, ct);
        if (agent is null) return denied!;
        await switches.SetAsync(db, [id], AgentSwitch.Go, ct);
        await audit.WriteAsync("agent.go", agent, agent.AgentVersion, ct);
        Device = agent;
        if (PendingUpdate is not { } version) return Done(id, new(true, "Das Gerät ist für den neuen Agent freigegeben. Es wechselt, sobald eine passende Version verteilt wird."));
        return Done(id, new(true, await offers.PushAsync(agent) ? $"Das Gerät wechselt jetzt auf Agent {version} und ist kurz offline. Meldet er sich nicht, startet der bisherige nach zehn Minuten wieder." : $"Das Gerät wechselt auf Agent {version}, sobald es online ist."));
    }

    /// <summary>„Agent neu starten“ (ab 0.68.8): nur der Dienst, nicht das Gerät.</summary>
    public async Task<IActionResult> OnPostAgentRestartAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AgentsUpdateRestart, track: false, ct);
        if (agent is null) return denied!;
        if (!tracker.IsConnected(id)) return await FailedAsync("agent.restart", agent, "Das Gerät ist offline.", ct);
        return Done(id, restarts.Start(agent, userAccess.UserId, CurrentUser, HttpContext.Connection.RemoteIpAddress?.ToString())
            ? new(true, "Der Agent startet neu und ist gleich wieder da. Das Ergebnis steht im Activity Feed.") : new(false, "Der Agent startet gerade schon neu."));
    }

    /// <summary>Wächter pausieren (ab 0.84.0): 0 Stunden setzt ihn fort, ohne Angabe pausiert er, bis jemand ihn fortsetzt.</summary>
    public async Task<IActionResult> OnPostGuardAsync(Guid id, int? hours, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AgentsUpdateSwitch, track: false, ct);
        if (agent is null) return denied!;
        if (!ModelState.IsValid || hours is < 0 or > AgentGuardState.MaxHours) return BadRequest();
        var action = hours == 0 ? "agent.guard.resume" : "agent.guard.pause";
        if (!tracker.IsConnected(id)) return await FailedAsync(action, agent, "Das Gerät ist offline.", ct);
        if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.GuardMinVersion)) return await FailedAsync(action, agent, $"Einen Wächter hat der Agent ab Version {AgentFeatures.GuardMinVersion}.", ct);
        var minutes = hours is { } h ? (h * 60).ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        var result = await actions.RunAsync(id, AgentActions.GuardPause, new Dictionary<string, string> { ["minutes"] = minutes }, CurrentUser, ct);
        if (!result.Ok) return await FailedAsync(action, agent, result.Message, ct);
        // Der Agent meldet den neuen Stand gleich selbst, die Seite soll ihn aber sofort zeigen.
        DateTimeOffset? until = hours > 0 ? DateTimeOffset.UtcNow.AddHours(hours.Value) : null;
        if (AgentGuardState.Parse(agent.GuardJson) is { } state)
        {
            var json = (state with { Status = state.Status with { Paused = hours != 0, PausedUntilUtc = until, PausedBy = hours == 0 ? null : CurrentUser } }).ToJson();
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.GuardJson, json), ct);
        }
        await audit.WriteAsync(action, agent, hours == 0 ? "" : until is { } u ? $"bis {u.ToLocalTime():dd.MM.yyyy HH:mm}" : "bis auf Weiteres", ct);
        return Done(id, new(true, hours == 0 ? "Der Wächter passt wieder auf." : "Der Wächter ist pausiert."));
    }

    public async Task<IActionResult> OnPostDeviceTypeAsync(Guid id, string? type, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesConfigureType, track: true, ct);
        if (agent is null) return denied!;
        if (!DeviceTypes.Any(t => t.Value == (type ?? ""))) return BadRequest();
        agent.DeviceTypeOverride = string.IsNullOrEmpty(type) ? null : type;
        await db.SaveChangesAsync(ct);
        await interfaces.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await rustDesk.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await chats.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await audit.WriteAsync("device.type", agent, agent.DeviceTypeOverride ?? "automatisch", ct);
        return Done(id, new(true, "Gerätetyp gespeichert."));
    }

    /// <summary>Schalter „Überwachen, ob … offline geht“ (ab 0.47.0 für Server, ab 0.76.1 auch für Clients).</summary>
    public async Task<IActionResult> OnPostOfflineMonitoringAsync(Guid id, bool on, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesConfigureOffline, track: true, ct);
        if (agent is null) return denied!;
        agent.OfflineMonitoring = on;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("device.monitoring", agent, on ? "eingeschaltet" : "ausgeschaltet", ct);
        return Done(id, new(true, on ? "Das Gerät wird überwacht." : "Das Gerät wird nicht mehr überwacht."));
    }

    /// <summary>„Hängt ab von“ (ab 0.83.0).</summary>
    public async Task<IActionResult> OnPostDependsOnAsync(Guid id, Guid? parent, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesConfigureDependency, track: true, ct);
        if (agent is null) return denied!;
        if (await dependencies.SetAsync(db, id, parent, p => agent.DependsOnId = p, ct) is not { } text) return BadRequest();
        await audit.WriteAsync("device.depends", agent, text, ct);
        return Done(id, new(true, "Gespeichert."));
    }

    public async Task<IActionResult> OnPostTimeZoneAsync(Guid id, string? timezone, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesConfigureTimezone, track: false, ct);
        if (agent is null) return denied!;
        if (timezone is null || !TimeZones.Contains(timezone) && timezone != Bastion.Server.Assignments.ZoneNames.Of(agent.TimeZone)) return BadRequest();
        Dictionary<string, string> args = new() { ["timezone"] = timezone };
        if (agent.OsPlatform == "windows")
        {
            if (Bastion.Server.Assignments.ZoneNames.Windows(timezone) is not { } windows) return Done(id, new(false, $"Zu „{timezone}“ gibt es keine Windows-Zeitzone."));
            args["windows"] = windows;
        }
        var result = await deviceActions.RunAsync(agent, Permissions.DevicesConfigureTimezone, AgentActions.TimeZone, args, "device.timezone", timezone, ct);
        if (result.Ok && tracker.IsConnected(id)) await hub.RequestInventoryAsync(tracker, id);
        return Done(id, result);
    }

    public async Task<IActionResult> OnPostMaintenanceAsync(Guid id, int hours, DateTime? until, string? note, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesMaintenanceSwitch, track: false, ct);
        if (agent is null) return denied!;
        var error = await maintenance.QuickAsync(db, audit, new(MaintenanceWindows.Level.Agent, id), agent, hours, until, note, User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "", (await ZoneAsync(id, ct)).Zone, ct);
        if (error is not null) return Done(id, new(false, error));
        return Done(id, new(true, hours == 0 ? "Wartungsmodus beendet." : "Wartungsmodus eingeschaltet."));
    }
}
