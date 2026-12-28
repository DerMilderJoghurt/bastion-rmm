using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Extensions;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Sensors;

/// <summary>Fehler in einem Sensor-Paket, der Text ist für die Oberfläche.</summary>
public sealed class SensorException(string message) : Exception(message);

/// <summary>
/// Paket eines Sensors: ein ZIP mit sensor.json und sensor.dll, für alle Systeme dasselbe. Als Datei zum Herunterladen und Hochladen stehen davor zwei
/// Kopfzeilen (Kennung und Signatur des Herausgebers), so nimmt der Server sie an. An die Agents geht nur das ZIP, unterschrieben mit dem Schlüssel des
/// eigenen Servers, dem sie auch bei Updates vertrauen.
/// </summary>
/// <param name="Programs">Prüfsummen der Programme für Geräte, deren Agent ohne .NET läuft (ab 0.88.0). Die Programme selbst liegen daneben im Release.</param>
public sealed partial record SensorPackage(SensorManifest Manifest, byte[] Assembly, byte[] Zip, string Sha256, IReadOnlyDictionary<string, SensorProgramDto> Programs)
{
    public const string Header = "BASTION-SENSOR 1", Extension = ".bastion-sensor";
    public const int Api = 1, MaxBytes = 4 * 1024 * 1024;
    /// <summary>Größer ist kein Programm, weder gepackt noch entpackt. Der Agent prüft dasselbe.</summary>
    public const long MaxProgram = 64 * 1024 * 1024;

    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,31}\z")] private static partial Regex IdPattern();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]{0,31}\z")] private static partial Regex KeyPattern();
    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}\z")] private static partial Regex VersionPattern();
    [GeneratedRegex(@"^[A-Za-z0-9 .,\-]{1,600}\z")] private static partial Regex IconPattern();

    [GeneratedRegex(@"^[a-z0-9]{1,16}-[a-z0-9]{1,16}\z")] private static partial Regex PlatformPattern();
    [GeneratedRegex(@"^[0-9a-f]{64}\z")] private static partial Regex HashPattern();

    public static bool IsPlatform(string? value) => value is not null && PlatformPattern().IsMatch(value);
    public static bool IsId(string? value) => value is not null && IdPattern().IsMatch(value);
    public static string HashOf(ReadOnlySpan<byte> zip) => Convert.ToHexStringLower(SHA256.HashData(zip));

    /// <summary>Was der Herausgeber unterschreibt.</summary>
    public static byte[] PublisherPayload(ReadOnlySpan<byte> zip) => Encoding.UTF8.GetBytes($"bastion-sensor:v1\n{HashOf(zip)}");

    /// <summary>Datei des Herausgebers, von GitHub oder hochgeladen.</summary>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public static SensorPackage OpenSigned(byte[] file, string publicKey = PublisherKey.Base64)
    {
        if (file.Length > MaxBytes) throw new SensorException("Die Datei ist zu groß für einen Sensor.");
        var first = Array.IndexOf(file, (byte)'\n');
        var second = first < 0 ? -1 : Array.IndexOf(file, (byte)'\n', first + 1);
        if (second is < 0 or > 200 || Encoding.ASCII.GetString(file, 0, first).TrimEnd('\r') != Header) throw new SensorException("Das ist kein signierter Sensor für Bastion.");
        var signature = new byte[Ed25519.SignatureSize + 3];
        var zip = file[(second + 1)..];
        if (!Convert.TryFromBase64String(Encoding.ASCII.GetString(file, first + 1, second - first - 1).Trim(), signature, out var n) || n != Ed25519.SignatureSize
            || !Ed25519.Verify(Convert.FromBase64String(publicKey), PublisherPayload(zip), signature[..n]))
            throw new SensorException("Der Sensor ist nicht vom Herausgeber von Bastion signiert oder wurde nachträglich verändert.");
        return Open(zip);
    }

    /// <summary>Nur nach geprüfter Signatur oder aus dem eigenen Image.</summary>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public static SensorPackage Open(byte[] zip)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var manifest = JsonSerializer.Deserialize<SensorManifest>(Read(archive, "sensor.json"), JsonSerializerOptions.Web) ?? throw new JsonException();
            Validate(manifest);
            return new SensorPackage(manifest, manifest.Server && archive.GetEntry("sensor.dll") is null ? [] : Read(archive, "sensor.dll"), zip, HashOf(zip), archive.GetEntry("programs.json") is null ? NoPrograms : ReadPrograms(Read(archive, "programs.json")));
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { throw new SensorException("Der Inhalt des Sensors ist nicht lesbar."); }
    }

    public static IReadOnlyDictionary<string, SensorProgramDto> NoPrograms { get; } = new Dictionary<string, SensorProgramDto>();

    /// <exception cref="JsonException">Nicht lesbar oder unzulässig.</exception>
    public static IReadOnlyDictionary<string, SensorProgramDto> ReadPrograms(byte[] json)
    {
        var programs = JsonSerializer.Deserialize<Dictionary<string, SensorProgramDto?>>(json, JsonSerializerOptions.Web) ?? throw new JsonException();
        static bool Hash(string? s) => s is not null && HashPattern().IsMatch(s);
        return programs.Count <= 40 && programs.All(p => IsPlatform(p.Key) && p.Value is { Bytes: > 0 and <= MaxProgram, Size: > 0 and <= MaxProgram } v && Hash(v.File) && Hash(v.Sha256))
            ? programs.ToDictionary(p => p.Key, p => p.Value!) : throw new JsonException();
    }

    /// <summary>Gleicher Inhalt ergibt immer dieselben Bytes, sonst lüde jedes Gerät nach jedem Neustart des Servers neu.</summary>
    public static byte[] Pack(byte[] manifest, byte[] assembly, byte[]? programs = null)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in new[] { ("sensor.json", manifest), ("sensor.dll", assembly), ("programs.json", programs) })
            {
                if (content is null) continue;
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var target = entry.Open();
                target.Write(content);
            }
        return stream.ToArray();
    }

    private static byte[] Read(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new SensorException($"Im Sensor fehlt {name}.");
        using var stream = entry.Open();
        // Die angegebene Länge kann falsch sein, deshalb zählt, was wirklich herauskommt.
        var buffer = new byte[MaxBytes + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return length <= MaxBytes ? buffer[..length] : throw new SensorException($"{name} im Sensor ist zu groß.");
    }

    internal static void Validate(SensorManifest m)
    {
        if (m.Format != 1 || m.Api > Api) throw new SensorException($"Dieser Sensor braucht eine neuere Version von Bastion{(UpdateSignature.IsValidVersion(m.MinServer) ? $", mindestens {m.MinServer}" : "")}.");
        static bool Unique(IEnumerable<string?> keys) => keys.ToList() is var list && list.All(k => k is not null && KeyPattern().IsMatch(k)) && list.Distinct().Count() == list.Count;
        static bool Text(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 300;
        var values = m.Values?.Select(v => v.Key).ToHashSet() ?? [];
        if (!IsId(m.Id) || !Text(m.Name) || m.Name.Length > 40 || !Text(m.Entry) || !Text(m.Category) || string.IsNullOrWhiteSpace(m.Description) || !VersionPattern().IsMatch(m.Version ?? "")
            || !UpdateSignature.IsValidVersion(m.MinServer) || !UpdateSignature.IsValidVersion(m.MinAgent) || m.IntervalSeconds < 60 || m.TimeoutSeconds is < 1 or > 600 || m.LiveSeconds is < 1 or > 300 || m.Confirm is < 1 or > 20
            || m.LiveSettings?.Keys.Any(k => m.Fields?.Any(f => f.Key == k) != true) == true
            || m.Icon is not null && !IconPattern().IsMatch(m.Icon)
            || m.Fields is null || !Unique(m.Fields.Select(f => f.Key)) || m.Fields.Any(f => !Text(f.Label) || f.Type is not ("text" or "host" or "number" or "switch" or "choice") || f.Type == "choice" && f.Choices is not { Count: > 0 }
                || f.Secret && (f.Type != "text" || f.Default is not null) || f.When?.Any(w => f.Required || w.Value is not { Count: > 0 } || m.Fields.All(x => x.Key != w.Key || x.Type != "choice")) == true)
            || m.Values is null || !Unique(m.Values.Select(v => v.Key)) || m.Values.Any(v => !Text(v.Label) || v.Decimals is < 0 or > 6)
            || m.Limits is null || !Unique(m.Limits.Select(l => l.Key)) || m.Limits.Any(l => !Text(l.Label) || !values.Contains(l.Value) || l.Level is not ("warning" or "error"))
            || m.Subject is not null && m.Fields.All(f => f.Key != m.Subject)
            || m.Traps is not null && (!m.Server || m.Fields.All(f => f.Key != m.Traps || f.Type != "choice"))
            || m.View is null || !Text(m.View.Title) || !values.Contains(m.View.Main) || m.View.Lines is not { Count: > 0 } || m.View.Lines.Any(l => !Text(l.Label) || !values.Contains(l.Value))
            || m.View.More is { } charts && charts.Any(c => !Text(c.Title) || c.Lines is not { Count: > 0 } || c.Lines.Any(l => !Text(l.Label) || !values.Contains(l.Value)))
            || m.View.Tiles is null || m.View.Tiles.Any(t => !Text(t.Label) || !values.Contains(t.Value) || t.Of is not ("last" or "avg" or "min" or "max")))
            throw new SensorException("Die Angaben im Sensor sind ungültig.");
    }
}
