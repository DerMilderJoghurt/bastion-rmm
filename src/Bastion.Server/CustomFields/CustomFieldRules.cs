using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Server.Data;

namespace Bastion.Server.CustomFields;

/// <summary>Ziele und Typen eigener Felder und die Prüfung ihrer Werte (ab 0.29.0).</summary>
public static partial class CustomFieldRules
{
    public const int MaxValue = 2000, MaxLongValue = 10_000, MaxScript = 20_000;
    public const int MaxOptions = 100;
    /// <summary>Netzwerkgeräte mit Agent (ab 0.82.2). Bis dahin zählten sie zu „linux“, die Migration DeviceClasses hat die Felder angepasst.</summary>
    public const string AgentNetwork = "netagent";

    /// <param name="Device">Geräteart, sonst Standort oder Kunde.</param>
    public sealed record Target(string Key, string Label, string One, string Hint, bool Device);

    /// <summary>Wo sich ein Feld festlegen lässt (ab 0.70.2). Jedes Gerät gehört zu genau einer Geräteart.</summary>
    public static readonly IReadOnlyList<Target> Targets =
    [
        new("server", "Server", "Server", "Windows-Server", true),
        new("client", "Clients", "Client", "Windows-PCs und Notebooks", true),
        new("mac", "Mac", "Mac", "Alle Macs", true),
        new("linux", "Linux", "Linux-Gerät", "PCs und Server mit Linux", true),
        new(AgentNetwork, "Netzwerkgeräte mit Agent", NetworkDevices.NetworkDeviceKinds.AgentClass, "Firewalls, NAS und Router mit Bastion-Agent", true),
        new("network", "Netzwerkgeräte", "Netzwerkgerät", "Geräte ohne Agent", true),
        new("site", "Standort", "Standort", "Am Standort selbst", false),
        new("customer", "Kunde", "Kunde", "Beim Kunden selbst", false),
    ];

    private static readonly HashSet<string> DeviceTargets = [.. Targets.Where(t => t.Device).Select(t => t.Key)];

    /// <summary>Geräteart eines Geräts mit Agent.</summary>
    public static string KindOf(AgentEntity a) => KindOf(a.OsPlatform, a.EffectiveDeviceType);

    public static string KindOf(string? platform, string? deviceType) => platform switch
    {
        "macos" => "mac", _ when AgentEntity.Normalize(deviceType) == NetworkDevices.NetworkDeviceKinds.AgentClass => AgentNetwork, "linux" or "freebsd" => "linux", NetworkDevices.NetworkDeviceKinds.Platform => "network",
        _ => AgentEntity.Normalize(deviceType) == "Server" ? "server" : "client",
    };

    public static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>
    {
        ["text"] = "Text", ["multiline"] = "Mehrzeiliger Text", ["number"] = "Zahl", ["bool"] = "Ja/Nein", ["list"] = "Auswahlliste", ["date"] = "Datum",
        ["link"] = "Link", ["email"] = "E-Mail", ["phone"] = "Telefon", ["user"] = "Bastion-Benutzer", ["password"] = "Passwort",
    };

    /// <summary>Gibt es das Feld an dieser Stelle? Nur dort lässt es sich festlegen. <paramref name="at"/> ist eine Geräteart, „site“ oder „customer“.</summary>
    public static bool SettableAt(CustomFieldEntity field, string at) => field.Targets.Contains(at);

    /// <summary>Gibt es das Feld an irgendeiner Art von Gerät?</summary>
    public static bool ForDevices(CustomFieldEntity field) => field.Targets.Any(DeviceTargets.Contains);

    /// <summary>
    /// Lässt sich ein Gerät dieser Art nach dem Feld auswählen? Nur für Zuweisungen: Dort zählt bei einem Feld nur für Kunde oder
    /// Standort dessen Wert („alle Geräte von Kunden mit Vertrag Plus“), auch wenn das Gerät ihn nicht erbt.
    /// </summary>
    public static bool AppliesTo(CustomFieldEntity field, string kind) => field.Targets.Contains(kind) || !ForDevices(field) || Inherits(field, kind);

    /// <summary>Erbt diese Geräteart oder der Standort Werte von weiter oben?</summary>
    public static bool Inherits(CustomFieldEntity field, string kind) => field.InheritTo.Contains(kind) && (SettableAt(field, "customer") || kind != "site" && SettableAt(field, "site"));

    /// <summary>Wer sich beim Vererben wählen lässt: Standort und alle Gerätearten.</summary>
    public static readonly IReadOnlyList<Target> Heirs = [Targets.First(t => t.Key == "site"), .. Targets.Where(t => t.Device)];

    /// <summary>
    /// Wonach eine Zuweisung ein Gerät auswählt: nach dem Wert vom Gerät. Der vom Standort oder Kunden zählt, wenn das Feld vererbt oder es
    /// das Feld an Geräten gar nicht gibt. Ohne Wert gilt der Standardwert.
    /// </summary>
    public static string ValueFor(CustomFieldEntity field, string kind, string? device, string? site, string? customer)
        => (SettableAt(field, kind) ? device : null)
            ?? (Inherits(field, kind) || !ForDevices(field) ? (SettableAt(field, "site") ? site : null) ?? (SettableAt(field, "customer") ? customer : null) : null) ?? field.DefaultValue;

    /// <summary>Ziele in Worten: „Alle Geräte, Standort“ oder „Server, Kunde“.</summary>
    public static string TargetText(CustomFieldEntity field)
    {
        var devices = Targets.Where(t => t.Device && field.Targets.Contains(t.Key)).Select(t => t.Label).ToList();
        if (devices.Count == DeviceTargets.Count) devices = ["Alle Geräte"];
        return string.Join(", ", devices.Concat(Targets.Where(t => !t.Device && field.Targets.Contains(t.Key)).Select(t => t.Label)));
    }

