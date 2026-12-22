using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Was eine Regel über ein Gerät wissen muss.</summary>
public sealed record DeviceFacts(
    Guid Id, string Name, string? Class, string Os, string? Manufacturer, string? Model, string? Domain,
    IReadOnlyList<string> Tags, Guid? CustomerId, string? Customer, Guid? SiteId, string? Site,
    IReadOnlyList<(string Name, string? Version)> Software, IReadOnlyList<string> Services, IReadOnlyList<string>? Roles = null)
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
public sealed class AssignmentEvaluator(IReadOnlyDictionary<Guid, RuleDefinition> rules)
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
            "class" => Text(d.Class, cmp, value),
            "os" => Text(d.Os, cmp, value),
            "manufacturer" => Text(d.Manufacturer, cmp, value),
            "model" => Text(d.Model, cmp, value),
            "domain" => Text(d.Domain, cmp, value),
            "id" => Text(d.Id.ToString(), cmp, value),
            "customer" => Text(d.Customer, cmp, value),
            "site" => Text(d.Site, cmp, value),
            "vm" => d.IsVirtual == !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase),
            "software" => List(d.Software.Select(s => s.Name).ToList(), cmp, value),
            "service" => List(d.Services, cmp, value),
            "role" => List(d.Roles ?? [], cmp, value),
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
    public static async Task<List<DeviceFacts>> DevicesAsync(IQueryable<AgentEntity> agents, ISet<string> fields, CancellationToken ct)
    {
        var software = fields.Contains("software") || fields.Contains("softwareVersion");
        var services = fields.Contains("service");
        var roles = fields.Contains("role");
        var rows = await agents.AsNoTracking()
            .Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new
            {
                a.Id, a.Hostname, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.OsDescription, a.Manufacturer, a.Model, a.Domain, a.Tags,
                a.SiteId, Site = a.Site != null ? a.Site.Name : null, CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null,
                Customer = a.Site != null ? a.Site.Customer!.Name : null,
                SoftwareJson = software ? a.SoftwareJson : null,
                ServicesJson = services ? a.ServicesJson : null,
                RolesJson = roles ? a.RolesJson : null,
            })
            .ToListAsync(ct);
        return rows.Select(a => new DeviceFacts(
            a.Id, a.Hostname,
            new AgentEntity { OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride }.EffectiveDeviceType,
            a.OsDescription, a.Manufacturer, a.Model, a.Domain, a.Tags, a.CustomerId, a.Customer, a.SiteId, a.Site,
            ParseSoftware(a.SoftwareJson), ParseServices(a.ServicesJson), ParseRoles(a.RolesJson))).ToList();
    }

    internal static IReadOnlyList<(string, string?)> ParseSoftware(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return (JsonSerializer.Deserialize<List<SoftwareDto>>(json, JsonSerializerOptions.Web) ?? []).Select(s => (s.Name, s.Version)).ToList(); }
        catch (JsonException) { return []; }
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
