using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Sensors.Hardware;

/// <summary>Macht aus dem Gelesenen ein Ergebnis. Das Gegenstück im Agent für Linux und Mac steht in unix/bmc/judge.go, beide müssen dasselbe melden.</summary>
internal static class Judge
{
    private const int MostNamed = 5, MostRows = 250;
    /// <summary>So beginnt die Liste der Einzelheiten und so endet sie. Fehlt das Ende, hat sie jemand unterwegs gekürzt. Gelesen wird sie in Checks/CheckParts.cs.</summary>
    internal const string ListLine = "[Liste]", EndLine = "[Ende]", CertificateLine = "Zertifikat: ";
    private static readonly TimeSpan LogSpan = TimeSpan.FromHours(24);

    private const string Reading = "reading";

    /// <summary>Art, Beschriftung, Überschrift, Schalter im Check.</summary>
    private static readonly (string Kind, string Label, string Many, string? Switch)[] Areas =
    [
        (Reading, "", "Messwerte", null), (Kinds.Power, "Netzteil", "Netzteile", "power"), (Kinds.PowerSpare, "Redundanz der Netzteile", "Netzteile", "power"), (Kinds.Voltage, "Spannung", "Spannungen", "power"),
        (Kinds.Fan, "Lüfter", "Lüfter", "fans"), (Kinds.FanSpare, "Redundanz der Lüfter", "Lüfter", "fans"), (Kinds.Temperature, "Temperatur", "Temperaturen", "temperature"),
        (Kinds.Volume, "RAID-Verbund", "RAID-Verbünde", "storage"), (Kinds.Drive, "Laufwerk", "Laufwerke", "storage"), (Kinds.Controller, "Speicher-Controller", "Speicher-Controller", "storage"), (Kinds.Battery, "Akku", "Akkus", "storage"),
        (Kinds.Memory, "Arbeitsspeicher", "Arbeitsspeicher", "memory"), (Kinds.Processor, "Prozessor", "Prozessoren", "processors"), (Kinds.Other, "", "Weiteres", null),
    ];

    public static SensorReading Read(Machine m, SensorInput input, DateTime now, TimeZoneInfo? zone = null)
    {
        var skip = Patterns(input.Text("skip"));
        bool Off(string? key) => key is not null && input.Text(key) == "false";
        // Die Messwerte prüft schon der Agent, die lassen sich nicht auslassen.
        bool Skipped(Part p) => p.Kind != Reading && Areas.First(a => a.Kind == p.Kind) is var area && (Off(area.Switch) || skip.Any(s => s.IsMatch(p.Name) || s.IsMatch($"{area.Label} {p.Name}".Trim()) || p.Place is { } place && s.IsMatch(place)))
            // Einem ausgeschalteten Server fehlen Lüfterdrehzahl und Redundanz zu Recht.
            || p.Level > Level.Ok && m.Off && p.Kind is Kinds.Fan or Kinds.FanSpare or Kinds.PowerSpare or Kinds.Voltage or Kinds.Temperature;
        // Den Gesamtzustand erklärt meist ein Bauteil, auch eines, das der Check auslassen soll.
        if (m.Health > Level.Ok && !m.Parts.Exists(p => p.Level > Level.Ok)) m.Add(Kinds.Other, "Gesamtzustand", m.Health);

        // Die Grenzwerte des Checks wendet erst der Agent an. Hier stehen sie, damit die Meldung sagt, woran es liegt.
        Part Limited(Part p, double value, string key, string unit, bool below = false)
        {
            foreach (var (level, name) in new[] { (Level.Bad, key + "Error"), (Level.Warn, key + "Warning") })
                if (input.Number(SensorManifest.LimitPrefix + name, double.NaN) is var limit && !double.IsNaN(limit) && (below ? value <= limit : value >= limit) && level > p.Level)
                    return p with { Level = level, State = $"{(below ? "Restlebensdauer " : "")}{Text.N(value)} {unit}, Grenzwert {Text.N(limit)} {unit}" };
            return p;
        }
        List<Part> parts = [];
        if (m.Inlet is { } inlet) parts.Add(Limited(new(Reading, "Zuluft", Value: $"{Text.N(inlet)} °C"), Math.Round(inlet, 1), "inlet", "°C"));
        if (m.Watts is { } watts) parts.Add(Limited(new(Reading, "Verbrauch", Value: $"{Text.N(watts)} W"), Math.Round(watts, 1), "power", "W"));
        parts.AddRange(m.Parts.Select(p => p.Life is { } rest && !Skipped(p) ? Limited(p, Math.Round(rest, 1), "life", "%", below: true) : p));

        var rows = Areas.SelectMany(a => parts.Where(p => p.Kind == a.Kind)).Select(p => (Part: p, Skipped: Skipped(p))).ToList();
        var faults = rows.Where(r => !r.Skipped && r.Part.Level > Level.Ok).Select(r => r.Part).OrderByDescending(p => p.Level).ToList();
        var log = Off("log") ? [] : m.Log.Where(l => (m.Clock ?? now) - l.At is var age && age < LogSpan && age > -LogSpan).OrderByDescending(l => l.At).ToList();

        var values = new Dictionary<string, double> { ["faults"] = faults.Count, ["log"] = log.Count };
        void Value(string key, double? value) { if (value is { } v) values[key] = Math.Round(v, 1); }
        Value("inlet", m.Inlet);
        Value("power", m.Watts);
        Value("fan", m.FanPercent);
        Value("life", rows.Where(r => !r.Skipped).Min(r => r.Part.Life));

        var words = faults.Take(MostNamed).Select(p => $"{Name(p)}: {p.State}").ToList();
        if (faults.Count > MostNamed) words.Add($"Weitere: {faults.Count - MostNamed}");
        var status = faults.Count == 0 ? SensorStatus.Ok : faults[0].Level == Level.Bad ? SensorStatus.Error : SensorStatus.Warning;
        if (log.Count > 0)
        {
            words.Add($"Protokoll: {log[0].Text}");
            if (log.Count > 1) words.Add($"Weitere im Protokoll: {log.Count - 1}");
            if (status == SensorStatus.Ok) status = SensorStatus.Warning;
        }
        if (m.Off)
        {
            words.Insert(0, "Der Server ist ausgeschaltet");
            if (status == SensorStatus.Ok && !Off("off")) status = SensorStatus.Warning;
        }
        if (words.Count == 0)
        {
            words.Add("Alles in Ordnung");
            if (m.Inlet is { } air) words.Add($"Zuluft {Text.N(air)} °C");
            if (m.Watts is { } used) words.Add($"{Text.N(used)} W");
        }
        if (m.Missed.Count > 0) words.Add("Nicht alles ließ sich lesen");
        return new(string.Join(" · ", words), values, status) { Detail = Detail(m, rows, log, zone ?? TimeZoneInfo.Local) };
    }

