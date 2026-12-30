using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.Sharing;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Community;

/// <summary>Angaben aus dem Fenster „Teilen“.</summary>
/// <param name="Items">Nur bei einem Paket: seine Teile als „art:kennung“.</param>
public sealed record ShareForm(string? Name, string? Description, string? Vendor, IReadOnlyList<string>? Systems, IReadOnlyList<string>? Tags, string? News, IReadOnlyList<string>? Items, string? Category = null);

/// <summary>Was hinausgehen würde.</summary>
/// <param name="Seen">Prüfsumme des Gezeigten. Beim Absenden muss sie noch stimmen.</param>
public sealed record ShareView(ShareEntry Entry, IReadOnlyList<string> Removed, IReadOnlyList<ShareHint> Hints, string Seen, string Category = "", string Doubt = "");

// Teilen, zurückziehen, bewerten, wünschen. Alles davon geht über ein Issue im Repository der Community. Schreiben darf dort nur dessen eigener Workflow.
public sealed partial class CommunityService
{
    private const int MaxBody = 60_000, MaxPieces = 60, MaxDaily = 5;
    private const string OtherAccount = "Das wurde mit einem anderen GitHub-Konto geteilt. Ändern und zurückziehen geht nur mit diesem.";
    private static string Path(string repository) => $"/repos/{repository}/issues";

    // ---------- Zusammenstellen ----------

    /// <summary>Kategorien aus dem letzten Abruf der Community.</summary>
    public async Task<CommunityCategories> CategoriesAsync(CancellationToken ct) => CommunityCategories.Read(await db.Settings.AsNoTracking().Where(s => s.Key == CommunityCategories.Key).Select(s => s.Value).FirstOrDefaultAsync(ct));

