using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Chat;

/// <summary>Schnittstelle für die Seite „Chat“ und die Leiste am Gerät (ab 0.70.0).</summary>
public static class ChatEndpoints
{
    public sealed record SendRequest(Guid? Chat, Guid? Device, string? Account, string? Name, Guid Id, string? Text);
    public sealed record ReadRequest(long Id);

    /// <summary>Jemand am Gerät: angemeldet oder mit früherer Unterhaltung.</summary>
    private sealed record Person(string Account, string Name, string? State, Guid? Chat);

    public static IEndpointRouteBuilder MapChat(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/chat").RequireAuthorization().AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Method == "POST")
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            }
            var users = http.RequestServices.GetRequiredService<UserAccess>();
            if (users.UserId is null) return Results.Unauthorized();
            return (await users.GetAsync(http.RequestAborted)).HasAny(Permissions.ChatView) ? await next(context) : Results.Forbid();
        });

        api.MapGet("/count", async (UserAccess users, BastionDbContext db, CancellationToken ct) => Results.Json(new { unread = await ChatViews.UnreadAsync(db, await users.GetAsync(ct), users.UserId!.Value, ct) }));

        api.MapGet("/list", async (string? tab, string? q, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, TimeProvider time, CancellationToken ct) =>
        {
            var (rows, open, mine) = await ChatViews.ListAsync(db, await users.GetAsync(ct), tracker, users.UserId!.Value, tab ?? "open", q is { Length: > 100 } ? q[..100] : q, time.GetUtcNow(), ct);
            return Results.Json(new { open, mine, rows });
        });

        api.MapGet("/{id:guid}", async (Guid id, long? before, UserAccess users, BastionDbContext db, ChatService chats, AgentConnectionTracker tracker, CancellationToken ct) =>
            await ChatViews.DetailAsync(db, chats, await users.GetAsync(ct), tracker, users.UserId!.Value, id, before ?? 0, ct) is { } detail ? Results.Json(detail) : Results.NotFound());

        // Wer am Gerät angemeldet ist, weiß nur der Agent. Ist er offline, bleiben die früheren Unterhaltungen.
        api.MapGet("/device/{id:guid}", async (Guid id, UserAccess users, BastionDbContext db, ChatService chats, AgentActionService actions, AgentConnectionTracker tracker, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            if (await FindAsync(db, access, id, Permissions.ChatView, ct) is not { } agent) return Results.NotFound();
            var online = tracker.IsConnected(id);
            var off = !ChatRule.Supports(agent) ? ChatViews.Unsupported(agent) : !(await chats.RuleAsync(db, id, ct)).AppliesTo(agent) ? "off" : null;
            var known = await db.Chats.AsNoTracking().Where(c => c.AgentId == id).OrderByDescending(c => c.LastUtc).ToListAsync(ct);
            List<ChatPersonDto> present = [];
            string? problem = null;
            if (online && off is null)
            {
                var reply = await actions.RunAsync(id, AgentActions.ChatPeople, new Dictionary<string, string>(), users.UserName, ct);
                if (reply is { Ok: true, Output: { } json }) present = JsonSerializer.Deserialize<List<ChatPersonDto>>(json, JsonSerializerOptions.Web) ?? [];
                else problem = reply.Message;
            }
            var people = present.Where(p => p.Account.Length > 0).DistinctBy(p => ChatService.KeyOf(p.Account)).Select(p =>
            {
                var chat = known.FirstOrDefault(c => c.AccountKey == ChatService.KeyOf(p.Account));
                return new Person(p.Account, p.Name.Length > 0 ? p.Name : chat is null ? ChatViews.ShortName(p.Account) : ChatViews.NameOf(chat), p.State, chat?.Id);
            }).ToList();
            people.AddRange(known.Where(c => people.All(p => p.Chat != c.Id)).Select(c => new Person(c.Account, ChatViews.NameOf(c), null, c.Id)));
            // Niemand da und noch nie geschrieben: Der letzte Benutzer liest es bei seiner nächsten Anmeldung.
            if (people.Count == 0 && agent.LastUser is { Length: > 0 } last) people.Add(new(last, ChatViews.ShortName(last), null, null));
            var customer = agent.Site?.CustomerId;
            return Results.Json(new { agent.Hostname, online, off, problem, people, canWrite = access.Has(Permissions.ChatWrite, customer), canSettings = access.HasGlobal(Permissions.SettingsManage) });
        });

        api.MapPost("/send", async (SendRequest request, UserAccess users, BastionDbContext db, ChatService chats, AuditLog audit, HttpContext http, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            string account = request.Account ?? "", name = request.Name ?? "";
            var device = request.Device;
            if (request.Chat is { } id)
            {
                if (await ChatViews.Visible(db, access).AsNoTracking().Where(c => c.Id == id).Select(c => new { c.AgentId, c.Account, c.Name }).FirstOrDefaultAsync(ct) is not { } chat) return Results.NotFound();
                (device, account, name) = (chat.AgentId, chat.Account, chat.Name);
            }
            if (device is null || await FindAsync(db, access, device.Value, Permissions.ChatWrite, ct) is not { } agent) return Results.NotFound();
            var author = http.User.FindFirst("bastion:display")?.Value is { Length: > 0 } display ? display : users.UserName;
            var (problem, sent, started) = await chats.StaffWritesAsync(db, agent, account, name, users.UserId!.Value, author, request.Id, request.Text ?? "", ct);
            if (problem is not null) return Results.Json(new { ok = false, message = problem });
            if (started) await audit.WriteAsync("chat.start", agent, $"mit {ChatViews.NameOf(sent!)}", ct);
            return Results.Json(new { ok = true, chat = sent!.Id });
        });

        api.MapPost("/{id:guid}/read", (Guid id, ReadRequest request, UserAccess users, BastionDbContext db, ChatService chats, CancellationToken ct) => ChangeAsync(id, users, db, async (chat, _) =>
        {
            // Schaut nur jemand mit hinein, bleibt sie für den Zuständigen ungelesen.
            if (chat.OwnerId is null || chat.OwnerId == users.UserId) await chats.StaffReadsAsync(db, chat, request.Id, ct);
        }, ct));

        api.MapPost("/{id:guid}/take", (Guid id, UserAccess users, BastionDbContext db, AuditLog audit, HttpContext http, CancellationToken ct) => ChangeAsync(id, users, db, async (chat, agent) =>
        {
            var before = chat.OwnerId is null ? null : chat.OwnerName;
            (chat.OwnerId, chat.OwnerName) = (users.UserId, http.User.FindFirst("bastion:display")?.Value is { Length: > 0 } display ? display : users.UserName);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("chat.take", agent, $"mit {ChatViews.NameOf(chat)}{(before is null ? "" : $", vorher {before}")}", ct);
        }, ct));

        api.MapPost("/{id:guid}/done", (Guid id, UserAccess users, BastionDbContext db, ChatService chats, AuditLog audit, CancellationToken ct) => ChangeAsync(id, users, db, async (chat, agent) =>
        {
            await chats.DoneAsync(db, chat, true, ct);
            await audit.WriteAsync("chat.done", agent, $"mit {ChatViews.NameOf(chat)}", ct);
        }, ct));

        api.MapPost("/{id:guid}/reopen", (Guid id, UserAccess users, BastionDbContext db, ChatService chats, AuditLog audit, CancellationToken ct) => ChangeAsync(id, users, db, async (chat, agent) =>
        {
            await chats.DoneAsync(db, chat, false, ct);
            await audit.WriteAsync("chat.reopen", agent, $"mit {ChatViews.NameOf(chat)}", ct);
        }, ct));
        return app;
    }

    private static Task<AgentEntity?> FindAsync(BastionDbContext db, EffectiveAccess access, Guid id, string permission, CancellationToken ct)
        => UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView), access, permission).Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>Unterhaltung ändern, nur mit dem Recht zu schreiben.</summary>
    private static async Task<IResult> ChangeAsync(Guid id, UserAccess users, BastionDbContext db, Func<ChatEntity, AgentEntity, Task> change, CancellationToken ct)
    {
        if (await ChatViews.Visible(db, await users.GetAsync(ct), Permissions.ChatWrite).Include(c => c.Agent).FirstOrDefaultAsync(c => c.Id == id, ct) is not { Agent: { } agent } chat) return Results.NotFound();
        await change(chat, agent);
        return Results.Json(new { ok = true });
    }
}
