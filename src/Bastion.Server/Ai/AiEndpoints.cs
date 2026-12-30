using System.Text.Json;
using Bastion.Server.Api;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Search;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Ai;

/// <summary>
/// Schnittstelle der Seite „KI-Chat“ (ab 0.113.0). Antworten kommen Zeile für Zeile als JSON, während sie entstehen. Sie laufen auf dem Server weiter, wenn der Browser geht, und lassen sich danach
/// wieder mitlesen. API-Keys haben hier keinen Zutritt: Freigeben soll ein Mensch.
/// </summary>
public static class AiEndpoints
{
    /// <param name="Redo">Diese Frage ersetzen: Alles danach fällt weg. Ohne Text bleibt sie, wie sie war, und nur die Antwort kommt neu.</param>
    /// <param name="Topic">„KI fragen“: Art und Kennung, siehe <see cref="AiTopics"/>.</param>
    public sealed record AskRequest(Guid? Chat, Guid Provider, string? Model, string? Text, Guid[]? Files = null, long? Redo = null, TopicRequest? Topic = null);
    public sealed record TopicRequest(string? Kind, string? Id);
    public sealed record DecideRequest(long Message, bool Yes);
    public sealed record NameRequest(string? Title);
    public sealed record SwitchRequest(bool On);
    public sealed record PromptRequest(Guid? Id, string? Kind, string? Title, string? Text, bool All);
    public sealed record ScheduleRequest(Guid? Id, string? Title, string? Text, Guid Provider, string? Model, bool Enabled, int Days, int Minute, bool Mail, bool Telegram);
    public sealed record NoteRequest(Guid Device, string? Text);

    private sealed record Row(Guid Id, string Title, DateTimeOffset At, bool Pinned, bool Public, int Unread, DateTimeOffset? Deleted, Guid User, string Owner, Guid? Provider);

    /// <summary>Was ein Benutzer lesen darf: alles Eigene, auch im Papierkorb, und was andere öffentlich gemacht haben.</summary>
    private static IQueryable<AiChatEntity> Readable(BastionDbContext db, Guid user) => db.AiChats.AsNoTracking().Where(c => c.UserId == user || c.Public && c.DeletedUtc == null);
    private static IQueryable<AiChatEntity> Own(BastionDbContext db, Guid user, Guid chat) => db.AiChats.Where(c => c.Id == chat && c.UserId == user);

    /// <summary>Treffer in Titeln und Nachrichten. Ergebnisse von Werkzeugen zählen nicht, die sieht auch im Chat niemand.</summary>
    internal static IQueryable<AiChatEntity> Find(BastionDbContext db, IQueryable<AiChatEntity> chats, IEnumerable<string> likes)
    {
        foreach (var like in likes)
            chats = chats.Where(c => EF.Functions.ILike(c.Title, like, "\\") || db.AiMessages.Any(m => m.ChatId == c.Id && (m.Role == "user" || m.Role == "assistant") && EF.Functions.ILike(m.Text, like, "\\")));
        return chats;
    }

    /// <summary>Die Stelle, an der die Wörter stehen, je Chat die neueste.</summary>
    internal static async Task<Dictionary<Guid, (long Message, string Text)>> PlacesAsync(BastionDbContext db, IReadOnlyList<Guid> chats, IReadOnlyList<SearchWord> words, CancellationToken ct)
    {
        var likes = words.Select(w => w.Like).ToArray();
        var found = new Dictionary<Guid, (long, string)>();
        foreach (var chat in chats)
        {
            var rows = db.AiMessages.AsNoTracking().Where(m => m.ChatId == chat && (m.Role == "user" || m.Role == "assistant") && likes.Any(l => EF.Functions.ILike(m.Text, l, "\\")));
            if (await rows.OrderByDescending(m => m.Id).Select(m => new { m.Id, m.Text }).FirstOrDefaultAsync(ct) is { } m)
                found[chat] = (m.Id, SearchWords.Snippet(m.Text.ReplaceLineEndings(" "), words.FirstOrDefault(w => SearchWords.Has(m.Text, w.Text))?.Text ?? words[0].Text));
        }
        return found;
    }

