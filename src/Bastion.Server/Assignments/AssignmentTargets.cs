using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Eine Regel in einer Zuweisung (ab 0.70.2): eigene Bedingungen („Wenn“) und eigene Aktionen („Dann“).</summary>
/// <param name="Id">Darauf beziehen sich die Aktionen. Die erste Regel einer Zuweisung hat meist deren Kennung, so gelten Einstellungen von vor der 0.70.2 weiter.</param>
/// <param name="Name">Eigener Name, leer = „Regel 1“ und so weiter.</param>
/// <param name="Off">Von Hand ausgeschaltet: Die Regel bleibt stehen, zählt aber nicht.</param>
/// <param name="Until">Letzter Tag, an dem sie gilt, nach der Zeitzone des Servers. null = unbegrenzt.</param>
public sealed record AssignmentBranch(Guid Id, string? Name, FilterNode Filter, bool Off = false, DateOnly? Until = null)
{
    public bool Expired(DateOnly today) => Until < today;
    public bool Counts(DateOnly today) => !Off && !Expired(today);
}

/// <summary>Was die ganze Zuweisung auslässt, auch „Sonst“: ein Gerät, alles eines Kunden oder Standorts, alles mit einem Tag oder die Geräte einer anderen Zuweisung.</summary>
/// <param name="Kind">device, customer, site, tag oder rule.</param>
/// <param name="Tag">Nur bei „tag“, dort statt der Kennung.</param>
/// <param name="ForRules">Nur bei globalen Ausnahmen (ab 0.77.0): false = nimmt nichts aus Zuweisungen aus. Fehlt die Angabe, ist der Schalter an.</param>
/// <param name="ForPackages">Dasselbe für Check-Pakete.</param>
public sealed record AssignmentException(Guid Id = default, string? Note = null, string? By = null, DateTimeOffset? At = null, string Kind = "device", string? Tag = null, bool? ForRules = null, bool? ForPackages = null)
{
    public const int Max = 500, MaxNote = 300;
    public static readonly IReadOnlyList<string> Kinds = ["device", "customer", "site", "tag", "rule"];
    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    /// <summary>Kommt aus den Einstellungen und gilt überall dort, wofür ihre Schalter an sind.</summary>
    [JsonIgnore] public bool Global { get; init; }
    [JsonIgnore] public bool InRules => ForRules != false;
    [JsonIgnore] public bool InPackages => ForPackages != false;
    /// <summary>Zweimal dieselbe Ausnahme hat denselben Schlüssel.</summary>
    [JsonIgnore] public string Key => Kind == "tag" ? $"tag:{Tag?.Trim().ToLowerInvariant()}" : $"{Kind}:{Id}";

    public static List<AssignmentException> Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return JsonSerializer.Deserialize<List<AssignmentException>>(json, Options) ?? []; }
        catch (JsonException) { return []; }
    }
    public static string? Serialize(IReadOnlyList<AssignmentException> list) => list.Count == 0 ? null : JsonSerializer.Serialize(list, Options);

    /// <summary>Entfernt Ausnahmen, deren Gerät, Kunde, Standort oder Zuweisung es nicht mehr gibt.</summary>
    public static async Task<List<AssignmentException>> ExistingAsync(BastionDbContext db, IReadOnlyList<AssignmentException> list, CancellationToken ct)
    {
        if (list.Count == 0) return [];
        var ids = list.Select(e => e.Id).ToList();
        // Auch archivierte Geräte: Kommt eins zurück, soll seine Ausnahme noch gelten.
        var known = (await Agents.DeviceArchive.All(db).Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Kind = "device" })
            .Concat(db.NetworkDevices.Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Kind = "device" }))
            .Concat(db.Customers.Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Kind = "customer" }))
            .Concat(db.Sites.Where(x => ids.Contains(x.Id)).Select(x => new { x.Id, Kind = "site" }))
            .Concat(db.AssignmentRules.Where(x => x.PilotOf == null && ids.Contains(x.Id)).Select(x => new { x.Id, Kind = "rule" })).ToListAsync(ct)).Select(x => (x.Id, x.Kind)).ToHashSet();
        return [.. list.Where(e => e.Kind == "tag" ? !string.IsNullOrWhiteSpace(e.Tag) : known.Contains((e.Id, e.Kind)))];
    }
}

/// <summary>Ausnahmen für alle Zuweisungen (ab 0.70.2) und Check-Pakete (ab 0.76.1), aus den Einstellungen.</summary>
public static class GlobalExceptions
{
    public const string SettingKey = "assignments.exceptions";

    public static async Task<List<AssignmentException>> LoadAsync(BastionDbContext db, CancellationToken ct)
        => [.. AssignmentException.Parse(await db.Settings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct)).Select(e => e with { Global = true })];

    /// <summary>Wofür die Ausnahme gilt, zum Vorlesen.</summary>
    public static string Reach(AssignmentException e) => (e.InRules, e.InPackages) switch
    {
        (true, true) => "gilt für alle Zuweisungen und Check-Pakete",
        (true, false) => "gilt für alle Zuweisungen",
        (false, true) => "gilt für alle Check-Pakete",
        _ => "gerade ausgeschaltet",
    };

    public static async Task SaveAsync(BastionDbContext db, IReadOnlyList<AssignmentException> list, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = SettingKey });
        row.Value = AssignmentException.Serialize(list) ?? "";
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Alle Regeln einer Zuweisung, die oberste zuerst, dazu auf Wunsch „Sonst“.</summary>
/// <param name="Else">Kennung von „Sonst“, null = gibt es nicht.</param>
public sealed record AssignmentBranches(IReadOnlyList<AssignmentBranch> Rules, Guid? Else = null)
{
    public const int Max = 50;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static AssignmentBranches Of(AssignmentRuleEntity rule)
    {
        if (!string.IsNullOrEmpty(rule.RulesJson))
            try { if (JsonSerializer.Deserialize<AssignmentBranches>(rule.RulesJson, Options) is { Rules.Count: > 0 } saved) return saved; }
            catch (JsonException) { }
        return new([new(rule.Id, null, AssignmentFilter.Parse(rule.FilterJson))]);
    }

