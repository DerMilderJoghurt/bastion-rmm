using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bastion.Server.Api;

/// <summary>Ein Formular einer Seite mit seinen aktuellen Werten.</summary>
/// <param name="Handler">Handler, an den es geht, leer für den ohne Namen.</param>
/// <param name="Names">Alle Felder, auch solche ohne Wert, etwa ein ausgeschaltetes Kästchen.</param>
public sealed record PageForm(string Handler, IReadOnlyDictionary<string, List<string>> Values, IReadOnlySet<string> Names)
{
    /// <summary>Feste Felder, an denen man gleiche Formulare unterscheidet.</summary>
    public IReadOnlySet<string> Marks { get; init; } = new HashSet<string>();

    private static bool IsMap(ApiParameter p) => typeof(System.Collections.IDictionary).IsAssignableFrom(p.Type);
    /// <summary>„days[audit]“ und „days[chat]“ gehören zusammen zur Angabe „days“.</summary>
    private IEnumerable<string> Parts(ApiParameter p) => Names.Where(n => n.StartsWith(p.Handler + "[", StringComparison.OrdinalIgnoreCase) && n.EndsWith(']'));
    public bool Has(ApiParameter p) => IsMap(p) ? Parts(p).Any() : Names.Contains(p.Handler);
    /// <returns>null bei Kennwörtern und leeren Zahlen.</returns>
    public JsonNode? Value(ApiParameter p)
    {
        if (!IsMap(p)) return Values.ContainsKey(p.Handler) || p.Type == typeof(bool) ? ApiParameters.Typed(p.Type, Values.GetValueOrDefault(p.Handler)) : null;
        var item = p.Type.GetGenericArguments() is [_, var type] ? type : typeof(string);
        return new JsonObject([.. Parts(p).Select(n => KeyValuePair.Create(n[(p.Handler.Length + 1)..^1], ApiParameters.Typed(item, Values.GetValueOrDefault(n))))]);
    }
}

