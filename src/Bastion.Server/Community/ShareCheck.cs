using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Languages;
using Bastion.Server.Library;

namespace Bastion.Server.Community;

/// <summary>Fund der automatischen Prüfung.</summary>
/// <param name="Block">Ein Kennwort oder Schlüssel: So geht es nicht hinaus. Alles andere warnt nur.</param>
/// <param name="Part">Name des Teils.</param>
/// <param name="Place">Stelle darin.</param>
/// <param name="Line">Zeile, 0 = der Text hat nur eine.</param>
public sealed record ShareHint(bool Block, [property: AsIs] string Part, [property: AsIs] string Place, int Line, string Text, [property: AsIs] string Value = "");

/// <summary>Prüft einen Eintrag, bevor er hinausgeht oder herein darf (ab 0.111.0). Dieselben Muster laufen noch einmal im Repository der Community.</summary>
public static partial class ShareCheck
{
    private sealed record Pattern(string Text, [property: System.Text.Json.Serialization.JsonPropertyName("pattern")] string Expression, bool IgnoreCase = false);
    private sealed record File(List<Pattern> Block, List<Pattern> Warn);
    private static readonly IReadOnlyList<(Regex Pattern, string Text)> Secrets = Load();
    public const int Max = 200;

    private static List<(Regex, string)> Load()
    {
        using var stream = typeof(ShareCheck).Assembly.GetManifestResourceStream("Bastion.Server.Community.patterns.json")!;
        return [.. JsonSerializer.Deserialize<File>(stream, JsonSerializerOptions.Web)!.Block.Select(p => (new Regex(p.Expression, RegexOptions.CultureInvariant | (p.IgnoreCase ? RegexOptions.IgnoreCase : 0), TimeSpan.FromSeconds(2)), p.Text))];
    }

    [GeneratedRegex(@"(?:kennwort|passwor[dt]|passphrase|secret|token|api_?key|community)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SecretKey();

    /// <param name="names">Namen von Kunden, Standorten, Geräten und Benutzern hier. Leer beim Übernehmen.</param>
    public static List<ShareHint> Inspect(ShareEntry e, IReadOnlyCollection<string> names)
    {
        List<ShareHint> list = [];
        var known = Names(names);
        Look(e.Name, "Name", e.Name, e.Kind); Look(e.Name, "Beschreibung", e.Description, e.Kind); Look(e.Name, "Was ist neu", e.News, e.Kind);
        foreach (var tag in e.Tags) Look(e.Name, "Tags", tag, e.Kind);
        foreach (var (name, kind, content) in e.Parts.Select(p => (p.Name, p.Kind, p.Content)).Append((e.Name, e.Kind, e.Content)))
        {
            if (kind != e.Kind || name != e.Name) Look(name, "Name", name, kind);
            foreach (var (path, text) in ShareEntry.Texts(content)) Look(name, path, text, kind);
        }
        return [.. list.OrderByDescending(h => h.Block).Take(Max)];

        void Look(string part, string place, string text, string kind)
        {
            if (list.Count >= Max || text.Length < 3) return;
            var leaf = place.Split(" › ")[^1];
            // In Übersetzungen steht „Kennwort“ überall, dort zählen nur echte Schlüssel und Namen.
            var words = kind == ShareKinds.Language;
            if (!words && SecretKey().IsMatch(leaf) && text.Length > 2 && text is not ("true" or "false" or "null") && !text.Contains('{') && !text.StartsWith('$')) list.Add(new(true, part, place, 0, "sieht nach Kennwort oder Schlüssel aus"));
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length && list.Count < Max; i++)
            {
                var number = lines.Length > 1 ? i + 1 : 0;
                foreach (var (pattern, what) in words ? Secrets.Take(2) : Secrets)
                    if (Hit(pattern, lines[i])) { list.Add(new(true, part, place, number, what)); break; }
                if (!Fixed.Contains(leaf)) foreach (var name in Found(lines[i], known)) list.Add(new(false, part, place, number, "enthält einen Namen aus deinem Bastion", name));
            }
            if (words) return;
            foreach (var h in ScriptReview.Private(text, [])) if (!h.Text.Contains("Kennwort", StringComparison.Ordinal)) list.Add(new(false, part, place, lines.Length > 1 ? h.Line : 0, h.Text, h.More));
            if (text.Contains('\n') || leaf is "script" or "code" || kind is ShareKinds.Command or ShareKinds.Job or ShareKinds.MikroTik) foreach (var h in ScriptReview.Hints(text)) list.Add(new(false, part, place, lines.Length > 1 ? h.Line : 0, h.Text, h.More));
        }
    }

    private static bool Hit(Regex pattern, string line)
    {
        try { return pattern.IsMatch(line); }
        catch (RegexMatchTimeoutException) { return true; }
    }

    /// <summary>Hier stehen feste Wörter von Bastion, keine Eingaben.</summary>
    private static readonly HashSet<string> Fixed = ["id", "kind", "op", "operator", "field", "type"];
    /// <summary>So heißt es fast überall, das verrät nichts.</summary>
    private static readonly HashSet<string> Common = new(["admin", "administrator", "root", "user", "benutzer", "test", "hauptsitz", "server", "bastion"], StringComparer.OrdinalIgnoreCase);

    private static List<string> Names(IEnumerable<string> names) => [.. names.Select(n => n.Trim()).Where(n => n.Length >= 4 && !Common.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase)];
    private static IEnumerable<string> Found(string text, List<string> known) => known.Where(n => text.IndexOf(n, StringComparison.OrdinalIgnoreCase) is >= 0 and var at && (at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (at + n.Length == text.Length || !char.IsLetterOrDigit(text[at + n.Length])));

    /// <summary>Für einen Wunsch oder Fehler: Was darin steht, sieht jeder.</summary>
    public static List<ShareHint> Text(string text, IReadOnlyCollection<string> names)
    {
        var known = Names(names);
        List<ShareHint> list = [];
        foreach (var (line, i) in text.Split('\n').Select((l, i) => (l, i)))
        {
            foreach (var (pattern, what) in Secrets) if (Hit(pattern, line)) { list.Add(new(true, "", "", i + 1, what)); break; }
            foreach (var name in Found(line, known)) list.Add(new(false, "", "", i + 1, "enthält einen Namen aus deinem Bastion", name));
        }
        list.AddRange(ScriptReview.Private(text, []).Where(h => !h.Text.Contains("Kennwort", StringComparison.Ordinal)).Select(h => new ShareHint(false, "", "", h.Line, h.Text, h.More)));
        return list;
    }
}
