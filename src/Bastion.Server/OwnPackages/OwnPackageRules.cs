using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.OwnPackages;

/// <summary>Was bei eigenen Paketen erlaubt ist.</summary>
public static partial class OwnPackageRules
{
    public const int MaxExtra = 20, MaxName = 200, MaxDescription = 500, MaxVersions = 100, MaxNames = 5, MaxTimeout = 600, MaxCodes = 20;
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    /// <summary>Reiner Dateiname, der unter Windows geht. null = geht nicht.</summary>
    public static string? FileName(string? name)
    {
        var clean = CleanText.Of((name ?? "").Split('/', '\\')[^1].Trim())?.Normalize(NormalizationForm.FormC);
        return string.IsNullOrEmpty(clean) || clean.Length > 200 || clean.EndsWith('.') || clean.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c)) || Reserved.Contains(clean.Split('.')[0]) ? null : clean;
    }

    [GeneratedRegex("[^a-z0-9]+")] private static partial Regex Rest();

    /// <summary>„Beispiel Warenwirtschaft“ wird „beispiel-warenwirtschaft“.</summary>
    public static string Slug(string name)
    {
        var plain = name.ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss").Normalize(NormalizationForm.FormD);
        var slug = Rest().Replace(plain, "-").Trim('-');
        return slug.Length == 0 ? "paket" : slug.Length <= 50 ? slug : slug[..50].Trim('-');
    }

    public static string? NameProblem(string? name) => string.IsNullOrWhiteSpace(name) ? "Bitte einen Namen angeben." : name.Trim().Length > MaxName ? $"Der Name darf höchstens {MaxName} Zeichen haben." : null;
    public static string? VersionProblem(string? version) => string.IsNullOrWhiteSpace(version) ? "Bitte eine Version angeben." : !Packages.PackageRules.ValidVersion(version.Trim()) || !version.Any(char.IsAsciiDigit) ? "Die Version darf nur Buchstaben, Ziffern, Punkte und Bindestriche enthalten, zum Beispiel 12.4.1." : null;
    public static string? InstalledAsProblem(string? name) => name is null ? null : name.Length > Packages.PackageRules.MaxInstalledAs ? $"„Installiert als“ darf höchstens {Packages.PackageRules.MaxInstalledAs} Zeichen haben." : name.Trim('*', ' ').Length < 3 ? "„Installiert als“ braucht mindestens drei Zeichen." : null;

    // ---------- Codes ----------

    public static IReadOnlyList<OwnExitCode> Codes(string json)
    {
        try { return JsonSerializer.Deserialize<List<OwnExitCode>>(json, OwnPackaging.Json) ?? []; }
        catch (JsonException) { return []; }
    }
    public static string ToJson(IEnumerable<OwnExitCode> codes) => JsonSerializer.Serialize(codes, OwnPackaging.Json);

    /// <summary>„0, 5“ aus einem Textfeld.</summary>
    /// <returns>null = darin steht etwas anderes als Zahlen.</returns>
    public static List<int>? Numbers(string? text)
    {
        List<int> result = [];
        foreach (var part in (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(part[2..], System.Globalization.NumberStyles.HexNumber, null, out var hex)) result.Add(unchecked((int)hex));
            else if (int.TryParse(part, System.Globalization.CultureInfo.InvariantCulture, out var n)) result.Add(n);
            else return null;
        }
        return [.. result.Distinct()];
    }
}