    /// <summary>Baut den Eintrag samt allem, was er braucht. Namen, Adressen und Zugangsdaten bleiben hier.</summary>
    public async Task<ShareView> BuildAsync(string kind, string local, ShareForm form, CancellationToken ct)
    {
        if (ShareKinds.Find(kind) is null) throw new ShareException("Diese Art lässt sich nicht teilen.");
        var access = await userAccess.GetAsync(ct);
        var names = await PortableNames.LoadAsync(db, ct);
        List<SharePart> parts = [];
        List<string> removed = [];
        HashSet<string> done = [];
        Guid id;
        JsonObject content = [];
        string name, description, vendor;
        IReadOnlyList<string> systems = [];
        if (kind == ShareKinds.Bundle)
        {
            id = Guid.TryParse(local, out var known) ? known : Guid.CreateVersion7();
            var items = (form.Items ?? []).Select(i => i.Split(':', 2)).Where(i => i.Length == 2 && i[0] != ShareKinds.Bundle).ToList();
            if (items.Count == 0) throw new ShareException("Wähle mindestens einen Teil für das Paket.");
            (name, description, vendor, systems) = (form.Name ?? "", form.Description ?? "", form.Vendor ?? "", []);
            foreach (var i in items) await AddAsync(i[0], i[1], 0);
            systems = [.. systems.Distinct()];
        }
        else
        {
            done.Add($"{kind}:{local}");
            var draft = await ReadAsync(kind, local);
            id = await db.CommunityShares.Where(s => s.Kind == kind && s.Local == local).Select(s => (Guid?)s.Entry).FirstOrDefaultAsync(ct) ?? Guid.CreateVersion7();
            foreach (var (k, l) in draft.Needs) await AddAsync(k, l, 1);
            (name, description, vendor, systems, content) = (draft.Name, draft.Description, draft.Vendor, draft.Systems, draft.Content);
            removed.AddRange(draft.Removed);
        }
        var entry = new ShareEntry(ShareEntry.FormatName, ShareEntry.SchemaNow, id, kind, ShareEntry.Line(string.IsNullOrWhiteSpace(form.Name) ? name : form.Name, ShareEntry.MaxName), ShareEntry.Block(form.Description ?? description, ShareEntry.MaxDescription),
            ShareEntry.Line(form.Vendor ?? vendor, 60), ShareKinds.CleanSystems(form.Systems ?? systems), ShareEntry.CleanTags(form.Tags), ShareEntry.Block(form.News, ShareEntry.MaxNews), AppInfo.Version.Split('+')[0], content, parts);
        if (entry.Name.Length == 0) throw new ShareException("Gib dem Eintrag einen Namen.");
        var sorts = await CategoriesAsync(ct);
        foreach (var p in parts.Where(p => p.Kind == ShareKinds.Script)) p.Content["category"] = Sort(p.Name, p.Description, [], p.Content, null);
        var category = Sort(entry.Name, entry.Description, entry.Tags, content, form.Category);
        var doubt = sorts.Doubt(category, entry.Name, entry.Description, entry.Tags, CommunityCategories.TextOf(content));
        // Im Inhalt eines Skripts stünde sonst der Name aus der eigenen Bibliothek.
        if (kind == ShareKinds.Script) content.Remove("category");
        entry = entry with { Category = category.Length > 0 ? category : null };
        if (Encoding.UTF8.GetByteCount(entry.Write()) > ShareEntry.MaxBytes) throw new ShareException("Der Eintrag ist zu groß zum Teilen.");
        return new(entry, [.. removed.Distinct()], ShareCheck.Inspect(entry, [.. names.Private()]), Seen(entry), category, doubt);

        // Ohne Auswahl zählt, wonach der Eintrag aussieht, bei Skripten danach die Kategorie in der Bibliothek. Deren eigener Name geht nie hinaus.
        string Sort(string name, string about, IEnumerable<string> tags, JsonObject content, string? chosen)
        {
            var own = content["definition"] is JsonObject ? sorts.Find(content["category"]?.ToString()) : "";
            if (chosen is not null) return sorts.Choose(chosen);
            return sorts.Guess(name, about, tags, CommunityCategories.TextOf(content)) is { Length: > 0 } guess ? guess : own;
        }

        async Task<ShareDraft> ReadAsync(string k, string l)
        {
            if (ShareKinds.Find(k) is not { } what || what.View.Length > 0 && !access.HasGlobal(what.View)) throw new ShareException("Dafür fehlt dir das Recht, diese Einträge hier anzusehen.");
            return await store.OutAsync(k, l, names, ct);
        }
        async Task AddAsync(string k, string l, int depth)
        {
            if (!done.Add($"{k}:{l}")) return;
            if (depth > 8 || done.Count > ShareEntry.MaxParts + 1) throw new ShareException($"Ein Paket kann höchstens {ShareEntry.MaxParts} Teile haben.");
            var draft = await ReadAsync(k, l);
            foreach (var (k2, l2) in draft.Needs) await AddAsync(k2, l2, depth + 1);
            removed.AddRange(draft.Removed);
            parts.Add(new(ShareStore.PartId(k, l), k, ShareEntry.Line(draft.Name, ShareEntry.MaxName), ShareEntry.Block(draft.Description, ShareEntry.MaxDescription), draft.Content));
            if (kind == ShareKinds.Bundle) systems = [.. systems, .. draft.Systems];
        }
    }

    private static string Seen(ShareEntry e) => (e with { Id = Guid.Empty }).Hash();

    // ---------- Teilen ----------