    /// <summary>Zweige eines Check-Pakets (ab 0.76.0). Dort darf es auch keinen geben.</summary>
    public static AssignmentBranches Parse(string? json)
    {
        if (!string.IsNullOrEmpty(json))
            try { if (JsonSerializer.Deserialize<AssignmentBranches>(json, Options) is { Rules: not null } saved) return saved; }
            catch (JsonException) { }
        return new([]);
    }
    public string? ToJson() => Rules.Count == 0 && Else is null ? null : JsonSerializer.Serialize(this, Options);

    /// <summary>Schreibt die Regeln in die Zuweisung. Ihr Filter fasst sie zusammen: Mitglied ist, wen mindestens eine Regel trifft. „Sonst“ zählt nicht.</summary>
    public void Store(AssignmentRuleEntity rule)
    {
        rule.FilterJson = AssignmentFilter.Serialize(Join(Rules));
        rule.RulesJson = Rules is [{ Name: null, Off: false, Until: null } only] && only.Id == rule.Id && Else is null ? null : JsonSerializer.Serialize(this, Options);
    }

    /// <summary>Alle Regeln, die an diesem Tag zählen, in einem Filter.</summary>
    public FilterNode Whole(DateOnly today) => Join(Rules.Where(r => r.Counts(today)).ToList());

    private static FilterNode Join(IReadOnlyList<AssignmentBranch> rules) => rules.Count switch
    {
        0 => Nothing,
        1 => rules[0].Filter,
        // Eine Regel ohne Bedingungen trifft alle Geräte, als leere Gruppe zählte sie zwischen den anderen nicht mit.
        _ => rules.Any(r => r.Filter.Descendants().All(n => n.IsGroup)) ? FilterNode.EmptyGroup() : new() { Op = "or", Items = [.. rules.Select(r => r.Filter)] },
    };

    /// <summary>Trifft kein Gerät.</summary>
    internal static FilterNode Nothing => new() { Op = "and", Items = [new() { Field = "nothing" }] };
    internal static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>Alle Bedingungen aller Regeln, auch der ausgeschalteten.</summary>
    public IEnumerable<FilterNode> Nodes => Rules.SelectMany(r => r.Filter.Descendants());

    public string LabelOf(int index) => Rules[index].Name is { Length: > 0 } name ? name : $"Regel {index + 1}";
}

/// <summary>Worauf sich eine Einstellung bezieht: eine Regel einer Zuweisung oder ihr „Sonst“ (ab 0.70.2).</summary>
/// <param name="Label">Name der Regel innerhalb der Zuweisung, leer = es gibt nur diese eine.</param>
/// <param name="Position">Weiter oben in der Zuweisung geht vor.</param>
/// <param name="Definition">Bei „Sonst“ die ganze Zuweisung: Es gilt, wo sie nicht zutrifft.</param>
public sealed record AssignmentTarget(AssignmentRuleEntity Entity, Guid Id, string Label, int Position, RuleDefinition Definition, bool IsElse)
{
    public string Name => $"{Entity.Name}{(Label.Length == 0 ? "" : $", {Label}")}{(Entity.PilotOf is null ? "" : " (Testphase)")}";
    public string Type => Entity.Type;
    public int Priority => Entity.Priority;
    public bool Active => Entity.Active;
    public string Href => $"/assignments/{Entity.PilotOf ?? Entity.Id}";
}

public static class AssignmentTargets
{
    public static IEnumerable<AssignmentTarget> Of(AssignmentRuleEntity rule)
    {
        var branches = AssignmentBranches.Of(rule);
        var whole = RuleDefinition.From(rule);
        var today = AssignmentBranches.Today;
        var single = branches is { Rules: [{ Name: null }], Else: null };
        for (var i = 0; i < branches.Rules.Count; i++)
            yield return new(rule, branches.Rules[i].Id, single ? "" : branches.LabelOf(i), i, whole with { Filter = branches.Rules[i].Counts(today) ? branches.Rules[i].Filter : AssignmentBranches.Nothing }, false);
        if (branches.Else is { } other) yield return new(rule, other, "Sonst", branches.Rules.Count, whole, true);
    }

    public static List<AssignmentTarget> Of(IEnumerable<AssignmentRuleEntity> rules) => rules.SelectMany(Of).ToList();

    /// <summary>Alle Ziele, nach Name der Zuweisung, darin in ihrer Reihenfolge.</summary>
    public static async Task<List<AssignmentTarget>> LoadAsync(BastionDbContext db, CancellationToken ct) => Of(await db.AssignmentRules.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct));

    public static async Task<AssignmentTarget?> FindAsync(BastionDbContext db, Guid? id, CancellationToken ct)
        => id is null ? null : (await LoadAsync(db, ct)).FirstOrDefault(t => t.Id == id);
}
