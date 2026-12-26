using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Sensors.Hardware;

/// <summary>Macht aus dem Gelesenen ein Ergebnis. Das Gegenstück im Agent für Linux und Mac steht in unix/bmc/judge.go, beide müssen dasselbe melden.</summary>
internal static class Judge
{
    private const int MostNamed = 5, MostDetail = 3900;
    private static readonly TimeSpan LogSpan = TimeSpan.FromHours(24);

    /// <summary>Art, Beschriftung, Schalter im Check.</summary>
    private static readonly (string Kind, string Label, string Many, string? Switch)[] Areas =
    [
        (Kinds.Power, "Netzteil", "Netzteile", "power"), (Kinds.PowerSpare, "Redundanz der Netzteile", "Redundanz der Netzteile", "power"), (Kinds.Voltage, "Spannung", "Spannungen", "power"),
        (Kinds.Fan, "Lüfter", "Lüfter", "fans"), (Kinds.FanSpare, "Redundanz der Lüfter", "Redundanz der Lüfter", "fans"), (Kinds.Temperature, "Temperatur", "Temperaturen", "temperature"),
        (Kinds.Volume, "RAID-Verbund", "RAID-Verbünde", "storage"), (Kinds.Drive, "Laufwerk", "Laufwerke", "storage"), (Kinds.Controller, "Speicher-Controller", "Speicher-Controller", "storage"), (Kinds.Battery, "Akku", "Akkus", "storage"),
        (Kinds.Memory, "Arbeitsspeicher", "Arbeitsspeicher", "memory"), (Kinds.Processor, "Prozessor", "Prozessoren", "processors"), (Kinds.Other, "", "Weiteres", null),
    ];

    public static SensorReading Read(Machine m, SensorInput input, DateTime now, TimeZoneInfo? zone = null)
    {
        var skip = Patterns(input.Text("skip"));
        bool Off(string? key) => key is not null && input.Text(key) == "false";
        // Einem ausgeschalteten Server fehlen Lüfterdrehzahl und Redundanz zu Recht.
        bool Counts(Part p) => p.Level > Level.Ok && !(m.Off && p.Kind is Kinds.Fan or Kinds.FanSpare or Kinds.PowerSpare or Kinds.Voltage or Kinds.Temperature)
            && Areas.First(a => a.Kind == p.Kind) is var area && !Off(area.Switch) && !skip.Any(s => s.IsMatch(p.Name) || s.IsMatch($"{area.Label} {p.Name}".Trim()));
        // Den Gesamtzustand erklärt meist ein Bauteil, auch eines, das der Check auslassen soll.
        if (m.Health > Level.Ok && !m.Parts.Exists(p => p.Level > Level.Ok)) m.Add(Kinds.Other, "Gesamtzustand", m.Health);
        var faults = Areas.SelectMany(a => m.Parts.Where(p => p.Kind == a.Kind && Counts(p))).OrderByDescending(p => p.Level).ToList();
        var log = Off("log") ? [] : m.Log.Where(l => (m.Clock ?? now) - l.At is var age && age < LogSpan && age > -LogSpan).OrderByDescending(l => l.At).ToList();

        var values = new Dictionary<string, double> { ["faults"] = faults.Count, ["log"] = log.Count };
        void Value(string key, double? value) { if (value is { } v) values[key] = Math.Round(v, 1); }
        Value("inlet", m.Inlet);
        Value("power", m.Watts);
        Value("fan", m.FanPercent);
        Value("life", m.Life);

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
            if (m.Inlet is { } inlet) words.Add($"Zuluft {Text.N(inlet)} °C");
            if (m.Watts is { } watts) words.Add($"{Text.N(watts)} W");
        }
        if (m.Missed.Count > 0) words.Add("Nicht alles ließ sich lesen");
        return new(string.Join(" · ", words), values, status) { Detail = Detail(m, log, zone ?? TimeZoneInfo.Local) };
    }

    private static string Name(Part p)
    {
        var label = Areas.First(a => a.Kind == p.Kind).Label;
        return p.Name.Length == 0 ? label : label.Length == 0 || p.Name.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? p.Name : $"{label} {p.Name}";
    }

    /// <summary>„PSU1: 120 W“, „PSU2: kein Strom“, „DIMM A1“</summary>
    private static string Line(Part p)
    {
        var about = p.Value is null ? p.State ?? (p.Name.Length == 0 ? "in Ordnung" : null) : p.State is null ? p.Value : $"{p.Value} ({p.State})";
        return p.Name.Length == 0 ? about! : about is null ? p.Name : $"{p.Name}: {about}";
    }

    private static string Detail(Machine m, List<Incident> log, TimeZoneInfo zone)
    {
        var b = new StringBuilder();
        List<string> head = [];
        if (m.Model is { } model) head.Add(m.Maker is { } maker && !model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? $"{maker} {model}" : model);
        else if (m.Maker is not null) head.Add(m.Maker);
        if (m.Serial is not null) head.Add($"Seriennummer {m.Serial}");
        if (m.Bios is not null) head.Add($"BIOS {m.Bios}");
        if (m.Card is not null) head.Add($"{m.Card} {m.Firmware}".Trim());
        if (m.Way is not null) head.Add($"über {m.Way}");
        b.AppendJoin(" · ", head);
        foreach (var (kind, _, many, _) in Areas)
        {
            var parts = m.Parts.Where(p => p.Kind == kind).ToList();
            if (parts.Count > 0) b.Append('\n').Append(many).Append(": ").AppendJoin(" · ", parts.Select(Line));
        }
        foreach (var l in log.Take(10)) b.Append($"\nProtokoll {TimeZoneInfo.ConvertTimeFromUtc(l.At, zone):dd.MM.yyyy HH:mm}: {l.Text}");
        if (m.Missed.Count > 0) b.Append("\nNicht lesbar: ").AppendJoin(" · ", m.Missed.Distinct().Take(10));
        if (b.Length > MostDetail) b.Length = MostDetail;
        // Zuletzt, damit er immer hineinpasst: Diesen Wert trägt man in den Check ein.
        if (m.Certificate is not null) b.Append($"\nZertifikat: {m.Certificate}");
        return b.ToString();
    }

    /// <summary>„Fan 3, *Riser*“</summary>
    internal static List<Regex> Patterns(string text) => [.. text.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(p => new Regex($"^{Regex.Escape(p).Replace(@"\*", ".*")}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))];
}
