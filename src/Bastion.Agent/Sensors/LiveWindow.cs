using Bastion.Sensors;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Sensors;

/// <summary>
/// Fasst die Messungen eines Checks im Live-Betrieb zusammen: einmal je Minute ein Ergebnis für den Verlauf, ein anderer Status geht sofort hinaus. Dafür muss er
/// aber mehrmals hintereinander gemessen sein, ein einzelner verlorener Ping zählt nicht.
/// </summary>
internal sealed class LiveWindow
{
    public const int InARow = 3;
    private const int Enough = 8;
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private sealed record Measured(DateTimeOffset At, SensorReading Reading, SensorStatus Status, int Ms);

    private readonly List<Measured> _open = [];
    private SensorStatus? _status;
    private int _other;

    /// <param name="need">So viele Messungen in Folge braucht ein anderer Status mindestens.</param>
    public IReadOnlyList<CheckResultDto> Add(SensorManifest? sensor, CheckDto check, DateTimeOffset at, SensorReading reading, SensorStatus status, int ms, int need = InARow)
    {
        _open.Add(new(at, reading, status, ms));
        // Die allererste Messung zeigt gleich etwas an, schlecht darf sie allein aber nicht sein.
        if (_status is null && status == SensorStatus.Ok) { _status = status; return [Close(sensor, check, _open.Count, status)]; }
        _other = status == (_status ?? SensorStatus.Ok) ? 0 : _other + 1;
        if (_other >= Math.Max(InARow, need))
        {
            // Zwischen Warnung und Kritisch schwankt es: Gemeldet wird, was alle bestätigen.
            var agreed = _open.TakeLast(Math.Min(_open.Count, _other)).Select(m => m.Status).ToList() is var last && last.Exists(s => s >= SensorStatus.Unknown) ? last[^1] : last.Min();
            if (agreed != _status)
            {
                var tail = Math.Min(_open.Count, _other);
                List<CheckResultDto> results = [];
                if (_open.Count > tail && _status is { } before) results.Add(Close(sensor, check, _open.Count - tail, before));
                results.Add(Close(sensor, check, _open.Count, agreed));
                (_status, _other) = (agreed, 0);
                return results;
            }
        }
        if (_status is null || at - _open[0].At < Every) return [];
        // Bei wenigen Messungen in der Minute wöge eine einzelne zu schwer.
        if (_open.Count >= Enough && Combine(sensor, check, _open) is var combined && combined != _status) (_status, _other) = (combined, 0);
        return [Close(sensor, check, _open.Count, _status.Value)];
    }

    /// <summary>Bewertet die Minute als Ganzes: Verliert jeder zweite Ping, ist das schlecht, auch wenn nie drei hintereinander ausblieben.</summary>
    private static SensorStatus Combine(SensorManifest? sensor, CheckDto check, List<Measured> all)
    {
        var said = Enum.GetValues<SensorStatus>().OrderDescending().FirstOrDefault(s => all.Count(m => m.Reading.Status == s) * 2 > all.Count, SensorStatus.Ok);
        return sensor is null ? said : SensorRules.Rate(sensor, check.Limits, new("", SensorRules.Combine(sensor, all.Select(m => m.Reading.Values)), said));
    }

    private CheckResultDto Close(SensorManifest? sensor, CheckDto check, int count, SensorStatus status)
    {
        var part = _open.Take(count).ToList();
        _open.RemoveRange(0, count);
        var values = SensorRules.Combine(sensor, part.Select(m => m.Reading.Values));
        var text = part.FindLast(m => m.Status == status)?.Reading.Message;
        // Schlecht nur im Mittel: dann sagt der Messwert, warum.
        text ??= sensor?.Limits.Where(l => l.Status == status && check.Limits.TryGetValue(l.Key, out var at) && values.TryGetValue(l.Value, out var v) && l.Hit(v, at)).Select(l => sensor.Values.First(v => v.Key == l.Value))
            .Select(v => $"In der letzten Minute: {v.Label} {SensorRules.Number(Math.Round(values[v.Key], Math.Max(1, v.Decimals))).Replace('.', ',')} {v.Unit}".TrimEnd()).FirstOrDefault() ?? part[^1].Reading.Message;
        return new(check.Id, part[^1].At, (int)status, text, values, (int)part.Average(m => m.Ms), Detail: part.FindLast(m => m.Reading.Detail is not null)?.Reading.Detail);
    }
}
