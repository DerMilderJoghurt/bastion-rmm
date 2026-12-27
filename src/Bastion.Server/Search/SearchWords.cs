using System.Globalization;
using Bastion.Server.Assignments;
using Bastion.Server.CustomFields;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Search;

/// <summary>Ein Wort der Suche und alles, wo es steht, was sich nicht direkt an der Zeile in der Datenbank ablesen lässt (ab 0.70.4).</summary>
/// <param name="Like">Muster für ILIKE.</param>
/// <param name="Places">Kunde, Standort oder Gerät → warum das Wort dort passt, etwa „Raum: 12“ oder „Tag: Kasse“.</param>
/// <param name="Kinds">Gerätekategorien, deren Name das Wort enthält.</param>
public sealed record SearchWord(string Text, string Like, IReadOnlyDictionary<Guid, string> Places, IReadOnlyList<string> Kinds)
{
    public List<Guid> Ids { get; } = [.. Places.Keys];
    public List<string> KindList { get; } = [.. Kinds];
    public bool Server => Kinds.Contains("server");
    public bool Notebook => Kinds.Contains("notebook");
    public bool Workstation => Kinds.Contains("workstation");
    /// <summary>Netzwerkgeräte mit Agent: „nas“ findet jedes NAS, „netzwerkgerät“ alle.</summary>
    public List<string> NetworkTypes { get; } = [.. Text.Length > 3 && NetworkDeviceKinds.Class.Contains(Text, StringComparison.CurrentCultureIgnoreCase) ? AgentEntity.NetworkTypes
        : AgentEntity.NetworkTypes.Where(t => Kinds.Contains(t.ToLowerInvariant()))];
}

/// <summary>
/// Zerlegt die Eingabe in Wörter (ab 0.70.4). Jedes muss irgendwo passen, egal wo und in welcher Reihenfolge, und auch nur ein Teil davon:
/// „kunde dc01“ und „dc01 kunde“ finden dasselbe Gerät.
/// </summary>
public static class SearchWords
{
    public const int Max = 8;
    /// <summary>Kürzere Wörter stehen in fast jeder Notiz, sie zählen nur bei Namen.</summary>
    private const int Wide = 2;
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    public static string[] Split(string text) => [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(Max)];
    public static bool Has(string? text, string word) => text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
    /// <summary>Wie <see cref="Has"/>, aber Umlaute zählen wie der Buchstabe ohne Punkte und wie ausgeschrieben: „kennwort“ findet „Kennwörter“, „geraet“ und „gerat“ finden „Gerät“.</summary>
    public static bool Finds(string text, string word)
    {
        var (all, one) = (text.ToLowerInvariant(), word.ToLowerInvariant());
        return Plain(all).Contains(Plain(one), StringComparison.Ordinal) || Long(all).Contains(Long(one), StringComparison.Ordinal);
        static string Plain(string s) => s.Replace('ä', 'a').Replace('ö', 'o').Replace('ü', 'u').Replace("ß", "ss", StringComparison.Ordinal);
        static string Long(string s) => s.Replace("ä", "ae", StringComparison.Ordinal).Replace("ö", "oe", StringComparison.Ordinal).Replace("ü", "ue", StringComparison.Ordinal).Replace("ß", "ss", StringComparison.Ordinal);
    }
    public static bool IsWide(string word) => word.Length >= Wide;

    /// <summary>Kategorien, deren Name das Wort enthält.</summary>
    public static IReadOnlyList<string> KindsWith(string word) => IsWide(word) ? [.. NetworkDeviceKinds.All.Where(k => Has(k.Label, word)).Select(k => k.Key)] : [];

    /// <summary>Ein Datum, wie es hier geschrieben wird, in der Form der Datenbank: „24.12.2026“ und „12.2026“.</summary>
    public static string? IsoDate(string word)
        => DateOnly.TryParseExact(word, ["d.M.yyyy", "d.M.yy"], German, DateTimeStyles.None, out var day) ? day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : DateOnly.TryParseExact("1." + word, "d.M.yyyy", German, DateTimeStyles.None, out var month) ? month.ToString("yyyy-MM", CultureInfo.InvariantCulture) : null;

