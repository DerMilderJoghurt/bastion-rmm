using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Chat;

/// <summary>Zeile der Übersicht. Zeiten in Millisekunden.</summary>
/// <param name="Waiting">Warum die letzte Nachricht noch nicht angekommen ist, null = ist sie.</param>
public sealed record ChatRow(Guid Id, string Name, Guid Device, string Hostname, string? Customer, long At, string Preview, int Unread, string? Owner, bool Mine, string? Waiting);

/// <param name="Event">Kein Teil des Chats, sondern was ein Techniker am Gerät getan hat. Der Benutzer sieht es nie.</param>
public sealed record ChatLine(long Id, string Kind, string Author, string Text, long At, ChatLineFile? File = null);

public sealed record ChatLineFile(Guid Id, long Size, bool Image);

public sealed record ChatDetail(Guid Id, string Name, string Account, Guid Device, string Hostname, string? Customer, string? Site, bool Online, bool Done, string? Owner, bool Mine, bool CanWrite, bool CanRemote, string? Off,
    long Delivered, long Read, bool More, IReadOnlyList<ChatLine> Messages, IReadOnlyList<ChatLine> Events, IReadOnlyList<string> Typing, IReadOnlyList<string> StaffTyping, int FileMb);

/// <summary>Was die Oberfläche vom Chat zeigt.</summary>
public static class ChatViews
{
    public const int PageSize = 100;

    /// <summary>„Erika Beispiel“, sonst das Konto ohne Domäne.</summary>
    public static string NameOf(ChatEntity c) => c.Name.Length > 0 ? c.Name : ShortName(c.Account);
    public static string ShortName(string account) => account.Split('\\')[^1];

