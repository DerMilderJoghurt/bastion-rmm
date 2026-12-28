using System.Globalization;
using System.Text.RegularExpressions;

namespace Bastion.Server.Languages;

/// <summary>
/// Erkennt Texte mit eingesetzten Werten wieder: „Dienst Spooler beendet“ passt zu „Dienst {0} beendet“. So lassen sich auch Meldungen übersetzen, die ein Agent geschickt hat
/// oder die schon in der Datenbank stehen.
/// </summary>
internal sealed partial class TextPatterns
{
    private sealed record Pattern(Regex Match, string Target, int Letters, int Length);

    /// <summary>Muster nach ihrem längsten Wort, damit ein Text nur gegen wenige geprüft wird.</summary>
    private readonly Dictionary<string, List<Pattern>> _byWord = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, string> _entries;

    [GeneratedRegex(@"\{(\d+)\}")] private static partial Regex Slot();
    [GeneratedRegex(@"\p{L}{2,}")] private static partial Regex Word();
    /// <summary>Wörter, an denen man einen deutschen Satz erkennt.</summary>
    [GeneratedRegex(@"(?<![\p{L}\d])(?:der|die|das|den|dem|des|ein|eine|einen|einer|ist|sind|hat|wird|werden|nicht|für|mit|von|vom|auf|im|am|zum|zur|zu|bei|aus|nach|und|oder|noch|nur|es|ich|sich|kein|keine|alle|alles|diese|diesem|diesen|dieser|dieses|als|bis|wenn|über|unter|vor|seit|ohne|durch|kann|wurde|worden|du|dein|deine)(?![\p{L}\d])")] private static partial Regex Sentence();
    /// <summary>So kurze Muster wie „Nur {0}“ passen auch auf den Anfang fremder Sätze, etwa einer Notiz.</summary>
    private const int Short = 12;
    /// <summary>„{0} und {1}“ passt auf fast alles, auch auf Namen wie „Netzplan und Zugänge“. Hier muss mindestens ein Wert eine Zahl oder ein bekannter Text sein.</summary>
    private const int Tiny = 5;

    public TextPatterns(IReadOnlyDictionary<string, string> entries)
    {
        _entries = entries;
        foreach (var (key, target) in entries)
        {
            if (!Slot().IsMatch(key)) continue;
            var words = Word().Matches(Slot().Replace(key, " ")).Select(m => m.Value).ToList();
            if (words.Count == 0) continue;
            var pattern = new Pattern(new Regex("^" + Slot().Replace(Regex.Escape(key).Replace(@"\{", "{"), m => $"(?<v{m.Groups[1].Value}>.+?)") + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(50)), target, words.Sum(w => w.Length), key.Length);
            var anchor = words.MaxBy(w => w.Length)!;
            if (!_byWord.TryGetValue(anchor, out var list)) _byWord[anchor] = list = [];
            list.Add(pattern);
        }
        foreach (var list in _byWord.Values) list.Sort((a, b) => b.Letters != a.Letters ? b.Letters.CompareTo(a.Letters) : b.Length.CompareTo(a.Length));
    }

    /// <summary>Zeilen, Angaben und Sätze hintereinander, jede für sich übersetzt.</summary>
    [GeneratedRegex(@"(\n+| · |(?<=[.!?]) (?=[\p{Lu}„\d]))")] private static partial Regex Joints();

