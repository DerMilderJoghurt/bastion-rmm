using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Chat;
using Bastion.Server.Community;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Notices;

/// <summary>Schnittstelle für den Dialog „Nachricht an Benutzer“ (ab 0.70.1).</summary>
public static class NoticeEndpoints
{
    public sealed record SendRequest(string? Title, string? Text, int Timeout, bool Reply, IReadOnlyList<string>? Accounts, Guid? Site, string? Target, IReadOnlyList<Guid>? Devices = null, bool Later = false, bool Urgent = false);

    /// <param name="Id">null = neuer Text.</param>
    public sealed record TextRequest(Guid? Id, string? Name, string? Title, string? Text);

    private const int Recent = 20;

    public static IEndpointRouteBuilder MapNotices(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/notices").RequireAuthorization().AddEndpointFilter(async (context, next) =>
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
            return (await users.GetAsync(http.RequestAborted)).HasAny(Permissions.Any.DevicesMessage) ? await next(context) : Results.Forbid();
        });

        // Wer am Gerät angemeldet ist und ob er antworten kann.
        api.MapGet("/device/{id:guid}/people", async (Guid id, UserAccess users, BastionDbContext db, NoticeService notices, AgentActionService actions, AgentConnectionTracker tracker, CancellationToken ct) =>
        {
            if (await Devices(db, await users.GetAsync(ct), Permissions.DevicesMessageOne).Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return Results.NotFound();
            var (online, choose) = (tracker.IsConnected(id), NoticeService.Supports(agent));
            List<ChatPersonDto> people = [];
            string? problem = null;
            if (online && choose)
            {
                var reply = await actions.RunAsync(id, AgentActions.ChatPeople, new Dictionary<string, string>(), users.UserName, ct);
                if (reply is { Ok: true, Output: { } json }) people = JsonSerializer.Deserialize<List<ChatPersonDto>>(json, JsonSerializerOptions.Web) ?? [];
                else problem = reply.Message;
            }
            return Results.Json(new
            {
                online, choose, problem, noReply = await notices.ReplyProblemAsync(db, agent, ct), linux = agent.OsPlatform == "linux",
                people = people.Where(p => p.Account.Length > 0).DistinctBy(p => ChatService.KeyOf(p.Account)).Select(p => new { p.Account, name = p.Name.Length > 0 ? p.Name : ChatViews.ShortName(p.Account), p.State }),
            });
        });

        api.MapGet("/device/{id:guid}", async (Guid id, UserAccess users, BastionDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var devices = Devices(db, await users.GetAsync(ct), Permissions.DevicesMessageView);
            if (!await devices.AnyAsync(a => a.Id == id, ct)) return Results.NotFound();
            return Results.Json(await ListAsync(db, db.Notices.Where(n => db.NoticeRecipients.Any(r => r.NoticeId == n.Id && r.AgentId == id)), db.NoticeRecipients.Where(r => r.AgentId == id), time, ct));
        });

        api.MapGet("/customer/{id:guid}", async (Guid id, UserAccess users, BastionDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var devices = Devices(db, await users.GetAsync(ct), Permissions.DevicesMessageView);
            return Results.Json(await ListAsync(db, db.Notices.Where(n => n.CustomerId == id && db.NoticeRecipients.Any(r => r.NoticeId == n.Id && devices.Any(a => a.Id == r.AgentId))),
                db.NoticeRecipients.Where(r => devices.Any(a => a.Id == r.AgentId)), time, ct));
        });

        api.MapPost("/device/{id:guid}", async (Guid id, SendRequest request, UserAccess users, BastionDbContext db, NoticeService notices, AgentConnectionTracker tracker, AuditLog audit, HttpContext http, CancellationToken ct) =>
        {
            if (await Devices(db, await users.GetAsync(ct), Permissions.DevicesMessageOne).FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return Results.NotFound();
            if (Problem(request) is { } problem) return No(problem);
            if (!tracker.IsConnected(id))
            {
                // Wer sich dort anmeldet, steht noch nicht fest. Sie geht deshalb an alle.
                var waits = await notices.SendAsync(db, [agent], null, users.ActorId!.Value, Author(http, users), Title(request), Text(request), request.Timeout, request.Reply && await notices.ReplyProblemAsync(db, agent, ct) is null, [], true, ct, request.Urgent);
                await audit.WriteAsync("device.message", agent, $"Vorgemerkt, bis das Gerät online ist: {Short(waits.Text)}", ct);
                return Results.Json(new { ok = true, message = "Das Gerät ist offline. Die Nachricht erscheint, sobald es sich meldet.", id = waits.Id });
            }
            var accounts = (request.Accounts ?? []).Select(a => a.Trim()).Where(a => a.Length is > 0 and <= ChatLimits.Account).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (request.Accounts is { Count: > 0 } && accounts.Count == 0) return No("Es ist niemand ausgewählt.");
            var reply = request.Reply && await notices.ReplyProblemAsync(db, agent, ct) is null;
            var notice = await notices.SendAsync(db, [agent], null, users.ActorId!.Value, Author(http, users), Title(request), Text(request), request.Timeout, reply, accounts, false, ct, request.Urgent);
            await notices.DeliverAsync(notice, [id], accounts, users.UserName);
            var rows = await db.NoticeRecipients.AsNoTracking().Where(r => r.NoticeId == notice.Id).ToListAsync(CancellationToken.None);
            var failed = rows.All(r => r.State == NoticeStates.Failed) ? rows[0].Info : null;
            var to = rows.Where(r => r.Account.Length > 0).Select(NoticeService.NameOf).ToList();
            await audit.WriteAsync("device.message", agent, $"{(to.Count is > 0 and <= 5 ? $"an {string.Join(", ", to)}: " : to.Count > 5 ? $"an {to.Count} Benutzer: " : "")}{Short(notice.Text)}", ct, failed);
            return Results.Json(new { ok = failed is null, message = failed ?? "", id = notice.Id });
        });

        api.MapPost("/customer/{id:guid}", async (Guid id, SendRequest request, UserAccess users, BastionDbContext db, NoticeService notices, AgentConnectionTracker tracker, AuditLog audit, HttpContext http, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            if (!access.Has(Permissions.DevicesMessageMany, id) || await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is not { } customer) return Results.NotFound();
            if (Problem(request) is { } problem) return No(problem);
            var agents = (await Devices(db, access, Permissions.DevicesMessageMany).Where(a => a.Site != null && a.Site.CustomerId == id && a.RemovalRequestedUtc == null && (request.Site == null || a.SiteId == request.Site)).ToListAsync(ct))
                .Where(a => request.Target is not ("Workstation" or "Server") || a.ServerLike == (request.Target == "Server")).ToList();
            var online = agents.Where(a => tracker.IsConnected(a.Id)).Select(a => a.Id).ToList();
            if (agents.Count == 0 || online.Count == 0 && !request.Later) return No("Keines der gewählten Geräte ist online, es wurde nichts gesendet.");
            var notice = await notices.SendAsync(db, agents, id, users.ActorId!.Value, Author(http, users), Title(request), Text(request), request.Timeout, request.Reply, [], request.Later, ct, request.Urgent);
            var user = users.UserName;
            _ = Task.Run(() => notices.DeliverAsync(notice, online, [], user), CancellationToken.None); // wie weit es ist, zeigt die Übersicht
            await audit.WriteAsync("customer.message", customer, $"an {online.Count} von {agents.Count} Geräten{(request.Later && online.Count < agents.Count ? ", die übrigen bekommen sie, sobald sie online sind" : "")}: {Short(notice.Text)}", ct);
            return Results.Json(new { ok = true, message = "", id = notice.Id });
        });
        // Markierte Geräte aus der Geräteliste (ab 0.70.2). Die Kennung in der Adresse ist dort leer.
        api.MapGet("/list/{id:guid}", async (Guid id, UserAccess users, BastionDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var devices = Devices(db, await users.GetAsync(ct), Permissions.DevicesMessageView);
            return Results.Json(await ListAsync(db, db.Notices.Where(n => n.CustomerId == null && db.NoticeRecipients.Any(r => r.NoticeId == n.Id && devices.Any(a => a.Id == r.AgentId))),
                db.NoticeRecipients.Where(r => devices.Any(a => a.Id == r.AgentId)), time, ct));
        });

        api.MapPost("/list/{id:guid}", async (Guid id, SendRequest request, UserAccess users, BastionDbContext db, NoticeService notices, AgentConnectionTracker tracker, AuditLog audit, HttpContext http, CancellationToken ct) =>
        {
            if (Problem(request) is { } problem) return No(problem);
            var ids = (request.Devices ?? []).Distinct().Take(Pages.IndexModel.MaxBulk).ToList();
            if (ids.Count == 0) return No("Keine Geräte markiert.");
            var agents = await Devices(db, await users.GetAsync(ct), Permissions.DevicesMessageMany).Where(a => ids.Contains(a.Id) && a.RemovalRequestedUtc == null).ToListAsync(ct);
            var online = agents.Where(a => tracker.IsConnected(a.Id)).Select(a => a.Id).ToHashSet();
            if (agents.Count == 0 || online.Count == 0 && !request.Later) return No(agents.Count == 0 ? "An keines der markierten Geräte kannst du eine Nachricht senden." : "Keines der markierten Geräte ist online, es wurde nichts gesendet.");
            var notice = await notices.SendAsync(db, agents, null, users.ActorId!.Value, Author(http, users), Title(request), Text(request), request.Timeout, request.Reply, [], request.Later, ct, request.Urgent);
            var user = users.UserName;
            _ = Task.Run(() => notices.DeliverAsync(notice, online.ToList(), [], user), CancellationToken.None); // wie weit es ist, zeigt die Übersicht
            foreach (var a in agents.Where(a => request.Later || online.Contains(a.Id))) await audit.WriteAsync("device.message", a, (online.Contains(a.Id) ? "" : "Vorgemerkt, bis das Gerät online ist: ") + Short(notice.Text), ct);
            var skipped = ids.Count - agents.Count;
            return Results.Json(new { ok = true, message = skipped == 0 ? "" : $"{skipped} {(skipped == 1 ? "Gerät" : "Geräte")} übersprungen: ohne Agent oder ohne Recht.", id = notice.Id });
        });
        // Fertige Texte (ab 0.111.0). Ansehen darf sie, wer Nachrichten senden darf, ändern nur, wer das bei allen Kunden darf.
        api.MapGet("/texts", async (UserAccess users, BastionDbContext db, CancellationToken ct) => Results.Json(new
        {
            edit = (await users.GetAsync(ct)).HasGlobal(Permissions.DevicesMessageOne),
            texts = (await db.Templates.AsNoTracking().Where(t => t.Kind == MessageTexts.Kind && !t.Gone).ToListAsync(ct)).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(t => { var text = MessageTexts.Parse(t.Json); return new { t.Id, t.Name, text.Title, text.Text }; }),
        }));
        api.MapPost("/texts", async (TextRequest request, UserAccess users, BastionDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            if (!(await users.GetAsync(ct)).HasGlobal(Permissions.DevicesMessageOne)) return Results.Forbid();
            var name = Validation.Clean(request.Name, 100);
            if (name.Length == 0) return No("Bitte einen Namen angeben.");
            var (text, problem) = MessageTexts.Clean(request.Title, request.Text);
            if (text is null) return No(problem!);
            var rows = await db.Templates.Where(t => t.Kind == MessageTexts.Kind).ToListAsync(ct);
            // Derselbe Name überschreibt nur, wenn der Benutzer genau diese Vorlage ändern will.
            var row = request.Id is { } id ? rows.Find(t => t.Id == id) : null;
            if (request.Id is not null && row is null) return No("Die Vorlage gibt es nicht mehr.");
            if (rows.Any(t => t != row && string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase))) return No("Eine Vorlage mit diesem Namen gibt es schon.");
            if (row is null && rows.Count >= MessageTexts.Max) return No($"Möglich sind höchstens {MessageTexts.Max} eigene Vorlagen.");
            var created = row is null;
            if (row is null) db.Templates.Add(row = new() { Id = Guid.CreateVersion7(), Kind = MessageTexts.Kind });
            (row.Name, row.Json, row.UpdatedUtc, row.UpdatedBy) = (name, text.Json(), time.GetUtcNow(), users.UserName);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(created ? "template.create" : "template.update", TextTarget(name), "", ct);
            return Results.Json(new { ok = true, message = "", id = row.Id });
        });
        api.MapPost("/texts/{id:guid}/delete", async (Guid id, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            if (!(await users.GetAsync(ct)).HasGlobal(Permissions.DevicesMessageOne)) return Results.Forbid();
            if (await db.Templates.FirstOrDefaultAsync(t => t.Id == id && t.Kind == MessageTexts.Kind, ct) is not { } row) return No("Die Vorlage gibt es nicht mehr.");
            db.Templates.Remove(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("template.delete", TextTarget(row.Name), "", ct);
            return Results.Json(new { ok = true, message = "" });
        });
        return app;
    }

    private static AuditTarget TextTarget(string name) => new("template", $"{name} (Nachrichtentext)");

    private static IQueryable<AgentEntity> Devices(BastionDbContext db, EffectiveAccess access, string right)
        => UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView), access, right);

    private static async Task<object> ListAsync(BastionDbContext db, IQueryable<NoticeEntity> which, IQueryable<NoticeRecipientEntity> visible, TimeProvider time, CancellationToken ct)
    {
        var list = await which.AsNoTracking().OrderByDescending(n => n.SentUtc).Take(Recent).ToListAsync(ct);
        var ids = list.Select(n => n.Id).ToList();
        var rows = (await visible.AsNoTracking().Where(r => ids.Contains(r.NoticeId)).Select(r => new { Row = r, r.Agent!.Hostname }).ToListAsync(ct)).ToLookup(r => r.Row.NoticeId);
        var lost = time.GetUtcNow().AddMinutes(-5);
        return list.Select(n => new
        {
            n.Id, at = n.SentUtc, n.Author, n.Title, n.Text, n.Timeout, n.Reply,
            people = rows[n.Id].OrderBy(r => r.Hostname, StringComparer.OrdinalIgnoreCase).ThenBy(r => NoticeService.NameOf(r.Row), StringComparer.OrdinalIgnoreCase).Select(r => new
            {
                device = r.Hostname, deviceId = r.Row.AgentId, r.Row.Account, name = r.Row.Account.Length > 0 ? NoticeService.NameOf(r.Row) : r.Row.State == NoticeStates.Sent && r.Row.Info.Length == 0 ? "Alle Terminals" : "",
                // Ohne Konto und immer noch „wartet“: Der Server wurde mitten im Senden neu gestartet.
                state = r.Row is { State: NoticeStates.Waiting, AccountKey: "" } ? r.Row.AtUtc < lost ? NoticeStates.Failed : "sending" : r.Row.State,
                at = r.Row.AtUtc, shown = r.Row.ShownUtc, chat = r.Row.ChatId, r.Row.Info,
            }),
        });
    }

    private static string? Problem(SendRequest r) => Text(r).Length == 0 ? "Die Nachricht ist leer." : Text(r).Length > NoticeLimits.Text ? $"Eine Nachricht darf höchstens {NoticeLimits.Text} Zeichen haben." : null;
    private static string Text(SendRequest r) => string.Concat((r.Text ?? "").Replace("\r\n", "\n").Where(c => c == '\n' || !char.IsControl(c))).Trim();
    private static string Title(SendRequest r)
    {
        var title = string.Concat((r.Title ?? "").Where(c => !char.IsControl(c))).Trim();
        return title.Length == 0 ? "Nachricht vom IT-Support" : title.Length > NoticeLimits.Title ? title[..NoticeLimits.Title] : title;
    }
    private static string Short(string text) => text.Length > 200 ? text[..200] + "…" : text;
    private static IResult No(string message) => Results.Json(new { ok = false, message });
    private static string Author(HttpContext http, UserAccess users) => http.User.FindFirst("bastion:display")?.Value is { Length: > 0 } display ? display : users.UserName;
}
