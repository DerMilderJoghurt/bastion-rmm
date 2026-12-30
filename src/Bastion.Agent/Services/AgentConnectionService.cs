using System.Diagnostics;
using System.Net;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote;
using Bastion.Agent.Uninstall;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Services;

/// <summary>
/// Kern des Agents: registriert sich bei Bedarf, hält eine ausgehende SignalR-Verbindung
/// (WebSocket über HTTPS/443) zum Server und sendet Heartbeat und Inventar.
/// </summary>
public sealed class AgentConnectionService(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    AddressBook addresses,
    RegistrationClient registration,
    InventoryCollector inventory,
    ServerCertificateValidator certificateValidator,
    RemoteDesktopHost remoteDesktop,
    Bastion.Agent.Remote.Background.BackgroundHost background,
    AgentUpdater updater,
    AgentToolInstaller tools,
    ExtensionInstaller extensions,
    PackageSetup packages,
    Bastion.Agent.Sensors.CheckRunner checks,
    AgentUninstaller uninstaller,
    Bastion.Agent.Actions.AgentActionRunner actions,
    Bastion.Agent.Channels.RemoteChannelHost channels,
    Bastion.Agent.Actions.UpdateManager updates,
    Bastion.Agent.Discovery.NetworkScanner scanner,
    Bastion.Agent.Network.SpeedTest speedTest,
    Bastion.Agent.Discovery.SnmpWalks walks,
    Bastion.Agent.Actions.LogBuffer log,
    Bastion.Agent.Channels.OwnComputer ownComputer,
    PublicIpLookup publicIp,
    Bastion.Agent.Interface.InterfaceRequests ui,
    Bastion.Agent.Interface.ChatRooms chat,
    Bastion.Agent.RustDesk.RustDeskManager rustDesk,
    Bastion.Agent.Actions.AdminAccountKeeper adminAccount,
    Bastion.Agent.Actions.FieldScriptRunner fieldScripts,
    Bastion.Agent.Actions.ScriptRunner scripts,
    SessionWatch sessions,
    GuestWatch guests,
    DefenderWatch defender,
    Guard.GuardKeeper guard,
    IHostApplicationLifetime lifetime,
    ILogger<AgentConnectionService> logger) : BackgroundService
{
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    private readonly Stopwatch _uptime = Stopwatch.StartNew();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Bastion Agent {Version} startet ({Os}, Prozess {Pid}, Gerät läuft seit {Boot})", InventoryCollector.AgentVersion, Environment.OSVersion, Environment.ProcessId, PlatformInfoFactory.BootTime().ToLocalTime().ToString("dd.MM.yyyy HH:mm"));
        updater.AfterStart();
        updates.Restore();
        uninstaller.ForgetLocal();

        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (uninstaller.IsUninstalling)
            {
                // Das Deinstallationsskript beendet den Dienst gleich, bis dahin nichts mehr tun. Kommt es nicht so weit, geht es danach weiter.
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
                if (!uninstaller.IsUninstalling) uninstaller.ForgetLocal();
                continue;
            }
            AgentState? saved = null, state = null;
            var stood = false;
            try
            {
                saved = await EnsureRegisteredAsync(stoppingToken);
                state = addresses.Target(saved);
                guard.Beat();
                await RunConnectionAsync(state, () => { (attempt, stood) = (0, true); addresses.Arrived(state); }, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (AgentRejectedException)
            {
                var elsewhere = await addresses.RejectedAsync(saved!, state!, stoppingToken);
                if (stoppingToken.IsCancellationRequested) break;
                if (!elsewhere)
                {
                    logger.LogWarning("Server kennt diesen Agent nicht mehr. Zugangsdaten werden verworfen, Neuregistrierung folgt.");
                    _registerAt = state!.ServerUrl;
                    stateStore.Delete();
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning("Verbindung fehlgeschlagen: {Message}", ex.Message);
                if (!stood && saved is not null && state is not null)
                {
                    guard.Beat();
                    await addresses.MissedAsync(saved, state, stoppingToken);
                }
            }

            adminAccount.Disconnected();
            guests.Disconnected();
            defender.Disconnected();
            checks.Disconnected();
            var delay = RetryDelays[Math.Min(attempt++, RetryDelays.Length - 1)];
            // Etwas Zufall, damit nach einem Server-Neustart nicht alle Agents gleichzeitig kommen.
            delay += TimeSpan.FromMilliseconds(Random.Shared.Next(0, 3000));
            if (!stoppingToken.IsCancellationRequested) logger.LogDebug("Nächster Verbindungsversuch in {Seconds:0} Sekunden", delay.TotalSeconds);
            guard.Beat();
            await Task.Delay(delay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
        logger.LogInformation("Bastion Agent {Version} endet nach {Hours:0.0} Stunden", InventoryCollector.AgentVersion, _uptime.Elapsed.TotalHours);
        if (uninstaller.IsLocalUninstall) await uninstaller.FinishLocalAsync();
    }

    /// <summary>Hält den Server über die Warteschlange der Installationen auf dem Laufenden, solange die Verbindung steht.</summary>
    private async Task ReportInstallsAsync(HubConnection connection, CancellationToken ct)
    {
        try { await updates.WatchInstallsAsync(list => connection.InvokeAsync(nameof(IAgentHubServer.ReportInstallQueue), list, ct), ct); }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or IOException or Microsoft.AspNetCore.SignalR.HubException) { }
    }

    private async Task<AgentState> EnsureRegisteredAsync(CancellationToken ct)
    {
        var existing = stateStore.Load();
        if (existing is not null)
            return existing;

        var opts = options.Value;
        // Nach einem Umzug kennt die Konfiguration nur die Adresse von damals.
        var serverUrl = ValidateServerUrl(_registerAt ?? opts.ServerUrl);
        if (string.IsNullOrWhiteSpace(opts.EnrollmentToken))
            throw new InvalidOperationException("Kein EnrollmentToken konfiguriert und noch nicht registriert.");

        logger.LogInformation("Registriere Agent bei {Server}", serverUrl);
        var response = await registration.RegisterAsync(serverUrl, new RegisterRequest(
            opts.EnrollmentToken,
            Environment.MachineName,
            inventory.Quick().OsPlatform,
            InventoryCollector.AgentVersion,
            AgentProtocol.Version), ct);

        var state = new AgentState(response.AgentId, response.AgentSecret, serverUrl.ToString(), ServerCertificate: certificateValidator.Proven);
        stateStore.Save(state);
        logger.LogInformation("Registrierung erfolgreich, Agent-ID {AgentId}", state.AgentId);
        ownComputer.Registered();
        return state;
    }

    /// <summary>Hier war der Agent zuletzt angemeldet, bevor der Server ihn nicht mehr kannte.</summary>
    private string? _registerAt;
    private int _inventoryMinutes = IntervalOf(null);

    /// <summary>Vorgabe des Servers für den Abstand der Inventarisierung (ab 0.72.0), in Grenzen gehalten.</summary>
    internal static int IntervalOf(ServerInfoDto? info) => Math.Clamp(info?.InventoryMinutes ?? (int)AgentProtocol.InventoryInterval.TotalMinutes, 5, 24 * 60);

    private async Task RunConnectionAsync(AgentState state, Action connected, CancellationToken ct)
    {
        var serverUrl = ValidateServerUrl(state.ServerUrl);
        var hubUrl = new Uri(serverUrl, AgentProtocol.HubPath);

        await using var connection = new HubConnectionBuilder()
            .WithUrl(hubUrl, o =>
            {
                o.Headers[AgentProtocol.AgentIdHeader] = state.AgentId.ToString();
                o.Headers[AgentProtocol.AgentSecretHeader] = state.AgentSecret;
                // Nur WebSockets: eine einzige ausgehende Verbindung, kein Long-Polling.
                o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
                o.SkipNegotiation = true;
                o.WebSocketConfiguration = ws => ws.RemoteCertificateValidationCallback = certificateValidator.Callback;
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new CleanTextConverter()))
            // Kein automatisches Wiederverbinden von SignalR: Das übernimmt die äußere Schleife mit Backoff.
            // Nur sie erkennt, wenn der Server den Agent nicht mehr kennt (401), und meldet ihn dann neu an.
            .Build();

        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? reason = null;
        connection.Closed += ex =>
        {
            reason = ex;
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        void Received(string what) => logger.LogTrace("Vom Server: {What}", what);
        connection.On(nameof(IAgentHubClient.RequestInventory), async () =>
        {
            Received("Inventar anfordern");
            await ReportInventoryAsync(connection, InventoryReasons.Request, ct);
        });
        connection.On<ServerInfoDto>(nameof(IAgentHubClient.ServerInfo), info =>
        {
            Received("Angaben zum Server");
            updater.PinServerKey(info);
            addresses.Learn(info);
            extensions.Apply(info.Extensions, ct);
            _compare = info.InventorySync;
            _uninstallReports = info.UninstallReports;
            var minutes = IntervalOf(info);
            if (Interlocked.Exchange(ref _inventoryMinutes, minutes) != minutes) logger.LogInformation("Inventar ab jetzt alle {Minutes} Minuten", minutes);
        });
        connection.On<RemoteDesktopRequest>(nameof(IAgentHubClient.StartRemoteDesktop), request => { if (request.Background) background.Start(request, ct); else remoteDesktop.Start(request, ct); });
        connection.On<UpdateOfferDto>(nameof(IAgentHubClient.OfferUpdate), offer => { Received($"Agent {offer.Version} angeboten"); updater.Offer(offer); });
        connection.On<IReadOnlyList<ToolOfferDto>>(nameof(IAgentHubClient.OfferTools), offers => { Received($"Zusatzprogramme angeboten: {string.Join(", ", offers.Select(o => $"{o.Name} {o.Version}"))}"); tools.Offer(offers); });
        connection.On<RemoteChannelRequest>(nameof(IAgentHubClient.StartChannel), request => channels.Start(request, ct));
        connection.On<AgentActionRequest, AgentActionResult>(nameof(IAgentHubClient.RunAction), request => request.Kind == AgentActions.InventorySection ? SectionAsync(connection, request, ct) : request.Kind == AgentActions.Rejoin ? Task.FromResult(Rejoin(request, closed)) : request.Kind == AgentActions.AgentRestart ? Task.FromResult(RestartService(request)) : request.Kind == AgentActions.GuardPause ? Task.FromResult(guard.Pause(request)) : actions.RunAsync(request));
        connection.On<AgentInterfaceDto>(nameof(IAgentHubClient.ConfigureInterface), config => { Received("Einstellungen für das Agent-Fenster"); ui.Configure(config); });
        connection.On<ChatConfigDto>(nameof(IAgentHubClient.ConfigureChat), config => { Received("Einstellungen für den Chat"); chat.Configure(config); });
        connection.On<ChatRoomDto>(nameof(IAgentHubClient.ChatChanged), room => { Received("Neuer Stand im Chat"); chat.Changed(room); });
        connection.On<ChatTypingDto>(nameof(IAgentHubClient.ChatTyping), chat.Typing);
        connection.On<PackageSetupDto>(nameof(IAgentHubClient.ConfigurePackages), setup => { Received("Paketquellen"); packages.Configure(setup); });
        connection.On<CheckSetupDto>(nameof(IAgentHubClient.ConfigureChecks), setup =>
        {
            Received($"Checks ({setup.Checks.Count})");
            _ = Task.Run(async () =>
            {
                try { await checks.ConfigureAsync(setup, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Checks nicht übernommen: {Message}", ex.Message); }
            }, CancellationToken.None);
        });
        connection.On<Guid, IReadOnlyList<FieldScriptDto>>(nameof(IAgentHubClient.RunFieldScripts), (run, scripts) => { Received($"Skripte für eigene Felder ({scripts.Count})"); fieldScripts.Start(run, scripts, ct); });
        fieldScripts.Finished = (run, results) => connection.InvokeAsync(nameof(IAgentHubServer.ReportFieldScripts), run, results, ct);
        speedTest.Finished = test => connection.InvokeAsync(nameof(IAgentHubServer.ReportSpeedTest), test, ct);
        walks.Report = part => connection.InvokeAsync<bool>(nameof(IAgentHubServer.ReportSnmpWalk), part, ct);
        scanner.Finished = scan => connection.InvokeAsync(nameof(IAgentHubServer.ReportNetworkScan), scan, ct);
        connection.On<RustDeskConfigDto>(nameof(IAgentHubClient.ConfigureRustDesk), config => { Received("Einstellungen für RustDesk"); rustDesk.Configure(config, status => connection.InvokeAsync(nameof(IAgentHubServer.ReportRustDesk), status, ct), ct); });
        connection.On(nameof(IAgentHubClient.FindPublicIp), () =>
        {
            _ = Task.Run(async () =>
            {
                try { if (await publicIp.FindAsync(ct) is { } ip) await connection.InvokeAsync(nameof(IAgentHubServer.ReportPublicIp), ip, ct); }
                catch (Exception ex) { logger.LogDebug("Öffentliche IP nicht gemeldet: {Message}", ex.Message); }
            }, CancellationToken.None);
        });
        connection.On(nameof(IAgentHubClient.Uninstall), () =>
        {
            Received("Deinstallieren");
            _ = OperatingSystem.IsWindows() && _uninstallReports
                ? uninstaller.RunReportedAsync(() => connection.InvokeAsync<UninstallTicketDto?>(nameof(IAgentHubServer.UninstallStarted), ct))
                : uninstaller.RunAsync(() => connection.InvokeAsync(nameof(IAgentHubServer.ConfirmUninstall), ct));
        });

        try
        {
            await connection.StartAsync(ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new AgentRejectedException();
        }
        catch (System.Net.WebSockets.WebSocketException ex) when (ex.Message.Contains("'401'", StringComparison.Ordinal))
        {
            // Beim reinen WebSocket-Transport kommt 401 als WebSocketException an.
            throw new AgentRejectedException();
        }

        logger.LogInformation("Verbunden mit {Hub}", hubUrl);
        connected();
        Volatile.Write(ref _rejoining, false);
        ownComputer.Server = connection;
        adminAccount.Connected(access => connection.InvokeAsync(nameof(IAgentHubServer.ReportAdminAccess), access, ct));
        checks.Connected((results, token) => connection.InvokeAsync(nameof(IAgentHubServer.ReportChecks), results, token), result => connection.SendAsync(nameof(IAgentHubServer.ReportLive), result, ct),
            states => connection.SendAsync(nameof(IAgentHubServer.ReportSensors), states, ct));
        await tools.ConnectedAsync(states => connection.SendAsync(nameof(IAgentHubServer.ReportTools), states, ct));
        ui.ReportInventory = () => ReportInventoryAsync(connection, InventoryReasons.Request, ct);
        log.Resolve(nameof(AgentConnectionService)); // steht die Verbindung, sind frühere Verbindungsfehler erledigt
        var revision = updates.Revision;
        updater.Server = connection;
        // Ohne auf Antwort zu warten: Ein Server vor 0.70.4 kennt die Meldung nicht und übergeht sie.
        await sessions.ConnectedAsync(now => connection.SendAsync(nameof(IAgentHubServer.ReportSessions), now, ct));
        guard.Connected(report => connection.InvokeAsync(nameof(IAgentHubServer.ReportGuard), report, ct));
        scripts.Connected(result => connection.InvokeAsync(nameof(IAgentHubServer.ReportScript), result, ct));
        guests.Connected(found => connection.InvokeAsync(nameof(IAgentHubServer.ReportGuests), found, ct));
        var fullAt = await ReportConnectedAsync(connection, ct);
        defender.Connected(found => connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), found, ct));
        await updater.ConnectedAsync(ct); // ab hier gilt eine frisch installierte Version als übernommen

        var upload = new LogUpload(log, (part, token) => connection.InvokeAsync<AgentLogReply>(nameof(IAgentHubServer.StoreLog), part, token));
        using var uploading = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = upload.RunAsync(uploading.Token);
        _ = InstallReports.SendAsync(report => connection.InvokeAsync(nameof(IAgentHubServer.ReportInstall), report, uploading.Token), logger, uploading.Token);
        _ = ReportInstallsAsync(connection, uploading.Token);
        _ = ownComputer.ClaimAsync(connection, uploading.Token);
        _ = MoveHomeAsync(closed, uploading.Token);
        try
        {
            var lastInventory = DateTime.UtcNow;
            // Das Inventar läuft nebenher (ab 0.103.4): Es kann Minuten dauern, und ohne Lebenszeichen stünde das Gerät so lange auf „Offline“.
            var running = Task.FromResult(true);
            if (fullAt <= DateTime.UtcNow) (running, fullAt) = (BesideAsync(connection, InventoryReasons.Connect, ct), null);
            var since = DateTime.UtcNow;
            using var timer = new PeriodicTimer(AgentProtocol.HeartbeatInterval);
            while (true)
            {
                var tick = timer.WaitForNextTickAsync(ct).AsTask();
                if (await Task.WhenAny(tick, closed.Task) == closed.Task || connection.State != HubConnectionState.Connected)
                {
                    // Gewollt, das steht schon im Protokoll.
                    if (Interlocked.Exchange(ref _rejoining, false)) return;
                    throw new InvalidOperationException($"Verbindung nach {(DateTime.UtcNow - since).TotalMinutes:0} Minuten getrennt, verbinde neu.{(reason is null ? "" : $" Grund: {reason.Message}")}");
                }
                if (!await tick)
                    return;

                guard.Beat();
                var beat = System.Diagnostics.Stopwatch.StartNew();
                await connection.InvokeAsync(nameof(IAgentHubServer.Heartbeat),
                    new HeartbeatDto(DateTimeOffset.UtcNow, _uptime.Elapsed), ct);
                logger.LogTrace("Lebenszeichen beantwortet nach {Ms} ms, der Agent belegt {Memory} MB", beat.ElapsedMilliseconds, Environment.WorkingSet / 1_048_576);

                while (updates.TryPeekResult(out var done))
                {
                    try { await connection.InvokeAsync(nameof(IAgentHubServer.ReportJobResult), done, ct); }
                    catch (Microsoft.AspNetCore.SignalR.HubException ex) { logger.LogDebug("Auftragsergebnis nicht angenommen: {Message}", ex.Message); } // Server vor 0.46.0
                    updates.DropResult();
                }

                // Fertiger Update-Suchlauf: Ergebnis gleich melden, sonst fehlt es im Cockpit bis zum nächsten Inventar.
                if (!running.IsCompleted) { lastInventory = DateTime.UtcNow; continue; }
                if (!await running) { running = Task.FromResult(true); fullAt = DateTime.UtcNow + GapPause; }
                var current = updates.Revision;
                var late = fullAt is { } at && DateTime.UtcNow >= at;
                // Hat etwas nicht geantwortet, etwa kurz nach dem Start, fragt der Agent bald noch einmal (ab 0.80.1).
                var again = inventory.Unfinished && DateTime.UtcNow - lastInventory >= GapPause;
                if (late || again || current != revision || DateTime.UtcNow - lastInventory >= TimeSpan.FromMinutes(Volatile.Read(ref _inventoryMinutes)))
                {
                    var why = late ? _started ? InventoryReasons.Connect : InventoryReasons.Start : current != revision ? InventoryReasons.Updates : InventoryReasons.Schedule;
                    (fullAt, _started) = (null, true);
                    revision = current;
                    running = BesideAsync(connection, why, ct);
                    lastInventory = DateTime.UtcNow;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await AnnounceShutdownAsync(connection, upload);
            throw;
        }
        finally { uploading.Cancel(); }
    }

    /// <summary>Beendet die Verbindung, wenn der Agent zur Hauptadresse wechseln soll (ab 0.107.0).</summary>
    private async Task MoveHomeAsync(TaskCompletionSource closed, CancellationToken ct)
    {
        if (!await addresses.HomewardAsync(ct)) return;
        Volatile.Write(ref _rejoining, true);
        closed.TrySetResult();
    }

    private AgentActionResult RestartService(AgentActionRequest request)
    {
        logger.LogInformation("Neustart des Agents angefordert von {User}", request.RequestedBy);
        try { if (ServiceRestart.Prepare() is { } reason) return new AgentActionResult(false, reason); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return new AgentActionResult(false, $"Der Neustart ließ sich nicht vorbereiten: {ex.Message}"); }
        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => lifetime.StopApplication(), TaskScheduler.Default);
        return new AgentActionResult(true, "Der Agent startet neu.");
    }

    /// <summary>Führt auf Wunsch des Administrators den früheren Eintrag dieses Geräts weiter (ab 0.65.0).</summary>
    private AgentActionResult Rejoin(AgentActionRequest request, TaskCompletionSource closed)
    {
        if (!Guid.TryParse(request.Args.GetValueOrDefault("id"), out var id) || request.Args.GetValueOrDefault("secret") is not { Length: > 0 } secret || stateStore.Load() is not { } state)
            return new AgentActionResult(false, "Der Auftrag ist unvollständig.");
        try { stateStore.Save(state with { AgentId = id, AgentSecret = secret }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new AgentActionResult(false, $"Die Zugangsdaten ließen sich nicht speichern: {ex.Message}"); }
        logger.LogInformation("Führe den früheren Eintrag {AgentId} weiter und verbinde neu", id);
        // Der Server trennt den bisherigen Eintrag selbst, oft noch vor dem Agent.
        Volatile.Write(ref _rejoining, true);
        // Erst die Antwort hinausgehen lassen, dann mit den neuen Zugangsdaten verbinden.
        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => closed.TrySetResult(), TaskScheduler.Default);
        return new AgentActionResult(true, "Der Agent verbindet sich neu.");
    }

    /// <summary>Die Verbindung endet gleich mit Absicht, weil der Agent unter dem früheren Eintrag weitermacht.</summary>
    private bool _rejoining;
    private volatile bool _compare;
    /// <summary>Der Server wartet nach der Deinstallation auf das Ergebnis (ab 0.98.0).</summary>
    private volatile bool _uninstallReports;
    /// <summary>Seit dem Start des Agents gab es schon ein vollständiges Inventar.</summary>
    private bool _started;
    /// <summary>Wann der Server zuletzt ein vollständiges Inventar angenommen hat. Brach die Verbindung vorher ab, fehlt es dort noch.</summary>
    private DateTime? _delivered;
    private static readonly TimeSpan GapPause = TimeSpan.FromMinutes(10);
    /// <summary>Kommt die Verbindung oft weg, nicht jedes Mal alles neu sammeln.</summary>
    private static readonly TimeSpan ReconnectPause = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Nach dem Verbinden zuerst nur das Nötigste, das vollständige Inventar etwas später (ab 0.78.0): nach dem Einschalten soll es den Start nicht bremsen,
    /// und nach einem Neustart des Servers sollen nicht alle Geräte zugleich kommen.
    /// </summary>
    /// <returns>Wann das vollständige folgt, null = nicht nötig oder schon geschehen.</returns>
    private async Task<DateTime?> ReportConnectedAsync(HubConnection connection, CancellationToken ct)
    {
        var last = _delivered;
        var booted = DateTimeOffset.UtcNow - PlatformInfoFactory.BootTime() < TimeSpan.FromMinutes(10);
        await SendAsync(connection, inventory.Quick(), InventoryReasons.Connect, ct);
        // Frisch installiert oder nur der Dienst neu gestartet: Am Server warten womöglich leere Reiter, das vollständige folgt sofort.
        if (last is null && !booted) { _started = true; return DateTime.UtcNow; }
        return last is { } at && DateTime.UtcNow - at < ReconnectPause ? null : DateTime.UtcNow + (booted && last is null ? TimeSpan.FromSeconds(Random.Shared.Next(120, 300)) : TimeSpan.FromSeconds(Random.Shared.Next(15, 180)));
    }

    /// <returns>false: nicht angekommen, der Agent versucht es bald noch einmal.</returns>
    private async Task<bool> BesideAsync(HubConnection connection, string why, CancellationToken ct)
    {
        try { await Task.Run(() => ReportInventoryAsync(connection, why, ct), ct); }
        catch (Exception ex) when (ct.IsCancellationRequested || connection.State != HubConnectionState.Connected) { logger.LogDebug("Inventar abgebrochen, die Verbindung ist weg: {Message}", ex.Message); }
        catch (Exception ex) { logger.LogWarning("Inventar nicht gemeldet, neuer Versuch in {Minutes} Minuten: {Message}", GapPause.TotalMinutes, ex.Message); return false; }
        return true;
    }

    /// <summary>Immer nur eins zur Zeit: Zwei zugleich lesen dasselbe doppelt und bremsen sich gegenseitig.</summary>
    private readonly SemaphoreSlim _inventory = new(1, 1);

    /// <summary>Lehnt der Server das Inventar ab, bleibt die Verbindung trotzdem stehen (ab 0.52.0). Der nächste Versuch folgt mit dem nächsten Inventar.</summary>
    private async Task ReportInventoryAsync(HubConnection connection, string why, CancellationToken ct)
    {
        await _inventory.WaitAsync(ct);
        var watch = Stopwatch.StartNew();
        try
        {
            // Ohne auf Antwort zu warten: Ein Server vor 0.65.0 kennt die Meldung nicht und übergeht sie.
            await connection.SendAsync(nameof(IAgentHubServer.ReportInventoryStarted), ct);
            var data = inventory.Collect(fresh: why is InventoryReasons.Request or InventoryReasons.Start);
            var collected = watch.Elapsed;
            if (_compare)
            {
                var sums = InventoryCollector.Sums(data);
                var sync = new InventorySyncDto(sums, why);
                var needed = await connection.InvokeAsync<IReadOnlyList<string>>(nameof(IAgentHubServer.CompareInventory), sync, ct) ?? [.. sums.Keys];
                data = InventoryCollector.Only(data, needed.ToHashSet()) with { Sync = sync };
                logger.LogDebug("Inventar: {Needed} von {All} Bereichen geändert", needed.Count, sums.Count);
            }
            await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), data, ct);
            _delivered = DateTime.UtcNow;
            logger.LogDebug("Inventar gemeldet ({Why}), gesammelt in {Collected:0.0} s, angenommen nach {Total:0.0} s", why, collected.TotalSeconds, watch.Elapsed.TotalSeconds);
        }
        catch (Microsoft.AspNetCore.SignalR.HubException ex) { logger.LogWarning("Server hat das Inventar nicht angenommen: {Message}", ex.Message); }
        finally
        {
            _inventory.Release();
            MemoryRelief.Soon();
        }
    }

    /// <summary>Einen Teil des Inventars sofort neu melden (ab 0.84.0). Beantwortet ist der Auftrag, wenn der Server ihn gespeichert hat.</summary>
    private async Task<AgentActionResult> SectionAsync(HubConnection connection, AgentActionRequest request, CancellationToken ct)
    {
        try
        {
            var name = request.Args.GetValueOrDefault("section") ?? "";
            if (await Task.Run(() => inventory.Section(name), ct) is not { } data) return new(false, "Diesen Teil kennt der Agent nicht.");
            // Hat genau das Gefragte nicht geantwortet, gibt es keinen neuen Stand.
            if (name switch { LiveSections.General => data.Details is null, LiveSections.Status => data.Health is null, LiveSections.Drives => data.Drives is null || data.Incomplete!.Contains(InventorySections.Drives), LiveSections.Network => data.Network is null, LiveSections.Hardware => data.Hardware?.Firmware is null,
                    LiveSections.Memory => data.Hardware?.Memory is null, _ => data.Hardware?.Monitors is null }) return new(false, "Das Gerät hat darauf nicht geantwortet.");
            await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), data, ct);
            return new(true, "Neu abgefragt.");
        }
        catch (Exception ex) when (ex is Microsoft.AspNetCore.SignalR.HubException or InvalidOperationException or IOException) { return new(false, $"Der Stand ließ sich nicht melden: {ex.Message}"); }
    }

    private async Task SendAsync(HubConnection connection, InventoryDto data, string why, CancellationToken ct)
    {
        try { await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), data with { Sync = new InventorySyncDto(new Dictionary<string, string>(), why) }, ct); }
        catch (Microsoft.AspNetCore.SignalR.HubException ex) { logger.LogWarning("Server hat das Inventar nicht angenommen: {Message}", ex.Message); }
    }

    private static readonly TimeSpan ShutdownTime = TimeSpan.FromSeconds(4);

    /// <summary>Fährt das Gerät herunter (ab 0.47.0) oder wird der Agent dort deinstalliert (ab 0.62.0), erfährt der Server es noch über die offene Verbindung.</summary>
    private async Task AnnounceShutdownAsync(HubConnection connection, LogUpload upload)
    {
        try
        {
            var kind = uninstaller.IsLocalUninstall ? ShutdownKind.Removed : await ShutdownWatcher.DetectAsync();
            if (kind is null) return;
            logger.LogInformation("Melde dem Server: {Kind}", kind);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await connection.InvokeAsync(nameof(IAgentHubServer.ReportShutdown), kind, limit.Token);
            // Danach noch schnell der letzte Stand (ab 0.78.0). Was in der kurzen Zeit nicht fertig wird, kommt mit dem Inventar nach dem nächsten Start.
            if (kind == ShutdownKind.Removed) return;
            using var last = new CancellationTokenSource(ShutdownTime);
            // Auch die letzten Zeilen des Logs, gerade die helfen später bei der Fehlersuche.
            var lines = upload.SendAsync(last.Token).ContinueWith(t => t.Exception, TaskScheduler.Default);
            var data = await Task.Run(() => inventory.Quick(software: true, last.Token), CancellationToken.None).WaitAsync(last.Token);
            await SendAsync(connection, data, InventoryReasons.Shutdown, last.Token);
            await lines.WaitAsync(last.Token);
        }
        catch (Exception ex) { logger.LogWarning("Abmeldung nicht gemeldet: {Message}", ex.Message); }
    }

    private Uri ValidateServerUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            throw new InvalidOperationException($"Ungültige ServerUrl: '{value}'");
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && options.Value.AllowInsecureHttp))
            throw new InvalidOperationException("ServerUrl muss https:// verwenden (AllowInsecureHttp nur für Tests).");
        return uri;
    }

    private sealed class AgentRejectedException : Exception;
}
