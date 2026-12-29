using Bastion.Sensors;
using Bastion.Server.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Fasst sehr viele Messungen zu so vielen Punkten zusammen, wie sich in einem Diagramm unterscheiden lassen.</summary>
public static class CheckHistory
{
    /// <summary>Als Zeitraum: die Messungen im Live-Betrieb.</summary>
    public const int Live = -1;
    private const int MaxRaw = 5000, Buckets = 1500, MaxRead = 200_000;

    public sealed record Point(long At, short Status, IReadOnlyDictionary<string, double> Values);
    public sealed record Stat(double Last, double Avg, double Min, double Max);

    /// <param name="points">Älteste zuerst.</param>
    /// <returns>Je Punkt der schlimmste Status und der Durchschnitt, bei Höchst- und Tiefstwerten des Sensors der höchste und tiefste. Die Kennzahlen gelten für alle Messungen.</returns>
    public static (List<Point> Points, Dictionary<string, Stat> Stats) Group(IReadOnlyList<Point> points, int max, SensorManifest? sensor)
    {
        var stats = points.SelectMany(p => p.Values).GroupBy(v => v.Key).ToDictionary(g => g.Key, g => { var all = g.Select(v => v.Value).ToList(); return new Stat(all[^1], all.Average(), all.Min(), all.Max()); });
        if (points.Count <= max) return ([.. points], stats);
        var how = stats.Keys.ToDictionary(k => k, k => SensorRules.Kind(sensor, k));
        var size = (points.Count + max - 1) / max;
        return ([.. points.Chunk(size).Select(chunk => new Point(chunk[^1].At, chunk.MaxBy(p => Weight(p.Status))!.Status,
            chunk.SelectMany(p => p.Values).GroupBy(v => v.Key).ToDictionary(g => g.Key, g => how[g.Key] switch { "max" => g.Max(v => v.Value), "min" => g.Min(v => v.Value), _ => g.Average(v => v.Value) })))], stats);
    }

