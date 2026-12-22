using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

/// <summary>
/// Cockpit (ab 0.27.0): Kennzahlen über alle Geräte, die der Benutzer sehen darf, Heartbeat-Verlauf der
/// letzten 24 Stunden und Status-Verteilung. Alarme folgen mit den Checks.
/// </summary>
public sealed class CockpitModel(BastionDbContext db, AgentConnectionTracker tracker, IOptions<BastionOptions> options, OfflineSettings offline, UserAccess userAccess) : PageModel
{
    public const int PeriodDays = 30;

    public string DisplayName { get; private set; } = "";
    /// <summary>Ausgeblendete Kacheln aus dem Profil; null = noch nie ausgewählt.</summary>
    public List<string>? HiddenTiles { get; private set; }
    public int Total { get; private set; }
    public int Online { get; private set; }
    public int ServersOffline { get; private set; }
    /// <summary>Server mit Störung, kontrolliert heruntergefahrene Geräte und davon die Server (ab 0.47.0).</summary>
    public int Faults { get; private set; }
    public int Warnings { get; private set; }
    public int Down { get; private set; }
    public int ServersDown { get; private set; }
    public int ClientsOffline { get; private set; }
    public int Maintenance { get; private set; }
    public int NeverSeen { get; private set; }
    public int Impaired { get; private set; }
    public int Outdated { get; private set; }
    public int NewDevices { get; private set; }
    /// <summary>Null, wenn der Benutzer nicht alle Geräte sieht (das Protokoll kennt keine Kunden).</summary>
    public int? RemovedDevices { get; private set; }
    public int? Customers { get; private set; }
    public int OsUpdates { get; private set; }
    public int AppUpdates { get; private set; }
    public int UpdateDevices { get; private set; }
    public bool UpdatesKnown { get; private set; }
    /// <summary>Software-Updates aus winget, Chocolatey und Homebrew (ab 0.42.0); null ohne Recht software.view.</summary>
    public int? SoftwareUpdates { get; private set; }
    public int SoftwarePrograms { get; private set; }
    public int SoftwareDevices { get; private set; }

    /// <summary>Stundenwerte der letzten 24 Stunden: Beginn der Stunde (UTC) und Zahl der Geräte, die darin online waren.</summary>
    public IReadOnlyList<(DateTimeOffset Hour, int Online)> Heartbeats { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView)) return Redirect("/");
        DisplayName = User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
        if (userAccess.UserId is { } uid)
            HiddenTiles = Recent.CockpitTiles.Parse(await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => u.CockpitHiddenJson).FirstOrDefaultAsync(ct));

        var now = DateTimeOffset.UtcNow;
        var cutoff = now - options.Value.OfflineAfter;
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView)
            .Select(a => new { a.Id, a.SiteId, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.LastSeenUtc, a.CreatedUtc, a.MaintenanceUntilUtc, a.HealthJson, a.AgentVersion, a.ShutdownKind, a.ShutdownUtc, a.RemovalRequestedUtc, a.OfflineMonitoring })
            .ToListAsync(ct);
        var inherited = await Bastion.Server.Customers.Maintenance.SitesAsync(db, now, ct);
        Total = agents.Count;
        foreach (var a in agents)
        {
            var online = tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff;
            var maintenance = a.MaintenanceUntilUtc > now || (a.SiteId is { } ms && inherited.Contains(ms));
            var entity = new AgentEntity
            {
                OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, LastSeenUtc = a.LastSeenUtc,
                ShutdownKind = a.ShutdownKind, ShutdownUtc = a.ShutdownUtc, RemovalRequestedUtc = a.RemovalRequestedUtc, OfflineMonitoring = a.OfflineMonitoring,
            };
            var type = entity.EffectiveDeviceType;
            var state = DeviceState.For(entity, online, maintenance, now, offline.Current);
            if (state.Fault) Faults++;
            if (state.Warning) Warnings++;
            if (state.Key == "down")
            {
                Down++;
                if (type == "Server") ServersDown++;
            }
            if (online) Online++;
            else if (type == "Server") ServersOffline++;
            else ClientsOffline++;
            if (maintenance) Maintenance++;
            if (a.LastSeenUtc is null) NeverSeen++;
            if (IndexModel.ProblemCount(a.HealthJson) > 0) Impaired++;
            if (IndexModel.IsOutdated(a.AgentVersion)) Outdated++;
            if (a.CreatedUtc > now.AddDays(-PeriodDays)) NewDevices++;
            if (Health(a.HealthJson) is { } h && (h.OsUpdates is not null || h.AppUpdates is not null))
            {
                UpdatesKnown = true;
                OsUpdates += h.OsUpdates ?? 0;
                AppUpdates += h.AppUpdates ?? 0;
                if ((h.OsUpdates ?? 0) + (h.AppUpdates ?? 0) > 0) UpdateDevices++;
            }
        }
        if (access.HasAny(Permissions.SoftwareView))
        {
            var softIds = access.CustomerIds(Permissions.SoftwareView);
            var siteCustomers = softIds is null ? null : await db.Sites.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.CustomerId, ct);
            var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var count = 0;
            foreach (var a in agents)
            {
                if (softIds is not null && !(a.SiteId is { } sid && siteCustomers!.TryGetValue(sid, out var cid) && softIds.Contains(cid))) continue;
                if (Health(a.HealthJson)?.AppUpdateList is not { Count: > 0 } list) continue;
                SoftwareDevices++;
                count += list.Count;
                foreach (var app in list) packages.Add(app.Source + ":" + app.Id);
            }
            SoftwareUpdates = count;
            SoftwarePrograms = packages.Count;
        }
        if (access.HasAny(Permissions.CustomersView))
            Customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).CountAsync(ct);
        if (access.HasGlobal(Permissions.DevicesView))
        {
            var since = now.AddDays(-PeriodDays);
            RemovedDevices = await db.AuditLog.AsNoTracking().CountAsync(e => e.TimeUtc > since && (e.Action == "device.remove" || e.Action == "device.uninstall"), ct);
        }

        // Heartbeats: je Stunde die Geräte, die in dieser Stunde verbunden waren.
        var ids = agents.Select(a => a.Id).ToHashSet();
        var start = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(-23);
        var periods = await db.Availability.AsNoTracking()
            .Where(p => p.EndUtc == null || p.EndUtc > start)
            .Select(p => new { p.AgentId, p.StartUtc, p.EndUtc })
            .ToListAsync(ct);
        var visible = periods.Where(p => ids.Contains(p.AgentId)).ToList();
        Heartbeats = Enumerable.Range(0, 24).Select(i =>
        {
            var from = start.AddHours(i);
            var to = from.AddHours(1);
            var count = visible.Where(p => p.StartUtc < to && (p.EndUtc ?? now) > from).Select(p => p.AgentId).Distinct().Count();
            return (from, count);
        }).ToList();
        return Page();
    }

    private static Bastion.Shared.Contracts.AgentHealthDto? Health(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<Bastion.Shared.Contracts.AgentHealthDto>(json); }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
