using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Server.Checks;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Library;

/// <summary>Was ein Wert bedeutet, zum Beispiel 3 → „Kritisch“.</summary>
/// <param name="Status">ok, warning, critical oder leer: Dann entscheidet die Auswertung.</param>
public sealed record SnmpMapping([property: AsIs] string Value, [property: AsIs] string Text, string Status = "");

/// <summary>Ein Eintrag einer SNMP-Vorlage: ein einzelner Wert, eine Spalte einer Tabelle oder eine Berechnung.</summary>
public sealed record SnmpTemplateItem
{
    public const string Standard = "standard", Calculated = "calculated";
    /// <summary>Wert vergleichen, hoher Wert ist schlecht, niedriger Wert ist schlecht.</summary>
    public const string Equal = "equal", High = "high", Low = "low";

    public Guid Id { get; init; }
    [AsIs] public string Name { get; init; } = "";
    public string Kind { get; init; } = Standard;
    [AsIs] public string Description { get; init; } = "";
    /// <summary>Art des Werts nach SMI, leer = wie das Gerät ihn nennt. Siehe <see cref="SnmpTemplateRules.Types"/>.</summary>
    public string Returns { get; init; } = "";
    /// <summary>Einträge mit derselben Gruppe sind Alternativen: Der erste mit einem Wert zählt.</summary>
    [AsIs] public string Group { get; init; } = "";
    public string Oid { get; init; } = "";
    /// <summary>Alles ab dieser Nummer lesen, je Zeile ein Wert. Ohne Ende alles, was darunter steht.</summary>
    public string Start { get; init; } = "";
    public string End { get; init; } = "";
    public string Formula { get; init; } = "";
    /// <summary>Werte für {0}, {1} … in der Formel.</summary>
    public IReadOnlyList<string> Depends { get; init; } = [];
    /// <summary>Spalten einer Tabelle für {0}, {1} … Die Formel gilt dann je Zeile.</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];
    public string Test { get; init; } = Equal;
    /// <summary>Beim Vergleichen eine Liste, sonst die Grenze, bis zu der alles in Ordnung ist.</summary>
    [AsIs] public string Ok { get; init; } = "";
    [AsIs] public string Warn { get; init; } = "";
    [AsIs] public string Regex { get; init; } = "";
    /// <summary>Spalte, in der steht, wie die Zeilen heißen.</summary>
    public string Label { get; init; } = "";
    /// <summary>Diese Werte heißen „gibt es nicht“, zum Beispiel -5 oder &lt;-200.</summary>
    [AsIs] public IReadOnlyList<string> NoValue { get; init; } = [];
    [AsIs] public string Unit { get; init; } = "";
    public IReadOnlyList<SnmpMapping> Map { get; init; } = [];

    /// <summary>Name der Ergebniszeile.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Line => Group.Length > 0 ? Group : Name;

    public static IReadOnlyList<SnmpTemplateItem> Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<List<SnmpTemplateItem>>(json ?? "[]", JsonSerializerOptions.Web)?.Where(i => i is not null).ToList() ?? []; }
        catch (JsonException) { return []; }
    }
    public static string Write(IReadOnlyList<SnmpTemplateItem> items) => JsonSerializer.Serialize(items, JsonSerializerOptions.Web);
}

/// <summary>Prüft Einträge und wertet sie aus. Rechnet nur, liest nichts.</summary>
public static partial class SnmpTemplateRules
{
    public const int MaxItems = 200, MaxMappings = 100, MaxRows = 500;
    public static readonly IReadOnlyList<string> Types = ["Integer", "Integer32", "UInteger32", "OctetString", "ObjectIdentifier", "BitString", "IpAddress", "Counter32", "Counter64", "Gauge32", "TimeTicks", "Opaque", "NsapAddress"];
    private static readonly HashSet<string> Texts = ["OctetString", "ObjectIdentifier", "BitString", "IpAddress", "Opaque", "NsapAddress"], Unsigned = ["UInteger32", "Counter32", "Gauge32", "TimeTicks"];
    private static readonly TimeSpan RegexTime = TimeSpan.FromMilliseconds(100);
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    [GeneratedRegex(@"^\d+(\.\d+)+$")] private static partial Regex OidShape();
    public static bool IsOid(string text) => text.Length <= SnmpTypes.MaxOid && OidShape().IsMatch(text);

