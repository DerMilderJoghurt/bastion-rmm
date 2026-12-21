using System.Diagnostics;
using System.Net;
using Bastion.Agent.Remote;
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
    AgentUpdater updater,
    ILogger<AgentConnectionService> logger) : BackgroundService
{
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    private readonly Stopwatch _uptime = Stopwatch.StartNew();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Bastion Agent {Version} startet ({Os})", InventoryCollector.AgentVersion, Environment.OSVersion);
        updater.CleanupAfterStart();

        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var state = await EnsureRegisteredAsync(stoppingToken);
                await RunConnectionAsync(state, stoppingToken);
                attempt = 0;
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

            var delay = RetryDelays[Math.Min(attempt++, RetryDelays.Length - 1)];
            // Etwas Zufall, damit nach einem Server-Neustart nicht alle Agents gleichzeitig kommen.
            delay += TimeSpan.FromMilliseconds(Random.Shared.Next(0, 3000));
            await Task.Delay(delay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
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

    private async Task RunConnectionAsync(AgentState state, CancellationToken ct)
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
            .WithAutomaticReconnect(new ForeverRetryPolicy())
            .Build();

        connection.On(nameof(IAgentHubClient.RequestInventory), async () =>
        {
            await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), inventory.Collect(), ct);
        });
        connection.On<ServerInfoDto>(nameof(IAgentHubClient.ServerInfo), info => updater.PinServerKey(info));
        connection.On<RemoteDesktopRequest>(nameof(IAgentHubClient.StartRemoteDesktop), request => remoteDesktop.Start(request, ct));
        connection.On<UpdateOfferDto>(nameof(IAgentHubClient.OfferUpdate), offer => updater.Offer(offer));
        connection.Reconnecting += ex =>
        {
            logger.LogWarning("Verbindung unterbrochen, verbinde neu: {Message}", ex?.Message);
            return Task.CompletedTask;
        };
        connection.Reconnected += async _ =>
        {
            logger.LogInformation("Wieder verbunden");
            await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), inventory.Collect(), ct);
        };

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
        await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), inventory.Collect(), ct);

        var lastInventory = DateTime.UtcNow;
        using var timer = new PeriodicTimer(AgentProtocol.HeartbeatInterval);
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (connection.State == HubConnectionState.Disconnected)
                throw new InvalidOperationException("Verbindung endgültig getrennt.");
            if (connection.State != HubConnectionState.Connected)
                continue;

            await connection.InvokeAsync(nameof(IAgentHubServer.Heartbeat),
                new HeartbeatDto(DateTimeOffset.UtcNow, _uptime.Elapsed), ct);

            if (DateTime.UtcNow - lastInventory >= AgentProtocol.InventoryInterval)
            {
                await connection.InvokeAsync(nameof(IAgentHubServer.ReportInventory), inventory.Collect(), ct);
                lastInventory = DateTime.UtcNow;
            }
        }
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

    private sealed class ForeverRetryPolicy : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext)
            => RetryDelays[Math.Min(retryContext.PreviousRetryCount, RetryDelays.Length - 1)]
               + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 3000));
    }
}
