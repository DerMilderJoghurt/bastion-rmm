using System.Net.WebSockets;
using Bastion.Server.Auth;
using Bastion.Server.Users;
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
        // Nur der Benutzer, der die Sitzung gestartet hat (Recht wurde dabei geprüft).
        if (session is null || session.UserId is { } owner && owner != UserAccess.GetUserId(http.User)
            || !session.TryClaimViewer()) { http.Response.StatusCode = 404; return; }

        using var socket = await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        session.ViewerIp = http.Connection.RemoteIpAddress?.ToString() ?? "";
        session.Viewer.TrySetResult(socket);
        var allow = session.Kind switch
        {
            RemoteSession.DesktopKind => (Func<ArraySegment<byte>, bool>)(m => AllowsDesktop(session, m[0])),
            RemoteChannelKinds.Files => FilesFilter(session, http.RequestServices.GetRequiredService<IServiceScopeFactory>(), logger),
            _ => null,
        };
        await RunAsync(session, socket, session.Agent.Task, "Browser", store, http.RequestServices.GetRequiredService<IServiceScopeFactory>(), logger, allow);
    }

    /// <summary>
    /// Fernwartung: Was ein fehlendes Recht oder eine Regel verbietet, kommt nicht beim Agent an, bei „nur zusehen“ also weder Maus noch Tastatur.
    /// In verschlüsselte Nachrichten kann der Server nicht hineinsehen, dort prüft der Agent dasselbe (<see cref="RemoteDesktopRequest.Allows"/>).
    /// </summary>
    internal static bool AllowsDesktop(RemoteSession session, byte type)
        => type is RemoteDesktopProtocol.Handshake or RemoteDesktopProtocol.Sealed ? session.Sealed
            : (!session.ViewOnly || IsAllowedForViewer(type)) && !session.Deny.Contains(type);

    /// <summary>
    /// Dateibrowser: Ohne Recht „Dateien bearbeiten“ nur Lesen durchlassen. Schreibende Anfragen und Downloads
    /// landen im Protokoll (der Server sieht die Anfragen, die Dateiinhalte reicht er nur durch).
    /// </summary>
    private static Func<ArraySegment<byte>, bool> FilesFilter(RemoteSession session, IServiceScopeFactory scopes, ILogger logger) => message =>
    {
        switch (message[0])
        {
            case RemoteFilesProtocol.Request:
                FileRequest? request;
                try { request = System.Text.Json.JsonSerializer.Deserialize<FileRequest>(message.AsSpan(1), System.Text.Json.JsonSerializerOptions.Web); }
                catch (System.Text.Json.JsonException) { return false; }
                if (request is null) return false;
                if (session.ViewOnly && !RemoteFilesProtocol.IsReadOnly(request.Op)) return false;
                if (session.Files is { } rights && (FileRights.For(request.Op) is not { } right || !rights.Contains(right))) return false;
                if (session.Option == RemoteSession.UploadOnly && (request.Op != RemoteFilesProtocol.OpUpload || request.Sub is not null)) return false;
                // Ganze Ordner: Die Pfade kommen aus dem Browser und dürfen nicht aus dem Zielordner herausführen. Der Agent prüft noch einmal.
                if (request.Sub is { Length: > 0 } sub && !RemoteFilesProtocol.IsInside(sub) || request.Folders?.All(RemoteFilesProtocol.IsInside) == false
                    || request.Op == RemoteFilesProtocol.OpUploadCheck && request.Paths?.All(RemoteFilesProtocol.IsInside) == false) return false;
                // Viele Dateien eines Ordners stehen zusammen im Protokoll, die nächste andere Anfrage schließt den Eintrag ab.
                if (request is { Op: RemoteFilesProtocol.OpUpload, Sub.Length: > 0 })
                {
                    if (session.Uploads.Add(request.Path ?? "", $"{request.Sub}/{request.Name}") is { } full) _ = AuditAsync(scopes, session, "files.upload", full, logger);
                    return true;
                }
                if (session.Uploads.Take() is { } uploads) _ = AuditAsync(scopes, session, "files.upload", uploads, logger);
                if (request.Op is RemoteFilesProtocol.OpRoots or RemoteFilesProtocol.OpList or RemoteFilesProtocol.OpHome
                    or RemoteFilesProtocol.OpUsage or RemoteFilesProtocol.OpProperties or RemoteFilesProtocol.OpSize or RemoteFilesProtocol.OpCleanup
                    or RemoteFilesProtocol.OpUploadCheck) return true;
                var details = request.Op switch
                {
                    RemoteFilesProtocol.OpUpload or RemoteFilesProtocol.OpMkdir => $"{request.Path} → {request.Name}",
                    RemoteFilesProtocol.OpMkdirs => $"{request.Path} → {UploadLog.Text(request.Folders ?? [], (request.Folders ?? []).Count, "Ordner")}",
                    RemoteFilesProtocol.OpRename => $"{request.Path} → {request.Name}",
                    RemoteFilesProtocol.OpCopy or RemoteFilesProtocol.OpMove => $"{Join(request.Paths)} → {request.Target}",
                    RemoteFilesProtocol.OpZip => $"{Join(request.Paths)} → {request.Target} ({request.Name})",
                    RemoteFilesProtocol.OpDownloadZip => Join(request.Paths),
                    RemoteFilesProtocol.OpAttributes => $"{request.Path}: {string.Join(", ", new[] { request.ReadOnly is { } ro ? (ro ? "schreibgeschützt" : "beschreibbar") : null, request.Hidden is { } h ? (h ? "versteckt" : "sichtbar") : null }.Where(x => x is not null))}",
                    RemoteFilesProtocol.OpSearch => SearchDetails(request),
                    RemoteFilesProtocol.OpCleanupRun => string.Join(", ", (request.Paths ?? []).Take(10).Select(CleanupName)),
                    _ => request.Path ?? "",
                };
                if (request.Op is RemoteFilesProtocol.OpUpload or RemoteFilesProtocol.OpDownload or RemoteFilesProtocol.OpDownloadZip)
                {
                    // Was fertig ist, erfährt der Server nicht. Alte Übertragungen fallen deshalb irgendwann heraus.
                    if (session.Transfers.Count >= 500) session.Transfers.Clear();
                    session.Transfers[request.Id] = details;
                }
                _ = AuditAsync(scopes, session, "files." + request.Op, details, logger);
                return true;
            case RemoteFilesProtocol.UploadChunk:
                return !session.ViewOnly && session.Files?.Contains(Users.Permissions.FilesEditUpload) != false;
            case RemoteFilesProtocol.Cancel:
                if (message.Count >= 5 && session.Transfers.Remove(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(1)), out var stopped)) _ = AuditAsync(scopes, session, "files.cancel", stopped, logger);
                else if (session.Uploads.Take() is { } half) _ = AuditAsync(scopes, session, "files.upload", half + " · abgebrochen", logger);
                return true;
            default:
                return false;
        }
    };

    internal static string SearchDetails(FileRequest request)
    {
        var search = request.Search ?? new FileSearch();
        static string Megabytes(long bytes) => $"{bytes / 1048576d:0.##} MB".Replace('.', ',');
        var filters = new[]
        {
            search.Text is { Length: > 0 } text ? $"„{(text.Length > 200 ? text[..200] + " …" : text)}“" : null,
            search.Extensions is { Count: > 0 } extensions ? string.Join(", ", extensions.Take(20)) + (extensions.Count > 20 ? " …" : "") : null,
            search.MinSize is { } min ? $"ab {Megabytes(min)}" : null,
            search.MaxSize is { } max ? $"bis {Megabytes(max)}" : null,
            search.After is { } after ? $"geändert ab {after:dd.MM.yyyy}" : null,
            search.Before is { } before ? $"geändert vor {before:dd.MM.yyyy}" : null,
            search.Folders == true ? "nur Ordner" : null,
        };
        return $"{string.Join(", ", filters.Where(f => f is not null))} in {request.Path ?? "allen Laufwerken"}";
    }

    internal static string CleanupName(string key) => key switch
    {
        CleanupKeys.Temp => "Temporäre Dateien",
        CleanupKeys.Trash => "Papierkorb",
        CleanupKeys.UpdateDownloads => "Heruntergeladene Updates",
        CleanupKeys.UpdateComponents => "Alte Systemdateien nach Updates",
        CleanupKeys.Packages => "Heruntergeladene Pakete",
        _ => key,
    };

    private static string Join(IReadOnlyList<string>? paths)
    {
        if (paths is null || paths.Count == 0) return "";
        var text = string.Join(", ", paths.Take(20));
        return paths.Count > 20 ? $"{text} … (+{paths.Count - 20})" : text;
    }

    private static async Task AuditAsync(IServiceScopeFactory scopes, RemoteSession session, string action, string details, ILogger logger, string? error = null)
    {
        // In wessen Sitzung der Dateibrowser läuft, steht in jeder Zeile, auch ohne die vom Öffnen daneben.
        if (session.Kind == RemoteChannelKinds.Files && RemoteFilesProtocol.AccountOf(session.Option) is { } account && action != "files.end") details += (details.Length > 0 ? " · " : "") + $"als {account}";
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AuditLog>()
                .WriteAsAsync(session.UserId, session.RequestedBy, action, AuditTarget.Device(session.AgentId, session.DeviceName), details, error: error, ip: session.ViewerIp.Length > 0 ? session.ViewerIp : null);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Protokolleintrag zur Sitzung {Session} fehlgeschlagen", session.Id); }
    }

    /// <summary>Hält Beginn und Ende für den Reiter „Zeiten“ fest.</summary>
    private static async Task WorkAsync(IServiceScopeFactory scopes, Func<Users.WorkTimes, Task> run)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<Users.WorkTimes>() is { } work) await run(work);
    }

    /// <summary>Ende einer Sitzung mit Dauer; hat sich das Gerät nie gemeldet, als Fehlschlag.</summary>
    private static Task LogEndAsync(RemoteSession session, IServiceScopeFactory scopes, ILogger logger)
    {
        if (session.Uploads.Take() is { } uploads) _ = AuditAsync(scopes, session, "files.upload", uploads, logger);
        // Hat nie ein Browser verbunden (Fenster gleich wieder zu), gab es keine Sitzung.
        if (session.Option == RemoteSession.UploadOnly || !session.Viewer.Task.IsCompletedSuccessfully || !session.TryClaimEndLog()) return Task.CompletedTask;
        var connected = session.Agent.Task.IsCompletedSuccessfully;
        return AuditAsync(scopes, session, EndAction(session.Kind, session.Option), connected ? $"Dauer {Duration(DateTimeOffset.UtcNow - session.CreatedUtc)}" : "", logger,
            connected ? null : "Das Gerät hat sich nicht gemeldet.");
    }

    internal static string EndAction(string kind, string? option) => kind switch
    {
        RemoteChannelKinds.Shell when option?.StartsWith("pct:", StringComparison.Ordinal) == true => "proxmox.console.end",
        RemoteChannelKinds.Shell => "shell.end",
        RemoteChannelKinds.Files => "files.end",
        RemoteChannelKinds.Console => "proxmox.console.end",
        RemoteChannelKinds.Tunnel => "tunnel.close",
        RemoteChannelKinds.Net or RemoteSession.SshKind => "connect.end",
        RemoteSession.BackgroundKind => "background.end",
        _ => "remote.end",
    };

    internal static string Duration(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : t.TotalMinutes >= 1 ? $"{t.Minutes} min {t.Seconds} s" : $"{Math.Max(0, t.Seconds)} s";

    /// <summary>Liest „Dauer …“ aus dem Activity Feed zurück; null, wenn keine Dauer dasteht.</summary>
    internal static TimeSpan? ParseDuration(string details)
    {
        var m = System.Text.RegularExpressions.Regex.Match(details, @"^Dauer (?:(\d+) h )?(?:(\d+) min)? ?(?:(\d+) s)?$");
        if (!m.Success || details == "Dauer ") return null;
        int Part(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        return new TimeSpan(Part(1), Part(2), Part(3));
    }

    private static async Task AgentAsync(Guid id, HttpContext http, RemoteSessionStore store, ILogger<RemoteSession> logger)
    {
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = 400; return; }
        var agentId = Guid.Parse(http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value);

        var session = store.Find(id);
        if (session is null || session.AgentId != agentId || !session.TryClaimAgent()) { http.Response.StatusCode = 404; return; }

        using var socket = await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        session.Agent.TrySetResult(socket);
        if (session.Handler is { } handler)
        {
            try { await handler(socket); }
            finally
            {
                store.Remove(session);
                await CloseQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "Fertig");
            }
            return;
        }
        if (session.Kind == RemoteChannelKinds.Tunnel)
        {
            // Tunnel: Gegenseite ist der Server selbst (TunnelProxy), kein Browser-WebSocket.
            session.Viewer.TrySetResult(socket);
            var tunnels = http.RequestServices.GetRequiredService<TunnelStore>();
            var tunnel = tunnels.FindByRelay(session.Id);
            var services = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
            try
            {
                if (tunnel is not null) await WorkAsync(services, w => w.BeginAsync(session));
                if (tunnel is not null) await tunnel.RunAsync(socket, logger);
            }
            finally
            {
                store.Remove(session);
                if (tunnel is not null) tunnels.Close(tunnel);
                await WorkAsync(services, w => w.EndAsync(session.Id));
                await CloseQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "Tunnel beendet");
                await LogEndAsync(session, services, logger);
            }
            return;
        }
        logger.LogInformation("Fernwartung {Session}: Agent {AgentId} verbunden", session.Id, agentId);
        await RunAsync(session, socket, session.Viewer.Task, "Agent", store, http.RequestServices.GetRequiredService<IServiceScopeFactory>(), logger);
    }

    /// <summary>Wartet auf die Gegenseite und pumpt dann alles, was auf <paramref name="own"/> ankommt, dorthin.</summary>
    internal static async Task RunAsync(RemoteSession session, WebSocket own, Task<WebSocket> otherTask, string side,
        RemoteSessionStore store, IServiceScopeFactory scopes, ILogger logger, Func<ArraySegment<byte>, bool>? allow = null)
    {
        var ct = session.Ended.Token;
        try
        {
            var other = await otherTask.WaitAsync(RemoteSessionStore.PairingTimeout, ct);
            _ = WorkAsync(scopes, w => w.BeginAsync(session));
            await PumpAsync(own, other, ct, allow, session.Kind == RemoteChannelKinds.Files ? () => Interlocked.Exchange(ref session.LastData, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) : null,
                session.Kind == RemoteChannelKinds.Files ? type => type == RemoteFilesProtocol.Request : null);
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
            await WorkAsync(scopes, w => w.EndAsync(session.Id));
            await CloseQuietlyAsync(own, WebSocketCloseStatus.NormalClosure, "Sitzung beendet");
            await LogEndAsync(session, scopes, logger);
        }
    }

    internal static Task PumpAsync(WebSocket from, WebSocket to, CancellationToken ct, Func<byte, bool> allowType)
        => PumpAsync(from, to, ct, m => allowType(m[0]));

    /// <param name="allow">Prüft den Anfang jeder Nachricht (erstes Teilstück, bis 64 KB); false verwirft die ganze Nachricht.</param>
    /// <param name="whole">Nachrichten dieser Art kommen erst vollständig zusammen, bevor <paramref name="allow"/> sie prüft, höchstens <see cref="MaxWhole"/>.</param>
    internal static async Task PumpAsync(WebSocket from, WebSocket to, CancellationToken ct, Func<ArraySegment<byte>, bool>? allow = null, Action? data = null, Func<byte, bool>? whole = null)
    {
        var buffer = new byte[BufferSize];
        var startOfMessage = true;
        var dropping = false;
        while (!ct.IsCancellationRequested)
        {
            var result = await from.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return;
            data?.Invoke();
            if (startOfMessage && allow is not null && !result.EndOfMessage && result is { Count: > 0, MessageType: WebSocketMessageType.Binary } && whole?.Invoke(buffer[0]) == true)
            {
                if (await CollectAsync(from, buffer, result.Count, ct) is not { } message) return;
                if (message.Length > 0 && allow(message)) await to.SendAsync(message, WebSocketMessageType.Binary, true, ct);
                continue;
            }
            if (startOfMessage && allow is not null)
                dropping = result.MessageType != WebSocketMessageType.Binary || result.Count == 0 || !allow(new ArraySegment<byte>(buffer, 0, result.Count));
            startOfMessage = result.EndOfMessage;
            if (dropping) continue;
            // Nachrichtengrenzen bleiben erhalten: Teilstücke gehen mit demselben EndOfMessage-Flag weiter.
            await to.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, ct);
        }
    }

    internal const int MaxWhole = 256 * 1024;

    /// <summary>Rest einer angefangenen Nachricht. Leer, wenn sie zu groß ist, null, wenn die Verbindung endet.</summary>
    private static async Task<byte[]?> CollectAsync(WebSocket from, byte[] buffer, int count, CancellationToken ct)
    {
        using var message = new MemoryStream();
        message.Write(buffer, 0, count);
        while (true)
        {
            var next = await from.ReceiveAsync(buffer, ct);
            if (next.MessageType == WebSocketMessageType.Close) return null;
            if (message.Length + next.Count <= MaxWhole) message.Write(buffer, 0, next.Count); else message.SetLength(MaxWhole + 1);
            if (next.EndOfMessage) return message.Length > MaxWhole ? [] : message.ToArray();
        }
    }

    /// <summary>Nachrichten, die ein Betrachter ohne Steuerrecht schicken darf.</summary>
    internal static bool IsAllowedForViewer(byte type) => RemoteDesktopProtocol.IsViewOnlyAllowed(type);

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
