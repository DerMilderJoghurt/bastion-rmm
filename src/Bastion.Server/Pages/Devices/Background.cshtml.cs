using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Background;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>
/// Hintergrundmodus (ab 0.70.0): Programme laufen als SYSTEM auf einer verborgenen Arbeitsfläche. Das Bild kommt über das Relay wie bei der
/// Fernwartung, gestartet wird aber nur über <see cref="OnPostLaunchAsync"/>, damit jeder Start das Recht prüft und im Activity Feed steht.
/// </summary>
public sealed class BackgroundModel(
    BastionDbContext db,
    UserAccess userAccess,
    AgentActionService actions,
    RemoteSessionStore sessions,
    AgentConnectionTracker tracker,
    IHubContext<AgentHub, IAgentHubClient> hub,
    ToolCatalog catalog,
    AuditLog audit,
    TimeProvider time) : DeviceToolPage(db, userAccess, actions)
{
    private const string Label = "Hintergrundmodus";
    private const int MaxText = 2000;

    /// <summary>Werkzeuge, die Windows schon mitbringt.</summary>
    public static readonly IReadOnlyList<(string Key, string Name, string Icon)> BuiltIn =
    [
        ("cmd", "Eingabeaufforderung", "cmd"), ("powershell", "Windows PowerShell", "cmd"), ("pwsh", "PowerShell 7", "cmd"), ("taskmgr", "Task-Manager", "chart"),
        ("regedit", "Registrierungs-Editor", "registry"), ("services", "Dienste", "service"), ("eventvwr", "Ereignisanzeige", "events"), ("compmgmt", "Computerverwaltung", "server"),
    ];

    public Guid SessionId { get; private set; }
    public string PrefsJson { get; private set; } = "";
    public bool LicenseAccepted { get; private set; }
    public bool CanRemote { get; private set; }
    public bool CanLog { get; private set; }

    /// <summary>Kann der Agent geladene Tools auf Knopfdruck erneuern?</summary>
    public bool CanRefresh => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.ToolRefreshMinVersion);

    public static bool Available(AgentEntity agent) => agent.OsPlatform == "windows" && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.BackgroundMinVersion);

    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteBackground, ct) is { } denied) return denied;
        if (Own(id, session) is not { ViewerClaimed: false } s)
            return Partial("_Reconnect", new Shared.ReconnectView($"{Label} · {Device.Hostname}", Url.Page("Background", new { id })!, []));
        SessionId = s.Id;
        var me = await Db.Users.AsNoTracking().Where(u => u.Id == Access.UserId).Select(u => new { u.RemotePrefsJson, u.SysinternalsAcceptedUtc }).FirstOrDefaultAsync(ct);
        PrefsJson = Recent.RemotePrefs.Parse(me?.RemotePrefsJson)?.ToJson() ?? "";
        LicenseAccepted = me?.SysinternalsAcceptedUtc is not null;
        CanRemote = await HasAsync(Permissions.RemoteView, ct);
        CanLog = await HasAsync(Permissions.AgentsLogView, ct);
        return Page();
    }

    /// <summary>Neue Sitzung. Läuft am Gerät noch die Arbeitsfläche dieses Benutzers, geht es dort weiter.</summary>
    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteBackground, ct) is { } denied) return denied;
        var again = Url.Page("Background", new { id })!;
        if (Problem() is { } problem)
        {
            await audit.WriteAsync("background.start", Device, ct: ct, error: problem);
            return Shared.OfflineView.Blocked(this, Label, Device.Hostname, id, again, problem);
        }
        if (!tracker.IsConnected(id))
        {
            await audit.WriteAsync("background.start", Device, ct: ct, error: "Das Gerät ist offline.");
            return Shared.OfflineView.Result(this, Label, Device.Hostname, id, again);
        }
        var user = User.Identity?.Name ?? "unbekannt";
        var session = sessions.Create(id, user, Access.UserId, kind: RemoteSession.BackgroundKind, deviceName: Device.Hostname);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartRemoteDesktop(new RemoteDesktopRequest(session.Id, user, Background: true));
        await audit.WriteAsync("background.start", Device, ct: ct);
        return RedirectToPage(new { id, session = session.Id });
    }

    /// <summary>Ältere Agents kennen den Hintergrundmodus nicht und zeigten stattdessen den echten Bildschirm. An sie geht deshalb gar kein Auftrag.</summary>
    private string? Problem() => Device.OsPlatform != "windows" ? "Den Hintergrundmodus gibt es nur für Windows."
        : !Available(Device) ? $"Der Hintergrundmodus braucht Agent {AgentFeatures.BackgroundMinVersion}, installiert ist {Device.AgentVersion}." : null;

    private RemoteSession? Own(Guid id, Guid session)
        => sessions.Find(session) is { Kind: RemoteSession.BackgroundKind } s && s.AgentId == id && (s.UserId is null || s.UserId == Access.UserId) ? s : null;

    private static JsonResult Answer(bool ok, string message, string? need = null) => new(new { ok, message, need });

    public async Task<IActionResult> OnPostLaunchAsync(Guid id, Guid session, string? kind, string? target, string? arguments, bool deleteAfter, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteBackground, ct) is { } denied) return denied;
        if (Own(id, session) is null) return Answer(false, "Die Sitzung ist beendet. Bitte neu verbinden.");
        target = target?.Trim() ?? "";
        arguments = string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim();
        if (target.Length is 0 or > MaxText || arguments?.Length > MaxText || (target + arguments).Any(char.IsControl)) return Answer(false, "Bitte ein Programm angeben.");

        BackgroundLaunch launch;
        string details;
        switch (kind)
        {
            case "builtin" when BuiltIn.FirstOrDefault(b => b.Key == target) is { Name: { } name }:
                (launch, details) = (new BackgroundLaunch(kind, name, target), name);
                break;
            case "tool" when ToolCatalog.Find(target) is { } tool:
                if (tool.Vendor == ToolCatalog.Sysinternals && !await Db.Users.AnyAsync(u => u.Id == Access.UserId && u.SysinternalsAcceptedUtc != null, ct))
                    return Answer(false, "Vor dem ersten Start musst du der Lizenz von Microsoft zustimmen.", "license");
                launch = await catalog.LaunchAsync(tool, Device.Architecture, arguments, ct);
                details = $"{tool.Name} ({(tool.Vendor == ToolCatalog.Sysinternals ? "Sysinternals" : "NirSoft")})" + (arguments is null ? "" : $" {arguments}");
                break;
            case "command":
                (launch, details) = (new BackgroundLaunch(kind, target.Length > 60 ? target[..60] + " …" : target, target), target);
                break;
            case "file":
                launch = new BackgroundLaunch(kind, target[(target.LastIndexOfAny(['\\', '/']) + 1)..], target, arguments, DeleteAfter: deleteAfter);
                details = target + (arguments is null ? "" : $" {arguments}");
                break;
            default: return Answer(false, "Dieses Programm kennt Bastion nicht.");
        }
        var result = await Actions.RunAsync(id, AgentActions.BackgroundRun,
            new Dictionary<string, string> { ["session"] = session.ToString(), ["launch"] = JsonSerializer.Serialize(launch, JsonSerializerOptions.Web) }, User.Identity?.Name ?? "", ct);
        await audit.WriteAsync("background.run", Device, details, CancellationToken.None, result.Ok ? null : result.Message);
        return Answer(result.Ok, result.Message);
    }

    /// <summary>„Tools aktualisieren“ (ab 0.70.4): die auf dem Gerät geladenen Werkzeuge eines Herstellers. Den Stand meldet das Gerät über die Sitzung, das Ergebnis trägt es im Activity Feed nach.</summary>
    public async Task<IActionResult> OnPostRefreshAsync(Guid id, Guid session, string? vendor, string? tools, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteBackground, ct) is { } denied) return denied;
        if (Own(id, session) is null) return Answer(false, "Die Sitzung ist beendet. Bitte neu verbinden.");
        var wanted = (tools ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct().Select(ToolCatalog.Find).OfType<ToolCatalog.Tool>().Where(t => t.Vendor == vendor).ToList();
        if (wanted.Count == 0) return Answer(false, "Auf dem Gerät ist noch keines dieser Tools geladen.");
        if (vendor == ToolCatalog.Sysinternals && !await Db.Users.AnyAsync(u => u.Id == Access.UserId && u.SysinternalsAcceptedUtc != null, ct))
            return Answer(false, "Vorher musst du der Lizenz von Microsoft zustimmen.", "license");
        var launches = new BackgroundLaunch[wanted.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, wanted.Count), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct },
            async (i, stop) => launches[i] = await catalog.LaunchAsync(wanted[i], Device.Architecture, null, stop));
        var result = await Actions.RunAsync(id, AgentActions.BackgroundRefresh,
            new Dictionary<string, string> { ["session"] = session.ToString(), ["tools"] = JsonSerializer.Serialize(launches, JsonSerializerOptions.Web) }, User.Identity?.Name ?? "", ct);
        await audit.WriteAsync("background.tools", Device, vendor == ToolCatalog.Sysinternals ? "Sysinternals" : "NirSoft", CancellationToken.None, result.Failure(), result.JobId());
        return Answer(result.Ok, result.Message);
    }

    /// <summary>Einmal je Benutzer: Zustimmung zur Lizenz der Sysinternals-Werkzeuge.</summary>
    public async Task<IActionResult> OnPostLicenseAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteBackground, ct) is { } denied) return denied;
        var now = time.GetUtcNow();
        if (await Db.Users.Where(u => u.Id == Access.UserId && u.SysinternalsAcceptedUtc == null).ExecuteUpdateAsync(s => s.SetProperty(u => u.SysinternalsAcceptedUtc, now), ct) > 0)
            await audit.WriteAsync("account.sysinternals", User.Identity?.Name ?? "", ct: ct);
        return Answer(true, "");
    }

    /// <summary>Dateikanal, über den nur Hochladen geht: für „Datei ausführen“ vom eigenen PC.</summary>
    public async Task<IActionResult> OnPostUploadAsync(Guid id, Guid session, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteBackground, ct) is { } denied) return denied;
        if (Own(id, session) is null || !tracker.IsConnected(id)) return Answer(false, "Die Sitzung ist beendet. Bitte neu verbinden.");
        var user = User.Identity?.Name ?? "unbekannt";
        var files = sessions.Create(id, user, Access.UserId, kind: RemoteChannelKinds.Files, deviceName: Device.Hostname, option: RemoteSession.UploadOnly);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(files.Id, RemoteChannelKinds.Files, user));
        return new JsonResult(new { ok = true, session = files.Id.ToString("N") });
    }
}
