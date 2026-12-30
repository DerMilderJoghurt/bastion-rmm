using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Bastion.Tests;

/// <summary>Jede Tabellenzeile hat ein Rechtsklickmenü (0.106.0): row-menu.js erkennt sie an der Klasse „devices“ und muss vor den Skripten der Seiten da sein.</summary>
public sealed partial class RowMenuTests
{
    /// <summary>Kleine Tabellen in Fenstern, die nur Werte nebeneinander stellen.</summary>
    private static readonly string[] Plain = ["rr-table", "connect-routes", "power-table", "ai-grid"];

    [Fact]
    public void The_menu_is_loaded_before_the_scripts_of_a_page()
    {
        var layout = File.ReadAllText(Path.Combine(Server(), "Pages", "Shared", "_Layout.cshtml"));
        int At(string part) => layout.IndexOf(part, StringComparison.Ordinal);
        Assert.InRange(At("js/row-menu.js"), At("js/menu.js") + 1, At("RenderSectionAsync(\"Head\"") - 1);
        Assert.True(At("js/row-menu.js") < At("@RenderBody()"));
        Assert.True(At("js/favorites.js") < At("js/row-menu.js"));
    }

    [Fact]
    public void Every_table_gets_the_menu()
    {
        Assert.Contains("'table.devices > tbody > tr,", File.ReadAllText(Script("row-menu.js")));
        var bad = Files("Pages", "*.cshtml").SelectMany(f => PageTable().Matches(f.Text).Select(m => (f.Name, Class: m.Groups[1].Value)))
            .Concat(Files(Path.Combine("wwwroot", "js"), "*.js").SelectMany(f => ScriptTable().Matches(f.Text).Select(m => (f.Name, Class: m.Groups[1].Value))))
            .Where(t => !t.Class.Split(' ').Any(c => c == "devices" || Plain.Contains(c))).Select(t => $"{t.Name}: <table class=\"{t.Class}\">").ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    /// <summary>Was ein Menü kopiert, darf kein Kennwort und kein Schlüssel sein. Diese Klassen tragen sie in den Listen.</summary>
    [Fact]
    public void Secrets_are_never_copied_with_a_row()
    {
        var script = File.ReadAllText(Script("row-menu.js"));
        foreach (var secret in new[] { ".bl-secret", ".inf-secret", ".api-key-secret", "[data-secret]" }) Assert.Contains(secret, script);
        Assert.Contains("c.querySelector(Secret)", script);
        Assert.Contains("c.matches(Secret)", script);
    }

    private static IEnumerable<(string Name, string Text)> Files(string folder, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Server(), folder), pattern, SearchOption.AllDirectories).Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    private static string Script(string name) => Path.Combine(Server(), "wwwroot", "js", name);

    private static string Server([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Bastion.Server"));

    [GeneratedRegex("<table(?= |>)(?:(?! class=)[^>])*(?: class=\"([^\"]*)\")?")]
    private static partial Regex PageTable();

    [GeneratedRegex(@"el\('table'(?:, [`']([^`']*)[`'])?")]
    private static partial Regex ScriptTable();
}