    // ---- Prüfen ----
    /// <summary>Säubert einen Eintrag aus dem Formular.</summary>
    public static (SnmpTemplateItem? Item, string? Problem) Clean(SnmpTemplateItem? raw)
    {
        if (raw is null) return (null, "Die Angaben sind nicht angekommen.");
        static string Text(string? value, int max = 200) => Customers.Validation.Clean(value, max);
        static string Oid(string? value) => (value ?? "").Trim().TrimStart('.').TrimEnd('.');
        static List<string> Oids(IReadOnlyList<string>? list) => [.. (list ?? []).Select(Oid).Where(o => o.Length > 0).Take(20)];
        var calculated = raw.Kind == SnmpTemplateItem.Calculated;
        var item = new SnmpTemplateItem
        {
            Id = raw.Id == default ? Guid.NewGuid() : raw.Id, Name = Text(raw.Name, 100), Kind = calculated ? SnmpTemplateItem.Calculated : SnmpTemplateItem.Standard, Description = Text(raw.Description, 500),
            Returns = Types.FirstOrDefault(t => t.Equals(raw.Returns, StringComparison.OrdinalIgnoreCase)) ?? "", Group = Text(raw.Group, 100), Oid = calculated ? "" : Oid(raw.Oid), Start = calculated ? "" : Oid(raw.Start), End = calculated ? "" : Oid(raw.End),
            Formula = calculated ? Text(raw.Formula, SnmpFormula.MaxLength + 1) : "", Columns = calculated ? Oids(raw.Columns) : [], Depends = calculated && Oids(raw.Columns).Count == 0 ? Oids(raw.Depends) : [],
            Test = raw.Test is SnmpTemplateItem.High or SnmpTemplateItem.Low ? raw.Test : SnmpTemplateItem.Equal, Ok = Text(raw.Ok), Warn = Text(raw.Warn), Regex = Text(raw.Regex), Label = Oid(raw.Label), Unit = Text(raw.Unit, 20),
            NoValue = [.. (raw.NoValue ?? []).Select(v => Text(v, 50)).Where(v => v.Length > 0).Distinct().Take(20)],
            Map = [.. (raw.Map ?? []).Where(m => m is not null).Select(m => new SnmpMapping(Text(m.Value, 100), Text(m.Text, 100), m.Status is "ok" or "warning" or "critical" ? m.Status : "")).Where(m => m.Value.Length > 0).DistinctBy(m => m.Value, StringComparer.OrdinalIgnoreCase).Take(MaxMappings)],
        };
        return Problem(item) is { } problem ? (null, problem) : (item, null);
    }

    private static string? Problem(SnmpTemplateItem i)
    {
        if (i.Name.Length == 0) return "Bitte einen Dienstnamen angeben.";
        foreach (var oid in new[] { i.Oid, i.Start, i.End, i.Label }.Concat(i.Depends).Concat(i.Columns).Where(o => o.Length > 0))
            if (!IsOid(oid)) return $"„{oid}“ ist keine OID. Sie besteht aus Zahlen mit Punkten dazwischen, zum Beispiel 1.3.6.1.2.1.1.3.0.";
        if (i.Kind == SnmpTemplateItem.Calculated)
        {
            if (i.Formula.Length == 0) return "Bitte eine Formel angeben.";
            var count = i.Columns.Count > 0 ? i.Columns.Count : i.Depends.Count;
            try
            {
                var highest = SnmpFormula.Parse(i.Formula).Highest;
                if (highest < 0) return "In der Formel kommt kein Wert vor. {0} steht für die erste OID darunter.";
                if (highest >= count) return $"Die Formel nutzt {{{highest}}}, es sind aber nur {count} OIDs angegeben. Die erste ist {{0}}.";
            }
            catch (SnmpFormula.Problem ex) { return ex.Message; }
        }
        else
        {
            if (i.Oid.Length == 0 && i.Start.Length == 0) return "Bitte eine OID angeben, oder unter „Range-Start“ die Spalte, die gelesen werden soll.";
            if (i.End.Length > 0 && i.Start.Length == 0) return "Zu „Range-Ende“ gehört auch ein „Range-Start“.";
            if (i.End.Length > 0 && MibIndex.CompareOids(i.Start, i.End) > 0) return "„Range-Ende“ liegt vor „Range-Start“.";
            if (i.End.Length > 0 && Shared(i.Start, i.End).Split('.').Length < 6) return "„Range-Start“ und „Range-Ende“ liegen zu weit auseinander. Beide müssen zum selben Bereich gehören.";
        }
        if (i.Test != SnmpTemplateItem.Equal)
        {
            if (i.Ok.Length > 0 && Limit(i.Ok) is null || i.Warn.Length > 0 && Limit(i.Warn) is null) return "Bei dieser Auswertung müssen Ok- und Warn-Wert jeweils eine Zahl sein.";
            if (i.Ok.Length == 0 && i.Warn.Length > 0) return "Zum Warn-Wert gehört auch ein Ok-Wert.";
            if (Limit(i.Ok) is { } ok && Limit(i.Warn) is { } warn && (i.Test == SnmpTemplateItem.High ? warn < ok : warn > ok)) return i.Test == SnmpTemplateItem.High ? "Der Warn-Wert muss über dem Ok-Wert liegen." : "Der Warn-Wert muss unter dem Ok-Wert liegen.";
        }
        if (i.Regex.Length > 0) try { _ = new Regex(i.Regex, RegexOptions.CultureInvariant, RegexTime); } catch (ArgumentException) { return "Der reguläre Ausdruck unter „Regex“ stimmt nicht."; }
        return null;
    }

