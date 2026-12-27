using System.Text;

namespace Bastion.Server.Languages;

/// <summary>Findet in einem Stück HTML die sichtbaren Texte und tauscht sie aus (ab 0.73.0). Ein Stück darf mitten in einem Tag anfangen, der Stand danach geht an das nächste.</summary>
public static class HtmlTexts
{
    /// <param name="Tag">Innerhalb eines Tags.</param>
    /// <param name="Quote">Innerhalb eines Attributwerts, sonst 0.</param>
    /// <param name="Raw">Name des Elements, dessen Inhalt kein HTML ist (script, style).</param>
    /// <param name="Name">Name des laufenden Tags.</param>
    /// <param name="Attribute">Name des laufenden Attributs.</param>
    /// <param name="Script">Anführungszeichen, in dem ein Skript gerade steht, sonst 0.</param>
    public readonly record struct State(bool Tag = false, char Quote = '\0', string? Raw = null, string? Name = null, string? Attribute = null, char Script = '\0');

    /// <summary>Attribute, die Menschen lesen.</summary>
    private static readonly HashSet<string> Readable = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "placeholder", "aria-label", "alt", "label", "data-tip", "data-confirm", "data-confirm-title", "data-confirm-ok", "data-title", "data-label", "data-empty", "data-ask", "data-ask-ok", "data-text", "data-hint", "data-none", "data-what", "data-name-label", "data-bulk-text", "data-standard-name",
    };

    public static bool IsReadable(string attribute) => Readable.Contains(attribute);

    /// <param name="text">Bekommt einen Text ohne Leerraum am Rand und liefert den Ersatz oder null.</param>
    /// <param name="script">Bekommt den Inhalt von script-Elementen.</param>
    public static (string Html, State After) Replace(string html, State state, Func<string, string?> text, Func<string, char, (string Script, char Open)>? script = null)
    {
        var b = new StringBuilder(html.Length + 32);
        var (tag, quote, raw, name, attribute, open) = state;
        var i = 0;
        while (i < html.Length)
        {
            if (raw is not null && !tag)
            {
                var end = html.IndexOf("</" + raw, i, StringComparison.OrdinalIgnoreCase);
                var body = end < 0 ? html[i..] : html[i..end];
                if (raw == "script" && script is not null) (body, open) = script(body, open);
                b.Append(body);
                if (end < 0) break;
                (i, raw, open) = (end, null, '\0');
                continue;
            }
            if (!tag)
            {
                if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
                {
                    var end = html.IndexOf("-->", i, StringComparison.Ordinal);
                    var stop = end < 0 ? html.Length : end + 3;
                    b.Append(html, i, stop - i);
                    i = stop;
                    continue;
                }
                var next = i;
                while (next < html.Length && !(html[next] == '<' && next + 1 < html.Length && (char.IsAsciiLetter(html[next + 1]) || html[next + 1] is '/' or '!'))) next++;
                if (next > i) { b.Append(Swap(html[i..next], text)); i = next; continue; }
                tag = true;
                var to = i + 1;
                while (to < html.Length && (char.IsAsciiLetterOrDigit(html[to]) || html[to] is '/' or '!' or '-')) to++;
                name = html[(i + 1)..to].ToLowerInvariant();
                b.Append(html, i, to - i);
                (i, attribute) = (to, null);
                continue;
            }
            var c = html[i];
            if (quote != '\0')
            {
                var end = html.IndexOf(quote, i);
                var value = end < 0 ? html[i..] : html[i..end];
                var q = quote.ToString();
                b.Append(attribute is not null && (Readable.Contains(attribute) || attribute.Equals("value", StringComparison.OrdinalIgnoreCase) && name == "button-value") ? Swap(value, t => text(t)?.Replace(q, q == "\"" ? "&quot;" : "&#39;", StringComparison.Ordinal)) : value);
                if (end < 0) break;
                b.Append(quote);
                (i, quote, attribute) = (end + 1, '\0', null);
                continue;
            }
            b.Append(c);
            i++;
            if (c == '>')
            {
                tag = false;
                if (name is "script" or "style") raw = name;
                (name, attribute) = (null, null);
            }
            else if (c is '"' or '\'') quote = c;
            else if (char.IsAsciiLetter(c) || c is '-' or '_' or ':')
            {
                var to = i;
                while (to < html.Length && (char.IsAsciiLetterOrDigit(html[to]) || html[to] is '-' or '_' or ':')) to++;
                b.Append(html, i, to - i);
                attribute = html[(i - 1)..to];
                i = to;
            }
        }
        return (b.ToString(), new(tag, quote, raw, name, attribute, open));
    }

    /// <summary>Tauscht einen Text aus und lässt Leerraum und Satzzeichen am Rand stehen.</summary>
    public static string Swap(string piece, Func<string, string?> text)
    {
        var (from, to) = Core(piece);
        if (from >= to) return piece;
        var core = Clean(piece[from..to]);
        return text(core) is { } other ? piece[..from] + other + piece[to..] : piece;
    }

    /// <summary>Der Teil, der übersetzt wird: ohne Leerraum und Trennzeichen am Rand.</summary>
    public static (int From, int To) Core(string piece)
    {
        var (from, to) = (0, piece.Length);
        while (from < to && (char.IsWhiteSpace(piece[from]) || piece[from] is '·' or ':' or ',' or ';' or '|' or '/' or '–' or ')' or '.')) from++;
        while (to > from && (char.IsWhiteSpace(piece[to - 1]) || piece[to - 1] is '·' or ':' or ',' or ';' or '|' or '/' or '–' or '(')) to--;
        var any = false;
        for (var i = from; i < to && !any; i++) any = char.IsLetter(piece[i]);
        return any ? (from, to) : (0, 0);
    }

    /// <summary>Zeilenumbrüche und Einrückungen im Quelltext gehören nicht zum Text.</summary>
    public static string Clean(string text)
    {
        if (!text.AsSpan().ContainsAny('\n', '\r', '\t') && !text.Contains("  ", StringComparison.Ordinal)) return text;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