    private static string Name(Part p)
    {
        var label = Areas.First(a => a.Kind == p.Kind).Label;
        return p.Name.Length == 0 ? label : label.Length == 0 || p.Name.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? p.Name : $"{label} {p.Name}";
    }

    /// <summary>
    /// Eine Zeile je Bauteil: Zustand, Name, Wert, was nicht stimmt und was sonst dazugehört, dazwischen Tabulatoren. Überschriften beginnen mit #.
    /// </summary>
    private static string Detail(Machine m, List<(Part Part, bool Skipped)> rows, List<Incident> log, TimeZoneInfo zone)
    {
        var b = new StringBuilder(ListLine);
        // Gleich am Anfang, damit es auch ankommt, wenn ein älterer Agent den Text kürzt.
        if (m.Certificate is not null) b.Append($"\n{CertificateLine}{m.Certificate}");
        var last = "";
        void Title(string title) { if (title != last) b.Append($"\n#{last = title}"); }
        void Row(string status, string? name, string? value = null, string? state = null, string? note = null)
            => b.Append('\n').Append(string.Join('\t', new[] { status, name, value, state, note }.Select(t => Text.Clean(t))).TrimEnd('\t'));

        Title("Server");
        void About(string name, string? value) { if (value is { Length: > 0 }) Row("info", name, value); }
        About("Modell", m.Model is { } model ? m.Maker is { } maker && !model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? $"{maker} {model}" : model : m.Maker);
        About("Seriennummer", m.Serial);
        About("BIOS", m.Bios);
        About("Fernwartungskarte", $"{m.Card} {m.Firmware}".Trim());
        About("Abfrage über", m.Way);

        // Passt nicht alles hinein, bleibt auf jeden Fall, was auffällt.
        var kept = rows.ToList();
        for (var i = kept.Count - 1; i >= 0 && kept.Count > MostRows; i--) if (kept[i].Skipped || kept[i].Part.Level == Level.Ok) kept.RemoveAt(i);
        foreach (var (kind, _, many, _) in Areas)
        {
            var here = kept.Where(r => r.Part.Kind == kind).ToList();
            if (here.Count == 0) continue;
            Title(many);
            foreach (var (p, skipped) in here)
            {
                var value = string.Join(", ", new[] { p.Value, p.Life is { } life ? $"Restlebensdauer {Text.N(life)} %" : null }.OfType<string>());
                var note = string.Join(" · ", new[] { p.Note, p.Place is null ? null : $"Steckplatz {p.Place}", p.Serial is null ? null : $"Seriennummer {p.Serial}" }.OfType<string>());
                // „1“ allein sagt nichts.
                Row(skipped ? "skip" : p.Level switch { Level.Bad => "bad", Level.Warn => "warn", _ => "ok" }, p.Name.All(char.IsAsciiDigit) ? Name(p) : p.Name, value, p.State, note);
            }
        }
        if (log.Count > 0) Title("Protokoll");
        foreach (var l in log.Take(10)) Row("warn", l.Text, $"{TimeZoneInfo.ConvertTimeFromUtc(l.At, zone):dd.MM.yyyy HH:mm}");
        if (m.Missed.Count > 0) Title("Nicht lesbar");
        foreach (var area in m.Missed.Distinct().Take(10)) Row("info", area);
        if (rows.Count > kept.Count) { Title("Weitere"); Row("info", "Nicht aufgeführt, alle in Ordnung", $"{rows.Count - kept.Count}"); }
        return b.Append('\n').Append(EndLine).ToString();
    }

    /// <summary>„Fan 3, *Riser*“</summary>
    internal static List<Regex> Patterns(string text) => [.. text.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(p => new Regex($"^{Regex.Escape(p).Replace(@"\*", ".*")}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))];
}