    private static double? Limit(string text) => double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
    private static double? Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    /// <summary>Gemeinsamer Anfang zweier Nummern.</summary>
    private static string Shared(string a, string b)
    {
        var (x, y) = (a.Split('.'), b.Split('.'));
        return string.Join('.', x.TakeWhile((part, n) => n < y.Length && y[n] == part));
    }

    /// <summary>Die Nummern, die der Agent für diese Einträge lesen muss. Was schon unter einer anderen steht, fehlt.</summary>
    public static IReadOnlyList<string> Roots(IEnumerable<SnmpTemplateItem> items)
    {
        var all = items.SelectMany(i => new[] { i.Oid, i.End.Length > 0 ? Shared(i.Start, i.End) : i.Start, i.Label }.Concat(i.Depends).Concat(i.Columns)).Where(o => o.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(o => o.Length).ToList();
        List<string> roots = [];
        foreach (var oid in all) if (!roots.Any(r => Below(oid, r))) roots.Add(oid);
        return roots;
    }
    public static bool Below(string oid, string root) => oid.Length == root.Length ? oid == root : oid.Length > root.Length && oid[root.Length] == '.' && oid.StartsWith(root, StringComparison.Ordinal);

    // ---- Auswerten ----
    /// <param name="Label">Wie die Zeile heißt, null = es gibt nur eine.</param>
    /// <param name="Status">ok, warning, critical oder unknown.</param>
    /// <param name="Number">Für den Verlauf, null = Text.</param>
    public sealed record Row([property: AsIs] string? Label, [property: AsIs] string Text, string Status, double? Number, string Key);
    /// <param name="Used">Welche der Alternativen zählt, null = keine nennt einen Wert.</param>
    /// <param name="Rated">Der Eintrag hat Grenzen. Fehlt sein Wert, ist das auffällig.</param>
    public sealed record Line([property: AsIs] string Name, SnmpTemplateItem? Used, IReadOnlyList<Row> Rows, bool Rated, int More = 0);

    public static IReadOnlyList<Line> Evaluate(IReadOnlyList<SnmpTemplateItem> items, SnmpReading values)
    {
        List<Line> lines = [];
        foreach (var group in items.GroupBy(i => i.Group.Length > 0 ? "g" + i.Group.ToLowerInvariant() : "i" + i.Id))
        {
            Line? line = null;
            foreach (var item in group)
                if (Rows(item, values) is { Count: > 0 } rows) { line = new(group.First().Line, item, [.. rows.Take(MaxRows)], Rated(item), Math.Max(0, rows.Count - MaxRows)); break; }
            lines.Add(line ?? new(group.First().Line, null, [], group.Any(Rated)));
        }
        return lines;
    }
    private static bool Rated(SnmpTemplateItem i) => i.Ok.Length > 0 || i.Warn.Length > 0 || i.Map.Any(m => m.Status.Length > 0);

    private static List<Row> Rows(SnmpTemplateItem item, SnmpReading values)
    {
        List<(string Key, object Value)> found = [];
        void Add(string key, string? raw) { if (raw is not null && Typed(item, raw) is { } v) found.Add((key, v)); }
        if (item.Kind == SnmpTemplateItem.Calculated)
        {
            SnmpFormula formula;
            try { formula = SnmpFormula.Parse(item.Formula); } catch (SnmpFormula.Problem) { return []; }
            static object Of(string raw) => Number(raw) is { } n ? n : raw;
            void Calculate(string key, IReadOnlyList<object?> of) { if (formula.Evaluate(of) is { } result) Add(key, result is double d ? d.ToString("R", CultureInfo.InvariantCulture) : result.ToString()); }
            if (item.Columns.Count == 0) Calculate("", [.. item.Depends.Select(o => values.Text(o) is { } raw ? Of(raw) : null)]);
            else
            {
                var columns = item.Columns.Select(values.Column).ToList();
                foreach (var row in columns.SelectMany(c => c.Keys).Distinct(StringComparer.Ordinal).OrderBy(k => k, Comparer<string>.Create(MibIndex.CompareOids)))
                    Calculate(row, [.. columns.Select(c => c.TryGetValue(row, out var raw) ? Of(raw) : null)]);
            }
        }
        else
        {
            if (item.Oid.Length > 0) Add("", values.Text(item.Oid));
            if (item.Start.Length > 0)
            {
                var root = item.End.Length > 0 ? Shared(item.Start, item.End) : item.Start;
                if (item.End.Length == 0) Add("", values.Text(item.Start));
                foreach (var (key, raw) in values.Column(root).OrderBy(v => v.Key, Comparer<string>.Create(MibIndex.CompareOids)))
                    if (item.End.Length == 0 || $"{root}.{key}" is var oid && MibIndex.CompareOids(oid, item.Start) >= 0 && (MibIndex.CompareOids(oid, item.End) <= 0 || Below(oid, item.End))) Add(key, raw);
            }
        }
        var labels = item.Label.Length > 0 ? values.Column(item.Label) : null;
        return [.. found.Select(f =>
        {
            var name = f.Key.Length == 0 ? null : LabelOf(labels, f.Key) ?? (found.Count > 1 || item.Label.Length > 0 ? f.Key : null);
            var (text, status) = Judge(item, f.Value);
            return new Row(name, text, status, f.Value as double?, f.Key);
        })];
    }

    /// <summary>Umfasst der Bereich mehrere Spalten, steht vor der Zeile noch die Spalte.</summary>
    private static string? LabelOf(IReadOnlyDictionary<string, string>? labels, string key)
    {
        if (labels is null) return null;
        for (var part = key; ; part = part[(part.IndexOf('.') + 1)..])
        {
            if (labels.TryGetValue(part, out var name) && name.Trim(' ', '\0') is { Length: > 0 } text) return text.Length > 100 ? text[..100] : text;
            if (!part.Contains('.')) return null;
        }
    }

    /// <summary>Zahl oder Text nach „Regex“, „Rückgabewerte“ und „Kein-Wert-Marker“. null = kein Wert.</summary>
    private static object? Typed(SnmpTemplateItem item, string raw)
    {
        var text = raw.Trim();
        if (item.Regex.Length > 0)
        {
            try
            {
                var match = Regex.Match(text, item.Regex, RegexOptions.CultureInvariant, RegexTime);
                if (!match.Success) return null;
                text = (match.Groups.Count > 1 ? match.Groups.Cast<Group>().Skip(1).FirstOrDefault(g => g.Success) ?? match.Groups[0] : match.Groups[0]).Value.Trim();
            }
            catch (Exception ex) when (ex is RegexMatchTimeoutException or ArgumentException) { return null; }
        }
        object value;
        if (Texts.Contains(item.Returns)) value = text;
        else if (Number(text) is { } n) value = n < 0 && Unsigned.Contains(item.Returns) ? n + 4294967296d : n;
        else if (item.Returns.Length > 0 || text.Length == 0) return null;
        else value = text;
        return item.NoValue.Any(m => Matches(m, value)) ? null : value;
    }

    /// <summary>Passt der Wert zu „5“, „&lt;10“, „&gt;=3“, „10..20“ oder zu einem Text?</summary>
    public static bool Matches(string token, object value)
    {
        token = token.Trim();
        if (token.Length == 0) return false;
        if (value is double n)
        {
            if (token.Split("..", 2) is [var from, var to] && Limit(from) is { } low && Limit(to) is { } high) return n >= low && n <= high;
            foreach (var (sign, fits) in new (string, Func<double, bool>)[] { ("<=", x => n <= x), (">=", x => n >= x), ("<", x => n < x), (">", x => n > x), ("=", x => n == x) })
                if (token.StartsWith(sign, StringComparison.Ordinal) && Limit(token[sign.Length..].Trim()) is { } limit) return fits(limit);
            return Limit(token) is { } same && same == n;
        }
        return string.Equals(token, value.ToString(), StringComparison.OrdinalIgnoreCase);
    }
    private static bool Any(string list, object value) => list.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries).Any(t => Matches(t, value));

