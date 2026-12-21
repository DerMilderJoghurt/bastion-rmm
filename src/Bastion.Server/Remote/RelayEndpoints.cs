using System.Net.WebSockets;
using Bastion.Server.Auth;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Bastion.Server.Remote;

/// <summary>
/// Relay für die Fernwartung: Browser und Agent bauen je einen WebSocket über denselben HTTPS-Port auf,
/// der Server reicht die Nachrichten unverändert durch. Kein zusätzlicher Port, kein TURN-Server.
/// </summary>
public static class RelayEndpoints
{
    private const int BufferSize = 64 * 1024;

    public static IEndpointRouteBuilder MapRelayEndpoints(this IEndpointRouteBuilder app)
    {
        // Browser: braucht die normale Admin-Anmeldung (Fallback-Richtlinie, Cookie).
        app.Map("/relay/{id:guid}/viewer", ViewerAsync);

        // Agent: meldet sich mit Agent-ID und Geheimnis an und darf nur Sitzungen für sich selbst annehmen.
        app.Map("/relay/{id:guid}/agent", AgentAsync)
            .RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        return app;
    }

    private static async Task ViewerAsync(Guid id, HttpContext http, RemoteSessionStore store, ILogger<RemoteSession> logger)
    {
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = 400; return; }
        // Schutz vor Cross-Site-WebSocket-Hijacking: nur Seiten vom selben Host dürfen verbinden.
        if (!IsSameOrigin(http)) { http.Response.StatusCode = 403; return; }

        var session = store.Find(id);
        if (session is null || !session.TryClaimViewer()) { http.Response.StatusCode = 404; return; }

        using var socket = await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        session.Viewer.TrySetResult(socket);
        await RunAsync(session, socket, session.Agent.Task, "Browser", store, logger);
    }

    private static async Task AgentAsync(Guid id, HttpContext http, RemoteSessionStore store, ILogger<RemoteSession> logger)
    {
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = 400; return; }
        var agentId = Guid.Parse(http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value);

        var session = store.Find(id);
        if (session is null || session.AgentId != agentId || !session.TryClaimAgent()) { http.Response.StatusCode = 404; return; }

        using var socket = await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        session.Agent.TrySetResult(socket);
        logger.LogInformation("Fernwartung {Session}: Agent {AgentId} verbunden", session.Id, agentId);
        await RunAsync(session, socket, session.Viewer.Task, "Agent", store, logger);
    }

    /// <summary>Wartet auf die Gegenseite und pumpt dann alles, was auf <paramref name="own"/> ankommt, dorthin.</summary>
    private static async Task RunAsync(RemoteSession session, WebSocket own, Task<WebSocket> otherTask, string side,
        RemoteSessionStore store, ILogger logger)
    {
        var ct = session.Ended.Token;
        try
        {
            var other = await otherTask.WaitAsync(RemoteSessionStore.PairingTimeout, ct);
            await PumpAsync(own, other, ct);
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Fernwartung {Session}: Gegenseite von {Side} hat sich nicht gemeldet", session.Id, side);
            await CloseQuietlyAsync(own, WebSocketCloseStatus.EndpointUnavailable, "Gegenseite nicht erreichbar");
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            if (!session.Ended.IsCancellationRequested)
                logger.LogInformation("Fernwartung {Session} beendet ({Side} hat getrennt)", session.Id, side);
            store.Remove(session);
            await CloseQuietlyAsync(own, WebSocketCloseStatus.NormalClosure, "Sitzung beendet");
        }
    }

    internal static async Task PumpAsync(WebSocket from, WebSocket to, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        while (!ct.IsCancellationRequested)
        {
            var result = await from.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return;
            // Nachrichtengrenzen bleiben erhalten: Teilstücke gehen mit demselben EndOfMessage-Flag weiter.
            await to.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, ct);
        }
    }

    private static async Task CloseQuietlyAsync(WebSocket socket, WebSocketCloseStatus status, string reason)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await socket.CloseOutputAsync(status, reason, timeout.Token);
        }
        catch (Exception) { }
    }

    internal static bool IsSameOrigin(HttpContext http)
    {
        var origin = http.Request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin)) return false;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
               && string.Equals(uri.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}
