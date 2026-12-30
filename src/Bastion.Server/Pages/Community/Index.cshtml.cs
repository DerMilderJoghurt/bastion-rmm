using System.Text;
using System.Text.Json;
using Bastion.Server.Community;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Jobs.IndexModel.Raw;

namespace Bastion.Server.Pages.Community;

/// <summary>
/// Community (ab 0.111.0): suchen und übernehmen, was andere geteilt haben, eigenes teilen, Wünsche melden. Gezeichnet wird alles in community.js.
/// Hinaus geht etwas nur über diese Seite, nie über API oder MCP.
/// </summary>
[RequirePermission(Permissions.CommunityView, global: true)]
public sealed class IndexModel(BastionDbContext db, CommunityService community, GitHubAccounts accounts, CommunitySettings settings, ShareStore store, UserAccess userAccess) : PageModel
{
    public static readonly IReadOnlyList<(string Key, string Label, string Icon)> Tabs =
    [
        ("find", "Entdecken", "M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM20 20l-3.500-3.500"),
        ("mine", "Übernommen", "M12 4v11M7 11l5 5 5-5M5 20h14"),
        ("shared", "Von hier geteilt", "M12 15V4M8 8l4-4 4 4M5 12v8h14v-8"),
        ("wishes", "Wünsche und Fehler", "M12 3a6 6 0 0 0-4 10.500V17h8v-3.500A6 6 0 0 0 12 3zM9 20h6"),
    ];
    public string Tab { get; private set; } = "find";
    public string Repository => community.Repository;

