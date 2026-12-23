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
    string? CustomerNumber = null, IReadOnlyList<string>? CustomerTags = null, string? Category = null)
{
    public bool IsVirtual => AssignmentEvaluator.LooksVirtual(Manufacturer, Model);
}

/// <summary>Regel in ausgewerteter Form.</summary>
public sealed record RuleDefinition(Guid Id, string Name, bool AllCustomers, IReadOnlySet<Guid> CustomerIds, IReadOnlySet<Guid> SiteIds, FilterNode Filter)
{
    public static RuleDefinition From(AssignmentRuleEntity r) => new(r.Id, r.Name, r.AllCustomers,
        r.CustomerIds.ToHashSet(), r.SiteIds.ToHashSet(), AssignmentFilter.Parse(r.FilterJson));
}

/// <summary>
/// Wertet Zuweisungs-Regeln gegen Geräte aus (ab 0.28.0). Leere Gruppen zählen nicht mit; eine Regel
/// ganz ohne Bedingungen trifft alle Geräte in ihrem Kunden- und Standortbereich.
/// </summary>
public sealed class AssignmentEvaluator(IReadOnlyDictionary<Guid, RuleDefinition> rules, IReadOnlyDictionary<Guid, string>? customTypes = null)
{
    private readonly Dictionary<(Guid Rule, Guid Device), bool> _memo = [];

    public bool Matches(RuleDefinition rule, DeviceFacts device) => Matches(rule, device, []);

    private bool Matches(RuleDefinition rule, DeviceFacts device, HashSet<Guid> stack)
    {
        if (!InScope(rule, device)) return false;
        return Eval(rule.Filter, device, stack.Count == 0 ? [rule.Id] : stack) ?? true;
    }

    public static bool InScope(RuleDefinition rule, DeviceFacts d)
        => rule.AllCustomers || (d.CustomerId is { } c && rule.CustomerIds.Contains(c) && (rule.SiteIds.Count == 0 || (d.SiteId is { } s && rule.SiteIds.Contains(s))));

