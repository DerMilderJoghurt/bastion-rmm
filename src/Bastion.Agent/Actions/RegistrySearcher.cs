using System.IO.Enumeration;
using System.Text;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Ein Schlüssel beim Durchsuchen. Dahinter steht die Registrierung, in den Tests eine erfundene.</summary>
internal interface IRegistryNode : IDisposable
{
    DateTimeOffset? Changed { get; }
    IReadOnlyList<string> Keys { get; }
    IReadOnlyList<string> Names { get; }
    /// <summary>Null, wenn sich der Wert nicht lesen lässt.</summary>
    RegistryValueDto? Value(string name);
    /// <summary>Null, wenn der Schlüssel gesperrt oder inzwischen weg ist.</summary>
    IRegistryNode? Open(string name);
}

/// <summary>Durchsucht Schlüssel samt Unterschlüsseln. <paramref name="hit"/> liefert false, wenn genug gefunden ist.</summary>
internal sealed class RegistrySearcher(RegistryQuery query, Func<RegistryHitDto, bool> hit, CancellationToken ct)
{
    private readonly string _text = query.Text.Trim();
    private readonly HashSet<string> _types = query.Types.ToHashSet(StringComparer.OrdinalIgnoreCase);
    private readonly StringComparison _case = query.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private readonly string _hex = new([.. query.Text.Where(c => !char.IsWhiteSpace(c) && c != ',')]);

    public long Keys { get; private set; }
    public long Values { get; private set; }
    /// <summary>Schlüssel, die selbst SYSTEM nicht lesen darf.</summary>
    public long Denied { get; private set; }
    public string Current { get; private set; } = "";
    public bool Full { get; private set; }

    public bool Matches(string text) => _text.Length == 0 || query.Mode switch
    {
        "exact" => text.Equals(_text, _case),
        "wildcard" => FileSystemName.MatchesSimpleExpression(_text, text, !query.MatchCase),
        _ => text.Contains(_text, _case),
    };

    public bool MatchesData(RegistryValueDto value)
    {
        if (_text.Length == 0) return true;
        switch (value.Type)
        {
            case "REG_DWORD" or "REG_QWORD":
                // Anzeige „0x0000000a (10)“: beide Schreibweisen gelten, mit und ohne führende Nullen.
                var number = ulong.TryParse(value.Data, out var n) ? n : 0;
                return Matches(value.Data) || Matches($"0x{number:x}") || Matches(value.Display.Split(' ')[0]);
            case "REG_MULTI_SZ":
                return value.Data.Split('\n').Any(Matches) || Matches(value.Data.Replace('\n', ' '));
            case "REG_SZ" or "REG_EXPAND_SZ":
                return Matches(value.Data);
            default:
                if (_hex.Length > 1 && _hex.All(char.IsAsciiHexDigit) && value.Data.Contains(_hex, StringComparison.OrdinalIgnoreCase) && query.Mode == "contains") return true;
                if (value.Data.Length < 2 || !value.Data.All(char.IsAsciiHexDigit)) return false;
                // In Binärwerten steckt oft Text, mal mit zwei Bytes je Zeichen, mal mit einem.
                var bytes = Convert.FromHexString(value.Data.AsSpan(0, value.Data.Length & ~1));
                return Matches(Encoding.Unicode.GetString(bytes).TrimEnd('\0')) || Matches(Encoding.Latin1.GetString(bytes).TrimEnd('\0'));
        }
    }

    private bool InTime(DateTimeOffset? changed)
        => query.After is null && query.Before is null || changed is { } at && (query.After is not { } after || at >= after) && (query.Before is not { } before || at < before);

    /// <summary>Zweige, die Windows ein zweites Mal unter anderem Namen zeigt, kämen sonst doppelt.</summary>
    internal static bool IsMirror(string parent, string name, Func<string?> controlSet)
        => parent.Equals("HKEY_USERS", StringComparison.OrdinalIgnoreCase) && (name.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase) || name.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase) || UserHives.IsMount(name))
           || parent.Equals(@"HKEY_LOCAL_MACHINE\SYSTEM", StringComparison.OrdinalIgnoreCase) && name.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase) && name.Equals(controlSet(), StringComparison.OrdinalIgnoreCase);

    public void Run(string path, IRegistryNode node) => Walk(path, node, 0);

    private void Walk(string path, IRegistryNode node, int depth)
    {
        ct.ThrowIfCancellationRequested();
        Current = path;
        Keys++;
        var changed = node.Changed;
        if (InTime(changed)) Look(path, node, changed);
        // Tiefer als 512 Ebenen lässt Windows keine Schlüssel zu.
        if (Full || depth > 512) return;
        string? ControlSet()
        {
            using var select = node.Open("Select");
            return select?.Value("Current") is { } v && int.TryParse(v.Data, out var n) ? $"ControlSet{n:000}" : null;
        }
        foreach (var name in node.Keys)
        {
            if (IsMirror(path, name, ControlSet)) continue;
            using var child = node.Open(name);
            if (child is null) { Denied++; continue; }
            Walk($"{path}\\{name}", child, depth + 1);
            if (Full) return;
        }
    }

    private void Look(string path, IRegistryNode node, DateTimeOffset? changed)
    {
        if (query.Keys && _types.Count == 0 && Matches(path[(path.LastIndexOf('\\') + 1)..]) && !Found(new(path, "key", null, null, null, changed))) return;
        if (!query.Names && !query.Data) return;
        foreach (var name in node.Names)
        {
            ct.ThrowIfCancellationRequested();
            Values++;
            var named = query.Names && Matches(name);
            if (!named && !query.Data) continue;
            if (node.Value(name) is not { } value || _types.Count > 0 && !_types.Contains(value.Type)) continue;
            if (!named && !MatchesData(value)) continue;
            var display = value.Display.Length > 300 ? value.Display[..300] + " …" : value.Display;
            if (!Found(new(path, named ? "name" : "data", name, value.Type, display, changed))) return;
        }
    }

    private bool Found(RegistryHitDto found) => hit(found) || !(Full = true);
}
