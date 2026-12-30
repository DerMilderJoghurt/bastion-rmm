using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Worum es bei einem Alarm geht: ein Check, ein Gerät ohne Kontakt oder ein Job.</summary>
/// <param name="CheckId">Null bei Job und Kontakt.</param>
/// <param name="Sensor">Sensor des Checks, <see cref="AlarmBoard.ContactSensor"/> oder <see cref="AlarmSolutions.Job"/>.</param>
public readonly record struct SolutionTarget(Guid? CheckId, Guid? JobId, string Sensor, string Name, Guid DeviceId);

/// <summary>
/// Was bei einem Alarm geholfen hat (ab 0.114.0). Gleich ist ein Alarm, wenn es derselbe Check oder Job ist, oder ein Check mit gleichem Sensor und gleichem Namen auf einem
/// anderen Gerät. Meldet sich ein Gerät nicht mehr, zählen nur seine eigenen Lösungen: Dort liegt es fast immer am Gerät.
/// </summary>
public static class AlarmSolutions
{
    public const string Job = "job";
    private const int Max = 20;

    /// <param name="customers">Kunden, deren Lösungen der Benutzer lesen darf.</param>
    public static async Task<List<AlarmSolutionEntity>> ForAsync(BastionDbContext db, SolutionTarget t, Func<Guid?, bool> customers, CancellationToken ct)
    {
        var all = db.AlarmSolutions.AsNoTracking();
        all = t.JobId is { } job ? all.Where(s => s.JobId == job)
            : t.CheckId is { } check ? all.Where(s => s.CheckId == check || s.JobId == null && s.Sensor == t.Sensor && s.Name == t.Name)
            : all.Where(s => s.JobId == null && s.Sensor == AlarmBoard.ContactSensor && s.DeviceId == t.DeviceId);
        // Eine Lösung an einem Gerät, das der Benutzer nicht sehen darf, bleibt ihm verborgen.
        return [.. (await all.OrderByDescending(s => s.AtUtc).Take(500).ToListAsync(ct)).Where(s => customers(s.CustomerId))
            .OrderByDescending(s => s.DeviceId == t.DeviceId).ThenByDescending(s => t.CheckId is not null && s.CheckId == t.CheckId).ThenByDescending(s => s.AtUtc).Take(Max)];
    }

    /// <summary>Zu welchen Alarmen es etwas gibt, für den Vermerk in den Listen.</summary>
    public static async Task<Func<SolutionTarget, bool>> KnownAsync(BastionDbContext db, Func<Guid?, bool> customers, CancellationToken ct)
    {
        var rows = (await db.AlarmSolutions.AsNoTracking().Select(s => new { s.CheckId, s.JobId, s.Sensor, s.Name, s.DeviceId, s.CustomerId }).ToListAsync(ct)).Where(s => customers(s.CustomerId)).ToList();
        if (rows.Count == 0) return _ => false;
        var ids = rows.Select(s => s.JobId ?? s.CheckId).OfType<Guid>().ToHashSet();
        var names = rows.Where(s => s.JobId is null && s.Sensor != AlarmBoard.ContactSensor).Select(s => (s.Sensor, s.Name)).ToHashSet();
        var devices = rows.Where(s => s.Sensor == AlarmBoard.ContactSensor).Select(s => s.DeviceId).ToHashSet();
        return t => t.JobId is { } job ? ids.Contains(job) : t.CheckId is { } check ? ids.Contains(check) || names.Contains((t.Sensor, t.Name)) : devices.Contains(t.DeviceId);
    }
}
