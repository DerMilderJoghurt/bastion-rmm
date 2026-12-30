using System.Text.RegularExpressions;
using Bastion.Server.Search;
using Bastion.Server.Vulnerabilities;

namespace Bastion.Tests;

/// <summary>Erweiterte Suche (0.70.0): einzelne Schalter, Rechte und angefangene CVE-Nummern.</summary>
public class WideSearchTests
{
    internal static readonly SettingsIndex Index = new(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, new(), new(), new(), null!, null!);

    [Fact]
    public void Every_setting_exists_on_its_page()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Server"))) root = Path.GetDirectoryName(root)!;
        var folder = Path.Combine(root, "src", "Bastion.Server", "Pages", "Settings");
        string Load(string file)
        {
            var text = File.ReadAllText(file);
            // Auch die Teilseiten, in denen die Regeln stehen
            foreach (Match m in Regex.Matches(text, @"<partial name=""(_\w+)""")) if (Path.Combine(folder, m.Groups[1].Value + ".cshtml") is var part && File.Exists(part)) text += File.ReadAllText(part);
            return text;
        }
        var pages = Directory.EnumerateFiles(folder, "*.cshtml").Concat(Directory.EnumerateFiles(Path.Combine(folder, "..", "Users"), "*.cshtml")).Select(Load).Select(t => (Path: Regex.Match(t, @"^@page ""([^""]+)""").Groups[1].Value, Text: t)).Where(p => p.Path.Length > 0).ToLookup(p => p.Path, p => p.Text);
        // „#…“ öffnet auf seiner Seite einen Dialog, dann muss ein Skript die Sprungmarke kennen.
        var scripts = string.Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "Bastion.Server", "wwwroot", "js"), "*.js").Select(File.ReadAllText));
        var missing = Index.All.Where(s => s.Control.StartsWith('#') ? !scripts.Contains($"'{s.Control}'", StringComparison.Ordinal) : pages[s.Path.Split('?')[0]].FirstOrDefault() is not { } page
            || !page.Contains($"name=\"{(s.Control.StartsWith("days[", StringComparison.Ordinal) ? "days[@a.Key]" : s.Control)}\"", StringComparison.Ordinal) && !Regex.IsMatch(page, $@"<h[123][^>]*>\s*{Regex.Escape(s.Control)}")).Select(s => $"{s.Path} {s.Control}").ToList();
        // Die Schalter der erlaubten Funktionen entstehen in _RemoteRule.cshtml aus einer Liste, „name="fn.@key"“.
        missing.RemoveAll(m => m.StartsWith("/settings/remote fn.", StringComparison.Ordinal) && Bastion.Server.Remote.RemoteFunctions.IsKnown(m["/settings/remote fn.".Length..]) && pages["/settings/remote"].First().Contains("name=\"fn.@key\"", StringComparison.Ordinal));
        missing.RemoveAll(m => m.Split(' ') is ["/settings/remote", var name] && pages["/settings/remote"].First().Contains($"await Extra(\"{name}\"", StringComparison.Ordinal));
        Assert.True(missing.Count == 0, string.Join(", ", missing));
        Assert.True(Index.All.Count > 50);
        Assert.Equal(Index.All.Count, Index.All.Select(s => s.Title).Distinct().Count());
    }

    [Theory]
    [InlineData("updates installieren", "Benutzer dürfen System-Updates installieren")]
    [InlineData("passwort", "Admin-Kennwörter regelmäßig wechseln")]
    [InlineData("scans gleich", "Gleichzeitige Scans")]
    [InlineData("chat firma", "Name deiner Firma im Chat")]
    [InlineData("activity", "Activity Feed aufbewahren")]
    [InlineData("geoblocking", "Aus welchen Ländern man Zugriff hat")]
    [InlineData("kontosperre anzahl", "Konto sperren nach Fehlversuchen")]
    public void Settings_are_found_by_words_in_any_order(string text, string title) => Assert.Contains(Index.All, s => s.Title == title && s.Matches(text));

    [Fact]
    public void Nothing_matches_when_one_word_is_missing()
    {
        Assert.DoesNotContain(Index.All, s => s.Matches("updates quatsch"));
        Assert.DoesNotContain(Index.All, s => s.Matches("  "));
        Assert.Equal("/settings/data#find=days%5Bchat%5D", Index.All.Single(s => s.Title == "Chats aufbewahren").Href);
    }

    [Theory]
    [InlineData("CVE-2025-8088", "CVE-2025-8088", true)]
    [InlineData("2025-8088", "CVE-2025-8088", true)]
    [InlineData("cve-2025-80", "CVE-2025-8088", true)]
    [InlineData("cve-2025-80", "CVE-2025-80123", true)]
    [InlineData("cve-2025-80", "CVE-2025-0080", false)]
    [InlineData("cve-2025-00", "CVE-2025-0080", true)]
    [InlineData("cve-2025-00", "CVE-2025-10080", false)]
    [InlineData("CVE-2025-", "CVE-2025-1234567", true)]
    [InlineData("CVE-2025-8088", "CVE-2024-8088", false)]
    public void Started_cve_numbers(string text, string cve, bool expected)
    {
        var id = CveId.Parse(cve)!.Value;
        Assert.Equal(expected, CveId.Range(text)!.Any(r => id >= r.From && id < r.To));
    }

    [Theory]
    [InlineData("")]
    [InlineData("CVE")]
    [InlineData("2025-")]
    [InlineData("2025-12-24")]
    [InlineData("0305-5501")]
    [InlineData("cve-2025-12a")]
    public void Other_text_is_no_cve(string text) => Assert.Null(CveId.Range(text));
}
