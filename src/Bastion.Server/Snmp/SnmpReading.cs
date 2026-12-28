using System.IO.Compression;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Snmp;

/// <summary>Ein Eintrag im Baum der Werte.</summary>
/// <param name="Oid">Volle Nummer, damit die Seite Untergeordnetes nachladen kann.</param>
/// <param name="Short">Nummer ab dem Hauptzweig.</param>
/// <param name="Text">Wert, oder was darunter liegt („4 Zeilen“).</param>
/// <param name="Open">Hat Untergeordnetes.</param>
public sealed record SnmpBranch(string Oid, string Name, string Short, string Text, bool Open, string? Type = null, string? Description = null, string? Module = null);

/// <summary>Ein Ausschnitt des Baums. <paramref name="Total"/> zählt alle Einträge dieser Ebene.</summary>
public sealed record SnmpBranches(IReadOnlyList<SnmpBranch> Items, int Total);

/// <summary>
/// Alle SNMP-Werte eines Geräts, sortiert nach ihrer Nummer. Die Namen kommen erst beim Anzeigen dazu, so hilft eine neue MIB sofort auch bei
/// Werten, die schon gelesen sind.
/// </summary>
public sealed class SnmpReading : Bastion.Sensors.ISnmpValues
{
    public const int PerPage = 200;
    private const string Mib2 = "1.3.6.1.2.1", Enterprises = "1.3.6.1.4.1", Modules = "1.3.6.1.6.3";
    public const string NoName = "Ohne Namen";

    private readonly SnmpValueDto[] _values;
    private readonly MibIndex _index;

    public SnmpReading(IEnumerable<SnmpValueDto> values, MibIndex index)
    {
        _values = values.DistinctBy(v => v.Oid).ToArray();
        Array.Sort(_values, (a, b) => MibIndex.CompareOids(a.Oid, b.Oid));
        _index = index;
    }

    public int Count => _values.Length;
    public int Named => _values.Count(v => IsNamed(v.Oid));
    private bool IsNamed(string oid) => _index.Find(oid).Node is { Kind: MibKind.Scalar or MibKind.Column };

    /// <summary>Wie viele Werte jedes Modul benennt. So zeigt die Geräteseite nur die MIBs, die hier etwas bringen.</summary>
    public IReadOnlyDictionary<string, int> PerModule => _modules ??= _values.Select(v => _index.Find(v.Oid).Node).Where(n => n is { Kind: MibKind.Scalar or MibKind.Column, Module: not null })
        .GroupBy(n => n!.Module!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
    private IReadOnlyDictionary<string, int>? _modules;

    /// <summary>Hersteller, deren MIBs hier noch fehlen (ab 0.76.1).</summary>
    public IReadOnlyList<MissingMibs> Missing => _missing ??= MibVendors.Missing(_values.Where(v => !IsNamed(v.Oid)).Select(v => v.Oid));
    private IReadOnlyList<MissingMibs>? _missing;

    /// <summary>So, wie das Gerät sie gemeldet hat, nur mit Namen dazu.</summary>
    public IEnumerable<object> Raw() => _values.Select(v => (object)new { oid = v.Oid, name = Row(v).Name is { Length: > 0 } name ? name : null, type = v.Type, value = v.Value });

    // ---- Speichern ----
    public static byte[] Pack(IReadOnlyList<SnmpValueDto> values)
    {
        using var stream = new MemoryStream();
        using (var zip = new BrotliStream(stream, CompressionLevel.Optimal)) JsonSerializer.Serialize(zip, values.Select(v => new[] { v.Oid, v.Type, v.Value }));
        return stream.ToArray();
    }

    public static IReadOnlyList<SnmpValueDto> Unpack(byte[] data)
    {
        try
        {
            using var zip = new BrotliStream(new MemoryStream(data), CompressionMode.Decompress);
            return (JsonSerializer.Deserialize<List<string[]>>(zip) ?? []).Where(v => v.Length == 3).Select(v => new SnmpValueDto(v[0], v[1], v[2])).ToList();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException) { return []; }
    }

    // ---- Für Checks (ab 0.83.0) ----
    /// <summary>Ein einzelner Wert, null = das Gerät nennt ihn nicht.</summary>
    public string? Text(string oid) => Range(oid) is var (from, to) && to > from && _values[from].Oid == oid ? _values[from].Value : null;
    public double? Number(string oid) => ToNumber(Text(oid));

    /// <summary>Eine Spalte einer Tabelle: Zeile (alles hinter der Nummer) und Wert.</summary>
    public IReadOnlyDictionary<string, string> Column(string oid)
    {
        var (from, to) = Range(oid);
        return _values[from..to].Where(v => v.Oid.Length > oid.Length).ToDictionary(v => v.Oid[(oid.Length + 1)..], v => v.Value);
    }
    public IReadOnlyDictionary<string, double> NumbersOf(string oid) => Column(oid).Select(v => (v.Key, Value: ToNumber(v.Value))).Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!.Value);
    private static double? ToNumber(string? text) => double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    // ---- Baum ----
    /// <summary>Werte unter dieser Nummer, sie selbst eingeschlossen.</summary>
    private (int From, int To) Range(string oid)
    {
        int First(string target)
        {
            var (low, high) = (0, _values.Length);
            while (low < high) { var mid = (low + high) / 2; if (MibIndex.CompareOids(_values[mid].Oid, target) < 0) low = mid + 1; else high = mid; }
            return low;
        }
        var from = First(oid);
        var to = from;
        // Was unter einer Nummer steht, liegt am Stück. Die nächste Nummer daneben ist das Ende.
        if (MibIndex.Parent(oid) is { } parent && ulong.TryParse(oid.AsSpan(parent.Length + 1), out var last)) to = First($"{parent}.{last + 1}");
        else while (to < _values.Length && (_values[to].Oid == oid || _values[to].Oid.StartsWith(oid + ".", StringComparison.Ordinal))) to++;
        return (from, to);
    }

