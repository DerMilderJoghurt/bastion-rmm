using System.Text.RegularExpressions;
using Bastion.Server.Api;
using Bastion.Server.Languages;
using Bastion.Server.Search;
using Bastion.Server.Users;

namespace Bastion.Tests;

/// <summary>Gliederung der Einstellungen (ab 0.97.0): Menü, Übersicht, Suche und alte Links.</summary>
public class SettingsMenuTests
{
    private static readonly string Server = Path.Combine(Root(), "src", "Bastion.Server");
    private static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!File.Exists(Path.Combine(d.FullName, "CHANGELOG.md"))) d = d.Parent!; return d.FullName; }

    private static readonly Language English = new LanguageStore().Find("en")!;
    private static readonly IReadOnlyList<SettingEntry> Entries = WideSearchTests.Index.All;
    private static readonly EffectiveAccess Full = Access(Permissions.FullAccess);
    private static EffectiveAccess Access(params string[] rights) => new(rights.Select(r => (r, (Guid?)null)));

    /// <summary>Alle Seiten unter /settings mit ihrem Recht.</summary>
    private static IEnumerable<(string Path, string Right)> Pages() => Directory.EnumerateFiles(Path.Combine(Server, "Pages", "Settings"), "*.cshtml")
        .Select(f => (Path: Regex.Match(File.ReadAllText(f), "^\uFEFF?@page \"(/settings/[^\"]+)\"").Groups[1].Value, File: f)).Where(p => p.Path.Length > 0)
        .Select(p => (p.Path, Regex.Match(File.ReadAllText(p.File + ".cs"), @"\[RequirePermission\(Permissions\.(\w+)").Groups[1].Value));

    [Fact]
    public void Every_settings_page_is_in_the_menu_with_its_own_permission()
    {
        var pages = Pages().ToList();
        Assert.True(pages.Count > 25);
        foreach (var (path, right) in pages)
        {
            var bare = Regex.Replace(path, @"/\{.*", "");
            Assert.True(SettingsMenu.Find(bare) is not null, path);
            var way = SettingsMenu.Find(bare)!.Value.Page.Ways.Where(w => bare.StartsWith(w.Path, StringComparison.Ordinal)).MaxBy(w => w.Path.Length)!;
            Assert.Equal(typeof(Permissions).GetField(right)!.GetValue(null), way.Permission);
        }
        // Umgekehrt führt kein Eintrag ins Leere, und keiner steht doppelt da.
        var ways = SettingsMenu.Groups.SelectMany(g => g.Pages).SelectMany(p => p.Ways).Select(w => w.Path).ToList();
        Assert.Equal(ways.Count, ways.Distinct().Count());
        Assert.Empty(ways.Except(pages.Select(p => p.Path)));
        Assert.Equal(7, SettingsMenu.Groups.Count);
        Assert.Equal(26, SettingsMenu.Groups.Sum(g => g.Pages.Length));
    }

    /// <summary>Jede Seite der Einstellungen hat denselben Aufbau (ab 0.97.2): Kopf mit einem Satz und Knöpfen, darunter Abschnitte, gespeichert wird unten in der Leiste.</summary>
    [Fact]
    public void Every_settings_page_has_the_same_structure()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Server, "Pages", "Settings"), "*.cshtml"))
        {
            var (name, text) = (Path.GetFileName(file), File.ReadAllText(file));
            // „Reiter@if (…)“: Ohne Abstand hält Razor das für eine E-Mail-Adresse und zeigt den Code an. Direkt hinter „@x.Name“ ist es erlaubt.
            Assert.False(Regex.IsMatch(text, @"(?<![@\w.])\w+@(?:if|foreach|for|switch) ?\("), $"{name}: Vor @if fehlt ein Leerzeichen.");
            Assert.False(text.Contains("onchange=\"this.form", StringComparison.Ordinal), $"{name}: Schalter speichern über die Leiste.");
            Assert.False(text.Contains("card block", StringComparison.Ordinal) || text.Contains("tokens-card", StringComparison.Ordinal), $"{name}: alter Aufbau.");
            // Reiter und Bereiche gehören zusammen.
            if (!text.Contains("data-set-tabs", StringComparison.Ordinal)) continue;
            var tabs = Regex.Matches(text, "data-tab=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet();
            var panels = Regex.Matches(text, "data-panel=\"([\\w ]+)\"").SelectMany(m => m.Groups[1].Value.Split(' ')).ToHashSet();
            Assert.True(panels.IsSubsetOf(tabs), $"{name}: Bereich ohne Reiter {string.Join(", ", panels.Except(tabs))}");
        }
        foreach (var (path, _) in Pages())
        {
            if (path is "/settings/maintenance/log") continue;
            var text = File.ReadAllText(Directory.EnumerateFiles(Path.Combine(Server, "Pages", "Settings"), "*.cshtml").First(f => Regex.IsMatch(File.ReadAllText(f), $"^\uFEFF?@page \"{Regex.Escape(path)}\"")));
            Assert.True(text.Contains("page-head set-head", StringComparison.Ordinal), $"{path}: gemeinsamer Kopf fehlt.");
        }
    }

    [Fact]
    public void Everybody_sees_only_what_they_may_open()
    {
        Assert.Equal(26, SettingsMenu.For(Full).Sum(g => g.Pages.Length));
        Assert.False(SettingsMenu.Any(EffectiveAccess.None));
        Assert.Empty(SettingsMenu.For(EffectiveAccess.None));

        var roles = Assert.Single(SettingsMenu.For(Access(Permissions.UsersView)));
        Assert.Equal(["Rollen & Rechte"], roles.Pages.Select(p => p.Title));

        // Reiter mit eigenem Recht: Das Menü führt auf den, den man sehen darf.
        var tags = Access(Permissions.TagsManage);
        Assert.Equal("/settings/tags", Assert.Single(Assert.Single(SettingsMenu.For(tags)).Pages).Href(tags));
        Assert.Equal("/settings/fields", SettingsMenu.Find("/settings/tags")!.Value.Page.Href(Full));
        var checks = Access(Permissions.ChecksView);
        Assert.Contains("/settings/checks", SettingsMenu.For(checks).SelectMany(g => g.Pages).Select(p => p.Href(checks)));
    }

    [Theory]
    [InlineData("/settings", null)]
    [InlineData("/settings/language", "Allgemein › Sprache & Zeit")]
    [InlineData("/settings/roles/5b2c0000-0000-0000-0000-000000000000", "Sicherheit & Zugang › Rollen & Rechte")]
    [InlineData("/settings/maintenance/log", "System › Wartung")]
    [InlineData("/settings/agent-tools", "Geräte & Agent › Agent-Version")]
    [InlineData("/settings/monitoring?tab=services", "Überwachung › Ausfälle & Status")]
    [InlineData("/Settings/Data/", "System › Daten & Aufbewahrung")]
    [InlineData("/settings/datax", null)]
    public void Paths_know_their_place(string path, string? place) => Assert.Equal(place ?? "-", SettingsMenu.Place(path, "-"));

    [Theory]
    [InlineData("kennwort", "Admin-Kennwörter verwalten")] // bis 0.96.1 nicht gefunden
    [InlineData("kennwoerter", "Admin-Kennwörter verwalten")]
    [InlineData("gerate offline", null)]
    [InlineData("geraete scannen", "Geräte auf Schwachstellen scannen")]
    [InlineData("grosse", "Speicherplatz")]
    [InlineData("LÄNDER", "Aus welchen Ländern man Zugriff hat")]
    public void Umlauts_do_not_matter(string text, string? title)
    {
        if (title is null) Assert.DoesNotContain(Entries, e => e.Matches("gerate quatsch"));
        else Assert.Contains(Entries, e => e.Title == title && e.Matches(text));
    }

    [Fact]
    public void The_search_in_the_settings_is_ordered_by_page()
    {
        var hits = SearchEndpoint.FindSettings("kennwort", Full, Quiet());
        Assert.Contains(hits, p => p.Place == "Geräte & Agent › Admin-Kennwörter" && p.Hits.Any(h => h.Title == "Admin-Kennwörter verwalten"));
        Assert.Contains(hits, p => p.Place == "Sicherheit & Zugang › Anmeldung");
        Assert.Equal(hits.Count, hits.Select(h => h.Place).Distinct().Count());
        // Eine Seite ohne einzelne Schalter und ein früherer Name.
        Assert.Contains(SearchEndpoint.FindSettings("berechtigungen", Full, Quiet()), p => p.Place == "Sicherheit & Zugang › Rollen & Rechte" && p.Hits.Single().Href == "/settings/roles");
        Assert.Contains(SearchEndpoint.FindSettings("zuweisungen", Full, Quiet()), p => p.Place == "Überwachung › Globale Ausnahmen");
        Assert.Empty(SearchEndpoint.FindSettings("", Full, Quiet()));
        Assert.Empty(SearchEndpoint.FindSettings("kennwort", Access(Permissions.UsersView), Quiet()));
        Assert.All(SearchEndpoint.FindSettings("e", Access(Permissions.AgentsRelease), Quiet()).SelectMany(p => p.Hits), h => Assert.Equal(Permissions.AgentsRelease, SettingsMenu.Find(h.Href)!.Value.Page.Ways[0].Permission));
    }

    [Fact]
    public void The_search_speaks_english()
    {
        var before = Texts.Current;
        try
        {
            Texts.Current = new(English, DateStyle.For(null, English));
            Assert.Equal(("ON", "OFF"), (Texts.Say("AN"), Texts.Say("AUS"))); // bis 0.96.1 blieb beides deutsch
            Assert.Contains(SearchEndpoint.FindSettings("time zone", Full, Quiet()), p => p.Place == "General › Language & time");
            Assert.Equal("Settings › Security & access › Sign-in", Texts.Say(Entries.First(e => e.Path == "/settings/signin").Sub));
            foreach (var g in SettingsMenu.Groups)
                foreach (var text in g.Pages.Select(p => p.Title).Append(g.Title).Append(g.Hint)) Assert.True(LanguageStore.Known.Contains(text) || text is "RustDesk" or "Chat" or "Branding" or "API & MCP" or "SNMP-MIBs", text);
        }
        finally { Texts.Current = before; }
    }

    /// <summary>Sprungmarken von früher landen auf einer Seite, auf der es das Feld gibt.</summary>
    [Fact]
    public void Old_bookmarks_lead_to_an_existing_field()
    {
        var script = File.ReadAllText(Path.Combine(Server, "wwwroot", "js", "settings.js"));
        string Source(string page) => File.ReadAllText(Path.Combine(Server, "Pages", "Settings", page + ".cshtml"));
        foreach (var name in new[] { "on", "hours", "every", "files", "parallel" }) { Assert.Contains($"name=\"{name}\"", Source("Vulnerabilities")); Assert.Contains($"'{name}'", script); Assert.DoesNotContain($"name=\"{name}\"", Source("DataSettings")); }
        foreach (var name in new[] { "minutes", "full", "on", "days" }) { Assert.Contains($"name=\"{name}\"", Source("Inventory")); Assert.Contains($"#find={name}", script); }
        Assert.Contains("Agent neu installiert</h2>", Source("Inventory"));
        Assert.Contains("name=\"timezone\"", Source("Language"));
        Assert.Contains("MapGet(\"/settings/general\"", File.ReadAllText(Path.Combine(Server, "Program.cs")));
        foreach (var file in Directory.EnumerateFiles(Server, "*.cs*", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.EndsWith("Program.cs", StringComparison.Ordinal)))
            Assert.DoesNotContain("/settings/general", File.ReadAllText(file).Replace("\"/settings/general", file.Contains("Operations", StringComparison.Ordinal) ? "" : "\"/settings/general", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", "0.94.0")]
    [InlineData("1 Gerät läuft noch mit 0.93.0.", "0.94.0", "0.93.0", "0.94.0", "")]
    [InlineData("2 Geräte laufen noch mit 0.93.0.", "0.94.0", "0.93.0", "0.93.0")]
    [InlineData("2 Geräte laufen noch mit älteren Versionen.", "0.94.0", "0.93.0", "0.9.0", "0.94.0")]
    public void The_hint_counts_older_agents(string expected, string waiting, params string[] installed) => Assert.Equal(expected, SettingsHints.Older(installed, waiting));

    /// <summary>Die Wege der API blieben, obwohl ihre Formulare jetzt auf mehreren Seiten stehen.</summary>
    [Fact]
    public void Api_paths_stay_the_same()
    {
        string Page(string id) => ((PageTarget)Operations.All.Single(o => o.Id == id).Target).Page;
        Assert.Equal(["/Settings/Inventory", "/Settings/Inventory", "/Settings/Inventory", "/Settings/Inventory", "/Settings/Language", "/Settings/Vulnerabilities"],
            new[] { "set_public_ip", "set_inventory_plan", "set_device_return", "set_queue_settings", "set_server_time_zone", "set_vulnerability_settings" }.Select(Page));
        string[] Blocks(string path) => [.. Operations.All.Where(o => o.Merges && (o.Path == path || o.Path.StartsWith(path + "/", StringComparison.Ordinal))).Select(o => o.Path[path.Length..].TrimStart('/')).Order(StringComparer.Ordinal)];
        Assert.Equal(["", "queue", "return"], Blocks("/settings/general"));
        Assert.Equal(["availability", "check-start", "dependencies", "inventory", "offline", "public-ip", "reboot", "services"], Blocks("/settings/monitoring"));
        Assert.Equal(["agent-logs", "retention", "server-logs", "vulnerabilities"], Blocks("/settings/data"));
    }

    /// <summary>Ohne Server gibt es keine Stände.</summary>
    private static IEnumerable<SettingEntry> Quiet() => Entries.Select(e => e with { Value = null });
}