    public static void MapAi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/ai").RequireAuthorization().AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Method != "GET")
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            }
            var users = http.RequestServices.GetRequiredService<UserAccess>();
            if (users.UserId is null) return Results.Unauthorized();
            return (await users.GetAsync(http.RequestAborted)).HasAny(Permissions.AiChat) ? await next(context) : Results.Forbid();
        });

        // ---- Listen ----
        api.MapGet("/chats", async (string? tab, string? find, UserAccess users, BastionDbContext db, AiRuns runs, AiStore store, CancellationToken ct) =>
        {
            var me = users.UserId!.Value;
            var chats = tab switch
            {
                "public" => db.AiChats.AsNoTracking().Where(c => c.Public && c.DeletedUtc == null),
                "trash" => db.AiChats.AsNoTracking().Where(c => c.UserId == me && c.DeletedUtc != null),
                _ => db.AiChats.AsNoTracking().Where(c => c.UserId == me && c.DeletedUtc == null),
            };
            var words = string.IsNullOrWhiteSpace(find) ? [] : await SearchWords.LoadAsync(db, find.Trim()[..Math.Min(find.Trim().Length, 100)], null, ct);
            chats = Find(db, chats, words.Select(w => w.Like));
            // Der zuletzt benutzte steht oben, angepinnte des Besitzers noch darüber.
            var order = tab switch { "trash" => chats.OrderByDescending(c => c.DeletedUtc), "public" => chats.OrderByDescending(c => c.ActiveUtc), _ => chats.OrderByDescending(c => c.Pinned).ThenByDescending(c => c.ActiveUtc) };
            var rows = await order.Take(words.Count > 0 ? 50 : 300)
                .Select(c => new Row(c.Id, c.Title, c.ActiveUtc, c.Pinned, c.Public, c.Unread, c.DeletedUtc, c.UserId, db.Users.Where(u => u.Id == c.UserId).Select(u => u.DisplayName != "" ? u.DisplayName : u.Username).FirstOrDefault() ?? "", c.ProviderId)).ToListAsync(ct);
            var places = words.Count > 0 ? await PlacesAsync(db, [.. rows.Select(r => r.Id)], words, ct) : [];
            return Results.Json(new
            {
                trash = await db.AiChats.CountAsync(c => c.UserId == me && c.DeletedUtc != null, ct), days = store.Current.TrashDays,
                chats = rows.Select(r => new
                {
                    id = r.Id, title = r.Title, at = r.At, @public = r.Public, mine = r.User == me, pinned = r.User == me && r.Pinned, unread = r.User == me ? r.Unread : 0, owner = tab == "public" ? r.Owner : null, running = runs.Running(r.Id),
                    until = r.Deleted?.AddDays(store.Current.TrashDays), hit = places.TryGetValue(r.Id, out var p) ? new { message = p.Message, text = p.Text } : null,
                }),
            });
        });

        api.MapGet("/chats/{id:guid}", async (Guid id, UserAccess users, BastionDbContext db, McpPlans plans, AiRuns runs, CancellationToken ct) =>
        {
            var me = users.UserId!.Value;
            // Erst nachsehen, ob noch etwas läuft, dann lesen: So fehlt am Übergang nichts.
            var running = runs.Running(id);
            if (await Readable(db, me).FirstOrDefaultAsync(c => c.Id == id, ct) is not { } chat) return Results.NotFound();
            var mine = chat.UserId == me;
            var rows = await db.AiMessages.AsNoTracking().Where(m => m.ChatId == id).OrderByDescending(m => m.Id).Take(600).OrderBy(m => m.Id).ToListAsync(ct);
            var owner = mine ? null : await db.Users.Where(u => u.Id == chat.UserId).Select(u => u.DisplayName != "" ? u.DisplayName : u.Username).FirstOrDefaultAsync(ct);
            return Results.Json(new
            {
                id, title = chat.Title, provider = chat.ProviderId, model = chat.Model, running, mine, owner, @public = chat.Public, deleted = chat.DeletedUtc is not null,
                messages = rows.Select(m =>
                {
                    var data = AiChats.Read(m.DataJson);
                    return new
                    {
                        id = m.Id, role = m.Role, text = m.Role is "tool" or "note" ? null : m.Text, model = m.Model, at = m.TimeUtc, input = m.InputTokens, output = m.OutputTokens, failed = data.Failed, call = data.CallId, links = data.Links,
                        calls = data.Calls?.Select(c => new { id = c.Id, name = c.Name, about = AiChats.About(new(c.Id, c.Name, c.Args)) }),
                        plan = data.Plan is { } p ? new { text = p.Text, danger = p.Danger, until = p.Until, state = p.State ?? (mine && plans.Find(p.Id, me) is not null ? null : "late"), script = p.Own } : null,
                        topic = data.Topic is { } t ? new { title = t.Title, href = t.Href, kind = t.Kind } : null,
                        files = data.Files?.Select(f => new { id = f.Id, name = f.Name, kind = f.Kind, size = f.Size }),
                    };
                }),
            });
        });

        // ---- Mitlesen ----
        api.MapGet("/chats/{id:guid}/live", async (Guid id, long after, HttpContext http, UserAccess users, BastionDbContext db, AiRuns runs) =>
        {
            if (!await Readable(db, users.UserId!.Value).AnyAsync(c => c.Id == id, http.RequestAborted)) return Results.NotFound();
            await StreamAsync(http, runs.Find(id), after);
            return Results.Empty;
        });

        api.MapPost("/chats/{id:guid}/stop", (Guid id, UserAccess users, AiRuns runs) =>
        {
            if (runs.Find(id) is not { } run || run.User != users.UserId) return Results.NotFound();
            run.Stop();
            return Results.NoContent();
        });

        api.MapPost("/chats/{id:guid}/seen", async (Guid id, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            await Own(db, users.UserId!.Value, id).Where(c => c.Unread > 0).ExecuteUpdateAsync(s => s.SetProperty(c => c.Unread, 0), ct);
            return Results.NoContent();
        });

        api.MapGet("/news", async (UserAccess users, BastionDbContext db, AiRuns runs, CancellationToken ct) =>
        {
            var me = users.UserId!.Value;
            return Results.Json(new
            {
                unread = await db.AiChats.Where(c => c.UserId == me && c.DeletedUtc == null).SumAsync(c => c.Unread, ct), running = runs.Busy(me),
                news = runs.News(me).Select(n => new { key = n.Key, chat = n.Chat, title = n.Title, kind = n.Kind }),
            });
        });

        // ---- Ordnen ----
        api.MapPost("/chats/{id:guid}/name", async (Guid id, NameRequest body, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            if (Validation.Clean(body.Title ?? "", 120) is not { Length: > 0 } title) return Results.BadRequest();
            return await Own(db, users.UserId!.Value, id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Title, title), ct) > 0 ? Results.NoContent() : Results.NotFound();
        });

        api.MapPost("/chats/{id:guid}/pin", async (Guid id, SwitchRequest body, UserAccess users, BastionDbContext db, CancellationToken ct) =>
            await Own(db, users.UserId!.Value, id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Pinned, body.On), ct) > 0 ? Results.NoContent() : Results.NotFound());

        api.MapPost("/chats/{id:guid}/public", async (Guid id, SwitchRequest body, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var chat = Own(db, users.UserId!.Value, id).Where(c => c.DeletedUtc == null);
            if (await chat.Select(c => c.Title).FirstOrDefaultAsync(ct) is not { } title) return Results.NotFound();
            if (await chat.Where(c => c.Public != body.On).ExecuteUpdateAsync(s => s.SetProperty(c => c.Public, body.On), ct) > 0) await audit.WriteAsync("ai.publish", null, $"„{title}“: {(body.On ? "öffentlich" : "privat")}", ct);
            return Results.NoContent();
        });

        // Weiterschreiben darf nur der Besitzer. Alle anderen nehmen sich eine Kopie.
        api.MapPost("/chats/{id:guid}/copy", async (Guid id, UserAccess users, BastionDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var (me, now) = (users.UserId!.Value, time.GetUtcNow());
            if (await Readable(db, me).FirstOrDefaultAsync(c => c.Id == id && c.DeletedUtc == null, ct) is not { } from) return Results.NotFound();
            var foreign = from.UserId != me;
            await using var step = await db.Database.BeginTransactionAsync(ct);
            var copy = new AiChatEntity { Id = Guid.NewGuid(), UserId = me, Title = from.Title, ProviderId = from.ProviderId, Model = from.Model, CreatedUtc = now, ActiveUtc = now };
            db.AiChats.Add(copy);
            await db.SaveChangesAsync(ct);
            var files = (await db.AiFiles.AsNoTracking().Where(f => f.ChatId == id && f.MessageId != null).OrderBy(f => f.CreatedUtc).ToListAsync(ct)).ToLookup(f => f.MessageId!.Value);
            foreach (var m in await db.AiMessages.AsNoTracking().Where(m => m.ChatId == id && m.Role != "error").OrderBy(m => m.Id).ToListAsync(ct))
            {
                var data = AiChats.Read(m.DataJson);
                // Den Plan eines anderen kann niemand freigeben.
                if (data.Plan is { State: null } plan) data = data with { Plan = plan with { State = "late" } };
                var own = files[m.Id].Select(f => new AiFileEntity { Id = Guid.NewGuid(), UserId = me, ChatId = copy.Id, Name = f.Name, Type = f.Type, Kind = f.Kind, Size = f.Size, Data = f.Data, CreatedUtc = f.CreatedUtc }).ToList();
                if (data.Files is not null) data = data with { Files = [.. own.Select(f => new AiChats.FileData(f.Id, f.Name, f.Kind, f.Size))] };
                var row = new AiMessageEntity
                {
                    ChatId = copy.Id, Role = m.Role, Model = m.Model, TimeUtc = m.TimeUtc, DataJson = m.DataJson is null ? null : AiChats.Write(data),
                    // Was die KI mit den Rechten des anderen gelesen hat, war im Chat nicht zu sehen und kommt auch so nicht mit.
                    Text = foreign && (m.Role is "tool" or "note") ? AiChats.Wrapped(Texts.Say("[Aus dem Chat eines anderen Benutzers kopiert. Das Ergebnis ist nicht dabei, sieh bei Bedarf selbst nach.]")) : m.Text,
                };
                db.AiMessages.Add(row);
                await db.SaveChangesAsync(ct);
                foreach (var f in own) f.MessageId = row.Id;
                db.AiFiles.AddRange(own);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
            await step.CommitAsync(ct);
            return Results.Json(new { id = copy.Id });
        });

        // ---- Papierkorb ----
        api.MapPost("/chats/{id:guid}/delete", async (Guid id, UserAccess users, BastionDbContext db, AiRuns runs, TimeProvider time, CancellationToken ct) =>
        {
            var now = time.GetUtcNow();
            if (await Own(db, users.UserId!.Value, id).Where(c => c.DeletedUtc == null).ExecuteUpdateAsync(s => s.SetProperty(c => c.DeletedUtc, now).SetProperty(c => c.Unread, 0), ct) == 0) return Results.NotFound();
            runs.Find(id)?.Stop();
            return Results.NoContent();
        });
        api.MapPost("/chats/{id:guid}/restore", async (Guid id, UserAccess users, BastionDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            // Zählt als benutzt, sonst räumt Bastion einen alten Chat am selben Tag wieder weg.
            var now = time.GetUtcNow();
            return await Own(db, users.UserId!.Value, id).Where(c => c.DeletedUtc != null).ExecuteUpdateAsync(s => s.SetProperty(c => c.DeletedUtc, (DateTimeOffset?)null).SetProperty(c => c.ActiveUtc, now), ct) > 0 ? Results.NoContent() : Results.NotFound();
        });
        api.MapPost("/chats/{id:guid}/purge", async (Guid id, UserAccess users, BastionDbContext db, CancellationToken ct) =>
            await Own(db, users.UserId!.Value, id).Where(c => c.DeletedUtc != null).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound());
        api.MapPost("/trash/empty", async (UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            await db.AiChats.Where(c => c.UserId == users.UserId && c.DeletedUtc != null).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });

        // ---- Dateien ----
        api.MapPost("/files", async (HttpContext http, UserAccess users, BastionDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType || (await http.Request.ReadFormAsync(ct)).Files.GetFile("file") is not { } file) return Results.BadRequest();
            if (file.Length > AiFiles.MaxPdf) return Problem("Die Datei ist zu groß. Bilder gehen bis 5 MB, PDF bis 20 MB, Text bis 2 MB.");
            var me = users.UserId!.Value;
            var since = time.GetUtcNow().AddHours(-1);
            if (await db.AiFiles.CountAsync(f => f.UserId == me && f.CreatedUtc > since, ct) >= 200) return Problem("Das waren viele Dateien in kurzer Zeit. Warte etwas.");
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer, ct);
            var (kind, type, data, problem) = AiFiles.Look(buffer.ToArray());
            if (problem is not null) return Problem(problem);
            var name = Validation.Clean(Path.GetFileName(file.FileName.Replace('\\', '/')), 200);
            var row = new AiFileEntity { Id = Guid.NewGuid(), UserId = me, Name = name.Length == 0 ? "Datei" : name, Type = type, Kind = kind, Size = data.Length, Data = data, CreatedUtc = time.GetUtcNow() };
            db.AiFiles.Add(row);
            await db.SaveChangesAsync(ct);
            return Results.Json(new { id = row.Id, name = row.Name, kind, size = row.Size });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AiFiles.MaxPdf + 1024 * 1024));

        api.MapPost("/files/{id:guid}/delete", async (Guid id, UserAccess users, BastionDbContext db, CancellationToken ct) =>
            await db.AiFiles.Where(f => f.Id == id && f.UserId == users.UserId && f.MessageId == null).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound());

        api.MapGet("/files/{id:guid}", async (Guid id, HttpContext http, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            var me = users.UserId!.Value;
            if (await db.AiFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id && (f.ChatId == null && f.UserId == me || f.ChatId != null && db.AiChats.Any(c => c.Id == f.ChatId && (c.UserId == me || c.Public && c.DeletedUtc == null))), ct) is not { } file) return Results.NotFound();
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            // Nur Bilder zeigt der Browser selbst, alles andere lädt er herunter.
            return file.Kind == AiFileEntity.Image ? Results.File(file.Data, file.Type) : Results.File(file.Data, "application/octet-stream", file.Name);
        });

        api.MapGet("/can", async (Guid provider, string model, AiStore store, AiClient client, CancellationToken ct) =>
            store.Find(provider) is { Enabled: true } who && AiStore.Read(who).Models.Contains(model) ? Results.Json(await client.SkillsAsync(who, model, ct) is var s ? new { image = s.Images, pdf = s.Pdf, text = true } : null) : Results.NotFound());

        // ---- Vorlagen und feste Anweisungen ----
        api.MapGet("/prompts", async (UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            var shared = (await users.GetAsync(ct)).HasGlobal(Permissions.AiPromptsShared);
            var rows = await db.AiPrompts.AsNoTracking().Where(p => p.UserId == null || p.UserId == users.UserId).OrderBy(p => p.Title).ToListAsync(ct);
            return Results.Json(new
            {
                shared, prompts = rows.Where(p => p.Kind == AiPromptEntity.Prompt).Select(p => new { id = p.Id, title = p.Title, text = p.Text, all = p.UserId is null }),
                ownRule = rows.Find(p => p.Kind == AiPromptEntity.Rule && p.UserId is not null)?.Text ?? "", allRule = rows.Find(p => p.Kind == AiPromptEntity.Rule && p.UserId is null)?.Text ?? "",
            });
        });

        api.MapPost("/prompts", async (PromptRequest body, UserAccess users, BastionDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (me, rule) = (users.UserId!.Value, body.Kind == AiPromptEntity.Rule);
            var shared = (await users.GetAsync(ct)).HasGlobal(Permissions.AiPromptsShared);
            var (title, text) = (rule ? "" : Validation.Clean(body.Title ?? "", 80), (body.Text ?? "").Replace("\0", "", StringComparison.Ordinal).Trim());
            if (text.Length > 8000) return Problem("Der Text darf höchstens 8.000 Zeichen haben.");
            if (!rule && (title.Length == 0 || text.Length == 0)) return Problem("Bitte Namen und Text eintragen.");
            Guid? owner = body.All ? null : me;
            var row = rule ? await db.AiPrompts.FirstOrDefaultAsync(p => p.Kind == AiPromptEntity.Rule && p.UserId == owner, ct) : body.Id is { } id ? await db.AiPrompts.FirstOrDefaultAsync(p => p.Id == id && p.Kind == AiPromptEntity.Prompt && (p.UserId == null || p.UserId == me), ct) : null;
            if (!rule && body.Id is not null && row is null) return Results.NotFound();
            if ((body.All || row is { UserId: null }) && !shared) return Results.Forbid();
            var before = row?.Text ?? "";
            if (row is null)
            {
                if (await db.AiPrompts.CountAsync(p => p.UserId == owner, ct) >= 200) return Problem("Mehr als 200 Vorlagen gehen nicht.");
                db.AiPrompts.Add(row = new() { Id = Guid.NewGuid(), Kind = rule ? AiPromptEntity.Rule : AiPromptEntity.Prompt, CreatedUtc = time.GetUtcNow() });
            }
            (row.UserId, row.Title, row.Text) = (owner, title, text);
            await db.SaveChangesAsync(ct);
            // Was für alle gilt, steht im Protokoll.
            if (body.All && before != text) await audit.WriteAsync("ai.prompts", null, rule ? "Feste Anweisungen für alle" : $"Vorlage „{title}“", ct);
            return Results.Json(new { id = row.Id });
        });

        api.MapPost("/prompts/{id:guid}/delete", async (Guid id, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            if (await db.AiPrompts.FirstOrDefaultAsync(p => p.Id == id && (p.UserId == null || p.UserId == users.UserId), ct) is not { } row) return Results.NotFound();
            if (row.UserId is null && !(await users.GetAsync(ct)).HasGlobal(Permissions.AiPromptsShared)) return Results.Forbid();
            db.AiPrompts.Remove(row);
            await db.SaveChangesAsync(ct);
            if (row.UserId is null) await audit.WriteAsync("ai.prompts", null, $"Vorlage „{row.Title}“ gelöscht", ct);
            return Results.NoContent();
        });

        // ---- Fragen nach Zeitplan ----
        api.MapGet("/schedules", async (UserAccess users, BastionDbContext db, Notifications.Notifier notifier, CancellationToken ct) =>
        {
            var me = users.UserId!.Value;
            var (email, linked) = (await db.Users.Where(u => u.Id == me).Select(u => u.Email).FirstOrDefaultAsync(ct) ?? "", await db.TelegramLinks.AnyAsync(l => l.UserId == me, ct));
            var on = notifier.Settings;
            return Results.Json(new
            {
                // Warum ein Weg nicht geht, sagt die Seite gleich dazu.
                mail = !on.On(Notifications.NotifyChannels.Mail) && !on.On(Notifications.NotifyChannels.Graph) ? Texts.Say("Unter Einstellungen › Benachrichtigungen ist kein Mail-Kanal eingeschaltet.") : email.Length == 0 ? Texts.Say("In deinem Konto steht keine E-Mail-Adresse.") : null, email,
                telegram = !on.On(Notifications.NotifyChannels.Telegram) ? Texts.Say("Telegram ist nicht eingeschaltet.") : !linked ? Texts.Say("Dein Telegram ist nicht verknüpft. Das geht unter Einstellungen › Workflows.") : null,
                zone = TimeZoneInfo.Local.Id,
                list = await db.AiSchedules.AsNoTracking().Where(s => s.UserId == me).OrderBy(s => s.Title).Select(s => new { s.Id, s.Title, s.Text, provider = s.ProviderId, s.Model, s.Enabled, s.Days, s.Minute, s.Mail, s.Telegram, next = s.NextUtc, last = s.LastUtc, problem = s.LastProblem, chat = s.LastChatId }).ToListAsync(ct),
            });
        });

        api.MapPost("/schedules", async (ScheduleRequest body, UserAccess users, BastionDbContext db, AiStore store, TimeProvider time, CancellationToken ct) =>
        {
            var (me, title, text) = (users.UserId!.Value, Validation.Clean(body.Title ?? "", 80).Trim(), (body.Text ?? "").Replace("\0", "", StringComparison.Ordinal).Trim());
            if (title.Length == 0 || text.Length is 0 or > 8000) return Problem("Trag einen Namen und eine Frage ein, die Frage mit höchstens 8.000 Zeichen.");
            if (body.Days is < 1 or > 127 || body.Minute is < 0 or > 1439) return Problem("Wähl mindestens einen Tag und eine Uhrzeit.");
            if (store.Find(body.Provider) is not { Enabled: true } provider || !AiStore.Read(provider).Models.Contains(body.Model ?? "")) return Problem("Dieses Modell gibt es nicht mehr. Wähl ein anderes.");
            var row = body.Id is { } id ? await db.AiSchedules.FirstOrDefaultAsync(s => s.Id == id && s.UserId == me, ct) : null;
            if (row is null)
            {
                if (body.Id is not null) return Results.NotFound();
                if (await db.AiSchedules.CountAsync(s => s.UserId == me, ct) >= AiSchedules.MaxPerUser) return Problem($"Mehr als {AiSchedules.MaxPerUser} Fragen nach Zeitplan gehen nicht.");
                db.AiSchedules.Add(row = new() { Id = Guid.NewGuid(), UserId = me, CreatedUtc = time.GetUtcNow() });
            }
            (row.Title, row.Text, row.ProviderId, row.Model, row.Enabled, row.Days, row.Minute, row.Mail, row.Telegram) = (title, text, provider.Id, body.Model!, body.Enabled, body.Days, body.Minute, body.Mail, body.Telegram);
            row.NextUtc = body.Enabled ? AiSchedules.Next(body.Days, body.Minute, time.GetUtcNow(), TimeZoneInfo.Local) : null;
            await db.SaveChangesAsync(ct);
            return Results.Json(new { id = row.Id });
        });

        api.MapPost("/schedules/{id:guid}/delete", async (Guid id, UserAccess users, BastionDbContext db, CancellationToken ct) =>
            await db.AiSchedules.Where(s => s.Id == id && s.UserId == users.UserId).ExecuteDeleteAsync(ct) > 0 ? Results.NoContent() : Results.NotFound());

        api.MapPost("/schedules/{id:guid}/run", async (Guid id, UserAccess users, BastionDbContext db, AiSchedules schedules, AiRuns runs, CancellationToken ct) =>
        {
            if (!await db.AiSchedules.AnyAsync(s => s.Id == id && s.UserId == users.UserId, ct)) return Results.NotFound();
            _ = Task.Run(() => schedules.RunAsync(id, runs.Stopping), CancellationToken.None);
            return Results.NoContent();
        });

        // ---- Rund um eine Frage ----
        api.MapGet("/topic", async (string? kind, string? id, HttpContext http, CancellationToken ct) =>
            await AiTopics.FindAsync(http, kind, id, ct) is { } topic ? Results.Json(new { kind = topic.Kind, id = topic.Id, title = topic.Title, href = topic.Href }) : Results.NotFound());

        api.MapGet("/usage", async (UserAccess users, BastionDbContext db, AiMeter meter, AiStore store, CancellationToken ct) =>
        {
            var month = new DateOnly(meter.Today.Year, meter.Today.Month, 1);
            var rows = await db.AiUsage.AsNoTracking().Where(u => u.UserId == users.UserId && u.Day >= month).ToListAsync(ct);
            return Results.Json(new { questions = rows.Sum(r => r.Questions), tokens = rows.Sum(r => r.Input + r.Output), cost = rows.Sum(r => r.Cost), unpriced = rows.Sum(r => r.Unpriced), limit = store.Current.MonthlyUser });
        });

        // Eine Antwort als Notiz: Sie kommt unter das, was schon da steht.
        api.MapPost("/note", async (NoteRequest body, UserAccess users, BastionDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var text = (body.Text ?? "").Replace("\0", "", StringComparison.Ordinal).Trim();
            if (text.Length == 0 || await UserAccess.FilterDevices(db.Agents.Include(a => a.Site).ThenInclude(s => s!.Customer), await users.GetAsync(ct), Permissions.DevicesEditNotes).FirstOrDefaultAsync(a => a.Id == body.Device, ct) is not { } agent) return Problem("Bei diesem Gerät darfst du keine Notizen ändern.");
            var next = agent.Notes.Length == 0 ? text : agent.Notes.TrimEnd() + "\n\n" + text;
            if (next.Length > 8000) return Problem("Dafür ist in den Notizen des Geräts kein Platz mehr. Möglich sind 8.000 Zeichen.");
            agent.Notes = next;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("device.notes", agent, "aus dem KI-Chat ergänzt", ct);
            return Results.NoContent();
        });

        // ---- Fragen ----
        api.MapPost("/ask", async (AskRequest body, HttpContext http, UserAccess users, BastionDbContext db, AiStore store, AiClient client, AiMeter meter, AiChats chats, AiRuns runs, TimeProvider time, CancellationToken ct) =>
        {
            var (me, text, now, given) = (users.UserId!.Value, (body.Text ?? "").Trim(), time.GetUtcNow(), (body.Files ?? []).Distinct().ToList());
            if (text.Length > AiChats.MaxText || text.Length == 0 && body.Redo is null && given.Count == 0) return Problem($"Die Frage darf höchstens {AiChats.MaxText} Zeichen haben.");
            if (!store.Current.Enabled) return Problem("Der KI-Chat ist ausgeschaltet.");
            if (store.Find(body.Provider) is not { Enabled: true } provider || !AiStore.Read(provider).Models.Contains(body.Model ?? "")) return Problem("Dieses Modell gibt es nicht mehr. Wähl oben ein anderes.");
            if (await meter.ProblemAsync(me, true, ct) is { } full) return Problem(full);
            if (given.Count > AiFiles.MaxFiles) return Problem($"Mehr als {AiFiles.MaxFiles} Dateien auf einmal gehen nicht.");
            var files = await db.AiFiles.Where(f => given.Contains(f.Id) && f.UserId == me && f.MessageId == null).OrderBy(f => f.CreatedUtc).Select(f => new { f.Id, f.Name, f.Kind, f.Size }).ToListAsync(ct);
            if (files.Count != given.Count) return Problem("Eine der Dateien ist nicht mehr da. Lade sie noch einmal hoch.");
            if (files.Sum(f => (long)f.Size) > AiFiles.MaxSent) return Problem("Zusammen dürfen die Dateien höchstens 20 MB groß sein.");
            if (files.Any(f => f.Kind != AiFileEntity.Plain))
            {
                var can = await client.SkillsAsync(provider, body.Model!, ct);
                if (files.FirstOrDefault(f => !can.Has(f.Kind)) is { } no) return Problem(no.Kind == AiFileEntity.Pdf ? "Dieses Modell kann keine PDF-Dateien lesen. Nimm ein anderes, zum Beispiel von Claude oder OpenAI." : "Dieses Modell kann keine Bilder sehen. Nimm ein anderes.");
            }
            var topic = body.Topic is { } about ? await AiTopics.FindAsync(http, about.Kind, about.Id, ct) : null;
            if (body.Topic is not null && topic is null) return Problem("Worum es gehen soll, gibt es nicht mehr, oder du darfst es nicht sehen.");

            var id = body.Chat ?? Guid.NewGuid();
            if (body.Chat is not null && !await Own(db, me, id).AnyAsync(c => c.DeletedUtc == null, ct)) return Results.NotFound();
            AiRun run;
            try { run = runs.Begin(id, me); }
            catch (AiException ex) { return Problem(ex.Message); }
            try
            {
                var data = new AiChats.Data(Topic: topic, Files: files.Count == 0 ? null : [.. files.Select(f => new AiChats.FileData(f.Id, f.Name, f.Kind, f.Size))]);
                long message;
                if (body.Chat is null)
                {
                    var line = (text.Length > 0 ? text : files.FirstOrDefault()?.Name ?? topic?.Title ?? "KI-Chat").ReplaceLineEndings(" ");
                    db.AiChats.Add(new() { Id = id, UserId = me, Title = line.Length > 60 ? line[..60].TrimEnd() + "…" : line, ProviderId = provider.Id, Model = body.Model!, CreatedUtc = now, ActiveUtc = now });
                    await db.SaveChangesAsync(ct);
                }
                else await Own(db, me, id).ExecuteUpdateAsync(s => s.SetProperty(c => c.ProviderId, provider.Id).SetProperty(c => c.Model, body.Model!), ct);
                if (body.Redo is { } redo)
                {
                    if (await db.AiMessages.FirstOrDefaultAsync(m => m.Id == redo && m.ChatId == id && m.Role == "user", ct) is not { } old) throw new AiException("Diese Frage gibt es nicht mehr.");
                    await db.AiMessages.Where(m => m.ChatId == id && m.Id > redo).ExecuteDeleteAsync(ct);
                    if (text.Length > 0) old.Text = text.Replace("\0", "", StringComparison.Ordinal);
                    await db.SaveChangesAsync(ct);
                    await Own(db, me, id).ExecuteUpdateAsync(s => s.SetProperty(c => c.ActiveUtc, now), ct);
                    message = redo;
                }
                else
                {
                    message = await chats.AddAsync(db, id, new() { Role = "user", Text = text, DataJson = topic is null && files.Count == 0 ? null : AiChats.Write(data) }, ct);
                    if (files.Count > 0) await db.AiFiles.Where(f => given.Contains(f.Id) && f.UserId == me && f.MessageId == null).ExecuteUpdateAsync(s => s.SetProperty(f => f.ChatId, id).SetProperty(f => f.MessageId, message), ct);
                }
                run.Saved = message;
                await meter.CountAsync(me, provider, body.Model!, 1, 0, 0, 0);
                run.Tell(new { t = "chat", id, message });
                chats.Answer(http, run);
            }
            catch (AiException ex) { run.End(); return Problem(ex.Message); }
            catch { run.End(); throw; }
            await StreamAsync(http, run, 0);
            return Results.Empty;
        });

        api.MapPost("/chats/{id:guid}/decide", async (Guid id, DecideRequest body, HttpContext http, UserAccess users, BastionDbContext db, AiChats chats, AiRuns runs, CancellationToken ct) =>
        {
            var me = users.UserId!.Value;
            if (!await Own(db, me, id).AnyAsync(c => c.DeletedUtc == null, ct)) return Results.NotFound();
            AiRun run;
            try { run = runs.Begin(id, me); }
            catch (AiException ex) { return Problem(ex.Message); }
            run.Saved = await db.AiMessages.Where(m => m.ChatId == id).MaxAsync(m => (long?)m.Id, CancellationToken.None) ?? 0;
            chats.Approve(http, run, body.Message, body.Yes);
            await StreamAsync(http, run, 0);
            return Results.Empty;
        });
    }

    private static IResult Problem(string text) => Results.Json(new { error = Texts.Say(text) }, statusCode: 400);

    /// <summary>Schickt mit, was gerade passiert. Geht der Browser weg, endet nur das Mitlesen.</summary>
    private static async Task StreamAsync(HttpContext http, AiRun? run, long after)
    {
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        http.Response.ContentType = "application/x-ndjson; charset=utf-8";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        try
        {
            if (run is null) { await http.Response.WriteAsync(JsonSerializer.Serialize(new { t = "done" }) + "\n", http.RequestAborted); return; }
            await foreach (var line in run.FollowAsync(after, http.RequestAborted))
            {
                await http.Response.WriteAsync(line + "\n", http.RequestAborted);
                await http.Response.Body.FlushAsync(http.RequestAborted);
            }
        }
        catch (Exception ex) when (http.RequestAborted.IsCancellationRequested && ex is OperationCanceledException or IOException) { }
    }
}