    private async Task<GitHubAccountEntity> AccountAsync(CancellationToken ct)
        => await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct) ?? throw new ShareException("Es ist kein GitHub-Konto verbunden. Das geht unter Einstellungen → Community. Als Datei exportieren geht auch ohne.");

    /// <summary>Das Konto, mit dem ein Eintrag geteilt wurde.</summary>
    private async Task<GitHubAccountEntity> SenderAsync(CommunityShareEntity share, CancellationToken ct)
    {
        var mine = await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct);
        if (mine?.GitHubId == share.GitHubId) return mine;
        // Das Konto dieses Bastion darf jeder mit dem Recht benutzen, ein eigenes nur sein Besitzer.
        return await db.GitHubAccounts.FirstOrDefaultAsync(a => a.UserId == null && a.GitHubId == share.GitHubId, ct) ?? throw new ShareException(OtherAccount);
    }

    private async Task NeedAsync(string right, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(right)) throw new ShareException($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.");
    }

    /// <summary>Teilt einen Eintrag oder eine neue Fassung davon.</summary>
    /// <param name="seen">Was der Benutzer gesehen hat.</param>
    /// <param name="fine">Der Benutzer hat die Hinweise gelesen.</param>
    public async Task<CommunityShareEntity> ShareAsync(string kind, string local, ShareForm form, string? seen, bool fine, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityShare, ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        var main = await db.CommunitySources.AsNoTracking().FirstAsync(s => s.Main, ct);
        if (await db.CommunityImports.AnyAsync(i => i.Kind == kind && i.Local == local && i.SourceId == main.Id, ct)) throw new ShareException("Das kommt selbst aus der Community. Teilen lässt sich nur, was von dir ist.");
        var view = await BuildAsync(kind, local, form, ct);
        if (view.Seen != seen) throw new ShareException("Der Inhalt hat sich gerade geändert. Sieh ihn dir noch einmal an.");
        if (view.Hints.Any(h => h.Block)) throw new ShareException("Darin steht noch ein Kennwort oder Schlüssel. Entferne es zuerst.");
        if (view.Hints.Count > 0 && !fine) throw new ShareException("Bestätige zuerst, dass die gefundenen Stellen öffentlich werden dürfen.");
        if (kind == ShareKinds.Bundle && local.Length == 0) local = view.Entry.Id.ToString();
        var row = await db.CommunityShares.FirstOrDefaultAsync(s => s.Kind == kind && s.Local == local, ct);
        var account = row is null ? await AccountAsync(ct) : await SenderAsync(row, ct);
        var (hash, again) = (view.Entry.Hash(), row is { State: not CommunityShareEntity.Withdrawn });
        if (again && row!.Hash == hash && row.State != CommunityShareEntity.Refused) throw new ShareException("Seit dem letzten Teilen hat sich nichts geändert.");
        if (again && view.Entry.News.Length == 0) throw new ShareException("Schreib kurz dazu, was neu ist.");
        var (body, pieces, mark) = Pack(view.Entry, hash);
        var title = $"[{ShareKinds.Find(kind)!.One}] {view.Entry.Name}";
        var issues = Path(main.Repository);
        var missing = row is null or { Issue: 0 };
        if (!missing)
        {
            try
            {
                foreach (var p in pieces) await accounts.CallAsync(account, HttpMethod.Post, $"{issues}/{row!.Issue}/comments", new { body = p }, ct);
                await accounts.CallAsync(account, HttpMethod.Patch, $"{issues}/{row!.Issue}", new { title, body, state = "open" }, ct);
                Fill();
                await db.SaveChangesAsync(CancellationToken.None);
                await TidyAsync(account, issues, row.Issue, mark, ct);
            }
            // Auf GitHub gelöscht: Der Eintrag kommt als neues Issue, seine Kennung bleibt.
            catch (ShareGoneException) { missing = true; }
        }
        if (missing)
        {
            var made = await accounts.CallAsync(account, HttpMethod.Post, issues, new { title, body }, ct);
            if (row is null) db.CommunityShares.Add(row = new() { Id = Guid.CreateVersion7(), Kind = kind, Local = local, Entry = view.Entry.Id, UserId = account.UserId, GitHubId = account.GitHubId });
            row.Issue = made.GetProperty("number").GetInt32();
            Fill();
            // Ab hier steht der Eintrag auf GitHub, das darf nicht verloren gehen.
            await db.SaveChangesAsync(CancellationToken.None);
            foreach (var p in pieces) await accounts.CallAsync(account, HttpMethod.Post, $"{issues}/{row.Issue}/comments", new { body = p }, ct);
        }
        await audit.WriteAsync("community.share", new AuditTarget("community", view.Entry.Name), $"{ShareKinds.Find(kind)!.One}, Konto {account.Login}{(again ? ", neue Fassung" : "")}", ct);
        return row!;

        void Fill()
        {
            (row!.Login, row.Name, row.Hash, row.State, row.Note, row.SharedUtc, row.SharedBy) = (account.Login, view.Entry.Name, hash, CommunityShareEntity.Sent, null, time.GetUtcNow(), By);
            row.FormJson = JsonSerializer.Serialize(form with { News = null }, JsonSerializerOptions.Web);
        }
    }

    /// <summary>Text des Issues. Passt der Inhalt nicht hinein, kommt er gepackt in eigene Kommentare.</summary>
    internal static (string Body, List<string> Pieces, string Mark) Pack(ShareEntry e, string hash)
    {
        // Ein Gravis im Inhalt könnte den Rahmen beenden.
        var json = e.Write().Replace("`", "\\u0060", StringComparison.Ordinal);
        var intro = "Diesen Eintrag hat Bastion RMM angelegt. Änderungen gehen in Bastion.\n\n";
        string Head(int parts, string mark) => $"<!-- bastion:entry {JsonSerializer.Serialize(new { id = e.Id, kind = e.Kind, hash, parts, mark })} -->\n{intro}";
        if (json.Length <= MaxBody - 1000) return ($"{Head(0, "")}<!-- bastion:content -->\n``````json\n{json}\n``````\n", [], "");
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(json));
        var text = Convert.ToBase64String(packed.ToArray());
        var pieces = text.Chunk(MaxBody).Select(c => new string(c)).ToList();
        if (pieces.Count > MaxPieces) throw new ShareException("Der Eintrag ist zu groß zum Teilen.");
        var name = ShareEntry.HashOf(text)[..8];
        return (Head(pieces.Count, name) + $"Der Inhalt steht gepackt in {pieces.Count} Kommentaren.\n", [.. pieces.Select((p, i) => $"<!-- bastion:part {name} {i + 1}/{pieces.Count} -->\n```\n{p}\n```\n")], name);
    }

    /// <summary>Entfernt die Kommentare der alten Fassung. Klappt das nicht, stört es niemanden.</summary>
    private async Task TidyAsync(GitHubAccountEntity account, string issues, int issue, string mark, CancellationToken ct)
    {
        try
        {
            for (var page = 1; page <= 5; page++)
            {
                var list = await accounts.CallAsync(account, HttpMethod.Get, $"{issues}/{issue}/comments?per_page=100&page={page}", null, ct);
                foreach (var c in list.EnumerateArray())
                {
                    var body = c.GetProperty("body").GetString() ?? "";
                    if (c.GetProperty("user").GetProperty("id").GetInt64() == account.GitHubId && body.StartsWith("<!-- bastion:part ", StringComparison.Ordinal) && (mark.Length == 0 || !body.StartsWith($"<!-- bastion:part {mark} ", StringComparison.Ordinal)))
                        await accounts.CallAsync(account, HttpMethod.Delete, $"{issues}/comments/{c.GetProperty("id").GetInt64()}", null, ct);
                }
                if (list.GetArrayLength() < 100) break;
            }
        }
        catch (Exception e) when (e is ShareException or KeyNotFoundException or InvalidOperationException) { logger.LogInformation("Alte Teile in Issue {Issue} bleiben: {Message}", issue, e.Message); }
    }

    /// <summary>Nimmt einen eigenen Eintrag aus der Community. Wer ihn schon übernommen hat, behält ihn. Das Issue wird gelöscht, darf das Konto das nicht, nur geschlossen.</summary>
    public async Task WithdrawAsync(Guid id, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityShare, ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        var row = await db.CommunityShares.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new ShareException(NoImport);
        if (row.State == CommunityShareEntity.Withdrawn) return;
        var account = await SenderAsync(row, ct);
        var (issue, gone) = ($"{Path(Repository)}/{row.Issue}", row.Issue == 0);
        try
        {
            if (!gone && !(gone = await accounts.DeleteIssueAsync(account, issue, ct))) await accounts.CallAsync(account, HttpMethod.Patch, issue, new { state = "closed", state_reason = "not_planned" }, ct);
        }
        catch (ShareGoneException) { gone = true; }
        if (gone) row.Issue = 0;
        (row.State, row.Note) = (CommunityShareEntity.Withdrawn, null);
        await db.SaveChangesAsync(CancellationToken.None);
        await audit.WriteAsync("community.withdraw", new AuditTarget("community", row.Name), $"Konto {account.Login}, Issue auf GitHub {(gone ? "gelöscht" : "geschlossen")}", ct);
    }

    /// <summary>Entfernt eigene Einträge nur aus der Liste hier. Veröffentlichtes und was noch geprüft wird, muss zuerst zurückgezogen werden.</summary>
    public async Task<int> ForgetAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityShare, ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        var rows = await db.CommunityShares.Where(s => ids.Contains(s.Id)).ToListAsync(ct);
        if (rows.Find(r => r.State is not (CommunityShareEntity.Withdrawn or CommunityShareEntity.Refused)) is { } live) throw new ShareException($"„{live.Name}“ steht noch in der Community oder wird geprüft. Zieh den Eintrag zuerst zurück.");
        db.CommunityShares.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        foreach (var row in rows) await audit.WriteAsync("community.forget", new AuditTarget("community", row.Name), "Nur aus der Liste „Von hier geteilt“", ct);
        return rows.Count;
    }

    /// <summary>Gleicht ab, was aus den eigenen Einträgen geworden ist: angenommen, abgelehnt oder entfernt.</summary>
    private async Task MatchAsync(CommunitySourceEntity s, CancellationToken ct)
    {
        var rows = await db.CommunityShares.Where(x => x.State != CommunityShareEntity.Withdrawn).ToListAsync(ct);
        if (rows.Count == 0) return;
        var items = CommunityLists.Items(s.EntriesJson).ToDictionary(i => (i.AuthorId, i.Id));
        foreach (var row in rows)
        {
            if (items.TryGetValue((row.GitHubId, row.Entry), out var item))
            {
                row.Version = item.Version;
                if (item.Sent == row.Hash) { (row.State, row.Note) = (CommunityShareEntity.Published, null); continue; }
            }
            else if (row.State == CommunityShareEntity.Published) { (row.State, row.Note) = (CommunityShareEntity.Withdrawn, "Steht nicht mehr in der Community."); continue; }
            if (row.State != CommunityShareEntity.Sent || demo.Enabled) continue;
            try
            {
                var issue = await JsonAsync($"{Path(s.Repository)}/{row.Issue}", null, ct);
                if (!issue.GetProperty("labels").EnumerateArray().Any(l => l.GetProperty("name").GetString() == "abgelehnt")) continue;
                var comments = await JsonAsync($"{Path(s.Repository)}/{row.Issue}/comments?per_page=100", null, ct);
                var why = comments.EnumerateArray().LastOrDefault(c => c.GetProperty("user").GetProperty("login").GetString() == "github-actions[bot]");
                (row.State, row.Note) = (CommunityShareEntity.Refused, why.ValueKind == JsonValueKind.Object ? ShareEntry.Block(why.GetProperty("body").GetString(), 1000) : null);
            }
            catch (ShareGoneException) { (row.State, row.Note, row.Issue) = (CommunityShareEntity.Withdrawn, "Steht nicht mehr in der Community.", 0); }
            catch (ShareException e) { logger.LogInformation("Stand von Issue {Issue} nicht gelesen: {Message}", row.Issue, e.Message); return; }
        }
    }

    // ---------- Bewerten ----------

    /// <summary>Bewertet einen Eintrag oder einen Wunsch oder nimmt die Bewertung zurück. Je GitHub-Konto zählt sie einmal.</summary>
    /// <param name="system">Bei „Läuft bei mir“: das System, sonst leer.</param>
    /// <param name="text">Beim Melden: der Grund.</param>
    public async Task VoteAsync(int issue, string kind, bool on, string? system, string? text, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityVote, ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        var s = await db.CommunitySources.AsNoTracking().FirstAsync(x => x.Main, ct);
        var item = CommunityLists.Items(s.EntriesJson).Find(i => i.Issue == issue);
        var wish = item is null ? CommunityLists.Wishes(s.WishesJson).Find(w => w.Issue == issue) : null;
        if (issue <= 0 || item is null && (wish is null || kind != CommunityVoteEntity.Up)) throw new ShareException(NoEntry);
        var account = await AccountAsync(ct);
        var row = await db.CommunityVotes.FirstOrDefaultAsync(v => v.Issue == issue && v.GitHubId == account.GitHubId && v.Kind == kind, ct);
        if (on == row is not null) return;
        var at = $"{Path(s.Repository)}/{issue}";
        if (row is not null)
        {
            await accounts.CallAsync(account, HttpMethod.Delete, kind == CommunityVoteEntity.Up ? $"{at}/reactions/{row.Remote}" : $"{Path(s.Repository)}/comments/{row.Remote}", null, ct);
            db.CommunityVotes.Remove(row);
        }
        else
        {
            JsonElement made;
            if (kind == CommunityVoteEntity.Up) made = await accounts.CallAsync(account, HttpMethod.Post, $"{at}/reactions", new { content = "+1" }, ct);
            else if (kind == CommunityVoteEntity.Works)
            {
                if (item!.AuthorId == account.GitHubId) throw new ShareException("Eigene Einträge kannst du nicht bewerten.");
                (system, var version) = (Marked(system, 60), AppInfo.Version.Split('+')[0]);
                made = await accounts.CallAsync(account, HttpMethod.Post, $"{at}/comments", new { body = $"<!-- bastion:works {JsonSerializer.Serialize(new { system, bastion = version })} -->\nLäuft bei mir{(system.Length > 0 ? $": {system}" : "")}, Bastion {version}." }, ct);
            }
            else if (kind == CommunityVoteEntity.Report)
            {
                text = ShareEntry.Block(text, 500);
                if (text.Length < 5) throw new ShareException("Schreib kurz dazu, was damit nicht stimmt.");
                await CheckTextAsync(text, true, ct);
                made = await accounts.CallAsync(account, HttpMethod.Post, $"{at}/comments", new { body = $"<!-- bastion:report {{}} -->\nGemeldet: {text.Replace("<!--", "", StringComparison.Ordinal)}" }, ct);
            }
            else throw new ShareException("Diese Bewertung gibt es nicht.");
            db.CommunityVotes.Add(new() { Id = Guid.CreateVersion7(), Issue = issue, GitHubId = account.GitHubId, Kind = kind, Remote = made.GetProperty("id").GetInt64(), AtUtc = time.GetUtcNow(), By = By });
        }
        await db.SaveChangesAsync(CancellationToken.None);
        await audit.WriteAsync("community.vote", new AuditTarget("community", item?.Name ?? wish!.Title), $"{(on ? "" : "zurückgenommen: ")}{kind switch { CommunityVoteEntity.Up => "Daumen hoch", CommunityVoteEntity.Works => "Läuft bei mir", _ => "gemeldet" }}, Konto {account.Login}", ct);
    }

    private static string Marked(string? text, int max) => new([.. ShareEntry.Line(text, max).Where(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')' or '/')]);

    // ---------- Wunsch oder Fehler ----------

    /// <summary>Was an diesem Text auffällt, bevor er öffentlich wird.</summary>
    public async Task<List<ShareHint>> CheckWishAsync(string text, CancellationToken ct) => ShareCheck.Text(text, [.. (await PortableNames.LoadAsync(db, ct)).Private()]);

    private async Task CheckTextAsync(string text, bool fine, CancellationToken ct)
    {
        var hints = await CheckWishAsync(text, ct);
        if (hints.Any(h => h.Block)) throw new ShareException("Darin steht ein Kennwort oder Schlüssel. Entferne es zuerst.");
        if (hints.Count > 0 && !fine) throw new ShareException("Bestätige zuerst, dass die gefundenen Stellen öffentlich werden dürfen.");
    }

    /// <summary>Meldet einen Wunsch oder Fehler. Er steht danach öffentlich auf GitHub.</summary>
    /// <returns>Nummer und Adresse auf GitHub.</returns>
    public async Task<(int Issue, string Link)> WishAsync(string kind, string? title, string? text, string? system, bool fine, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityWish, ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        (title, text, system) = (ShareEntry.Line(title, 120), ShareEntry.Block(text, 4000).Replace("<!--", "", StringComparison.Ordinal), Marked(system, 60));
        if (kind is not (CommunityWish.Wish or CommunityWish.Bug)) kind = CommunityWish.Wish;
        if (title.Length < 5) throw new ShareException("Gib einen Titel mit mindestens 5 Zeichen an.");
        if (text.Length < 10) throw new ShareException("Beschreib es mit mindestens einem Satz.");
        await CheckTextAsync($"{title}\n{text}", fine, ct);
        var account = await AccountAsync(ct);
        var since = time.GetUtcNow().AddDays(-1);
        if (await db.CommunityVotes.CountAsync(v => v.GitHubId == account.GitHubId && v.Kind == CommunityVoteEntity.Wish && v.AtUtc > since, ct) >= MaxDaily) throw new ShareException($"Mehr als {MaxDaily} am Tag gehen nicht. Versuche es morgen noch einmal.");
        var version = AppInfo.Version.Split('+')[0];
        var made = await accounts.CallAsync(account, HttpMethod.Post, Path(Repository), new
        {
            title = $"[{(kind == CommunityWish.Bug ? "Fehler" : "Wunsch")}] {title}",
            body = $"<!-- bastion:wish {JsonSerializer.Serialize(new { kind, bastion = version, system })} -->\n{text}\n\n---\nBastion {version}{(system.Length > 0 ? $", {system}" : "")}",
        }, ct);
        var issue = made.GetProperty("number").GetInt32();
        db.CommunityVotes.Add(new() { Id = Guid.CreateVersion7(), Issue = issue, GitHubId = account.GitHubId, Kind = CommunityVoteEntity.Wish, Remote = made.GetProperty("id").GetInt64(), AtUtc = time.GetUtcNow(), By = By });
        await db.SaveChangesAsync(CancellationToken.None);
        await audit.WriteAsync("community.wish", new AuditTarget("community", title), $"{(kind == CommunityWish.Bug ? "Fehler" : "Wunsch")}, Konto {account.Login}", ct);
        return (issue, $"https://github.com/{Repository}/issues/{issue}");
    }

    // ---------- Datei ----------

    /// <summary>Als Datei, zum Weitergeben oder für eine eigene Sammlung.</summary>
    public async Task<(string Name, string Text)> ExportAsync(string kind, string local, ShareForm form, CancellationToken ct)
    {
        await NeedAsync(Permissions.CommunityShare, ct);
        var entry = (await BuildAsync(kind, local, form, ct)).Entry;
        await audit.WriteAsync("community.export", new AuditTarget("community", entry.Name), ShareKinds.Find(kind)!.One, ct);
        var name = new string([.. entry.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]).Trim('-', '.');
        return ($"{(name.Length > 0 ? name : kind)}.bastion.json", entry.Write(pretty: true));
    }
}
