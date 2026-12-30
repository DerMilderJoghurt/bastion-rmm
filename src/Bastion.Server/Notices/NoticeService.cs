using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Chat;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Notices;

/// <summary>Nachrichten an die Benutzer am Gerät und die Rückmeldung dazu (ab 0.70.1).</summary>
public sealed class NoticeService(IServiceScopeFactory scopes, ChatService chats, AgentActionService actions, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, AgentToolCatalog tools, Queue.QueueSettings queue, TimeProvider time, ILogger<NoticeService> logger)
{
    private const int AtOnce = 16;
    /// <summary>Das Gerät war beim Senden offline und bekommt sie, sobald es sich meldet (ab 0.70.4). Diesen Stand kennt nur der Server.</summary>
    public const string Queued = "queued";
    /// <summary>Jemand hat eine Nachricht bestätigt oder beantwortet: Gerät und Nachricht. Ein Job, der sie geschickt hat, trägt es bei sich nach (ab 0.106.0).</summary>
    public Func<BastionDbContext, Guid, Guid, Task>? Answered { get; set; }
    public TimeSpan QueueAge => TimeSpan.FromDays(queue.Days);
    /// <summary>Ein Agent meldet in seiner Antwort und danach von selbst. Beides nacheinander, sonst gäbe es einen Empfänger doppelt.</summary>
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    public static bool Supports(AgentEntity agent) => SmallAgents.Can(agent, AgentActions.Notice) && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.NoticeMinVersion);

    /// <summary>Warum der Benutzer an diesem Gerät nicht antworten kann, null = er kann.</summary>
    public async Task<string?> ReplyProblemAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct)
        => agent.SmallJson is not null ? "Der kleine Agent zeigt Nachrichten nur in offenen Konsolen an, antworten geht dort nicht." : !Supports(agent) ? $"Antworten braucht am Gerät Agent {AgentFeatures.NoticeMinVersion} oder neuer."
            : !(await chats.RuleAsync(db, agent.Id, ct)).AppliesTo(agent) ? "Antworten geht nur, wenn der Chat für dieses Gerät eingeschaltet ist." : null;

    /// <param name="accounts">Nur diese Konten, leer = alle Angemeldeten.</param>
    /// <param name="later">Geräte, die offline sind, bekommen sie, sobald sie sich melden.</param>
    public async Task<NoticeEntity> SendAsync(BastionDbContext db, IReadOnlyList<AgentEntity> agents, Guid? customer, Guid userId, string author, string title, string text, int timeout, bool reply, IReadOnlyList<string> accounts, bool later, CancellationToken ct, bool urgent = false)
    {
        var now = time.GetUtcNow();
        var notice = new NoticeEntity { Id = Guid.CreateVersion7(), CustomerId = customer, UserId = userId, Author = Clip(author, 100), Title = title, Text = text, Timeout = Math.Clamp(timeout, 0, NoticeLimits.Timeout), Reply = reply, Urgent = urgent, SentUtc = now };
        db.Notices.Add(notice);
        foreach (var agent in agents)
            db.NoticeRecipients.Add(tracker.IsConnected(agent.Id) ? new() { NoticeId = notice.Id, AgentId = agent.Id, State = NoticeStates.Waiting, AtUtc = now }
                : new() { NoticeId = notice.Id, AgentId = agent.Id, State = later ? Queued : NoticeStates.Failed, AtUtc = now, Info = later ? "" : "Das Gerät ist offline." });
        await db.SaveChangesAsync(ct);
        return notice;
    }

    /// <summary>Holt nach, was wartete, weil das Gerät offline war.</summary>
    public async Task DeliverQueuedAsync(BastionDbContext db, TimeSpan settle, CancellationToken ct)
    {
        var (now, limit) = (time.GetUtcNow(), time.GetUtcNow() - QueueAge);
        await db.NoticeRecipients.Where(r => r.State == Queued && r.Notice!.SentUtc < limit)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.State, NoticeStates.Failed).SetProperty(r => r.Info, "Verfallen, das Gerät hat sich nicht rechtzeitig gemeldet.").SetProperty(r => r.AtUtc, now), ct);
        var waiting = await db.NoticeRecipients.AsNoTracking().Include(r => r.Notice).Where(r => r.State == Queued).OrderBy(r => r.Id).ToListAsync(ct);
        foreach (var group in waiting.Where(r => tracker.ConnectedSince(r.AgentId) is { } since && now - since >= settle).GroupBy(r => r.NoticeId))
        {
            var ids = new List<Guid>();
            foreach (var r in group)
                if (await db.NoticeRecipients.Where(x => x.Id == r.Id && x.State == Queued).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, NoticeStates.Waiting).SetProperty(x => x.AtUtc, now), ct) > 0) ids.Add(r.AgentId);
            if (ids.Count > 0) _ = Task.Run(() => DeliverAsync(group.First().Notice!, ids, [], group.First().Notice!.Author), CancellationToken.None);
        }
    }

    /// <summary>Bringt sie zu den Geräten. Läuft weiter, wenn der Techniker die Seite schließt.</summary>
    public async Task DeliverAsync(NoticeEntity notice, IReadOnlyList<Guid> agents, IReadOnlyList<string> accounts, string user)
    {
        using var slots = new SemaphoreSlim(AtOnce);
        await Task.WhenAll(agents.Where(tracker.IsConnected).Select(async id =>
        {
            await slots.WaitAsync();
            try { await DeliverAsync(notice, id, accounts, user); }
            catch (Exception ex) { logger.LogWarning(ex, "Nachricht an Benutzer auf {AgentId} nicht zugestellt", id); }
            finally { slots.Release(); }
        }));
    }

    private async Task DeliverAsync(NoticeEntity notice, Guid agentId, IReadOnlyList<string> accounts, string user)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == agentId) is not { } agent) return;
        AgentActionResult result;
        if (Supports(agent))
        {
            var rule = await chats.RuleAsync(db, agentId, CancellationToken.None);
            var (company, color, logo) = await chats.LookAsync(db, agent.Site?.Customer, CancellationToken.None);
            var dto = new NoticeDto(notice.Id, notice.Title, notice.Text, notice.Timeout, notice.Reply && rule.AppliesTo(agent), accounts, rule.ShowName ? notice.Author : rule.Provider, company, color, logo, notice.SentUtc, notice.Urgent);
            // Das Fenster gehört zu Bastion Connect. Fehlt es, holt der Agent es gleich und zeigt die Nachricht so lange noch nicht.
            if (AgentPackageCatalog.RidOf(agent) is { } rid && tools.Offer(AgentToolCatalog.Connect, rid) is { } offer) await hub.Clients.Group(AgentHub.GroupFor(agentId)).OfferTools([offer]);
            result = await actions.RunAsync(agentId, AgentActions.Notice, new Dictionary<string, string> { ["notice"] = JsonSerializer.Serialize(dto, JsonSerializerOptions.Web) }, user, CancellationToken.None);
            if (result is { Ok: true, Output: { } json })
            {
                await ReportAsync(db, agent, JsonSerializer.Deserialize<List<NoticeStateDto>>(json, JsonSerializerOptions.Web) ?? [], null);
                return;
            }
        }
        else if (accounts.Count > 0) result = new(false, agent.SmallJson is not null ? "Einzelne Benutzer auswählen geht mit dem kleinen Agent nicht." : $"Einzelne Benutzer auswählen geht erst mit Agent {AgentFeatures.NoticeMinVersion}.");
        else result = await actions.RunAsync(agentId, AgentActions.Message, new Dictionary<string, string> { ["title"] = notice.Title, ["message"] = notice.Text, ["timeout"] = notice.Timeout.ToString() }, user, CancellationToken.None);
        var (state, info, now) = (result.Ok ? NoticeStates.Sent : NoticeStates.Failed, Clip(result.Message, 300), time.GetUtcNow());
        await db.NoticeRecipients.Where(r => r.NoticeId == notice.Id && r.AgentId == agentId && r.AccountKey == "" && r.State == NoticeStates.Waiting)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.State, state).SetProperty(r => r.Info, info).SetProperty(r => r.AtUtc, now));
    }

    /// <summary>Der Agent sagt, was aus Nachrichten geworden ist. Einmal Bestätigtes bleibt bestätigt, auch wenn Älteres später ankommt.</summary>
    /// <param name="audit">Für den Activity Feed, null = die erste Antwort auf das Senden.</param>
    public async Task ReportAsync(BastionDbContext db, AgentEntity agent, IReadOnlyList<NoticeStateDto> states, AuditLog? audit)
    {
        var gate = _gates.GetOrAdd(agent.Id, _ => new(1));
        var finished = new List<(NoticeEntity Notice, NoticeRecipientEntity Recipient)>();
        await gate.WaitAsync();
        try
        {
            foreach (var group in states.Take(NoticeLimits.Accounts).Where(s => NoticeStates.Rank(s.State) >= 0 && s.State != NoticeStates.Failed).GroupBy(s => s.Id))
            {
                var rows = await db.NoticeRecipients.Include(r => r.Notice).Where(r => r.NoticeId == group.Key && r.AgentId == agent.Id).ToListAsync();
                if (rows.FirstOrDefault()?.Notice is not { } notice) continue; // nie an dieses Gerät gegangen oder schon gelöscht
                foreach (var s in group)
                {
                    var key = ChatService.KeyOf(Clip(s.Account, ChatLimits.Account));
                    // Die Zeile ohne Konto steht für das ganze Gerät. Der erste echte Empfänger übernimmt sie.
                    var row = rows.FirstOrDefault(r => r.AccountKey == key) ?? rows.FirstOrDefault(r => r.AccountKey == "");
                    if (row is null)
                    {
                        if (rows.Count >= NoticeLimits.Accounts) break;
                        rows.Add(row = new() { NoticeId = notice.Id, AgentId = agent.Id, State = NoticeStates.Waiting, AtUtc = notice.SentUtc });
                        db.NoticeRecipients.Add(row);
                    }
                    if (row.State == NoticeStates.Failed) (row.State, row.Info) = (NoticeStates.Waiting, ""); // die Antwort kam nicht an, die Nachricht schon
                    (row.AccountKey, row.Account) = (key, Clip(s.Account, ChatLimits.Account));
                    if (Clip(s.Name, ChatLimits.Name) is { Length: > 0 } name) row.Name = name;
                    row.ShownUtc ??= s.ShownUtc is { } shown ? Between(shown, notice.SentUtc) : null;
                    if (NoticeStates.Rank(s.State) <= NoticeStates.Rank(row.State)) continue;
                    (row.State, row.AtUtc) = (s.State, Between(s.AtUtc, notice.SentUtc));
                    if (s.State is NoticeStates.Confirmed or NoticeStates.Closed or NoticeStates.Missed) finished.Add((notice, row));
                }
                await db.SaveChangesAsync();
            }
        }
        finally { gate.Release(); }
        if (Answered is { } tell) foreach (var id in finished.Where(f => f.Recipient.State == NoticeStates.Confirmed).Select(f => f.Notice.Id).Distinct()) await tell(db, agent.Id, id);
        if (audit is null) return;
        foreach (var (notice, r) in finished)
            await audit.WriteAsAsync(null, AuditLog.AgentActor, r.State == NoticeStates.Confirmed ? "notice.confirmed" : "notice.unconfirmed", agent,
                $"„{notice.Title}“, {NameOf(r)}{(r.State == NoticeStates.Confirmed ? "" : r.ShownUtc is null ? ": nicht gesehen" : r.State == NoticeStates.Closed ? ": automatisch geschlossen" : ": abgemeldet ohne OK")}");
    }

    /// <summary>Die Uhr am Gerät kann falsch gehen.</summary>
    private DateTimeOffset Between(DateTimeOffset at, DateTimeOffset sent) => at < sent ? sent : time.GetUtcNow() is var now && at > now ? now : at;

    /// <summary>Der Benutzer antwortet: Die Nachricht wird zum Anfang seiner Unterhaltung mit dem, der sie geschickt hat.</summary>
    public async Task<bool> ReplyAsync(BastionDbContext db, AgentEntity agent, Guid id, string account, string name, AuditLog audit, CancellationToken ct)
    {
        var key = ChatService.KeyOf(account);
        var row = await db.NoticeRecipients.Include(r => r.Notice).FirstOrDefaultAsync(r => r.NoticeId == id && r.AgentId == agent.Id && r.AccountKey == key && key != "", ct);
        if (row?.Notice is not { Reply: true } notice || await chats.StartFromNoticeAsync(db, agent, notice, account, name, ct) is not var (chat, started)) return false;
        if (row.ChatId != chat.Id)
        {
            row.ChatId = chat.Id;
            await db.SaveChangesAsync(ct);
            if (Answered is { } tell) await tell(db, agent.Id, id);
        }
        if (started) await audit.WriteAsAsync(null, AuditLog.AgentActor, "chat.start", agent, $"Antwort auf „{notice.Title}“ von {NameOf(row)}", ct);
        return true;
    }

    public static string NameOf(NoticeRecipientEntity r) => r.Name.Length > 0 ? r.Name : r.Account.Length > 0 ? ChatViews.ShortName(r.Account) : "alle Terminals";

    /// <summary>Nachrichten ohne Empfänger, weil ihre Geräte weg sind.</summary>
    public static Task PruneAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var fresh = now.AddHours(-1);
        return db.Notices.Where(n => n.SentUtc < fresh && !db.NoticeRecipients.Any(r => r.NoticeId == n.Id)).ExecuteDeleteAsync(ct);
    }

    private static string Clip(string? text, int max)
    {
        var clean = string.Concat((text ?? "").Where(c => !char.IsControl(c))).Trim();
        return clean.Length > max ? clean[..max] : clean;
    }
}
