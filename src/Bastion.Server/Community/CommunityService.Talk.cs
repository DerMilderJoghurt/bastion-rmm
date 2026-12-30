using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Sharing;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Community;

/// <summary>Antworten und Stand der Wünsche und Fehler: lesen, antworten, Gelesenes merken.</summary>
public sealed partial class CommunityService
{
    /// <summary>Eigene Wünsche fragt Bastion von selbst ab, lange unveränderte seltener. Beim Öffnen reicht ein Stand von eben.</summary>
    public static readonly TimeSpan TalkPace = TimeSpan.FromMinutes(15), TalkSlow = TimeSpan.FromHours(6), TalkFresh = TimeSpan.FromSeconds(45), TalkQuiet = TimeSpan.FromDays(30);
    private const int MaxPages = 5, MaxTalks = 20, MaxReplies = 20;

    private static CommunityTalk? Parse(CommunityTalkEntity? row)
    {
        try { return row is null || row.Json.Length == 0 ? null : JsonSerializer.Deserialize<CommunityTalk>(row.Json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    /// <summary>Alles, was hier schon bekannt ist, und was dieser Benutzer davon gelesen hat.</summary>
    public async Task<(Dictionary<int, CommunityTalk> Talks, Dictionary<int, DateTimeOffset> Read)> TalksAsync(CancellationToken ct)
    {
        var user = userAccess.UserId;
        return ((await db.CommunityTalks.AsNoTracking().ToListAsync(ct)).Select(Parse).OfType<CommunityTalk>().ToDictionary(t => t.Issue),
            await db.CommunityReads.AsNoTracking().Where(r => r.UserId == user).ToDictionaryAsync(r => r.Issue, r => r.AtUtc, ct));
    }

    /// <summary>Zahl der ungelesenen Antworten und Änderungen an Wünschen, die von hier kamen.</summary>
    public async Task<int> UnreadAsync(CancellationToken ct)
    {
        if (await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct) is not { } account) return 0;
        var mine = db.CommunityVotes.Where(v => v.GitHubId == account.GitHubId && v.Kind == CommunityVoteEntity.Wish).Select(v => v.Issue);
        var user = userAccess.UserId;
        var rows = await db.CommunityTalks.AsNoTracking().Where(t => mine.Contains(t.Issue)).Select(t => new { t, Read = db.CommunityReads.Where(r => r.UserId == user && r.Issue == t.Issue).Select(r => (DateTimeOffset?)r.AtUtc).FirstOrDefault() })
            .Where(x => x.t.LastUtc != null && (x.Read == null || x.t.LastUtc > x.Read)).ToListAsync(ct);
        return rows.Sum(x => Parse(x.t)?.Unread(x.Read, account.GitHubId) ?? 0);
    }

    /// <summary>Der Verlauf eines Eintrags. Danach gilt er für diesen Benutzer als gelesen.</summary>
    public async Task<(CommunityTalk Talk, long Me, DateTimeOffset? Read, string? Problem)> TalkAsync(int issue, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityView, ct);
        var main = await db.CommunitySources.FirstAsync(s => s.Main, ct);
        var account = await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct);
        var row = await db.CommunityTalks.FirstOrDefaultAsync(t => t.Issue == issue, ct);
        // Nur Wünsche und Fehler, nicht irgendein anderes Issue.
        if (row is null && !CommunityLists.Wishes(main.WishesJson).Any(w => w.Issue == issue) && !await db.CommunityVotes.AnyAsync(v => v.Issue == issue && v.Kind == CommunityVoteEntity.Wish, ct)) throw new ShareException("Diesen Eintrag gibt es nicht mehr.");
        string? problem = null;
        if (!demo.Enabled && (row is null || row.CheckedUtc < time.GetUtcNow() - TalkFresh))
        {
            try { row = await FetchTalkAsync(issue, account?.Problem is null ? account : null, main, ct); }
            // Ohne Verbindung gilt, was zuletzt bekannt war.
            catch (ShareException e) when (Parse(row) is not null) { problem = e.Message; }
        }
        var talk = Parse(row) ?? throw new ShareException(Unreachable);
        var before = await MarkReadAsync(issue, talk, ct);
        return (talk, account?.GitHubId ?? 0, before, problem);
    }

    /// <returns>Bis wann er vorher gelesen war.</returns>
    private async Task<DateTimeOffset?> MarkReadAsync(int issue, CommunityTalk talk, CancellationToken ct)
    {
        var last = talk.Lines.Count > 0 ? talk.Lines.Max(l => l.At) : talk.Created;
        var seen = await db.CommunityReads.FirstOrDefaultAsync(r => r.UserId == userAccess.UserId && r.Issue == issue, ct);
        var before = seen?.AtUtc;
        if (before >= last || userAccess.UserId is not { } user) return before;
        if (seen is null) db.CommunityReads.Add(seen = new() { UserId = user, Issue = issue });
        seen.AtUtc = last;
        try { await db.SaveChangesAsync(ct); }
        // Zwei Fenster zugleich.
        catch (DbUpdateException) { db.Entry(seen).State = EntityState.Detached; }
        return before;
    }

