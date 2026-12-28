using System.Globalization;

namespace Bastion.Sensors.WatchGuard;

/// <summary>Sammelt Meldungen, Messwerte und die Liste für die Einzelheiten. Der schlimmste Zustand gilt.</summary>
internal sealed class Report(SnmpSensorInput input)
{
    /// <summary>So trennt Bastion mehrere Angaben in einem Text, jede wird für sich übersetzt.</summary>
    public const string Joint = " · ";
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    private readonly List<(SensorStatus Level, string Text)> _bad = [];
    private readonly List<string> _good = [], _list = ["[Liste]"];
    public Dictionary<string, double> Values { get; } = [];

    // ---- Meldung ----
    public void Bad(SensorStatus level, string text) => _bad.Add((level, text));
    public void Good(string text) => _good.Add(text);
    /// <summary>Ein Messwert mit Grenzwert. Überschreitet er ihn, steht er vorne.</summary>
    /// <returns>Was die Grenzwerte dazu sagen.</returns>
    public SensorStatus Value(string key, double value, string text, int decimals = 1)
    {
        Values[key] = Math.Round(value, decimals);
        var rate = input.Rate(key, value);
        if (rate != SensorStatus.Ok) _bad.Add((SensorStatus.Ok, text)); else _good.Add(text);
        return rate;
    }

    public SensorReading Reading()
    {
        var (texts, level) = _bad.Count > 0 ? (_bad.OrderByDescending(b => b.Level).Select(b => b.Text).ToList(), _bad.Max(b => b.Level)) : (_good.Take(3).ToList(), SensorStatus.Ok);
        return new(string.Join(Joint, texts.Count <= 4 ? texts : [.. texts.Take(3), $"und {texts.Count - 3} weitere"]), Values, level) { Detail = string.Join('\n', _list.Append("[Ende]")) };
    }

    // ---- Liste ----
    public void Group(string title) => _list.Add("#" + title);
    /// <param name="wrong">Was nicht stimmt.</param>
    /// <param name="hint">Was sonst dazugehört.</param>
    public void Row(SensorStatus status, string name, string value, string wrong = "", string hint = "") => Row(status switch { SensorStatus.Error => "bad", SensorStatus.Warning => "warn", _ => "ok" }, name, value, wrong, hint);
    public void Info(string name, string value, string hint = "") => Row("info", name, value, "", hint);
    /// <summary>Etwas, das sich gerade nicht feststellen lässt.</summary>
    public void Skip(string name, string wrong) => Row("skip", name, "", wrong, "");
    private void Row(string status, string name, string value, string wrong, string hint) => _list.Add(string.Join('\t', new[] { status, name, value, wrong, hint }.Select(Clean)).TrimEnd('\t'));
    /// <summary>Tabulatoren und Zeilen trennen in der Liste die Spalten, vom Gerät dürfen sie nicht kommen.</summary>
    public static string Clean(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();

    // ---- Zahlen und Zeiten ----
    public string Time(DateTimeOffset t) => Local(t).ToString("dd.MM.yyyy HH:mm", De);
    public string Day(DateTimeOffset t) => Local(t).ToString("dd.MM.yyyy", De);
    public DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, input.Zone);
    public static string N(double value, string format = "0.#") => value.ToString(format, De);

    public static string Bytes(double bytes)
    {
        foreach (var (size, unit, format) in new[] { (1L << 40, "TB", "0.#"), (1L << 30, "GB", "0.#"), (1L << 20, "MB", "0") })
            if (bytes >= size) return $"{N(bytes / size, format)} {unit}";
        return bytes <= 0 ? "0 KB" : $"{N(Math.Max(1, Math.Floor(bytes / 1024)), "0")} KB";
    }

    /// <summary>Durchsatz aus Bytes je Sekunde.</summary>
    public static string Speed(double bytes)
    {
        var bits = bytes * 8;
        return bits >= 1e9 ? $"{N(bits / 1e9, "0.##")} Gbit/s" : bits >= 1e8 ? $"{N(bits / 1e6, "0")} Mbit/s" : bits >= 1e5 ? $"{N(bits / 1e6)} Mbit/s" : bits >= 1000 ? $"{N(bits / 1000, "0")} kbit/s" : "0 kbit/s";
    }

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.Days > 0 ? $"{t.Days} {(t.Days == 1 ? "Tag" : "Tage")}, {t.Hours} Std" : t.Hours > 0 ? $"{t.Hours} Std {t.Minutes} Min" : $"{t.Minutes} Min";
    }
}
