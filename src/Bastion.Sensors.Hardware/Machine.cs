using System.Globalization;
using System.Text.RegularExpressions;

namespace Bastion.Sensors.Hardware;

internal enum Level { Ok, Warn, Bad }

/// <summary>Arten von Bauteilen. Welcher Schalter im Check dazu gehört, steht in <see cref="Judge"/>.</summary>
internal static class Kinds
{
    public const string Fan = "fan", Power = "power", Voltage = "voltage", Temperature = "temperature", Drive = "drive", Volume = "volume", Controller = "controller", Battery = "battery",
        Memory = "memory", Processor = "processor", FanSpare = "fanspare", PowerSpare = "powerspare", Other = "other";
}

/// <summary>Ein Bauteil des Servers.</summary>
/// <param name="State">Was daran nicht stimmt, sonst null.</param>
/// <param name="Value">Messwert als Text, etwa „23 %“.</param>
/// <param name="Serial">Damit eine Platte nicht doppelt zählt, die auf zwei Wegen gemeldet wird.</param>
internal sealed record Part(string Kind, string Name, Level Level = Level.Ok, string? State = null, string? Value = null, string? Serial = null)
{
    /// <summary>Restlebensdauer einer SSD in Prozent.</summary>
    public double? Life { get; init; }
    /// <summary>Die Karte meldet 0 % Restlebensdauer, sonst spricht nichts dafür.</summary>
    public bool Doubt { get; init; }
    /// <summary>Der Hersteller nennt den Verschleiß ausdrücklich in Ordnung.</summary>
    public bool Unworn { get; init; }
    /// <summary>Größe in GB, um denselben Verbund auf einem zweiten Weg wiederzuerkennen.</summary>
    public double? Size { get; init; }
    /// <summary>Steckplatz, wenn er nicht schon im Namen steht.</summary>
    public string? Place { get; init; }
    /// <summary>Was sonst noch dazugehört, etwa das Modell.</summary>
    public string? Note { get; init; }

    /// <summary>Dasselbe Bauteil auf einem zweiten Weg: Der schlimmere Zustand zählt.</summary>
    public Part Worse(Part other) => other.Level > Level ? this with { Level = other.Level, State = other.State } : this;
}

/// <summary>Eintrag im Hardwareprotokoll, der eine Störung meldet.</summary>
internal sealed record Incident(DateTime At, string Text);

/// <summary>Alles, was die Fernwartungskarte über den Server verrät. Ob über Redfish oder IPMI gelesen, spielt danach keine Rolle mehr.</summary>
internal sealed class Machine
{
    public string? Maker, Model, Serial, Bios, Card, Firmware, Way, Certificate;
    public bool Off;
    public Level Health;
    public double? Inlet, Watts, FanPercent;
    public readonly List<Part> Parts = [];
    public readonly List<Incident> Log = [];
    /// <summary>Uhr der Karte. Sie geht oft anders, deshalb zählt sie beim Alter der Einträge.</summary>
    public DateTime? Clock;
    /// <summary>Bereiche, die sich nicht lesen ließen.</summary>
    public readonly List<string> Missed = [];

    public void Add(string kind, string? name, Level level = Level.Ok, string? state = null, string? value = null, string? serial = null) => Add(new Part(kind, name ?? "", level, state, value, serial));

    public void Add(Part part)
    {
        part = Tidy(part);
        if (part.Serial is null || !Parts.Exists(p => p.Kind == part.Kind && p.Serial == part.Serial)) Parts.Add(part);
    }

    internal static Part Tidy(Part p)
    {
        // „PS1 Status“ sagt nicht mehr als „PS1“.
        var clean = Text.Clean(p.Name) ?? "";
        if (clean.EndsWith(" Status", StringComparison.OrdinalIgnoreCase)) clean = clean[..^7];
        return p with
        {
            Name = clean, State = p.Level == Level.Ok ? null : p.State ?? (p.Level == Level.Bad ? "Störung" : "Warnung"), Value = p.Value is { Length: > 0 } ? p.Value : null,
            Serial = p.Serial?.Trim() is { Length: > 0 } serial ? serial : null,
        };
    }

    /// <summary>Sammelmeldung der Karte. Sie zählt nur, wenn nicht schon ein einzelnes Bauteil dieser Art auffällt.</summary>
    public void Sum(string kind, string name, Level level, string? state = null)
    {
        bool Same(string other) => other == kind || kind == Kinds.Controller && other is Kinds.Drive or Kinds.Volume or Kinds.Battery;
        if (level > Level.Ok && !Parts.Exists(p => p.Level > Level.Ok && Same(p.Kind))) Add(kind, name, level, state);
    }

    public void Temperature(string name, double celsius, Level level, string? state = null)
    {
        if (Inlet is null && Text.IsInlet(name)) Inlet = celsius;
        Add(Kinds.Temperature, name, level, state, $"{Text.N(celsius)} °C");
    }
}

internal static partial class Text
{
    /// <summary>Zustand in Worten, wie ihn iLO und Lenovo schreiben. null = nicht vorhanden.</summary>
    public static Level? Word(string? text)
    {
        var word = (text ?? "").Trim().ToLowerInvariant();
        bool Has(params ReadOnlySpan<string> parts) { foreach (var p in parts) if (word.Contains(p, StringComparison.Ordinal)) return true; return false; }
        if (word is "" or "n/a" or "unknown" or "other" || Has("not present", "not installed", "absent", "not available")) return null;
        // „Non-critical“ enthält auch „critical“.
        if (Has("non-critical", "noncritical", "warning", "degraded", "predict", "minor", "rebuild", "mismatch")) return Level.Warn;
        return Has("critical", "recoverable", "fail", "offline", "fault", "error") ? Level.Bad : Level.Ok;
    }

    private static readonly NumberFormatInfo Numbers = new() { NumberDecimalSeparator = "," };
    [GeneratedRegex(@"inlet|ambient|intake|front panel temp", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Inlets();

    public static string N(double value) => Math.Round(value, 1).ToString("0.#", Numbers);
    /// <summary>„960 GB“ oder „1,9 TB“</summary>
    public static string? Size(double? gigabytes) => gigabytes is > 0 and var s ? s >= 1000 ? $"{N(s / 1000)} TB" : $"{N(Math.Round(s))} GB" : null;
    /// <summary>Nur Buchstaben und Ziffern, damit „RAID1“ und „RAID 1“ dasselbe sind.</summary>
    public static string Core(string? text) => new([.. (text ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
    public static bool IsInlet(string name) => Inlets().IsMatch(name);

    /// <summary>Ohne Steuerzeichen und doppelte Leerzeichen. Manche Karten füllen Namen mit Nullzeichen auf.</summary>
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        var clean = string.Join(' ', new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return clean.Length == 0 ? null : clean.Length > 200 ? clean[..200] : clean;
    }
}
