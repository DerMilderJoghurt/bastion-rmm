namespace Bastion.Sensors.WatchGuard;

/// <summary>Was die Firebox von sich aus gemeldet hat (SNMP-Traps). Gleiche Meldungen stehen als eine da, mit Anzahl.</summary>
public sealed class WatchGuardAlarms
{
    private const string Traps = "1.3.6.1.4.1.3097.2.3.", Objects = "1.3.6.1.4.1.3097.2.4.", Standard = "1.3.6.1.6.3.1.1.5.", InterfaceName = "1.3.6.1.2.1.2.2.1.2";
    private const int Most = 50, Longest = 200;

    public sealed class Alarm
    {
        public string Name { get; set; } = "";
        public string Text { get; set; } = "";
        /// <summary>1 kritisch, 2 Fehler, 3 Warnung, 4 normal.</summary>
        public int Level { get; set; }
        public DateTimeOffset At { get; set; }
        public int Count { get; set; }
    }
    /// <summary>Bis zu dieser Meldung ist alles bekannt.</summary>
    public long Last { get; set; }
    public List<Alarm> All { get; set; } = [];

    public void Note(IReadOnlyList<SnmpTrap> traps, Action<string> log)
    {
        foreach (var t in traps.Where(t => t.Id > Last).OrderBy(t => t.Id))
        {
            Last = t.Id;
            if (Read(t) is not { } a) { log($"Unbekannte Meldung {t.Oid}"); continue; }
            log($"Meldung der Firebox, Stufe {a.Level}: {a.Name}, {a.Text}");
            if (All.Find(x => x.Name == a.Name && x.Level == a.Level) is not { } known) { All.Add(a); continue; }
            (known.Text, known.At, known.Count) = (a.Text, a.At, known.Count + 1);
        }
    }

    /// <summary>Vergisst, was lange genug da stand.</summary>
    public void Forget(DateTimeOffset before) => All = [.. All.Where(a => a.At > before).OrderByDescending(a => a.At).Take(Most)];

    private static Alarm? Read(SnmpTrap t)
    {
        string Value(string oid) => Cut(t.Values.FirstOrDefault(v => v.Key == oid || v.Key.StartsWith(oid + ".", StringComparison.Ordinal)).Value ?? "");
        Alarm New(string name, string text, int level) => new() { Name = name, Text = text, Level = level, At = t.AtUtc, Count = 1 };
        if (t.Oid.StartsWith(Traps, StringComparison.Ordinal))
            return t.Oid[(t.Oid.LastIndexOf('.') + 1)..] switch
            {
                "1" => New(Value(Objects + "2") is { Length: > 0 } name ? name : "Alarm", Value(Objects + "6"), int.TryParse(Value(Objects + "4"), out var level) && level is >= 1 and <= 4 ? level : 3),
                "2" => New("SNMP an der Firebox", "beendet", 4),
                "3" => New("SNMP an der Firebox", "gestartet", 4),
                _ => null,
            };
        if (!t.Oid.StartsWith(Standard, StringComparison.Ordinal)) return null;
        var port = Value(InterfaceName);
        return t.Oid[Standard.Length..] switch
        {
            "1" or "2" => New("Neustart", "Die Firebox oder ihr SNMP ist neu gestartet", 4),
            "3" => New(port.Length > 0 ? $"Anschluss {port}" : "Anschluss", "getrennt", 3),
            "4" => New(port.Length > 0 ? $"Anschluss {port}" : "Anschluss", "verbunden", 4),
            "5" => New("Falscher SNMP-Zugang", "Jemand hat die Firebox mit einem falschen Zugang abgefragt", 3),
            _ => null,
        };
    }
    private static string Cut(string text) => Report.Clean(text) is var t && t.Length > Longest ? t[..Longest].TrimEnd() + " …" : t;
}
