using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Data;

namespace Bastion.Server.Checks;

/// <summary>
/// Zertifikat einer Fernwartungskarte (ab 0.92.0). Solche Karten stellen es sich selbst aus, prüfen lässt es sich also nur daran, dass es dasselbe bleibt: Bastion merkt sich
/// das erste und gibt es dem messenden Gerät mit. Zeigt die Karte ein anderes, meldet sich der Sensor nicht mehr an, bis jemand das neue bestätigt.
/// </summary>
/// <param name="At">Adresse und Port, für die es gilt. Für eine andere Karte fängt Bastion von vorn an.</param>
/// <param name="Known">Fingerabdruck (SHA-256).</param>
/// <param name="By">Wer es bestätigt hat, null = beim ersten Mal gemerkt.</param>
/// <param name="Offered">Das andere, das die Karte zuletzt gezeigt hat.</param>
public sealed record CardCertificate(string At, string? Known = null, DateTimeOffset? SinceUtc = null, string? By = null, string? Offered = null, DateTimeOffset? OfferedUtc = null)
{
    /// <summary>Feld im Sensor, das den Fingerabdruck aufnimmt. Sensoren ohne dieses Feld betrifft das alles nicht.</summary>
    public const string Field = "certificate";
    /// <summary>So beginnt die Zeile, wenn die Karte ein Zertifikat gezeigt hat: in einer Liste die zweite, sonst die letzte. Steht genauso im Sensor.</summary>
    private const string Line = "Zertifikat: ";

    public static bool Uses(SensorManifest? sensor) => sensor is { Server: false, Subject: not null } && sensor.Fields.Any(f => f.Key == Field);

    public static string? Clean(string? text) => text is null ? null : new string([.. text.Where(char.IsAsciiHexDigit).Select(char.ToUpperInvariant)]) is { Length: 64 } hex ? hex : null;

    /// <summary>Was die Karte bei dieser Messung gezeigt hat.</summary>
    public static string? Shown(string? detail)
    {
        if (detail is null) return null;
        // Keine andere Zeile zählt: In allen übrigen stehen Texte, die von der Karte kommen.
        var line = detail.StartsWith(CheckParts.Start + "\n", StringComparison.Ordinal) ? detail[(CheckParts.Start.Length + 1)..].Split('\n', 2)[0] : detail[(detail.LastIndexOf('\n') + 1)..];
        return line.StartsWith(Line, StringComparison.Ordinal) && line.Length == Line.Length + 64 ? Clean(line[Line.Length..]) : null;
    }

    /// <param name="host">Das Gerät selbst, falls der Check keine Adresse nennt.</param>
    public static string Place(SensorManifest sensor, IReadOnlyDictionary<string, string> settings, string host)
        => $"{(settings.GetValueOrDefault(sensor.Subject!) is { Length: > 0 } address ? address : host).Trim().ToLowerInvariant()}:{(settings.GetValueOrDefault("port") is { Length: > 0 } port && port != "0" ? port : "443")}";

    /// <summary>Im Check von Hand eingetragen. Dann gilt nur der.</summary>
    public static string? Fixed(IReadOnlyDictionary<string, string> settings) => settings.GetValueOrDefault(Field) is { Length: > 0 } text ? text : null;

    public static CardCertificate? Read(string? json)
    {
        try { return json is null ? null : JsonSerializer.Deserialize<CardCertificate>(json) is { At: not null } known ? known : null; }
        catch (JsonException) { return null; }
    }

    public string Write() => JsonSerializer.Serialize(this);

    /// <summary>Der Stand nach einer Messung, bei der die Karte <paramref name="shown"/> gezeigt hat.</summary>
    /// <param name="pinned">Im Check fest eingetragen.</param>
    public static CardCertificate After(CardCertificate? before, string at, string shown, string? pinned, DateTimeOffset now)
    {
        var known = before?.At == at ? before : new(at);
        // Der eingetragene ist zugleich der gemerkte, damit ihn auch noch jemand kennt, wenn das Feld wieder leer ist.
        if (pinned is not null && Clean(pinned) is { } wanted && wanted != known.Known) known = new(at, wanted, now);
        if (known.Known is null && pinned is null) return new(at, shown, now);
        return known.Known == shown ? known with { Offered = null, OfferedUtc = null } : known.Offered == shown ? known : known with { Offered = shown, OfferedUtc = now };
    }
}