    public static string Unsupported(AgentEntity agent)
        => !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ChatMinVersion) ? $"Der Chat braucht Agent {AgentFeatures.ChatMinVersion}, auf dem Gerät läuft {agent.AgentVersion}."
            : "Auf diesem Gerät gibt es keinen Desktop, an dem jemand chatten könnte.";

    /// <summary>Unterhaltungen, die der Benutzer lesen darf.</summary>
    public static IQueryable<ChatEntity> Visible(BastionDbContext db, EffectiveAccess access, string permission = Permissions.ChatView)
    {
        var agents = UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents, access, Permissions.DevicesView), access, permission);
        return db.Chats.Where(c => agents.Any(a => a.Id == c.AgentId));
    }

    /// <summary>Ungelesene Nachrichten in offenen Unterhaltungen, um die sich noch kein anderer kümmert.</summary>
    /// <param name="device">Nur dieses Gerät. Wer davor sitzt, sieht dann auch, was an Kollegen ging.</param>
    public static async Task<int> UnreadAsync(BastionDbContext db, EffectiveAccess access, Guid user, CancellationToken ct, Guid? device = null)
        => !access.HasAny(Permissions.ChatView) ? 0
            : await Visible(db, access).Where(c => !c.Done && c.LastUserId > c.StaffReadId && (device != null ? c.AgentId == device : c.OwnerId == null || c.OwnerId == user))
                .SumAsync(c => db.ChatMessages.Count(m => m.ChatId == c.Id && m.Kind == ChatKinds.User && m.Id > c.StaffReadId), ct);

    public static async Task<(IReadOnlyList<ChatRow> Rows, int Open, int Mine)> ListAsync(BastionDbContext db, EffectiveAccess access, AgentConnectionTracker tracker, Guid user, string tab, string? search, DateTimeOffset now, CancellationToken ct)
    {
        var all = Visible(db, access).AsNoTracking();
        var open = await all.CountAsync(c => !c.Done, ct);
        var mine = await all.CountAsync(c => !c.Done && c.OwnerId == user, ct);
        var query = tab switch { "done" => all.Where(c => c.Done), "mine" => all.Where(c => !c.Done && c.OwnerId == user), _ => all.Where(c => !c.Done) };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var like = "%" + Search.SearchEndpoint.EscapeLike(search.Trim()) + "%";
            query = query.Where(c => EF.Functions.ILike(c.Name, like, "\\") || EF.Functions.ILike(c.Account, like, "\\") || EF.Functions.ILike(c.Agent!.Hostname, like, "\\") || c.Agent.SystemHostname != null && EF.Functions.ILike(c.Agent.SystemHostname, like, "\\")
                || c.Agent.Site != null && EF.Functions.ILike(c.Agent.Site.Customer!.Name, like, "\\") || db.ChatMessages.Any(m => m.ChatId == c.Id && EF.Functions.ILike(m.Text, like, "\\")));
        }
        var rows = await query.OrderByDescending(c => c.LastUtc).Take(200).Select(c => new
        {
            Chat = c, c.Agent!.Hostname, Customer = c.Agent.Site != null ? c.Agent.Site.Customer!.Name : null,
            Last = db.ChatMessages.Where(m => m.ChatId == c.Id && m.Kind != ChatKinds.Auto).OrderByDescending(m => m.Id).Select(m => new { m.Kind, m.UserId, m.Author, m.Text, m.FileId }).FirstOrDefault(),
            Unread = db.ChatMessages.Count(m => m.ChatId == c.Id && m.Kind == ChatKinds.User && m.Id > c.StaffReadId),
        }).ToListAsync(ct);
        return (rows.Select(r => new ChatRow(r.Chat.Id, NameOf(r.Chat), r.Chat.AgentId, r.Hostname, r.Customer, r.Chat.LastUtc.ToUnixTimeMilliseconds(),
            r.Last is null ? "" : (r.Last.Kind != ChatKinds.Staff ? "" : r.Last.UserId == user ? "Du: " : r.Last.Author + ": ") + (r.Last.FileId is null ? "" : "📎 ") + Preview(r.Last.Text), r.Unread,
            r.Chat.OwnerId is null ? null : r.Chat.OwnerName, r.Chat.OwnerId == user, Waiting(r.Chat, tracker.IsConnected(r.Chat.AgentId), now))).ToList(), open, mine);
    }

    private static string Preview(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length > 160 ? line[..160] : line;
    }

    /// <summary>Kurz nach dem Senden fehlt die Bestätigung immer.</summary>
    internal static string? Waiting(ChatEntity c, bool online, DateTimeOffset now)
        => c.LastStaffId <= c.DeliveredId || now - c.LastUtc < TimeSpan.FromSeconds(15) ? null : online ? "Wartet auf Anmeldung" : "Gerät offline";

    /// <param name="before">Ältere Nachrichten vor dieser, 0 = die neuesten.</param>
    /// <param name="open">Der Techniker hat die Unterhaltung gerade vor sich.</param>
    public static async Task<ChatDetail?> DetailAsync(BastionDbContext db, ChatService chats, ChatLive live, EffectiveAccess access, AgentConnectionTracker tracker, Guid user, Guid id, long before, bool open, CancellationToken ct)
    {
        var chat = await Visible(db, access).AsNoTracking().Include(c => c.Agent).ThenInclude(a => a!.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chat?.Agent is not { } agent) return null;
        var list = await db.ChatMessages.AsNoTracking().Where(m => m.ChatId == id && (before == 0 || m.Id < before)).OrderByDescending(m => m.Id).Take(PageSize + 1).ToListAsync(ct);
        var more = list.Count > PageSize;
        if (more) list.RemoveAt(PageSize);
        list.Reverse();
        IReadOnlyList<ChatLine> events = [];
        // Was Techniker nebenbei am Gerät tun, steht im Activity Feed. Hier sieht es nur, wer den auch sonst sehen darf.
        if (list.Count > 0 && access.HasGlobal(Permissions.AuditView))
        {
            var from = list[0].AtUtc;
            var to = before == 0 ? DateTimeOffset.MaxValue : list[^1].AtUtc;
            var names = await db.Users.AsNoTracking().Select(u => new { u.Id, u.DisplayName, u.Username }).ToDictionaryAsync(u => u.Id, u => u.DisplayName.Length > 0 ? u.DisplayName : u.Username, ct);
            var rows = await db.AuditLog.AsNoTracking().Where(e => e.AgentId == agent.Id && e.UserId != null && e.TimeUtc >= from && e.TimeUtc <= to && !e.Action.StartsWith("chat."))
                .OrderByDescending(e => e.Id).Take(50).ToListAsync(ct);
            events = rows.Select(e => new ChatLine(e.Id, "event", names.GetValueOrDefault(e.UserId!.Value) ?? e.UserName,
                AuditActions.Describe(e.Action) + (e.Details.Length > 0 ? $" ({(e.Details.Length > 120 ? e.Details[..120] + "…" : e.Details)})" : "") + (e.Success == false ? ", fehlgeschlagen" : ""), e.TimeUtc.ToUnixTimeMilliseconds())).Reverse().ToList();
        }
        var customer = agent.Site?.CustomerId;
        var rule = await chats.RuleAsync(db, agent.Id, ct);
        if (open && access.Has(Permissions.Any.ChatWrite, customer)) live.Views(id, user);
        var off = !ChatRule.Supports(agent) ? Unsupported(agent) : !rule.AppliesTo(agent) ? "Der Chat ist für dieses Gerät ausgeschaltet." : null;
        return new(chat.Id, NameOf(chat), DeviceSessions.Full(chat.Account, agent.ComputerName), agent.Id, agent.Hostname, agent.Site?.Customer?.Name, agent.Site?.Name, tracker.IsConnected(agent.Id), chat.Done, chat.OwnerId is null ? null : chat.OwnerName, chat.OwnerId == user,
            access.Has(Permissions.Any.ChatWrite, customer), access.Has(Permissions.RemoteView, customer), off, chat.DeliveredId, chat.ReadId, more,
            list.Select(m => new ChatLine(m.Id, m.Kind, m.Kind == ChatKinds.User ? NameOf(chat) : m.Author, m.Text, m.AtUtc.ToUnixTimeMilliseconds(), m.FileId is { } file ? new(file, m.FileSize, m.FileImage.Length > 0) : null)).ToList(), events,
            live.Names(id, staff: false, null), live.Names(id, staff: true, user), rule.FileMb);
    }
}
