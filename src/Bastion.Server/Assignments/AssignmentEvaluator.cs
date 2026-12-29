using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Was eine Regel über ein Gerät wissen muss.</summary>
public sealed record DeviceFacts(
    Guid Id, string Name, IReadOnlyList<string> Classes, string Os, string? Manufacturer, string? Model, string? Domain,
    IReadOnlyList<string> Tags, Guid? CustomerId, string? Customer, Guid? SiteId, string? Site,
    IReadOnlyList<(string Name, string? Version)> Software, IReadOnlyList<string> Services, IReadOnlyList<string>? Roles = null,
    bool? IsLaptop = null, string? AdOu = null, IReadOnlyDictionary<Guid, string>? Custom = null,
    string? CustomerNumber = null, IReadOnlyList<string>? CustomerTags = null, string? Category = null, string? ComputerName = null,
    bool Inventoried = true, IReadOnlyList<string>? SiteTags = null, string? Virtualization = null, bool Armed = true,
    IReadOnlyDictionary<string, Fact>? More = null, IReadOnlyDictionary<string, bool?>? Holds = null)
{
    /// <summary>Ergebnis einer Bedingung aus <see cref="MoreConditions"/>, mit Wartezeit das zuletzt bestätigte. null = unbekannt.</summary>
    public bool? Ask(FilterNode node, FilterField field)
        => node.Wait is not null && field.Settles && Holds is not null && Holds.TryGetValue(MoreConditions.HoldOf(node), out var held) ? held : AskNow(node, field);
    /// <summary>Dasselbe ohne Wartezeit.</summary>
    public bool? AskNow(FilterNode node, FilterField field)
        => MoreConditions.Eval(node, field.Kind, field.Key == MoreConditions.Random ? Fact.Of(MoreConditions.Share(Id)) : More?.GetValueOrDefault(MoreConditions.KeyOf(node)));

    private Virtual.MachineKind Machine => Virtual.MachineKind.Of(Virtualization, Manufacturer, Model);
    /// <summary>VM oder Container.</summary>
    public bool IsVirtual => Machine.IsVirtual;
    public bool IsContainer => Machine.IsContainer;
}

/// <summary>Regel in ausgewerteter Form.</summary>
/// <param name="PilotOf">Neue Fassung dieser Zuweisung, gilt nur auf den Testgeräten.</param>
/// <param name="Gives">Tags, die alle betroffenen Geräte bekommen.</param>
/// <param name="Package">Steht für ein Check-Paket: Es zählen die globalen Ausnahmen für Check-Pakete statt die für Zuweisungen.</param>
/// <param name="Pilots">Testgeräte. Ohne <paramref name="PilotOf"/> gilt die Zuweisung auf ihnen gerade nicht.</param>
public sealed record RuleDefinition(Guid Id, string Name, bool AllCustomers, IReadOnlySet<Guid> CustomerIds, IReadOnlySet<Guid> SiteIds, FilterNode Filter, IReadOnlyList<AssignmentException>? Exceptions = null,
    Guid? PilotOf = null, IReadOnlySet<Guid>? Pilots = null, bool Active = true, bool SkipGlobals = false, IReadOnlyList<string>? Gives = null, bool Package = false)
{
    public static RuleDefinition From(AssignmentRuleEntity r) => new(r.Id, r.Name, r.AllCustomers,
        r.CustomerIds.ToHashSet(), r.SiteIds.ToHashSet(), AssignmentBranches.Of(r).Whole(AssignmentBranches.Today), AssignmentException.Parse(r.ExceptionsJson),
        r.PilotOf, r.PilotDevices.Count == 0 ? null : r.PilotDevices.ToHashSet(), r.Active, r.SkipGlobals, r.InheritedTags);
    /// <summary>Beide Fassungen einer Zuweisung zählen als dieselbe.</summary>
    public Guid Root => PilotOf ?? Id;
}

/// <summary>Worauf ein eigenes Feld beschränkt ist („Nur bei“).</summary>
/// <param name="ForDevices">Das Feld steht an Geräten, dort zählen deren Tags.</param>
/// <param name="Above">Auch Werte vom Standort und Kunden zählen, dann genügt ein Tag von dort.</param>
public sealed record FieldLimit(IReadOnlyList<AssignmentException> Only, bool ForDevices, bool Above);