    /// <summary>Wer erbt, in Worten.</summary>
    public static string HeirText(CustomFieldEntity field) => TargetText(new() { Targets = field.InheritTo });

    /// <summary>Einträge eines Werts. Eine Mehrfachauswahl steht mit Zeilenumbrüchen in der Datenbank.</summary>
    public static string[] Items(CustomFieldEntity field, string value) => field is { Type: "list", Multiple: true } ? value.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [value];

    public static string ColorOf(CustomFieldEntity field, string option)
        => field.Options.FindIndex(o => o.Equals(option, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i && i < field.OptionColors.Count ? field.OptionColors[i] : "";

    /// <summary>Technischer Name: Buchstabe am Anfang, dann Buchstaben, Ziffern, _ oder -.</summary>
    public static bool ValidTechName(string? name) => name is { Length: > 0 and <= 64 } && TechNameRegex().IsMatch(name);

    [GeneratedRegex(@"^[^\s@<>""]+@[^\s@<>""]+\.[^\s@<>""]+$")]
    private static partial Regex EmailRegex();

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
    /// <see cref="ArgumentException"/> mit einer Meldung für die Oberfläche. Nullzeichen fallen heraus.
    /// </summary>
    public static string Normalize(CustomFieldEntity field, string? raw)
    {
        raw = raw?.Replace("\0", "");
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
                string Option(string text) => field.Options.FirstOrDefault(o => o.Equals(text, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"„{text}“ steht nicht in der Auswahl von „{field.Name}“.");
                if (!field.Multiple) return Option(v);
                var chosen = v.Split(['\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Option).ToHashSet();
                return string.Join('\n', field.Options.Where(chosen.Contains));
            case "multiline":
                v = v.ReplaceLineEndings("\n");
                return v.Length <= MaxLongValue ? v : throw new ArgumentException($"„{field.Name}“: höchstens {Numbers.De(MaxLongValue)} Zeichen.");
            case "link":
                // Nur http und https, sonst ließe sich mit einem Klick auf den Wert etwas anderes ausführen.
                if (!v.Contains("://", StringComparison.Ordinal) && !v.Contains(' ')) v = "https://" + v;
                if (v.Length > MaxValue || !Uri.TryCreate(v, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
                    throw new ArgumentException($"„{field.Name}“ erwartet eine Adresse mit http:// oder https://.");
                return uri.AbsoluteUri;
            case "email":
                if (v.Length > 254 || !EmailRegex().IsMatch(v)) throw new ArgumentException($"„{field.Name}“ erwartet eine E-Mail-Adresse.");
                return v;
            case "phone":
                if (v.Length > 50 || v.Count(char.IsAsciiDigit) < 3 || v.Any(c => !char.IsAsciiDigit(c) && !"+()/-. ".Contains(c))) throw new ArgumentException($"„{field.Name}“ erwartet eine Telefonnummer.");
                return v;
            case "user":
                return Guid.TryParse(v, out var user) ? user.ToString() : throw new ArgumentException($"„{field.Name}“ erwartet einen Benutzer von Bastion.");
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

    /// <summary>Eintrag einer Auswahlliste, wie ihn das Fenster schickt. Old = bisheriger Name, leer bei neuen.</summary>
    public sealed record OptionInput(string? Old, string? Name, string? Color);

    /// <summary>Einträge aus dem Fenster: ohne leere und doppelte. Wirft <see cref="ArgumentException"/>, wenn einer nicht geht.</summary>
    public static List<OptionInput> ParseOptions(string? json)
    {
        List<OptionInput> list;
        try { list = System.Text.Json.JsonSerializer.Deserialize<List<OptionInput>>(json ?? "[]", System.Text.Json.JsonSerializerOptions.Web) ?? []; }
        catch (System.Text.Json.JsonException) { list = []; }
        var result = new List<OptionInput>();
        foreach (var o in list)
        {
            var name = new string((o.Name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (name.Length == 0) continue;
            if (name.Length > 100) name = name[..100];
            if (name.Contains(';')) throw new ArgumentException($"„{name}“: Ein Eintrag darf kein Semikolon enthalten.");
            if (result.Any(r => r.Name!.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"Den Eintrag „{name}“ gibt es doppelt.");
            result.Add(new(string.IsNullOrEmpty(o.Old) ? null : o.Old, name, NetworkDevices.NetworkDeviceKinds.Colors.Any(c => c.Key == o.Color) ? o.Color : ""));
        }
        return result.Count <= MaxOptions ? result : throw new ArgumentException($"Eine Auswahlliste hat höchstens {MaxOptions} Einträge.");
    }

    /// <summary>Anzeige eines gespeicherten Werts.</summary>
    /// <param name="users">Namen der Bastion-Benutzer, nur für den Typ „user“ nötig.</param>
    public static string Display(CustomFieldEntity field, string value, IReadOnlyDictionary<Guid, string>? users = null) => field.Type switch
    {
        "list" => string.Join(", ", Items(field, value)),
        "user" => Guid.TryParse(value, out var id) && users?.GetValueOrDefault(id) is { } name ? name : "Gelöschter Benutzer",
        "bool" => value == "true" ? "Ja" : "Nein",
        "password" => "••••••••",
        "number" when TryNumber(value, out var n) => n.ToString(CultureInfo.GetCultureInfo("de-DE")),
        "date" when TryDate(value, out var d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        _ => value,
    };
}