    /// <summary>Bei SNMP-Vorlagen bestimmt die Vorlage, welche Werte es gibt. Wie sie heißen, merkt sich der Check.</summary>
    private static async Task<object?> SeriesAsync(BastionDbContext db, CheckEntity check, Guid device, CancellationToken ct)
    {
        if (check.Sensor != Library.SnmpTemplateSensor.SensorId) return null;
        var json = await db.Set<CheckMemoryEntity>().AsNoTracking().Where(m => m.CheckId == check.Id && m.DeviceId == device).Select(m => m.Json).FirstOrDefaultAsync(ct);
        try { return System.Text.Json.JsonSerializer.Deserialize<Library.SnmpTemplateSensor.Known>(json ?? "{}")?.Series.Select(s => new { key = s.Key, s.Value.Label, s.Value.Unit }); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static int Weight(short status) => status switch { (short)SensorStatus.Error => 3, (short)SensorStatus.Warning => 2, (short)SensorStatus.Unknown => 1, _ => 0 };

    /// <summary>Messungen für die Einzelansicht.</summary>
    /// <param name="device">Gerät oder Netzwerkgerät, dem der Check gehört.</param>
    /// <param name="hours">Zeitraum bis jetzt. Ohne ihn zählen from und to.</param>
    /// <param name="live">Statt des Verlaufs die einzelnen Messungen der letzten Minuten: Gerät, das misst.</param>
    /// <param name="at">Nur die Einzelheiten dieser einen Messung. Bei manchen Sensoren sind das hundert Zeilen, deshalb kommen sie nicht mit dem Verlauf.</param>
    public static async Task<IActionResult> ReadAsync(BastionDbContext db, CheckService checks, CheckEntity check, Guid device, Guid? live, int hours, DateTimeOffset? from, DateTimeOffset? to, long? at, CancellationToken ct)
    {
        var script = check.Sensor == Library.ScriptChecks.SensorId;
        if (at is { } moment)
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(moment, 0, 253402300799000));
            if (script)
            {
                var run = await db.ScriptRuns.AsNoTracking().FirstOrDefaultAsync(r => r.CheckId == check.Id && r.AgentId == device && r.ResultUtc >= time && r.ResultUtc < time.AddMilliseconds(1), ct);
                return new JsonResult(new { ok = true, run = run is null ? null : await Library.ScriptRunView.ShowAsync(db, run, "", DateTimeOffset.UtcNow, 0, null, ct) });
            }
            var detail = (live is { } own ? checks.Recent(check.Id, own).LastOrDefault(r => r.AtUtc.ToUnixTimeMilliseconds() == moment)?.Detail : null)
                ?? await db.CheckResults.AsNoTracking().Where(r => r.CheckId == check.Id && r.DeviceId == device && r.AtUtc >= time && r.AtUtc < time.AddMilliseconds(1)).Select(r => r.Detail).FirstOrDefaultAsync(ct);
            var parts = CheckParts.Read(detail);
            return new JsonResult(new { ok = true, detail = parts is null ? detail : null, parts });
        }
        var now = DateTimeOffset.UtcNow;
        if (hours == Live)
        {
            var recent = live is { } by ? checks.Recent(check.Id, by) : [];
            return new JsonResult(new { ok = true, from = (now - CheckService.LiveSpan).ToUnixTimeMilliseconds(), to = now.ToUnixTimeMilliseconds(), total = recent.Count, series = await SeriesAsync(db, check, device, ct),
                rows = recent.Reverse().Select(r => new { at = r.AtUtc.ToUnixTimeMilliseconds(), status = CheckViews.Status(r.Status), message = r.Message, more = r.Detail is not null, values = CheckEntity.Read<double>(r.ValuesJson), duration = r.DurationMs, manual = false, late = false }) });
        }
        var end = hours > 0 ? now : (to ?? now).ToUniversalTime();
        var start = hours > 0 ? end.AddHours(-Math.Min(hours, 24 * 400)) : (from ?? end.AddDays(-1)).ToUniversalTime();
        if (start >= end) return new JsonResult(new { ok = false, message = "Der Anfang muss vor dem Ende liegen." });
        var query = db.CheckResults.AsNoTracking().Where(r => r.CheckId == check.Id && r.DeviceId == device && r.AtUtc >= start && r.AtUtc <= end);
        var total = await query.CountAsync(ct);
        // Die Tabelle zeigt höchstens die neuesten, das Diagramm fasst zusammen.
        var rows = (await query.OrderByDescending(r => r.AtUtc).Take(MaxRaw).Select(r => new { r.AtUtc, r.Status, r.Message, r.ValuesJson, r.DurationMs, r.Manual, r.Late, More = r.Detail != null }).ToListAsync(ct))
            .Select(r => new { at = r.AtUtc.ToUnixTimeMilliseconds(), status = CheckViews.Status(r.Status), message = r.Message, more = r.More, values = CheckEntity.Read<double>(r.ValuesJson), duration = r.DurationMs, manual = r.Manual, late = r.Late }).ToList();
        (List<Point> Points, Dictionary<string, Stat> Stats)? points = total <= MaxRaw ? null : Group((await query.OrderByDescending(r => r.AtUtc).Take(MaxRead).Select(r => new { r.AtUtc, r.Status, r.ValuesJson }).ToListAsync(ct)).Select(r => new Point(r.AtUtc.ToUnixTimeMilliseconds(), r.Status, CheckEntity.Read<double>(r.ValuesJson))).Reverse().ToList(), Buckets, checks.Sensors.Find(check.Sensor));
        var oldest = await db.CheckResults.Where(r => r.CheckId == check.Id && r.DeviceId == device).MinAsync(r => (DateTimeOffset?)r.AtUtc, ct);
        return new JsonResult(new
        {
            ok = true, from = start.ToUnixTimeMilliseconds(), to = end.ToUnixTimeMilliseconds(), total, oldest = oldest?.ToUnixTimeMilliseconds(), rows,
            script = script ? await Library.ScriptRunView.CheckAsync(db, check.Id, device, start, end, ct) : null, series = await SeriesAsync(db, check, device, ct),
            stats = points?.Stats, points = points?.Points.Select(p => new { at = p.At, status = CheckViews.Status(p.Status), values = p.Values }),
        });
    }
}
