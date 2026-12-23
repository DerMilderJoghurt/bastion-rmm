using Bastion.Server.Dashboard;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>
/// Cockpit (ab 0.27.0): Kennzahlen über alle Geräte, die der Benutzer sehen darf, Heartbeat-Verlauf der
/// letzten 24 Stunden und Status-Verteilung. Seit 0.55.0 stellt sich jeder Benutzer die Kacheln selbst zusammen.
/// </summary>
public sealed class CockpitModel(BastionDbContext db, UserAccess userAccess, CockpitMetrics metrics) : PageModel
{
    public string DisplayName { get; private set; } = "";
    public CockpitLayout Layout { get; private set; } = CockpitLayout.Default;
    /// <summary>Noch nie etwas gespeichert: Dann übernimmt die Seite einmalig die alte Auswahl aus dem Browser.</summary>
    public bool NeverSaved { get; private set; }
    /// <summary>Kacheln, die der Benutzer sehen darf und hinzufügen kann.</summary>
    public IReadOnlyList<CockpitTile> Catalog { get; private set; } = [];
    public IReadOnlyList<(CockpitTile Tile, TileValue Value)> Tiles { get; private set; } = [];

    public int Total { get; private set; }
    public int Online { get; private set; }
    public int Down { get; private set; }
    public int Removed { get; private set; }
    public int NeverSeen { get; private set; }
    public int OsUpdates { get; private set; }
    public int AppUpdates { get; private set; }
    public int UpdateDevices { get; private set; }
    public bool UpdatesKnown { get; private set; }
    /// <summary>Software-Updates aus winget, Homebrew und weiteren Paketquellen (ab 0.42.0); null ohne Recht software.view.</summary>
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
        {
            var json = await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => u.CockpitJson).FirstOrDefaultAsync(ct);
            NeverSaved = json is null;
            Layout = CockpitLayout.Parse(json);
        }
        Catalog = CockpitCatalog.All.Where(t => CockpitCatalog.Allowed(t, access)).ToList();

        var devices = await metrics.DevicesAsync(access, ct);
        Total = devices.Count;
        Online = devices.Count(d => d.Online);
        Down = devices.Count(d => d.State.Key == "down");
        Removed = devices.Count(d => d.State.Key == "removed");
        NeverSeen = devices.Count(d => d.LastSeen is null);
        foreach (var h in devices.Select(d => d.Health).Where(h => h?.OsUpdates is not null || h?.AppUpdates is not null))
        {
            UpdatesKnown = true;
            OsUpdates += h!.OsUpdates ?? 0;
            AppUpdates += h.AppUpdates ?? 0;
            if ((h.OsUpdates ?? 0) + (h.AppUpdates ?? 0) > 0) UpdateDevices++;
        }
        if (access.HasAny(Permissions.SoftwareView))
        {
            var lists = devices.Where(d => access.Has(Permissions.SoftwareView, d.CustomerId)).Select(d => d.Health?.AppUpdateList).Where(l => l is { Count: > 0 }).ToList();
            SoftwareDevices = lists.Count;
            SoftwareUpdates = lists.Sum(l => l!.Count);
            SoftwarePrograms = lists.SelectMany(l => l!).Select(a => a.Source + ":" + a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }

        var values = await metrics.ComputeAsync(devices, Layout.Tiles, access, ct);
        Tiles = Layout.Tiles.Where(values.ContainsKey).Select(k => (CockpitCatalog.Find(k)!, values[k])).ToList();
        await HeartbeatsAsync(devices.Select(d => d.Id).ToHashSet(), ct);
        return Page();
    }

    /// <summary>Eine einzelne Kachel für den Bearbeitungsmodus.</summary>
    public async Task<IActionResult> OnGetTileAsync(string? key, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (CockpitCatalog.Find(key) is not { } tile || !access.HasAny(Permissions.DevicesView) || !CockpitCatalog.Allowed(tile, access)) return NotFound();
        var values = await metrics.ComputeAsync(await metrics.DevicesAsync(access, ct), [tile.Key], access, ct);
        return values.TryGetValue(tile.Key, out var value) ? Partial("_CockpitTile", (tile, value)) : NotFound();
    }

    /// <summary>Heartbeats: je Stunde die Geräte, die in dieser Stunde verbunden waren.</summary>
    private async Task HeartbeatsAsync(HashSet<Guid> ids, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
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
    }
}
