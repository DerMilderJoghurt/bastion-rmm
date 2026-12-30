using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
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
public sealed class ChatService(ChatRules rules, LogRetention retention, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, AgentToolCatalog tools, ChatLive live, ChatStore store, Bastion.Server.Branding.BrandSettings brand, TimeProvider time)
{
    private const int PerMinute = 20;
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
        var (company, color, logo) = await LookAsync(db, customer, ct);
        var chats = await db.Chats.AsNoTracking().Where(c => c.AgentId == agentId).ToListAsync(ct);
        return new(true, rule.SelfWrite, Provider(rule), company, color, logo,
            chats.Select(Room).ToList(), rule.UserFiles ? rule.FileMb : 0);
    }

    /// <summary>Firma, Farbe und Logo (Base64), wie sie der Benutzer am Gerät sieht.</summary>
    public Task<(string Company, string Color, string? Logo)> LookAsync(BastionDbContext db, CustomerEntity? customer, CancellationToken ct) => brand.ForCustomerAsync(db, customer, true, ct);

    private static string Provider(ChatRule rule) => rule.Provider.Length > 0 ? rule.Provider : "Support";

    /// <summary>Gibt eine geänderte Regel gleich an die verbundenen Agents weiter.</summary>
    public async Task PushAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        foreach (var device in (await agents.Select(a => new { a.Id, a.OsPlatform, a.Architecture, a.AgentRid }).ToListAsync(ct)).Where(d => tracker.IsConnected(d.Id)))
        {
            if (await ConfigAsync(db, device.Id, ct) is not { } config) continue;
            var client = hub.Clients.Group(AgentHub.GroupFor(device.Id));
            await client.ConfigureChat(config);
            if (config.Enabled && AgentPackageCatalog.RidOf(device.OsPlatform, device.Architecture, device.AgentRid) is { } rid && tools.Offer(AgentToolCatalog.Connect, rid) is { } offer) await client.OfferTools([offer]);
        }
    }

    private Task TellAsync(ChatEntity chat)
    {
        live.Changed(chat.Id, chat.AgentId);
        return TellAgentAsync(chat);
    }

    private Task TellAgentAsync(ChatEntity chat) => tracker.IsConnected(chat.AgentId) ? hub.Clients.Group(AgentHub.GroupFor(chat.AgentId)).ChatChanged(Room(chat)) : Task.CompletedTask;

    public async Task<ChatPageDto?> PageAsync(BastionDbContext db, Guid agentId, string account, long after, CancellationToken ct)
    {
        var key = KeyOf(account);
        var chat = await db.Chats.AsNoTracking().FirstOrDefaultAsync(c => c.AgentId == agentId && c.AccountKey == key, ct);
        if (chat is null) return null;
        var rule = await RuleAsync(db, agentId, ct);
        if (!rule.Enabled) return null;
        var files = KnowsFiles(await db.Agents.Where(a => a.Id == agentId).Select(a => a.AgentVersion).FirstOrDefaultAsync(ct));
        var list = await db.ChatMessages.AsNoTracking().Where(m => m.ChatId == chat.Id && m.Id > after).OrderByDescending(m => m.Id).Take(ChatLimits.Page).ToListAsync(ct);
        list.Reverse();
        return new(Room(chat), list.Select(m => new ChatMessageDto(m.Id, m.Kind, m.Kind == ChatKinds.User ? "" : m.Kind == ChatKinds.Staff && rule.ShowName ? m.Author : Provider(rule),
            m.FileId is null || files ? m.Text : $"{m.Text}\n(Datei. Sie lässt sich öffnen, sobald der Agent aktualisiert ist.)", m.AtUtc, m.FileId is { } file ? new(file, m.Text, m.FileSize, m.FileImage.Length > 0) : null)).ToList());
    }

    private static bool KnowsFiles(string? version) => AgentFeatures.Supports(version, AgentFeatures.ChatFilesMinVersion);

    // ---- Wer gerade schreibt ----

    private static ChatLive.Room LiveRoom(ChatEntity chat, AgentEntity agent) => new(chat.Id, agent.Id, chat.Account, KnowsFiles(agent.AgentVersion));

    public async Task UserTypesAsync(BastionDbContext db, Guid agentId, string account, CancellationToken ct)
    {
        var key = KeyOf(account);
        // Vor der ersten Nachricht gibt es noch keine Unterhaltung, in der es jemand sehen könnte.
        if (await db.Chats.AsNoTracking().Include(c => c.Agent).FirstOrDefaultAsync(c => c.AgentId == agentId && c.AccountKey == key, ct) is { } chat && (await RuleAsync(db, agentId, ct)).Enabled)
            await live.TypesAsync(LiveRoom(chat, chat.Agent!), Guid.Empty, ChatViews.NameOf(chat));
    }

    public async Task StaffTypesAsync(BastionDbContext db, ChatEntity chat, AgentEntity agent, Guid user, string author, bool on, CancellationToken ct)
    {
        var rule = await RuleAsync(db, agent.Id, ct);
        if (on && rule.Enabled) await live.TypesAsync(LiveRoom(chat, agent), user, author);
        else await live.StopsAsync(LiveRoom(chat, agent), user);
    }

    /// <summary>Ein Benutzer schreibt. Das Gerät hat schon geprüft, wer es ist und ob er darf, hier zählt noch einmal die Regel.</summary>
    /// <returns>Dazu, ob eine neue Unterhaltung begonnen hat.</returns>
    public async Task<(ChatWriteResult Result, bool Started)> UserWritesAsync(BastionDbContext db, AgentEntity agent, string account, string name, Guid id, string text, CancellationToken ct, StoredChatFile? file = null)
    {
        var key = KeyOf(account);
        if ((file?.Name ?? ChatLimits.Clean(text)) is not { } clean || key.Length is 0 or > ChatLimits.Account || id == Guid.Empty) return (new(false, "denied"), false);
        var rule = await RuleAsync(db, agent.Id, ct);
        var chat = await db.Chats.FirstOrDefaultAsync(c => c.AgentId == agent.Id && c.AccountKey == key, ct);
        if (!rule.AppliesTo(agent) || !rule.SelfWrite && chat is not { CanAnswer: true, Done: false } || file is not null && !rule.UserFiles) return (new(false, "denied"), false);
        var now = time.GetUtcNow();
        if (chat is null || !await db.ChatMessages.AnyAsync(m => m.ChatId == chat.Id && m.ClientId == id, ct))
        {
            if (!Allowed(agent.Id, now)) return (new(false, "wait"), false);
            var started = chat is null || chat.Done;
            chat ??= Add(db, agent.Id, account, key, now);
            if (Clip(name, ChatLimits.Name) is { Length: > 0 } full) chat.Name = full;
            if (started) (chat.Done, chat.OwnerId, chat.OwnerName, chat.CanAnswer) = (false, null, null, false);
            var message = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.User, Author = ChatViews.NameOf(chat), Text = clean, AtUtc = now, ClientId = id, FileId = file?.Id, FileSize = file?.Size ?? 0, FileImage = file?.Image ?? "" };
            var answer = rule.Reply.Length > 0 && await WantsReplyAsync(db, chat, rule, started, now, ct);
            db.ChatMessages.Add(message);
            await db.SaveChangesAsync(ct);
            (chat.LastId, chat.LastUserId, chat.LastUtc) = (message.Id, message.Id, now);
            // Wer schreibt, hat alles darüber gesehen.
            if (chat.LastStaffId > chat.ReadId) chat.ReadId = chat.DeliveredId = chat.LastStaffId;
            if (answer)
            {
                var reply = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.Auto, Author = "Automatische Antwort", Text = rule.Reply, AtUtc = now, ClientId = Guid.NewGuid() };
                db.ChatMessages.Add(reply);
                await db.SaveChangesAsync(ct);
                chat.LastId = reply.Id;
            }
            await db.SaveChangesAsync(ct);
            await live.StopsAsync(LiveRoom(chat, agent), Guid.Empty);
            live.Changed(chat.Id, agent.Id);
            return (new(true, Page: await PageAsync(db, agent.Id, account, 0, ct)), started);
        }
        return (new(true, Page: await PageAsync(db, agent.Id, account, 0, ct)), false);
    }

    /// <summary>Daran erkennt Bastion eine Meldung über „Problem melden“ im Verlauf wieder.</summary>
    internal const string FactsAuthor = "Stand des Geräts";

    /// <summary>Hängt an die Meldung eines Benutzers an, was Bastion über das Gerät weiß. Es zählt nicht als Antwort eines Technikers.</summary>
    public async Task<bool> AddFactsAsync(BastionDbContext db, AgentEntity agent, string account, string text, CancellationToken ct)
    {
        var key = KeyOf(account);
        var now = time.GetUtcNow();
        if (ChatLimits.Clean(text) is not { } clean || await db.Chats.FirstOrDefaultAsync(c => c.AgentId == agent.Id && c.AccountKey == key && !c.Done, ct) is not { } chat || !(now - chat.LastUtc < TimeSpan.FromMinutes(2))) return false;
        var message = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.Auto, Author = FactsAuthor, Text = clean, AtUtc = now, ClientId = Guid.NewGuid() };
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(ct);
        chat.LastId = message.Id;
        await db.SaveChangesAsync(ct);
        live.Changed(chat.Id, agent.Id);
        return true;
    }

    /// <summary>
    /// Die automatische Antwort kommt am Anfang einer Unterhaltung und danach, wenn eine Weile kein Techniker geschrieben hat, in dieser Zeit höchstens einmal.
    /// Hat gerade einer die Unterhaltung vor sich, kommt keine.
    /// </summary>
    private async Task<bool> WantsReplyAsync(BastionDbContext db, ChatEntity chat, ChatRule rule, bool started, DateTimeOffset now, CancellationToken ct)
    {
        if (live.Watched(chat.Id)) return false;
        if (started) return true;
        if (rule.ReplyMinutes == 0) return false;
        var since = now.AddMinutes(-rule.ReplyMinutes);
        return !await db.ChatMessages.AnyAsync(m => m.ChatId == chat.Id && m.Kind != ChatKinds.User && m.AtUtc > since, ct);
    }

    /// <summary>Darf hier jemand noch eine Datei schicken? Vor dem Hochladen, damit nichts umsonst übertragen wird.</summary>
    /// <returns>Höchstgröße in Bytes oder null.</returns>
    public async Task<long?> UserFileLimitAsync(BastionDbContext db, AgentEntity agent, string account, CancellationToken ct)
    {
        var rule = await RuleAsync(db, agent.Id, ct);
        var key = KeyOf(account);
        return rule is { UserFiles: true } && rule.AppliesTo(agent) && (rule.SelfWrite || await db.Chats.AnyAsync(c => c.AgentId == agent.Id && c.AccountKey == key && c.CanAnswer && !c.Done, ct)) ? rule.FileBytes : null;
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
        live.Changed(chat.Id, agentId);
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
    public async Task<(string? Problem, ChatEntity? Chat, bool Started)> StaffWritesAsync(BastionDbContext db, AgentEntity agent, string account, string name, Guid userId, string author, Guid id, string text, CancellationToken ct, StoredChatFile? file = null)
    {
        var key = KeyOf(account);
        if ((file?.Name ?? ChatLimits.Clean(text)) is not { } clean) return ($"Eine Nachricht darf höchstens {ChatLimits.Text} Zeichen haben und nicht leer sein.", null, false);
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
        var message = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.Staff, UserId = userId, Author = Clip(author, 100), Text = clean, AtUtc = now, ClientId = id, FileId = file?.Id, FileSize = file?.Size ?? 0, FileImage = file?.Image ?? "" };
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(ct);
        (chat.LastId, chat.LastStaffId, chat.LastUtc, chat.CanAnswer) = (message.Id, message.Id, now, true);
        chat.StaffReadId = Math.Max(chat.StaffReadId, chat.LastUserId);
        await db.SaveChangesAsync(ct);
        await live.StopsAsync(LiveRoom(chat, agent), userId);
        await TellAsync(chat);
        return (null, chat, started);
    }

    /// <summary>Ein Benutzer antwortet auf eine Nachricht an ihn: Sie wird zum Eintrag eines Technikers, seine Antwort folgt gleich danach.</summary>
    /// <returns>null, wenn an diesem Gerät niemand chatten darf.</returns>
    public async Task<(ChatEntity Chat, bool Started)?> StartFromNoticeAsync(BastionDbContext db, AgentEntity agent, NoticeEntity notice, string account, string name, CancellationToken ct)
    {
        var key = KeyOf(account);
        if (key.Length is 0 or > ChatLimits.Account || !(await RuleAsync(db, agent.Id, ct)).AppliesTo(agent)) return null;
        var chat = await db.Chats.FirstOrDefaultAsync(c => c.AgentId == agent.Id && c.AccountKey == key, ct);
        if (chat is not null && await db.ChatMessages.AnyAsync(m => m.ChatId == chat.Id && m.ClientId == notice.Id, ct)) return (chat, false);
        var started = chat is null || chat.Done;
        chat ??= Add(db, agent.Id, account, key, time.GetUtcNow());
        if (Clip(name, ChatLimits.Name) is { Length: > 0 } full) chat.Name = full;
        if (started) (chat.Done, chat.OwnerId, chat.OwnerName) = (false, null, null);
        if (chat.OwnerId is null) (chat.OwnerId, chat.OwnerName) = (notice.UserId, notice.Author);
        var message = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.Staff, UserId = notice.UserId, Author = notice.Author, Text = $"{notice.Title}\n{notice.Text}", AtUtc = notice.SentUtc, ClientId = notice.Id };
        db.ChatMessages.Add(message);
        await db.SaveChangesAsync(ct);
        // Gelesen hat er sie schon, sonst käme gleich noch eine Meldung dazu.
        (chat.LastId, chat.LastStaffId, chat.ReadId, chat.DeliveredId, chat.LastUtc, chat.CanAnswer) = (message.Id, message.Id, message.Id, message.Id, time.GetUtcNow(), true);
        await db.SaveChangesAsync(ct);
        await TellAsync(chat);
        return (chat, started);
    }

    public async Task StaffReadsAsync(BastionDbContext db, ChatEntity chat, long id, CancellationToken ct)
    {
        id = Math.Min(id, chat.LastUserId);
        if (id <= chat.StaffReadId) return;
        chat.StaffReadId = id;
        await db.SaveChangesAsync(ct);
        await TellAsync(chat);
    }

    /// <summary>
    /// Auf „Erledigt“ setzen. Der Benutzer bekommt dazu eine Nachricht wie von einem Techniker, damit sie sich am Gerät auch meldet, und kann darauf
    /// antworten: Dann ist die Unterhaltung wieder offen.
    /// </summary>
    /// <returns>Hat der Benutzer eine Rückmeldung bekommen?</returns>
    public async Task<bool> DoneAsync(BastionDbContext db, ChatEntity chat, AgentEntity agent, Guid userId, string author, CancellationToken ct)
    {
        if (chat.Done) return false;
        chat.Done = true;
        chat.StaffReadId = Math.Max(chat.StaffReadId, chat.LastUserId);
        var rule = await RuleAsync(db, agent.Id, ct);
        // Wieder geöffnet und gleich noch einmal erledigt: Das braucht keine zweite Nachricht.
        var last = await db.ChatMessages.AsNoTracking().Where(m => m.ChatId == chat.Id).OrderByDescending(m => m.Id).Select(m => new { m.Kind, m.Text }).FirstOrDefaultAsync(ct);
        var tell = rule.DoneNotice && rule.AppliesTo(agent) && last is not null && !(last.Kind == ChatKinds.Staff && last.Text == rule.DoneText);
        if (tell)
        {
            var now = time.GetUtcNow();
            var message = new ChatMessageEntity { ChatId = chat.Id, Kind = ChatKinds.Staff, UserId = userId, Author = Clip(author, 100), Text = rule.DoneText, AtUtc = now, ClientId = Guid.NewGuid() };
            db.ChatMessages.Add(message);
            await db.SaveChangesAsync(ct);
            (chat.LastId, chat.LastStaffId, chat.LastUtc) = (message.Id, message.Id, now);
        }
        await db.SaveChangesAsync(ct);
        await TellAsync(chat);
        return tell;
    }

    public async Task ReopenAsync(BastionDbContext db, ChatEntity chat, CancellationToken ct)
    {
        chat.Done = false;
        await db.SaveChangesAsync(ct);
        await TellAsync(chat);
    }

    /// <summary>
    /// Löscht eine Unterhaltung samt Bildern und Dateien (ab 0.111.0). Das Gerät bekommt danach die ganze Liste: Was darin fehlt, vergisst auch ein
    /// älterer Agent. Ist es gerade aus, bekommt es sie beim nächsten Verbinden.
    /// </summary>
    /// <returns>false, wenn sie inzwischen schon jemand gelöscht hat.</returns>
    public async Task<bool> DeleteAsync(BastionDbContext db, ChatEntity chat, CancellationToken ct)
    {
        var files = await db.ChatMessages.AsNoTracking().Where(m => m.ChatId == chat.Id && m.FileId != null).Select(m => m.FileId!.Value).ToListAsync(ct);
        if (await db.Chats.Where(c => c.Id == chat.Id).ExecuteDeleteAsync(ct) == 0) return false;
        // Ab hier gibt es sie nicht mehr. Bricht jemand die Anfrage ab, muss der Rest trotzdem weg.
        foreach (var file in files) store.Delete(file);
        live.Changed(chat.Id, chat.AgentId);
        await PushAsync(db, db.Agents.Where(a => a.Id == chat.AgentId), CancellationToken.None);
        return true;
    }

    /// <summary>Übernimmt jemand die Unterhaltung, ändert sich am Gerät nichts.</summary>
    public void Refresh(ChatEntity chat) => live.Changed(chat.Id, chat.AgentId);

    private static string Clip(string? text, int max)
    {
        var clean = string.Concat((text ?? "").Where(c => !char.IsControl(c))).Trim();
        return clean.Length > max ? clean[..max] : clean;
    }

    // ---- Aufbewahrung ----

    /// <summary>Nachrichten, für die der globale Standard gilt.</summary>
    public static IQueryable<ChatMessageEntity> Inheriting(BastionDbContext db)
        => db.ChatMessages.Where(m => m.Chat!.Agent!.Site == null || !db.ScopeRules.Any(r => r.Kind == ChatRules.Kind && r.Scope == ScopedRules<ChatRule>.Customer && r.Target == m.Chat.Agent.Site.CustomerId));

    /// <summary>Räumt nach allem auf, was Nachrichten löscht: Fristen, Geräte und Kunden.</summary>
    public Task PruneFilesAsync(BastionDbContext db, CancellationToken ct) => store.PruneAsync(db, ct);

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