    private static (string Text, string Status) Judge(SnmpTemplateItem item, object value)
    {
        var known = item.Map.FirstOrDefault(m => Matches(m.Value, value));
        var text = known is { Text.Length: > 0 } ? known.Text : Show(item, value);
        if (known is { Status.Length: > 0 }) return (text, known.Status);
        if (item.Test == SnmpTemplateItem.Equal)
            return (text, item.Ok.Length == 0 && item.Warn.Length == 0 || Any(item.Ok, value) ? "ok" : Any(item.Warn, value) ? "warning" : item.Ok.Length == 0 ? "ok" : "critical");
        if (Limit(item.Ok) is not { } ok) return (text, "ok");
        if (value is not double n) return (text, "unknown");
        var high = item.Test == SnmpTemplateItem.High;
        return (text, (high ? n <= ok : n >= ok) ? "ok" : Limit(item.Warn) is { } warn && (high ? n <= warn : n >= warn) ? "warning" : "critical");
    }

    private static string Show(SnmpTemplateItem item, object value)
    {
        if (value is not double n) return value.ToString() is { } text && text.Length > 200 ? text[..200] + "…" : value.ToString() ?? "";
        if (item.Returns == "TimeTicks" && item.Unit.Length == 0)
        {
            var span = TimeSpan.FromSeconds(Math.Clamp(n / 100, 0, 1e9));
            return span.TotalDays >= 1 ? $"{(int)span.TotalDays} d {span.Hours} h" : span.TotalHours >= 1 ? $"{span.Hours} h {span.Minutes} min" : $"{span.Minutes} min {span.Seconds} s";
        }
        return $"{n.ToString("#,0.###", De)} {item.Unit}".TrimEnd();
    }

