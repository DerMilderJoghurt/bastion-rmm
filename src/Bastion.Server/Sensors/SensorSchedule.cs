using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Sensors;

/// <summary>Reihenfolge, in der freigegebene Fassungen der Sensoren an die Geräte gehen (ab 0.78.0). Eigene Einstellungen, dieselben Regeln wie beim Agent.</summary>
public sealed class SensorSchedule(TimeProvider time, ScheduleZones? zones = null) : AgentSchedule(time, zones)
{
    private volatile IReadOnlyDictionary<(Guid Agent, string Sensor), string> _running = new Dictionary<(Guid, string), string>();

    /// <summary>Misst das Gerät schon mit dieser Fassung? Dann behält es sie, auch wenn die Reihenfolge danach strenger wird.</summary>
    public bool Runs(Guid agent, string sensor, string version) => _running.TryGetValue((agent, sensor), out var v) && v == version;

    /// <summary>So heißt eine Fassung in der Reihenfolge, denn 1.1.0 gibt es bei mehreren Sensoren.</summary>
    public static string Key(string sensor, string version) => $"{sensor} {version}";

    protected override async Task<IReadOnlyDictionary<string, IReadOnlySet<Guid>>> FailedAsync(BastionDbContext db, CancellationToken ct)
    {
        var all = await db.DeviceSensors.AsNoTracking().Select(s => new { s.AgentId, s.Sensor, s.Version, s.FailedVersion }).ToListAsync(ct);
        _running = all.Where(s => s.Version is not null).ToDictionary(s => (s.AgentId, s.Sensor), s => s.Version!);
        return all.Where(s => s.FailedVersion is not null).GroupBy(s => Key(s.Sensor, s.FailedVersion!)).ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(s => s.AgentId).ToHashSet());
    }

    /// <summary>Womit ein Gerät gerade misst. Sensoren, die es nicht mehr braucht, fallen weg.</summary>
    public static async Task StoreAsync(BastionDbContext db, Guid agent, IReadOnlyList<SensorStateDto>? sensors, DateTimeOffset now, CancellationToken ct)
    {
        var fresh = (sensors ?? []).Where(s => Bastion.Sensors.SensorPackage.IsId(s.Id)).Take(200).DistinctBy(s => s.Id).ToDictionary(s => s.Id);
        if (fresh.Count == 0) return;
        static string? Version(string? v) => UpdateSignature.IsValidVersion(v) && v!.Length <= 16 ? v : null;
        var known = await db.DeviceSensors.Where(s => s.AgentId == agent).ToListAsync(ct);
        db.DeviceSensors.RemoveRange(known.Where(k => !fresh.ContainsKey(k.Sensor)));
        foreach (var s in fresh.Values)
        {
            if (known.FirstOrDefault(k => k.Sensor == s.Id) is not { } row) db.DeviceSensors.Add(row = new() { AgentId = agent, Sensor = s.Id });
            static string? Text(string? text) => CleanText.Of(text) is { Length: > 500 } t ? t[..500] : CleanText.Of(text);
            (row.Version, row.FailedVersion, row.Error, row.Note, row.AtUtc) = (Version(s.Version), Version(s.FailedVersion), Version(s.FailedVersion) is null ? null : Text(s.Error), Text(s.Note), now);
        }
        await db.SaveChangesAsync(ct);
    }
}