    private static string TopOf(string oid)
    {
        if (oid.StartsWith(Mib2 + ".", StringComparison.Ordinal)) return Mib2;
        if (oid.StartsWith(Modules + ".", StringComparison.Ordinal)) return Modules;
        return string.Join('.', oid.Split('.').Take(oid.StartsWith(Enterprises + ".", StringComparison.Ordinal) ? 7 : 3));
    }

    private static string Values(int n) => n == 1 ? "1 Wert" : $"{Numbers.De(n)} Werte";

    /// <summary>Die Hauptzweige: Allgemeines (mib-2) und je Hersteller einer.</summary>
    private SnmpBranches Tops()
    {
        List<SnmpBranch> tops = [];
        for (var i = 0; i < _values.Length;)
        {
            var top = TopOf(_values[i].Oid);
            var (from, to) = Range(top);
            to = Math.Max(to, i + 1);
            var part = _values.AsSpan(from, to - from);
            string? module = null;
            var (named, several) = (0, false);
            foreach (var v in part)
                if (_index.Find(v.Oid).Node is { Kind: MibKind.Scalar or MibKind.Column } node)
                {
                    named++;
                    if (module is null) module = node.Module; else if (module != node.Module) several = true;
                }
            // Bei einem Hersteller sagt der Name der MIB mehr als der seines Zweigs. Hat er mehrere, passt nur der.
            var name = named > 0 && !several && !string.IsNullOrEmpty(module) ? module : _index.ByOid.GetValueOrDefault(top) is { } known ? known.Name : named > 0 && module is { Length: > 0 } ? module : NoName;
            tops.Add(new(top, name, top, Values(to - from) + (named == 0 ? ", passende MIB fehlt" : named < to - from ? $", davon {Numbers.De(named)} mit Namen" : ""), true));
            i = to;
        }
        return new(tops, tops.Count);
    }

    /// <param name="oid">Zweig, dessen Untergeordnetes gefragt ist. null = die Hauptzweige.</param>
    public SnmpBranches Children(string? oid, int skip = 0)
    {
        if (oid is null) return Tops();
        var top = TopOf(oid + ".0");
        if (oid.Length < top.Length) top = oid;
        var here = _index.ByOid.GetValueOrDefault(oid);
        List<Func<SnmpBranch>> all = [];
        var (from, to) = Range(oid);
        if (here?.Kind is MibKind.Column or MibKind.Scalar || here is null && Flat(oid, from, to))
        {
            for (var i = from; i < to; i++) { var v = _values[i]; all.Add(() => Leaf(v, top, here)); }
            return Page();
        }
        for (var i = from; i < to;)
        {
            if (_values[i].Oid == oid) { var own = _values[i]; all.Add(() => Leaf(own, top, here)); i++; continue; }
            var child = oid + "." + Arc(_values[i].Oid, oid.Length + 1);
            var (first, end) = Range(child);
            end = Math.Max(end, i + 1);
            Add(child, first, end);
            i = end;
        }
        return Page();

        SnmpBranches Page() => new(all.Skip(skip).Take(PerPage).Select(f => f()).ToList(), all.Count);

        void Add(string child, int first, int end)
        {
            while (true)
            {
                var node = _index.ByOid.GetValueOrDefault(child);
                if (node?.Kind is MibKind.Row)
                {
                    // Die Zeile selbst sagt nichts, unter der Tabelle stehen gleich ihre Spalten.
                    for (var i = first; i < end;)
                    {
                        var column = child + "." + Arc(_values[i].Oid, child.Length + 1);
                        var (a, b) = Range(column);
                        b = Math.Max(b, i + 1);
                        Add(column, a, b);
                        i = b;
                    }
                    return;
                }
                if (end - first == 1 && node?.Kind is not (MibKind.Column or MibKind.Table)) { var v = _values[first]; all.Add(() => Leaf(v, top, null)); return; }
                if (node is null && Next(child, first, end) is { } deeper) { child = deeper; continue; }
                all.Add(() => new(child, node?.Name ?? "", Short(child, top), node?.Kind == MibKind.Table ? Rows(child) : Values(end - first), true, node is null ? null : SnmpFormat.Type(node), node?.Description, node?.Module));
                return;
            }
        }
    }

