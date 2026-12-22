using System.Net.WebSockets;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>
/// SSH, RDP und VPN (ab 0.49.0): Die Geräteseite stellt ein Ticket aus, „Bastion Connect“ löst es hier ein. Danach reicht
/// der Server die Rahmen aus <see cref="RemoteNetProtocol"/> zwischen PC und Agent durch.
/// </summary>
public static class ConnectEndpoints
{
    /// <summary>So oft wird geprüft, ob der Benutzer die Verbindung noch haben darf.</summary>
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(30);

    public static IEndpointRouteBuilder MapConnect(this IEndpointRouteBuilder app)
    {
        // Ohne Cookie: Das Ticket ist die Anmeldung, einmal gültig und 256 Bit lang.
        app.Map("/connect/ws", SocketAsync).AllowAnonymous();

        var api = app.MapGroup("/api/connect").RequireAuthorization();
        api.MapGet("/", (HttpContext http, ConnectStore store) => Results.Json(store.Active(UserAccess.GetUserId(http.User)).Select(View)));
        api.MapGet("/{id:guid}", (Guid id, HttpContext http, ConnectStore store)
            => store.Find(id, UserAccess.GetUserId(http.User)) is { } s ? Results.Json(View(s)) : Results.NotFound());
        api.MapPost("/{id:guid}/stop", (Guid id, HttpContext http, ConnectStore store) =>
        {
            if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
            if (store.Find(id, UserAccess.GetUserId(http.User)) is not { } s) return Results.NotFound();
            s.Finish("ended", "Getrennt.");
            return Results.NoContent();
        });
        api.MapGet("/setup", SetupAsync);
        api.MapGet("/computers", ComputersAsync);
        api.MapPost("/computers/{id:guid}/link", LinkAsync);
        api.MapPost("/computers/{id:guid}/unlink", UnlinkAsync);
        return app;
    }

    private static object View(ConnectSession s) => new
    {
        s.Id, s.Mode, label = ConnectModes.Label(s.Mode), device = s.DeviceName, deviceId = s.AgentId, state = s.State, message = s.Message,
        address = s.Client?.Address, routes = s.Client?.Routes ?? [], skipped = s.Client?.Skipped ?? [],
    };

