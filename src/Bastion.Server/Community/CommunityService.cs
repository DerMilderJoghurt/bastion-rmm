using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Sharing;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Community;

/// <summary>Was beim Übernehmen herauskam.</summary>
public sealed record ImportResult(Guid Id, string Kind, [property: AsIs] string Local, [property: AsIs] string Name, IReadOnlyList<string> Notes);

/// <summary>
/// Community und eigene Sammlungen (ab 0.111.0): nachsehen, ansehen, übernehmen, neue Fassungen, zurück zur vorigen. Von selbst wird nie etwas übernommen.
/// </summary>
public sealed partial class CommunityService(BastionDbContext db, ShareStore store, GitHubAccounts accounts, UserAccess userAccess, IHttpClientFactory http, IDataProtectionProvider dataProtection, IOptions<BastionOptions> options,
    AuditLog audit, DemoMode demo, TimeProvider time, ILogger<CommunityService> logger)
{
    public const int MaxSources = 20, MaxFiles = 300;
    public const string Unreachable = "GitHub ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal.";
    private const string NoSource = "Diese Sammlung gibt es nicht mehr.", NoEntry = "Diesen Eintrag gibt es dort nicht mehr. Hol die Liste neu.", NoImport = "Diesen Eintrag gibt es hier nicht mehr.";
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Busy = new();
    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.Community.Source.v1");

    private string Api => options.Value.AgentSourceApi.TrimEnd('/');
    private string Raw => options.Value.ScriptSourceRaw.TrimEnd('/');
    public string Repository => options.Value.Community;
    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
    private string By => Clip(userAccess.UserName, 64);

    public static async Task EnsureAsync(BastionDbContext db, string repository, DateTimeOffset now, CancellationToken ct = default)
    {
        if (await db.CommunitySources.FirstOrDefaultAsync(s => s.Main, ct) is { } known)
        {
            if (known.Repository == repository) return;
            (known.Repository, known.Commit, known.EntriesJson, known.WishesJson, known.CheckedUtc) = (repository, "", "[]", "[]", null);
        }
        else db.CommunitySources.Add(new() { Id = Guid.CreateVersion7(), Main = true, Name = "Community", Repository = repository, CreatedUtc = now, CreatedBy = "Bastion" });
        await db.SaveChangesAsync(ct);
    }

    // ---------- Sammlungen ----------

    /// <param name="token">Neuer Lese-Token, leer = den vorhandenen behalten.</param>
    public async Task<CommunitySourceEntity> SaveSourceAsync(Guid? id, string? name, string? address, string? branch, string? token, bool removeToken, CancellationToken ct)
    {
        var row = id is null ? null : await db.CommunitySources.FirstOrDefaultAsync(s => s.Id == id && !s.Main, ct) ?? throw new ShareException(NoSource);
        if (SourceAddress.Parse(address) is not { Kind: ScriptSourceEntity.Repo } at) throw new ShareException("Das ist kein Repository auf GitHub. Es geht zum Beispiel „firma/bastion-sammlung“ oder die Adresse aus dem Browser.");
        branch = (branch ?? "").Trim();
        if (branch.Length > 200 || branch.Any(c => char.IsControl(c) || c is ' ' or '?' or '#' or '\\' or '~' or '^' or ':') || branch.Contains("..", StringComparison.Ordinal)) throw new ShareException("Der Name des Branches ist ungültig.");
        if (branch.Length > 0) at = at with { Branch = branch };
        token = token?.Trim();
        if (!string.IsNullOrEmpty(token) && !ExtensionSource.IsToken(token)) throw new ShareException("Das sieht nicht nach einem Token von GitHub aus. Er beginnt meist mit „github_pat_“ oder „ghp_“.");
        if (await db.CommunitySources.AnyAsync(s => s.Id != id && s.Repository.ToLower() == at.Repository.ToLower() && s.Branch == at.Branch && s.Path == at.Path, ct)) throw new ShareException("Diese Sammlung gibt es schon.");
        if (row is null && await db.CommunitySources.CountAsync(ct) > MaxSources) throw new ShareException($"Mehr als {MaxSources} Sammlungen gehen nicht. Entferne zuerst eine.");
        var fresh = row is null;
        if (row is null) db.CommunitySources.Add(row = new() { Id = Guid.CreateVersion7(), CreatedUtc = time.GetUtcNow(), CreatedBy = By });
        // Ein Token gehört zu seinem Repository, deshalb geht er bei einer anderen Adresse nicht mit.
        var same = row.Repository.Equals(at.Repository, StringComparison.OrdinalIgnoreCase);
        if (!same || row.Branch != at.Branch || row.Path != at.Path) (row.EntriesJson, row.Commit, row.CheckedUtc) = ("[]", "", null);
        row.Token = !string.IsNullOrEmpty(token) ? _protector.Protect(token) : removeToken || !same ? null : row.Token;
        (row.Name, row.Repository, row.Branch, row.Path) = (ShareEntry.Line(name, 100) is { Length: > 0 } n ? n : Clip(at.Repository.Split('/')[1], 100), at.Repository, at.Branch, at.Path);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("community.source", new AuditTarget("community", row.Name), $"{(fresh ? "hinzugefügt" : "geändert")}: {row.Repository}", ct);
        return row;
    }

    /// <summary>Schon Übernommenes bleibt.</summary>
    public async Task RemoveSourceAsync(Guid id, CancellationToken ct)
    {
        if (await db.CommunitySources.FirstOrDefaultAsync(s => s.Id == id && !s.Main, ct) is not { } row) throw new ShareException(NoSource);
        db.CommunitySources.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("community.source", new AuditTarget("community", row.Name), $"entfernt: {row.Repository}", ct);
    }

    // ---------- Liste holen ----------

    /// <exception cref="ShareException">Mit einem Text für die Oberfläche.</exception>
    public async Task RefreshAsync(Guid id, CancellationToken ct)
    {
        var gate = Busy.GetOrAdd(id, _ => new(1, 1));
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(20), ct)) throw new ShareException("Bastion holt die Liste gerade schon.");
        try
        {
            var s = await db.CommunitySources.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new ShareException(NoSource);
            string? error = null;
            if (!demo.Enabled)
                try { await LoadAsync(s, ct); }
                catch (ShareException e) { error = e.Message; }
                catch (Exception e) when (e is HttpRequestException or JsonException or IOException or InvalidOperationException or KeyNotFoundException || e is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    logger.LogWarning(e, "Liste der Sammlung {Source} nicht gelesen", s.Name);
                    error = Unreachable;
                }
            (s.CheckedUtc, s.Error) = (time.GetUtcNow(), error);
            if (s.Main && error is null) await MatchAsync(s, ct);
            await db.SaveChangesAsync(ct);
            if (error is not null) throw new ShareException(error);
        }
        finally { gate.Release(); }
    }

    private async Task LoadAsync(CommunitySourceEntity s, CancellationToken ct)
    {
        var token = TokenOf(s);
        // HEAD ist der Hauptzweig. Eine Anfrage je Liste, denn ohne Token zählt GitHub mit.
        var branch = s.Branch.Length == 0 ? "HEAD" : s.Branch;
        var sha = (await JsonAsync($"/repos/{s.Repository}/commits/{Uri.EscapeDataString(branch)}", token, ct)).GetProperty("sha").GetString()!;
        if (sha.Length is < 40 or > 64 || !sha.All(char.IsAsciiHexDigit)) throw new JsonException();
        if (sha == s.Commit && (!s.Main || await db.Settings.AnyAsync(x => x.Key == CommunityCategories.Key, ct))) return;
        if (s.Main)
        {
            var entries = CommunityLists.Items(await TextAsync(s, sha, "index.json", token, ct) ?? "[]");
            var wishes = CommunityLists.Wishes(await TextAsync(s, sha, "wishes.json", token, ct) ?? "[]");
            var notice = await db.Settings.FirstOrDefaultAsync(x => x.Key == CommunityNotice.Key, ct);
            if (notice is null) db.Settings.Add(notice = new() { Key = CommunityNotice.Key });
            notice.Value = JsonSerializer.Serialize(CommunityNotice.Read(await TextAsync(s, sha, "notice.json", token, ct)), JsonSerializerOptions.Web);
            var sorts = await db.Settings.FirstOrDefaultAsync(x => x.Key == CommunityCategories.Key, ct);
            if (sorts is null) db.Settings.Add(sorts = new() { Key = CommunityCategories.Key });
            sorts.Value = CommunityCategories.Read(await TextAsync(s, sha, "categories.json", token, ct)).Write();
            (s.EntriesJson, s.WishesJson, s.Commit) = (CommunityLists.Write(entries), CommunityLists.Write(wishes), sha);
            return;
        }
        // In einer eigenen Sammlung liegen die Dateien, wie Bastion sie exportiert, in beliebigen Ordnern.
        var tree = await JsonAsync($"/repos/{s.Repository}/git/trees/{sha}?recursive=1", token, ct);
        var known = CommunityLists.Items(s.EntriesJson).ToDictionary(i => i.Key);
        List<(string Path, string Blob)> files = [];
        foreach (var e in tree.GetProperty("tree").EnumerateArray())
        {
            var path = e.GetProperty("path").GetString()!;
            if (e.GetProperty("type").GetString() != "blob" || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !CommunityLists.IsKey(path) || s.Path.Length > 0 && !path.StartsWith(s.Path + "/", StringComparison.Ordinal)) continue;
            if (e.TryGetProperty("size", out var size) && size.GetInt64() <= ShareEntry.MaxBytes && files.Count < MaxFiles) files.Add((path, e.GetProperty("sha").GetString()!));
        }
        ConcurrentBag<CommunityItem> list = [];
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = ct }, async (f, stop) =>
        {
            // Unverändert seit dem letzten Mal.
            if (known.TryGetValue(f.Path, out var old) && old.Sent == f.Blob) { list.Add(old); return; }
            if (await TextAsync(s, sha, f.Path, token, stop) is not { } text) return;
            try
            {
                var e = ShareEntry.Parse(text);
                list.Add(new(f.Path, e.Id, e.Kind, e.Name, e.Description, e.Vendor, e.Systems, e.Tags, "", 0, e.Version, ShareEntry.HashOf(text), e.Bastion, e.News, 0, null, time.GetUtcNow(), 0, [], [], [.. e.Parts.Select(p => p.Kind)], Sent: f.Blob, Category: e.Category ?? ""));
            }
            catch (ShareException) { }
        });
        if (files.Count > 0 && list.IsEmpty) throw new ShareException("In diesem Repository liegt keine Datei, die Bastion geteilt hat.");
        (s.EntriesJson, s.Commit) = (CommunityLists.Write(list.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)), sha);
    }

    private string? TokenOf(CommunitySourceEntity s)
    {
        if (s.Token is null) return null;
        try { return _protector.Unprotect(s.Token); }
        catch (CryptographicException) { throw new ShareException("Der gespeicherte Token ist nicht mehr lesbar. Bitte neu eintragen."); }
    }

    /// <summary>Datei aus einem festen Stand. Ohne Token über die Adresse für Rohdateien, die zählt nicht zu den Abfragen je Stunde.</summary>
    /// <returns>null = gibt es nicht.</returns>
    private async Task<string?> TextAsync(CommunitySourceEntity s, string commit, string path, string? token, CancellationToken ct)
    {
        var place = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        using var response = await SendAsync(token is null ? $"{Raw}/{s.Repository}/{commit}/{place}" : $"{Api}/repos/{s.Repository}/contents/{place}?ref={commit}", token, "application/vnd.github.raw+json", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        Judge(response, token);
        return Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct));
    }

    private async Task<JsonElement> JsonAsync(string path, string? token, CancellationToken ct)
    {
        using var response = await SendAsync(Api + path, token, "application/vnd.github+json", ct);
        Judge(response, token);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return doc.RootElement.Clone();
    }

    private async Task<HttpResponseMessage> SendAsync(string url, string? token, string accept, CancellationToken ct)
    {
        using var client = http.CreateClient(GitHubAccounts.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, ct);
    }

    private static void Judge(HttpResponseMessage response, string? token)
    {
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.Gone) throw new ShareGoneException("Diesen Eintrag gibt es auf GitHub nicht mehr.");
        throw new ShareException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "GitHub lehnt den Token ab. Er ist falsch, abgelaufen oder zurückgezogen.",
            HttpStatusCode.TooManyRequests => "GitHub nimmt gerade keine weiteren Abfragen an. Spätestens in einer Stunde geht es weiter.",
            HttpStatusCode.Forbidden when response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.Contains("0") => "GitHub nimmt gerade keine weiteren Abfragen an. Spätestens in einer Stunde geht es weiter.",
            HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict => token is null ? "Das Repository wurde auf GitHub nicht gefunden. Ist es privat, braucht Bastion einen Lese-Token." : "Das Repository wurde auf GitHub nicht gefunden, oder der Token darf es nicht lesen.",
            _ => Unreachable,
        });
    }

    // ---------- Ansehen ----------

    /// <summary>Holt einen Eintrag und prüft, dass er genau der aus dem Verzeichnis ist.</summary>
    /// <param name="version">null = die neueste.</param>
    public async Task<(ShareEntry Entry, CommunityItem Item, CommunitySourceEntity Source, string Hash)> OpenAsync(Guid source, string? key, int? version, CancellationToken ct)
    {
        var s = await db.CommunitySources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == source, ct) ?? throw new ShareException(NoSource);
        var item = CommunityLists.Items(s.EntriesJson).Find(i => i.Key == key) ?? throw new ShareException(NoEntry);
        if (demo.Enabled) return DemoCommunity.File(item.Id) is { } sample ? (sample, item, s, item.Hash) : throw new ShareException(DemoMode.Refused);
        var wanted = version is { } n && n != item.Version ? item.Versions.FirstOrDefault(v => v.Number == n) ?? throw new ShareException("Diese Fassung gibt es dort nicht mehr.") : null;
        var path = !s.Main ? item.Key : wanted is null ? $"entries/{item.Key}.json" : $"versions/{item.Key}/{wanted.Number}.json";
        string? text;
        try { text = await TextAsync(s, s.Commit, path, TokenOf(s), ct); }
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested) { throw new ShareException(Unreachable); }
        if (text is null) throw new ShareException(NoEntry);
        var hash = ShareEntry.HashOf(text);
        if (hash != (wanted?.Hash ?? item.Hash)) throw new ShareException("Der Inhalt passt nicht zum Verzeichnis. Hol die Liste neu und versuche es noch einmal.");
        var entry = ShareEntry.Parse(text);
        if (entry.Id != item.Id || entry.Kind != item.Kind) throw new ShareException("Der Inhalt passt nicht zum Verzeichnis. Hol die Liste neu und versuche es noch einmal.");
        // Kategorie und eigene Systeme stehen nur im Verzeichnis, dort lassen sie sich umbenennen.
        return (entry with { Version = wanted?.Number ?? item.Version, Systems = item.Systems, Category = item.Category.Length > 0 ? item.Category : entry.Category }, item, s, hash);
    }

    // ---------- Übernehmen ----------

    private static string NameKind(string kind, System.Text.Json.Nodes.JsonObject content) => kind == ShareKinds.Workflow ? content["block"]?.ToString() == "true" ? "block" : "workflow" : kind == ShareKinds.Assignment ? "rule" : kind;

    /// <summary>Rechte: Wer etwas übernimmt, braucht dasselbe Recht wie zum Anlegen von Hand.</summary>
    private async Task AllowAsync(IEnumerable<string> kinds, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.CommunityImport)) throw new ShareException("Dafür fehlt dir das Recht „Aus der Community übernehmen“.");
        if (kinds.Distinct().Select(ShareKinds.Find).FirstOrDefault(k => k is { Edit.Length: > 0 } && !access.HasGlobal(k.Edit)) is { } missing) throw new ShareException($"Um „{missing.Many}“ zu übernehmen, brauchst du das Recht, sie hier anzulegen.");
    }

    /// <summary>Übernimmt einen Eintrag samt seinen Teilen. Neues ist aus und ohne Ziel. War er schon einmal da, wird daraus die neue Fassung.</summary>
    /// <param name="overwrite">Auch, was hier angepasst wurde.</param>
    public async Task<ImportResult> ImportAsync(ShareEntry e, Guid? source, string key, string hash, bool overwrite, CancellationToken ct)
    {
        await AllowAsync(e.Parts.Select(p => p.Kind).Append(e.Kind), ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        var main = await FindAsync(e.Kind, source, key, ct);
        // Gelöschtes darf neu kommen.
        if (main is not null && e.Kind != ShareKinds.Bundle && await store.NameAsync(main.Kind, main.Local, ct) is null) { db.CommunityImports.Remove(main); await db.SaveChangesAsync(ct); main = null; }
        if (main is not null && !overwrite && await AdaptedAsync(main, ct)) throw new ShareException("Du hast diesen Eintrag angepasst. Zum Übernehmen musst du bestätigen, dass deine Änderungen ersetzt werden.");
        var (now, names, fresh) = (time.GetUtcNow(), await PortableNames.LoadAsync(db, ct), main is null);
        var origin = source is { } from ? await db.CommunitySources.Where(s => s.Id == from).Select(s => s.Name).FirstOrDefaultAsync(ct) ?? "" : "Datei";
        List<string> notes = [];
        var id = main?.Id ?? Guid.CreateVersion7();
        try
        {
            foreach (var part in e.Parts)
            {
                try { await PartAsync(part); }
                catch (ShareException x) { db.ChangeTracker.Clear(); notes.Add($"{ShareKinds.Find(part.Kind)!.One} „{part.Name}“ fehlt: {x.Message}"); }
            }
            if (!fresh) main = await db.CommunityImports.FirstAsync(x => x.Id == id, ct);
            main ??= new() { Id = id, Kind = e.Kind, SourceId = source, Entry = key };
            if (e.Kind == ShareKinds.Bundle)
            {
                if (fresh && !await db.CommunityImports.AnyAsync(x => x.ParentId == id, ct) && notes.Count > 0) throw new ShareException(notes[0]);
                main.Name = e.Name;
            }
            else
            {
                // Manches gibt es nur einmal, zum Beispiel die Kategorien im Netzwerkscan. Dann ist der Stand davor deiner.
                var before = fresh ? await SingleAsync(e.Kind, e.Content, ct) : await store.RawAsync(main.Kind, main.Local, ct);
                if (e.Kind == ShareKinds.Script && e.Category is not null) e.Content["category"] = e.Category;
                (main.Local, main.Name) = await store.InAsync(e.Kind, fresh ? null : main.Local, e.Name, e.Description, e.Content, origin, names, notes, ct);
                if (before is not null) main.BeforeJson = before.ToJsonString();
                main.Mark = ShareStore.MarkOf(await store.RawAsync(e.Kind, main.Local, ct));
            }
            if (!fresh || main.BeforeJson is not null) (main.BeforeEntryJson, main.BeforeVersion) = (fresh ? null : main.EntryJson, main.Version);
            (main.Version, main.Hash, main.EntryJson, main.ImportedUtc, main.ImportedBy) = (e.Version, hash, e.Write(), now, By);
            if (fresh) db.CommunityImports.Add(main);
            await db.SaveChangesAsync(ct);
        }
        catch { db.ChangeTracker.Clear(); throw; }
        await audit.WriteAsync(fresh ? "community.import" : "community.update", new AuditTarget("community", main.Name), $"{ShareKinds.Find(e.Kind)!.One}{(e.Version > 0 ? $", Version {e.Version}" : "")}, aus: {origin}", ct);
        return new(main.Id, e.Kind, main.Local, main.Name, [.. notes.Distinct()]);

        async Task PartAsync(SharePart part)
        {
            var (entry, mark) = (part.Id.ToString(), ShareEntry.HashOf(part.Content.ToJsonString()));
            var known = await db.CommunityImports.FirstOrDefaultAsync(x => x.Kind == part.Kind && x.Entry == entry, ct);
            if (known is not null && await store.NameAsync(known.Kind, known.Local, ct) is null) { db.CommunityImports.Remove(known); await db.SaveChangesAsync(ct); known = null; }
            if (known is not null)
            {
                names.Alias(NameKind(part.Kind, part.Content), part.Name, known.Local);
                if (known.ParentId != id || known.Hash == mark) return;
                if (!overwrite && await AdaptedAsync(known, ct)) { notes.Add($"{ShareKinds.Find(part.Kind)!.One} „{known.Name}“ hast du angepasst. Das bleibt so."); return; }
                known.BeforeJson = (await store.RawAsync(known.Kind, known.Local, ct))?.ToJsonString();
            }
            var (local, name) = await store.InAsync(part.Kind, known?.Local, part.Name, part.Description, part.Content, origin, names, notes, ct);
            names.Alias(NameKind(part.Kind, part.Content), part.Name, local);
            if (known is null) db.CommunityImports.Add(known = new() { Id = Guid.CreateVersion7(), ParentId = id, Kind = part.Kind, SourceId = source, Entry = entry });
            (known.Local, known.Name, known.Hash, known.Mark, known.ImportedUtc, known.ImportedBy) = (local, name, mark, ShareStore.MarkOf(await store.RawAsync(part.Kind, local, ct)), now, By);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Der Stand vor dem ersten Übernehmen, wenn es davon hier nur einen gibt.</summary>
    private Task<System.Text.Json.Nodes.JsonObject?> SingleAsync(string kind, System.Text.Json.Nodes.JsonObject content, CancellationToken ct) => kind switch
    {
        ShareKinds.Network => store.RawAsync(kind, "network", ct),
        ShareKinds.Language => store.RawAsync(kind, content["language"]?.ToString() ?? "", ct),
        ShareKinds.View when content["area"]?.ToString() == "columns" => store.RawAsync(kind, $"{userAccess.UserId}|columns||columns", ct),
        _ => Task.FromResult<System.Text.Json.Nodes.JsonObject?>(null),
    };

    /// <summary>Filtervorlagen gehören zu einem Benutzer, alles andere zu diesem Bastion.</summary>
    private async Task<CommunityImportEntity?> FindAsync(string kind, Guid? source, string key, CancellationToken ct)
        => (await db.CommunityImports.Where(x => x.Kind == kind && x.SourceId == source && x.Entry == key && x.ParentId == null).ToListAsync(ct)).Find(x => kind != ShareKinds.View || x.Local.StartsWith($"{userAccess.UserId}|", StringComparison.Ordinal));

    /// <summary>Ob jemand den übernommenen Eintrag seitdem geändert hat.</summary>
    public async Task<bool> AdaptedAsync(CommunityImportEntity i, CancellationToken ct) => i.Kind != ShareKinds.Bundle && ShareStore.MarkOf(await store.RawAsync(i.Kind, i.Local, ct)) != i.Mark;

    /// <summary>Zurück zum Stand vor der letzten neuen Fassung. Noch einmal führt wieder nach vorn.</summary>
    public async Task<ImportResult> BackAsync(Guid id, CancellationToken ct)
    {
        var main = await db.CommunityImports.FirstOrDefaultAsync(x => x.Id == id && x.ParentId == null, ct) ?? throw new ShareException(NoImport);
        if (main.Kind == ShareKinds.View && !main.Local.StartsWith($"{userAccess.UserId}|", StringComparison.Ordinal)) throw new ShareException(NoImport);
        var parts = await db.CommunityImports.Where(x => x.ParentId == id && x.BeforeJson != null && x.ImportedUtc == main.ImportedUtc).ToListAsync(ct);
        await AllowAsync(parts.Select(p => p.Kind).Append(main.Kind), ct);
        if (demo.Enabled) throw new ShareException(DemoMode.Refused);
        if (main.BeforeJson is null && parts.Count == 0) throw new ShareException("Es gibt keine vorige Fassung.");
        var (now, notes) = (time.GetUtcNow(), new List<string>());
        try
        {
            foreach (var row in parts.Append(main).Where(r => r.BeforeJson is not null))
            {
                if (await store.RawAsync(row.Kind, row.Local, ct) is not { } current) { if (row == main) throw new ShareException(NoImport); continue; }
                await store.BackAsync(row.Kind, row.Local, System.Text.Json.Nodes.JsonNode.Parse(row.BeforeJson!)!.AsObject(), notes, ct);
                (row.BeforeJson, row.Mark) = (current.ToJsonString(), ShareStore.MarkOf(await store.RawAsync(row.Kind, row.Local, ct)));
            }
            var (entry, version) = (main.EntryJson, main.Version);
            (main.EntryJson, main.Version, main.BeforeEntryJson, main.BeforeVersion) = (main.BeforeEntryJson ?? "{}", main.BeforeVersion, entry, version);
            main.Hash = "";
            foreach (var row in parts.Append(main)) (row.ImportedUtc, row.ImportedBy) = (now, By);
            await db.SaveChangesAsync(ct);
        }
        catch { db.ChangeTracker.Clear(); throw; }
        await audit.WriteAsync("community.back", new AuditTarget("community", main.Name), $"{ShareKinds.Find(main.Kind)!.One}{(main.Version > 0 ? $", wieder Version {main.Version}" : ", wieder der Stand davor")}", ct);
        return new(main.Id, main.Kind, main.Local, main.Name, notes);
    }

    /// <summary>Nur die Verbindung zur Community lösen. Der Eintrag selbst bleibt hier.</summary>
    public async Task ForgetAsync(Guid id, CancellationToken ct)
    {
        if (await db.CommunityImports.FirstOrDefaultAsync(x => x.Id == id && x.ParentId == null, ct) is not { } main) throw new ShareException(NoImport);
        await AllowAsync([main.Kind], ct);
        await db.CommunityImports.Where(x => x.Id == id || x.ParentId == id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("community.forget", new AuditTarget("community", main.Name), ct: ct);
    }

    public static void Register(IServiceCollection services)
    {
        GitHubAccounts.Register(services);
        services.AddSingleton<CommunitySettings>();
        services.AddScoped<ShareStore>();
        services.AddScoped<CommunityService>();
        services.AddHostedService<CommunityWatch>();
    }
}

/// <summary>Holt die Listen in dem Abstand aus den Einstellungen. Übernommen wird dabei nichts.</summary>
public sealed class CommunityWatch(IServiceScopeFactory scopes, CommunitySettings settings, TimeProvider time, ILogger<CommunityWatch> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(3), time, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
            do await RunAsync(stoppingToken); while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    internal async Task RunAsync(CancellationToken ct)
    {
        if (settings.Minutes == 0) return;
        try
        {
            List<Guid> due;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var all = await scope.ServiceProvider.GetRequiredService<BastionDbContext>().CommunitySources.Select(s => new { s.Id, s.CheckedUtc, Free = s.Token == null }).ToListAsync(ct);
                var limit = time.GetUtcNow() - CommunitySettings.Pace(settings.Minutes, all.Count(s => s.Free));
                due = [.. all.Where(s => s.CheckedUtc is null || s.CheckedUtc <= limit).Select(s => s.Id)];
            }
            foreach (var id in due)
            {
                await using var scope = scopes.CreateAsyncScope();
                try { await scope.ServiceProvider.GetRequiredService<CommunityService>().RefreshAsync(id, ct); }
                catch (ShareException e) { logger.LogInformation("Community: {Message}", e.Message); }
            }
            await using (var scope = scopes.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<CommunityService>().WatchTalksAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { logger.LogWarning(e, "Community nicht abgefragt"); }
    }
}