    // ---- Ergebnis eines Checks ----
    /// <summary>So viele Werte bekommt der Verlauf.</summary>
    public const int Series = 19;
    /// <summary>Kurz und immer gleich, auch wenn sich die Reihenfolge ändert.</summary>
    public static string KeyOf(string line, string row) => "s" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(line.ToLowerInvariant() + "\n" + row)))[..10];

    public static (SensorReading Reading, Dictionary<string, SnmpSeries> Series) Result(IReadOnlyList<Line> lines)
    {
        Dictionary<string, SnmpSeries> series = [];
        Dictionary<string, double> values = [];
        List<(int Weight, string Text)> bad = [];
        List<string> good = [];
        var detail = new StringBuilder(CheckParts.Start).Append('\n');
        static string Cell(string? text) => CleanText.Of(text)?.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ') ?? "";
        foreach (var line in lines)
        {
            detail.Append('#').Append(Cell(line.Name)).Append('\n');
            if (line.Used is null)
            {
                detail.Append(line.Rated ? "warn\t" : "skip\t").Append(Cell(line.Name)).Append("\t\tkein Wert\n");
                if (line.Rated) bad.Add((2, $"{line.Name}: kein Wert"));
                continue;
            }
            foreach (var row in line.Rows)
            {
                var name = row.Label is { Length: > 0 } label && label != line.Name ? $"{line.Name} {label}" : line.Name;
                detail.Append(row.Status switch { "critical" => "bad", "warning" => "warn", "unknown" => "skip", _ => line.Rated ? "ok" : "info" }).Append('\t').Append(Cell(row.Label ?? line.Name)).Append('\t').Append(Cell(row.Text)).Append('\n');
                if (row.Status == "ok") good.Add($"{name}: {row.Text}"); else bad.Add((row.Status switch { "critical" => 3, "warning" => 2, _ => 1 }, $"{name}: {row.Text}"));
                if (row.Number is { } number && series.Count < Series && KeyOf(line.Name, row.Label ?? row.Key) is var key && series.TryAdd(key, new(name, line.Used.Unit))) values[key] = number;
            }
        }
        detail.Append(CheckParts.End);
        if (good.Count + bad.Count == 0 || lines.All(l => l.Used is null)) return (Readings.Missing("Das Gerät nennt über SNMP keinen der Werte aus der Vorlage."), []);
        values["bad"] = bad.Count;
        var status = bad.Count == 0 ? SensorStatus.Ok : bad.Max(b => b.Weight) switch { 3 => SensorStatus.Error, 2 => SensorStatus.Warning, _ => SensorStatus.Unknown };
        var message = bad.Count > 0 ? Readings.Join([.. bad.OrderByDescending(b => b.Weight).Select(b => b.Text)]) : good.Count <= 3 ? Readings.Join(good) : $"{good.Count} Werte in Ordnung";
        return (new SensorReading(message, values, status) { Detail = detail.ToString() }, series);
    }
}

