using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>
/// Ausstehende Software-Updates aus dem letzten Inventar, nach Programm gruppiert. Für die Seite „Ausstehende Software-Updates“
/// (alle Kunden) und den Reiter „Updates“ der Kundenseite (ein Kunde, ab 0.44.0). Anzeige: Shared/_SoftwareUpdates.cshtml.
/// </summary>
public sealed record SoftwareUpdateList(IReadOnlyList<SoftwareUpdateList.Program> Programs, IReadOnlyList<(Guid Id, string Name)> Customers, int DeviceCount, bool SingleCustomer)
{
    public sealed record DeviceHit(Guid Id, string Name, string? Customer, Guid? CustomerId, string? Site, string Version, string Available, bool Online, bool CanInstall);
    public sealed record Program(string Package, string Name, string Id, string Source, int Customers, IReadOnlyList<DeviceHit> Devices);

    public static string SourceLabel(string source) => source switch
    {
        "winget" => "winget", "brew" => "Homebrew (Terminal)", "cask" => "Homebrew (App)",
        "snap" => "Snap", "flatpak" => "Flatpak", "apk" => "APK", "opkg" => "OPKG", "opnsense" => "OPNsense", "homeassistant" => "Home Assistant", "truenas" => "TrueNAS", "plugin" => "Unraid", "mau" => "Microsoft AutoUpdate", "office" => "Microsoft 365 / Office", _ => source,
    };

    public static async Task<SoftwareUpdateList> LoadAsync(BastionDbContext db, AgentConnectionTracker tracker, EffectiveAccess access, TimeSpan offlineAfter,
        Guid? customer, Packages.PackageGuard excepted, CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow - offlineAfter;
        var installIds = access.CustomerIds(Permissions.SoftwareInstallUpgrade);
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.SoftwareView)
            .Where(a => a.RemovalRequestedUtc == null && a.HealthJson != null && (customer == null || a.Site!.CustomerId == customer))
            .Select(a => new
            {
                a.Id, a.Hostname, a.HealthJson, a.LastSeenUtc,
                Site = a.Site != null ? a.Site.Name : null,
                CustomerId = a.Site != null ? (Guid?)a.Site.CustomerId : null,
                Customer = a.Site != null ? a.Site.Customer!.Name : null,
            })
            .ToListAsync(ct);
        var byPackage = new Dictionary<string, (AppVersionDto App, List<DeviceHit> Hits)>(StringComparer.OrdinalIgnoreCase);
        var devices = new HashSet<Guid>();
        foreach (var a in agents)
        {
            var list = excepted.Open(a.Id, HealthStore.Parse(a.HealthJson))?.AppUpdateList;
            if (list is not { Count: > 0 }) continue;
            var online = tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff;
            var canInstall = installIds is null || (a.CustomerId is { } c && installIds.Contains(c));
            foreach (var app in list)
            {
                if (string.IsNullOrEmpty(app.Id) || string.IsNullOrEmpty(app.Available)) continue;
                var key = app.Source + ":" + app.Id;
                if (!byPackage.TryGetValue(key, out var entry)) byPackage[key] = entry = (app, []);
                entry.Hits.Add(new DeviceHit(a.Id, a.Hostname, a.Customer, a.CustomerId, a.Site, app.Version, app.Available!, online, canInstall));
                devices.Add(a.Id);
            }
        }
        var programs = byPackage.Select(kv => new Program(kv.Key, kv.Value.App.Name, kv.Value.App.Id, kv.Value.App.Source,
                kv.Value.Hits.Select(h => h.CustomerId).Where(c => c is not null).Distinct().Count(),
                kv.Value.Hits.OrderBy(h => h.Customer ?? "\uffff", StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderByDescending(p => p.Devices.Count).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var customers = agents.Where(a => a.CustomerId is not null && devices.Contains(a.Id))
            .Select(a => (a.CustomerId!.Value, a.Customer ?? "")).Distinct()
            .OrderBy(c => c.Item2, StringComparer.OrdinalIgnoreCase).ToList();
        return new SoftwareUpdateList(programs, customers, devices.Count, customer is not null);
    }
}