    /// <summary>Null = Gruppe ohne Bedingungen (neutral).</summary>
    private bool? Eval(FilterNode node, DeviceFacts d, HashSet<Guid> stack)
    {
        if (node.IsGroup)
        {
            var results = node.Items!.Select(i => Eval(i, d, stack)).Where(r => r is not null).Select(r => r!.Value).ToList();
            if (results.Count == 0) return null;
            return node.Op == "or" ? results.Any(r => r) : results.All(r => r);
        }
        var field = AssignmentFilter.Find(node.Field);
        if (field is null) return false;
        var cmp = node.Cmp ?? "eq";
        var value = node.Value ?? "";
        return field.Key switch
        {
            "name" => Text(d.Name, cmp, value),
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
            "software" => List(d.Software.Select(s => s.Name).ToList(), cmp, value),
            "service" => List(d.Services, cmp, value),
            "role" => List(d.Roles ?? [], cmp, value),
            "laptop" => d.IsLaptop is { } l && l == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase),
            "ou" => Text(d.AdOu, cmp, value),
            "ruleName" => RuleName(d, cmp, value, stack),
            "custom" => Custom(d, node.Key, cmp, value),
            "tags" => Tags(d.Tags, cmp, value),
            "softwareVersion" => SoftwareVersion(d.Software, cmp, value, node.Version),
            "rule" => Member(d, cmp, value, stack),
            _ => false,
        };
    }

    private bool Member(DeviceFacts d, string cmp, string value, HashSet<Guid> stack)
    {
        // Unbekannte Regel oder Ring (Regel A fragt B, B fragt A) = nicht Mitglied.
        var member = false;
        if (Guid.TryParse(value, out var id) && rules.TryGetValue(id, out var other) && !stack.Contains(id))
        {
            if (!_memo.TryGetValue((id, d.Id), out member))
            {
                var inner = new HashSet<Guid>(stack) { id };
                member = Matches(other, d, inner);
                _memo[(id, d.Id)] = member;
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
        var any = rules.Values.Where(r => !stack.Contains(r.Id) && Text(r.Name, positive, value))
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

    private bool Custom(DeviceFacts d, string? key, string cmp, string value)
    {
        if (!Guid.TryParse(key, out var id) || customTypes is null || !customTypes.TryGetValue(id, out var type)) return false;
        var actual = d.Custom?.GetValueOrDefault(id);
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

    private static readonly string[] VirtualMarkers =
        ["virtual machine", "vmware", "virtualbox", "innotek", "qemu", "kvm", "xen", "bochs", "parallels", "hvm domu", "bhyve", "openstack", "cloud hypervisor"];

    /// <summary>Virtuelle Maschine am Hersteller oder Modell erkennen (z. B. Hyper-V meldet „Virtual Machine“).</summary>
    public static bool LooksVirtual(string? manufacturer, string? model)
    {
        var s = $"{manufacturer} {model}".ToLowerInvariant();
        return VirtualMarkers.Any(s.Contains);
    }
}

/// <summary>Lädt Regeln und Gerätedaten aus der Datenbank für die Auswertung.</summary>
public static class AssignmentLoader
{
    public static async Task<Dictionary<Guid, RuleDefinition>> RulesAsync(BastionDbContext db, CancellationToken ct)
        => (await db.AssignmentRules.AsNoTracking().ToListAsync(ct)).ToDictionary(r => r.Id, RuleDefinition.From);

    /// <summary>Felder, die die Regeln (samt den Regeln, auf die sie verweisen) brauchen.</summary>
    public static HashSet<string> UsedFields(IEnumerable<RuleDefinition> rules)
        => rules.SelectMany(r => r.Filter.Descendants()).Where(n => !n.IsGroup && n.Field is not null).Select(n => n.Field!).ToHashSet();

    /// <summary>Geräte als <see cref="DeviceFacts"/>. Software und Dienste nur, wenn ein Filter sie braucht.</summary>
    /// <summary>Typen der eigenen Felder (Id → text, number, bool, list oder date).</summary>
    public static async Task<Dictionary<Guid, string>> CustomTypesAsync(BastionDbContext db, CancellationToken ct)
        => await db.CustomFields.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Type, ct);

    public static async Task<List<DeviceFacts>> DevicesAsync(BastionDbContext db, IQueryable<AgentEntity> agents, ISet<string> fields, CancellationToken ct)
    {
        var software = fields.Contains("software") || fields.Contains("softwareVersion");
        var services = fields.Contains("service");
        var roles = fields.Contains("role");
        var rows = await agents.AsNoTracking()
            .Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new
            {
                a.Id, a.IsLaptop, a.AdOu, a.Hostname, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.OsDescription, a.Manufacturer, a.Model, a.Domain, a.Tags,
                a.SiteId, Site = a.Site != null ? a.Site.Name : null, CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null,
                Customer = a.Site != null ? a.Site.Customer!.Name : null,
                CustomerNumber = a.Site != null ? a.Site.Customer!.Number : null,
                CustomerTags = a.Site != null ? a.Site.Customer!.Tags : null,
                SoftwareJson = software ? a.SoftwareJson : null,
                ServicesJson = services ? a.ServicesJson : null,
                RolesJson = roles ? a.RolesJson : null,
            })
            .ToListAsync(ct);
        var own = fields.Contains("custom") ? await CustomValues.LoadAsync(db, rows.SelectMany(r => new[] { r.Id, r.CustomerId, r.SiteId }), ct) : null;
        return rows.Select(a => new DeviceFacts(
            a.Id, a.Hostname,
            ClassesOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride),
            a.OsDescription, a.Manufacturer, a.Model, a.Domain, a.Tags, a.CustomerId, a.Customer, a.SiteId, a.Site,
            ParseSoftware(a.SoftwareJson), ParseServices(a.ServicesJson), ParseRoles(a.RolesJson),
            a.IsLaptop, a.AdOu, own?.Of(a.Id, a.CustomerId, a.SiteId, a.OsPlatform),
            a.CustomerNumber, a.CustomerTags)).ToList();
    }

    /// <summary>Netzwerkgeräte als <see cref="DeviceFacts"/> (ab 0.66.0). Nur für die Vorschau der Regeln: Was einen Agent braucht, bekommt sie nie zu sehen.</summary>
    public static async Task<List<DeviceFacts>> NetworkAsync(BastionDbContext db, IQueryable<NetworkDeviceEntity> devices, ISet<string> fields, CancellationToken ct)
    {
        var rows = await devices.AsNoTracking().Include(d => d.Customer).Include(d => d.Site).ToListAsync(ct);
        var own = fields.Contains("custom") ? await CustomValues.LoadAsync(db, rows.SelectMany(r => new[] { r.Id, r.CustomerId, r.SiteId }), ct) : null;
        return rows.Select(d =>
        {
            var router = NetworkDeviceData.Parse(d.DataJson)?.Tr064;
            return new DeviceFacts(d.Id, d.Name, [NetworkDeviceKinds.Class], "", router?.Manufacturer, router?.Model, null, d.Tags, d.CustomerId, d.Customer?.Name, d.SiteId, d.Site?.Name,
                [], [], null, d.Kind == "notebook", null, own?.Of(d.Id, d.CustomerId, d.SiteId, NetworkDeviceKinds.Platform), d.Customer?.Number, d.Customer?.Tags, NetworkDeviceKinds.Find(d.Kind).Label);
        }).ToList();
    }

    /// <summary>Eigene Felder: Werte am Gerät, an seinem Kunden und an seinem Standort.</summary>
    private sealed class CustomValues
    {
        private Dictionary<Guid, string> _defaults = [], _platformOnly = [];
        private Dictionary<Guid, List<(Guid Field, string Value)>> _values = [];

        public static async Task<CustomValues> LoadAsync(BastionDbContext db, IEnumerable<Guid?> targets, CancellationToken ct)
        {
            var ids = targets.OfType<Guid>().Distinct().ToList();
            var all = await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.TargetId)).Select(v => new { v.FieldId, v.TargetId, v.Value }).ToListAsync(ct);
            return new()
            {
                _defaults = await db.CustomFields.AsNoTracking().Where(f => f.DefaultValue != "").ToDictionaryAsync(f => f.Id, f => f.DefaultValue, ct),
                // Gerätefelder nur für eine Plattform gelten auf anderen Plattformen nicht (wie nicht festgelegt).
                _platformOnly = await db.CustomFields.AsNoTracking().Where(f => f.Target == "device" && f.Platform != "all" && f.Platform != "").ToDictionaryAsync(f => f.Id, f => f.Platform, ct),
                _values = all.GroupBy(v => v.TargetId).ToDictionary(g => g.Key, g => g.Select(v => (v.FieldId, v.Value)).ToList()),
            };
        }

        /// <summary>Standardwert, dann Kunde, Standort, Gerät: der genauere Wert gewinnt.</summary>
        public IReadOnlyDictionary<Guid, string> Of(Guid id, Guid? customer, Guid? site, string platform)
        {
            var map = new Dictionary<Guid, string>(_defaults);
            foreach (var target in new[] { customer, site, id })
                if (target is { } t && _values.TryGetValue(t, out var list))
                    foreach (var (f, v) in list) map[f] = v;
            foreach (var (f, only) in _platformOnly)
                if (!string.Equals(only, platform, StringComparison.OrdinalIgnoreCase)) map.Remove(f);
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
    /// Geräteklassen für Zuweisungen: Linux-Geräte sind zusätzlich Server oder Workstation, damit „Linux und Server“ nur Linux-Server
    /// trifft (ab 0.59.0). Welches von beiden, bestimmt wie überall der Gerätetyp. Ein Mac ist nur Mac.
    /// </summary>
    internal static IReadOnlyList<string> ClassesOf(string? platform, string? type, string? typeOverride)
    {
        if (platform == "macos") return ["Mac"];
        var kind = new AgentEntity { OsPlatform = platform ?? "", DeviceType = type, DeviceTypeOverride = typeOverride }.EffectiveDeviceType;
        return (platform, kind) switch { ("linux", { } k) => ["Linux", k], ("linux", null) => ["Linux"], (_, { } k) => [k], _ => [] };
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
