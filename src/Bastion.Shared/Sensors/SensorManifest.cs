using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Bastion.Sensors;

/// <summary>
/// Beschreibung eines Sensors, sensor.json im Paket. Bastion baut daraus den Dialog, die Grenzwerte, das Diagramm und die Kacheln. Ein neuer Sensor braucht
/// deshalb kein Update von Bastion.
/// </summary>
/// <param name="Api">Stand der Schnittstelle <see cref="ISensor"/>, gegen den er gebaut ist.</param>
/// <param name="Entry">Klasse in sensor.dll, die <see cref="ISensor"/> umsetzt.</param>
/// <param name="IntervalSeconds">Vorschlag für einen neuen Check.</param>
/// <param name="TimeoutSeconds">So lange darf eine Messung höchstens dauern.</param>
/// <param name="Subject">Feld, das sagt, was gemessen wird, etwa die Adresse.</param>
/// <param name="Platforms">windows, linux, macos. Leer = alle.</param>
/// <param name="LiveSeconds">Abstand zwischen zwei Messungen im Live-Betrieb. Den gibt es bei jedem Sensor.</param>
/// <param name="LiveSettings">Felder, die im Live-Betrieb einen festen Wert haben.</param>
/// <param name="Server">Bastion wertet ihn selbst aus dem aus, was es vom Gerät schon hat (ab 0.83.0). Das Gerät bekommt davon nichts. Der Code dazu steckt im Server oder als <see cref="ISnmpSensor"/> im Paket (ab 0.110.0).</param>
/// <param name="Network">Gilt aus einem Check-Paket auch für Netzwerkgeräte ohne Agent (ab 0.83.0). Bleibt das Feld aus <paramref name="Subject"/> dort leer, ist das Gerät selbst gemeint.</param>
/// <param name="Confirm">Vorschlag, nach wie vielen Messungen in Folge ein neuer Check meldet.</param>
/// <param name="UsesLimits">Er nennt die Grenzwerte in seiner Meldung (ab 0.92.0) und bekommt sie deshalb als Felder mit, siehe <see cref="LimitPrefix"/>. Bewerten tut sie weiter der Agent.</param>
/// <param name="Traps">Auswahlfeld. Steht es nicht auf „off“, nimmt das messende Gerät SNMP-Traps von der überwachten Adresse an (ab 0.110.0). Nur mit <paramref name="Server"/>.</param>
/// <param name="Texts">Übersetzungen je Sprache: deutscher Text, übersetzter Text.</param>
public sealed record SensorManifest(int Format, int Api, string Id, string Name, string Version, string MinServer, string MinAgent, string Entry, string Category, string Description,
    IReadOnlyList<SensorField> Fields, IReadOnlyList<SensorValue> Values, IReadOnlyList<SensorLimit> Limits, SensorView View, int IntervalSeconds = 900, int TimeoutSeconds = 60,
    string? Subject = null, string? Icon = null, IReadOnlyList<string>? Tags = null, IReadOnlyList<string>? Platforms = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Texts = null, int LiveSeconds = 15, IReadOnlyDictionary<string, string>? LiveSettings = null,
    bool Server = false, bool Network = false, int Confirm = 1, bool UsesLimits = false, string? Traps = null)
{
    /// <summary>„limit.lifeError“</summary>
    public const string LimitPrefix = "limit.";

    public bool Runs(string? platform) => Platforms is not { Count: > 0 } || platform is not null && Platforms.Contains(platform);
}

/// <summary>Ein Feld im Reiter „Einstellungen“.</summary>
/// <param name="Type">text, host, number, switch oder choice.</param>
/// <param name="Choices">Nur bei „choice“: Wert und Beschriftung.</param>
/// <param name="Secret">Kennwort (ab 0.86.0). Der Server speichert es verschlüsselt und zeigt es niemandem mehr. Nur bei „text“.</param>
/// <param name="When">Das Feld steht nur im Dialog, wenn diese Auswahlfelder einen der Werte haben (ab 0.86.0). Ohne den Haken bei „Required“, weil ältere Server es immer zeigen.</param>
public sealed record SensorField(string Key, string Label, string Type, string? Default = null, bool Required = false, double? Min = null, double? Max = null, string? Unit = null,
    string? Hint = null, string? Placeholder = null, IReadOnlyList<SensorChoice>? Choices = null, bool Secret = false, IReadOnlyDictionary<string, IReadOnlyList<string>>? When = null);
public sealed record SensorChoice(string Value, string Label);

public sealed record SensorValue(string Key, string Label, string? Unit = null, int Decimals = 0);

/// <summary>Ein Grenzwert. Jeder lässt sich ausschalten.</summary>
/// <param name="Value">Messwert, den er prüft.</param>
/// <param name="Level">warning oder error.</param>
/// <param name="Below">true: schlecht ist, was darunter liegt.</param>
/// <param name="Default">null = von Anfang an aus.</param>
public sealed record SensorLimit(string Key, string Label, string Value, string Level, double? Default = null, bool Below = false, double? Min = null, double? Max = null)
{
    public SensorStatus Status => Level == "error" ? SensorStatus.Error : SensorStatus.Warning;
    public bool Hit(double value, double limit) => Below ? value <= limit : value >= limit;
}

/// <summary>Einzelansicht eines Checks.</summary>
/// <param name="Title">Überschrift des Diagramms.</param>
/// <param name="Main">Messwert für die Spalte in der Liste der Messungen.</param>
public sealed record SensorView(string Title, string Main, IReadOnlyList<SensorLine> Lines, IReadOnlyList<SensorTile> Tiles, IReadOnlyList<SensorChart>? More = null);
/// <summary>Weiteres Diagramm unter dem ersten (ab 0.110.0). Die Einheit ist die des ersten Werts.</summary>
public sealed record SensorChart(string Title, IReadOnlyList<SensorLine> Lines);
public sealed record SensorLine(string Value, string Label);
/// <param name="Of">last, avg, min oder max über den Zeitraum.</param>
public sealed record SensorTile(string Label, string Value, string Of);