    /// <summary>Womit sich der Benutzer verbinden kann: verknüpfte PCs, PCs zum Verknüpfen und das Zusatzprogramm.</summary>
    private static async Task<IResult> ComputersAsync(HttpContext http, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, ConnectSetup setup, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        if (users.UserId is not { } uid || !access.HasAny(Permissions.VpnDevice)) return Results.Forbid();
        var ip = http.Connection.RemoteIpAddress?.MapToIPv4().ToString();
        var linked = await db.UserComputers.AsNoTracking().Where(c => c.UserId == uid).Include(c => c.Agent).ThenInclude(a => a.Site!.Customer).ToListAsync(ct);
        var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView)
            .Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null).Include(a => a.Site!.Customer).ToListAsync(ct);
        object Row(AgentEntity a, string? account) => new
        {
            a.Id, name = a.Hostname, customer = a.Site?.Customer?.Name, user = a.LastUser, online = tracker.IsConnected(a.Id), linked = account is not null, account,
            near = ip is not null && a.LastRemoteIp == ip,
        };
        return Results.Json(new
        {
            setup = setup.Available,
            computers = linked.Select(c => Row(c.Agent, c.Account))
                .Concat(visible.Where(a => linked.All(c => c.AgentId != a.Id) && ConnectLauncher.CanBeOwnComputer(a) && tracker.IsConnected(a.Id))
                    .OrderByDescending(a => a.LastRemoteIp == ip).ThenBy(a => a.Hostname, StringComparer.OrdinalIgnoreCase).Take(200).Select(a => Row(a, null))),
        });
    }

    public sealed record LinkRequest(string? Code);

    /// <summary>Fragt am Bildschirm des PCs nach. Erst mit der Zustimmung dort gilt er als eigener PC.</summary>
    private static async Task<IResult> LinkAsync(Guid id, LinkRequest body, HttpContext http, UserAccess users, BastionDbContext db, AgentActionService actions, ConnectLauncher launcher, AuditLog audit, CancellationToken ct)
    {
        if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
        var access = await users.GetAsync(ct);
        if (users.UserId is not { } uid || !access.HasAny(Permissions.VpnDevice) || body.Code is not { Length: 4 } code) return Results.Forbid();
        var agent = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return Results.NotFound();
        if (!ConnectLauncher.CanBeOwnComputer(agent)) return Results.Json(new { ok = false, message = "Von diesem Gerät aus geht das nicht, nötig ist ein Windows-PC (x64) mit aktuellem Agent." });
        var result = await actions.RunAsync(id, AgentActions.ConnectLink, new Dictionary<string, string> { ["userId"] = uid.ToString(), ["userName"] = users.UserName, ["code"] = code }, users.UserName, ct);
        if (result.Ok)
        {
            await db.UserComputers.Where(c => c.UserId == uid && c.AgentId == id).ExecuteDeleteAsync(CancellationToken.None);
            var account = result.Output is { Length: > 256 } o ? o[..256] : result.Output ?? "";
            db.UserComputers.Add(new UserComputerEntity { UserId = uid, AgentId = id, Account = account, ConfirmedUtc = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(CancellationToken.None);
            await launcher.OfferToolAsync(id);
        }
        await audit.WriteAsync("connect.link", agent, result.Output ?? "", CancellationToken.None, result.Failure());
        return Results.Json(new { ok = result.Ok, message = result.Message });
    }

    private static async Task<IResult> UnlinkAsync(Guid id, HttpContext http, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, AgentActionService actions, AuditLog audit, CancellationToken ct)
    {
        if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
        if (users.UserId is not { } uid) return Results.Forbid();
        if (await db.UserComputers.Where(c => c.UserId == uid && c.AgentId == id).ExecuteDeleteAsync(ct) == 0) return Results.NotFound();
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } agent) await audit.WriteAsync("connect.unlink", agent, "", CancellationToken.None);
        // Ist der PC offline, bleibt dort ein Eintrag stehen. Ohne den Eintrag hier hat er keine Wirkung.
        if (tracker.IsConnected(id)) await actions.RunAsync(id, AgentActions.ConnectUnlink, new Dictionary<string, string> { ["userId"] = uid.ToString() }, users.UserName, CancellationToken.None);
        return Results.NoContent();
    }

    private static async Task<IResult> SetupAsync(HttpContext http, UserAccess users, ConnectSetup setup, CertificateProvider certificates,
        Microsoft.Extensions.Options.IOptions<BastionOptions> options, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        if (!access.HasAny(Permissions.VpnDevice)) return Results.Forbid();
        if (!setup.Available) return Results.NotFound();
        var exe = await setup.BuildAsync(ServerUrl(http, options.Value), certificates.IsSelfSigned ? certificates.Thumbprint : null, ct);
        return Results.File(exe, "application/vnd.microsoft.portable-executable", "Bastion-Connect-Setup.exe");
    }

    /// <summary>Adresse, unter der das Programm Bastion erreicht: die öffentliche, sonst die aus der Anfrage.</summary>
    internal static string ServerUrl(HttpContext http, BastionOptions options)
        => (string.IsNullOrWhiteSpace(options.PublicUrl) ? $"{http.Request.Scheme}://{http.Request.Host}" : options.PublicUrl).TrimEnd('/');

    private static async Task SocketAsync(HttpContext http, ConnectStore store, RemoteSessionStore relays, AgentConnectionTracker tracker,
        IHubContext<AgentHub, IAgentHubClient> hub, IServiceScopeFactory scopes, ILogger<ConnectSession> logger)
    {
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = 400; return; }
        var header = http.Request.Headers.Authorization.ToString();
        var session = header.StartsWith("Bearer ", StringComparison.Ordinal) ? store.Claim(header[7..]) : null;
        if (session is null) { http.Response.StatusCode = 401; return; }

        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "";
        var details = session.Mode switch
        {
            ConnectModes.Ssh or ConnectModes.Rdp => $"Port {session.Port}",
            _ => "",
        };
        string? refused = !await MayAsync(scopes, session) ? "Dafür fehlt dir das Recht."
            : !tracker.IsConnected(session.AgentId) ? "Das Gerät ist offline." : null;
        await AuditAsync(scopes, session, ConnectModes.AuditAction(session.Mode), details, ip, refused, logger);
        if (refused is not null) { session.Finish("error", refused); http.Response.StatusCode = 403; return; }

        using var socket = await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        var relay = relays.Create(session.AgentId, session.UserName, session.UserId, kind: RemoteChannelKinds.Net, deviceName: session.DeviceName);
        relay.TryClaimViewer();
        // Endet die Verbindung an einer Stelle (Seite, Rechte, Zeit, Agent), endet sie überall.
        using var ended = session.Ended.Token.Register(() => relays.Remove(relay));
        using var limit = new CancellationTokenSource(ConnectStore.MaxLifetime);
        using var expired = limit.Token.Register(() => session.Finish("ended", $"Nach {ConnectStore.MaxLifetime.TotalHours:0} Stunden automatisch getrennt."));
        var watch = WatchAsync(scopes, session, relay.Ended.Token);
        try
        {
            var config = JsonSerializer.SerializeToUtf8Bytes(new ConnectConfig(session.Mode, session.DeviceName, session.AgentId.ToString(), session.Port, session.SshUser), JsonSerializerOptions.Web);
            byte[] frame = [RemoteNetProtocol.Config, 0, 0, 0, 0, .. config];
            await socket.SendAsync(frame, WebSocketMessageType.Binary, true, http.RequestAborted);
            relay.Viewer.TrySetResult(socket);
            await hub.Clients.Group(AgentHub.GroupFor(session.AgentId)).StartChannel(
                new RemoteChannelRequest(relay.Id, RemoteChannelKinds.Net, session.UserName, ConnectModes.Scope(session.Mode, session.Port)));
            await RelayEndpoints.RunAsync(relay, socket, relay.Agent.Task, "Bastion Connect", relays, scopes, logger, message =>
            {
                if (message[0] == RemoteNetProtocol.ClientState && message.Count > 5) session.Report(message.AsSpan(5));
                return RemoteNetProtocol.IsFromClient(message[0]);
            });
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { relays.Remove(relay); }
        finally
        {
            session.Finish(relay.Agent.Task.IsCompletedSuccessfully ? "ended" : "error",
                relay.Agent.Task.IsCompletedSuccessfully ? "Die Verbindung wurde beendet." : "Das Gerät hat sich nicht gemeldet.");
            await watch;
        }
    }

    private static async Task WatchAsync(IServiceScopeFactory scopes, ConnectSession session, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(RecheckInterval);
            while (await timer.WaitForNextTickAsync(ct))
                if (!await MayAsync(scopes, session)) { session.Finish("ended", "Getrennt, weil dir das Recht dafür entzogen wurde."); return; }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Der Benutzer ist aktiv und hat das Recht beim Kunden, zu dem das Gerät jetzt gehört.</summary>
    private static async Task<bool> MayAsync(IServiceScopeFactory scopes, ConnectSession session)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (!await db.Users.AnyAsync(u => u.Id == session.UserId && !u.Disabled)) return false;
        var device = await db.Agents.AsNoTracking().Where(a => a.Id == session.AgentId).Select(a => new { Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).FirstOrDefaultAsync();
        return device is not null && new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, session.UserId, CancellationToken.None))
            .Has(ConnectModes.Permission(session.Mode), device.Customer);
    }

    private static async Task AuditAsync(IServiceScopeFactory scopes, ConnectSession session, string action, string details, string ip, string? error, ILogger logger)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(session.UserId, session.UserName, action,
                AuditTarget.Device(session.AgentId, session.DeviceName), details, error: error, ip: ip.Length > 0 ? ip : null);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Protokolleintrag zu {Session} fehlgeschlagen", session.Id); }
    }
}
