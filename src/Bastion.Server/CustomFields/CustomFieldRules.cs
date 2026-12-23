using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Server.Data;

namespace Bastion.Server.CustomFields;

/// <summary>Ziele, Typen und Plattformen eigener Felder und die Prüfung ihrer Werte (ab 0.29.0).</summary>
public static partial class CustomFieldRules
{
    public const int MaxValue = 2000;
    public const int MaxOptions = 100;

    /// <summary>Wo ein Wert festgelegt sein kann, vom allgemeinsten zum genauesten.</summary>
    public static readonly IReadOnlyDictionary<string, string> Scopes = new Dictionary<string, string>
    {
        ["default"] = "Standard", ["customer"] = "Kunde", ["site"] = "Standort", ["device"] = "Gerät",
    };

    /// <summary>Ziel eines Felds. Festlegen lässt es sich am Ziel und an allen Ebenen darüber.</summary>
    public static readonly IReadOnlyDictionary<string, string> Targets = new Dictionary<string, string>
    {
        ["device"] = "Gerät", ["site"] = "Standort", ["customer"] = "Kunde",
    };

    public static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>
    {
        ["text"] = "Text", ["number"] = "Zahl", ["bool"] = "Ja/Nein", ["list"] = "Auswahl", ["date"] = "Datum", ["password"] = "Passwort",
    };

    public static readonly IReadOnlyDictionary<string, string> Platforms = new Dictionary<string, string>
    {
        ["all"] = "Alle Plattformen", ["windows"] = "Windows", ["linux"] = "Linux", ["macos"] = "macOS", [NetworkDevices.NetworkDeviceKinds.Platform] = NetworkDevices.NetworkDeviceKinds.Class,
    };

    private static int Level(string scope) => scope switch { "customer" => 1, "site" => 2, "device" => 3, _ => 0 };

    /// <summary>Darf das Feld an dieser Ebene festgelegt werden? (Ziel Gerät: Kunde, Standort, Gerät.)</summary>
    public static bool SettableAt(CustomFieldEntity field, string scope) => Level(scope) is > 0 and var l && l <= Level(field.Target);

    /// <summary>Gilt das Feld für ein Gerät mit dieser Plattform? Felder für Kunde oder Standort gelten für alle Geräte darunter.</summary>
    public static bool AppliesTo(CustomFieldEntity field, string? osPlatform)
        => field.Platform is "all" or "" || field.Target != "device" || string.Equals(field.Platform, osPlatform, StringComparison.OrdinalIgnoreCase);

    /// <summary>Technischer Name: Buchstabe am Anfang, dann Buchstaben, Ziffern, _ oder -.</summary>
    public static bool ValidTechName(string? name) => name is { Length: > 0 and <= 64 } && TechNameRegex().IsMatch(name);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex TechNameRegex();

    /// <summary>Prüft eine Eingabe-Maske (regulärer Ausdruck). Gibt eine Fehlermeldung zurück oder null.</summary>
    public static string? CheckMask(string mask)
    {
        if (mask.Length == 0) return null;
        try { _ = new Regex(mask, RegexOptions.None, TimeSpan.FromMilliseconds(100)); return null; }
        catch (ArgumentException) { return "Die Eingabe-Maske ist kein gültiger regulärer Ausdruck."; }
    }

    /// <summary>
    /// Prüft und vereinheitlicht einen Wert. Leer = Wert löschen (Rückgabe ""). Wirft
    /// <see cref="ArgumentException"/> mit einer Meldung für die Oberfläche.
    /// </summary>
    public static string Normalize(CustomFieldEntity field, string? raw)
    {
        var v = (raw ?? "").Trim();
        if (v.Length == 0) return "";
        if (field.Type == "password") v = raw!;
        switch (field.Type)
        {
            case "number":
                if (!TryNumber(v, out var n)) throw new ArgumentException($"„{field.Name}“ erwartet eine Zahl.");
                return n.ToString(CultureInfo.InvariantCulture);
            case "bool":
                return v.ToLowerInvariant() switch
                {
                    "true" or "ja" or "1" => "true",
                    "false" or "nein" or "0" => "false",
                    _ => throw new ArgumentException($"„{field.Name}“ erwartet Ja oder Nein."),
                };
            case "list":
                var hit = field.Options.FirstOrDefault(o => o.Equals(v, StringComparison.OrdinalIgnoreCase));
                return hit ?? throw new ArgumentException($"„{v}“ steht nicht in der Auswahl von „{field.Name}“.");
            case "password":
                // Passwörter unverändert (auch Leerzeichen am Rand), nur die Länge begrenzen.
                raw ??= "";
                return raw.Length <= 500 ? raw : throw new ArgumentException($"„{field.Name}“: höchstens 500 Zeichen.");
            case "date":
                if (!TryDate(v, out var d)) throw new ArgumentException($"„{field.Name}“ erwartet ein Datum (TT.MM.JJJJ).");
                return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            default:
                if (v.Length > MaxValue) v = v[..MaxValue];
                if (field.Mask.Length > 0)
                {
                    bool ok;
                    try { ok = Regex.IsMatch(v, "^(?:" + field.Mask + ")$", RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
                    catch (RegexMatchTimeoutException) { ok = false; }
                    if (!ok) throw new ArgumentException($"„{v}“ passt nicht zur Eingabe-Maske von „{field.Name}“.");
                }
                return v;
        }
    }

    /// <summary>Zahl mit Punkt oder Komma als Dezimaltrennzeichen.</summary>
    public static bool TryNumber(string? s, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim().Replace(" ", "");
        if (t.Contains(',') && !t.Contains('.')) t = t.Replace(',', '.');
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Datum als JJJJ-MM-TT oder TT.MM.JJJJ.</summary>
    public static bool TryDate(string? s, out DateOnly value)
        => DateOnly.TryParseExact((s ?? "").Trim(), ["yyyy-MM-dd", "d.M.yyyy", "dd.MM.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out value);

    /// <summary>Optionen einer Auswahl aus dem Eingabefeld (eine pro Zeile oder durch Komma getrennt).</summary>
    public static List<string> ParseOptions(string? raw)
        => (raw ?? "").Split(['\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(o => o.Length <= 100 ? o : o[..100]).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxOptions).ToList();

    /// <summary>Anzeige eines gespeicherten Werts.</summary>
    public static string Display(CustomFieldEntity field, string value) => field.Type switch
    {
        "bool" => value == "true" ? "Ja" : "Nein",
        "password" => "••••••••",
        "number" when TryNumber(value, out var n) => n.ToString(CultureInfo.GetCultureInfo("de-DE")),
        "date" when TryDate(value, out var d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        _ => value,
    };
}