/// <summary>Beschriftung eines Werts im Verlauf.</summary>
public sealed record SnmpSeries([property: AsIs] string Label, [property: AsIs] string Unit);

/// <summary>SNMP-Vorlage, wie Checks sie sehen.</summary>
/// <param name="Access">Zugang aus der Vorlage, null = dort fehlt die Community oder der Benutzer.</param>
public sealed record IndexedSnmpTemplate(Guid Id, string Name, string Category, string Maker, string DeviceClass, int TimeoutMs, int Retries, SnmpAccess? Access, IReadOnlyList<SnmpTemplateItem> Items);

/// <summary>Alle SNMP-Vorlagen im Speicher.</summary>
public sealed class SnmpTemplates(IDataProtectionProvider protection)
{
    private volatile IReadOnlyDictionary<Guid, IndexedSnmpTemplate> _all = new Dictionary<Guid, IndexedSnmpTemplate>();
    public IEnumerable<IndexedSnmpTemplate> All => _all.Values;
    public IndexedSnmpTemplate? Find(string? id) => Guid.TryParse(id, out var x) ? _all.GetValueOrDefault(x) : null;

    private IDataProtector For(Guid template) => protection.CreateProtector("Bastion.SnmpTemplate.Secrets.v1", template.ToString("N"));
    public DeviceSecrets Secrets(SnmpTemplateEntity t)
    {
        if (string.IsNullOrEmpty(t.Secrets)) return new();
        try { return JsonSerializer.Deserialize<DeviceSecrets>(For(t.Id).Unprotect(t.Secrets)) ?? new(); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return new(); }
    }
    public void Seal(SnmpTemplateEntity t, DeviceSecrets secrets) => t.Secrets = secrets == new DeviceSecrets() ? null : For(t.Id).Protect(JsonSerializer.Serialize(secrets));

    private SnmpAccess? Access(SnmpTemplateEntity t)
    {
        var s = Secrets(t);
        if (t.Version != SnmpOptions.V3) return s.Community is { Length: > 0 } community ? new(t.Version, t.Port, community) : null;
        return t.User.Length == 0 ? null : new(t.Version, t.Port, null, t.User, t.Level, t.Level == SnmpOptions.NoAuth ? null : t.Auth, t.Level == SnmpOptions.NoAuth ? null : s.AuthPassword,
            t.Level == SnmpOptions.AuthPriv ? t.Privacy : null, t.Level == SnmpOptions.AuthPriv ? s.PrivacyPassword : null);
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _all = (await db.SnmpTemplates.AsNoTracking().ToListAsync(ct)).ToDictionary(t => t.Id, t => new IndexedSnmpTemplate(t.Id, t.Name, t.Category, t.Maker, t.DeviceClass, t.TimeoutMs, t.Retries, Access(t), SnmpTemplateItem.Parse(t.ItemsJson)));

    public const string Gone = "Die SNMP-Vorlage gibt es nicht mehr. Wähle im Check eine andere.";
    public string? ProblemOf(string? id) => Find(id) is not { } t ? Gone : t.Items.Count == 0 ? $"In der SNMP-Vorlage „{t.Name}“ steht noch kein Wert." : null;
}

/// <summary>
/// Sensor „SNMP“ (ab 0.111.0): wertet ein Gerät nach einer Vorlage aus. Gelesen wird nur, was die Vorlage braucht, bei einem Netzwerkgerät über das Gerät, das es überwacht.
/// Agents vor 0.106.0 lesen dafür alle Werte.
/// </summary>
public sealed class SnmpTemplateSensor(SnmpTemplates templates, NetworkDeviceSecrets secrets) : IServerSensor
{
    public const string SensorId = "snmp", TemplateField = "template", OnlyField = "only";
    /// <summary>Was die Werte im Verlauf bedeuten, merkt sich der Check.</summary>
    public sealed class Known { public Dictionary<string, SnmpSeries> Series { get; set; } = []; }
    public string Id => SensorId;

