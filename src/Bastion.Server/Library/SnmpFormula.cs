using System.Globalization;

namespace Bastion.Server.Library;

/// <summary>
/// Formel in einer SNMP-Vorlage, zum Beispiel <c>{0}/{1}*100</c> oder <c>IIF({1}=1, 0, {0})</c>. {0} ist der erste der angegebenen Werte. Es gibt Grundrechenarten, %, Vergleiche,
/// AND, OR, NOT und die Funktionen IIF, MIN, MAX, ABS und ROUND, sonst nichts.
/// </summary>
public sealed class SnmpFormula
{
    public const int MaxLength = 500;
    private const int MaxDepth = 40;

    /// <summary>Eine Formel, die sich nicht lesen oder nicht rechnen lässt. Der Text ist für den Benutzer.</summary>
    public sealed class Problem(string message) : Exception(message);

    private abstract record Node;
    private sealed record Constant(object Value) : Node;
    private sealed record Slot(int Index) : Node;
    private sealed record Call(string Name, IReadOnlyList<Node> Of) : Node;

    private readonly Node _root;
    /// <summary>Höchste Nummer in geschweiften Klammern, -1 = keine.</summary>
    public int Highest { get; private set; } = -1;

    private SnmpFormula(string text)
    {
        if (text.Length > MaxLength) throw new Problem($"Die Formel darf höchstens {MaxLength} Zeichen haben.");
        _text = text;
        _root = Or(0);
        Skip();
        if (_at < _text.Length) throw new Problem($"In der Formel stimmt etwas nicht, ab Zeichen {_at + 1}: „{_text[_at..Math.Min(_text.Length, _at + 12)]}“");
        _text = "";
    }

    public static SnmpFormula Parse(string text) => new(text);

    /// <returns>Zahl oder Text. null = einer der Werte fehlt, oder es wurde durch 0 geteilt.</returns>
    public object? Evaluate(IReadOnlyList<object?> values)
    {
        var result = Value(_root, values);
        return result switch { bool b => b ? 1d : 0d, double d when !double.IsFinite(d) => null, _ => result };
    }

    // ---- Lesen ----
    private readonly string _text;
    private int _at;

    private void Skip() { while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++; }
    private bool Take(string sign)
    {
        Skip();
        if (string.CompareOrdinal(_text, _at, sign, 0, sign.Length) != 0) return false;
        _at += sign.Length;
        return true;
    }
    private bool Word(string word)
    {
        Skip();
        var end = _at + word.Length;
        if (end > _text.Length || !_text.AsSpan(_at, word.Length).Equals(word, StringComparison.OrdinalIgnoreCase) || end < _text.Length && (char.IsLetterOrDigit(_text[end]) || _text[end] == '_')) return false;
        _at = end;
        return true;
    }
    private static int Deeper(int depth) => depth < MaxDepth ? depth + 1 : throw new Problem("Die Formel ist zu tief verschachtelt.");

    private Node Or(int depth) { var left = And(Deeper(depth)); while (Word("OR") || Take("||")) left = new Call("OR", [left, And(depth)]); return left; }
    private Node And(int depth) { var left = Compare(depth); while (Word("AND") || Take("&&")) left = new Call("AND", [left, Compare(depth)]); return left; }
    private Node Compare(int depth)
    {
        if (Word("NOT")) return new Call("NOT", [Compare(Deeper(depth))]);
        var left = Sum(depth);
        foreach (var (sign, name) in new[] { ("<=", "<="), (">=", ">="), ("<>", "<>"), ("!=", "<>"), ("==", "="), ("=", "="), ("<", "<"), (">", ">") })
            if (Take(sign)) return new Call(name, [left, Sum(depth)]);
        return left;
    }
    private Node Sum(int depth)
    {
        var left = Product(depth);
        while (true)
            if (Take("+")) left = new Call("+", [left, Product(depth)]);
            else if (Take("-")) left = new Call("-", [left, Product(depth)]);
            else return left;
    }
    private Node Product(int depth)
    {
        var left = Single(depth);
        while (true)
            if (Take("*")) left = new Call("*", [left, Single(depth)]);
            else if (Take("/")) left = new Call("/", [left, Single(depth)]);
            else if (Take("%")) left = new Call("%", [left, Single(depth)]);
            else return left;
    }

    private static readonly Dictionary<string, (int Least, int Most)> Functions = new(StringComparer.Ordinal) { ["IIF"] = (3, 3), ["IF"] = (3, 3), ["MIN"] = (1, 20), ["MAX"] = (1, 20), ["ABS"] = (1, 1), ["ROUND"] = (1, 2) };

