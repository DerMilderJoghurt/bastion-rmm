using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Zuweisungen als Datei (ab 0.70.2). Darin stehen Namen statt Kennungen, damit sie auch in einem anderen Bastion passen.</summary>
public sealed class AssignmentTransfer(BastionDbContext db, AssignmentStore store, PackageRepositories packages)
{
    public const int MaxBytes = 5_000_000, MaxItems = 200;
    private const string Format = "bastion-assignments";
    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    /// <summary>Das sind fremde Kontonamen und Ordner, sie gehören zu den Geräten hier.</summary>
    private static readonly HashSet<string> Portable = ["interface", "remote", "passwords", "agent", "sensors", "tools", "packages"];

    public sealed record Place(string Customer, string Name);
    public sealed record Exception(string Kind, string Name, string? Note);
    public sealed record Rule(string? Name, FilterNode? Filter, bool Off, DateOnly? Until, Dictionary<string, JsonElement>? Actions);
    public sealed record Item(string Name, int Priority, string? Type, bool AllCustomers, List<string>? Customers, List<Place>? Sites, List<Rule>? Rules, Dictionary<string, JsonElement>? Else, bool HasElse, List<Exception>? Exceptions, List<string>? Tags = null, bool SkipGlobals = false, List<string>? InheritedTags = null);
    public sealed record File(string Format, int Version, List<Item>? Items);

    /// <summary>Etwas, das die Datei beim Namen nennt.</summary>
    /// <param name="Kind">customer, site, device, rule, field, category oder source.</param>
    /// <param name="Match">Was hier genauso heißt, null = bitte zuordnen.</param>
    public sealed record Reference(string Key, string Kind, string Name, string? Match);
    public sealed record Option(string Value, string Label);

    private static string KeyOf(string kind, string name) => $"{kind}|{name.Trim().ToLowerInvariant()}";

    /// <summary>Alles, worauf sich Zuweisungen beziehen, in beiden Richtungen.</summary>
    private sealed record Names(Dictionary<string, List<(string Value, string Label)>> Kinds)
    {
        public string? Of(string kind, string? value) => Kinds[kind].FirstOrDefault(x => string.Equals(x.Value, value, StringComparison.OrdinalIgnoreCase)).Label;
        public string? Find(string kind, string name) => Kinds[kind].Where(x => string.Equals(x.Label, name.Trim(), StringComparison.OrdinalIgnoreCase)).Take(2).ToList() is [var only] ? only.Value : null;
    }

