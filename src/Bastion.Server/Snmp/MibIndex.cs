using Bastion.Shared.Contracts;

namespace Bastion.Server.Snmp;

/// <summary>Ein Name mit seiner fertigen Nummer.</summary>
/// <param name="Module">Leer = aus der mitgelieferten Liste.</param>
/// <param name="Type">Bis auf den Grundtyp aufgelöst.</param>
/// <param name="Index">Schlüssel einer Zeile, nur bei <see cref="MibKind.Row"/>.</param>
public sealed record MibNode(string Oid, string Name, string Module, MibKind Kind, MibType? Type, string? Access, string? Units, string? Description, IReadOnlyList<string> Index);

/// <param name="Missing">Module, die fehlen und hochgeladen werden sollten.</param>
/// <param name="Open">Symbole ohne Nummer, obwohl kein Modul fehlt.</param>
public sealed record MibStatus(int Symbols, IReadOnlyList<string> Missing, int Open);

/// <summary>Alle Namen aus den hochgeladenen MIBs und der mitgelieferten Liste. Ändert sich eine MIB, entsteht ein neuer.</summary>
public sealed class MibIndex
{
    private const int MaxDepth = 128;

    /// <summary>Alle Namen je Nummer. Beschreiben zwei Module dieselbe, zählt das hochgeladene.</summary>
    public IReadOnlyDictionary<string, MibNode> ByOid => _byOid;
    public IReadOnlyDictionary<string, MibStatus> Modules => _modules;
    private readonly Dictionary<string, MibNode> _byOid = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MibStatus> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<MibNode>> _byModule = new(StringComparer.Ordinal);
    /// <summary>Je Tabelle die Spalte, deren Text eine Zeile am besten benennt.</summary>
    private readonly Dictionary<string, string?> _labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<MibNode>> _columns = new(StringComparer.Ordinal);

    public IReadOnlyList<MibNode> Of(string module) => _byModule.GetValueOrDefault(module) ?? [];

