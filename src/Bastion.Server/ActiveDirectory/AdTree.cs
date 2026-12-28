using Bastion.Shared.Contracts;

namespace Bastion.Server.ActiveDirectory;

/// <summary>
/// Das gespeicherte Verzeichnis einer Domäne zum Nachschlagen: Ordner, Inhalt, Gruppen in beide Richtungen und Wege (ab 0.103.0).
/// Ein Objekt ist hier immer seine Stelle in <see cref="Items"/>. Ordner stehen vor ihrem Inhalt, alles unter einem Ordner liegt am Stück dahinter.
/// </summary>
public sealed class AdTree
{
    private readonly Dictionary<string, int> _byId = new(StringComparer.OrdinalIgnoreCase), _bySam = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<int>?[] _children, _members;
    private readonly int[] _end;

    public string BaseDn { get; }
    public IReadOnlyList<AdObjectDto> Items { get; }
    public int Total { get; }

    public AdTree(AdObjectsDto data)
    {
        (BaseDn, Items, Total) = (data.BaseDn, data.Items, data.Total);
        (_children, _members, _end) = (new List<int>?[Items.Count], new List<int>?[Items.Count], new int[Items.Count]);
        for (var i = 0; i < Items.Count; i++)
        {
            var o = Items[i];
            _byId[o.Id] = i;
            if (o.Kind is AdObjectKinds.User or AdObjectKinds.Computer or AdObjectKinds.Group or AdObjectKinds.Managed) _bySam.TryAdd(SamOf(i), i);
            if (o.Parent >= 0) (_children[o.Parent] ??= []).Add(i);
            foreach (var g in o.Groups ?? []) (_members[g] ??= []).Add(i);
        }
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            _end[i] = Math.Max(_end[i], i + 1);
            if (Items[i].Parent is >= 0 and var p) _end[p] = Math.Max(_end[p], _end[i]);
        }
        for (var i = 0; i < Items.Count; i++) if (AdObjectKinds.Folder(Items[i].Kind)) _byPath.TryAdd(Path(i), i);
    }

    /// <summary>Stimmt der Aufbau? Alles andere würde beim Nachschlagen ins Leere greifen.</summary>
    public static bool Sound(AdObjectsDto data)
    {
        var items = data.Items;
        if (items is not { Count: > 0 and <= AdKinds.MaxObjects + 1000 } || items[0].Parent != -1 || string.IsNullOrEmpty(data.BaseDn)) return false;
        var open = new Stack<int>([0]);
        for (var i = 0; i < items.Count; i++)
        {
            var o = items[i];
            if (o?.Id is null || o.Kind is null || o.Name is null || (o.Groups?.Any(g => g < 0 || g >= items.Count) ?? false)) return false;
            if (i == 0) continue;
            while (open.Count > 0 && open.Peek() != o.Parent) open.Pop();
            if (open.Count == 0) return false;
            open.Push(i);
        }
        return true;
    }

    public AdObjectDto this[int i] => Items[i];
    /// <summary>Stelle eines Objekts, -1 = gibt es nicht (mehr).</summary>
    public int Find(string? id) => id is not null && _byId.TryGetValue(Key(id), out var i) ? i : -1;
    /// <summary>Anmeldename ohne Domäne, bei Computern samt Dollarzeichen.</summary>
    public int FindSam(string? sam) => sam is not null && _bySam.TryGetValue(sam[(sam.IndexOf('\\') + 1)..], out var i) ? i : -1;
    public int FindComputer(string? name) => string.IsNullOrEmpty(name) ? -1 : FindSam(name.Split('.')[0] + "$");
    /// <summary>Ordner zu einem Weg wie „firma.example/Computer/Büro“.</summary>
    public int FindFolder(string? path) => path is not null && _byPath.TryGetValue(path, out var i) ? i : -1;
    public static string Key(string id) => id.Replace("-", "", StringComparison.Ordinal);

    public string SamOf(int i) => Items[i].Sam ?? Items[i].Name;
    /// <summary>Name, wie ihn Menschen suchen: der Anzeigename, sonst der Name.</summary>
    public string NameOf(int i) => Items[i].Name;
    public IReadOnlyList<int> Children(int i) => _children[i] ?? [];
    /// <summary>Unmittelbare Mitglieder einer Gruppe, auch solche, die sie als Hauptgruppe haben.</summary>
    public IReadOnlyList<int> Members(int i) => _members[i] ?? [];
    /// <summary>Alles unter einem Ordner, ohne ihn selbst.</summary>
    public IEnumerable<int> Below(int i) => Enumerable.Range(i + 1, _end[i] - i - 1);
    public bool IsBelow(int i, int folder) => i >= folder && i < _end[folder];

    /// <summary>Die Ordner darüber, der nächste zuerst.</summary>
    public IEnumerable<int> Above(int i) { for (var p = Items[i].Parent; p >= 0; p = Items[p].Parent) yield return p; }

    /// <summary>„firma.example/Computer/Büro“, bei einem Objekt samt seinem Namen.</summary>
    public string Path(int i) => string.Join('/', Above(i).Reverse().Append(i).Select(x => Items[x].Name));

    public string Dn(int i)
    {
        if (i == 0) return BaseDn;
        return string.Join(',', Above(i).Prepend(i).Where(x => x != 0).Select(x => (Items[x].Kind == AdObjectKinds.Unit ? "OU=" : "CN=") + DistinguishedName.Escape(Items[x].Name)).Append(BaseDn));
    }

    /// <summary>Alle Gruppen eines Objekts, auch über andere Gruppen.</summary>
    public HashSet<int> GroupsOf(int i) => Reach(i, x => Items[x].Groups ?? []);
    /// <summary>Alle Mitglieder einer Gruppe, auch über andere Gruppen.</summary>
    public HashSet<int> MembersOf(int i) => Reach(i, Members);

    private static HashSet<int> Reach(int from, Func<int, IReadOnlyList<int>> next)
    {
        var (found, open) = (new HashSet<int>(), new Stack<int>(next(from)));
        // Gruppen dürfen sich im Kreis enthalten.
        while (open.TryPop(out var i)) if (found.Add(i)) foreach (var n in next(i)) open.Push(n);
        return found;
    }

    /// <summary>Eine Gruppe oder ein Konto mit fester Nummer, z. B. 512 = Domänen-Admins.</summary>
    public int FindRid(long rid, string kind) { for (var i = 0; i < Items.Count; i++) if (Items[i].Rid == rid && Items[i].Kind == kind) return i; return -1; }

    /// <summary>Warum ein Objekt Macht über die ganze Domäne hat: der Name der ersten Gruppe, über die es sie hat.</summary>
    public string? AdminBy(int i)
    {
        var o = Items[i];
        if (AdObjectKinds.Folder(o.Kind)) return Below(i).FirstOrDefault(x => Items[x].Is(AdFlags.Admin)) is > 0 and var hit ? Items[hit].Name : null;
        if (!o.Is(AdFlags.Admin)) return null;
        // Die nächste mächtige Gruppe, sonst ist es das Objekt selbst.
        return GroupsOf(i).Where(g => Items[g].Is(AdFlags.Admin)).OrderBy(g => Items[g].Rid is > 500 and < 560 ? 0 : 1).ThenBy(g => Items[g].Rid).Select(g => Items[g].Name).FirstOrDefault() ?? o.Name;
    }
}
