using Bastion.Sensors;

namespace Bastion.Shared.Contracts;

/// <summary>Ein Check, so wie ihn der Agent ausführt (ab Agent 0.81.0).</summary>
/// <param name="Settings">Felder des Sensors, siehe <see cref="Bastion.Sensors.SensorField"/>.</param>
/// <param name="Limits">Nur eingeschaltete Grenzwerte.</param>
/// <param name="DailyAt">Täglich zu diesen Minuten des Tages statt im Takt von <paramref name="IntervalSeconds"/>.</param>
/// <param name="LiveSeconds">Der Check misst ständig, in diesem Abstand. Den Verlauf fasst der Agent dann je Minute zusammen, die einzelnen Messungen gehen über <see cref="IAgentHubServer.ReportLive"/>.</param>
/// <param name="Confirm">Nur im Live-Betrieb: so viele Messungen in Folge für einen anderen Status.</param>
/// <param name="CatchUp">War das Gerät zur Uhrzeit aus, misst es beim nächsten Hochfahren.</param>
public sealed record CheckDto(Guid Id, string Sensor, string Name, int IntervalSeconds, IReadOnlyDictionary<string, string> Settings, IReadOnlyDictionary<string, double> Limits, IReadOnlyList<int>? DailyAt = null, bool CatchUp = true, int? LiveSeconds = null, int Confirm = 1)
{
    public const int MinInterval = 60, MaxInterval = 7 * 24 * 3600, MaxPerDevice = 200, MaxPerAgent = 1000, MaxMessage = 1000, MaxDetail = 20_000, MaxTimes = 24;

    /// <summary>Längerer Text zu einer Messung, etwa der Weg zum Ziel. Leer = null.</summary>
    public static string? CutDetail(string? text) => text?.Trim() is { Length: > 0 } t ? t.Length > MaxDetail ? t[..MaxDetail] : t : null;

    /// <summary>Ändert sich nur der Name, läuft der Check weiter wie bisher.</summary>
    public bool MeasuresLike(CheckDto other) => Sensor == other.Sensor && IntervalSeconds == other.IntervalSeconds && (DailyAt ?? []).SequenceEqual(other.DailyAt ?? []) && LiveSeconds == other.LiveSeconds && Same(Settings, other.Settings) && Same(Limits, other.Limits);
    private static bool Same<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b) => a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var y) && Equals(x.Value, y));
}

/// <param name="Signature">Vom eigenen Server, siehe <see cref="UpdateSignature.SensorPayload"/>.</param>
/// <param name="Programs">Ab 0.88.0, je System wie „linux-arm64“. Der Agent ohne .NET holt sich daraus, was er nicht selbst mitbringt.</param>
/// <param name="ProgramsSignature">Vom eigenen Server, siehe <see cref="UpdateSignature.SensorProgramsPayload"/>.</param>
public sealed record SensorOfferDto(string Id, string Version, string Sha256, string MinAgent, string Signature, IReadOnlyDictionary<string, SensorProgramDto>? Programs = null, string? ProgramsSignature = null);

/// <summary>Programm eines Sensors für ein System, gepackt mit gzip.</summary>
/// <param name="File">SHA-256 der gepackten Datei.</param>
/// <param name="Bytes">Größe der gepackten Datei.</param>
/// <param name="Sha256">SHA-256 des Programms.</param>
/// <param name="Size">Größe des Programms.</param>
public sealed record SensorProgramDto(string File, long Bytes, string Sha256, long Size);

/// <summary>Womit das Gerät gerade misst (ab Agent 0.83.0).</summary>
/// <param name="Version">Laufende Fassung, null = noch keine.</param>
/// <param name="FailedVersion">Diese ließ sich nicht starten. Solange misst die laufende weiter.</param>
/// <param name="Note">Warum das Gerät nicht die vorgegebene Fassung nimmt, obwohl an ihr nichts falsch ist (ab Agent 0.91.0).</param>
public sealed record SensorStateDto(string Id, string? Version, string? FailedVersion = null, string? Error = null, string? Note = null);

/// <summary>Alle Checks eines Geräts und genau die Sensoren, die sie brauchen. Ersetzt den Stand davor.</summary>
/// <param name="Offsets">Zeitumstellungen für Checks mit Uhrzeit, siehe <see cref="DailyClock"/>.</param>
public sealed record CheckSetupDto(IReadOnlyList<CheckDto> Checks, IReadOnlyList<SensorOfferDto> Sensors, IReadOnlyList<ZoneOffset>? Offsets = null);

/// <param name="Status">Siehe <see cref="Bastion.Sensors.SensorStatus"/>.</param>
/// <param name="Manual">Jemand hat den Check von Hand gestartet.</param>
public sealed record CheckResultDto(Guid CheckId, DateTimeOffset AtUtc, int Status, string Message, IReadOnlyDictionary<string, double> Values, int DurationMs, bool Manual = false, string? Detail = null);
