using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.Vmware;

/// <summary>
/// „In Bastion melden …“ auf der Seite eines ESXi-Hosts oder vCenters: Dahinter steckt ein gewöhnlicher Check mit dem Sensor <see cref="VmwareSensor"/>. Er lässt sich auch bei den Checks des Geräts ändern.
/// </summary>
public sealed class VmwareReports(CheckService checks, AuditLog audit, TimeProvider time)
{
    public const string Name = "VMware-Alarme";
    private const int Every = 300;

    /// <param name="Level">„red“ oder „both“.</param>
    /// <param name="Minutes">Erst nach so vielen Minuten melden.</param>
    /// <param name="Skip">Bestätigte bleiben still.</param>
    /// <param name="All">Der Check hängt am vCenter und gilt für alles darunter.</param>
    public sealed record Setting(bool On, string Level = "red", int Minutes = 5, bool Skip = true, bool All = true);

    private static Task<CheckEntity?> FindAsync(BastionDbContext db, Guid device, CancellationToken ct)
        => db.Checks.Where(c => c.NetworkDeviceId == device && c.PackageId == null && c.DeletedUtc == null && c.Sensor == VmwareSensor.Key).OrderByDescending(c => c.Enabled).ThenBy(c => c.CreatedUtc).FirstOrDefaultAsync(ct);

    /// <param name="center">Das vCenter, das den Host verwaltet, sonst null.</param>
    public async Task<Setting> ReadAsync(BastionDbContext db, NetworkDeviceEntity device, NetworkDeviceEntity? center, CancellationToken ct)
    {
        var (own, above) = (await FindAsync(db, device.Id, ct), center is null ? null : await FindAsync(db, center.Id, ct));
        var check = own?.Enabled == true ? own : above?.Enabled == true ? above : own ?? above;
        if (check is null) return new(false);
        var s = check.Settings;
        return new(check.Enabled, s.GetValueOrDefault("level") ?? "red", int.TryParse(s.GetValueOrDefault("wait"), out var minutes) ? minutes : 5, s.GetValueOrDefault("skip") != "false", check == above || center is null);
    }

    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> SaveAsync(BastionDbContext db, NetworkDeviceEntity device, NetworkDeviceEntity? center, Setting wanted, string by, CancellationToken ct)
    {
        var at = wanted.All && center is not null ? center : device;
        // Gilt es für alles unter dem vCenter, meldet der eigene Check des Hosts nicht noch einmal dasselbe.
        foreach (var place in new[] { device, center }.OfType<NetworkDeviceEntity>())
        {
            if (await FindAsync(db, place.Id, ct) is { } found && found.Enabled && (!wanted.On || place.Id != at.Id && (wanted.All || place.Id == device.Id)))
            {
                (found.Enabled, found.UpdatedUtc, found.UpdatedBy) = (false, time.GetUtcNow(), by);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("check.off", place, found.Name, ct);
            }
        }
        if (wanted.On)
        {
            var (check, now) = (await FindAsync(db, at.Id, ct), time.GetUtcNow());
            var before = check is null ? null : await db.Checks.AsNoTracking().FirstAsync(c => c.Id == check.Id, ct);
            if (check is null)
            {
                if (await db.Checks.CountAsync(c => c.NetworkDeviceId == at.Id, ct) >= CheckDto.MaxPerDevice) return $"Mehr als {CheckDto.MaxPerDevice} Checks gehen an einem Gerät nicht.";
                check = new() { Id = Guid.CreateVersion7(), NetworkDeviceId = at.Id, CreatedUtc = now, CreatedBy = by };
            }
            var settings = new Dictionary<string, string> { ["level"] = wanted.Level, ["wait"] = wanted.Minutes.ToString(System.Globalization.CultureInfo.InvariantCulture), ["skip"] = wanted.Skip ? "true" : "false" };
            if (checks.Fill(check, new(check.Id, VmwareSensor.Key, before?.Name ?? Name, before?.IntervalSeconds ?? Every, settings, before?.Limits ?? [], before?.Confirm ?? 1, Silent: before?.Silent ?? false, DailyAt: before?.DailyAt, Live: before?.Live ?? false)) is { } problem) return problem;
            (check.UpdatedUtc, check.UpdatedBy) = (now, by);
            if (before is null) db.Checks.Add(check);
            await db.SaveChangesAsync(ct);
            if (before is null) await audit.WriteAsync("check.create", at, $"{check.Name}: {Name}, {CheckService.Every(check)}", ct);
            else
            {
                if (checks.Compare(before, check) is { Count: > 0 } changes) await audit.WriteAsync("check.update", at, $"{check.Name}: {CheckViews.Words(changes)}", ct);
                if (!before.Enabled) await audit.WriteAsync("check.on", at, check.Name, ct);
            }
        }
        var monitors = new[] { device.MonitorId, center?.MonitorId };
        await checks.RefreshAsync(db, db.Agents.Where(a => monitors.Contains(a.Id)), ct);
        return null;
    }
}
