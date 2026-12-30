using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Channels;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Agent.Services;
using Bastion.Agent.Uninstall;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Interface;

/// <summary>
/// Beantwortet das Agent-Fenster (ab 0.53.0). Das Fenster läuft mit den Rechten des Benutzers und ist nicht vertrauenswürdig:
/// Ob ein Bereich sichtbar und eine Aktion erlaubt ist, entscheidet sich hier bei jeder Anfrage neu.
/// </summary>
public sealed class InterfaceRequests(IOptions<AgentOptions> options, InventoryCollector inventory, UpdateManager updates, ActiveRemoteSessions remote,
    OwnComputer ownComputer, AgentUninstaller uninstaller, RemoteVisitors visitors, ChatRooms chat, NoticeBoard notices, RestartQuestions restarts, ILogger<InterfaceRequests> logger)
{
    private static readonly TimeSpan ActionPause = TimeSpan.FromMinutes(1);
    private readonly object _gate = new();
    private AgentInterfaceDto? _config;
    private string _logoId = "", _iconId = "";
    private int _inventoryRunning;
    private DateTimeOffset _lastInventory, _lastScan;

    private string ConfigFile => Path.Combine(options.Value.DataDirectory, "interface.json");

    /// <summary>Meldet das Inventar über die offene Verbindung; null, solange keine besteht.</summary>
    public Func<Task>? ReportInventory { get; set; }
    private bool Online => ownComputer.Server is { State: HubConnectionState.Connected } && ReportInventory is not null;

    /// <summary>Zuletzt vom Server erhaltene Regel. Sie liegt auf dem Gerät, damit das Fenster auch ohne Verbindung geht.</summary>
    public AgentInterfaceDto? Config
    {
        get
        {
            lock (_gate)
            {
                if (_config is null && File.Exists(ConfigFile))
                {
                    try { Use(JsonSerializer.Deserialize<AgentInterfaceDto>(File.ReadAllText(ConfigFile), JsonSerializerOptions.Web)); }
                    catch (Exception ex) when (ex is IOException or JsonException) { logger.LogWarning("Regel für das Agent-Fenster nicht lesbar: {Message}", ex.Message); }
                }
                return _config;
            }
        }
    }

    public void WindowClosed(InterfaceCaller caller) => visitors.WindowClosed(caller);

    public void Configure(AgentInterfaceDto config)
    {
        lock (_gate)
        {
            Use(config);
            try { File.WriteAllText(ConfigFile, JsonSerializer.Serialize(config, JsonSerializerOptions.Web)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Regel für das Agent-Fenster nicht gespeichert: {Message}", ex.Message); }
        }
    }

    private void Use(AgentInterfaceDto? config)
    {
        _config = config;
        _logoId = IdOf(config?.Logo);
        _iconId = IdOf(config?.IconDark is null && config?.IconLight is null ? null : $"{config.IconDark}|{config.IconLight}");
    }

    private static string IdOf(string? image) => image is { Length: > 0 } ? Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(image)))[..16] : "";

    public bool Enabled => Config is { Enabled: true } && !uninstaller.IsUninstalling;

    private bool Shows(string section) => Enabled && Config!.Sections.Contains(section);
    /// <summary>Unabhängig vom Server: Auf einem Windows Server installiert hier niemand Updates.</summary>
    private bool CanInstall => Shows(InterfaceSections.Updates) && Config!.UserUpdates && !OperatingSystem.IsMacOS() && DeviceHealth.IsServer() != true;

    public object Handle(InterfaceRequest request, InterfaceCaller caller) => request.Op switch
    {
        // „chat“ fragt das eigene Chat-Fenster, das gibt es auch ohne Agent-Fenster.
        "state" => request.Id == "chat" ? ChatState(caller) : State(caller),
        "logo" => new { data = request.Id == "chat" ? chat.Logo : Enabled ? Config!.Logo : null },
        "icons" => new { dark = Config?.IconDark, light = Config?.IconLight },
        "device" when Shows(InterfaceSections.Device) || Shows(InterfaceSections.Hardware) => Device(caller),
        "software" when Shows(InterfaceSections.Software) => (inventory.Last?.Software ?? []).Where(s => s.User is null || SameUser(s.User, caller.Account))
            .Select(s => new InterfaceSoftware(s.Name, s.Version, s.Publisher, s.Source)).ToList(),
        "updates" when Shows(InterfaceSections.Updates) => Updates(),
        "inventory" when Shows(InterfaceSections.Device) => Inventory(caller),
        "scan" when Shows(InterfaceSections.Updates) => Scan(caller),
        "install" when CanInstall => Install(caller),
        "endremote" when Shows(InterfaceSections.Remote) || visitors.NoticeOf(request.Id, caller) is not null => EndRemote(request.Id, caller),
        // Frage und Meldung zur Fernwartung gibt es unabhängig vom Agent-Fenster.
        "remote" => visitors.StateFor(caller),
        "remotelogo" => new { data = visitors.LogoFor(caller) },
        "answer" => visitors.Answer(request.Id, caller),
        "chat" when chat.View(caller, Number(request.Id), Enabled, request.Text == "active") is { } view => view,
        "chatread" => ChatSeen(caller, Number(request.Id)),
        "chatnotice" => chat.Notice(caller),
        "chatopen" => chat.Open(caller, Enabled),
        "chattyping" => chat.UserTypes(caller, Enabled),
        "chatlater" => chat.Later(caller, Number(request.Id)),
        // Nachrichten an den Benutzer gibt es ebenfalls ohne Agent-Fenster.
        "notice" => notices.Current(caller),
        "noticelogo" => new { data = notices.Logo(caller, request.Id) },
        "noticeok" => notices.Confirm(caller, request.Id),
        "noticereply" => notices.Reply(caller, request.Id, Enabled),
        "restart" => restarts.Current(caller),
        "restartlogo" => new { data = restarts.Logo(caller) },
        "restartanswer" => restarts.Answer(caller, request.Id),
        "chatlock" => chat.LockNotice(caller),
        _ => new InterfaceResult(false, "denied"),
    };

    // ---------- Kiosk (ab 0.96.0) ----------

    /// <summary>Ab dieser Version zeigt Bastion Connect den Kiosk.</summary>
    private static readonly Version KioskVersion = new(1, 19, 0);
    private readonly SemaphoreSlim _kiosk = new(1, 1);
    private (DateTimeOffset At, IReadOnlyList<KioskGroupDto> Groups)? _groups;

    /// <summary>Was Benutzer hier selbst installieren dürfen. Das weiß nur der Server. Fragen mehrere Fenster kurz nacheinander, reicht eine Antwort.</summary>
    public async Task<InterfaceKiosk> KioskAsync(InterfaceCaller caller, CancellationToken ct)
    {
        if (!Shows(InterfaceSections.Kiosk)) return new(false, Error: "denied");
        await _kiosk.WaitAsync(ct);
        try
        {
            if (_groups is { } known && DateTimeOffset.UtcNow - known.At < TimeSpan.FromSeconds(2)) return new(true, known.Groups);
            if (ownComputer.Server is not { State: HubConnectionState.Connected } server) return new(false, Error: "offline");
            var groups = await server.InvokeAsync<IReadOnlyList<KioskGroupDto>>(nameof(IAgentHubServer.KioskList), ct);
            _groups = (DateTimeOffset.UtcNow, groups);
            return new(true, groups);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Kiosk: Der Server nennt die Programme nicht: {Message}", ex.Message);
            return new(false, Error: "offline");
        }
        finally { _kiosk.Release(); }
    }

    /// <summary>Installieren, aktualisieren oder deinstallieren. Ob das hier erlaubt ist, prüft der Server. Er schickt den Auftrag dann wie jeden anderen.</summary>
    public async Task<InterfaceResult> StartKioskAsync(InterfaceRequest request, InterfaceCaller caller, CancellationToken ct)
    {
        if (!Shows(InterfaceSections.Kiosk) || !Guid.TryParse(request.Id, out var group) || request.Text?.Split(' ', 2) is not [{ Length: > 0 and < 20 } action, { Length: > 0 and < 200 } package]) return new(false, "denied");
        if (ownComputer.Server is not { State: HubConnectionState.Connected } server) return new(false, "offline");
        try
        {
            var problem = await server.InvokeAsync<string?>(nameof(IAgentHubServer.KioskStart), caller.Account, (int?)caller.Session, group, package, action, ct);
            logger.LogInformation("Kiosk: {Account} möchte „{Package}“ ({Action}): {Result}", caller.Account, package, action, problem ?? "angenommen");
            _groups = null;
            return new(problem is null, problem);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Kiosk: „{Package}“ ließ sich nicht starten: {Message}", package, ex.Message);
            return new(false, "offline");
        }
    }

    // ---------- Knöpfe aus Workflows (ab 0.106.0) ----------

    /// <summary>Ab dieser Version zeigt Bastion Connect die Knöpfe.</summary>
    private static readonly Version ActionsVersion = new(1, 22, 0);
    private readonly SemaphoreSlim _actions = new(1, 1);
    private (DateTimeOffset At, IReadOnlyList<UserActionDto> List)? _buttons;

    /// <summary>Welche Workflows Benutzer hier selbst starten dürfen. Das weiß nur der Server.</summary>
    public async Task<InterfaceActionList> ActionsAsync(CancellationToken ct)
    {
        if (!Shows(InterfaceSections.Actions)) return new(false, Error: "denied");
        await _actions.WaitAsync(ct);
        try
        {
            if (_buttons is { } known && DateTimeOffset.UtcNow - known.At < TimeSpan.FromSeconds(2)) return new(true, known.List);
            if (ownComputer.Server is not { State: HubConnectionState.Connected } server) return new(false, Error: "offline");
            var list = await server.InvokeAsync<IReadOnlyList<UserActionDto>>(nameof(IAgentHubServer.ActionList), ct);
            _buttons = (DateTimeOffset.UtcNow, list);
            return new(true, list);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Knöpfe: Der Server nennt sie nicht: {Message}", ex.Message);
            return new(false, Error: "offline");
        }
        finally { _actions.Release(); }
    }

    /// <summary>Ein Benutzer drückt einen Knopf. Ob er das darf und ob die Antworten passen, prüft der Server. Ins Log kommen die Antworten nicht.</summary>
    public async Task<InterfaceResult> StartActionAsync(InterfaceRequest request, InterfaceCaller caller, CancellationToken ct)
    {
        if (!Shows(InterfaceSections.Actions) || !Guid.TryParse(request.Id, out var id) || request.Text is { Length: > 20_000 }) return new(false, "denied");
        Dictionary<string, string> answers;
        try { answers = string.IsNullOrEmpty(request.Text) ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(request.Text) ?? []; }
        catch (JsonException) { return new(false, "denied"); }
        if (ownComputer.Server is not { State: HubConnectionState.Connected } server) return new(false, "offline");
        try
        {
            var problem = await server.InvokeAsync<string?>(nameof(IAgentHubServer.ActionStart), caller.Account, id, answers, ct);
            logger.LogInformation("Knöpfe: {Account} hat {Id} gedrückt: {Result}", caller.Account, id, problem ?? "angenommen");
            _buttons = null;
            return new(problem is null, problem);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Knöpfe: {Id} ließ sich nicht starten: {Message}", id, ex.Message);
            return new(false, "offline");
        }
    }

    // ---------- Übersicht (ab 0.108.0) ----------

    /// <summary>Ab dieser Version zeigt Bastion Connect die Übersicht.</summary>
    private static readonly Version HomeVersion = new(1, 24, 0);
    private readonly SemaphoreSlim _homeGate = new(1, 1);
    private readonly Dictionary<string, (DateTimeOffset At, WindowHomeDto Home)> _homes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ampel, Hinweise, Links und was hier erlaubt ist. Das weiß nur der Server, ohne Verbindung gilt der letzte Stand.</summary>
    public async Task<InterfaceHome> HomeAsync(InterfaceCaller caller, CancellationToken ct)
    {
        if (!Shows(InterfaceSections.Home)) return new(false, Error: "denied");
        await _homeGate.WaitAsync(ct);
        try
        {
            var known = _homes.TryGetValue(caller.Account, out var last);
            if (known && DateTimeOffset.UtcNow - last.At < TimeSpan.FromSeconds(5)) return Answer(last.Home);
            if (ownComputer.Server is { State: HubConnectionState.Connected } server)
            {
                try
                {
                    if (await server.InvokeAsync<WindowHomeDto?>(nameof(IAgentHubServer.WindowHome), caller.Account, ct) is not { } home) return new(false, Error: "denied");
                    _homes[caller.Account] = (DateTimeOffset.UtcNow, home);
                    if (!home.Quiet && QuietTimes.Until(caller.Account) is not null) QuietTimes.Set(caller.Account, 0);
                    return Answer(home);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { logger.LogWarning("Übersicht: Der Server antwortet nicht: {Message}", ex.Message); }
            }
            return known ? Answer(last.Home) with { Error = "offline" } : new(false, Error: "offline");
        }
        finally { _homeGate.Release(); }

        InterfaceHome Answer(WindowHomeDto home) => new(true, home, home.Quiet ? QuietTimes.Until(caller.Account) : null);
    }

    /// <summary>Die Nachricht steht schon im Chat, der Server hängt den Stand des Geräts an.</summary>
    public Task<InterfaceResult> ReportProblemAsync(InterfaceCaller caller, CancellationToken ct) => TellHomeAsync(nameof(IAgentHubServer.WindowReport), "Problem gemeldet", caller, ct);

    public Task<InterfaceResult> PlanRestartAsync(InterfaceRequest request, InterfaceCaller caller, CancellationToken ct)
    {
        DateTimeOffset? at = null;
        if (!string.IsNullOrEmpty(request.Id))
        {
            if (!DateTimeOffset.TryParse(request.Id, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when)) return Task.FromResult(new InterfaceResult(false, "denied"));
            at = when.ToUniversalTime();
        }
        return TellHomeAsync(nameof(IAgentHubServer.WindowRestart), at is null ? "Neustart abgesagt" : "Neustart geplant", caller, ct, at);
    }

    private async Task<InterfaceResult> TellHomeAsync(string method, string what, InterfaceCaller caller, CancellationToken ct, params object?[] more)
    {
        if (!Shows(InterfaceSections.Home)) return new(false, "denied");
        if (ownComputer.Server is not { State: HubConnectionState.Connected } server) return new(false, "offline");
        try
        {
            var problem = await server.InvokeCoreAsync<string?>(method, [caller.Account, .. more], ct);
            logger.LogInformation("Übersicht: {Account}, {What}: {Result}", caller.Account, what, problem ?? "angenommen");
            await _homeGate.WaitAsync(ct);
            try { _homes.Remove(caller.Account); } finally { _homeGate.Release(); }
            return new(problem is null, problem);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Übersicht: {What} ging nicht: {Message}", what, ex.Message);
            return new(false, "offline");
        }
    }

    /// <summary>„Bitte nicht stören“ für diesen Benutzer. Es endet immer von selbst.</summary>
    public async Task<InterfaceResult> QuietAsync(InterfaceRequest request, InterfaceCaller caller, CancellationToken ct)
    {
        if (!int.TryParse(request.Id, out var minutes) || minutes != 0 && !QuietTimes.Choices.Contains(minutes) || (await HomeAsync(caller, ct)).Home is not { Quiet: true }) return new(false, "denied");
        QuietTimes.Set(caller.Account, minutes);
        logger.LogInformation("Bitte nicht stören: {Account}, {Minutes} Minuten", caller.Account, minutes);
        return new(true);
    }

    private static long Number(string? id) => long.TryParse(id, out var n) && n > 0 ? n : 0;

    public Task<InterfaceResult> SendChatAsync(InterfaceRequest request, InterfaceCaller caller, CancellationToken ct) => chat.SendAsync(caller, request.Id, request.Text, Enabled, ct);

    public Task<ChatWake> WaitChatAsync(InterfaceRequest request, InterfaceCaller caller, CancellationToken ct) => chat.WaitAsync(caller, request.Id, request.Text == "panel" && Enabled, ct);

    public string? FileProblem(InterfaceRequest request, InterfaceCaller caller) => chat.FileProblem(caller, request.Id, request.Size, Enabled);
    public Task<InterfaceResult> UploadChatAsync(InterfaceRequest request, InterfaceCaller caller, Stream content, CancellationToken ct) => chat.UploadAsync(caller, request.Id!, request.Text, content, request.Size, ct);
    public Task<(HttpResponseMessage? Answer, HttpClient? Client)> DownloadChatAsync(InterfaceRequest request, InterfaceCaller caller, CancellationToken ct) => chat.DownloadAsync(caller, request.Id, ct);

    private InterfaceResult ChatSeen(InterfaceCaller caller, long id)
    {
        chat.Seen(caller, id, read: true);
        return new(true);
    }

    private InterfaceState ChatState(InterfaceCaller caller)
    {
        if (!chat.Shows(caller.Account, Enabled) || uninstaller.IsUninstalling) return new(Quit: true);
        var (company, color, logo) = chat.Look;
        return new(false, null, [InterfaceSections.Chat], Company: company, Color: color, LogoId: logo, Version: InventoryCollector.AgentVersion, Host: Environment.MachineName, Online: Online, Unread: chat.Unread(caller.Account),
            Title: Config?.Title ?? "", Subtitle: Config?.Subtitle ?? "", IconId: _iconId);
    }

    /// <summary>Programme, die nur für ein anderes Konto installiert sind, gehen diesen Benutzer nichts an.</summary>
    internal static bool SameUser(string owner, string account)
        => string.Equals(owner.Split('\\')[^1], account.Split('\\')[^1], StringComparison.OrdinalIgnoreCase);

    private InterfaceState State(InterfaceCaller caller)
    {
        if (!Enabled) return new InterfaceState(Quit: true);
        if (inventory.Last is null) _ = Task.Run(() => inventory.Collect(fresh: true)); // ohne Verbindung hat noch niemand gesammelt
        var config = Config!;
        var shared = DeviceHealth.TerminalServer() == true;
        var sections = config.Sections.Where(s => s != InterfaceSections.Kiosk || OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), KioskVersion))
            .Where(s => s != InterfaceSections.Home || OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), HomeVersion)).Where(s => s != InterfaceSections.Actions || OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), ActionsVersion)).Where(s => s != InterfaceSections.Vpn
            || !shared && ownComputer.Load().Any(l => string.Equals(l.Account, caller.Account, StringComparison.OrdinalIgnoreCase))).ToList();
        if (chat.Shows(caller.Account, window: true) && OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), ChatWindowService.ProgramVersion)) sections.Add(InterfaceSections.Chat);
        var u = updates.Peek();
        return new InterfaceState(false, !OperatingSystem.IsMacOS() ? AgentToolPaths.Find("connect", OwnComputer.ProgramFile) : null, sections, CanInstall, config.Company, config.Color, _logoId,
            InventoryCollector.AgentVersion, Environment.MachineName, Online, inventory.LastUtc, Volatile.Read(ref _inventoryRunning) == 1,
            Shows(InterfaceSections.Updates) ? new InterfaceUpdates(u.ScannedUtc, PendingUpdates.Windows(u.Available).Count, u.Job, u.Progress, u.LastError,
                u.RebootPending && DeviceHealth.RebootReasons().Any(r => config.QuietReboots?.Contains(r) != true)) : null,
            Shows(InterfaceSections.Remote) ? RemoteFor(caller).Select(e => new InterfaceRemote(e.Id, e.User, e.Since)).ToList() : null, shared, chat.Unread(caller.Account), config.Pinned,
            config.Title ?? "", config.Subtitle ?? "", _iconId);
    }

    private object Device(InterfaceCaller caller)
        => inventory.Last is not { } i ? new { }
            : new InterfaceDevice(i.OsDescription, i.OsVersion, i.Architecture, i.CpuModel, i.TotalMemoryBytes, i.Details is null ? null : i.Details with { LastUser = null }, // auf Terminalservern wäre das jemand anderes
                 i.Hardware, i.Drives, i.Network, Config?.PublicIp, caller.Account);

    private InterfaceUpdateLists Updates()
    {
        var u = updates.Peek();
        static InterfaceUpdate Map(UpdateDto x) => new(x.Title, x.Kb, x.Category, x.Status, x.Date, x.SizeBytes);
        return new(u.Source, PendingUpdates.Windows(u.Available).Select(Map).ToList(), u.History.Select(Map).ToList());
    }

    private InterfaceResult Inventory(InterfaceCaller caller)
    {
        if (!Online || ReportInventory is not { } report) return new(false, "offline");
        lock (_gate)
        {
            if (DateTimeOffset.UtcNow - _lastInventory < ActionPause) return new(false, "wait");
            if (Interlocked.Exchange(ref _inventoryRunning, 1) == 1) return new(false, "busy");
            _lastInventory = DateTimeOffset.UtcNow;
        }
        _ = Task.Run(async () =>
        {
            try { await report(); Tell(InterfaceActions.Inventory, caller, ""); }
            catch (Exception ex) { logger.LogWarning("Inventar aus dem Agent-Fenster nicht gemeldet: {Message}", ex.Message); }
            finally { Volatile.Write(ref _inventoryRunning, 0); }
        });
        return new(true);
    }

    private InterfaceResult Scan(InterfaceCaller caller)
    {
        lock (_gate)
        {
            if (DateTimeOffset.UtcNow - _lastScan < ActionPause) return new(false, "wait");
            _lastScan = DateTimeOffset.UtcNow;
        }
        return Start(new() { ["op"] = "scan" }, InterfaceActions.ScanUpdates, caller, "");
    }

    /// <summary>Alle ausstehenden Windows-Updates, keine Programme aus winget oder anderen Paketquellen. Neu gestartet wird nie von selbst.</summary>
    private InterfaceResult Install(InterfaceCaller caller)
    {
        var pending = updates.OsUpdateList() ?? [];
        if (pending.Count == 0) return new(false, "none");
        return Start(new() { ["op"] = "install", ["ids"] = string.Join(',', pending.Select(p => p.Id)) }, InterfaceActions.InstallUpdates, caller, OperatingSystem.IsWindows() ? $"{pending.Count} Windows-Updates" : $"{pending.Count} Updates");
    }

    private InterfaceResult Start(Dictionary<string, string> args, string action, InterfaceCaller caller, string details)
    {
        var result = updates.Action(args);
        if (!result.Ok) return new(false, updates.Peek().Job is not null ? "busy" : result.Message);
        Tell(action, caller, details, result.Output?[AgentActions.JobPrefix.Length..]);
        return new(true);
    }

    private IReadOnlyList<ActiveRemoteSessions.Entry> RemoteFor(InterfaceCaller caller)
        => remote.All.Count == 0 ? [] : remote.For(caller.Session, ScreenUser.At()?.Key);

    private InterfaceResult EndRemote(string? id, InterfaceCaller caller)
    {
        if ((RemoteFor(caller).FirstOrDefault(e => e.Id.ToString() == id) ?? visitors.NoticeOf(id, caller)) is not { } session) return new(false, "none");
        logger.LogInformation("Fernwartung {Session} am Gerät beendet von {Account}", session.Id, caller.Account);
        session.End();
        Tell(InterfaceActions.EndRemote, caller, $"Fernwartung von {session.User}");
        return new(true);
    }

    private void Tell(string action, InterfaceCaller caller, string details, string? jobId = null)
    {
        if (ownComputer.Server is not { State: HubConnectionState.Connected } server) return;
        _ = Task.Run(async () =>
        {
            try { await server.InvokeAsync(nameof(IAgentHubServer.ReportInterfaceAction), action, caller.Account, details, jobId); }
            catch (Exception ex) { logger.LogDebug("Aktion aus dem Agent-Fenster nicht gemeldet: {Message}", ex.Message); }
        });
    }
}