    private async Task<Names> NamesAsync(CancellationToken ct) => new(new()
    {
        ["customer"] = [.. (await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => (c.Id.ToString(), c.Name))],
        ["site"] = [.. (await db.Sites.AsNoTracking().OrderBy(s => s.Customer!.Name).ThenBy(s => s.Name).Select(s => new { s.Id, s.Name, Customer = s.Customer!.Name }).ToListAsync(ct)).Select(s => (s.Id.ToString(), $"{s.Customer} / {s.Name}"))],
        ["device"] = [.. (await db.Agents.AsNoTracking().Select(a => new { a.Id, Name = a.Hostname }).Concat(db.NetworkDevices.Select(d => new { d.Id, d.Name })).ToListAsync(ct)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => (d.Id.ToString(), d.Name))],
        ["rule"] = [.. (await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct)).Select(r => (r.Id.ToString(), r.Name))],
        ["field"] = [.. (await db.CustomFields.AsNoTracking().Where(f => f.Type != "password").OrderBy(f => f.Name).Select(f => new { f.Id, f.Name }).ToListAsync(ct)).Select(f => (f.Id.ToString(), f.Name))],
        ["category"] = [.. NetworkDeviceKinds.All.Select(k => (k.Key, k.Label))],
        ["source"] = [.. packages.All.Select(r => (r.Id, r.Name))],
    });

    private static string? KindOf(FilterNode n) => n.Field switch { "devicePick" => "device", "customerPick" => "customer", "sitePick" => "site", "rule" => "rule", "category" => "category", _ => null };

    // ---- Export ----
    public async Task<string> ExportAsync(IReadOnlyList<AssignmentRuleEntity> rules, CancellationToken ct)
    {
        var names = await NamesAsync(ct);
        FilterNode? Name(FilterNode? node)
        {
            foreach (var n in node?.Descendants() ?? [])
            {
                if (n.Field == "custom") n.Key = names.Of("field", n.Key);
                // Namen dürfen Kommas enthalten, deshalb als Liste.
                if (KindOf(n) is { } kind) n.Value = JsonSerializer.Serialize(AssignmentFilter.SplitValues(n.Value).Select(v => names.Of(kind, v)).OfType<string>(), JsonSerializerOptions.Web);
            }
            return node;
        }
        Dictionary<string, JsonElement>? Actions(Dictionary<string, AssignmentState.Action>? list)
        {
            var kept = (list ?? []).Where(a => Portable.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Key != "packages" ? JsonDocument.Parse(a.Value.Json).RootElement
                : JsonSerializer.SerializeToElement(new PackageChoice([.. (JsonSerializer.Deserialize<PackageChoice>(a.Value.Json, JsonSerializerOptions.Web)?.Sources ?? []).Select(s => names.Of("source", s)).OfType<string>()]), JsonSerializerOptions.Web));
            return kept.Count == 0 ? null : kept;
        }
        List<Item> items = [];
        foreach (var rule in rules)
        {
            var (s, _) = await store.CurrentAsync(rule, ct);
            items.Add(new(s.Name!, s.Priority, s.Type, s.AllCustomers, s.AllCustomers ? null : [.. s.CustomerIds!.Select(c => names.Of("customer", c.ToString())).OfType<string>()],
                s.SiteIds is not { Count: > 0 } ? null : [.. s.SiteIds.Select(c => names.Of("site", c.ToString())).OfType<string>().Select(n => n.Split(" / ", 2)).Select(n => new Place(n[0], n[1]))],
                [.. s.Rules!.Select(r => new Rule(r.Name, Name(r.Filter), r.Off, r.Until, Actions(r.Actions)))], Actions(s.Else?.Actions), s.Else is not null,
                s.Exceptions is not { Count: > 0 } ? null : [.. s.Exceptions.Select(e => new Exception(e.Kind, e.Kind == "tag" ? e.Tag! : names.Of(e.Kind, e.Id.ToString())!, string.IsNullOrEmpty(e.Note) ? null : e.Note)).Where(e => e.Name is not null)],
                s.Tags is { Count: > 0 } ? s.Tags : null, s.SkipGlobals, s.InheritedTags is { Count: > 0 } ? s.InheritedTags : null));
        }
        return JsonSerializer.Serialize(new File(Format, 2, items), Options);
    }

    // ---- Import ----
    public static (File? File, string? Problem) Parse(string json)
    {
        try
        {
            if (JsonSerializer.Deserialize<File>(json, Options) is not { Format: Format, Items: { Count: > 0 } items } file) return (null, "Das ist keine Datei mit Zuweisungen aus Bastion.");
            if (file.Version > 2) return (null, "Die Datei kommt aus einer neueren Bastion-Version. Bitte zuerst Bastion aktualisieren.");
            // Bis 0.82.1 schloss „Server“ OPNsense und NAS mit ein. Vorhandene Zuweisungen hat die Migration DeviceClasses umgestellt.
            if (file.Version < 2)
                foreach (var n in items.SelectMany(i => i?.Rules ?? []).SelectMany(r => r?.Filter?.Descendants() ?? []).Where(n => n is { Field: "class", Value: "Server", Cmp: "eq" or "neq" }))
                    (n.Cmp, n.Value) = (n.Cmp == "eq" ? "in" : "notin", $"Server, {NetworkDeviceKinds.AgentClass}");
            return items.Count > MaxItems ? (null, $"Höchstens {MaxItems} Zuweisungen auf einmal.") : items.Any(i => i is null || string.IsNullOrWhiteSpace(i.Name) || i.Rules is not { Count: > 0 }) ? (null, "Die Datei ist beschädigt.") : (file, null);
        }
        catch (System.Exception e) when (e is JsonException or NotSupportedException) { return (null, "Die Datei lässt sich nicht lesen."); }
    }

    private static IReadOnlyList<string> Values(FilterNode n)
    {
        try { return JsonSerializer.Deserialize<List<string>>(n.Value ?? "[]") ?? []; }
        catch (JsonException) { return []; }
    }

    private static PackageChoice Sources(JsonElement json) => json.Deserialize<PackageChoice>(JsonSerializerOptions.Web) ?? new([]);

    /// <summary>Was die Datei nennt und ob es das hier gibt, dazu die Auswahl zum Zuordnen.</summary>
    public async Task<(IReadOnlyList<Reference> References, IReadOnlyDictionary<string, IReadOnlyList<Option>> Options)> AnalyzeAsync(File file, CancellationToken ct)
    {
        var names = await NamesAsync(ct);
        var inside = file.Items!.Select(i => i.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<(string Kind, string Name)> found = [];
        foreach (var item in file.Items!)
        {
            found.AddRange((item.Customers ?? []).Select(c => ("customer", c)));
            found.AddRange((item.Sites ?? []).Select(s => ("site", $"{s.Customer} / {s.Name}")));
            found.AddRange((item.Exceptions ?? []).Where(e => e.Kind != "tag" && AssignmentException.Kinds.Contains(e.Kind)).Select(e => (e.Kind, e.Name)));
            foreach (var n in item.Rules!.SelectMany(r => r.Filter?.Descendants() ?? []))
            {
                if (n.Field == "custom" && n.Key is { } field) found.Add(("field", field));
                if (KindOf(n) is { } kind) found.AddRange(Values(n).Select(v => (kind, v)));
            }
            found.AddRange(item.Rules!.Select(r => r.Actions).Append(item.Else).SelectMany(a => a ?? []).Where(a => a.Key == "packages").SelectMany(a => Sources(a.Value).Sources ?? []).Select(s => ("source", s)));
        }
        // Zuweisungen aus derselben Datei finden sich von selbst.
        var references = found.Where(f => !string.IsNullOrWhiteSpace(f.Name) && !(f.Kind == "rule" && inside.Contains(f.Name.Trim()))).DistinctBy(f => KeyOf(f.Kind, f.Name))
            .Select(f => new Reference(KeyOf(f.Kind, f.Name), f.Kind, f.Name, names.Find(f.Kind, f.Name))).OrderBy(r => r.Match is not null).ThenBy(r => r.Kind).ThenBy(r => r.Name).ToList();
        return (references, references.Select(r => r.Kind).Distinct().ToDictionary(k => k, k => (IReadOnlyList<Option>)[.. names.Kinds[k].Select(x => new Option(x.Value, x.Label))]));
    }

    /// <summary>Legt die Zuweisungen an, alle inaktiv.</summary>
    /// <param name="map">Schlüssel der Bezüge → Kennung hier. Was fehlt oder leer ist, bleibt weg.</param>
    public async Task<(IReadOnlyList<AssignmentRuleEntity> Created, IReadOnlyList<string> Notes, string? Problem)> ImportAsync(File file, IReadOnlyDictionary<string, string> map, EffectiveAccess access, string by, CancellationToken ct)
    {
        var ids = file.Items!.Select(_ => Guid.CreateVersion7()).ToList();
        string? Real(string kind, string name)
        {
            if (kind == "rule" && file.Items!.FindIndex(i => string.Equals(i.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) is >= 0 and var i) return ids[i].ToString();
            return map.GetValueOrDefault(KeyOf(kind, name)) is { Length: > 0 } value ? value : null;
        }
        List<Guid> Ids(string kind, IEnumerable<string>? list) => [.. (list ?? []).Select(n => Real(kind, n)).Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)];
        Dictionary<string, AssignmentState.Action>? Actions(Dictionary<string, JsonElement>? list) => list?.Where(a => Portable.Contains(a.Key))
            .Select(a => (a.Key, Json: a.Key != "packages" ? a.Value.GetRawText() : JsonSerializer.Serialize(new PackageChoice([.. (Sources(a.Value).Sources ?? []).Select(s => Real("source", s)).OfType<string>()]), JsonSerializerOptions.Web)))
            // Ohne passende Paketquelle bleibt nichts übrig.
            .Where(a => a.Json != "{\"sources\":[]}").ToDictionary(a => a.Key, a => new AssignmentState.Action(a.Json));

        List<AssignmentState> states = [];
        foreach (var (item, i) in file.Items!.Select((x, i) => (x, i)))
        {
            foreach (var n in item.Rules!.SelectMany(r => r.Filter?.Descendants() ?? []))
            {
                if (n.Field == "custom") n.Key = n.Key is null ? null : Real("field", n.Key);
                if (KindOf(n) is { } kind) n.Value = string.Join(", ", Values(n).Select(v => Real(kind, v)).OfType<string>());
            }
            var customers = Ids("customer", item.Customers);
            // Kein Kunde zugeordnet: lieber alle zeigen und inaktiv lassen, als die Datei abzulehnen.
            var state = new AssignmentState(item.Name, item.Priority, item.Type, false, item.AllCustomers || customers.Count == 0, customers, Ids("site", item.Sites?.Select(s => $"{s.Customer} / {s.Name}")),
                [.. item.Rules!.Select(r => new AssignmentState.Rule(Guid.CreateVersion7(), r.Name, r.Filter, r.Off, r.Until, Actions(r.Actions)))], item.HasElse ? new(Guid.CreateVersion7(), Actions(item.Else)) : null,
                [.. (item.Exceptions ?? []).SelectMany(e => e.Kind == "tag" ? [new AssignmentException(Kind: "tag", Tag: e.Name, Note: e.Note)] : Ids(e.Kind, [e.Name]).Select(g => new AssignmentException(g, e.Note, Kind: e.Kind)))], item.Tags, item.SkipGlobals, item.InheritedTags);
            var (checkedState, problem) = await store.CheckAsync(ids[i], state, by, ct, ids);
            if (checkedState is null) return ([], [], $"„{item.Name}“: {problem}");
            states.Add(checkedState);
        }
        List<AssignmentRuleEntity> created = [];
        List<string> notes = [];
        foreach (var (state, i) in states.Select((s, i) => (s, i)))
        {
            var (rule, skipped) = await store.CreateAsync(state, access, by, "assignment.import", "Aus einer Datei, inaktiv", ct, ids[i]);
            created.Add(rule);
            if (skipped.Count > 0) notes.Add($"„{rule.Name}“ ohne {string.Join(", ", skipped)}, dafür fehlt dir das Recht.");
            if (!file.Items![i].AllCustomers && state.AllCustomers) notes.Add($"„{rule.Name}“ gilt für alle Kunden, weil keiner zugeordnet wurde. Bitte vor dem Einschalten prüfen.");
        }
        return (created, notes, null);
    }
}