/// <summary>
/// Liest die Werte aus den Formularen einer Seite, die Bastion selbst gezeichnet hat. Die Seite ist die einzige Stelle, die zu jedem Feld den gespeicherten Wert kennt: So heißt in der
/// API alles wie im Formular, und eine Änderung an einer Einstellung lässt die übrigen stehen, ohne dass jede Seite ihre Werte ein zweites Mal beschreibt.
/// </summary>
public static partial class FormReader
{
    [GeneratedRegex("""<!--.*?-->|<(?<close>/)?(?<tag>form|input|select|option|textarea|button|template|script|dialog)\b(?<attrs>(?:[^>"']|"[^"]*"|'[^']*')*)>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Tags();
    [GeneratedRegex("""(?<name>[\w:-]+)(?:\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)'|(?<v>[^\s"'>]+)))?""", RegexOptions.Singleline)]
    private static partial Regex Attributes();
    [GeneratedRegex(@"[?&]handler=(\w+)", RegexOptions.IgnoreCase)] private static partial Regex HandlerOf();

    private const string Token = "__RequestVerificationToken";

    private sealed class Form(string handler)
    {
        public string Handler { get; } = handler;
        public Dictionary<string, List<string>> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Marks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public void Add(string name, string? value)
        {
            if (name.Length == 0 || name == Token) return;
            Names.Add(name);
            if (value is null) return;
            if (!Values.TryGetValue(name, out var list)) Values[name] = list = [];
            list.Add(value);
        }
    }

    public static IReadOnlyList<PageForm> Read(string html)
    {
        var forms = new List<Form>();
        var byId = new Dictionary<string, Form>(StringComparer.Ordinal);
        // Ein Feld kann über form="…" zu einem Formular gehören, das erst später kommt.
        foreach (Match m in Tags().Matches(html))
            if (m.Groups["tag"].Value.Equals("form", StringComparison.OrdinalIgnoreCase) && !m.Groups["close"].Success && Attrs(m) is var a && a.TryGetValue("id", out var id))
                byId[id] = new(HandlerOf().Match(a.GetValueOrDefault("action", "")) is { Success: true } h ? h.Groups[1].Value : "");
        Form? current = null;
        (Form Form, string Name, string? Preset, List<string> Chosen, string? First, bool Multiple)? select = null;
        var skip = 0;
        var matches = Tags().Matches(html);
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (!m.Groups["tag"].Success) continue;
            var (tag, close) = (m.Groups["tag"].Value.ToLowerInvariant(), m.Groups["close"].Success);
            if (tag == "script")
            {
                // Der Inhalt eines Skripts ist kein HTML, auch wenn darin etwas so aussieht.
                if (!close) while (i + 1 < matches.Count && !(matches[i + 1].Groups["close"].Success && matches[i + 1].Groups["tag"].Value.Equals("script", StringComparison.OrdinalIgnoreCase))) i++;
                continue;
            }
            if (tag == "template") { skip += close ? -1 : 1; continue; }
            if (skip > 0) continue;
            var a = close ? [] : Attrs(m);
            if (tag == "form")
            {
                if (close) { current = null; continue; }
                if (a.GetValueOrDefault("method", "").Equals("post", StringComparison.OrdinalIgnoreCase) is false) { current = null; continue; }
                current = a.TryGetValue("id", out var id) && byId.TryGetValue(id, out var known) ? known : new(HandlerOf().Match(a.GetValueOrDefault("action", "")) is { Success: true } h ? h.Groups[1].Value : "");
                forms.Add(current);
                continue;
            }
            if (tag == "select" && close)
            {
                if (select is { } done)
                {
                    foreach (var value in done.Chosen.Count > 0 ? done.Chosen : done.Preset is not null ? [done.Preset] : done.First is not null && !done.Multiple ? [done.First] : []) done.Form.Add(done.Name, value);
                    done.Form.Add(done.Name, null);
                }
                select = null;
                continue;
            }
            if (close) continue;
            if (tag == "option")
            {
                if (select is not { } open || a.ContainsKey("disabled")) continue;
                var value = a.TryGetValue("value", out var given) ? given : WebUtility.HtmlDecode(TextAfter(html, m)).Trim();
                select = (open.Form, open.Name, open.Preset, a.ContainsKey("selected") ? [.. open.Chosen, value] : open.Chosen, open.First ?? value, open.Multiple);
                continue;
            }
            var form = a.TryGetValue("form", out var owner) ? byId.GetValueOrDefault(owner) : current;
            if (form is null || a.GetValueOrDefault("name", "") is not { Length: > 0 } name) continue;
            if (tag == "select") { select = (form, name, a.GetValueOrDefault("data-value"), [], null, a.ContainsKey("multiple")); continue; }
            if (tag == "textarea")
            {
                var end = html.IndexOf("</textarea", m.Index + m.Length, StringComparison.OrdinalIgnoreCase);
                var text = WebUtility.HtmlDecode(html[(m.Index + m.Length)..(end < 0 ? html.Length : end)]);
                // Der erste Zeilenumbruch gehört nach den Regeln von HTML nicht zum Text, auch nicht als „&#xA;“, wie Razor ihn schreibt.
                form.Add(name, text.StartsWith("\r\n", StringComparison.Ordinal) ? text[2..] : text.StartsWith('\n') ? text[1..] : text);
                while (i + 1 < matches.Count && matches[i + 1].Index < end) i++;
                continue;
            }
            if (tag != "input") continue;
            switch (a.GetValueOrDefault("type", "text").ToLowerInvariant())
            {
                case "checkbox" or "radio": form.Add(name, a.ContainsKey("checked") ? a.GetValueOrDefault("value", "true") : null); break;
                // Kennwörter zeigt die API nie, und leer heißt auf jeder Seite „nicht ändern“.
                case "password" or "file": form.Add(name, null); break;
                case "submit" or "button" or "image" or "reset": break;
                // Ein Schalter für später, etwa „Bild entfernen“. Erst ein Klick auf der Seite macht ihn wirksam.
                case "hidden" when a.ContainsKey("disabled"): form.Add(name, null); break;
                case "hidden": form.Marks.Add(name); goto default;
                default: form.Add(name, a.GetValueOrDefault("value", "")); break;
            }
        }
        return [.. forms.Select(f => new PageForm(f.Handler, f.Values, f.Names) { Marks = f.Marks })];
    }

    private static string TextAfter(string html, Match m)
    {
        var end = html.IndexOf('<', m.Index + m.Length);
        return html[(m.Index + m.Length)..(end < 0 ? html.Length : end)];
    }

    private static Dictionary<string, string> Attrs(Match m)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match a in Attributes().Matches(m.Groups["attrs"].Value)) found.TryAdd(a.Groups["name"].Value, WebUtility.HtmlDecode(a.Groups["v"].Value));
        return found;
    }
}