    public void OnGet(string? tab) { if (Tabs.Any(t => t.Key == tab)) Tab = tab!; }

    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    private static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();
    private static Raw Say(string? text) => new(text ?? "");
    private static List<Guid> Ids(string? list) => [.. (list ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var id) ? id : default).Where(x => x != default).Distinct()];
    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(right);
    private static JsonResult Denied(string right) => new(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };
    private static async Task<IActionResult> TryAsync(Func<Task<IActionResult>> run)
    {
        try { return await run(); }
        catch (ShareException e) { return Answer(false, e.Message); }
    }

    /// <summary>Filtervorlagen gehören zu einem Benutzer.</summary>
    private bool Mine(CommunityImportEntity i) => i.Kind != ShareKinds.View || i.Local.StartsWith($"{userAccess.UserId}|", StringComparison.Ordinal);
    private static string PlaceOf(string kind, string local) => ShareKinds.Find(kind) is { Place.Length: > 0 } k ? string.Format(System.Globalization.CultureInfo.InvariantCulture, k.Place, Uri.EscapeDataString(local)) : "";

    /// <summary>Tags und eigene Systeme, die es in der Community schon gibt, das Häufigste zuerst.</summary>
    private async Task<object> KnownAsync(CancellationToken ct)
    {
        var entries = CommunityLists.Items(await db.CommunitySources.AsNoTracking().Where(s => s.Main).Select(s => s.EntriesJson).FirstOrDefaultAsync(ct));
        static IEnumerable<Raw> Often(IEnumerable<string> all) => all.GroupBy(t => t, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Take(500).Select(g => Say(g.First()));
        return new { tags = Often(entries.SelectMany(e => e.Tags)), systems = Often(entries.SelectMany(e => e.Systems).Where(x => !ShareKinds.Systems.ContainsKey(x))) };
    }

    private static IEnumerable<object> Listed(CommunityCategories sorts) => sorts.All.Select(c => new { c.Key, label = Say(sorts.NameOf(c.Key)) });

    // ---------- Entdecken ----------

    /// <summary>Alles aus der Community und den eigenen Sammlungen.</summary>
    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var sources = await db.CommunitySources.AsNoTracking().OrderByDescending(s => s.Main).ThenBy(s => s.Name).ToListAsync(ct);
        var imports = (await db.CommunityImports.AsNoTracking().Where(i => i.ParentId == null && i.SourceId != null).Select(i => new CommunityImportEntity { Id = i.Id, Kind = i.Kind, Local = i.Local, SourceId = i.SourceId, Entry = i.Entry, Version = i.Version, Hash = i.Hash }).ToListAsync(ct)).Where(Mine)
            .GroupBy(i => (i.SourceId, i.Entry)).ToDictionary(g => g.Key, g => g.First());
        var votes = (await VotesAsync(ct)).ToLookup(v => v.Issue, v => v.Kind);
        var shares = await db.CommunityShares.AsNoTracking().Where(s => s.State != CommunityShareEntity.Withdrawn).Select(s => s.Issue).ToListAsync(ct);
        var access = await userAccess.GetAsync(ct);
        var notice = CommunityNotice.Read(await db.Settings.AsNoTracking().Where(s => s.Key == CommunityNotice.Key).Select(s => s.Value).FirstOrDefaultAsync(ct));
        var sorts = await community.CategoriesAsync(ct);
        return new JsonResult(new
        {
            ok = true, notice = notice.IsOpen(DateOnly.FromDateTime(DateTime.UtcNow)) ? new { text = Say(notice.Text), notice.At, notice.Until } : null, kinds = ShareKinds.All.Select(k => new { k.Key, k.One, k.Many, k.Icon, allowed = k.Edit.Length == 0 || access.HasGlobal(k.Edit), shares = k.View.Length == 0 || access.HasGlobal(k.View) }), systems = ShareKinds.Systems.Select(s => new { s.Key, label = s.Value }), categories = Listed(sorts),
            sources = sources.Select(s => new { s.Id, s.Main, s.Name, s.Repository, count = CommunityLists.Items(s.EntriesJson).Count, @checked = Ms(s.CheckedUtc), s.Error }),
            entries = sources.SelectMany(s => CommunityLists.Items(s.EntriesJson).Select(e =>
            {
                var own = imports.GetValueOrDefault((s.Id, e.Key));
                return new
                {
                    source = s.Id, from = s.Main ? "" : s.Name, key = Say(e.Key), e.Id, e.Kind, e.Name, description = Say(e.Description), vendor = Say(e.Vendor), systems = e.Systems.Select(Say), tags = e.Tags.Select(Say), category = sorts.Find(e.Category), author = Say(e.Author), e.Version, e.Bastion, e.Issue, created = Ms(e.Created), changed = Ms(e.Changed), e.Up,
                    works = e.Works.Sum(w => w.Count), parts = e.Parts.Count, e.Reports, e.Risky, e.Risks, e.Pinned, approved = Ms(e.CheckedUtc), imported = own?.Id, own?.Local, newer = own is not null && (e.Version > own.Version || e.Version == 0 && own.Hash != e.Hash), mine = e.Issue > 0 && shares.Contains(e.Issue), votes = votes[e.Issue],
                };
            })),
        });
    }

    private async Task<List<CommunityVoteEntity>> VotesAsync(CancellationToken ct)
    {
        var account = await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct);
        return account is null ? [] : await db.CommunityVotes.AsNoTracking().Where(v => v.GitHubId == account.GitHubId).ToListAsync(ct);
    }

    /// <summary>Die Liste jetzt holen. Ohne Angabe alle Quellen.</summary>
    public Task<IActionResult> OnPostRefreshAsync(Guid? source, CancellationToken ct) => TryAsync(async () =>
    {
        List<string> problems = [];
        foreach (var s in await db.CommunitySources.AsNoTracking().Where(s => source == null || s.Id == source).Select(s => new { s.Id, s.Name }).ToListAsync(ct))
            try { await community.RefreshAsync(s.Id, ct); }
            catch (ShareException e) { problems.Add($"{s.Name}: {Texts.Say(e.Message)}"); }
        return problems.Count > 0 ? Answer(false, string.Join(" ", problems)) : Answer(true, "Die Liste ist aktuell.");
    });

    /// <summary>Ein Eintrag mit allem, was darin steht. Ist er schon übernommen, auch der Vergleich mit der Fassung hier.</summary>
    /// <param name="key">Kennung aus der Liste.</param>
    /// <param name="version">Frühere Fassung, leer = die neueste.</param>
    public Task<IActionResult> OnGetEntryAsync(Guid source, string? key, int? version, CancellationToken ct) => TryAsync(async () =>
    {
        var (e, item, s, _) = await community.OpenAsync(source, key, version, ct);
        var own = (await db.CommunityImports.AsNoTracking().Where(i => i.ParentId == null && i.SourceId == source && i.Entry == key).ToListAsync(ct)).Find(Mine);
        return new JsonResult(new
        {
            ok = true, entry = Shown(e), latest = item.Version, author = Say(item.Author), created = Ms(item.Created), changed = Ms(item.Changed), category = Say((await community.CategoriesAsync(ct)).NameOf(item.Category)), item.Up, works = item.Works, item.Reports, item.Pinned, approved = e.Version == item.Version ? Ms(item.CheckedUtc) : null, item.Issue, link = item.Issue > 0 ? $"https://github.com/{s.Repository}/issues/{item.Issue}" : null,
            versions = item.Versions.Select(v => new { v.Number, at = Ms(v.At), news = Say(v.News), v.Bastion }), imported = await OwnAsync(own, e, ct), votes = item.Issue > 0 ? (await VotesAsync(ct)).Where(v => v.Issue == item.Issue).Select(v => v.Kind) : [],
        });
    });

    private static object Shown(ShareEntry e) => new
    {
        e.Kind, e.Name, description = Say(e.Description), vendor = Say(e.Vendor), systems = e.Systems.Select(Say), tags = e.Tags.Select(Say), news = Say(e.News), e.Bastion, e.Version, text = Say(e.Readable()), parts = e.Parts.Select(p => new { p.Id, p.Kind, p.Name, description = Say(p.Description) }), hints = Hints(ShareCheck.Inspect(e, [])),
        newerBastion = e.Bastion.Length > 0 && UpdateSignature.CompareVersions(e.Bastion, AppInfo.Version.Split('+')[0]) > 0,
    };
    private static IEnumerable<object> Hints(IEnumerable<ShareHint> hints) => hints.Select(h => new { h.Block, part = Say(h.Part), place = Say(h.Place), h.Line, h.Text, value = Say(h.Value) });

    private async Task<object?> OwnAsync(CommunityImportEntity? own, ShareEntry e, CancellationToken ct)
    {
        if (own is null) return null;
        var before = own.EntryJson.Length > 2 ? ShareEntry.Parse(own.EntryJson) : null;
        var gone = own.Kind != ShareKinds.Bundle && await store.NameAsync(own.Kind, own.Local, ct) is null;
        return new
        {
            own.Id, own.Version, at = Ms(own.ImportedUtc), by = Say(own.ImportedBy), gone, adapted = !gone && await community.AdaptedAsync(own, ct), place = PlaceOf(own.Kind, own.Local), same = before is not null && before.Hash() == (e with { Systems = before.Systems, Category = before.Category }).Hash(),
            diff = before is null || before.Hash() == e.Hash() ? null : ScriptReview.Diff(before.Readable(), e.Readable()).Select(l => new { l.Kind, old = l.Old, @new = l.New, text = Say(l.Text) }),
        };
    }

    /// <summary>Übernimmt einen Eintrag. Neues ist danach aus und ohne Ziel, Skripte sind ungeprüft.</summary>
    /// <param name="overwrite">Auch überschreiben, was hier angepasst wurde.</param>
    public Task<IActionResult> OnPostImportAsync(Guid source, string? key, int? version, bool overwrite, CancellationToken ct) => TryAsync(async () =>
    {
        if (!await MayAsync(Permissions.CommunityImport, ct)) return Denied(Permissions.CommunityImport);
        var (e, item, _, hash) = await community.OpenAsync(source, key, version, ct);
        return Done(await community.ImportAsync(e, source, item.Key, hash, overwrite, ct));
    });

    private static JsonResult Done(ImportResult r) => Answer(true, r.Kind == ShareKinds.Bundle ? $"Paket „{r.Name}“ übernommen." : $"„{r.Name}“ übernommen.", new { r.Id, r.Kind, local = Say(r.Local), r.Name, notes = r.Notes, place = PlaceOf(r.Kind, r.Local) });

    /// <summary>Eine Datei ansehen oder übernehmen, die jemand aus Bastion exportiert hat.</summary>
    /// <param name="Text">Inhalt der Datei.</param>
    /// <param name="Check">Nur zeigen, was darin steht.</param>
    public sealed record FileInput(string? Text, bool Check, bool Overwrite);
    public Task<IActionResult> OnPostFileAsync([FromBody] FileInput input, CancellationToken ct) => TryAsync(async () =>
    {
        if (!await MayAsync(Permissions.CommunityImport, ct)) return Denied(Permissions.CommunityImport);
        var e = ShareEntry.Parse(input.Text ?? "");
        var key = e.Id.ToString();
        if (!input.Check) return Done(await community.ImportAsync(e, null, key, ShareEntry.HashOf(input.Text!), input.Overwrite, ct));
        var own = (await db.CommunityImports.AsNoTracking().Where(i => i.ParentId == null && i.SourceId == null && i.Entry == key).ToListAsync(ct)).Find(Mine);
        return new JsonResult(new { ok = true, message = "", entry = Shown(e), imported = await OwnAsync(own, e, ct) });
    });

    // ---------- Übernommen ----------

    /// <summary>Alles, was aus der Community, einer Sammlung oder einer Datei stammt.</summary>
    public async Task<IActionResult> OnGetMineAsync(CancellationToken ct)
    {
        var sources = await db.CommunitySources.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var items = sources.Values.SelectMany(s => CommunityLists.Items(s.EntriesJson).Select(e => (s.Id, e))).ToDictionary(x => (x.Id, x.e.Key), x => x.e);
        List<object> rows = [];
        var all = await db.CommunityImports.AsNoTracking().ToListAsync(ct);
        foreach (var i in all.Where(i => i.ParentId == null && Mine(i)).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var latest = i.SourceId is { } from ? items.GetValueOrDefault((from, i.Entry)) : null;
            var name = i.Kind == ShareKinds.Bundle ? i.Name : await store.NameAsync(i.Kind, i.Local, ct);
            var parts = all.Where(p => p.ParentId == i.Id).ToList();
            rows.Add(new
            {
                i.Id, i.Kind, name = Say(name ?? i.Name), gone = name is null, source = i.SourceId, from = i.SourceId is null ? null : Say(sources.GetValueOrDefault(i.SourceId.Value)?.Name), key = Say(i.Entry), i.Version, latest = latest?.Version, newer = latest is not null && (latest.Version > i.Version || latest.Version == 0 && latest.Hash != i.Hash),
                removed = i.SourceId is not null && latest is null, adapted = name is not null && await community.AdaptedAsync(i, ct), back = i.BeforeJson is not null || parts.Any(p => p.BeforeJson is not null && p.ImportedUtc == i.ImportedUtc), backTo = i.BeforeVersion, at = Ms(i.ImportedUtc), by = Say(i.ImportedBy),
                place = PlaceOf(i.Kind, i.Local), parts = parts.Select(p => new { p.Kind, name = Say(p.Name), place = PlaceOf(p.Kind, p.Local) }),
            });
        }
        return new JsonResult(new { ok = true, imports = rows });
    }

    /// <summary>Zurück zum Stand vor der letzten neuen Fassung.</summary>
    public Task<IActionResult> OnPostBackAsync(Guid id, CancellationToken ct) => TryAsync(async () =>
    {
        if (!await MayAsync(Permissions.CommunityImport, ct)) return Denied(Permissions.CommunityImport);
        var r = await community.BackAsync(id, ct);
        return Answer(true, $"„{r.Name}“ steht wieder auf dem Stand davor.", new { r.Id, notes = r.Notes });
    });

    /// <summary>Löst die Verbindung zur Community. Der Eintrag selbst bleibt.</summary>
    public Task<IActionResult> OnPostForgetAsync(string? ids, CancellationToken ct) => TryAsync(async () =>
    {
        if (!await MayAsync(Permissions.CommunityImport, ct)) return Denied(Permissions.CommunityImport);
        var list = Ids(ids);
        foreach (var id in list) await community.ForgetAsync(id, ct);
        return Answer(list.Count > 0, list.Count == 0 ? "Diesen Eintrag gibt es hier nicht mehr." : "Verbindung gelöst. Der Eintrag selbst bleibt.");
    });

    // ---------- Teilen ----------

    public async Task<IActionResult> OnGetSharedAsync(CancellationToken ct)
    {
        var main = await db.CommunitySources.AsNoTracking().FirstAsync(s => s.Main, ct);
        var items = CommunityLists.Items(main.EntriesJson).Where(i => i.Issue > 0).ToDictionary(i => i.Issue);
        var mine = await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct);
        var global = await db.GitHubAccounts.AsNoTracking().Where(a => a.UserId == null).Select(a => (long?)a.GitHubId).FirstOrDefaultAsync(ct);
        List<object> rows = [];
        foreach (var s in await db.CommunityShares.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct))
        {
            var item = items.GetValueOrDefault(s.Issue);
            rows.Add(new
            {
                s.Id, s.Kind, local = Say(s.Local), s.Name, s.State, note = s.Note, s.Version, s.Issue, link = s.Issue > 0 ? $"https://github.com/{main.Repository}/issues/{s.Issue}" : null, login = Say(s.Login), own = s.UserId is not null, at = Ms(s.SharedUtc), by = Say(s.SharedBy), up = item?.Up ?? 0, works = item?.Works.Sum(w => w.Count) ?? 0,
                reports = item?.Reports ?? 0, may = s.GitHubId == mine?.GitHubId || s.GitHubId == global, gone = s.Kind != ShareKinds.Bundle && await store.NameAsync(s.Kind, s.Local, ct) is null, form = JsonDocument.Parse(s.FormJson).RootElement,
            });
        }
        return new JsonResult(new { ok = true, shares = rows });
    }

    /// <summary>Was sich von einer Art hier teilen lässt.</summary>
    public async Task<IActionResult> OnGetItemsAsync(string? kind, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.CommunityShare, ct)) return Denied(Permissions.CommunityShare);
        if (ShareKinds.Find(kind) is not { } k || k.View.Length > 0 && !await MayAsync(k.View, ct)) return Answer(false, "Dafür fehlt dir das Recht, diese Einträge hier anzusehen.");
        return new JsonResult(new { ok = true, items = (await store.ListAsync(k.Key, ct)).Select(i => new { i.Kind, local = Say(i.Local), i.Name, i.Description }) });
    }

    /// <param name="Seen">Prüfsumme aus der Vorschau.</param>
    /// <param name="Fine">Die gefundenen Stellen dürfen öffentlich werden.</param>
    public sealed record ShareInput(string? Kind, string? Local, ShareForm? Form, string? Seen, bool Fine);
    private static readonly ShareForm Blank = new(null, null, null, null, null, null, null);

    /// <summary>Zeigt, was hinausgehen würde. Dabei verlässt nichts den Server.</summary>
    public Task<IActionResult> OnPostPreviewAsync([FromBody] ShareInput input, CancellationToken ct) => TryAsync(async () =>
    {
        if (!await MayAsync(Permissions.CommunityShare, ct)) return Denied(Permissions.CommunityShare);
        var v = await community.BuildAsync(input.Kind ?? "", input.Local ?? "", input.Form ?? Blank, ct);
        var share = await db.CommunityShares.AsNoTracking().FirstOrDefaultAsync(s => s.Kind == input.Kind && s.Local == input.Local, ct);
        var account = await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct);
        return new JsonResult(new
        {
            ok = true, message = "", entry = Shown(v.Entry), hints = Hints(v.Hints), v.Removed, v.Seen, category = Say(v.Category), v.Doubt, categories = Listed(await community.CategoriesAsync(ct)), known = await KnownAsync(ct), account = account is null ? null : new { login = Say(account.Login), own = account.UserId is not null, problem = account.Problem is not null },
            shared = share is null || share.State == CommunityShareEntity.Withdrawn ? null : new { share.Version, share.State, share.Issue, form = JsonDocument.Parse(share.FormJson).RootElement }, foreign = await db.CommunityImports.AnyAsync(i => i.Kind == input.Kind && i.Local == input.Local && i.SourceId != null, ct),
        });
    });

    public Task<IActionResult> OnPostShareAsync([FromBody] ShareInput input, CancellationToken ct) => TryAsync(async () =>
    {
        var row = await community.ShareAsync(input.Kind ?? "", input.Local ?? "", input.Form ?? Blank, input.Seen, input.Fine, ct);
        return Answer(true, "Eingereicht. In ein paar Minuten steht es in der Community.", new { row.Id, row.Issue, link = $"https://github.com/{community.Repository}/issues/{row.Issue}" });
    });

    public Task<IActionResult> OnPostExportAsync([FromBody] ShareInput input, CancellationToken ct) => TryAsync(async () =>
    {
        var (name, text) = await community.ExportAsync(input.Kind ?? "", input.Local ?? "", input.Form ?? Blank, ct);
        return Answer(true, "", new { name = Say(name), text = Say(text) });
    });

    public Task<IActionResult> OnPostWithdrawAsync(string? ids, CancellationToken ct) => TryAsync(async () =>
    {
        var list = Ids(ids);
        foreach (var id in list) await community.WithdrawAsync(id, ct);
        return Answer(list.Count > 0, list.Count == 0 ? "Diesen Eintrag gibt es hier nicht mehr." : "Zurückgezogen. In ein paar Minuten verschwindet es aus der Community. Wer es schon übernommen hat, behält es.");
    });

    /// <summary>Löscht zurückgezogene und abgelehnte Einträge aus der Liste „Von hier geteilt“. In der Community ändert das nichts.</summary>
    public Task<IActionResult> OnPostForgetShareAsync(string? ids, CancellationToken ct) => TryAsync(async () =>
    {
        var gone = await community.ForgetAsync(Ids(ids), ct);
        return Answer(gone > 0, gone == 0 ? "Diesen Eintrag gibt es hier nicht mehr." : gone == 1 ? "Eintrag gelöscht." : $"{gone} Einträge gelöscht.");
    });

    /// <param name="on">false = zurücknehmen.</param>
    public Task<IActionResult> OnPostVoteAsync(int issue, string? kind, bool on, string? system, string? text, CancellationToken ct) => TryAsync(async () =>
    {
        await community.VoteAsync(issue, kind ?? "", on, system, text, ct);
        return Answer(true, !on ? "Zurückgenommen." : kind == CommunityVoteEntity.Report ? "Gemeldet. Danke!" : "Danke! In der Liste zählt es nach dem nächsten Abgleich.");
    });

    // ---------- Wünsche und Fehler ----------

    public async Task<IActionResult> OnGetWishesAsync(CancellationToken ct)
    {
        var main = await db.CommunitySources.AsNoTracking().FirstAsync(s => s.Main, ct);
        var votes = await VotesAsync(ct);
        var me = votes.FirstOrDefault()?.GitHubId ?? 0;
        var (talks, read) = await community.TalksAsync(ct);
        bool Own(int issue) => votes.Any(v => v.Issue == issue && v.Kind == CommunityVoteEntity.Wish);
        var list = CommunityLists.Wishes(main.WishesJson);
        // Abgelehntes und Geschlossenes fehlt in der Liste der Community. Wer es gemeldet hat, sieht es hier weiter.
        list.AddRange(talks.Values.Where(t => Own(t.Issue) && !list.Any(w => w.Issue == t.Issue)).Select(t => new CommunityWish(t.Issue, t.Kind, t.Title, t.Text, t.State, 0, t.Author, t.Created)).ToList());
        return new JsonResult(new
        {
            ok = true, @checked = Ms(main.CheckedUtc), wishes = list.Select(w => talks.TryGetValue(w.Issue, out var t) ? w with { State = t.State } : w).Select(w => new
            {
                answers = talks.GetValueOrDefault(w.Issue)?.Answers, unread = Own(w.Issue) ? talks.GetValueOrDefault(w.Issue)?.Unread(read.TryGetValue(w.Issue, out var at) ? at : null, me) ?? 0 : 0, last = Ms(talks.GetValueOrDefault(w.Issue)?.Lines.LastOrDefault()?.At),
                w.Issue, w.Kind, w.Title, text = Say(w.Text), w.State, w.Up, author = Say(w.Author), created = Ms(w.Created), system = Say(w.System), w.Bastion, link = $"https://github.com/{main.Repository}/issues/{w.Issue}",
                voted = votes.Any(v => v.Issue == w.Issue && v.Kind == CommunityVoteEntity.Up), mine = votes.Any(v => v.Issue == w.Issue && v.Kind == CommunityVoteEntity.Wish),
            }),
        });
    }

    /// <summary>Was an dem Text auffällt, bevor er öffentlich wird, und mit welchem Konto er hinausginge.</summary>
    public async Task<IActionResult> OnPostCheckWishAsync(string? title, string? text, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.CommunityWish, ct)) return Denied(Permissions.CommunityWish);
        var account = await accounts.ForAsync(userAccess.UserId, await userAccess.GetAsync(ct), ct);
        return Answer(true, "", new { hints = Hints(await community.CheckWishAsync($"{title}\n{text}", ct)), bastion = AppInfo.Version.Split('+')[0], account = account is null ? null : new { login = Say(account.Login), own = account.UserId is not null, problem = account.Problem is not null } });
    }

    public Task<IActionResult> OnPostWishAsync(string? kind, string? title, string? text, string? system, bool fine, CancellationToken ct) => TryAsync(async () =>
    {
        var (issue, link) = await community.WishAsync(kind ?? "", title, text, system, fine, ct);
        return Answer(true, "Danke! Dein Eintrag steht jetzt auf GitHub.", new { issue, link });
    });

    /// <summary>Antworten und jede Änderung des Stands. Danach gilt es als gelesen.</summary>
    public Task<IActionResult> OnGetTalkAsync(int issue, CancellationToken ct) => TryAsync(async () =>
    {
        var (t, me, read, problem) = await community.TalkAsync(issue, ct);
        return new JsonResult(new
        {
            ok = true, t.Issue, t.Kind, title = Say(t.Title), text = Say(t.Text), t.State, author = Say(t.Author), created = Ms(t.Created), link = $"https://github.com/{community.Repository}/issues/{t.Issue}", problem = problem is null ? null : Texts.Say(problem),
            unread = await community.UnreadAsync(ct), lines = t.Lines.Select(l => new { l.Id, author = Say(l.Author), text = Say(l.Text), at = Ms(l.At), l.Team, l.State, mine = me != 0 && l.AuthorId == me, fresh = (me == 0 || l.AuthorId != me) && (read is null || l.At > read) }),
        });
    });

    public Task<IActionResult> OnPostReplyAsync(int issue, string? text, bool fine, CancellationToken ct) => TryAsync(async () =>
    {
        await community.ReplyAsync(issue, text, fine, ct);
        return Answer(true, "Deine Antwort steht jetzt auf GitHub.");
    });

    // ---------- Eigenes GitHub-Konto ----------

    public async Task<IActionResult> OnGetAccountAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var rows = await db.GitHubAccounts.AsNoTracking().Where(a => a.UserId == null || a.UserId == userAccess.UserId).ToListAsync(ct);
        object? Show(GitHubAccountEntity? a) => a is null ? null : new { login = Say(a.Login), problem = a.Problem is not null, at = Ms(a.ConnectedUtc) };
        return new JsonResult(new { ok = true, possible = accounts.Possible, mayOwn = settings.OwnAccounts && access.HasGlobal(Permissions.CommunityAccount), own = Show(rows.Find(a => a.UserId is not null)), global = Show(rows.Find(a => a.UserId is null)), mayGlobal = access.HasGlobal(Permissions.SettingsCommunity) });
    }

    public Task<IActionResult> OnPostConnectAsync(CancellationToken ct) => TryAsync(async () =>
    {
        if (!await MayAsync(Permissions.CommunityAccount, ct)) return Denied(Permissions.CommunityAccount);
        return Started(await accounts.StartAsync(userAccess.UserId!.Value, true, ct));
    });
    internal static JsonResult Started(GitHubSignIn s) => Answer(true, "", new { code = Say(s.Code), address = s.Address, expires = Ms(s.ExpiresUtc) });

    public Task<IActionResult> OnPostPollAsync(CancellationToken ct) => TryAsync(async () =>
    {
        if (!await MayAsync(Permissions.CommunityAccount, ct)) return Denied(Permissions.CommunityAccount);
        return Polled(await accounts.PollAsync(userAccess.UserId!.Value, true, ct));
    });
    internal static JsonResult Polled(GitHubAccountEntity? a) => a is null ? Answer(true, "", new { waiting = true }) : Answer(true, $"Mit dem GitHub-Konto {a.Login} verbunden.", new { waiting = false });

    public Task<IActionResult> OnPostDisconnectAsync(CancellationToken ct) => TryAsync(async () => await accounts.DisconnectAsync(userAccess.UserId!.Value, ct) ? Answer(true, "GitHub-Konto getrennt. Die Zugangsdaten sind hier gelöscht.") : Answer(false, "Es ist kein eigenes Konto verbunden."));
}
