using System.Security.Cryptography;
using System.Text;
using Bastion.Sensors;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Server.Checks;

/// <summary>
/// Kennwörter in den Einstellungen eines Checks (ab 0.86.0). Gespeichert und im Browser steht nur die verschlüsselte Fassung. Sie gilt für genau eine Adresse:
/// Wer einen Check auf einen anderen Server umstellt, muss das Kennwort neu eingeben, sonst ließe es sich so dorthin schicken. Im Klartext bekommt es nur das Gerät, das misst.
/// </summary>
public sealed class CheckSecrets(IDataProtectionProvider dataProtection)
{
    private const string Mark = "enc:";
    public const int MaxLength = 200;

    private IDataProtector For(string sensor, string field) => dataProtection.CreateProtector("Bastion.Check.Secrets.v1", sensor, field);
    private static string Bound(string? address) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((address ?? "").Trim().ToLowerInvariant())).AsSpan(0, 8));
    private static string? Address(SensorManifest sensor, IReadOnlyDictionary<string, string> settings) => sensor.Subject is { } key ? settings.GetValueOrDefault(key) : null;

    public static bool Any(SensorManifest sensor) => sensor.Fields.Any(f => f.Secret);

    /// <summary>Beschreibung ohne die Kennwortfelder.</summary>
    public static SensorManifest Open(SensorManifest sensor) => Any(sensor) ? sensor with { Fields = [.. sensor.Fields.Where(f => !f.Secret)] } : sensor;

    /// <summary>Verschlüsselt neu eingegebene Kennwörter und prüft, ob die schon verschlüsselten noch zur Adresse passen.</summary>
    /// <returns>Nur die Kennwortfelder, die etwas enthalten, oder das Problem in Worten.</returns>
    public (Dictionary<string, string> Secrets, string? Problem) Seal(SensorManifest sensor, IReadOnlyDictionary<string, string> settings)
    {
        var (result, address) = (new Dictionary<string, string>(StringComparer.Ordinal), Bound(Address(sensor, settings)));
        foreach (var field in sensor.Fields.Where(f => f.Secret))
        {
            // Leerzeichen am Rand können zum Kennwort gehören.
            var value = settings.GetValueOrDefault(field.Key) ?? "";
            if (value.Length == 0) continue;
            if (value.StartsWith(Mark, StringComparison.Ordinal))
            {
                if (Read(sensor.Id, field.Key, value) is not { } known) return (result, $"Bitte „{field.Label}“ neu eingeben, das gespeicherte ist nicht mehr lesbar.");
                if (known.Address != address) return (result, $"Die Adresse hat sich geändert. Bitte „{field.Label}“ neu eingeben.");
                result[field.Key] = value;
            }
            else if (value.Length > MaxLength || value.Any(char.IsControl)) return (result, $"„{field.Label}“ ist ungültig.");
            else result[field.Key] = Mark + For(sensor.Id, field.Key).Protect($"{address}{value}");
        }
        return (result, null);
    }

    private (string Address, string Value)? Read(string sensor, string field, string sealedValue)
    {
        try { return For(sensor, field).Unprotect(sealedValue[Mark.Length..]) is { Length: > 16 } text ? (text[..16], text[16..]) : null; }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Mit lesbaren Kennwörtern, nur für das Gerät, das misst.</summary>
    public IReadOnlyDictionary<string, string> Reveal(SensorManifest? sensor, IReadOnlyDictionary<string, string> settings)
    {
        if (sensor is null || !Any(sensor)) return settings;
        var result = new Dictionary<string, string>(settings);
        foreach (var field in sensor.Fields.Where(f => f.Secret))
            if (result.TryGetValue(field.Key, out var value) && value.StartsWith(Mark, StringComparison.Ordinal)) result[field.Key] = Read(sensor.Id, field.Key, value)?.Value ?? "";
        return result;
    }

    /// <summary>Für den Verlauf der Änderungen, ohne das Kennwort zu nennen.</summary>
    public static (string Label, string From, string To) Changes(SensorField field, string from, string to) => (field.Label, from.Length == 0 ? "–" : "••••", to.Length == 0 ? "–" : from.Length == 0 ? "••••" : "neu gesetzt");

    /// <summary>Ohne Kennwörter, zum Beispiel für eine Vorlage.</summary>
    public static Dictionary<string, string>? Strip(SensorManifest? sensor, Dictionary<string, string>? settings)
        => settings is null || sensor is null ? settings : settings.Where(s => !sensor.Fields.Any(f => f.Secret && f.Key == s.Key)).ToDictionary(s => s.Key, s => s.Value);
}
