using System.Globalization;

namespace Bastion.Sensors;

/// <summary>
/// Schnittstelle eines Sensors (ab 0.76.0). Er steckt in einem eigenen Paket mit eigener Version, siehe <see cref="SensorPackage"/>. Der Agent lädt nur
/// die Sensoren, für die es auf dem Gerät einen Check gibt. Was hier steht, bleibt gleich: Änderungen brauchen einen höheren <see cref="SensorPackage.Api"/>.
/// </summary>
public interface ISensor
{
    /// <summary>
    /// Misst einmal. Grenzwerte prüft danach der Agent, der Sensor meldet nur Werte und was er selbst als Fehler erkennt. Eine Ausnahme heißt: Die Messung
    /// war nicht möglich.
    /// </summary>
    Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct);
}

public enum SensorStatus
{
    Ok = 0,
    Warning = 1,
    Error = 2,
    /// <summary>Es ließ sich nicht messen. Das sagt nichts über das, was der Check prüft.</summary>
    Unknown = 3,
    /// <summary>Das Gerät verrät nicht, was der Check prüft (ab 0.83.0). Das ist kein Fehler und löst nie einen Alarm aus.</summary>
    NotAvailable = 4,
}

/// <summary>Einstellungen eines Checks, so wie sie im Dialog stehen.</summary>
public sealed class SensorInput(IReadOnlyDictionary<string, string> settings)
{
    public string Text(string key) => settings.TryGetValue(key, out var value) ? value : "";
    public double Number(string key, double fallback) => double.TryParse(Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    public bool On(string key) => Text(key) == "true";
}

/// <param name="Message">Kurz auf Deutsch, was herauskam, etwa „4/4 Antworten, Ø 0,2 ms“.</param>
/// <param name="Values">Messwerte nach ihrem Schlüssel aus der Beschreibung.</param>
/// <param name="Status">Was der Sensor von sich aus erkennt. Grenzwerte können es nur verschärfen.</param>
public sealed record SensorReading(string Message, IReadOnlyDictionary<string, double> Values, SensorStatus Status = SensorStatus.Ok)
{
    /// <summary>Längerer Text dazu, etwa der Weg zum Ziel (ab 0.83.0). Als eigenes Feld, damit ältere Sensoren weiter passen.</summary>
    public string? Detail { get; init; }
}
