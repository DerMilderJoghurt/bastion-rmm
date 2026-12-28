using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Bastion.Tests;

/// <summary>Jeder Schalter lässt sich anklicken: Er steht in einer Beschriftung, und davor steht kein Knopf, der ihm die Klicks wegnimmt.</summary>
public sealed partial class SwitchTests
{
    [Fact]
    public void Every_switch_has_a_label()
    {
        var bad = Pages().SelectMany(p => Switch().Matches(p.Text).Where(m => !m.Value.Contains("disabled tabindex", StringComparison.Ordinal))
            .Where(m => p.Text.LastIndexOf("<label", m.Index, StringComparison.Ordinal) <= p.Text.LastIndexOf("</label>", m.Index, StringComparison.Ordinal)).Select(m => $"{p.Name}: {m.Value}"));
        Assert.Empty(bad);
    }

    [Fact]
    public void No_button_comes_before_the_field_of_a_label()
    {
        var bad = Pages().SelectMany(p => Label().Matches(p.Text).Where(m => First().Match(m.Value) is { Success: true, Value: "<button" }).Select(m => $"{p.Name}: {m.Value}"));
        Assert.Empty(bad);
        foreach (var script in new[] { "info.js", "set-page.js" })
            Assert.Contains("bastionLabelButton(", File.ReadAllText(Path.Combine(Server(), "wwwroot", "js", script)));
    }

    private static IEnumerable<(string Name, string Text)> Pages() =>
        Directory.EnumerateFiles(Path.Combine(Server(), "Pages"), "*.cshtml", SearchOption.AllDirectories).Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    private static string Server([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Bastion.Server"));

    [GeneratedRegex("<span class=\"asg-switch\"><input[^>]*>")]
    private static partial Regex Switch();

    [GeneratedRegex("<label\\b.*?</label>", RegexOptions.Singleline)]
    private static partial Regex Label();

    [GeneratedRegex("<button|<select|<textarea|<input(?![^>]*type=\"hidden\")")]
    private static partial Regex First();
}