/// <summary>
/// Wertet Zuweisungs-Regeln gegen Geräte aus (ab 0.28.0). Leere Gruppen zählen nicht mit; eine Regel
/// ganz ohne Bedingungen trifft alle Geräte in ihrem Kunden- und Standortbereich.
/// </summary>
public sealed class AssignmentEvaluator(IReadOnlyDictionary<Guid, RuleDefinition> rules, IReadOnlyDictionary<Guid, string>? customTypes = null, DateTime? now = null, IReadOnlyList<AssignmentException>? globals = null,
    IReadOnlyDictionary<Guid, FieldLimit>? limits = null)
{
    /// <summary>Uhrzeit des Servers für Zeitfenster, für alle Geräte dieselbe.</summary>
    private readonly DateTime _now = now ?? DateTime.Now;
    private readonly Dictionary<Guid, RuleDefinition> _pilots = rules.Values.Where(r => r.PilotOf is not null).ToDictionary(r => r.PilotOf!.Value);
    /// <summary>Felder, die erst die Inventarisierung liefert.</summary>
    private static readonly HashSet<string> FromInventory = ["manufacturer", "model", "laptop", "vm", "container", "software", "softwareVersion", "service", "role", "ou", "domain"];
    private readonly Dictionary<(Guid Rule, Guid Device), bool> _memo = [];
    /// <summary>Zuweisungen, die selbst als globale Ausnahme dienen. Für sie gelten die globalen nicht, sonst nähmen sie sich ihre eigenen Geräte weg.
    /// Welcher ihrer Schalter an ist, spielt keine Rolle: Sonst änderte der Schalter für Zuweisungen, welche Geräte bei Check-Paketen ausgenommen sind.</summary>
    private readonly HashSet<Guid> _global = (globals ?? []).Where(e => e.Kind == "rule" && (e.InRules || e.InPackages)).Select(e => e.Id).ToHashSet();
    private readonly List<AssignmentException> _forRules = [.. (globals ?? []).Where(e => e.InRules)], _forPackages = [.. (globals ?? []).Where(e => e.InPackages)];
    /// <summary>Zählt, wie oft die Auswertung an einem Ring abbrach. Ein so entstandenes Ergebnis gilt nur für den Weg dorthin.</summary>
    private int _rings;
    /// <summary>Womit Bedingungen zählen, für die noch keine Daten da sind. null = wie ein leerer Wert.</summary>
    private bool? _missing;

    public bool Matches(RuleDefinition rule, DeviceFacts device) => Matches(rule, device, []);

    /// <summary>Trifft eine Regel der Zuweisung auf das Gerät zu? Eine ausgeschaltete Zuweisung hat keine Mitglieder.</summary>
    public bool IsMember(Guid rule, DeviceFacts device) => IsMember(rule, device, []);
    private bool IsMember(Guid rule, DeviceFacts device, HashSet<Guid> stack) => rules.TryGetValue(rule, out var r) && r.Active && Member(device, "eq", rule.ToString(), stack);

    /// <summary>Zuweisungen, die ihre Tags an die betroffenen Geräte geben. Eine Testphase gibt noch nichts weiter.</summary>
    private readonly List<RuleDefinition> _giving = [.. rules.Values.Where(r => r is { Active: true, PilotOf: null, Gives.Count: > 0 })];
    /// <summary>Alle Tags des Geräts, auch die von Zuweisungen. Die Auswertung einer Zuweisung sieht deren eigene Tags nicht.</summary>
    private IReadOnlyList<string> AllTags(DeviceFacts d, HashSet<Guid> stack) => _giving.Count == 0 ? d.Tags
        : [.. d.Tags.Concat(_giving.Where(r => IsMember(r.Id, d, stack)).SelectMany(r => r.Gives!)).Distinct(StringComparer.OrdinalIgnoreCase)];
    /// <summary>Welche Zuweisungen diesem Gerät Tags geben.</summary>
    public IEnumerable<RuleDefinition> GivingTo(DeviceFacts d) => _giving.Where(r => IsMember(r.Id, d));

    /// <summary>Gibt es das eigene Feld dort überhaupt („Nur bei“)? Fragt eine Zuweisung nach einem Feld, das an ihr selbst hängt, zählt sie dabei nicht.</summary>
    private bool HasField(Guid field, DeviceFacts d, HashSet<Guid> stack) => limits?.GetValueOrDefault(field) is not { } limit || limit.Only.Any(e => e.Kind switch
    {
        "device" => limit.ForDevices && e.Id == d.Id,
        "customer" => e.Id == d.CustomerId,
        "site" => e.Id == d.SiteId,
        "tag" => limit.ForDevices && Tags(AllTags(d, stack), "contains", e.Tag ?? "") || limit.Above && Tags([.. d.SiteTags ?? [], .. d.CustomerTags ?? []], "contains", e.Tag ?? ""),
        "rule" => IsMember(e.Id, d, stack),
        _ => false,
    });

    /// <summary>Gilt die Regel oder „Sonst“ für das Gerät? „Sonst“ wartet, solange Daten fehlen, mit denen doch noch eine Regel zutreffen könnte.</summary>
    public bool Matches(AssignmentTarget target, DeviceFacts device)
        => target.IsElse ? InScope(target.Definition, device) && !Matches(target.Definition, device) && !Possible(target.Definition, device) : Matches(target.Definition, device);

    /// <summary>Keine Regel trifft zu, das kann sich aber noch ändern, weil das Gerät noch nie inventarisiert wurde.</summary>
    public bool Undecided(RuleDefinition whole, DeviceFacts device) => InScope(whole, device) && !Matches(whole, device) && Possible(whole, device);

    private bool Possible(RuleDefinition rule, DeviceFacts device)
    {
        if (device.Inventoried && !rule.Filter.Descendants().Any(n => MoreConditions.Has(n.Field))) return false;
        _missing = true;
        try { return Matches(rule, device); }
        finally { _missing = null; }
    }

    private bool Matches(RuleDefinition rule, DeviceFacts device, HashSet<Guid> stack)
    {
        if (stack.Count == 0) stack = [rule.Root];
        return InScope(rule, device, stack) && (Eval(rule.Filter, device, stack) ?? true);
    }

    /// <summary>Kann die Zuweisung für das Gerät überhaupt gelten? Kunde und Standort passen, es ist nicht ausgenommen und es ist die richtige Fassung.</summary>
    public bool InScope(RuleDefinition rule, DeviceFacts d) => InScope(rule, d, [rule.Root]);
    private bool InScope(RuleDefinition rule, DeviceFacts d, HashSet<Guid> stack)
        => (rule.Pilots?.Contains(d.Id) ?? false) == rule.PilotOf is not null && InPlace(rule, d) && Exempt(rule, d, stack) is null;

    /// <summary>Die Ausnahme, unter die das Gerät fällt, oder null.</summary>
    public AssignmentException? Exempt(RuleDefinition rule, DeviceFacts d) => Exempt(rule, d, [rule.Root]);
    private AssignmentException? Exempt(RuleDefinition rule, DeviceFacts d, HashSet<Guid> stack) => (rule.Exceptions ?? []).Concat(rule.SkipGlobals || _global.Contains(rule.Root) ? [] : rule.Package ? _forPackages : _forRules).FirstOrDefault(e => e.Kind switch
    {
        "device" => e.Id == d.Id,
        "customer" => e.Id == d.CustomerId,
        "site" => e.Id == d.SiteId,
        "tag" => Tags(AllTags(d, stack), "contains", e.Tag ?? ""),
        // Eine ausgeschaltete Zuweisung nimmt nichts aus.
        "rule" => IsMember(e.Id, d, stack),
        _ => false,
    });

    /// <summary>Gehört das Gerät zu den gewählten Kunden und Standorten?</summary>
    public static bool InPlace(RuleDefinition rule, DeviceFacts d)
        => rule.AllCustomers || (d.CustomerId is { } c && rule.CustomerIds.Contains(c) && (rule.SiteIds.Count == 0 || (d.SiteId is { } s && rule.SiteIds.Contains(s))));

    /// <summary>Null = Gruppe ohne Bedingungen (neutral).</summary>
    private bool? Eval(FilterNode node, DeviceFacts d, HashSet<Guid> stack)
    {
        if (node.IsGroup)
        {
            bool? any = null;
            foreach (var part in node.Parts)
            {
                var results = part.Select(i => Eval(i, d, stack)).OfType<bool>().ToList();
                if (results.Count > 0) any = any == true || results.All(r => r);
            }
            return any;
        }
        var field = AssignmentFilter.Find(node.Field);
        if (field is null) return false;
        if (field.Lazy) return d.Ask(node, field) ?? _missing ?? false;
        if (_missing is { } assumed && !d.Inventoried && FromInventory.Contains(field.Key)) return assumed;
        var cmp = node.Cmp ?? "eq";
        var value = node.Value ?? "";
        return field.Key switch
        {
            "time" => TimeWindow.Parse(value) is { } window && window.Contains(_now) == (cmp == "eq"),
            "devicePick" => Picked(d.Id, cmp, value),
            "customerPick" => Picked(d.CustomerId, cmp, value),
            "sitePick" => Picked(d.SiteId, cmp, value),
            "name" => Text(d.ComputerName ?? d.Name, cmp, value),
            "class" => List(d.Classes, cmp, value),
            // Geräte mit Agent haben keine Kategorie. „ist nicht gleich“ trifft darum auch sie.
            "category" => Text(d.Category, cmp, value),
            "os" => Text(d.Os, cmp, value),
            "manufacturer" => Text(d.Manufacturer, cmp, value),
            "model" => Text(d.Model, cmp, value),
            "domain" => Text(d.Domain, cmp, value),
            "id" => Text(d.Id.ToString(), cmp, value),
            "customer" => Text(d.Customer, cmp, value),
            "site" => Text(d.Site, cmp, value),
            "customerNumber" => Text(d.CustomerNumber, cmp, value),
            "customerTags" => Tags(d.CustomerTags ?? [], cmp, value),
            "vm" => d.IsVirtual == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase),
            "armed" => d.Armed == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase),
            "container" => d.IsContainer == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase),
            "software" => List(d.Software.Select(s => s.Name).ToList(), cmp, value),
            "service" => List(d.Services, cmp, value),
            "role" => List(d.Roles ?? [], cmp, value),
            "laptop" => d.IsLaptop is { } l && l == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase),
            "ou" => Text(d.AdOu, cmp, value),
            "ruleName" => RuleName(d, cmp, value, stack),
            "custom" => Custom(d, node.Key, cmp, value, stack),
            "tags" => Tags(AllTags(d, stack), cmp, value),
            "softwareVersion" => SoftwareVersion(d.Software, cmp, value, node.Version),
            "rule" => Member(d, cmp, value, stack),
            _ => false,
        };
    }

    /// <summary>Dieselbe Auswertung Schritt für Schritt, zum Nachlesen.</summary>
    public FilterStep Explain(FilterNode node, DeviceFacts d, AssignmentWords words, Guid root, string? join = null)
    {
        if (node.IsGroup)
        {
            var items = node.Items!.Select((item, i) => Explain(item, d, words, root, i == 0 ? null : node.Op == FilterNode.Mix ? item.Join ?? "and" : node.Op == "or" ? "or" : "and")).ToList();
            return new(Eval(node, d, [root]), "", null, join, items.Any(i => i.Open), items);
        }
        if (AssignmentFilter.Find(node.Field) is { Lazy: true } lazy)
        {
            var (now, held) = (d.AskNow(node, lazy), d.Ask(node, lazy));
            var actual = words.Actual(node, lazy, d);
            // Gemessen ist schon etwas anderes, es zählt aber noch nicht.
            if (now != held) actual = $"{actual}{(actual is null ? "" : ", ")}{(node.Wait > 0 ? $"zählt erst nach {node.Wait} Minuten" : "zählt noch nicht")}";
            return new(held, words.Describe(node), actual, join, held is null);
        }
        var open = !d.Inventoried && FromInventory.Contains(node.Field ?? "");
        return new(open ? null : Eval(node, d, [root]), words.Describe(node), open ? null : node.Field is "rule" or "ruleName" ? Memberships(d, words, root)
            : node.Field == "custom" && Guid.TryParse(node.Key, out var custom) && !HasField(custom, d, [root]) ? "Feld gibt es hier nicht" : words.Actual(node, node.Field == "tags" ? d with { Tags = AllTags(d, [root]) } : d, _now), join, open);
    }

    private string Memberships(DeviceFacts d, AssignmentWords words, Guid root)
    {
        var names = rules.Values.Where(r => r.PilotOf is null && r.Id != root && Member(d, "eq", r.Id.ToString(), [root])).Select(r => words.NameOf(r.Id)).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        return names.Count == 0 ? "in keiner anderen Zuweisung" : $"Mitglied von {string.Join(", ", names.Take(3))}{(names.Count > 3 ? $" und {names.Count - 3} weiteren" : "")}";
    }

    private bool Member(DeviceFacts d, string cmp, string value, HashSet<Guid> stack)
    {
        // Unbekannte Regel oder Ring (Regel A fragt B, B fragt A) = nicht Mitglied.
        var member = false;
        if (Guid.TryParse(value, out var id) && stack.Contains(id)) _rings++;
        else if (id != Guid.Empty && rules.TryGetValue(id, out var other))
        {
            if (_pilots.GetValueOrDefault(id) is { } pilot && pilot.Pilots?.Contains(d.Id) == true) other = pilot;
            if (!_memo.TryGetValue((id, d.Id), out member))
            {
                var inner = new HashSet<Guid>(stack) { id };
                var (missing, rings) = (_missing, _rings);
                _missing = null;
                member = Matches(other, d, inner);
                _missing = missing;
                if (rings == _rings) _memo[(id, d.Id)] = member;
            }
        }
        return cmp == "neq" ? !member : member;
    }

    /// <summary>
    /// „Name der Zuweisung“: Gerät ist Mitglied mindestens einer anderen Regel, deren Name passt.
    /// Verneinte Vergleiche: Mitglied keiner solchen Regel. „ist leer“ = in keiner anderen Regel.
    /// </summary>
    private bool RuleName(DeviceFacts d, string cmp, string value, HashSet<Guid> stack)
    {
        var (positive, negate) = Positive(cmp);
        var any = rules.Values.Where(r => r.PilotOf is null && !stack.Contains(r.Id) && Text(r.Name, positive, value))
            .Any(r => Member(d, "eq", r.Id.ToString(), stack));
        return negate ? !any : any;
    }

    /// <summary>Verneinten Vergleich in sein Gegenteil zerlegen.</summary>
    internal static (string Cmp, bool Negated) Positive(string cmp) => cmp switch
    {
        "neq" => ("eq", true), "notin" => ("in", true), "notcontains" => ("contains", true),
        "notstarts" => ("starts", true), "notends" => ("ends", true),
        "empty" => ("notempty", true), _ => (cmp, false),
    };

    private static bool Picked(Guid? actual, string cmp, string value)
    {
        var (positive, negate) = Positive(cmp);
        var hit = actual is { } id && AssignmentFilter.SplitValues(value).Any(v => Guid.TryParse(v, out var g) && g == id);
        return positive is "eq" or "in" && hit != negate;
    }

    private bool Custom(DeviceFacts d, string? key, string cmp, string value, HashSet<Guid> stack)
    {
        if (!Guid.TryParse(key, out var id) || customTypes is null || !customTypes.TryGetValue(id, out var type)) return false;
        var actual = HasField(id, d, stack) ? d.Custom?.GetValueOrDefault(id) : null;
        switch (type)
        {
            case "password":
                // Passwörter sind verschlüsselt und taugen nicht als Filter.
                return false;
            case "bool":
                // Nicht gesetzt zählt als „Nein“.
                return (actual == "true") == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
            case "number":
                if (cmp == "empty") return string.IsNullOrEmpty(actual);
                if (cmp == "notempty") return !string.IsNullOrEmpty(actual);
                if (!CustomFields.CustomFieldRules.TryNumber(actual, out var a) || !CustomFields.CustomFieldRules.TryNumber(value, out var b))
                    return cmp == "neq" && !string.IsNullOrEmpty(value);
                var c = a.CompareTo(b);
                return cmp switch { "eq" => c == 0, "neq" => c != 0, "gt" => c > 0, "ge" => c >= 0, "lt" => c < 0, "le" => c <= 0, _ => false };
            case "date":
                if (cmp == "empty") return string.IsNullOrEmpty(actual);
                if (cmp == "notempty") return !string.IsNullOrEmpty(actual);
                if (!CustomFields.CustomFieldRules.TryDate(actual, out var da) || !CustomFields.CustomFieldRules.TryDate(value, out var db))
                    return cmp == "neq" && !string.IsNullOrEmpty(value);
                var dc = da.CompareTo(db);
                return cmp switch { "eq" => dc == 0, "neq" => dc != 0, "gt" => dc > 0, "ge" => dc >= 0, "lt" => dc < 0, "le" => dc <= 0, _ => false };
            case "list" when actual?.Contains('\n') == true:
                // Mehrfachauswahl: Es genügt, wenn einer der gewählten Einträge passt.
                return Tags(actual.Split('\n'), cmp, value);
            default:
                return Text(actual, cmp, value);
        }
    }

    internal static bool Text(string? actual, string cmp, string value)
    {
        var a = (actual ?? "").Trim();
        return cmp switch
        {
            "eq" => a.Equals(value, StringComparison.OrdinalIgnoreCase),
            "neq" => !a.Equals(value, StringComparison.OrdinalIgnoreCase),
            "in" => AssignmentFilter.SplitValues(value).Any(v => a.Equals(v, StringComparison.OrdinalIgnoreCase)),
            "notin" => !AssignmentFilter.SplitValues(value).Any(v => a.Equals(v, StringComparison.OrdinalIgnoreCase)),
            "contains" => a.Contains(value, StringComparison.OrdinalIgnoreCase),
            "notcontains" => !a.Contains(value, StringComparison.OrdinalIgnoreCase),
            "starts" => a.StartsWith(value, StringComparison.OrdinalIgnoreCase),
            "notstarts" => !a.StartsWith(value, StringComparison.OrdinalIgnoreCase),
            "ends" => a.EndsWith(value, StringComparison.OrdinalIgnoreCase),
            "notends" => !a.EndsWith(value, StringComparison.OrdinalIgnoreCase),
            "empty" => a.Length == 0,
            "notempty" => a.Length > 0,
            _ => false,
        };
    }

    /// <summary>Listen (Anwendungen, Dienste): positive Vergleiche = mindestens ein Eintrag passt, „nicht“ = keiner passt.</summary>
    internal static bool List(IReadOnlyList<string> items, string cmp, string value) => cmp switch
    {
        "empty" => items.Count == 0,
        "notempty" => items.Count > 0,
        "neq" => !items.Any(i => Text(i, "eq", value)),
        "notin" => !items.Any(i => Text(i, "in", value)),
        "notcontains" => !items.Any(i => Text(i, "contains", value)),
        "notstarts" => !items.Any(i => Text(i, "starts", value)),
        "notends" => !items.Any(i => Text(i, "ends", value)),
        _ => items.Any(i => Text(i, cmp, value)),
    };

    internal static bool Tags(IReadOnlyList<string> tags, string cmp, string value) => cmp switch
    {
        "contains" => tags.Any(t => t.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)),
        "notcontains" => !tags.Any(t => t.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)),
        "in" => tags.Any(t => Text(t, "in", value)),
        "notin" => !tags.Any(t => Text(t, "in", value)),
        "empty" => tags.Count == 0,
        "notempty" => tags.Count > 0,
        _ => false,
    };

    /// <summary>Software mit Version: eine Anwendung, deren Name den Text enthält, erfüllt den Versionsvergleich.</summary>
    internal static bool SoftwareVersion(IReadOnlyList<(string Name, string? Version)> software, string cmp, string name, string? version)
    {
        var hits = software.Where(s => name.Length > 0 && s.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (cmp == "any") return hits.Count > 0;
        if (string.IsNullOrWhiteSpace(version)) return false;
        return hits.Any(s =>
        {
            if (string.IsNullOrWhiteSpace(s.Version)) return false;
            var c = CompareVersions(s.Version, version);
            return cmp switch { "eq" => c == 0, "neq" => c != 0, "ge" => c >= 0, "gt" => c > 0, "le" => c <= 0, "lt" => c < 0, _ => false };
        });
    }

    /// <summary>Vergleicht Versionen teilweise numerisch („10.0.2“ &gt; „9.12“, „1.2.0“ = „1.2“).</summary>
    public static int CompareVersions(string a, string b)
    {
        static string[] Parts(string v) => v.Trim().TrimStart('v', 'V').Split(['.', '-', '_', '+', ' '], StringSplitOptions.RemoveEmptyEntries);
        var pa = Parts(a);
        var pb = Parts(b);
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : "0";
            var y = i < pb.Length ? pb[i] : "0";
            int c;
            if (long.TryParse(x, out var nx) && long.TryParse(y, out var ny)) c = nx.CompareTo(ny);
            else c = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return Math.Sign(c);
        }
        return 0;
    }
}

