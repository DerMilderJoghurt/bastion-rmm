using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

public sealed partial class IndexModel
{
    /// <summary>Eigene Felder als wählbare Spalten (ohne Kennwort-Felder).</summary>
    public IReadOnlyList<CustomColumn> CustomColumns { get; private set; } = [];

    public sealed record CustomColumn(string Key, string Name, string Category, string Target);

    /// <summary>
    /// Zusätzliche Spalten der Geräteliste (ab 0.43.0): Werte je Gerät als Text (Datum als ISO, Arbeitsspeicher in Bytes).
    /// Eigene Felder mit Vorrang Gerät > Standort > Kunde > Standard; Kennwort-Felder kommen nie in die Liste.
    /// </summary>
    private sealed class ExtraColumns
    {
        public IReadOnlyList<CustomColumn> Catalog { get; private init; } = [];
        private Dictionary<Guid, CustomFieldEntity> _fields = [];
        private Dictionary<Guid, List<(Guid Field, string Value)>> _values = [];
        private Dictionary<Guid, string> _numbers = [];
        private Dictionary<Guid, string> _contacts = [];
        private Dictionary<Guid, Guid> _siteCustomer = [];

        public static async Task<ExtraColumns> LoadAsync(BastionDbContext db, List<AgentEntity> agents, CancellationToken ct)
        {
            var fields = await db.CustomFields.AsNoTracking().Where(f => f.Type != "password").ToListAsync(ct);
            var categories = await db.CustomFieldCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
            var siteIds = agents.Where(a => a.SiteId != null).Select(a => a.SiteId!.Value).Distinct().ToList();
            var siteCustomer = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.CustomerId, ct);
            var customerIds = siteCustomer.Values.Distinct().ToList();
            var numbers = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id) && c.Number != "")
                .ToDictionaryAsync(c => c.Id, c => c.Number, ct);
            var contactIds = agents.Where(a => a.ContactUserId != null).Select(a => a.ContactUserId!.Value).Distinct().ToList();
            var contacts = await db.Users.AsNoTracking().Where(u => contactIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName.Length > 0 ? u.DisplayName : u.Username, ct);
            var fieldIds = fields.Select(f => f.Id).ToList();
            var targets = agents.Select(a => a.Id).Concat(siteIds).Concat(customerIds).ToList();
            var values = fieldIds.Count == 0 ? [] : (await db.CustomFieldValues.AsNoTracking()
                    .Where(v => fieldIds.Contains(v.FieldId) && targets.Contains(v.TargetId))
                    .Select(v => new { v.TargetId, v.FieldId, v.Value }).ToListAsync(ct))
                .GroupBy(v => v.TargetId).ToDictionary(g => g.Key, g => g.Select(v => (v.FieldId, v.Value)).ToList());
            return new ExtraColumns
            {
                Catalog = fields
                    .OrderBy(f => f.CategoryId is { } c ? categories.GetValueOrDefault(c, "") : "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(f => new CustomColumn("cf:" + f.Id, f.Name, f.CategoryId is { } c ? categories.GetValueOrDefault(c, "Standard") : "Standard", f.Target))
                    .ToList(),
                _fields = fields.ToDictionary(f => f.Id),
                _values = values, _numbers = numbers, _contacts = contacts, _siteCustomer = siteCustomer,
            };
        }

        public IReadOnlyDictionary<string, string> Values(AgentEntity a, Guid? customerId)
        {
            var x = new Dictionary<string, string>();
            void Put(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) x[key] = value.Trim(); }
            void Date(string key, DateTimeOffset? value) { if (value is { } v) x[key] = v.ToString("o", CultureInfo.InvariantCulture); }
            Put("dns", string.IsNullOrEmpty(a.Domain) || a.Domain.Equals("WORKGROUP", StringComparison.OrdinalIgnoreCase) || !a.Domain.Contains('.')
                ? a.Hostname.ToLowerInvariant() : $"{a.Hostname}.{a.Domain}".ToLowerInvariant());
            if (customerId is { } cid) Put("custNo", _numbers.GetValueOrDefault(cid));
            if (a.ContactUserId is { } uid) Put("contact", _contacts.GetValueOrDefault(uid));
            Put("manufacturer", a.Manufacturer);
            Put("model", a.Model);
            Put("serial", a.SerialNumber);
            Put("osVersion", string.Join(" ", new[] { a.OsDisplayVersion, a.OsBuild ?? a.OsVersion }.Where(v => !string.IsNullOrEmpty(v))));
            Put("cpu", a.CpuModel);
            if (a.TotalMemoryBytes > 0) x["ram"] = a.TotalMemoryBytes.ToString(CultureInfo.InvariantCulture);
            Put("mac", FirstMac(a.NetworkJson));
            Put("domain", a.Domain);
            Date("created", a.CreatedUtc);
            Date("boot", a.BootTimeUtc);
            Date("schedRestart", a.ScheduledRestartUtc);
            var health = Health(a.HealthJson);
            if (health?.RebootPending is { } reboot) x["reboot"] = reboot ? "Ja" : "Nein";
            if (health is not null) x["health"] = AgentProblems.Current(health, DateTimeOffset.UtcNow) is { Count: > 0 } p ? $"{p.Count} Problem{(p.Count == 1 ? "" : "e")}" : "OK";
            if (a.Tags.Count > 0) x["tags"] = string.Join(", ", a.Tags);
            Put("notes", a.Notes.Length > 300 ? a.Notes[..300] + " …" : a.Notes);
            if (_fields.Count > 0)
            {
                var map = new Dictionary<Guid, string>();
                foreach (var f in _fields.Values) if (f.DefaultValue.Length > 0) map[f.Id] = f.DefaultValue;
                var site = a.SiteId;
                var customer = site is { } sid && _siteCustomer.TryGetValue(sid, out var c) ? c : (Guid?)null;
                foreach (var target in new[] { customer, site, a.Id })
                    if (target is { } t && _values.TryGetValue(t, out var list))
                        foreach (var (f, v) in list) map[f] = v;
                foreach (var (id, value) in map)
                {
                    var f = _fields[id];
                    if (f.Target == "device" && f.Platform is not ("all" or "") && !string.Equals(f.Platform, a.OsPlatform, StringComparison.OrdinalIgnoreCase)) continue;
                    if (value.Length > 0) x["cf:" + id] = CustomFieldRules.Display(f, value);
                }
            }
            return x;
        }

        private static string? FirstMac(string? json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                var nics = JsonSerializer.Deserialize<List<NetworkAdapterDto>>(json) ?? [];
                return nics.OrderByDescending(n => n.Up && n.IPv4.Count > 0).Select(n => n.Mac).FirstOrDefault(m => !string.IsNullOrEmpty(m) && m != "00:00:00:00:00:00");
            }
            catch (JsonException) { return null; }
        }

        private static AgentHealthDto? Health(string? json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try { return JsonSerializer.Deserialize<AgentHealthDto>(json); }
            catch (JsonException) { return null; }
        }
    }
}
