using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Remote;

/// <summary>Profil → „Bastion Connect“ (ab 0.108.0): eigene Computer hinzufügen, aussuchen und entfernen, siehe <see cref="OwnComputers"/>.</summary>
public static class OwnComputerEndpoints
{
    /// <summary>Höchstens so viele Geräte zeigt die Auswahl auf einmal, den Rest findet die Suche.</summary>
    private const int MaxChoices = 100;
    private const string Header = "Bearer ";

    public static void Map(IEndpointRouteBuilder app, RouteGroupBuilder api)
    {
        // Ruft „Bastion Connect“ ohne Cookie auf: mit dem Ticket aus dem Link oder dem Anspruch aus dem Download.
        app.MapGet("/connect/computers", WhoAsync).AllowAnonymous().RequireRateLimiting(RateLimits.Registration);
        app.MapPost("/connect/computers", HelloAsync).AllowAnonymous().DisableAntiforgery().RequireRateLimiting(RateLimits.Registration);

        api.MapPost("/computers/add", AddAsync);
        api.MapGet("/computers/choices", ChoicesAsync);
        api.MapPost("/computers/ask", AskAsync);
        api.MapPost("/connects/{id:guid}/remove", RemoveAsync);
        api.MapGet("/claims/{token:guid}", ClaimAsync);
    }

    /// <summary>„Diesen Computer hinzufügen“: Der Link führt zum Agent oder zu Bastion Connect auf diesem Computer, dort fragt ein Fenster nach.</summary>
    private static async Task<IResult> AddAsync(HttpContext http, UserAccess users, ConnectStore store, IOptions<BastionOptions> options, ILogger<ConnectStore> logger, CancellationToken ct)
    {
        if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
        if (users.UserId is not { } uid || !(await users.GetAsync(ct)).HasAny(Permissions.Any.VpnDevice)) return Results.Forbid();
        var session = store.Create(ConnectModes.Own, 0, null, Guid.Empty, null, "", uid, users.UserName);
        logger.LogInformation("{User} möchte einen eigenen Computer hinzufügen", users.UserName);
        // „device“ kennt jedes Bastion Connect. Ein altes versucht damit ein VPN, und der Server sagt ihm, dass es zu alt ist.
        return Results.Json(new { id = session.Id, url = $"bastion-connect://open?server={Uri.EscapeDataString(ConnectEndpoints.ServerUrl(http, options.Value))}&mode={ConnectModes.Device}&add=1&ticket={session.Ticket}" });
    }

    /// <summary>Geräte, die gerade online sind und gefragt werden können.</summary>
    private static async Task<IResult> ChoicesAsync(string? q, Guid? customer, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        if (users.UserId is not { } uid || !access.HasAny(Permissions.VpnOwnChoose)) return Results.Forbid();
        var allowed = access.CustomerIds(Permissions.VpnOwnChoose);
        var mine = (await db.UserComputers.AsNoTracking().Where(c => c.UserId == uid).Select(c => c.AgentId).ToListAsync(ct)).ToHashSet();
        var agents = await db.Agents.AsNoTracking().Include(a => a.Site!.Customer)
            .Where(a => a.OsPlatform == "windows" || a.OsPlatform == "macos" || a.OsPlatform == "linux")
            .Where(a => allowed == null || a.Site != null && allowed.Contains(a.Site.CustomerId)).ToListAsync(ct);
        var found = agents.Where(a => tracker.IsConnected(a.Id) && !mine.Contains(a.Id) && ConnectLauncher.CanBeOwnComputer(a)).Select(a =>
        {
            var sessions = DeviceSessions.View(a, true);
            var user = sessions.Users.FirstOrDefault(u => u.State == SessionStates.Active)?.User;
            var why = !OwnComputers.CanAsk(a) ? $"Braucht Agent {OwnComputers.MinVersion}, das Update kommt von selbst" : user is null && sessions.Kind is not null ? "Niemand angemeldet" : null;
            return new { id = a.Id, name = a.Hostname, customer = a.Site?.Customer?.Name, customerId = a.Site?.CustomerId, os = AgentOsName(a), user, why };
        }).ToList();
        // Zur Wahl stehen nur Kunden, von denen gerade ein passendes Gerät online ist.
        var customers = found.Where(a => a.customerId is not null).GroupBy(a => a.customerId).Select(g => new { id = g.Key, name = g.First().customer, count = g.Count() }).OrderBy(c => c.name, StringComparer.CurrentCultureIgnoreCase).ToList();
        found = [.. found.Where(a => customer is null || a.customerId == customer).Where(a => string.IsNullOrWhiteSpace(q) || q.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => $"{a.name} {a.customer} {a.os} {a.user}".Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(a => a.why is not null).ThenBy(a => a.name, StringComparer.CurrentCultureIgnoreCase)];
        return Results.Json(new { computers = found.Take(MaxChoices), total = found.Count, customers });
    }

    private static string AgentOsName(AgentEntity a) => string.IsNullOrWhiteSpace(a.OsDescription) ? InstallTokens.OsName(a.OsPlatform) : a.OsDescription;

    /// <summary>„Am Gerät anfragen“: Dort erscheint ein Fenster, die Seite zählt solange herunter.</summary>
    private static async Task<IResult> AskAsync(Guid agent, HttpContext http, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, ConnectStore store, ConnectLauncher launcher, AuditLog audit, CancellationToken ct)
    {
        if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
        var access = await users.GetAsync(ct);
        if (users.UserId is not { } uid) return Results.Forbid();
        if (await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == agent, ct) is not { } pc || !access.Has(Permissions.DevicesView, pc.Site?.CustomerId)) return Results.NotFound();
        if (!access.Has(Permissions.VpnOwnChoose, pc.Site?.CustomerId)) return Results.Forbid();
        var refused = !ConnectLauncher.CanBeOwnComputer(pc) ? "Dieses Gerät kann kein eigener Computer sein."
            : !tracker.IsConnected(agent) ? "Das Gerät ist offline."
            : !OwnComputers.CanAsk(pc) ? $"Dafür braucht das Gerät mindestens Agent {OwnComputers.MinVersion}, installiert ist {pc.AgentVersion}." : null;
        if (refused is not null) return Results.Json(new { message = refused });
        if (store.AskFor(uid, agent, pc.Site?.CustomerId, pc.Hostname, users.UserName, OwnComputers.AskTime) is not { } session)
            return Results.Json(new { message = "An diesem Gerät steht gerade schon eine Anfrage. Bitte gleich noch einmal versuchen." });
        await audit.WriteAsync("connect.ask", pc, "", CancellationToken.None);
        launcher.Ask(session);
        return Results.Json(new { id = session.Id });
    }