/// <summary>Lädt Regeln und Gerätedaten aus der Datenbank für die Auswertung.</summary>
public static class AssignmentLoader
{
    public static async Task<Dictionary<Guid, RuleDefinition>> RulesAsync(BastionDbContext db, CancellationToken ct)
        => (await db.AssignmentRules.AsNoTracking().ToListAsync(ct)).ToDictionary(r => r.Id, RuleDefinition.From);

    /// <summary>Felder, nach denen die Regeln fragen.</summary>
    public static HashSet<string> UsedFields(IEnumerable<AssignmentRuleEntity> rules) => rules.SelectMany(r => AssignmentBranches.Of(r).Nodes).Select(n => n.Field).OfType<string>().ToHashSet();

    /// <summary>Geräte als <see cref="DeviceFacts"/>. Software und Dienste nur, wenn ein Filter sie braucht.</summary>
    /// <summary>Typen der eigenen Felder (Id → text, number, bool, list oder date).</summary>
    public static async Task<Dictionary<Guid, string>> CustomTypesAsync(BastionDbContext db, CancellationToken ct)
        => await db.CustomFields.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Type, ct);

    /// <summary>Eigene Felder, die es nur bei bestimmten Kunden, Standorten, Geräten, Tags oder Zuweisungen gibt.</summary>
    public static async Task<Dictionary<Guid, FieldLimit>> LimitsAsync(BastionDbContext db, CancellationToken ct)
        => (await db.CustomFields.AsNoTracking().Where(f => f.OnlyJson != null).ToListAsync(ct)).ToDictionary(f => f.Id, f => new FieldLimit(CustomFields.FieldReach.Of(f), CustomFields.CustomFieldRules.ForDevices(f), f.InheritTo.Count > 0 || !CustomFields.CustomFieldRules.ForDevices(f)));

    public static async Task<List<DeviceFacts>> DevicesAsync(BastionDbContext db, IQueryable<AgentEntity> agents, ISet<string> fields, CancellationToken ct)
    {
        var software = fields.Contains("software") || fields.Contains("softwareVersion");
        var services = fields.Contains("service");
        var roles = fields.Contains("role");
        var rows = await agents.AsNoTracking()
            .Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new
            {
                a.Id, a.IsLaptop, a.AdOu, a.Hostname, a.SystemHostname, a.LastInventoryUtc, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.OsDescription, a.Manufacturer, a.Model, a.Domain, a.Tags, a.Virtualization,
                a.SiteId, Site = a.Site != null ? a.Site.Name : null, CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null,
                Customer = a.Site != null ? a.Site.Customer!.Name : null,
                CustomerNumber = a.Site != null ? a.Site.Customer!.Number : null,
                CustomerTags = a.Site != null ? a.Site.Customer!.Tags : null, SiteTags = a.Site != null ? a.Site.Tags : null, Setup = a.Site != null && (a.Site.InSetup || a.Site.Customer!.InSetup),
                FromSite = a.Site != null ? a.Site.InheritedTags : null, FromCustomer = a.Site != null ? a.Site.Customer!.InheritedTags : null,
                SoftwareJson = software ? a.SoftwareJson : null,
                ServicesJson = services ? a.ServicesJson : null,
                RolesJson = roles ? a.RolesJson : null,
            })
            .ToListAsync(ct);
        var own = fields.Contains("custom") ? await CustomValues.LoadAsync(db, rows.SelectMany(r => new[] { r.Id, r.CustomerId, r.SiteId }), ct) : null;
        var (more, holds) = await ConditionLoader.LoadAsync(db, agents, fields, ct);
        return rows.Select(a => new DeviceFacts(
            a.Id, a.Hostname,
            ClassesOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride),
            a.OsDescription, a.Manufacturer, a.Model, a.Domain, Customers.TagInheritance.Join(a.Tags, a.FromSite, a.FromCustomer), a.CustomerId, a.Customer, a.SiteId, a.Site,
            ParseSoftware(a.SoftwareJson), ParseServices(a.ServicesJson), ParseRoles(a.RolesJson),
            a.IsLaptop is { } laptop ? laptop && AgentEntity.TypeOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride) != NetworkDeviceKinds.AgentClass : null, a.AdOu, own?.Of(a.Id, a.CustomerId, a.SiteId, CustomFields.CustomFieldRules.KindOf(new AgentEntity { OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride })),
            a.CustomerNumber, a.CustomerTags, ComputerName: a.SystemHostname, Inventoried: a.LastInventoryUtc is not null, SiteTags: Customers.TagInheritance.Join(a.SiteTags, a.FromCustomer), Virtualization: a.Virtualization, Armed: !a.Setup,
            More: more?.GetValueOrDefault(a.Id), Holds: holds?.GetValueOrDefault(a.Id))).ToList();
    }

    /// <summary>Netzwerkgeräte als <see cref="DeviceFacts"/> (ab 0.66.0). Nur für die Vorschau der Regeln: Was einen Agent braucht, bekommt sie nie zu sehen.</summary>
    public static async Task<List<DeviceFacts>> NetworkAsync(BastionDbContext db, IQueryable<NetworkDeviceEntity> devices, ISet<string> fields, CancellationToken ct)
    {
        var rows = await devices.AsNoTracking().Include(d => d.Customer).Include(d => d.Site).ToListAsync(ct);
        var own = fields.Contains("custom") ? await CustomValues.LoadAsync(db, rows.SelectMany(r => new[] { r.Id, r.CustomerId, r.SiteId }), ct) : null;
        return rows.Select(d =>
        {
            var data = NetworkDeviceData.Parse(d.DataJson);
            var router = data?.Tr064;
            return new DeviceFacts(d.Id, d.Name, [NetworkDeviceKinds.Class], "", router?.Manufacturer, router?.Model ?? data?.Ssh?.Model, null, Customers.TagInheritance.Join(d.Tags, d.Site?.InheritedTags, d.Customer?.InheritedTags), d.CustomerId, d.Customer?.Name, d.SiteId, d.Site?.Name,
                [], [], null, d.Kind == "notebook", null, own?.Of(d.Id, d.CustomerId, d.SiteId, "network"), d.Customer?.Number, d.Customer?.Tags, NetworkDeviceKinds.Find(d.Kind).Key, SiteTags: Customers.TagInheritance.Join(d.Site?.Tags, d.Customer?.InheritedTags), Armed: d is { Customer.InSetup: false, Site: null or { InSetup: false } });
        }).ToList();
    }

    /// <summary>Eigene Felder: Werte am Gerät, an seinem Kunden und an seinem Standort.</summary>
    private sealed class CustomValues
    {
        private List<CustomFieldEntity> _fields = [];
        private Dictionary<(Guid Target, Guid Field), string> _values = [];
        private IReadOnlyDictionary<Guid, string> _users = new Dictionary<Guid, string>();

        public static async Task<CustomValues> LoadAsync(BastionDbContext db, IEnumerable<Guid?> targets, CancellationToken ct)
        {
            var ids = targets.OfType<Guid>().Distinct().ToList();
            var fields = await db.CustomFields.AsNoTracking().ToListAsync(ct);
            return new()
            {
                _fields = fields,
                _values = await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.TargetId)).ToDictionaryAsync(v => (v.TargetId, v.FieldId), v => v.Value, ct),
                _users = fields.Any(f => f.Type == "user") ? await CustomFields.CustomFieldService.UsersAsync(db, ct) : new Dictionary<Guid, string>(),
            };
        }

        /// <summary>Was an diesem Gerät gilt. Felder für andere Gerätearten fehlen, wie nicht festgelegt.</summary>
        public IReadOnlyDictionary<Guid, string> Of(Guid id, Guid? customer, Guid? site, string kind)
        {
            var map = new Dictionary<Guid, string>();
            foreach (var f in _fields.Where(f => CustomFields.CustomFieldRules.AppliesTo(f, kind)))
            {
                string? At(Guid? target) => target is { } t ? _values.GetValueOrDefault((t, f.Id)) : null;
                if (CustomFields.CustomFieldRules.ValueFor(f, kind, At(id), At(site), At(customer)) is not { Length: > 0 } value) continue;
                // Verglichen wird mit dem, was in der Auswahl steht, also dem Namen.
                map[f.Id] = f.Type == "user" ? CustomFields.CustomFieldRules.Display(f, value, _users) : value;
            }
            return map;
        }
    }

    internal static IReadOnlyList<(string, string?)> ParseSoftware(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return (JsonSerializer.Deserialize<List<SoftwareDto>>(json, JsonSerializerOptions.Web) ?? []).Select(s => (s.Name, s.Version)).ToList(); }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// Geräteklassen für Zuweisungen: Linux-Geräte (dazu zählt FreeBSD, etwa die OPNsense) sind zusätzlich Server, Workstation oder Netzwerkgerät mit Agent, damit „Linux und Server“ nur Linux-Server
    /// trifft (ab 0.59.0). Was davon, bestimmt wie überall der Gerätetyp. Ein Mac ist nur Mac.
    /// </summary>
    internal static IReadOnlyList<string> ClassesOf(string? platform, string? type, string? typeOverride)
    {
        if (platform == "macos") return ["Mac"];
        List<string> classes = platform is "linux" or "freebsd" ? ["Linux"] : [];
        if (AgentEntity.TypeOf(platform, type, typeOverride) is { } kind) classes.Add(kind);
        return classes;
    }

    /// <summary>Rollen mit internem Namen und Anzeigenamen, damit beides als Filterwert passt.</summary>
    internal static IReadOnlyList<string> ParseRoles(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<RoleDto>>(json, JsonSerializerOptions.Web) ?? [])
                .SelectMany(r => new[] { r.Name, r.DisplayName }).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        }
        catch (JsonException) { return []; }
    }

    internal static IReadOnlyList<string> ParseServices(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<ServiceDto>>(json, JsonSerializerOptions.Web) ?? [])
                .SelectMany(s => new[] { s.Name, s.DisplayName }).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        }
        catch (JsonException) { return []; }
    }
}
