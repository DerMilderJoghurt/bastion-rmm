using System.Globalization;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Wann ein Wartungsfenster gilt (ab 0.83.0).</summary>
public static class MaintenanceWindows
{
    public const int EveryDay = 127, MinMinutes = 5, MaxMinutes = 24 * 60, MaxPerTarget = 20;
    private static readonly string[] Names = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    public static string DaysText(int days) => (days & EveryDay) switch { EveryDay => "Täglich", 31 => "Montag bis Freitag", 96 => "Am Wochenende", var d => string.Join(", ", Names.Where((_, i) => (d & 1 << i) != 0)) };
    public static string TimeText(int minute) => string.Create(CultureInfo.InvariantCulture, $"{minute / 60:00}:{minute % 60:00}");
    public static string Text(MaintenanceWindowEntity w) => $"{DaysText(w.Days)} {TimeText(w.StartMinute)} bis {TimeText((w.StartMinute + w.Minutes) % (24 * 60))}";

    public static string? Problem(string? name, int days, int start, int minutes)
        => string.IsNullOrWhiteSpace(name) ? "Bitte einen Namen angeben." : (days & EveryDay) == 0 || days > EveryDay ? "Bitte mindestens einen Wochentag wählen."
            : start is < 0 or >= 24 * 60 ? "Bitte einen gültigen Beginn angeben." : minutes is < MinMinutes or > MaxMinutes ? $"Die Dauer liegt zwischen {MinMinutes} Minuten und 24 Stunden." : null;

    /// <summary>Alle Fenster von gestern bis in acht Tagen, das früheste zuerst.</summary>
    private static IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> Around(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        for (var i = -1; i <= 8; i++)
        {
            var day = today.AddDays(i);
            if ((w.Days & 1 << ((int)day.DayOfWeek + 6) % 7) == 0) continue;
            var start = ScheduleZones.ToUtc(day.AddMinutes(w.StartMinute), zone);
            yield return (start, start.AddMinutes(w.Minutes));
        }
    }

    /// <summary>Das laufende Fenster. <paramref name="ahead"/> früher gilt es schon, sonst träfe der Neustart zur vollen Stunde noch auf wache Alarme.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End)? Running(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now, TimeSpan ahead = default)
        => Around(w, zone, now).Where(x => x.Start - ahead <= now && x.End > now).Select(x => ((DateTimeOffset, DateTimeOffset)?)x).FirstOrDefault();

    public static DateTimeOffset? Next(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now)
        => w.Enabled ? Around(w, zone, now).Where(x => x.Start > now).Select(x => (DateTimeOffset?)x.Start).FirstOrDefault() : null;

    /// <summary>Schaltet ein, was jetzt beginnt.</summary>
    /// <returns>Text fürs Protokoll, null = es war nichts zu tun.</returns>
    public static string? Apply(MaintenanceWindowEntity w, IMaintainable target, TimeZoneInfo zone, DateTimeOffset now, TimeSpan ahead)
    {
        if (!w.Enabled || Running(w, zone, now, ahead) is not var (start, end) || w.LastStartUtc == start) return null;
        w.LastStartUtc = start;
        // Eine längere Wartung bleibt, wie sie ist.
        if (Maintenance.Active(target, now) && target.MaintenanceUntilUtc >= end) return null;
        (target.MaintenanceUntilUtc, target.MaintenanceNote, target.MaintenanceBy, target.MaintenanceSetUtc) = (end, $"Wartungsfenster: {w.Name}", w.UpdatedBy, now);
        return $"an, {Maintenance.Text(end)}, Wartungsfenster: {w.Name}";
    }
}

/// <summary>Schaltet Wartungsfenster ein. Das Ende steht am Wartungsmodus selbst, deshalb endet er auch, wenn Bastion gerade nicht läuft.</summary>
public sealed class MaintenanceWindowService(IServiceScopeFactory scopes, ScheduleZones zones, TimeProvider time, ILogger<MaintenanceWindowService> logger) : BackgroundService
{
    private static readonly TimeSpan Ahead = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), time);
        do
        {
            try { await RunAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Wartungsfenster ließen sich nicht einschalten"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var windows = await db.MaintenanceWindows.Where(w => w.Enabled).ToListAsync(ct);
        if (windows.Count == 0) return;
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        foreach (var w in windows)
        {
            if (await TargetAsync(db, zones, w, ct) is not var (target, zone, action, name)) continue;
            var now = time.GetUtcNow();
            var before = w.LastStartUtc;
            if (MaintenanceWindows.Apply(w, target, zone, now, Ahead) is not { } text) { if (before != w.LastStartUtc) await db.SaveChangesAsync(ct); continue; }
            await MaintenanceLog.RecordAsync(db, target, now, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsAsync(null, AuditLog.SystemActor, action, name, text, ct);
        }
    }

    public static async Task<(IMaintainable Target, TimeZoneInfo Zone, string Action, AuditTarget Name)?> TargetAsync(BastionDbContext db, ScheduleZones zones, MaintenanceWindowEntity w, CancellationToken ct)
    {
        if (w.AgentId is { } agent) return await db.Agents.Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == agent, ct) is { } a ? (a, zones.For(a).Zone, "device.maintenance", a) : null;
        if (w.NetworkDeviceId is { } network) return await db.NetworkDevices.FirstOrDefaultAsync(d => d.Id == network, ct) is { } d ? (d, zones.ForScope(d.SiteId, null, d.CustomerId, null).Zone, "network.maintenance", d) : null;
        if (w.SiteId is { } site) return await db.Sites.FirstOrDefaultAsync(s => s.Id == site, ct) is { } s ? (s, zones.ForScope(s.Id, null, s.CustomerId, null).Zone, "site.maintenance", s) : null;
        return w.CustomerId is { } customer && await db.Customers.FirstOrDefaultAsync(c => c.Id == customer, ct) is { } c ? (c, zones.ForScope(null, null, c.Id, null).Zone, "customer.maintenance", c) : null;
    }
}