    /// <summary>Computer ohne Agent aus der Liste nehmen.</summary>
    private static async Task<IResult> RemoveAsync(Guid id, HttpContext http, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct)
    {
        if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(403);
        if (users.UserId is not { } uid) return Results.Forbid();
        if (await db.UserConnects.FirstOrDefaultAsync(c => c.Id == id && c.UserId == uid, ct) is not { } known) return Results.NotFound();
        db.UserConnects.Remove(known);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("connect.unlink", known.Name, "Ohne Agent", CancellationToken.None);
        return Results.NoContent();
    }

    /// <summary>Wie weit ist die Installation mit „Das ist mein Computer“? Nur für den, der das Token angelegt hat.</summary>
    private static async Task<IResult> ClaimAsync(Guid token, UserAccess users, BastionDbContext db, CancellationToken ct)
    {
        if (users.UserId is not { } uid) return Results.Forbid();
        var t = await db.InstallTokens.AsNoTracking().FirstOrDefaultAsync(x => x.Id == token && x.OwnerUserId == uid, ct);
        if (t is null) return Results.Json(new { state = "gone" });
        var pc = t.EnrolledAgentId is not { } id ? null : await db.UserComputers.AsNoTracking().Where(c => c.UserId == uid && c.AgentId == id).Select(c => new { c.Agent.Hostname, c.Account }).FirstOrDefaultAsync(ct);
        if (t.ClaimedUtc is not null) return Results.Json(pc is null ? new { state = "refused", name = "", account = "" } : new { state = "added", name = pc.Hostname, account = pc.Account });
        var now = DateTimeOffset.UtcNow;
        var over = t.RevokedUtc is not null || (t.EnrolledUtc is { } done ? done + OwnComputers.ClaimTime < now : t.ExpiresUtc < now);
        return Results.Json(new { state = over ? "gone" : "waiting" });
    }

    // ---- Bastion Connect ----

    private static ConnectSession? Waiting(HttpContext http, ConnectStore store)
        => http.Request.Headers.Authorization.ToString() is var h && h.StartsWith(Header, StringComparison.Ordinal) && store.ByTicket(h[Header.Length..]) is { Own: true, State: "waiting" } s ? s : null;

    /// <summary>Wer fragt? Das Fenster am Computer nennt den Benutzer.</summary>
    private static IResult WhoAsync(HttpContext http, ConnectStore store)
        => Waiting(http, store) is { } s ? Results.Json(new { user = s.UserName }) : Results.Unauthorized();

    /// <summary>„Bastion Connect“ trägt den Computer ein: nach der Installation aus dem Profil oder nach der Rückfrage zu „Diesen Computer hinzufügen“.</summary>
    private static async Task<IResult> HelloAsync(OwnComputers.ConnectHello hello, HttpContext http, ConnectStore store, ConnectClaims claims, BastionDbContext db, AuditLog audit, ILogger<ConnectStore> logger, CancellationToken ct)
    {
        var ip = http.Connection.RemoteIpAddress?.ToString();
        if (Waiting(http, store) is { } session)
        {
            var name = OwnComputers.Short(hello.Name, UserConnectEntity.MaxName);
            var message = hello.Refused ? "Am Computer wurde nicht zugestimmt." : await OwnComputers.RegisterAsync(db, audit, logger, session.UserId, null, hello, ip, ct);
            if (hello.Refused) await audit.WriteAsAsync(session.UserId, session.UserName, "connect.link", name, error: message, ip: ip);
            if (message is null) session.Added(name, ""); else session.Finish("error", message);
            return message is null ? Results.NoContent() : Results.Json(new { message }, statusCode: 409);
        }
        if (claims.Read(hello.Claim) is not { } claim)
        {
            logger.LogInformation("Bastion Connect wollte sich mit einem abgelaufenen Download eintragen, von {Ip}", ip);
            return Results.Unauthorized();
        }
        if (await OwnComputers.RegisterAsync(db, audit, logger, claim.UserId, claim.SetupId, hello, ip, ct) is not { } refused) return Results.NoContent();
        logger.LogWarning("Bastion Connect ließ sich nicht als eigener Computer eintragen: {Reason}", refused);
        return Results.Json(new { message = refused }, statusCode: 409);
    }
}
