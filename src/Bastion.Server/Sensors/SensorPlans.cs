using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Extensions;
using Bastion.Sensors;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Server.Sensors;

/// <summary>Was in der Auswahl unter „Vorschau“ steht: ein Sensor, den es noch nicht gibt. Lässt sich nicht auswählen.</summary>
/// <param name="Id">Kommt ein Sensor mit dieser Kennung, verschwindet der Eintrag von selbst.</param>
/// <param name="InProgress">true = „In Entwicklung“, sonst „Geplant“.</param>
public sealed record SensorPlan(string Id, string Title, string Category, string Text, bool InProgress = false, string? Icon = null);

/// <summary>
/// Die Vorschau-Liste (ab 0.76.1). Eine liegt dem Image bei (plans.json), eine neuere kommt signiert von GitHub, aus demselben Release wie die Sensoren. So
/// ändert sich die Vorschau ohne Update von Bastion. Übersetzungen bringt sie selbst mit.
/// </summary>
public sealed partial record SensorPlans(int Format, string Version, IReadOnlyList<SensorPlan> Plans, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Texts = null)
{
    public const string Header = "BASTION-PLANS 1", SettingKey = "sensors.plans";
    public const int MaxBytes = 512 * 1024, MaxPlans = 500;

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}\z")] private static partial Regex VersionPattern();
    [GeneratedRegex(@"^[A-Za-z0-9 .,\-]{1,600}\z")] private static partial Regex IconPattern();

    /// <summary>Was der Herausgeber unterschreibt.</summary>
    public static byte[] Payload(ReadOnlySpan<byte> json) => Encoding.UTF8.GetBytes($"bastion-plans:v1\n{SensorPackage.HashOf(json)}");

    /// <summary>Datei des Herausgebers: Kennung, Signatur, danach die Liste.</summary>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public static SensorPlans OpenSigned(byte[] file, string publicKey = PublisherKey.Base64)
    {
        var first = Array.IndexOf(file, (byte)'\n');
        var second = first < 0 ? -1 : Array.IndexOf(file, (byte)'\n', first + 1);
        if (file.Length > MaxBytes || second is < 0 or > 200 || Encoding.ASCII.GetString(file, 0, first).TrimEnd('\r') != Header) throw new SensorException("Das ist keine signierte Vorschau-Liste für Bastion.");
        var signature = new byte[Ed25519.SignatureSize + 3];
        var json = file[(second + 1)..];
        if (!Convert.TryFromBase64String(Encoding.ASCII.GetString(file, first + 1, second - first - 1).Trim(), signature, out var n) || n != Ed25519.SignatureSize
            || !Ed25519.Verify(Convert.FromBase64String(publicKey), Payload(json), signature[..n]))
            throw new SensorException("Die Vorschau-Liste ist nicht vom Herausgeber von Bastion signiert oder wurde nachträglich verändert.");
        return Open(json);
    }

    /// <summary>Nur nach geprüfter Signatur oder aus dem eigenen Image.</summary>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public static SensorPlans Open(byte[] json)
    {
        SensorPlans? list;
        try { list = JsonSerializer.Deserialize<SensorPlans>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { list = null; }
        if (list is { Format: > 1 }) throw new SensorException("Die Vorschau-Liste braucht eine neuere Version von Bastion.");
        static bool Text(string? s, int max) => !string.IsNullOrWhiteSpace(s) && s.Length <= max;
        if (list is not { Format: 1, Plans: not null } || !VersionPattern().IsMatch(list.Version ?? "") || list.Plans.Count > MaxPlans || list.Plans.DistinctBy(p => p?.Id).Count() != list.Plans.Count
            || list.Plans.Any(p => p is null || !SensorPackage.IsId(p.Id) || !Text(p.Title, 100) || !Text(p.Category, 40) || !Text(p.Text, 400) || p.Icon is not null && !IconPattern().IsMatch(p.Icon)))
            throw new SensorException("Die Angaben in der Vorschau-Liste sind ungültig.");
        return list;
    }

    public bool IsNewerThan(SensorPlans other) => UpdateSignature.CompareVersions(Version, other.Version) > 0;
}