    public MibIndex(IReadOnlyCollection<MibModule> modules)
    {
        foreach (var n in BaseNames.Nodes) _byOid[n.Oid] = n;
        var uploaded = modules.ToDictionary(m => m.Name, StringComparer.Ordinal);
        var symbols = modules.ToDictionary(m => m.Name, m => m.Symbols.GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal), StringComparer.Ordinal);
        var from = modules.ToDictionary(m => m.Name, m => m.Imports.SelectMany(i => i.Value.Select(n => (n, i.Key))).GroupBy(x => x.n).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal), StringComparer.Ordinal);
        Dictionary<(string, string), string?> known = [];

        string? Number(string module, string name, int depth)
        {
            if (known.TryGetValue((module, name), out var oid)) return oid;
            if (depth > MaxDepth) return null;
            // Bis feststeht, wohin der Name gehört, gilt er als offen. Verweisen zwei aufeinander, endet es hier.
            known[(module, name)] = null;
            string? found = null;
            if (symbols.GetValueOrDefault(module)?.GetValueOrDefault(name) is { } s)
            {
                var above = s.Parent.Length == 0 ? "" : Number(module, s.Parent, depth + 1);
                if (above is not null) found = above.Length == 0 ? string.Join('.', s.Arcs) : s.Arcs.Count == 0 ? above : above + "." + string.Join('.', s.Arcs);
            }
            else if (from.GetValueOrDefault(module)?.GetValueOrDefault(name) is { } other && uploaded.ContainsKey(other) && other != module) found = Number(other, name, depth + 1);
            found ??= BaseNames.ByName.GetValueOrDefault(name)?.Oid;
            if (found?.Length > SnmpTypes.MaxOid) found = null;
            return known[(module, name)] = found;
        }

        MibType? TypeOf(string module, string name, int depth = 0)
        {
            if (depth > 16) return null;
            if (uploaded.GetValueOrDefault(module) is { } m && m.Types.TryGetValue(name, out var own)) return own;
            return from.GetValueOrDefault(module)?.GetValueOrDefault(name) is { } other && uploaded.ContainsKey(other) && other != module && TypeOf(other, name, depth + 1) is { } type ? type : BaseNames.Types.GetValueOrDefault(name);
        }

        foreach (var m in modules.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            List<MibNode> nodes = [];
            var rows = m.Symbols.Where(s => s.SequenceOf).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            var byName = symbols[m.Name];
            var open = 0;
            foreach (var s in byName.Values)
            {
                if (Number(m.Name, s.Name, 0) is not { Length: > 0 } oid) { open++; continue; }
                // Eine Zeile hängt an ihrer Tabelle, eine Spalte an ihrer Zeile.
                var kind = s.Macro switch
                {
                    "OBJECT-TYPE" when s.SequenceOf => MibKind.Table,
                    "OBJECT-TYPE" when s.Index is not null || s.Augments is not null || rows.Contains(s.Parent) => MibKind.Row,
                    "OBJECT-TYPE" when byName.TryGetValue(s.Parent, out var above) && (above.Index is not null || above.Augments is not null || rows.Contains(above.Parent)) => MibKind.Column,
                    "OBJECT-TYPE" => MibKind.Scalar,
                    "NOTIFICATION-TYPE" or "TRAP-TYPE" => MibKind.Notification,
                    _ => MibKind.Group,
                };
                var index = s.Index ?? (s.Augments is { } base1 ? IndexOf(m.Name, base1) : null) ?? [];
                nodes.Add(new(oid, s.Name, m.Name, kind, kind is MibKind.Scalar or MibKind.Column && s.Type is not null ? Flatten(s.Type, n => TypeOf(m.Name, n)) : null, s.Access, s.Units, s.Description, index));
            }
            nodes.Sort((a, b) => CompareOids(a.Oid, b.Oid));
            _byModule[m.Name] = nodes;
            foreach (var n in nodes)
                if (!_byOid.TryGetValue(n.Oid, out var there) || there.Module.Length == 0 || there.Kind == MibKind.Group && n.Kind != MibKind.Group) _byOid[n.Oid] = n;
            var missing = m.Imports.Where(i => !uploaded.ContainsKey(i.Key) && (!BaseNames.Modules.Contains(i.Key)
                || i.Value.Any(n => !MibParser.Macros.Contains(n) && !BaseNames.ByName.ContainsKey(n) && !BaseNames.Types.ContainsKey(n) && !BaseNames.Basic.Contains(n)))).Select(i => i.Key).Order(StringComparer.Ordinal).ToList();
            _modules[m.Name] = new(byName.Count, missing, open);
        }
        foreach (var n in _byOid.Values.Where(n => n.Kind == MibKind.Column))
            if (Parent(n.Oid) is { } row) { if (!_columns.TryGetValue(row, out var list)) _columns[row] = list = []; list.Add(n); }

        IReadOnlyList<string>? IndexOf(string module, string row)
        {
            if (symbols.GetValueOrDefault(module)?.GetValueOrDefault(row)?.Index is { } own) return own;
            if (from.GetValueOrDefault(module)?.GetValueOrDefault(row) is { } other && symbols.GetValueOrDefault(other)?.GetValueOrDefault(row)?.Index is { } theirs) return theirs;
            return BaseNames.ByName.GetValueOrDefault(row)?.Index;
        }
    }

    /// <summary>Folgt den Namen eines Typs bis zum Grundtyp und nimmt unterwegs Aufzählung, Länge und Anzeigehinweis mit.</summary>
    internal static MibType Flatten(MibType type, Func<string, MibType?> find)
    {
        for (var i = 0; i < 16 && !BaseNames.Basic.Contains(type.Base) && find(type.Base) is { } below; i++)
            type = new(below.Base, type.Names ?? below.Names, type.Range ?? below.Range, type.Hint ?? below.Hint);
        return type;
    }

    public static string? Parent(string oid) => oid.LastIndexOf('.') is > 0 and var at ? oid[..at] : null;

    /// <summary>Der Name mit dem längsten passenden Anfang und was dahinter noch kommt („.0“, „.12“).</summary>
    public (MibNode? Node, string Tail) Find(string oid)
    {
        for (var at = oid.Length; at > 0; at = oid.LastIndexOf('.', at - 1))
            if (_byOid.TryGetValue(oid[..at], out var node)) return (node, oid[at..]);
        return (null, oid);
    }

    /// <summary>Spalte, die sagt, wie die Zeilen heißen, zum Beispiel ifDescr. null = es gibt keine.</summary>
    public string? LabelColumn(string row)
    {
        lock (_labels)
        {
            if (_labels.TryGetValue(row, out var known)) return known;
            string[] ends = ["Name", "Descr", "Description", "Label", "Alias"];
            var text = (_columns.GetValueOrDefault(row) ?? []).Where(c => c.Type is { Base: "OCTET STRING" } or { Base: "DisplayString" }).ToList();
            return _labels[row] = ends.Select(e => text.FirstOrDefault(c => c.Name.EndsWith(e, StringComparison.Ordinal))).FirstOrDefault(c => c is not null)?.Oid;
        }
    }

    public static int CompareOids(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            ulong x = 0, y = 0;
            while (i < a.Length && a[i] != '.') x = x * 10 + (ulong)(a[i++] - '0');
            while (j < b.Length && b[j] != '.') y = y * 10 + (ulong)(b[j++] - '0');
            if (x != y) return x.CompareTo(y);
            i++; j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