    private static string Arc(string oid, int at) => oid.IndexOf('.', at) is >= 0 and var end ? oid[at..end] : oid[at..];

    /// <summary>Führt eine Nummer ohne Namen nur zu einer einzigen weiter, überspringt der Baum sie.</summary>
    private string? Next(string oid, int from, int to)
    {
        if (_values[from].Oid.Length <= oid.Length) return null;
        var next = oid + "." + Arc(_values[from].Oid, oid.Length + 1);
        return _values[to - 1].Oid.StartsWith(next + ".", StringComparison.Ordinal) ? next : null;
    }

    /// <summary>Steht unter der Nummer direkt überall ein Wert?</summary>
    private bool Flat(string oid, int from, int to)
    {
        for (var i = from; i < to; i++) if (_values[i].Oid.Length <= oid.Length || _values[i].Oid.IndexOf('.', oid.Length + 1) >= 0) return false;
        return true;
    }

    private string Rows(string table)
    {
        HashSet<string> rows = new(StringComparer.Ordinal);
        var (from, to) = Range(table);
        for (var i = from; i < to; i++) if (_index.Find(_values[i].Oid) is { Node.Kind: MibKind.Column, Tail: var rest }) rows.Add(rest);
        return rows.Count == 0 ? Values(to - from) : rows.Count == 1 ? "1 Zeile" : $"{Numbers.De(rows.Count)} Zeilen";
    }

    private static string Short(string oid, string top) => oid.Length > top.Length ? oid[top.Length..] : oid;

    /// <param name="column">Der Wert steht unter seiner Spalte, dann nennt der Baum nur noch die Zeile.</param>
    private SnmpBranch Leaf(SnmpValueDto v, string top, MibNode? column)
    {
        var (node, rest) = _index.Find(v.Oid);
        var leaf = node?.Kind is MibKind.Scalar or MibKind.Column ? node : null;
        var text = SnmpFormat.Value(v, leaf, _index);
        if (column?.Kind == MibKind.Column) return new(v.Oid, RowName(column, rest), rest, text, false, SnmpFormat.Type(column), column.Description, column.Module);
        return new(v.Oid, leaf is null ? "" : rest is ".0" or "" ? leaf.Name : leaf.Name + rest, Short(v.Oid, top), text, false, leaf is null ? TypeName(v.Type) : SnmpFormat.Type(leaf), leaf?.Description, leaf?.Module);
    }

    private static string TypeName(string type) => type switch
    {
        SnmpTypes.Integer => "Zahl", SnmpTypes.Gauge => "Messwert", SnmpTypes.Counter => "Zähler", SnmpTypes.Counter64 => "Zähler (64 Bit)", SnmpTypes.Ticks => "Dauer", SnmpTypes.Text => "Text", SnmpTypes.Hex => "Bytes",
        SnmpTypes.Oid => "Verweis", SnmpTypes.Address => "IP-Adresse", _ => type,
    };

    /// <summary>Eine Zeile heißt nach ihrer Bezeichnung, zum Beispiel „eth0“. Gibt es keine, bleibt die Nummer.</summary>
    private string RowName(MibNode column, string rest)
    {
        if (MibIndex.Parent(column.Oid) is { } row && _index.LabelColumn(row) is { } label && label != column.Oid && ValueAt(label + rest) is { Type: SnmpTypes.Text, Value: { Length: > 0 } text }) return text.Length > 80 ? text[..79] + "…" : text;
        return "Zeile " + rest.TrimStart('.');
    }

    private SnmpValueDto? ValueAt(string oid)
    {
        var (from, to) = Range(oid);
        return from < to && _values[from].Oid == oid ? _values[from] : null;
    }

    // ---- Liste und Suche ----
    private SnmpBranch Row(SnmpValueDto v) => Leaf(v, v.Oid, null) with { Short = v.Oid };

    /// <summary>Alle Werte ohne Baum. Name ist bei Tabellen mit der Zeile dahinter („ifDescr.3“).</summary>
    public IEnumerable<SnmpBranch> List() => _values.Select(v => Row(v) with { Type = TypeName(v.Type) });

    /// <summary>Treffer für „Name, OID oder Wert“, jedes Wort muss irgendwo vorkommen.</summary>
    public SnmpBranches Search(string query, int skip = 0)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var hits = _values.Select(Row).Where(b => words.All(w => b.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || b.Oid.Contains(w, StringComparison.Ordinal) || b.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase)
            || b.Description?.Contains(w, StringComparison.CurrentCultureIgnoreCase) == true)).ToList();
        return new(hits.Skip(skip).Take(PerPage).ToList(), hits.Count);
    }
}
