using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Chat;

/// <summary>
/// Unterhaltungen mit den Benutzern am Gerät (ab 0.70.0). Die Nachrichten liegen nur hier in der Datenbank, der Agent holt sie, wenn sie jemand
/// sehen kann. Inhalte stehen weder im Activity Feed noch im Log.
/// </summary>
public sealed class ChatService(ChatRules rules, LogRetention retention, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, AgentToolCatalog tools, TimeProvider time)
{
    private const int MaxLogo = 300 * 1024, PerMinute = 20;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Since, int Count)> _sent = new();

    /// <summary>Der globale Standard, seine Frist steht bei allen anderen unter „Daten &amp; Aufbewahrung“.</summary>
    public ChatRule Global => rules.Global with { Days = retention.Days(LogRetention.Chat) };

    public static string KeyOf(string account) => account.Trim().ToLowerInvariant();

    public async Task<ChatRule> RuleAsync(BastionDbContext db, Guid agent, CancellationToken ct) => (await rules.ForAsync(db, agent, ct)).Rule;

    private static ChatRoomDto Room(ChatEntity c) => new(c.Account, c.LastId, c.LastStaffId, c.ReadId, c.StaffReadId, c is { CanAnswer: true, Done: false });

    // ---- Für das Gerät ----

    /// <returns>null, wenn der Agent keinen Chat kann.</returns>
    public async Task<ChatConfigDto?> ConfigAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null || !ChatRule.Supports(agent)) return null;
        var rule = await RuleAsync(db, agentId, ct);
        if (!rule.AppliesTo(agent)) return new(false, false, "", "", "", null, []);
        var customer = agent.Site?.Customer;
        byte[]? logo = customer is null ? null : await db.CustomerLogos.AsNoTracking()
            .Where(l => l.CustomerId == customer.Id && l.Data.Length <= MaxLogo && (l.ContentType == "image/png" || l.ContentType == "image/jpeg")).Select(l => l.Data).FirstOrDefaultAsync(ct);
        var company = CompanyData.Parse(customer?.CompanyJson);
        var chats = await db.Chats.AsNoTracking().Where(c => c.AgentId == agentId).ToListAsync(ct);
        return new(true, rule.SelfWrite, Provider(rule), company.LegalName is { Length: > 0 } legal ? legal : customer?.Name ?? "", company.BrandColor, logo is null ? null : Convert.ToBase64String(logo),
            chats.Select(Room).ToList());
    }

    private static string Provider(ChatRule rule) => rule.Provider.Length > 0 ? rule.Provider : "Support";

    /// <summary>Gibt eine geänderte Regel gleich an die verbundenen Agents weiter.</summary>
    public async Task PushAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        foreach (var device in (await agents.Select(a => new { a.Id, a.OsPlatform, a.Architecture }).ToListAsync(ct)).Where(d => tracker.IsConnected(d.Id)))
        {
            if (await ConfigAsync(db, device.Id, ct) is not { } config) continue;
            var client = hub.Clients.Group(AgentHub.GroupFor(device.Id));
            await client.ConfigureChat(config);
            if (config.Enabled && AgentPackageCatalog.RidOf(device.OsPlatform, device.Architecture) is { } rid && tools.Offer(AgentToolCatalog.Connect, rid) is { } offer) await client.OfferTools([offer]);
        }
    }

    private Task TellAsync(ChatEntity chat) => tracker.IsConnected(chat.AgentId) ? hub.Clients.Group(AgentHub.GroupFor(chat.AgentId)).ChatChanged(Room(chat)) : Task.CompletedTask;

    public async Task<ChatPageDto?> PageAsync(BastionDbContext db, Guid agentId, string account, long after, CancellationToken ct)
    {
        var key = KeyOf(account);
        var chat = await db.Chats.AsNoTracking().FirstOrDefaultAsync(c => c.AgentId == agentId && c.AccountKey == key, ct);
        if (chat is null) return null;
        var rule = await RuleAsync(db, agentId, ct);
        if (!rule.Enabled) return null;
        var list = await db.ChatMessages.AsNoTracking().Where(m => m.ChatId == chat.Id && m.Id > after).OrderByDescending(m => m.Id).Take(ChatLimits.Page).ToListAsync(ct);
        list.Reverse();
        return new(Room(chat), list.Select(m => new ChatMessageDto(m.Id, m.Kind, m.Kind == ChatKinds.User ? "" : m.Kind == ChatKinds.Staff && rule.ShowName ? m.Author : Provider(rule), m.Text, m.AtUtc)).ToList());
    }

    /// <summary>Ein Benutzer schreibt. Das Gerät hat schon geprüft, wer es ist und ob er darf, hier zählt noch einmal die Regel.</summary>
    /// <returns>Dazu, ob eine neue Unterhaltung begonnen hat.</returns>
    public async Task<(ChatWriteResult Result, bool Started)> UserWritesAsync(BastionDbContext db, AgentEntity agent, string account, string name, Guid id, string text, CancellationToken ct)
    {
        var key = KeyOf(account);
        if (ChatLimits.Clean(text) is not { } clean || key.Length is 0 or > ChatLimits.Account || id == Guid.Empty) return (new(false, "denied"), false);
        var rule = await RuleAsync(db, agent.Id, ct);
        var chat = await db.Chats.FirstOrDefaultAsync(c => c.AgentId == agent.Id && c.AccountKey == key, ct);
        if (!rule.AppliesTo(agent) || !rule.SelfWrite && chat is not { CanAnswer: true, Done: false }) return (new(false, "denied"), false);
        var now = time.GetUtcNow();
        if (chat is null || !await db.ChatMessages.AnyAsync(m => m.ChatId == chat.Id && m.ClientId == id, ct))
        {
            if (!Allowed(agent.Id, now)) return (new(false, "wait"), false);
            var started = chat is null || chat.Done;
            chat ??= Add(db, agent.Id, account, key, now);
            if (Clip(name, ChatLimits.Name) is { Length: > 0 } full) chat.Name = full;
            if (started) (chat.Done, chat.OwnerId, chat.OwnerName, chat.CanAnswer) = (false, null, null, false);
            var message = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.User, Author = ChatViews.NameOf(chat), Text = clean, AtUtc = now, ClientId = id };
            db.ChatMessages.Add(message);
            await db.SaveChangesAsync(ct);
            (chat.LastId, chat.LastUserId, chat.LastUtc) = (message.Id, message.Id, now);
            // Wer schreibt, hat alles darüber gesehen.
            if (chat.LastStaffId > chat.ReadId) chat.ReadId = chat.DeliveredId = chat.LastStaffId;
            if (started && rule.Reply.Length > 0)
            {
                var reply = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.Auto, Author = "Automatische Antwort", Text = rule.Reply, AtUtc = now, ClientId = Guid.NewGuid() };
                db.ChatMessages.Add(reply);
                await db.SaveChangesAsync(ct);
                chat.LastId = reply.Id;
            }
            await db.SaveChangesAsync(ct);
            return (new(true, Page: await PageAsync(db, agent.Id, account, 0, ct)), started);
        }
        return (new(true, Page: await PageAsync(db, agent.Id, account, 0, ct)), false);
    }

    private bool Allowed(Guid agent, DateTimeOffset now)
        => _sent.AddOrUpdate(agent, (now, 1), (_, x) => now - x.Since > TimeSpan.FromMinutes(1) ? (now, 1) : (x.Since, x.Count + 1)).Count <= PerMinute;

    public async Task SeenAsync(BastionDbContext db, Guid agentId, string account, long id, bool read, CancellationToken ct)
    {
        var key = KeyOf(account);
        var chat = await db.Chats.FirstOrDefaultAsync(c => c.AgentId == agentId && c.AccountKey == key, ct);
        if (chat is null) return;
        var upTo = Math.Min(id, chat.LastId);
        chat.DeliveredId = Math.Max(chat.DeliveredId, upTo);
        if (read) chat.ReadId = Math.Max(chat.ReadId, upTo);
        await db.SaveChangesAsync(ct);
    }

    // ---- Für die Techniker ----

    private static ChatEntity Add(BastionDbContext db, Guid agentId, string account, string key, DateTimeOffset now)
    {
        var chat = new ChatEntity { Id = Guid.CreateVersion7(), AgentId = agentId, Account = Clip(account, ChatLimits.Account), AccountKey = key, CreatedUtc = now, LastUtc = now };
        db.Chats.Add(chat);
        return chat;
    }

    /// <summary>Wer antwortet, übernimmt die Unterhaltung, solange sie keinem anderen gehört.</summary>
    /// <returns>Fehlertext oder die Unterhaltung und ob sie neu begonnen hat.</returns>
    public async Task<(string? Problem, ChatEntity? Chat, bool Started)> StaffWritesAsync(BastionDbContext db, AgentEntity agent, string account, string name, Guid userId, string author, Guid id, string text, CancellationToken ct)
    {
        var key = KeyOf(account);
        if (ChatLimits.Clean(text) is not { } clean) return ($"Eine Nachricht darf höchstens {ChatLimits.Text} Zeichen haben und nicht leer sein.", null, false);
        if (key.Length is 0 or > ChatLimits.Account || id == Guid.Empty) return ("Der Benutzer fehlt.", null, false);
        if (!ChatRule.Supports(agent)) return (ChatViews.Unsupported(agent), null, false);
        if (!(await RuleAsync(db, agent.Id, ct)).AppliesTo(agent)) return ("Der Chat ist für dieses Gerät ausgeschaltet.", null, false);
        var chat = await db.Chats.FirstOrDefaultAsync(c => c.AgentId == agent.Id && c.AccountKey == key, ct);
        if (chat is not null && await db.ChatMessages.AnyAsync(m => m.ChatId == chat.Id && m.ClientId == id, ct)) return (null, chat, false);
        var now = time.GetUtcNow();
        var started = chat is null || chat.Done;
        chat ??= Add(db, agent.Id, account, key, now);
        if (chat.Name.Length == 0) chat.Name = Clip(name, ChatLimits.Name);
        if (started) (chat.Done, chat.OwnerId) = (false, null);
        if (chat.OwnerId is null) (chat.OwnerId, chat.OwnerName) = (userId, Clip(author, 100));
        var message = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.Staff, UserId = userId, Author = Clip(author, 100), Text = clean, AtUtc = now, ClientId = id };
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(ct);
        (chat.LastId, chat.LastStaffId, chat.LastUtc, chat.CanAnswer) = (message.Id, message.Id, now, true);
        chat.StaffReadId = Math.Max(chat.StaffReadId, chat.LastUserId);
        await db.SaveChangesAsync(ct);
        await TellAsync(chat);
        return (null, chat, started);
    }

    public async Task StaffReadsAsync(BastionDbContext db, ChatEntity chat, long id, CancellationToken ct)
    {
        id = Math.Min(id, chat.LastUserId);
        if (id <= chat.StaffReadId) return;
        chat.StaffReadId = id;
        await db.SaveChangesAsync(ct);
        await TellAsync(chat);
    }

    public async Task DoneAsync(BastionDbContext db, ChatEntity chat, bool done, CancellationToken ct)
    {
        chat.Done = done;
        if (done) chat.StaffReadId = Math.Max(chat.StaffReadId, chat.LastUserId);
        await db.SaveChangesAsync(ct);
        await TellAsync(chat);
    }

    private static string Clip(string? text, int max)
    {
        var clean = string.Concat((text ?? "").Where(c => !char.IsControl(c))).Trim();
        return clean.Length > max ? clean[..max] : clean;
    }

    // ---- Aufbewahrung ----

    /// <summary>Nachrichten, für die der globale Standard gilt.</summary>
    public static IQueryable<ChatMessageEntity> Inheriting(BastionDbContext db)
        => db.ChatMessages.Where(m => m.Chat!.Agent!.Site == null || !db.ScopeRules.Any(r => r.Kind == ChatRules.Kind && r.Scope == ScopedRules<ChatRule>.Customer && r.Target == m.Chat.Agent.Site.CustomerId));

    /// <summary>Kunden mit eigener Regel, danach alle leeren Unterhaltungen.</summary>
    public static async Task<int> PruneAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var n = 0;
        foreach (var row in await db.ScopeRules.AsNoTracking().Where(r => r.Kind == ChatRules.Kind && r.Scope == ScopedRules<ChatRule>.Customer).ToListAsync(ct))
        {
            if (System.Text.Json.JsonSerializer.Deserialize<ChatRule>(row.Json, System.Text.Json.JsonSerializerOptions.Web)?.Clean().Days is not (> 0 and var days)) continue;
            var limit = now.AddDays(-days);
            n += await db.ChatMessages.Where(m => m.Chat!.Agent!.Site!.CustomerId == row.Target && m.AtUtc < limit).ExecuteDeleteAsync(ct);
        }
        var fresh = now.AddHours(-1);
        await db.Chats.Where(c => c.LastUtc < fresh && !db.ChatMessages.Any(m => m.ChatId == c.Id)).ExecuteDeleteAsync(ct);
        return n;
    }
}
