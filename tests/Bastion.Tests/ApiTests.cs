using System.Reflection;
using System.Text.RegularExpressions;
using Bastion.Server.Api;
using Bastion.Server.Languages;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Razor.Hosting;
using Xunit;

namespace Bastion.Tests;

/// <summary>Die API (ab 0.93.0): Sie kennt jede Funktion der Oberfläche, oder es steht dabei, warum nicht.</summary>
public sealed class ApiTests
{
    private static readonly Assembly Server = typeof(Operations).Assembly;
    private static readonly Language English = new LanguageStore().Find("en")!;

    /// <summary>Alle Handler aller Seiten als „/Devices/Details POST Rename“.</summary>
    private static IEnumerable<string> Handlers()
    {
        foreach (var item in Server.GetCustomAttributes<RazorCompiledItemAttribute>().Where(i => i.Identifier.StartsWith("/Pages/", StringComparison.Ordinal) && !i.Identifier.Contains("/_")))
        {
            var model = item.Type.GetProperty("Model")?.PropertyType;
            if (model is null || !typeof(PageModel).IsAssignableFrom(model)) continue;
            var page = item.Identifier["/Pages".Length..^".cshtml".Length];
            foreach (var m in model.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                if (Regex.Match(m.Name, "^On(Get|Post)([A-Z].*?)?(Async)?$") is { Success: true } hit && !typeof(PageModel).GetMethods().Any(b => b.Name == m.Name))
                    yield return $"{page} {hit.Groups[1].Value.ToUpperInvariant()} {(hit.Groups[2].Value == "Async" ? "" : hit.Groups[2].Value)}".TrimEnd();
        }
    }

    /// <summary>Den ersten Zeilenumbruch in einem Textfeld lässt der Browser weg, auch als „&amp;#xA;“. Sonst hätte jede Änderung über die API eine Leerzeile vorne.</summary>
    [Theory]
    [InlineData("&#xA;Danke")]
    [InlineData("\nDanke")]
    [InlineData("Danke")]
    public void Ein_Textfeld_beginnt_ohne_Leerzeile(string content) =>
        Assert.Equal("Danke", Assert.Single(Assert.Single(Bastion.Server.Api.FormReader.Read($"<form method=\"post\"><textarea name=\"reply\">{content}</textarea></form>")).Values["reply"]));

    [Fact]
    public void Jeder_Handler_der_Oberflaeche_ist_in_der_API_oder_begruendet_ausgelassen()
    {
        var used = Operations.All.Select(o => o.Target).SelectMany(t => t switch { PageTarget p => [$"{p.Page} {p.Verb} {p.Handler}".TrimEnd()], FormsTarget f => new[] { $"{f.Page} GET" }, _ => [] }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = Handlers().Distinct().Where(h => !used.Contains(h) && !ApiLeftOut.Knows(h)).Order().ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    [Fact]
    public void Ausgelassen_ist_nur_was_es_gibt()
    {
        var all = Handlers().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gone = ApiLeftOut.Closed.SelectMany(c => c.Handlers).Concat(ApiLeftOut.Helpers).Where(p => !all.Any(h => p.EndsWith('*') ? h.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase) : h.Equals(p, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(gone.Count == 0, string.Join("\n", gone));
        Assert.All(ApiLeftOut.Closed, c => Assert.True(c.Reason.Length > 20));
    }

    /// <summary>Feste Texte im Code der API, etwa Fehler. Eingesetzte Werte heißen in der Sprachdatei {0}, {1} und so weiter.</summary>
    private static IEnumerable<string> Written()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "CHANGELOG.md"))) root = root.Parent!;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Bastion.Server", "Api"), "*.cs"))
            foreach (Match m in Regex.Matches(Regex.Replace(File.ReadAllText(file), @"(?m)^\s*//.*$|throw new .*$|\[GeneratedRegex.*$", ""), @"(\$?)""((?:[^""\\\r\n{]|\\.|\{(?:[^{}""]|""[^""]*"")*\})*)"""))
            {
                // Vorlagen fürs Server-Protokoll bleiben deutsch.
                if (m.Groups[1].Length == 0 && m.Groups[2].Value.Contains('{')) continue;
                var n = 0;
                var text = m.Groups[1].Length == 0 ? m.Groups[2].Value : Regex.Replace(m.Groups[2].Value, @"\{[^{}]*\}", _ => $"{{{n++}}}");
                // Einzelne kleine Wörter sind Stichwörter für die Suche.
                if (!Regex.IsMatch(text, "^[a-zäöüß]+$") && Regex.IsMatch(text, "[äöüß„]|\\b(der|die|das|und|nicht|kein|keine|fehlt|mit|ist)\\b", RegexOptions.IgnoreCase)) yield return text;
            }
    }

    /// <summary>Alles, was die Beschreibung der API sagt. In Swagger liest das auch, wer Bastion auf Englisch nutzt.</summary>
    [Fact]
    public void Jeder_Text_der_API_hat_eine_englische_Fassung()
    {
        var texts = Operations.All.SelectMany(o => new[] { o.Tag, o.Summary, o.Note }.Concat(o.Described.Values)).Concat(ApiWords.About.Values)
            .Concat(ApiLeftOut.Closed.SelectMany(c => new[] { c.Title, c.Reason })).Concat(Written()).OfType<string>().Distinct();
        // Zusammengesetzte Texte übersetzt Language.Say Teil für Teil.
        var missing = texts.SelectMany(t => LanguageStore.Known.Contains(t) ? [] : t.Split(Language.Joint)).Distinct().Where(t => !LanguageStore.Known.Contains(t) && English.Say(t) == t).Order().ToList();
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    [Fact]
    public void Namen_und_Wege_sind_eindeutig()
    {
        Assert.Empty(Operations.All.GroupBy(o => o.Id).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Empty(Operations.All.GroupBy(o => o.Method + " " + Regex.Replace(o.Path, @"\{\w+\}", "{}")).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.All(Operations.All, o => Assert.Matches("^[a-z][a-z0-9_]{2,63}$", o.Id));
        Assert.All(Operations.All, o => Assert.True(o.Reads || o.Method is "POST" or "PUT" or "DELETE"));
    }

    /// <summary>Eine Pflichtangabe muss der Handler auch unter diesem Namen lesen, bei Paketen auch jede beschriebene. Bis zur 0.100.0 kamen die Pakete einer Konfiguration über die API nie an.</summary>
    [Fact]
    public void Jede_verlangte_Angabe_kennt_der_Handler()
    {
        static string NameOf(ParameterInfo p) => p.GetCustomAttribute<Microsoft.AspNetCore.Mvc.FromFormAttribute>()?.Name ?? p.GetCustomAttribute<Microsoft.AspNetCore.Mvc.FromQueryAttribute>()?.Name ?? p.Name!;
        static IEnumerable<string> Inner(Type type, int depth) => depth == 0 || type.Namespace?.StartsWith("Bastion", StringComparison.Ordinal) != true ? [] : type.GetProperties().SelectMany(p => Inner(p.PropertyType, depth - 1).Prepend(p.Name));
        List<string> odd = [];
        foreach (var op in Operations.All)
        {
            if (op.Target is not PageTarget t || Server.GetCustomAttributes<RazorCompiledItemAttribute>().First(i => i.Identifier == $"/Pages{t.Page}.cshtml").Type.GetProperty("Model")?.PropertyType is not { } model) continue;
            var method = model.GetMethods().First(m => Regex.IsMatch(m.Name, $"^On{t.Verb}{t.Handler}(Async)?$", RegexOptions.IgnoreCase));
            var known = method.GetParameters().SelectMany(p => Inner(p.ParameterType, 3).Prepend(NameOf(p)))
                .Concat(model.GetProperties().Where(p => p.GetCustomAttribute<Microsoft.AspNetCore.Mvc.BindPropertyAttribute>() is not null).SelectMany(p => Inner(p.PropertyType, 3).Prepend(p.Name)))
                .Concat(op.Fields.Select(f => f.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            odd.AddRange((op.Path.Contains("package", StringComparison.Ordinal) ? op.Described.Keys.Concat(op.Choices.Keys).Concat(op.Needed) : op.Needed).Distinct().Where(n => !known.Contains(op.HandlerName(n))).Select(n => $"{op.Id}: {n}"));
        }
        Assert.True(odd.Count == 0, string.Join("\n", odd));
    }

    [Theory]
    [InlineData("08:00", "18:00", "2026-12-28T08:00", true)]
    [InlineData("08:00", "18:00", "2026-12-28T18:00", false)]
    [InlineData("08:00", "18:00", "2026-12-27T12:00", false)]
    [InlineData("22:00", "06:00", "2026-12-28T23:00", true)]
    [InlineData("22:00", "06:00", "2026-12-29T05:59", true)]
    [InlineData("22:00", "06:00", "2026-12-28T05:59", false)]
    public void Zeitfenster_gelten_auch_ueber_Mitternacht(string from, string to, string at, bool open)
        => Assert.Equal(open, new ApiKeyWindow([1], from, to).Checked()!.Contains(DateTime.Parse(at, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Unsinnige_Zeitfenster_gelten_nicht()
    {
        Assert.Null(new ApiKeyWindow([], "08:00", "18:00").Checked());
        Assert.Null(new ApiKeyWindow([8], "08:00", "18:00").Checked());
        Assert.Null(new ApiKeyWindow([1], "08:00", "08:00").Checked());
        Assert.Null(new ApiKeyWindow([1], "8", "18:00").Checked());
    }

    [Fact]
    public void Der_Stand_eines_Keys_nennt_den_wichtigsten_Grund()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(ApiKeys.Active, ApiKeys.StateOf(new(), now));
        Assert.Equal(ApiKeys.Active, ApiKeys.StateOf(new() { ExpiresUtc = now.AddMinutes(1), PauseFromUtc = now.AddMinutes(1) }, now));
        Assert.Equal(ApiKeys.Paused, ApiKeys.StateOf(new() { PauseUntilUtc = now.AddMinutes(1) }, now));
        Assert.Equal(ApiKeys.Off, ApiKeys.StateOf(new() { Disabled = true, PauseUntilUtc = now.AddMinutes(1) }, now));
        Assert.Equal(ApiKeys.Expired, ApiKeys.StateOf(new() { Disabled = true, ExpiresUtc = now }, now));
        Assert.Equal(ApiKeys.Revoked, ApiKeys.StateOf(new() { RevokedUtc = now, ExpiresUtc = now }, now));
    }

    [Fact]
    public async Task Die_Beschreibung_kommt_eingerueckt_und_mit_lesbaren_Umlauten()
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { Response = { Body = new MemoryStream() } };
        await ApiEndpoints.WriteAsync(http, new(200, new System.Text.Json.Nodes.JsonObject { ["info"] = new System.Text.Json.Nodes.JsonObject { ["title"] = "Geräte" } }), ApiEndpoints.Pretty);
        Assert.Equal("{\n  \"info\": {\n    \"title\": \"Geräte\"\n  }\n}", System.Text.Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray()).ReplaceLineEndings("\n"));
    }
}
