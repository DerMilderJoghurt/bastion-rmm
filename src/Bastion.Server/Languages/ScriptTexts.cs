using System.Globalization;
using System.Text;

namespace Bastion.Server.Languages;

/// <summary>Findet in JavaScript die Zeichenketten und tauscht Texte darin aus (ab 0.73.0). Vergleiche, Schlüssel und Selektoren bleiben, wie sie sind.</summary>
public static class ScriptTexts
{
    /// <summary>Ab hier steht je ein Zeichen für ein <c>${…}</c>, damit <see cref="HtmlTexts"/> eine Vorlage am Stück sieht.</summary>
    private const char Hole = '\uE000';

    /// <summary>Aufrufe, deren erstes Argument ein Name ist und kein Text.</summary>
    private static readonly HashSet<string> NoText =
    [
        "querySelector", "querySelectorAll", "closest", "matches", "getElementById", "getAttribute", "setAttribute", "hasAttribute", "removeAttribute", "toggleAttribute", "createElement", "createElementNS",
        "addEventListener", "removeEventListener", "getItem", "setItem", "removeItem", "startsWith", "endsWith", "includes", "indexOf", "fetch", "import", "RegExp", "URL", "Event", "CustomEvent", "get", "set", "has", "contains", "toggle",
    ];

    /// <param name="text">Bekommt einen Text, Ausdrücke darin als {0}, {1} …, und liefert den Ersatz oder null.</param>
    public static string Replace(string script, Func<string, string?> text) => Replace(script, '\0', text).Script;

    /// <param name="open">Anführungszeichen, in dem das Stück anfängt: In einer Seite setzt Razor mitten in Zeichenketten Werte ein.</param>
    public static (string Script, char Open) Replace(string script, char open, Func<string, string?> text)
    {
        var b = new StringBuilder(script.Length + 256);
        var at = 0;
        if (open != '\0')
        {
            while (at < script.Length && script[at] != open) at += script[at] == '\\' ? 2 : 1;
            at = Math.Min(script.Length, at + 1);
            b.Append(script, 0, at);
            if (at == script.Length && (at == 0 || script[at - 1] != open)) return (script, open);
        }
        open = '\0';
        Code(script, ref at, b, text, nested: false, ref open);
        return (b.ToString(), open);
    }

