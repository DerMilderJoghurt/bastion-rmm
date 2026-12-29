using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Chat;

/// <summary>Schnittstelle für die Seite „Chat“ und die Leiste am Gerät (ab 0.70.0).</summary>
public static class ChatEndpoints
{
    public sealed record SendRequest(Guid? Chat, Guid? Device, string? Account, string? Name, Guid Id, string? Text);
    public sealed record ReadRequest(long Id);
    public sealed record TypingRequest(bool On);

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
            if (users.ActorId is null) return Results.Unauthorized();
            return (await users.GetAsync(http.RequestAborted)).HasAny(Permissions.ChatView) ? await next(context) : Results.Forbid();
        });

        api.MapGet("/count", async (Guid? device, UserAccess users, BastionDbContext db, CancellationToken ct) => Results.Json(new { unread = await ChatViews.UnreadAsync(db, await users.GetAsync(ct), users.ActorId!.Value, ct, device) }));

        api.MapGet("/list", async (string? tab, string? q, UserAccess users, BastionDbContext db, AgentConnectionTracker tracker, TimeProvider time, CancellationToken ct) =>
        {
            var (rows, open, mine) = await ChatViews.ListAsync(db, await users.GetAsync(ct), tracker, users.ActorId!.Value, tab ?? "open", q is { Length: > 100 } ? q[..100] : q, time.GetUtcNow(), ct);
            return Results.Json(new { open, mine, rows });
        });

        // „Neuer Chat“ (ab 0.98.0): wen es an welchem Gerät gibt, auch ohne bisherige Unterhaltung.
        api.MapGet("/targets", async (string? q, Guid? customer, Guid? site, bool? online, bool? lists, UserAccess users, BastionDbContext db, ChatTargets targets, HttpContext http, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            if (!access.HasAny(Permissions.ChatWriteSend)) return Results.Forbid();
            var review = access.HasGlobal(Permissions.AssignmentsView) ? http.RequestServices.GetRequiredService<Assignments.AssignmentReview>() : null;
            var found = await targets.FindAsync(db, access, review, q, customer, site, online == true, lists == true, ct);
            return Results.Json(new { found.Rows, found.Total, found.More, found.Contacts, found.Off, found.OffTotal, found.Customers, found.Sites, canSettings = access.HasGlobal(Permissions.SettingsChatView) });
        });

        api.MapGet("/{id:guid}", async (Guid id, long? before, bool? open, UserAccess users, BastionDbContext db, ChatService chats, ChatLive live, AgentConnectionTracker tracker, CancellationToken ct) =>
            await ChatViews.DetailAsync(db, chats, live, await users.GetAsync(ct), tracker, users.ActorId!.Value, id, before ?? 0, open == true, ct) is { } detail ? Results.Json(detail) : Results.NotFound());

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
            return Results.Json(new { agent.Hostname, online, off, problem, people, canWrite = access.Has(Permissions.Any.ChatWrite, customer), canSettings = access.HasGlobal(Permissions.SettingsChatView), fileMb = (await chats.RuleAsync(db, id, ct)).FileMb });
        });

        api.MapPost("/send", async (SendRequest request, UserAccess users, BastionDbContext db, ChatService chats, AgentConnectionTracker tracker, ILoggerFactory loggers, AuditLog audit, HttpContext http, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            string account = request.Account ?? "", name = request.Name ?? "";
            var device = request.Device;
            if (request.Chat is { } id)
            {
                if (await ChatViews.Visible(db, access).AsNoTracking().Where(c => c.Id == id).Select(c => new { c.AgentId, c.Account, c.Name }).FirstOrDefaultAsync(ct) is not { } chat) return Results.NotFound();
                (device, account, name) = (chat.AgentId, chat.Account, chat.Name);
            }
            if (device is null || await FindAsync(db, access, device.Value, Permissions.ChatWriteSend, ct) is not { } agent) return Results.NotFound();
            var (problem, sent, started) = await chats.StaffWritesAsync(db, agent, account, name, users.ActorId!.Value, Author(http, users), request.Id, request.Text ?? "", ct);
            if (problem is not null) return Results.Json(new { ok = false, message = problem });
            if (started)
            {
                await audit.WriteAsync("chat.start", agent, $"mit {ChatViews.NameOf(sent!)}", ct);
                loggers.CreateLogger("Bastion.Server.Chat").LogInformation("Chat an {Hostname} begonnen von {User}, Gerät ist {State}", agent.Hostname, users.UserName, tracker.IsConnected(agent.Id) ? "online" : "offline, die Nachricht wartet");
            }
            return Results.Json(new { ok = true, chat = sent!.Id });
        });

        // Die Datei ist der Inhalt der Anfrage, alles andere steht in der Adresse. So landet sie ohne Zwischenspeicher im Datenordner.
        api.MapPost("/file", async (Guid? chat, Guid? device, string? account, string? name, Guid id, string? file, UserAccess users, BastionDbContext db, ChatService chats, ChatStore store, AuditLog audit, HttpContext http, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            if (chat is { } known)
            {
                if (await ChatViews.Visible(db, access).AsNoTracking().Where(c => c.Id == known).Select(c => new { c.AgentId, c.Account, c.Name }).FirstOrDefaultAsync(ct) is not { } row) return Results.NotFound();
                (device, account, name) = (row.AgentId, row.Account, row.Name);
            }
            if (device is null || await FindAsync(db, access, device.Value, Permissions.ChatWriteFiles, ct) is not { } agent) return Results.NotFound();
            var max = (await chats.RuleAsync(db, agent.Id, ct)).FileBytes;
            AllowBody(http, max);
            var (problem, stored) = await store.SaveAsync(http.Request.Body, http.Request.ContentLength, file, max, ct);
            if (stored is null) return Results.Json(new { ok = false, message = problem });
            var kept = false;
            try
            {
                (problem, var sent, var started) = await chats.StaffWritesAsync(db, agent, account ?? "", name ?? "", users.ActorId!.Value, Author(http, users), id, "", ct, stored);
                if (problem is not null) return Results.Json(new { ok = false, message = problem });
                kept = await db.ChatMessages.AnyAsync(m => m.FileId == stored.Id, ct);
                if (started) await audit.WriteAsync("chat.start", agent, $"mit {ChatViews.NameOf(sent!)}", ct);
                return Results.Json(new { ok = true, chat = sent!.Id });
            }
            finally { if (!kept) store.Delete(stored.Id); }
        });

        api.MapGet("/file/{id:guid}", async (Guid id, bool? view, UserAccess users, BastionDbContext db, ChatStore store, HttpContext http, CancellationToken ct) =>
        {
            var visible = ChatViews.Visible(db, await users.GetAsync(ct));
            var message = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.FileId == id && visible.Any(c => c.Id == m.ChatId), ct);
            return message is null || store.Find(id) is not { } path ? Results.NotFound() : Deliver(http, message, path, view == true);
        });

        // Sagt der offenen Seite, dass sie nachsehen soll. Reißt die Verbindung ab, verbindet sich der Browser von selbst neu.
        api.MapGet("/events", async (UserAccess users, ChatLive live, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, HttpContext http) =>
        {
            var access = await users.GetAsync(http.RequestAborted);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
            stop.CancelAfter(TimeSpan.FromMinutes(10)); // danach gelten Anmeldung und Rechte neu
            http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            var channel = live.Subscribe();
            try
            {
                await http.Response.WriteAsync("retry: 2000\ndata: {}\n\n", stop.Token);
                await http.Response.Body.FlushAsync(stop.Token);
                while (true)
                {
                    var next = channel.Reader.WaitToReadAsync(stop.Token).AsTask();
                    // Ein Lebenszeichen hält die Verbindung in Proxys offen und zeigt, ob noch jemand da ist.
                    if (await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(20), stop.Token)) != next) { await http.Response.WriteAsync(": \n\n", stop.Token); await http.Response.Body.FlushAsync(stop.Token); }
                    await next;
                    var events = new HashSet<ChatEvent>();
                    while (channel.Reader.TryRead(out var e)) events.Add(e);
                    await using var scope = scopes.CreateAsyncScope();
                    var ids = events.Select(e => e.Chat).ToList();
                    var allowed = await ChatViews.Visible(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), access).Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(stop.Token);
                    foreach (var e in events.Where(e => allowed.Contains(e.Chat)))
                        await http.Response.WriteAsync($"data: {JsonSerializer.Serialize(e, Texts.Web)}\n\n", stop.Token);
                    await http.Response.Body.FlushAsync(stop.Token);
                }
            }
            catch (OperationCanceledException) { }
            finally { live.Unsubscribe(channel); }
        });

        api.MapPost("/{id:guid}/typing", (Guid id, TypingRequest request, UserAccess users, BastionDbContext db, ChatService chats, HttpContext http, CancellationToken ct) =>
            ChangeAsync(id, Permissions.ChatWriteSend, users, db, (chat, agent) => chats.StaffTypesAsync(db, chat, agent, users.ActorId!.Value, Author(http, users), request.On, ct), ct));

        api.MapPost("/{id:guid}/read", (Guid id, ReadRequest request, UserAccess users, BastionDbContext db, ChatService chats, CancellationToken ct) => ChangeAsync(id, Permissions.Any.ChatWrite, users, db, async (chat, _) =>
        {
            // Schaut nur jemand mit hinein, bleibt sie für den Zuständigen ungelesen.
            if (chat.OwnerId is null || chat.OwnerId == users.ActorId) await chats.StaffReadsAsync(db, chat, request.Id, ct);
        }, ct));

        api.MapPost("/{id:guid}/take", (Guid id, UserAccess users, BastionDbContext db, ChatService chats, AuditLog audit, HttpContext http, CancellationToken ct) => ChangeAsync(id, Permissions.ChatWriteTake, users, db, async (chat, agent) =>
        {
            var before = chat.OwnerId is null ? null : chat.OwnerName;
            (chat.OwnerId, chat.OwnerName) = (users.ActorId, Author(http, users));
            await db.SaveChangesAsync(ct);
            chats.Refresh(chat);
            await audit.WriteAsync("chat.take", agent, $"mit {ChatViews.NameOf(chat)}{(before is null ? "" : $", vorher {before}")}", ct);
        }, ct));

        api.MapPost("/{id:guid}/done", (Guid id, UserAccess users, BastionDbContext db, ChatService chats, AuditLog audit, HttpContext http, CancellationToken ct) => ChangeAsync(id, Permissions.ChatWriteTake, users, db, async (chat, agent) =>
        {
            var told = await chats.DoneAsync(db, chat, agent, users.ActorId!.Value, Author(http, users), ct);
            await audit.WriteAsync("chat.done", agent, $"mit {ChatViews.NameOf(chat)}{(told ? ", Rückmeldung geschickt" : "")}", ct);
        }, ct));

        api.MapPost("/{id:guid}/delete", (Guid id, UserAccess users, BastionDbContext db, ChatService chats, AuditLog audit, CancellationToken ct) => ChangeAsync(id, Permissions.ChatDelete, users, db, async (chat, agent) =>
        {
            // Wer und wann, nie was darin stand.
            if (await chats.DeleteAsync(db, chat, ct)) await audit.WriteAsync("chat.delete", agent, $"mit {ChatViews.NameOf(chat)}", CancellationToken.None);
        }, ct));

        api.MapPost("/{id:guid}/reopen", (Guid id, UserAccess users, BastionDbContext db, ChatService chats, AuditLog audit, CancellationToken ct) => ChangeAsync(id, Permissions.ChatWriteTake, users, db, async (chat, agent) =>
        {
            await chats.ReopenAsync(db, chat, ct);
            await audit.WriteAsync("chat.reopen", agent, $"mit {ChatViews.NameOf(chat)}", ct);
        }, ct));
        return app;
    }

    private static string Author(HttpContext http, UserAccess users) => http.User.FindFirst("bastion:display")?.Value is { Length: > 0 } display ? display : users.UserName;

    private static void AllowBody(HttpContext http, long max)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = max + 1024;
    }

    /// <summary>Im Browser erscheint nur, was nach seinem Inhalt ein Bild ist. Alles andere ist ein Download, auch wenn es sich HTML nennt.</summary>
    private static IResult Deliver(HttpContext http, ChatMessageEntity message, string path, bool view)
    {
        http.Response.Headers.CacheControl = "private, max-age=3600";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return view && message.FileImage.Length > 0 ? Results.File(path, message.FileImage) : Results.File(path, "application/octet-stream", message.Text, enableRangeProcessing: true);
    }

    /// <summary>Dateien der Benutzer am Gerät. Der Agent sagt, wer es ist, das hat ihm das Betriebssystem gesagt.</summary>
    public static IEndpointRouteBuilder MapChatFiles(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup(ChatFiles.AgentPath).RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = Auth.AgentAuthenticationHandler.SchemeName });
        static Guid AgentId(HttpContext http) => Guid.Parse(http.User.FindFirst(Auth.AgentAuthenticationHandler.AgentIdClaim)!.Value);

        api.MapPost("", async (string account, string? name, Guid id, string? file, BastionDbContext db, ChatService chats, ChatStore store, AuditLog audit, HttpContext http, CancellationToken ct) =>
        {
            var agentId = AgentId(http);
            if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct) is not { } agent || await chats.UserFileLimitAsync(db, agent, account, ct) is not { } max) return Results.Json(new ChatWriteResult(false, "denied"));
            AllowBody(http, max);
            var (problem, stored) = await store.SaveAsync(http.Request.Body, http.Request.ContentLength, file, max, ct);
            if (stored is null) return Results.Json(new ChatWriteResult(false, problem));
            var kept = false;
            try
            {
                var (result, started) = await chats.UserWritesAsync(db, agent, account, name ?? "", id, "", ct, stored);
                kept = result.Ok && await db.ChatMessages.AnyAsync(m => m.FileId == stored.Id, ct);
                if (started) await audit.WriteAsAsync(null, AuditLog.AgentActor, "chat.start", agent, $"Benutzer am Gerät: {(account.Length > ChatLimits.Account ? account[..ChatLimits.Account] : account)}", ct);
                return Results.Json(result);
            }
            finally { if (!kept) store.Delete(stored.Id); }
        });

        api.MapGet("/{id:guid}", async (Guid id, string account, BastionDbContext db, ChatService chats, ChatStore store, HttpContext http, CancellationToken ct) =>
        {
            var (agentId, key) = (AgentId(http), ChatService.KeyOf(account));
            var message = await db.ChatMessages.AsNoTracking().FirstOrDefaultAsync(m => m.FileId == id && m.Chat!.AgentId == agentId && m.Chat.AccountKey == key, ct);
            return message is null || store.Find(id) is not { } path || !(await chats.RuleAsync(db, agentId, ct)).Enabled ? Results.NotFound() : Deliver(http, message, path, view: false);
        });
        return app;
    }

    private static Task<AgentEntity?> FindAsync(BastionDbContext db, EffectiveAccess access, Guid id, string permission, CancellationToken ct)
        => UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView), access, permission).Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>Unterhaltung ändern, nur mit dem Recht dafür.</summary>
    private static async Task<IResult> ChangeAsync(Guid id, string right, UserAccess users, BastionDbContext db, Func<ChatEntity, AgentEntity, Task> change, CancellationToken ct)
    {
        if (await ChatViews.Visible(db, await users.GetAsync(ct), right).Include(c => c.Agent).FirstOrDefaultAsync(c => c.Id == id, ct) is not { Agent: { } agent } chat) return Results.NotFound();
        await change(chat, agent);
        return Results.Json(new { ok = true });
    }
}
