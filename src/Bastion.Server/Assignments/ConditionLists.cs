using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Bastion.Server.Assignments;

/// <summary>Was die Bedingungen in Zuweisungen und Check-Paketen zur Auswahl anbieten, nur aus dem, was der Benutzer sehen darf.</summary>
public sealed class ConditionLists(BastionDbContext db, UserAccess userAccess, IMemoryCache cache, Library.ScriptIndex scripts)
{
    public const int MaxPicks = 20000;

    public sealed record Place(Guid Id, string Name);
    public sealed record Device(Guid Id, string Name, string? Sub);
    public sealed record Customer(Guid Id, string Name, string? Number, IReadOnlyList<Place> Sites);
    public sealed record Rule(Guid Id, string Name, bool Active);
    public sealed record Field(Guid Id, string Name, string Type, IReadOnlyList<string> Options);
    public sealed record Script(Guid Id, string Name);
    public sealed record Options(IReadOnlyList<Customer> Customers, IReadOnlyList<Device> Devices, IReadOnlyList<Rule> Rules, IReadOnlyList<Field> CustomFields, IReadOnlyList<string> Tags, IReadOnlyList<Script> Scripts);

    /// <param name="except">Diese Zuweisung steht nicht zur Auswahl, null = alle.</param>
    /// <param name="network">Auch Netzwerkgeräte anbieten.</param>
    public async Task<Options> LoadAsync(Guid? except, EffectiveAccess access, CancellationToken ct, bool network = true)
    {
        var visible = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var others = NetworkDeviceService.Filter(db.NetworkDevices, access).AsNoTracking();
        if (!network) others = others.Where(d => false);
        var devices = (await visible.OrderBy(a => a.Hostname).ThenBy(a => a.Id).Select(a => new { a.Id, Name = a.Hostname, Sub = a.Site == null ? null : a.Site.Customer!.Name }).Take(MaxPicks).ToListAsync(ct))
            .Concat(await others.OrderBy(d => d.Name).ThenBy(d => d.Id).Select(d => new { d.Id, d.Name, Sub = d.Customer == null ? null : d.Customer.Name }).Take(MaxPicks).ToListAsync(ct));
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, c.Number, Sites = c.Sites.OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToList() }).ToListAsync(ct);
        var rules = await db.AssignmentRules.AsNoTracking().Where(r => r.Id != except && r.PilotOf == null).OrderBy(r => r.Name).Select(r => new { r.Id, r.Name, r.Active }).ToListAsync(ct);
        var fields = await db.CustomFields.AsNoTracking().Where(f => f.Type != "password").OrderBy(f => f.Name).Select(f => new { f.Id, f.Name, f.Type, f.Options }).ToListAsync(ct);
        return new(
            // Die Nummer gehört zu den Kundendaten.
            [.. customers.Select(c => new Customer(c.Id, c.Name, access.Has(Permissions.CustomersView, c.Id) ? c.Number : null, [.. c.Sites.Select(s => new Place(s.Id, s.Name))]))],
            [.. devices.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new Device(d.Id, d.Name, d.Sub))],
            [.. rules.Select(r => new Rule(r.Id, r.Name, r.Active))],
            [.. fields.Select(f => new Field(f.Id, f.Name, f.Type, f.Options))],
            await TagEndpoints.WithOfferedAsync(db, access, await TagInheritance.NamesAsync(db, visible, others, ct), ct),
            [.. scripts.All.Where(s => ConditionGuard.Unusable(s) is null).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new Script(s.Id, s.Name))]);
    }

    private static readonly HashSet<string> SuggestFields =
        ["id", "name", "os", "manufacturer", "model", "domain", "ou", "tags", "customer", "customerNumber", "customerTags", "site", "software", "softwareVersion", "service", "role", "ruleName", "custom"];

    /// <summary>Ob es zu diesem Feld Vorschläge aus dem Inventar gibt.</summary>
    public static bool Suggests(string field) => SuggestFields.Contains(field) || AssignmentFilter.Find(field) is { Lazy: true, Kind: FieldKind.Text or FieldKind.List or FieldKind.Build or FieldKind.Used or FieldKind.Port };

    /// <summary>
    /// Vorschläge beim Tippen: Werte des Felds aus den Geräten, die der Benutzer sehen darf. Treffer am Anfang zuerst.
    /// Die Werteliste wird pro Benutzer und Feld zwei Minuten zwischengespeichert.
    /// </summary>
    public async Task<IReadOnlyList<string>> SuggestAsync(string? field, string? key, string? q, CancellationToken ct)
    {
        if (field is null || !Suggests(field)) return [];
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView)) return [];
        var cacheKey = $"asg-suggest:{userAccess.UserId}:{field}:{key}";
        var values = await cache.GetOrCreateAsync(cacheKey, async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            return await ValuesAsync(field, key, access, ct);
        }) ?? [];
        var t = (q ?? "").Trim();
        // Bei „ist eines von“ zählt nur der Teil nach dem letzten Komma.
        if (t.Contains(',')) t = t[(t.LastIndexOf(',') + 1)..].Trim();
        var hits = t.Length == 0 ? values.Take(50)
            : values.Where(v => v.StartsWith(t, StringComparison.OrdinalIgnoreCase))
                .Concat(values.Where(v => !v.StartsWith(t, StringComparison.OrdinalIgnoreCase) && v.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .Take(50);
        return [.. hits];
    }

    private async Task<List<string>> ValuesAsync(string field, string? key, EffectiveAccess access, CancellationToken ct)
    {
        static List<string> D(IEnumerable<string?> v) => v.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(5000).ToList();
        if (field == "ruleName") return D(await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).Select(r => r.Name).ToListAsync(ct));
        if (field == "custom")
        {
            if (!Guid.TryParse(key, out var fid)) return [];
            var f = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fid, ct);
            if (f is null || f.Type == "password") return [];
            if (f.Type == "list") return f.Options;
            if (f.Type == "user") return D((await CustomFields.CustomFieldService.UsersAsync(db, ct)).Values);
            var used = await db.CustomFieldValues.AsNoTracking().Where(v => v.FieldId == fid).Select(v => v.Value).Distinct().OrderBy(v => v).Take(5000).ToListAsync(ct);
            return D(used.Append(f.DefaultValue).Select(v => v.Length == 0 ? v : CustomFields.CustomFieldRules.Display(f, v)));
        }
        if (field is "customerNumber" or "customerTags")
        {
            var customers = await UserAccess.FilterCustomers(db.Customers, access, Permissions.CustomersView).AsNoTracking()
                .Select(c => new { c.Number, c.Tags }).ToListAsync(ct);
            return field == "customerNumber" ? D(customers.Select(c => c.Number)) : D(await TagEndpoints.WithOfferedAsync(db, access, customers.SelectMany(c => c.Tags), ct));
        }
        var agents = UserAccess.FilterDevices(db.Agents, access, Permissions.DevicesView);
        var devices = await AssignmentLoader.DevicesAsync(db, agents, new HashSet<string> { field }, ct);
        devices.AddRange(await AssignmentLoader.NetworkAsync(db, NetworkDeviceService.Filter(db.NetworkDevices, access), new HashSet<string> { field }, ct));
        return field switch
        {
            "name" => D(devices.Select(d => d.Name)),
            "os" => D(devices.Select(d => d.Os)),
            "manufacturer" => D(devices.Select(d => d.Manufacturer)),
            "model" => D(devices.Select(d => d.Model)),
            "domain" => D(devices.Select(d => d.Domain)),
            "ou" => D(devices.Select(d => d.AdOu)),
            "tags" => D(await TagEndpoints.WithOfferedAsync(db, access, devices.SelectMany(d => d.Tags), ct)),
            "customer" => D(devices.Select(d => d.Customer)),
            "site" => D(devices.Select(d => d.Site)),
            "software" or "softwareVersion" => D(devices.SelectMany(d => d.Software).Select(s => s.Name)),
            "service" => D(devices.SelectMany(d => d.Services)),
            "role" => D(devices.SelectMany(d => d.Roles ?? [])),
            _ when MoreConditions.Has(field) => D(devices.Select(d => d.More?.GetValueOrDefault(field)).OfType<Fact>().SelectMany(f => f.Pairs?.Select(p => p.Key) ?? f.Texts ?? [])),
            _ => [],
        };
    }
}
