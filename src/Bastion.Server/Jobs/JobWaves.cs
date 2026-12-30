using System.Globalization;
using System.Text.Json;
using Bastion.Server.Data;

namespace Bastion.Server.Jobs;

/// <summary>Ein Job in Wellen (ab 0.113.0): erst Testgeräte, dann ein Teil, dann der Rest. Gehen zu viele Läufe schief, hält Bastion an.</summary>
public sealed record JobWaves
{
    public const int MaxPause = 30 * JobPlan.Day;
    /// <summary>So lange wartet die nächste Welle auf Geräte, die nicht da sind, sobald wenigstens eines fertig ist.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromHours(1);

    /// <summary>Diese Geräte sind zuerst dran. Leer = Bastion nimmt <see cref="First"/> Geräte, die gerade online sind.</summary>
    public IReadOnlyList<Guid> Devices { get; init; } = [];
    public int First { get; init; } = 5;
    /// <summary>So viel Prozent aller Geräte kommen danach, 0 = gleich der Rest.</summary>
    public int Percent { get; init; } = 10;
    /// <summary>Minuten zwischen zwei Wellen.</summary>
    public int Pause { get; init; } = 60;
    /// <summary>Ab so viel Prozent gescheiterter Läufe hält Bastion an.</summary>
    public int Stop { get; init; } = 20;

    public static JobWaves? Of(JobEntity j)
    {
        try { return j.WavesJson is null ? null : JsonSerializer.Deserialize<JobWaves>(j.WavesJson, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    public string? Problem() => Devices.Count > 100 ? "Es gehen höchstens 100 Testgeräte." : Devices.Count == 0 && First is < 1 or > 1000 ? "Bitte 1 bis 1000 Geräte für die erste Welle angeben." : Percent is < 0 or > 90 ? "Die zweite Welle umfasst 0 bis 90 Prozent."
        : Pause is < 0 or > MaxPause ? "Zwischen zwei Wellen liegen höchstens 30 Tage." : Stop is < 1 or > 100 ? "Bastion hält zwischen 1 und 100 Prozent an." : null;

    /// <summary>Welche Welle je Gerät. Die Reihenfolge bleibt bei jedem Lauf dieselbe.</summary>
    public Dictionary<Guid, int> Split(IReadOnlyCollection<Guid> all, Func<Guid, bool> online)
    {
        var rest = all.Distinct().OrderBy(d => d).ToList();
        var first = Devices.Count > 0 ? rest.Where(Devices.Contains).ToList() : [.. rest.OrderByDescending(online).Take(First)];
        rest.RemoveAll(first.Contains);
        var second = Percent == 0 ? 0 : Math.Min(rest.Count, (int)Math.Ceiling(all.Count * Percent / 100.0));
        Dictionary<Guid, int> result = first.ToDictionary(d => d, _ => 1);
        // Ohne Testgeräte unter den getroffenen Geräten beginnt es gleich mit dem Teil.
        for (var i = 0; i < rest.Count; i++) result[rest[i]] = i < second ? 2 : 3;
        return result;
    }

    /// <param name="runs">Läufe der Wellen davor.</param>
    /// <returns>Go: Die nächste darf beginnen. Halt: Es ging zu viel schief.</returns>
    public (bool Go, string? Halt) Judge(IReadOnlyCollection<JobRunEntity> runs, Func<Guid, bool> online, DateTimeOffset now)
    {
        var done = runs.Where(r => r.State is JobRunEntity.Ok or JobRunEntity.Warning or JobRunEntity.Failed or JobRunEntity.Skipped).ToList();
        var bad = done.Count(r => r.State == JobRunEntity.Failed);
        if (bad > 0 && bad * 100 >= Stop * done.Count && (runs.All(r => !r.Open) || bad * 100 >= Stop * runs.Count)) return (false, string.Create(CultureInfo.InvariantCulture, $"Angehalten: {bad} von {done.Count} Läufen davor sind gescheitert."));
        if (runs.All(r => !r.Open))
        {
            // Hat keins geantwortet, sagt die Welle nichts aus.
            if (done.Count == 0) return (false, "Angehalten: Kein Gerät der Welle davor war erreichbar.");
            return (now >= runs.Max(r => r.FinishedUtc ?? r.CreatedUtc) + TimeSpan.FromMinutes(Pause), null);
        }
        if (done.Count == 0 || runs.Any(r => r.State == JobRunEntity.Running || r.Open && online(r.AgentId))) return (false, null);
        var last = done.Max(r => r.FinishedUtc ?? r.CreatedUtc);
        return (now >= last + (Patience > TimeSpan.FromMinutes(Pause) ? Patience : TimeSpan.FromMinutes(Pause)), null);
    }

    public string Text => (Devices.Count > 0 ? Devices.Count == 1 ? "Erst 1 Testgerät" : $"Erst {Devices.Count} Testgeräte" : First == 1 ? "Erst 1 Gerät" : $"Erst {First} Geräte") + (Percent > 0 ? $", dann {Percent} %, dann der Rest" : ", dann der Rest");
}
