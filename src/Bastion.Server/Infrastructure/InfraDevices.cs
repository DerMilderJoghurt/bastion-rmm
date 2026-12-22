using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Dashboard;
using Bastion.Server.Data;
using Bastion.Server.Pages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Infrastructure;

/// <summary>Eine Zeile in Hardware, BitLocker oder Netzwerk. Values sind Zahlen oder Texte, fehlende Angaben fehlen auch hier.</summary>
public sealed record InfraRow(Guid Id, string Name, bool Server, bool? Laptop, bool Online, string? Customer, Guid? CustomerId, string? Site, IReadOnlyDictionary<string, object> Values);

/// <summary>Die Geräte, die ein Benutzer in einem Bereich der Infrastruktur sehen darf, und ihre Zeilen (ab 0.56.0).</summary>
public sealed class InfraDevices(BastionDbContext db, AgentConnectionTracker tracker, IOptions<BastionOptions> options)
{
    /// <summary>„none“ steht für Geräte ohne Kunde.</summary>
    public const string Unassigned = "none";

    public sealed record Scope(string? Customer = null, string? Tag = null, string? Platform = null);

    public static IQueryable<AgentEntity> Query(BastionDbContext db, EffectiveAccess access, InfraSection section, Scope scope)
    {
        var query = UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView), access, section.Permission);
        if (scope.Customer == Unassigned) query = query.Where(a => a.Site == null);
        else if (Guid.TryParse(scope.Customer, out var customer)) query = query.Where(a => a.Site != null && a.Site.CustomerId == customer);
        if (!string.IsNullOrEmpty(scope.Tag))
        {
            // Tags gehören zu den Kundendaten, also nur bei Kunden, die der Benutzer sehen darf.
            var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).Where(c => c.Tags.Contains(scope.Tag)).Select(c => c.Id);
            query = query.Where(a => a.Site != null && customers.Contains(a.Site.CustomerId));
        }
        if (!string.IsNullOrEmpty(scope.Platform)) query = query.Where(a => a.OsPlatform == scope.Platform);
        return query;
    }

    public Task<Guid[]> IdsAsync(EffectiveAccess access, InfraSection section, Scope scope, CancellationToken ct) => Query(db, access, section, scope).Select(a => a.Id).ToArrayAsync(ct);

    public async Task<(IReadOnlyList<InfraRow> Rows, IReadOnlyList<IndexModel.CustomColumn> Custom)> RowsAsync(EffectiveAccess access, InfraSection section, Scope scope, CancellationToken ct)
    {
        var query = Query(db, access, section, scope);
        if (section.Key == "bitlocker") query = query.Where(a => a.OsPlatform == "windows");
        bool hardware = section.Key == "hardware", bitLocker = section.Key == "bitlocker";
        // Ohne Software, Dienste und Benutzer, die den größten Teil des Inventars ausmachen.
        var found = await query.Select(a => new
        {
            Agent = new AgentEntity
            {
                Id = a.Id, SiteId = a.SiteId, Hostname = a.Hostname, OsPlatform = a.OsPlatform, OsDescription = a.OsDescription, OsVersion = a.OsVersion, OsBuild = a.OsBuild,
                OsDisplayVersion = a.OsDisplayVersion, CpuModel = a.CpuModel, CpuCores = a.CpuCores, TotalMemoryBytes = a.TotalMemoryBytes, Manufacturer = a.Manufacturer, Model = a.Model,
                SerialNumber = a.SerialNumber, Domain = a.Domain, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, IsLaptop = a.IsLaptop, LastSeenUtc = a.LastSeenUtc,
                LastRemoteIp = a.LastRemoteIp, PublicIp = a.PublicIp, NetworkJson = a.NetworkJson, HardwareJson = a.HardwareJson, DrivesJson = hardware ? a.DrivesJson : null,
                HealthJson = bitLocker ? a.HealthJson : null,
            },
            Site = a.Site == null ? null : a.Site.Name, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name,
        }).ToListAsync(ct);

        var custom = hardware ? await IndexModel.ExtraColumns.LoadAsync(db, found.Select(f => f.Agent).ToList(), ct) : null;
        var ids = found.Select(f => f.Agent.Id).ToArray();
        var volumes = bitLocker
            ? (await db.BitLockerKeys.AsNoTracking().Where(k => k.Current && ids.Contains(k.AgentId))
                .Select(k => new { k.AgentId, k.Drive, k.Label, k.Protected, k.Method, HasKey = k.Secret != null, k.LastSeenUtc, k.State }).ToListAsync(ct))
                .ToLookup(k => k.AgentId, k => new Volume(k.Drive, k.Label, k.Protected, k.Method, k.HasKey, k.LastSeenUtc, k.State))
            : null;
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var rows = found.OrderBy(f => f.Agent.Hostname, StringComparer.OrdinalIgnoreCase).SelectMany(f =>
        {
            var a = f.Agent;
            var values = volumes is not null ? BitLocker(a, volumes[a.Id]) : [hardware ? Hardware(a, custom!.Values(a, f.CustomerId)) : Network(a)];
            return values.Select(v => new InfraRow(a.Id, a.Hostname, a.EffectiveDeviceType == "Server", a.IsLaptop, tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff,
                f.Customer, f.CustomerId, f.Site, v));
        }).ToList();
        return (rows, custom?.Catalog ?? []);
    }

    internal static Dictionary<string, object> Hardware(AgentEntity a, IReadOnlyDictionary<string, string> extra)
    {
        var o = Overview(a);
        var v = new Dictionary<string, object>();
        Put(v, "os", a.OsDescription);
        Put(v, "osRelease", string.Join(" ", new[] { a.OsDisplayVersion, a.OsBuild ?? a.OsVersion }.Where(x => !string.IsNullOrEmpty(x))));
        if (a.TotalMemoryBytes > 0) v["ram"] = a.TotalMemoryBytes;
        if (Json<List<DriveDto>>(a.DrivesJson, JsonSerializerOptions.Default) is { } drives && CockpitMetrics.StorageOf(drives) is > 0 and var storage) v["storage"] = storage;
        Put(v, "cpu", o.Cpu);
        if ((o.PhysicalCores ?? o.LogicalCores) is { } cores) v["cores"] = cores;
        if (o.LogicalCores is { } threads) v["threads"] = threads;
        Put(v, "gpu", o.Gpu);
        Put(v, "manufacturer", a.Manufacturer);
        Put(v, "model", a.Model);
        Put(v, "serial", a.SerialNumber);
        Put(v, "class", a.EffectiveDeviceType);
        Put(v, "virtual", o.Virtualization);
        if (a.IsLaptop is { } laptop) v["laptop"] = laptop ? "Ja" : "Nein";
        if (a.LastSeenUtc is { } seen) v["seen"] = seen.ToUnixTimeMilliseconds();
        foreach (var (key, value) in extra) if (key.StartsWith("cf:", StringComparison.Ordinal)) v[key] = value;
        return v;
    }

    internal static Dictionary<string, object> Network(AgentEntity a)
    {
        var o = Overview(a);
        var v = new Dictionary<string, object>();
        Put(v, "ip", o.PrivateIp);
        Put(v, "mac", o.Mac);
        Put(v, "gateway", o.Gateway);
        Put(v, "dns", o.DnsServers);
        Put(v, "publicIp", o.PublicIp);
        Put(v, "domain", a.Domain);
        return v;
    }

    public sealed record Volume(string Drive, string? Label, bool? Protected, string? Method, bool HasKey, DateTimeOffset Seen, string? State = null);

    /// <summary>Eine Zeile je Laufwerk. Ohne gemeldete Laufwerke bleibt eine Zeile für das Gerät, damit es in der Liste nicht fehlt.</summary>
    internal static IReadOnlyList<Dictionary<string, object>> BitLocker(AgentEntity a, IEnumerable<Volume> volumes)
    {
        var rows = volumes.GroupBy(x => x.Drive, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var latest = g.MaxBy(x => x.Seen)!;
            var v = new Dictionary<string, object> { ["drive"] = g.Key, ["protection"] = Protection(latest.Protected, latest.State), ["seen"] = latest.Seen.ToUnixTimeMilliseconds() };
            Put(v, "label", latest.Label);
            Put(v, "method", latest.Method);
            // Ein unverschlüsseltes Laufwerk braucht keinen Schlüssel.
            v["key"] = g.Any(x => x.HasKey) ? "Hinterlegt" : latest.Protected == true || latest.State is BitLockerStates.Suspended or BitLockerStates.Encrypting or BitLockerStates.EncryptPaused ? "Fehlt" : "Nicht nötig";
            return v;
        }).ToList();
        if (rows.Count == 0)
        {
            var system = HealthStore.Parse(a.HealthJson)?.Security?.BitLocker;
            rows.Add(new() { ["protection"] = Protection(system), ["key"] = system == false ? "Nicht nötig" : "Unbekannt" });
        }
        return rows;
    }

    internal static string Protection(bool? on, string? state = null) => state switch
    {
        BitLockerStates.Suspended => "Angehalten",
        BitLockerStates.Encrypting or BitLockerStates.EncryptPaused => "Wird verschlüsselt",
        BitLockerStates.Decrypting or BitLockerStates.DecryptPaused => "Wird entschlüsselt",
        _ => Protection(on),
    };

    private static string Protection(bool? on) => on switch { true => "Geschützt", false => "Nicht geschützt", null => "Unbekannt" };

    private static DeviceOverview Overview(AgentEntity a)
        => DeviceOverview.From(a, Json<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web), Json<List<NetworkAdapterDto>>(a.NetworkJson, JsonSerializerOptions.Default) ?? []);

    private static T? Json<T>(string? json, JsonSerializerOptions options) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, options); }
        catch (JsonException) { return null; }
    }

    private static void Put(Dictionary<string, object> values, string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) values[key] = value.Trim(); }
}
