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
    internal sealed class ExtraColumns
    {
        public IReadOnlyList<CustomColumn> Catalog { get; private init; } = [];
        private Dictionary<Guid, CustomFieldEntity> _fields = [];
        private Dictionary<Guid, List<(Guid Field, string Value)>> _values = [];
        private Dictionary<Guid, string> _numbers = [];
        private Dictionary<Guid, string> _contacts = [];
        private Dictionary<Guid, Guid> _siteCustomer = [];
        private RebootRules _reboots = new();

        public static async Task<ExtraColumns> LoadAsync(BastionDbContext db, List<AgentEntity> agents, CancellationToken ct, RebootRules reboots, IReadOnlyCollection<NetworkDeviceEntity>? network = null)
        {
            var fields = await db.CustomFields.AsNoTracking().Where(f => f.Type != "password").ToListAsync(ct);
            var categories = await db.CustomFieldCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
            network ??= [];
            var siteIds = agents.Select(a => a.SiteId).Concat(network.Select(d => d.SiteId)).OfType<Guid>().Distinct().ToList();
            var siteCustomer = await db.Sites.AsNoTracking().Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.CustomerId, ct);
            var customerIds = siteCustomer.Values.Concat(network.Select(d => d.CustomerId)).Distinct().ToList();
            var numbers = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id) && c.Number != "")
                .ToDictionaryAsync(c => c.Id, c => c.Number, ct);
            var contactIds = agents.Where(a => a.ContactUserId != null).Select(a => a.ContactUserId!.Value).Distinct().ToList();
            var contacts = await db.Users.AsNoTracking().Where(u => contactIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName.Length > 0 ? u.DisplayName : u.Username, ct);
            var fieldIds = fields.Select(f => f.Id).ToList();
            var targets = agents.Select(a => a.Id).Concat(network.Select(d => d.Id)).Concat(siteIds).Concat(customerIds).ToList();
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
                _values = values, _numbers = numbers, _contacts = contacts, _siteCustomer = siteCustomer, _reboots = reboots,
            };
        }

        public IReadOnlyDictionary<string, string> Values(AgentEntity a, Guid? customerId, bool online = false)
        {
            var x = new Dictionary<string, string>();
            void Put(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) x[key] = value.Trim(); }
            void Date(string key, DateTimeOffset? value) { if (value is { } v) x[key] = v.ToString("o", CultureInfo.InvariantCulture); }
            Put("dns", DeviceOverview.DnsNameOf(a.Hostname, a.Domain));
            if (customerId is { } cid) Put("custNo", _numbers.GetValueOrDefault(cid));
            if (a.ContactUserId is { } uid) Put("contact", _contacts.GetValueOrDefault(uid));
            Put("manufacturer", a.Manufacturer);
            Put("model", a.Model);
            Put("serial", a.SerialNumber);
            Put("osVersion", string.Join(" ", new[] { a.OsDisplayVersion, a.OsBuild ?? a.OsVersion }.Where(v => !string.IsNullOrEmpty(v))));
            Put("osSupport", Updates.OsSupport.For(a)?.Short);
            Put("cpu", a.CpuModel);
            if (a.TotalMemoryBytes > 0) x["ram"] = a.TotalMemoryBytes.ToString(CultureInfo.InvariantCulture);
            Put("mac", FirstMac(a.NetworkJson));
            Put("domain", a.Domain);
            Date("created", a.CreatedUtc);
            Date("boot", a.BootTimeUtc);
            Date("schedRestart", a.ScheduledRestartUtc);
            var health = Health(a.HealthJson);
            if (_reboots.Pending(health) is { } reboot)
            {
                x["reboot"] = reboot ? "Ja" : "Nein";
                Put("rebootWhy", reboot ? _reboots.Counting(health) is { Count: > 0 } why ? "Grund: " + string.Join(", ", why) : "Das Gerät nennt keinen Grund."
                    : _reboots.Hidden(health) is { Count: > 0 } hidden ? $"Ausgeblendet: {string.Join(", ", hidden)}" : null);
            }
            if (health is not null) x["health"] = AgentProblems.Current(health, DateTimeOffset.UtcNow) is { Count: > 0 } p ? $"{p.Count} Problem{(p.Count == 1 ? "" : "e")}" : "OK";
            if (online && Updates.AgentUpdateStatus.BlockedFor(a.AgentUpdateJson, a.AgentVersion, DateTimeOffset.UtcNow) is { } blocked)
            {
                x["health"] = x.TryGetValue("health", out var other) && other != "OK" ? $"Update hängt, {other}" : "Update hängt";
                x["updateStuck"] = $"Das Update auf {blocked.Version} hängt seit {blocked.Utc.ToLocalTime():dd.MM. HH:mm}. Ein Neustart des Agents hat nicht geholfen.";
            }
            if (a.Tags.Count > 0) x["tags"] = string.Join(", ", a.Tags);
            Put("notes", a.Notes.Length > 300 ? a.Notes[..300] + " …" : a.Notes);
            var customer = a.SiteId is { } sid && _siteCustomer.TryGetValue(sid, out var c) ? c : (Guid?)null;
            AddFields(x, customer, a.SiteId, a.Id, a.OsPlatform);
            return x;
        }

        /// <summary>Netzwerkgerät ohne Agent.</summary>
        public IReadOnlyDictionary<string, string> Values(NetworkDeviceEntity d)
        {
            var x = new Dictionary<string, string>();
            void Put(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) x[key] = value.Trim(); }
            var data = NetworkDevices.NetworkDeviceData.Parse(d.DataJson);
            if (d.Host != d.Ip && !System.Net.IPAddress.TryParse(d.Host, out _)) x["dns"] = d.Host;
            Put("custNo", _numbers.GetValueOrDefault(d.CustomerId));
            Put("manufacturer", data?.Tr064?.Manufacturer);
            Put("model", data?.Tr064?.Model);
            Put("serial", data?.Tr064?.Serial);
            Put("osVersion", NetworkDevices.NetworkDeviceFormat.Firmware(data?.Tr064));
            Put("mac", d.Mac);
            Put("kind", NetworkDevices.NetworkDeviceKinds.Find(d.Kind).Label);
            x["created"] = d.CreatedUtc.ToString("o", CultureInfo.InvariantCulture);
            if (d.DataUtc is { } at && (data?.System?.UptimeSeconds ?? data?.Tr064?.UptimeSeconds) is { } up and > 0)
                x["boot"] = (at - TimeSpan.FromSeconds(up)).ToString("o", CultureInfo.InvariantCulture);
            if (d.Tags.Count > 0) x["tags"] = string.Join(", ", d.Tags);
            Put("notes", d.Notes.Length > 300 ? d.Notes[..300] + " …" : d.Notes);
            AddFields(x, d.CustomerId, d.SiteId, d.Id, NetworkDevices.NetworkDeviceKinds.Platform);
            return x;
        }

        /// <summary>Eigene Felder: Standard, dann Kunde, Standort, Gerät. Der genauere Wert gewinnt.</summary>
        private void AddFields(Dictionary<string, string> x, Guid? customer, Guid? site, Guid device, string platform)
        {
            var map = new Dictionary<Guid, string>();
            foreach (var f in _fields.Values) if (f.DefaultValue.Length > 0) map[f.Id] = f.DefaultValue;
            foreach (var target in new[] { customer, site, device })
                if (target is { } t && _values.TryGetValue(t, out var list))
                    foreach (var (f, v) in list) map[f] = v;
            foreach (var (id, value) in map)
            {
                var f = _fields[id];
                if (f.Target == "device" && f.Platform is not ("all" or "") && !string.Equals(f.Platform, platform, StringComparison.OrdinalIgnoreCase)) continue;
                if (value.Length > 0) x["cf:" + id] = CustomFieldRules.Display(f, value);
            }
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
