using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Sharing;

/// <summary>Übersetzt Kennungen in Namen und zurück, damit etwas aus einem Bastion auch in einem anderen passt.</summary>
public sealed class PortableNames
{
    /// <summary>Steht dort, wo beim Teilen etwas herausgenommen wurde. Trifft auf kein Gerät zu.</summary>
    public const string Blank = "(bitte eintragen)";
    /// <summary>Bedingungen, deren Wert einen Kunden, ein Gerät oder eine Person verrät.</summary>
    private static readonly HashSet<string> Hidden = ["id", "name", "computerName", "customer", "customerNumber", "customerTags", "site", "siteTags", "domain", "ou", "lastUser", "user", "admin", "adGroup", "ip", "gateway", "dns", "publicIp", "wifi"];

    private readonly Dictionary<string, List<(string Value, string Label)>> _kinds = [];

    public static async Task<PortableNames> LoadAsync(BastionDbContext db, CancellationToken ct)
    {
        var x = new PortableNames();
        async Task Add(string kind, IQueryable<Row> rows) => x._kinds[kind] = [.. (await rows.ToListAsync(ct)).Select(r => (r.Id.ToString(), r.Name))];
        await Add("customer", db.Customers.AsNoTracking().Select(c => new Row(c.Id, c.Name)));
        await Add("site", db.Sites.AsNoTracking().Select(s => new Row(s.Id, s.Customer!.Name + " / " + s.Name)));
        await Add("agent", db.Agents.AsNoTracking().Select(a => new Row(a.Id, a.Hostname)));
        await Add("network", db.NetworkDevices.AsNoTracking().Select(a => new Row(a.Id, a.Name)));
        await Add("rule", db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).Select(r => new Row(r.Id, r.Name)));
        await Add("field", db.CustomFields.AsNoTracking().Where(f => f.Type != "password").Select(f => new Row(f.Id, f.Name)));
        await Add("job", db.Jobs.AsNoTracking().Select(j => new Row(j.Id, j.Name)));
        await Add("script", db.Scripts.AsNoTracking().Select(j => new Row(j.Id, j.Name)));
        await Add("workflow", db.Workflows.AsNoTracking().Where(w => w.Kind == WorkflowEntity.Whole).Select(j => new Row(j.Id, j.Name)));
        await Add("block", db.Workflows.AsNoTracking().Where(w => w.Kind == WorkflowEntity.Block).Select(j => new Row(j.Id, j.Name)));
        await Add("checkpackage", db.CheckPackages.AsNoTracking().Select(j => new Row(j.Id, j.Name)));
        await Add("snmp", db.SnmpTemplates.AsNoTracking().Select(j => new Row(j.Id, j.Name)));
        await Add("programs", db.PackageConfigs.AsNoTracking().Select(j => new Row(j.Id, j.Name)));
        await Add("patch", db.PatchPolicies.AsNoTracking().Select(j => new Row(j.Id, j.Name)));
        await Add("role", db.Roles.AsNoTracking().Select(j => new Row(j.Id, j.Name)));
        await Add("user", db.Users.AsNoTracking().Select(j => new Row(j.Id, j.Username)));
        x._kinds["device"] = [.. x._kinds["agent"], .. x._kinds["network"]];
        x._kinds["category"] = [.. NetworkDeviceKinds.All.Select(k => (k.Key, k.Label))];
        return x;
    }
    private sealed record Row(Guid Id, string Name);

    private readonly Dictionary<string, string> _alias = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Etwas, das gerade aus derselben Datei kam und hier vielleicht anders heißt.</summary>
    public void Alias(string kind, string name, string id) => _alias[$"{kind}|{name.Trim()}"] = id;

    /// <summary>Alle Namen von Kunden, Standorten, Geräten und Benutzern, die nicht hinausdürfen.</summary>
    public IReadOnlySet<string> Private() => new HashSet<string>(new[] { "customer", "site", "device", "user" }.SelectMany(k => _kinds[k]).SelectMany(x => x.Label.Split(" / ")).Where(n => n.Trim().Length > 0).Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
    /// <summary>Kennung von einem Kunden, Standort, Gerät, Benutzer oder einer Rolle.</summary>
    public bool IsPrivateId(string id) => new[] { "customer", "site", "device", "user", "role" }.Any(k => Of(k, id) is not null);

    public string? Of(string kind, string? value) => _kinds.GetValueOrDefault(kind)?.FirstOrDefault(x => string.Equals(x.Value, value, StringComparison.OrdinalIgnoreCase)).Label;
    /// <summary>null = gibt es nicht oder mehrmals.</summary>
    public string? Find(string kind, string? name) => string.IsNullOrWhiteSpace(name) ? null : _alias.TryGetValue($"{kind}|{name.Trim()}", out var just) ? just : _kinds.GetValueOrDefault(kind)?.Where(x => string.Equals(x.Label, name.Trim(), StringComparison.OrdinalIgnoreCase)).Take(2).ToList() is [var only] ? only.Value : null;

    private static string? KindOf(FilterNode n) => n.Field switch { "devicePick" => "device", "customerPick" => "customer", "sitePick" => "site", "rule" => "rule", "category" => "category", "job" => "job", "script" => "script", _ => null };

    /// <summary>Kennungen werden zu Namen. Beim Teilen verschwindet, was Kunden, Geräte oder Personen nennt.</summary>
    /// <returns>Was herausgenommen wurde.</returns>
    public List<string> Out(FilterNode? node, bool share)
    {
        List<string> gone = [];
        foreach (var n in node?.Descendants() ?? [])
        {
            if (n.IsGroup) continue;
            if (n.Field == "custom") n.Key = Of("field", n.Key) ?? Blank;
            var kind = KindOf(n);
            if (share && (kind is "device" or "customer" or "site" || n.Field is { } f && Hidden.Contains(f)) && !string.IsNullOrEmpty(n.Value)) { gone.Add(n.Value); n.Value = kind is null ? Blank : "[]"; }
            else if (kind is not null) n.Value = JsonSerializer.Serialize(AssignmentFilter.SplitValues(n.Value).Select(v => Of(kind, v)).OfType<string>(), JsonSerializerOptions.Web);
        }
        return gone;
    }

    /// <summary>Namen werden wieder zu Kennungen.</summary>
    /// <returns>Was es hier nicht gibt.</returns>
    public List<string> In(FilterNode? node)
    {
        List<string> missing = [];
        foreach (var n in node?.Descendants() ?? [])
        {
            if (n.IsGroup) continue;
            if (n.Field == "custom")
            {
                var name = n.Key;
                if ((n.Key = Find("field", name)) is null) { missing.Add($"Eigenes Feld „{name}“"); n.Key = Guid.Empty.ToString(); }
            }
            if (n.Value == Blank) missing.Add("Eine Bedingung, deren Wert beim Teilen herausgenommen wurde");
            if (KindOf(n) is not { } kind) continue;
            List<string> values;
            try { values = JsonSerializer.Deserialize<List<string>>(n.Value ?? "[]") ?? []; } catch (JsonException) { values = []; }
            List<string> ids = [];
            foreach (var v in values) if (Find(kind, v) is { } id) ids.Add(id); else missing.Add($"„{v}“ in einer Bedingung");
            if (values.Count == 0) missing.Add("Eine Bedingung, deren Wert beim Teilen herausgenommen wurde");
            n.Value = ids.Count > 0 ? string.Join(", ", ids) : Guid.Empty.ToString();
        }
        return missing;
    }
}