    private Node Single(int depth)
    {
        Skip();
        if (_at >= _text.Length) throw new Problem("Die Formel hört mittendrin auf.");
        if (Take("-")) return new Call("-", [new Constant(0d), Single(Deeper(depth))]);
        if (Take("(")) { var inner = Or(Deeper(depth)); if (!Take(")")) throw new Problem("In der Formel fehlt eine schließende Klammer."); return inner; }
        var c = _text[_at];
        if (c == '{')
        {
            var end = _text.IndexOf('}', _at);
            if (end < 0 || !int.TryParse(_text.AsSpan(_at + 1, end - _at - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index > 99) throw new Problem("In geschweiften Klammern steht die Nummer eines Werts, zum Beispiel {0}.");
            (_at, Highest) = (end + 1, Math.Max(Highest, index));
            return new Slot(index);
        }
        if (c is '"' or '\'')
        {
            var end = _text.IndexOf(c, _at + 1);
            if (end < 0) throw new Problem("In der Formel fehlt ein Anführungszeichen.");
            var text = _text[(_at + 1)..end];
            _at = end + 1;
            return new Constant(text);
        }
        var start = _at;
        if (char.IsAsciiDigit(c) || c == '.')
        {
            while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.')) _at++;
            return double.TryParse(_text.AsSpan(start, _at - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? new Constant(number) : throw new Problem($"„{_text[start.._at]}“ ist keine Zahl.");
        }
        while (_at < _text.Length && char.IsAsciiLetter(_text[_at])) _at++;
        var name = _text[start.._at].ToUpperInvariant();
        if (!Functions.TryGetValue(name, out var allowed)) throw new Problem($"„{(_at > start ? _text[start.._at] : c.ToString())}“ kennt die Formel nicht. Möglich sind IIF, MIN, MAX, ABS und ROUND.");
        if (!Take("(")) throw new Problem($"Nach {name} fehlt eine Klammer.");
        List<Node> of = [Or(Deeper(depth))];
        // Zahlen haben hier einen Punkt, deshalb trennen Komma und Semikolon.
        while (Take(",") || Take(";")) of.Add(Or(Deeper(depth)));
        if (!Take(")")) throw new Problem("In der Formel fehlt eine schließende Klammer.");
        if (of.Count < allowed.Least || of.Count > allowed.Most) throw new Problem($"{name} braucht {(allowed.Least == allowed.Most ? allowed.Least.ToString(CultureInfo.InvariantCulture) : $"{allowed.Least} bis {allowed.Most}")} Angaben in der Klammer.");
        return new Call(name == "IF" ? "IIF" : name, of);
    }

    // ---- Rechnen ----
    private static object? Value(Node node, IReadOnlyList<object?> values)
    {
        if (node is Constant c) return c.Value;
        if (node is Slot s) return s.Index < values.Count ? values[s.Index] : null;
        var (name, of) = (Call)node;
        // Nur der Zweig, der gilt, muss einen Wert haben.
        if (name == "IIF") return Value(of[0], values) is { } test ? Value(True(test) ? of[1] : of[2], values) : null;
        List<object> v = [];
        foreach (var o in of) if (Value(o, values) is { } x) v.Add(x); else return null;
        switch (name)
        {
            case "AND": return True(v[0]) && True(v[1]);
            case "OR": return True(v[0]) || True(v[1]);
            case "NOT": return !True(v[0]);
            case "=": return Same(v[0], v[1]);
            case "<>": return !Same(v[0], v[1]);
        }
        var n = new double[v.Count];
        for (var i = 0; i < n.Length; i++) if (Number(v[i]) is { } number) n[i] = number; else return null;
        return name switch
        {
            "<" => n[0] < n[1], ">" => n[0] > n[1], "<=" => n[0] <= n[1], ">=" => n[0] >= n[1],
            "+" => n[0] + n[1], "-" => n[0] - n[1], "*" => n[0] * n[1], "/" => n[1] == 0 ? null : n[0] / n[1], "%" => n[1] == 0 ? null : n[0] % n[1],
            "MIN" => n.Min(), "MAX" => n.Max(), "ABS" => Math.Abs(n[0]),
            _ => Math.Round(n[0], n.Length > 1 ? (int)Math.Clamp(n[1], 0, 10) : 0, MidpointRounding.AwayFromZero),
        };
    }

    private static bool True(object value) => value is bool b ? b : Number(value) is { } n && n != 0;
    private static double? Number(object value) => value switch { double d => d, bool b => b ? 1 : 0, string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) => n, _ => null };
    private static bool Same(object a, object b) => Number(a) is { } x && Number(b) is { } y ? x == y : string.Equals(a.ToString(), b.ToString(), StringComparison.OrdinalIgnoreCase);
}