    /// <summary>Kennung einer Ergebniszeile im Check: der Anfang der Id ihres ersten Eintrags. So passen viele davon in ein Feld.</summary>
    public static string Short(Guid id) => id.ToString("N")[..8];

    /// <summary>Nur diese Zeilen der Vorlage, mit allen Alternativen. Gibt es keine davon mehr, zählen alle.</summary>
    public static IReadOnlyList<SnmpTemplateItem> Chosen(IndexedSnmpTemplate template, string? only)
    {
        var ids = (only ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0) return template.Items;
        var lines = template.Items.Where(i => ids.Contains(Short(i.Id))).Select(i => i.Line).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return template.Items.Where(i => i.Group.Length > 0 ? lines.Contains(i.Group) : ids.Contains(Short(i.Id))).ToList() is { Count: > 0 } some ? some : template.Items;
    }

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (templates.ProblemOf(measure.Input.Text(TemplateField)) is { } problem) return Readings.Unclear(problem);
        var template = templates.Find(measure.Input.Text(TemplateField))!;
        var items = Chosen(template, measure.Input.Text(OnlyField));
        var (own, host) = (measure.Input.Text("access") == "own", measure.Input.Text("address"));
        var self = target.Device is { } d && (host.Length == 0 || host.Equals(d.Host, StringComparison.OrdinalIgnoreCase));
        if (self) host = target.Device!.Host;
        if (host.Length == 0) return Once("Trage im Check die Adresse des Geräts ein, das gelesen werden soll.");
        if ((target.Agent ?? target.Device?.Monitor) is not { } agent) return Once("Es ist kein Gerät ausgewählt, das dieses hier überwacht.");
        // Der Zugang am Netzwerkgerät geht vor, der aus der Vorlage ist für alle anderen.
        var access = own ? WalkSensor.Access(measure.Input) : self && target.Device!.Snmp ? secrets.Target(target.Device, true).Snmp : template.Access;
        if (access is null) return Readings.Unclear(own ? "Im Check fehlen Community oder Benutzer für SNMP." : $"Für dieses Gerät ist kein Zugang für SNMP eingetragen. Trage ihn am Netzwerkgerät, in der Vorlage „{template.Name}“ oder im Check ein.");
        var remotes = target.Services.GetRequiredService<SnmpRemotes>();
        var wish = new SnmpWish(SnmpTemplateRules.Roots(items), template.TimeoutMs, template.Retries);
        var answer = measure.Manual ? await remotes.ReadAsync(agent, host, access, ct, wish) : remotes.Take(measure.Check, agent, target.Id, host, access, wish);
        if (answer is null) return measure.Manual ? Readings.Unclear("Das Gerät, das misst, liest gerade schon andere aus. Bitte gleich noch einmal versuchen.") : null;
        if (answer.Reading is null) return answer.Error is null ? Readings.Missing("Das Gerät nennt über SNMP keinen der Werte aus der Vorlage.") : Readings.Unclear(answer.Error);
        measure.ReadUtc = answer.AtUtc;
        var (reading, series) = SnmpTemplateRules.Result(SnmpTemplateRules.Evaluate(items, answer.Reading));
        // Bricht das Lesen ab, fehlt vielleicht genau das, worum es geht.
        if (answer.Error is { } cut && reading.Status != SensorStatus.Error) return Readings.Unclear(cut);
        // Frühere Beschriftungen bleiben, damit auch der ältere Verlauf lesbar ist.
        var known = measure.Recall<Known>().Series;
        measure.Remember(new Known { Series = series.Concat(known.Where(k => !series.ContainsKey(k.Key))).Take(60).ToDictionary(k => k.Key, k => k.Value) });
        return reading;

        SensorReading? Once(string why) => measure.Manual || measure.Last is null ? Readings.Missing(why) : null;
    }
}