    private async Task<CommunityTalkEntity> FetchTalkAsync(int issue, GitHubAccountEntity? account, CommunitySourceEntity main, CancellationToken ct)
    {
        var path = $"{Path(main.Repository)}/{issue}";
        var token = account is null ? TokenOf(main) : null;
        async Task<JsonElement> Get(string p)
        {
            try { return account is not null ? await accounts.CallAsync(account, HttpMethod.Get, p, null, ct) : await JsonAsync(p, token, ct); }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new ShareException(Unreachable); }
        }
        var item = await Get(path);
        List<JsonElement> events = [];
        for (var page = 1; page <= MaxPages; page++)
        {
            var part = await Get($"{path}/timeline?per_page=100&page={page}");
            if (part.ValueKind != JsonValueKind.Array) break;
            events.AddRange(part.EnumerateArray());
            if (part.GetArrayLength() < 100) break;
        }
        CommunityTalk talk;
        try { talk = CommunityTalk.Read(item, events, main.Repository.Split('/')[0]); }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException) { throw new ShareException(Unreachable); }
        var row = await db.CommunityTalks.FirstOrDefaultAsync(t => t.Issue == issue, ct);
        if (row is null) db.CommunityTalks.Add(row = new() { Issue = issue });
        (row.Json, row.LastUtc, row.CheckedUtc) = (JsonSerializer.Serialize(talk, JsonSerializerOptions.Web), talk.Lines.Count > 0 ? talk.Lines.Max(l => l.At) : null, time.GetUtcNow());
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (!ct.IsCancellationRequested) { db.Entry(row).State = EntityState.Detached; }
        return row;
    }

    /// <summary>Schreibt eine Antwort. Sie steht danach öffentlich auf GitHub.</summary>
    public async Task ReplyAsync(int issue, string? text, bool fine, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityWish, ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        text = ShareEntry.Block(text, 4000).Replace("<!--", "", StringComparison.Ordinal).Trim();
        if (text.Length < 2) throw new ShareException("Schreib zuerst etwas.");
        await CheckTextAsync(text, fine, ct);
        var account = await AccountAsync(ct);
        var main = await db.CommunitySources.FirstAsync(s => s.Main, ct);
        var (talk, _, _, _) = await TalkAsync(issue, ct);
        var since = time.GetUtcNow().AddDays(-1);
        if (talk.Lines.Count(l => l.AuthorId == account.GitHubId && l.State.Length == 0 && l.At > since) >= MaxReplies) throw new ShareException($"Mehr als {MaxReplies} am Tag gehen nicht. Versuche es morgen noch einmal.");
        await accounts.CallAsync(account, HttpMethod.Post, $"{Path(Repository)}/{issue}/comments", new { body = text }, ct);
        await audit.WriteAsync("community.reply", new AuditTarget("community", talk.Title), $"Antwort, Konto {account.Login}", ct);
        try { await MarkReadAsync(issue, Parse(await FetchTalkAsync(issue, account, main, ct)) ?? talk, ct); }
        // Geschrieben ist sie. Zu sehen ist sie dann beim nächsten Abruf.
        catch (ShareException e) { logger.LogInformation("Community: {Message}", e.Message); }
    }

    /// <summary>Sieht nach, ob es bei den Wünschen von hier etwas Neues gibt.</summary>
    internal async Task WatchTalksAsync(CancellationToken ct)
    {
        if (demo.Enabled) return;
        var now = time.GetUtcNow();
        var mine = await db.CommunityVotes.AsNoTracking().Where(v => v.Kind == CommunityVoteEntity.Wish).Select(v => new { v.Issue, v.GitHubId, v.AtUtc }).ToListAsync(ct);
        var known = await db.CommunityTalks.AsNoTracking().Select(t => new { t.Issue, t.CheckedUtc, t.LastUtc }).ToDictionaryAsync(t => t.Issue, ct);
        // Was nur jemand angesehen hat, bleibt nicht ewig liegen.
        var own = mine.Select(m => m.Issue).Distinct().ToList();
        await db.CommunityTalks.Where(t => !own.Contains(t.Issue) && t.CheckedUtc < now - TalkQuiet).ExecuteDeleteAsync(ct);
        var due = mine.DistinctBy(m => m.Issue).Where(m => !known.TryGetValue(m.Issue, out var k) || k.CheckedUtc < now - ((k.LastUtc ?? m.AtUtc) > now - TalkQuiet ? TalkPace : TalkSlow))
            .OrderBy(m => known.TryGetValue(m.Issue, out var k) ? k.CheckedUtc : DateTimeOffset.MinValue).Take(MaxTalks).ToList();
        if (due.Count == 0) return;
        var main = await db.CommunitySources.FirstAsync(s => s.Main, ct);
        var all = await db.GitHubAccounts.Where(a => a.Problem == null).ToListAsync(ct);
        foreach (var m in due)
        {
            try { await FetchTalkAsync(m.Issue, all.Find(a => a.GitHubId == m.GitHubId && a.Problem is null), main, ct); }
            catch (ShareGoneException)
            {
                // Auf GitHub gelöscht: nicht alle 15 Minuten danach fragen.
                if (known.ContainsKey(m.Issue)) await db.CommunityTalks.Where(t => t.Issue == m.Issue).ExecuteUpdateAsync(s => s.SetProperty(t => t.CheckedUtc, now), ct);
                else { db.CommunityTalks.Add(new() { Issue = m.Issue, CheckedUtc = now }); await db.SaveChangesAsync(ct); }
            }
            catch (ShareException e) { logger.LogInformation("Community: {Message}", e.Message); return; }
        }
    }
}