    /// <summary>Ein Stück Programm bis zum Ende oder, in einer Vorlage, bis zur schließenden Klammer.</summary>
    private static void Code(string s, ref int i, StringBuilder b, Func<string, string?> text, bool nested, ref char open)
    {
        var depth = 0;
        // Letztes Zeichen, das kein Leerraum ist: Daran sieht man, ob „/“ teilt oder einen regulären Ausdruck beginnt.
        var last = '\0';
        var word = "";
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { b.Append(c); i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] is '/' or '*')
            {
                var line = s[i + 1] == '/';
                var end = s.IndexOf(line ? "\n" : "*/", i + 2, StringComparison.Ordinal);
                var stop = end < 0 ? s.Length : line ? end : end + 2;
                b.Append(s, i, stop - i);
                i = stop;
                continue;
            }
            if (c == '/' && (last == '\0' || "(,=:[!&|?{};+-*%<>~^".Contains(last) || word is "return" or "typeof" or "case" or "in" or "of"))
            {
                var start = i++;
                for (var set = false; i < s.Length && (s[i] != '/' || set) && s[i] != '\n'; i++)
                {
                    if (s[i] == '\\') i++;
                    else if (s[i] == '[') set = true;
                    else if (s[i] == ']') set = false;
                }
                i = Math.Min(s.Length, i + 1);
                b.Append(s, start, i - start);
                (last, word) = ('/', "/");
                continue;
            }
            if (c is '\'' or '"')
            {
                var start = i++;
                while (i < s.Length && s[i] != c && s[i] != '\n') i += s[i] == '\\' ? 2 : 1;
                if (i >= s.Length) { b.Append(s, start, s.Length - start); (i, open) = (s.Length, c); return; }
                i = Math.Min(s.Length, i + 1);
                var literal = s[start..i];
                b.Append(IsText(s, start, i, b, last, word) ? Quoted(literal, c, text) : literal);
                (last, word) = ('"', "");
                continue;
            }
            if (c == '`') { Template(s, ref i, b, text, IsText(s, i, -1, b, last, word), ref open); (last, word) = ('"', ""); continue; }
            if (char.IsLetter(c) || c is '_' or '$')
            {
                var start = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$')) i++;
                word = s[start..i];
                b.Append(word);
                last = 'a';
                continue;
            }
            if (nested && c == '}' && depth == 0) return;
            if (c == '{') depth++;
            else if (c == '}') depth--;
            b.Append(c);
            // Eine Liste wie „of [['Text'“ ist kein Zugriff über einen Namen, nur „name[“ ist einer.
            var named = c is '(' or '.' || c == '[' && last == 'a' && word is not ("of" or "in" or "return" or "case" or "typeof" or "await" or "yield");
            (last, word) = (c, named ? word : "");
            i++;
        }
    }

    private static void Template(string s, ref int i, StringBuilder b, Func<string, string?> text, bool isText, ref char open)
    {
        var start = i;
        var parts = new StringBuilder();
        var holes = new List<string>();
        i++;
        while (i < s.Length && s[i] != '`')
        {
            if (s[i] == '\\') { parts.Append(s, i, Math.Min(2, s.Length - i)); i += 2; continue; }
            if (s[i] == '$' && i + 1 < s.Length && s[i + 1] == '{')
            {
                i += 2;
                var inner = new StringBuilder();
                Code(s, ref i, inner, text, nested: true, ref open);
                i++;
                parts.Append((char)(Hole + holes.Count));
                holes.Add(inner.ToString());
                continue;
            }
            parts.Append(s[i++]);
        }
        if (i >= s.Length) { b.Append(s, start, s.Length - start); open = '`'; return; }
        i++;
        var body = parts.ToString();
        if (isText) (body, _) = HtmlTexts.Replace(body, default, Whole);
        b.Append('`');
        foreach (var c in body) if (c >= Hole && c < Hole + holes.Count) b.Append("${").Append(holes[c - Hole]).Append('}'); else b.Append(c);
        b.Append('`');

        string? Whole(string piece)
        {
            // Ausdrücke zählen je Text von vorn. Im Ersatz dürfen sie in anderer Reihenfolge stehen.
            var own = new List<char>();
            var key = new StringBuilder();
            foreach (var c in piece)
            {
                if (c < Hole || c >= Hole + holes.Count) { key.Append(c); continue; }
                key.Append('{').Append(own.Count.ToString(CultureInfo.InvariantCulture)).Append('}');
                own.Add(c);
            }
            if (text(Unescape(key.ToString())) is not { } other) return null;
            var result = Escape(other, '`');
            for (var n = 0; n < own.Count; n++) result = result.Replace("{" + n.ToString(CultureInfo.InvariantCulture) + "}", own[n].ToString(), StringComparison.Ordinal);
            return result;
        }
    }

    private static string Quoted(string literal, char quote, Func<string, string?> text)
    {
        var body = Unescape(literal[1..^1]);
        var (done, _) = HtmlTexts.Replace(body, default, text);
        return done == body ? literal : quote + Escape(done, quote) + quote;
    }

    /// <summary>Kein Text sind Vergleiche, Fälle, Schlüssel und Selektoren.</summary>
    private static bool IsText(string s, int start, int end, StringBuilder before, char last, string word)
    {
        var tail = before.Length;
        while (tail > 0 && char.IsWhiteSpace(before[tail - 1])) tail--;
        // Davor: „==“, „===“, „!=“, „case“, „[“ nach einem Namen und Aufrufe, die Namen von Elementen erwarten.
        if (last == '=' && tail > 1 && before[tail - 2] is '=' or '!') return false;
        if (word == "case" && last == 'a') return false;
        if (last == '(' && NoText.Contains(word)) return false;
        if (last == '[' && word.Length > 0) return false;
        if (end < 0) return true;
        var after = end;
        while (after < s.Length && char.IsWhiteSpace(s[after])) after++;
        if (after + 1 < s.Length && s[after] is '=' or '!' && s[after + 1] == '=') return false;
        // { 'Schlüssel': … }, aber nicht … ? 'Ja' : 'Nein'
        return !(after < s.Length && s[after] == ':' && last is '{' or ',');
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var b = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { b.Append(s[i]); continue; }
            var c = s[++i];
            if (c == 'u' && i + 4 < s.Length && ushort.TryParse(s.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) { b.Append((char)code); i += 4; }
            else b.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => c });
        }
        return b.ToString();
    }

    private static string Escape(string s, char quote) => s.Replace("\\", "\\\\").Replace(quote.ToString(), "\\" + quote).Replace("\r", "\\r").Replace("\n", quote == '`' ? "\n" : "\\n").Replace("\t", "\\t").Replace("${", quote == '`' ? "\\${" : "${");
}
