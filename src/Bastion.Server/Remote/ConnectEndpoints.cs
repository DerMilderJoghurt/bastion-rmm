using System.Net.WebSockets;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Tls;
using Bastion.Server.Updates;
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
        app.MapGet(ServerAddresses.KnowsPath, ServerAddresses.KnowsEndpoint).AllowAnonymous().RequireRateLimiting(RateLimits.Install);
        app.MapGet(SetupPath + "{token}/{file}", ScriptFileAsync).AllowAnonymous().RequireRateLimiting(RateLimits.Download);

        var api = app.MapGroup("/api/connect").RequireAuthorization();
        api.MapGet("/", (HttpContext http, ConnectStore store, ConnectSetup setup) => Results.Json(store.Active(UserAccess.GetUserId(http.User)).Select(s => View(s, setup))));
        api.MapGet("/{id:guid}", (Guid id, HttpContext http, ConnectStore store, ConnectSetup setup)
            => store.Find(id, UserAccess.GetUserId(http.User)) is { } s ? Results.Json(View(s, setup)) : Results.NotFound());
        api.MapPost("/{id:guid}/stop", (Guid id, HttpContext http, ConnectStore store) =>
        {
            if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
            if (store.Find(id, UserAccess.GetUserId(http.User)) is not { } s) return Results.NotFound();
            s.Finish("ended", s.Own ? "Abgebrochen." : "Getrennt.");
            return Results.NoContent();
        });
        // Die letzte Wahl gilt auch für das nächste VPN.
        api.MapPost("/names", async (bool on, HttpContext http, BastionDbContext db, CancellationToken ct) =>
        {
            if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
            await RemotePrefs.SaveVpnNamesAsync(db, UserAccess.GetUserId(http.User), on, ct);
            return Results.NoContent();
        });
        api.MapPost("/{id:guid}/names", async (Guid id, bool on, HttpContext http, ConnectStore store, BastionDbContext db, CancellationToken ct) =>
        {
            if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
            if (store.Find(id, UserAccess.GetUserId(http.User)) is not { CanSwitchNames: true } s) return Results.NotFound();
            await s.SwitchNamesAsync(on);
            await RemotePrefs.SaveVpnNamesAsync(db, s.UserId, on, ct);
            return Results.NoContent();
        });
        api.MapGet("/setup", SetupAsync);
        api.MapGet("/computers", ComputersAsync);
        api.MapPost("/computers/{id:guid}/unlink", UnlinkAsync);
        OwnComputerEndpoints.Map(app, api);
        return app;
    }

    private static object View(ConnectSession s, ConnectSetup setup) => new
    {
        s.Id, s.Mode, label = ConnectModes.Label(s.Mode), device = s.Target, deviceId = s.AgentId, state = s.State, message = s.Message, note = s.Note,
        computer = s.Computer, address = s.Client?.Address, routes = s.Client?.Routes ?? [], skipped = s.Client?.Skipped ?? [],
        domains = s.Client?.Domains ?? [], name = s.Client?.Domains?.Any(d => s.HostName?.EndsWith("." + d, StringComparison.Ordinal) == true) == true ? s.HostName : null,
        names = s.CanSwitchNames ? s.NamesOn : (bool?)null, update = setup.UpdateFor(s),
        client = s.OnAgent is null ? s.ClientVersion?.ToString() : null,
        // Steht im Verbindungsfenster immer da, auch wenn der Agent das Programm mitbringt.
        program = s.ClientVersion?.ToString(), current = setup.IsCurrent(s),
        seconds = s.Until is { } until ? Math.Max(0, (int)Math.Ceiling((until - DateTimeOffset.UtcNow).TotalSeconds)) : (int?)null, added = s.AddedAs is { } a ? new { name = a.Name, account = a.Account } : null,
    };

    /// <summary>Die eigenen Computer des Benutzers, mit und ohne Agent, und ob es das Setup gibt.</summary>
    private static async Task<IResult> ComputersAsync(UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, ConnectSetup setup, AgentReleases releases,
        CertificateProvider certificates, AgentDownloadLinks links, ConnectClaims claims, Microsoft.Extensions.Options.IOptions<BastionOptions> options, HttpContext http, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        if (users.UserId is not { } uid || !access.HasAny(Permissions.Any.VpnDevice)) return Results.Forbid();
        var linked = await db.UserComputers.AsNoTracking().Where(c => c.UserId == uid).OrderBy(c => c.Agent.Hostname)
            .Select(c => new { c.AgentId, c.Agent.Hostname, Customer = c.Agent.Site == null ? null : c.Agent.Site.Customer!.Name, c.Account, c.Agent.AgentVersion, c.Agent.OsPlatform, c.Agent.Architecture, c.Agent.AgentRid }).ToListAsync(ct);
        var alone = await db.UserConnects.AsNoTracking().Where(c => c.UserId == uid).OrderBy(c => c.Name).ToListAsync(ct);
        var setups = new Dictionary<string, bool>
        {
            ["windows"] = setup.Available, ["linux"] = setup.AvailableFor("linux", "amd64"), ["macos"] = setup.AvailableFor("macos", "arm64"),
        };
        var (url, token) = (ServerUrl(http, options.Value), links.CreateToken(SetupLink) + ClaimMark + claims.Create(uid));
        http.Response.Headers.CacheControl = "no-store"; // die Links in den Befehlen gelten nur eine Stunde
        return Results.Json(new
        {
            setup = setup.Available, version = setup.Version, setups, choose = access.HasAny(Permissions.VpnOwnChoose),
            commands = setups.Where(s => s.Value).ToDictionary(s => s.Key, s => Command(s.Key, url, token, certificates)),
            computers = linked.Select(c => new { id = c.AgentId, name = c.Hostname, customer = c.Customer, account = c.Account, online = tracker.IsConnected(c.AgentId),
                version = c.AgentVersion, latest = releases.PendingFor(c.AgentId, c.AgentVersion, AgentPackageCatalog.RidOf(c.OsPlatform, c.Architecture, c.AgentRid)) }),
            alone = alone.Select(c => new { id = c.Id, name = c.Name, system = InstallTokens.OsName(c.System), version = c.Version, used = c.LastUsedUtc, old = System.Version.TryParse(c.Version, out var has) && System.Version.TryParse(setup.Version, out var now) && now > has }),
        });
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

    private const string WindowsFile = "Bastion-Connect-Setup.exe";
    private const string SetupPath = "/connect/setup/";
    /// <summary>Zweck im signierten Link, siehe <see cref="AgentDownloadLinks"/>.</summary>
    internal const string SetupLink = "connect-setup";

    /// <summary>Trennt in Links aus dem Profil den signierten Link vom Anspruch, siehe <see cref="ConnectClaims"/>.</summary>
    private const char ClaimMark = '~';

    /// <summary>Befehl, der Bastion Connect ohne Rückfragen installiert oder aktualisiert. Der Link darin gilt 24 Stunden, aus dem eigenen Profil eine Stunde.</summary>
    private static string Command(string os, string url, string token, CertificateProvider certificates)
        => ConnectPackages.Command(os, $"{url}{SetupPath}{token}/{(os == "windows" ? "install.ps1" : $"install-{os}.sh")}", Pin(certificates));

    private static async Task<IResult> SetupAsync(string? os, string? arch, bool? own, HttpContext http, UserAccess users, ConnectSetup setup, CertificateProvider certificates,
        AgentDownloadLinks links, ConnectClaims claims, ILogger<ConnectSetup> logger, Microsoft.Extensions.Options.IOptions<BastionOptions> options, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        if (!access.HasAny(Permissions.Any.VpnDevice) && !access.HasAny(Permissions.RemoteControl)) return Results.Forbid(); // auch für die Tasten der Fernwartung
        (os, arch) = (os ?? "windows", ConnectPackages.Architectures.FirstOrDefault(a => a == arch) ?? "amd64");
        if (!setup.AvailableFor(os, arch)) return Results.NotFound();
        var url = ServerUrl(http, options.Value);
        var thumbprint = certificates.IsSelfSigned ? certificates.Thumbprint : null;
        // Aus dem eigenen Profil (ab 0.108.0): Nach der Installation trägt sich das Programm bei diesem Benutzer ein.
        var claim = own == true && users.UserId is { } uid && access.HasAny(Permissions.Any.VpnDevice) ? claims.Create(uid) : null;
        logger.LogInformation("Bastion Connect für {Os} von {User} heruntergeladen{Own}", os, users.UserName, claim is null ? "" : ", als eigener Computer");
        if (claim is not null) http.Response.Headers.CacheControl = "no-store";
        if (os == "linux") return Results.File(setup.Deb(arch, url, thumbprint, claim), "application/vnd.debian.binary-package", $"bastion-connect_{setup.Version}_{arch}.deb");
        if (os == "windows") return Results.File(await setup.BuildAsync(url, thumbprint, ct, claim), "application/vnd.microsoft.portable-executable", WindowsFile);
        // macOS sperrt unsignierte Programme aus dem Browser, über das Terminal geladene nicht.
        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { command = Command(os, url, links.CreateToken(SetupLink) + (claim is null ? "" : ClaimMark + claim), certificates) });
    }

    /// <summary>Selbstsigniert: curl nimmt dann genau diesen Schlüssel und keinen anderen.</summary>
    private static string Pin(CertificateProvider certificates) => certificates.IsSelfSigned
        ? $"-k --pinnedpubkey 'sha256//{Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(certificates.GetCertificate().PublicKey.ExportSubjectPublicKeyInfo()))}' " : "";

    /// <summary>Ohne Anmeldung, dafür nur mit einem signierten Link, der 24 Stunden gilt. Mit einem Anspruch aus dem Profil gilt er nur so lange wie dieser.</summary>
    private static async Task<IResult> ScriptFileAsync(string token, string file, HttpContext http, ConnectSetup setup, CertificateProvider certificates,
        AgentDownloadLinks links, ConnectClaims claims, Microsoft.Extensions.Options.IOptions<BastionOptions> options, CancellationToken ct)
    {
        var parts = token.Split(ClaimMark, 2);
        var claim = parts.ElementAtOrDefault(1);
        if (!links.IsValid(parts[0], SetupLink) || claim is not null && claims.Read(claim) is null) return Results.NotFound();
        var url = ServerUrl(http, options.Value);
        var thumbprint = certificates.IsSelfSigned ? certificates.Thumbprint : null;
        var folder = $"{url}{SetupPath}{token}";
        http.Response.Headers.CacheControl = "no-store";
        IResult Script(string text) => Results.Text(text, "text/plain; charset=utf-8");
        bool For(string os, string arch, string name) => file == name && setup.AvailableFor(os, arch);

        if (For("windows", "amd64", "install.ps1")) return Script(setup.WindowsScript($"{folder}/{WindowsFile}", Pin(certificates), await setup.BuildAsync(url, thumbprint, ct, claim)));
        if (For("windows", "amd64", WindowsFile)) return Results.File(await setup.BuildAsync(url, thumbprint, ct, claim), "application/vnd.microsoft.portable-executable");
        if (For("linux", "amd64", "install-linux.sh")) return Script(setup.Script("linux", folder, Pin(certificates)));
        if (For("macos", "arm64", "install-macos.sh")) return Script(setup.Script("macos", folder, Pin(certificates)));
        foreach (var arch in ConnectPackages.Architectures)
        {
            if (For("linux", arch, $"linux-{arch}.deb")) return Results.File(setup.Deb(arch, url, thumbprint, claim), "application/vnd.debian.binary-package");
            if (For("macos", arch, $"macos-{arch}.tar.gz")) return Results.File(setup.MacApp(arch, url, thumbprint, claim), "application/gzip");
        }
        return Results.NotFound();
    }

    /// <summary>Adresse, unter der das Programm Bastion erreicht: die zweite, wenn der Benutzer über sie da ist, sonst die Hauptadresse.</summary>
    internal static string ServerUrl(HttpContext http, BastionOptions options)
        => PublicServerUrl.Here(options, http.Request);

    private static async Task SocketAsync(HttpContext http, ConnectStore store, RemoteSessionStore relays, AgentConnectionTracker tracker,
        IHubContext<AgentHub, IAgentHubClient> hub, IServiceScopeFactory scopes, ILogger<ConnectSession> logger)
    {
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = 400; return; }
        var header = http.Request.Headers.Authorization.ToString();
        var ticket = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : null;
        if (store.ByTicket(ticket) is { Own: true } adding)
        {
            // Bis 1.20 kennt das Programm „Diesen Computer hinzufügen“ nicht und will einen Tunnel aufbauen.
            logger.LogInformation("Bastion Connect bei {User} ist zu alt, um sich als eigener Computer einzutragen", adding.UserName);
            adding.Finish("error", "Das Bastion Connect auf diesem Computer ist zu alt. Lade es hier neu herunter und installiere es darüber, dann trägt es sich selbst ein.");
            http.Response.StatusCode = 403;
            return;
        }
        var session = store.Claim(ticket);
        if (session is null) { http.Response.StatusCode = 401; return; }

        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "";
        var details = session.Mode switch
        {
            ConnectModes.Ssh or ConnectModes.Rdp when session.Details is { } own => own,
            ConnectModes.Ssh or ConnectModes.Rdp => session.Host is { } host ? $"{host}, Port {session.Port}" : $"Port {session.Port}",
            ConnectModes.Network when session.Scope is { } nets && ExtraNets.In(nets) is { Count: > 0 } more => "Weitere Netze: " + string.Join(", ", more),
            _ => "",
        };
        string? refused = !await MayAsync(scopes, session) ? "Dafür fehlt dir das Recht."
            : !tracker.IsConnected(session.AgentId) ? "Das Gerät ist offline." : await LockedAsync(scopes, session);
        await AuditAsync(scopes, session, ConnectModes.AuditAction(session.Mode), details, ip, refused, logger);
        if (refused is not null) { session.Finish("error", refused); http.Response.StatusCode = 403; return; }
        session.Identify(ip, http.Request.Headers.UserAgent.ToString());
        await SeenAsync(scopes, session, http.Request.Headers[ComputerHeader].ToString(), logger);
        store.ReplaceOlder(session);

        using var socket = new SharedWebSocket(await http.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { KeepAliveInterval = TimeSpan.FromSeconds(15) }));
        var relay = relays.Create(session.AgentId, session.UserName, session.UserId, kind: RemoteChannelKinds.Net, deviceName: session.DeviceName, mode: session.Mode);
        relay.TryClaimViewer();
        // Endet die Verbindung an einer Stelle (Seite, Rechte, Zeit, Agent), endet sie überall.
        using var ended = session.Ended.Token.Register(() => relays.Remove(relay));
        using var limit = new CancellationTokenSource(ConnectStore.MaxLifetime);
        using var expired = limit.Token.Register(() => session.Finish("ended", $"Nach {ConnectStore.MaxLifetime.TotalHours:0} Stunden automatisch getrennt."));
        var watch = WatchAsync(scopes, session, relay.Ended.Token);
        try
        {
            var names = ConnectModes.IsVpn(session.Mode) ? await NamesAsync(scopes, session, http.RequestAborted) : null;
            session.HostName = names?.Own;
            var login = session.ClientVersion >= ConnectLogin.MinVersion ? session.Login : null;
            var config = JsonSerializer.SerializeToUtf8Bytes(new ConnectConfig(session.Mode, session.Target, session.Host is null ? session.AgentId.ToString() : $"{session.AgentId}-{session.Host}", session.Port, login?.User ?? session.SshUser, names?.Zone, names?.Hosts, !session.NamesOn, Domain: login?.Domain, Password: login?.Password), JsonSerializerOptions.Web);
            byte[] frame = [RemoteNetProtocol.Config, 0, 0, 0, 0, .. config];
            await socket.SendAsync(frame, WebSocketMessageType.Binary, true, http.RequestAborted);
            session.SendNames = async on =>
            {
                try { await socket.SendWholeAsync(new byte[] { RemoteNetProtocol.Names, 0, 0, 0, 0, on ? (byte)1 : (byte)0 }, session.Ended.Token); }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
            };
            relay.Viewer.TrySetResult(socket);
            await hub.Clients.Group(AgentHub.GroupFor(session.AgentId)).StartChannel(
                new RemoteChannelRequest(relay.Id, RemoteChannelKinds.Net, session.UserName, session.Scope ?? ConnectModes.Scope(session.Mode, session.Port, session.Host)));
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

    /// <summary>Damit nennt „Bastion Connect“ (ab 1.21.0) den Schlüssel, an dem Bastion den Computer wiedererkennt.</summary>
    internal const string ComputerHeader = "X-Bastion-Computer";

    private static async Task SeenAsync(IServiceScopeFactory scopes, ConnectSession session, string key, ILogger logger)
    {
        if (key.Length == 0) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await OwnComputers.SeenAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), session.UserId, key, session.ClientVersion);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Letzte Nutzung des Computers nicht gespeichert"); }
    }

    private static async Task<ConnectNames?> NamesAsync(IServiceScopeFactory scopes, ConnectSession session, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await ConnectNames.LoadAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), session.AgentId, session.Mode == ConnectModes.Network, ct, ExtraNets.In(session.Scope).Select(n => ExtraNetworks.Read(n)).OfType<NetPrefix>().ToList());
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
            is var access && access.Has(session.Permission, device.Customer) && (session.Login is null || access.Has(Permissions.CredentialsUse, device.Customer));
    }

    /// <summary>Zwischen dem Klick und dem Einlösen des Tickets kann eine Regel dazugekommen sein. Laufende Verbindungen bleiben.</summary>
    private static async Task<string?> LockedAsync(IServiceScopeFactory scopes, ConnectSession session)
    {
        await using var scope = scopes.CreateAsyncScope();
        var gate = scope.ServiceProvider.GetRequiredService<RemoteGate>();
        if (await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == session.AgentId) is not { } agent) return null;
        foreach (var function in RemoteFunctions.ForConnect(session.Mode, session.Port, session.Host is not null))
            if (await gate.LockAsync(agent, function, default) is { } why) return why + ".";
        return null;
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
