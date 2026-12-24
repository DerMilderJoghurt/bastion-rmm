using System.Diagnostics;
using System.Net;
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
    RegistrationClient registration,
    InventoryCollector inventory,
    ServerCertificateValidator certificateValidator,
    RemoteDesktopHost remoteDesktop,
    Bastion.Agent.Remote.Background.BackgroundHost background,
    AgentUpdater updater,
    AgentToolInstaller tools,
    ExtensionInstaller extensions,
    PackageSetup packages,
    AgentUninstaller uninstaller,
    Bastion.Agent.Actions.AgentActionRunner actions,
    Bastion.Agent.Channels.RemoteChannelHost channels,
    Bastion.Agent.Actions.UpdateManager updates,
    Bastion.Agent.Discovery.NetworkScanner scanner,
    Bastion.Agent.Network.SpeedTest speedTest,
    Bastion.Agent.Actions.LogBuffer log,
    Bastion.Agent.Channels.OwnComputer ownComputer,
    PublicIpLookup publicIp,
    Bastion.Agent.Interface.InterfaceRequests ui,
    Bastion.Agent.Interface.ChatRooms chat,
    Bastion.Agent.RustDesk.RustDeskManager rustDesk,
    Bastion.Agent.Actions.AdminAccountKeeper adminAccount,
    Bastion.Agent.Actions.FieldScriptRunner fieldScripts,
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
        uninstaller.ForgetLocal();

        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (uninstaller.IsUninstalling)
            {
                // Das Deinstallationsskript beendet den Dienst gleich; bis dahin nichts mehr tun.
                await Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
                break;
            }
            try
            {
                var state = await EnsureRegisteredAsync(stoppingToken);
                await RunConnectionAsync(state, () => attempt = 0, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (AgentRejectedException)
            {
                logger.LogWarning("Server kennt diesen Agent nicht mehr. Zugangsdaten werden verworfen, Neuregistrierung folgt.");
                stateStore.Delete();
            }
            catch (Exception ex)
            {
                logger.LogWarning("Verbindung fehlgeschlagen: {Message}", ex.Message);
            }

            adminAccount.Disconnected();
            var delay = RetryDelays[Math.Min(attempt++, RetryDelays.Length - 1)];
            // Etwas Zufall, damit nach einem Server-Neustart nicht alle Agents gleichzeitig kommen.
            delay += TimeSpan.FromMilliseconds(Random.Shared.Next(0, 3000));
            if (!stoppingToken.IsCancellationRequested) logger.LogDebug("Nächster Verbindungsversuch in {Seconds:0} Sekunden", delay.TotalSeconds);
            await Task.Delay(delay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
        logger.LogInformation("Bastion Agent {Version} endet nach {Hours:0.0} Stunden", InventoryCollector.AgentVersion, _uptime.Elapsed.TotalHours);
        if (uninstaller.IsLocalUninstall) await uninstaller.FinishLocalAsync();
    }

    private async Task<AgentState> EnsureRegisteredAsync(CancellationToken ct)
    {
        var existing = stateStore.Load();
        if (existing is not null)
            return existing;

        var opts = options.Value;
        var serverUrl = ValidateServerUrl(opts.ServerUrl);
        if (string.IsNullOrWhiteSpace(opts.EnrollmentToken))
            throw new InvalidOperationException("Kein EnrollmentToken konfiguriert und noch nicht registriert.");

        logger.LogInformation("Registriere Agent bei {Server}", serverUrl);
        var response = await registration.RegisterAsync(serverUrl, new RegisterRequest(
            opts.EnrollmentToken,
            Environment.MachineName,
            inventory.Collect().OsPlatform,
            InventoryCollector.AgentVersion,
            AgentProtocol.Version), ct);

        var state = new AgentState(response.AgentId, response.AgentSecret, serverUrl.ToString());
        stateStore.Save(state);
        logger.LogInformation("Registrierung erfolgreich, Agent-ID {AgentId}", state.AgentId);
        return state;
    }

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
            await ReportInventoryAsync(connection, "auf Anforderung", ct);
        });
        connection.On<ServerInfoDto>(nameof(IAgentHubClient.ServerInfo), info =>
        {
            Received("Angaben zum Server");
            updater.PinServerKey(info);
            extensions.Apply(info.Extensions, ct);
            var minutes = IntervalOf(info);
            if (Interlocked.Exchange(ref _inventoryMinutes, minutes) != minutes) logger.LogInformation("Inventar ab jetzt alle {Minutes} Minuten", minutes);
        });
        connection.On<RemoteDesktopRequest>(nameof(IAgentHubClient.StartRemoteDesktop), request => { if (request.Background) background.Start(request, ct); else remoteDesktop.Start(request, ct); });
        connection.On<UpdateOfferDto>(nameof(IAgentHubClient.OfferUpdate), offer => { Received($"Agent {offer.Version} angeboten"); updater.Offer(offer); });
        connection.On<IReadOnlyList<ToolOfferDto>>(nameof(IAgentHubClient.OfferTools), offers => { Received($"Zusatzprogramme angeboten: {string.Join(", ", offers.Select(o => $"{o.Name} {o.Version}"))}"); tools.Offer(offers); });
        connection.On<RemoteChannelRequest>(nameof(IAgentHubClient.StartChannel), request => channels.Start(request, ct));
        connection.On<AgentActionRequest, AgentActionResult>(nameof(IAgentHubClient.RunAction), request => request.Kind == AgentActions.Rejoin ? Task.FromResult(Rejoin(request, closed)) : request.Kind == AgentActions.AgentRestart ? Task.FromResult(RestartService(request)) : actions.RunAsync(request));
        connection.On<AgentInterfaceDto>(nameof(IAgentHubClient.ConfigureInterface), config => { Received("Einstellungen für das Agent-Fenster"); ui.Configure(config); });
        connection.On<ChatConfigDto>(nameof(IAgentHubClient.ConfigureChat), config => { Received("Einstellungen für den Chat"); chat.Configure(config); });
        connection.On<ChatRoomDto>(nameof(IAgentHubClient.ChatChanged), room => { Received("Neuer Stand im Chat"); chat.Changed(room); });
        connection.On<ChatTypingDto>(nameof(IAgentHubClient.ChatTyping), chat.Typing);
        connection.On<PackageSetupDto>(nameof(IAgentHubClient.ConfigurePackages), setup => { Received("Paketquellen"); packages.Configure(setup); });
        connection.On<Guid, IReadOnlyList<FieldScriptDto>>(nameof(IAgentHubClient.RunFieldScripts), (run, scripts) => { Received($"Skripte für eigene Felder ({scripts.Count})"); fieldScripts.Start(run, scripts, ct); });
        fieldScripts.Finished = (run, results) => connection.InvokeAsync(nameof(IAgentHubServer.ReportFieldScripts), run, results, ct);
        speedTest.Finished = test => connection.InvokeAsync(nameof(IAgentHubServer.ReportSpeedTest), test, ct);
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
            _ = uninstaller.RunAsync(() => connection.InvokeAsync(nameof(IAgentHubServer.ConfirmUninstall), ct));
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
        ownComputer.Server = connection;
        adminAccount.Connected(access => connection.InvokeAsync(nameof(IAgentHubServer.ReportAdminAccess), access, ct));
        ui.ReportInventory = () => ReportInventoryAsync(connection, "aus dem Agent-Fenster", ct);
        log.Resolve(nameof(AgentConnectionService)); // steht die Verbindung, sind frühere Verbindungsfehler erledigt
        var revision = updates.Revision;
        updater.Server = connection;
        await ReportInventoryAsync(connection, "nach dem Verbinden", ct);
        await updater.ConnectedAsync(ct); // ab hier gilt eine frisch installierte Version als übernommen

        try
        {
            var lastInventory = DateTime.UtcNow;
            var since = DateTime.UtcNow;
            using var timer = new PeriodicTimer(AgentProtocol.HeartbeatInterval);
            while (true)
            {
                var tick = timer.WaitForNextTickAsync(ct).AsTask();
                if (await Task.WhenAny(tick, closed.Task) == closed.Task || connection.State != HubConnectionState.Connected)
                    throw new InvalidOperationException($"Verbindung nach {(DateTime.UtcNow - since).TotalMinutes:0} Minuten getrennt, verbinde neu.{(reason is null ? "" : $" Grund: {reason.Message}")}");
                if (!await tick)
                    return;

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
                var current = updates.Revision;
                if (current != revision || DateTime.UtcNow - lastInventory >= TimeSpan.FromMinutes(Volatile.Read(ref _inventoryMinutes)))
                {
                    var why = current != revision ? "nach der Suche nach Updates" : "nach Zeitplan";
                    revision = current;
                    await ReportInventoryAsync(connection, why, ct);
                    lastInventory = DateTime.UtcNow;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await AnnounceShutdownAsync(connection);
            throw;
        }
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
        // Erst die Antwort hinausgehen lassen, dann mit den neuen Zugangsdaten verbinden.
        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => closed.TrySetResult(), TaskScheduler.Default);
        return new AgentActionResult(true, "Der Agent verbindet sich neu.");
    }

    /// <summary>Lehnt der Server das Inventar ab, bleibt die Verbindung trotzdem stehen (ab 0.52.0). Der nächste Versuch folgt mit dem nächsten Inventar.</summary>
    private async Task ReportInventoryAsync(HubConnection connection, string why, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        // Ohne auf Antwort zu warten: Ein Server vor 0.65.0 kennt die Meldung nicht und übergeht sie.
        await connection.SendAsync(nameof(IAgentHubServer.ReportInventoryStarted), ct);
        try
        {
            var data = inventory.Collect();
            var collected = watch.Elapsed;
            await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), data, ct);
            logger.LogDebug("Inventar gemeldet ({Why}), gesammelt in {Collected:0.0} s, angenommen nach {Total:0.0} s", why, collected.TotalSeconds, watch.Elapsed.TotalSeconds);
        }
        catch (Microsoft.AspNetCore.SignalR.HubException ex) { logger.LogWarning("Server hat das Inventar nicht angenommen: {Message}", ex.Message); }
        finally { MemoryRelief.Soon(); }
    }

    /// <summary>Fährt das Gerät herunter (ab 0.47.0) oder wird der Agent dort deinstalliert (ab 0.62.0), erfährt der Server es noch über die offene Verbindung.</summary>
    private async Task AnnounceShutdownAsync(HubConnection connection)
    {
        try
        {
            var kind = uninstaller.IsLocalUninstall ? ShutdownKind.Removed : await ShutdownWatcher.DetectAsync();
            if (kind is null) return;
            logger.LogInformation("Melde dem Server: {Kind}", kind);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await connection.InvokeAsync(nameof(IAgentHubServer.ReportShutdown), kind, limit.Token);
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