    /// <summary>Ein ganzer Text, ein Muster oder mehrere Texte hintereinander.</summary>
    public string? Find(string text, int depth = 0)
    {
        if (_entries.TryGetValue(text, out var own)) return own;
        // „Vorher → Nachher“ und „1 Großbuchstabe, 2 Zahlen“: Kennt die Sprachdatei jeden Teil, gehen sie vor. Sonst reicht ein Muster wie „{0} Zahlen“ über alles.
        if (All(text, " → ", depth) is { } change) return change;
        if (text.Length > 0 && char.IsAsciiDigit(text[0]) && All(text, ", ", depth) is { } list) return list;
        // Ein Wert, der über das Ende eines Satzes reicht, ist oft gar keiner: Zuerst jeden Satz für sich versuchen.
        var hit = Match(text, depth, out var across);
        if (hit is not null && !across || depth > 3 || _entries.Count == 0) return hit;
        var parts = Joints().Split(text);
        if (parts.Length > 1)
        {
            var changed = false;
            for (var i = 0; i < parts.Length; i += 2)
            {
                var said = HtmlTexts.Swap(parts[i], t => Find(t, depth + 1));
                // Ein Satz, den die Sprachdatei nicht kennt: Dann bleibt alles deutsch.
                if (said == parts[i] && parts[i].Contains(' ') && Sentence().IsMatch(said)) return hit;
                changed |= said != parts[i];
                parts[i] = said;
            }
            return changed ? string.Concat(parts) : hit;
        }
        if (hit is not null) return hit;
        // Eine Aufzählung nur, wenn jedes Wort darin bekannt ist.
        parts = text.Split(", ");
        if (parts.Length < 2) return null;
        for (var i = 0; i < parts.Length; i++) if (_entries.TryGetValue(parts[i], out var word)) parts[i] = word; else return null;
        return string.Join(", ", parts);
    }

    private string? All(string text, string joint, int depth)
    {
        if (depth > 2 || !text.Contains(joint, StringComparison.Ordinal)) return null;
        var (parts, changed) = (text.Split(joint), false);
        for (var i = 0; i < parts.Length; i++)
        {
            if (Find(parts[i], depth + 1) is { } said) (parts[i], changed) = (said, true);
            // Zahlen und Adressen sind in jeder Sprache gleich.
            else if (parts[i].Any(char.IsLetter) && !parts[i].StartsWith("http", StringComparison.Ordinal)) return null;
        }
        return changed ? string.Join(joint, parts) : null;
    }

    /// <param name="across">Ein eingesetzter Wert enthält selbst mehrere Sätze.</param>
    private string? Match(string text, int depth, out bool across)
    {
        across = false;
        if (text.Length > 4000 || _byWord.Count == 0) return null;
        Pattern? best = null;
        Match? hit = null;
        var wide = false;
        foreach (var word in Word().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal))
        {
            if (!_byWord.TryGetValue(word, out var list)) continue;
            foreach (var pattern in list)
            {
                if (best is not null && pattern.Letters <= best.Letters) break;
                try
                {
                    if (pattern.Match.Match(text) is not { Success: true } match) continue;
                    (best, hit) = (pattern, match);
                    break;
                }
                catch (RegexMatchTimeoutException) { }
            }
        }
        if (best is null || hit is null) return null;
        var (half, sure) = (false, best.Letters >= Tiny);
        // Eingesetzte Werte können selbst Texte sein, etwa der Grund hinter einem Doppelpunkt. In Anführungszeichen stehen Namen.
        var result = Slot().Replace(best.Target, m =>
        {
            var group = hit.Groups["v" + m.Groups[1].Value];
            if (!group.Success) return m.Value;
            var quoted = group.Index > 0 && text[group.Index - 1] is '„' or '"' or '\\' or '/';
            if (quoted || depth > 3) { sure |= quoted; return group.Value; }
            var said = HtmlTexts.Swap(group.Value, t => Find(t, depth + 1));
            sure |= said != group.Value || said.Any(char.IsAsciiDigit) || _entries.ContainsKey(said) || said.Contains('/') && !said.Contains(' '); // Zeitzone
            half |= best.Letters < Short && said == group.Value && group.Value.Contains(' ') && Sentence().IsMatch(group.Value);
            // „{0} an {1}“ darf nicht über zwei Angaben reichen, die einzeln besser passen.
            half |= best.Letters < Short && group.Value.Contains(" · ", StringComparison.Ordinal);
            wide |= Joints().IsMatch(group.Value);
            return said;
        });
        // Lieber ganz deutsch als halb übersetzt.
        across = wide;
        return half || !sure ? null : result;
    }
}