/// <summary>Prüft, was in einem Check eingestellt ist, und bewertet Messwerte. Server und Agent rechnen damit gleich.</summary>
public static partial class SensorRules
{
    [GeneratedRegex(@"^(?=.{1,253}\z)[A-Za-z0-9_](?:[A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?(?:\.[A-Za-z0-9_](?:[A-Za-z0-9_-]{0,61}[A-Za-z0-9_])?)*\.?\z")] private static partial Regex HostName();
    [GeneratedRegex(@"^[\d.]+\z")] private static partial Regex Digits();
    private const int MaxText = 500;

    /// <summary>Name oder IP-Adresse, ohne Protokoll und Pfad.</summary>
    public static bool IsHost(string value)
    {
        if (IPAddress.TryParse(value, out var ip)) return value.Contains(':') || value.Split('.').Length == 4 && ip.ToString() == value;
        // Eine unvollständige IPv4-Adresse ist kein Name.
        if (Digits().IsMatch(value)) return false;
        try { return HostName().IsMatch(new IdnMapping().GetAscii(value)); }
        catch (ArgumentException) { return HostName().IsMatch(value); }
    }

    public static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
    public static double? Parse(string? value) => double.TryParse(value?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    /// <summary>Nur bekannte Felder, sauber geschrieben. Bei einem Problem steht in Problem ein Text für die Oberfläche.</summary>
    public static (Dictionary<string, string> Settings, string? Problem) Settings(SensorManifest sensor, IReadOnlyDictionary<string, string> given)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in sensor.Fields)
        {
            var value = (given.GetValueOrDefault(field.Key) ?? field.Default ?? "").Trim();
            if (field.Type == "switch") { result[field.Key] = value == "true" ? "true" : "false"; continue; }
            if (value.Length == 0)
            {
                if (field.Required) return (result, $"Bitte „{field.Label}“ ausfüllen.");
                if (field.Type == "number" && field.Default is { } usual) result[field.Key] = usual;
                continue;
            }
            if (value.Length > MaxText || value.Any(char.IsControl)) return (result, $"„{field.Label}“ ist ungültig.");
            switch (field.Type)
            {
                case "host" when !IsHost(value): return (result, $"„{field.Label}“ braucht einen Namen oder eine IP-Adresse, ohne http:// und ohne Pfad.");
                case "choice" when field.Choices?.Any(c => c.Value == value) != true: return (result, $"„{field.Label}“ ist ungültig.");
                case "number":
                    if (Parse(value) is not { } n || n < field.Min || n > field.Max) return (result, $"„{field.Label}“ muss zwischen {Text(field.Min ?? 0)} und {Text(field.Max ?? int.MaxValue)} liegen.");
                    value = Number(n);
                    break;
            }
            result[field.Key] = value;
        }
        return (result, null);
    }

    /// <summary>Eingeschaltete Grenzwerte.</summary>
    public static (Dictionary<string, double> Limits, string? Problem) Limits(SensorManifest sensor, IReadOnlyDictionary<string, double> given)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var limit in sensor.Limits)
        {
            if (!given.TryGetValue(limit.Key, out var value)) continue;
            if (!double.IsFinite(value) || value < (limit.Min ?? 0) || value > (limit.Max ?? 1e12)) return (result, $"„{limit.Label}“ muss zwischen {Text(limit.Min ?? 0)} und {Text(limit.Max ?? 1e12)} liegen.");
            result[limit.Key] = value;
        }
        return (result, null);
    }

    public static Dictionary<string, double> UsualLimits(SensorManifest sensor) => sensor.Limits.Where(l => l.Default is not null).ToDictionary(l => l.Key, l => l.Default!.Value);

    /// <summary>Schlimmster überschrittener Grenzwert.</summary>
    public static SensorStatus Rate(SensorManifest sensor, IReadOnlyDictionary<string, double> limits, SensorReading reading)
    {
        if (reading.Status is SensorStatus.Error or SensorStatus.Unknown or SensorStatus.NotAvailable) return reading.Status;
        var status = reading.Status;
        foreach (var limit in sensor.Limits)
            if (limits.TryGetValue(limit.Key, out var at) && reading.Values.TryGetValue(limit.Value, out var value) && limit.Hit(value, at) && limit.Status > status) status = limit.Status;
        return status;
    }

    /// <summary>Mittelwert mehrerer Messungen, bei Höchst- und Tiefstwerten des Sensors der höchste und tiefste.</summary>
    public static Dictionary<string, double> Combine(SensorManifest? sensor, IEnumerable<IReadOnlyDictionary<string, double>> values)
        => values.SelectMany(v => v).GroupBy(v => v.Key).ToDictionary(g => g.Key, g => Kind(sensor, g.Key) switch { "max" => g.Max(v => v.Value), "min" => g.Min(v => v.Value), _ => Math.Round(g.Average(v => v.Value), 4) });

    /// <summary>max, min oder avg.</summary>
    public static string Kind(SensorManifest? sensor, string value) => sensor?.View.Tiles.FirstOrDefault(t => t.Value == value && t.Of is "min" or "max")?.Of is { } of && sensor.View.Main != value ? of : "avg";

    // Auch der Agent prüft damit, und der läuft ohne Sprachdaten.
    private static readonly NumberFormatInfo German = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };
    private static string Text(double n) => n.ToString("#,0.##", German);
}