    /// <summary>Die Stelle einer Notiz, an der das Wort steht, mit etwas Text davor und danach.</summary>
    public static string Snippet(string text, string word)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var at = line.IndexOf(word, StringComparison.CurrentCultureIgnoreCase);
        if (at < 0 || line.Length <= 70) return line.Length <= 70 ? line : line[..70].TrimEnd() + " …";
        var (from, to) = (Math.Max(0, at - 25), Math.Min(line.Length, at + word.Length + 35));
        return (from > 0 ? "… " : "") + line[from..to].Trim() + (to < line.Length ? " …" : "");
    }

    public static async Task<List<SearchWord>> LoadAsync(BastionDbContext db, string text, AssignmentReview? review, CancellationToken ct)
    {
        List<SearchWord> words = [];
        List<CustomFieldEntity>? fields = null;
        foreach (var word in Split(text))
        {
            var like = "%" + SearchEndpoint.EscapeLike(word) + "%";
            Dictionary<Guid, string> places = [];
            if (IsWide(word))
            {
                fields ??= await db.CustomFields.AsNoTracking().Where(f => f.Type != "password").ToListAsync(ct);
                if (fields.Count > 0) await FieldsAsync(places, word, like, fields, db, ct);
                await TagsAsync(places, word, like, db, ct);
                // Ab drei Zeichen, sonst müssten bei jedem Buchstaben alle Zuweisungen gerechnet werden.
                if (review is not null && word.Length > 2)
                    foreach (var rule in await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null && r.Active && EF.Functions.ILike(r.Name, like, "\\")).OrderBy(r => r.Name).Take(3).Select(r => new { r.Id, r.Name }).ToListAsync(ct))
                        foreach (var d in await review.DevicesOfAsync(rule.Id, ct)) places.TryAdd(d.Id, $"Zuweisung: {rule.Name}");
            }
            words.Add(new(word, like, places, KindsWith(word)));
        }
        return words;
    }

    /// <summary>Werte eigener Felder, auch vererbte. Der Name eines Felds zählt mit, wenn dort etwas steht: „raum 12“ und „wartungsvertrag“.</summary>
    private static async Task FieldsAsync(Dictionary<Guid, string> places, string word, string like, List<CustomFieldEntity> fields, BastionDbContext db, CancellationToken ct)
    {
        var named = fields.Where(f => Has(f.Name, word)).Select(f => f.Id).ToList();
        var texts = fields.Where(f => f.Type is not ("bool" or "user")).Select(f => f.Id).ToList();
        var bools = fields.Where(f => f.Type == "bool").Select(f => f.Id).ToList();
        var iso = IsoDate(word) is { } date ? "%" + date + "%" : like;
        var number = word.Contains(',') ? "%" + SearchEndpoint.EscapeLike(word.Replace(".", "", StringComparison.Ordinal).Replace(',', '.')) + "%" : like;
        var users = fields.Any(f => f.Type == "user") ? await CustomFieldService.UsersAsync(db, ct) : new Dictionary<Guid, string>();
        var people = users.Where(u => Has(u.Value, word)).Select(u => u.Key.ToString()).ToList();
        var values = await db.CustomFieldValues.AsNoTracking()
            .Where(v => v.Value != "" && (named.Contains(v.FieldId) && !(bools.Contains(v.FieldId) && v.Value != "true")
                || texts.Contains(v.FieldId) && (EF.Functions.ILike(v.Value, like, "\\") || EF.Functions.ILike(v.Value, iso, "\\") || EF.Functions.ILike(v.Value, number, "\\"))
                || people.Contains(v.Value))).ToListAsync(ct);
        if (values.Count == 0) return;
        var byId = fields.ToDictionary(f => f.Id);
        foreach (var v in values.Where(v => byId.ContainsKey(v.FieldId) && (v.Scope == "device" || CustomFieldRules.SettableAt(byId[v.FieldId], v.Scope))))
            places.TryAdd(v.TargetId, Why(byId[v.FieldId], v.Value));

        // Was beim Kunden oder Standort steht und vererbt wird, findet auch die Geräte und Standorte darunter.
        var giving = values.Where(v => v.Scope is "customer" or "site" && byId.TryGetValue(v.FieldId, out var f) && f.InheritTo.Count > 0).ToList();
        if (giving.Count == 0) return;
        var given = giving.Select(v => (v.FieldId, v.TargetId)).ToHashSet();
        var above = giving.Select(v => v.TargetId).Distinct().ToList();
        var from = giving.Select(v => byId[v.FieldId]).DistinctBy(f => f.Id).ToList();
        List<Guid> devices = [.. await db.Agents.Where(a => a.SiteId != null && (above.Contains(a.SiteId.Value) || above.Contains(a.Site!.CustomerId))).Select(a => a.Id).ToListAsync(ct),
            .. await db.NetworkDevices.Where(d => d.SiteId != null && above.Contains(d.SiteId.Value) || above.Contains(d.CustomerId)).Select(d => d.Id).ToListAsync(ct)];
        var sites = await db.Sites.Where(s => above.Contains(s.CustomerId)).Select(s => s.Id).ToListAsync(ct);
        var ids = from.Select(f => f.Id).ToList();
        // Ein eigener Wert geht dem geerbten vor.
        var own = (await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.FieldId) && (devices.Contains(v.TargetId) || sites.Contains(v.TargetId))).Select(v => new { v.TargetId, v.FieldId }).ToListAsync(ct)).Select(v => (v.TargetId, v.FieldId)).ToHashSet();
        foreach (var ((target, field), value) in (await FieldInheritance.LoadAsync(db, from, "device", devices, ct)).Concat(await FieldInheritance.LoadAsync(db, from, "site", sites, ct)))
            if (given.Contains((field, value.Id)) && !own.Contains((target, field))) places.TryAdd(target, Why(byId[field], value.Value));

        string Why(CustomFieldEntity f, string value) => $"{f.Name}: {Snippet(CustomFieldRules.Display(f, value, users), word)}";
    }

    private static async Task TagsAsync(Dictionary<Guid, string> places, string word, string like, BastionDbContext db, CancellationToken ct)
    {
        // Eigene Tags prüft die Abfrage selbst. Geerbte entstehen erst beim Lesen, das lohnt nur, wenn es so eines gibt.
        if (!await db.Customers.AnyAsync(c => c.InheritedTags.Any(t => EF.Functions.ILike(t, like, "\\")), ct) && !await db.Sites.AnyAsync(s => s.InheritedTags.Any(t => EF.Functions.ILike(t, like, "\\")), ct)
            && !await db.AssignmentRules.AnyAsync(r => r.InheritedTags.Any(t => EF.Functions.ILike(t, like, "\\")), ct)) return;
        foreach (var scope in new[] { "device", "site" })
            foreach (var target in await TagInheritance.LoadAsync(db, scope, null, ct))
                if (target.FirstOrDefault(t => Has(t.Name, word)) is { } tag) places.TryAdd(target.Key, $"Tag: {tag.Name}");
    }
}
