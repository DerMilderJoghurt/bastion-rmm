using Bastion.Agent.Actions.Chocolatey;
using Bastion.Extensions;

namespace Bastion.Tests;

/// <summary>Vergleich installierter Programme mit den Paketquellen für Chocolatey und die Übernahme.</summary>
public sealed class ChocoCatalogTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"choco-{Guid.NewGuid():N}.json");
    private readonly List<string> _asked = [];
    private readonly Dictionary<string, string> _shop = new() { ["muster-editor"] = Info("muster-editor", "3.2.0", "Muster-Editor"), ["firefox"] = Info("firefox", "140.0.1", "Mozilla Firefox") };
    private DateTimeOffset _now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() => File.Delete(_file);

    private static string Info(string id, string version, string title)
        => $"Chocolatey v2.5.0\r\n{id} {version} [Approved] Downloads cached for licensed users\r\n Title: {title} | Published: 01.12.2026\r\n Package approved by a moderator.\r\n1 packages found.\r\n";

    private ChocoCatalog Catalog() => new(_file, package =>
    {
        _asked.Add(package);
        return Task.FromResult(_shop.TryGetValue(package, out var o) ? o : "Chocolatey v2.5.0\n0 packages found.\n");
    }, () => _now);

    private static SourceProgram App(string name, string? version, string? publisher = null, string id = "HKLM64|x", bool allUsers = true, bool elsewhere = false)
        => new(id, name, version, publisher, allUsers, elsewhere);

    private static SourcePackage Installed(string id) => new(id, id, "1.0", null, null);

    [Theory]
    [InlineData("Mozilla Firefox (x64 de)", "Mozilla", "mozillafirefox,mozilla-firefox,firefox")]
    [InlineData("Muster-Editor 2.1.0", "Muster GmbH", "mustereditor,muster-editor")]
    [InlineData("VLC media player", "VideoLAN", "vlc")]
    [InlineData("Notepad++ (64-bit x64)", "Notepad++ Team", "notepadplusplus")]
    [InlineData("Microsoft Edge", "Microsoft Corporation", "")]
    [InlineData("RustDesk", null, "")]
    public void Vorschlaege_aus_dem_Namen(string name, string? publisher, string expected)
        => Assert.Equal(expected, string.Join(',', ChocoCatalog.Candidates(App(name, "1.0", publisher))));

    [Fact]
    public void Antwort_von_choco_info()
    {
        Assert.Equal(("Muster-Editor", "3.2.0"), ChocoCatalog.ParseInfo(Info("muster-editor", "3.2.0", "Muster-Editor"), "muster-editor"));
        Assert.Equal(("X", "1.2.3"), ChocoCatalog.ParseInfo(Info("x", "1.2.3.20240131", "X"), "x"));
        Assert.Equal((null, null), ChocoCatalog.ParseInfo("0 packages found.", "x"));
        Assert.Equal((null, null), ChocoCatalog.ParseInfo(Info("x", "1.0", "[Deprecated] X"), "x"));
        Assert.Null(ChocoCatalog.ParseInfo("The remote server returned an error: (429) Too Many Requests.", "x"));
    }

    [Fact]
    public async Task Meldet_nur_sichere_Treffer_als_Update()
    {
        _shop["muster"] = Info("muster", "9.0", "Etwas ganz anderes");
        _shop["python"] = Info("python", "3.14.0", "Python");
        SourceProgram[] programs = [App("Muster-Editor 2.1.0", "2.1.0", id: "a"), App("Muster", "1.0", id: "b"), App("Python 3.12.1", "3.12.1", id: "c"), App("Nur für mich", "1.0", id: "d", allUsers: false)];
        var catalog = Catalog();
        Assert.Null(await catalog.RefreshAsync(programs, []));
        var found = catalog.Matches(programs, []);
        Assert.Equal(["a", "b", "c"], found.Select(m => m.Program));
        Assert.True(found[0] is { Sure: true, Newer: true, Package: "muster-editor", Latest: "3.2.0" });
        Assert.All(found.Skip(1), m => Assert.False(m.Sure || m.Newer));
    }

    [Fact]
    public async Task Winget_kommt_zuletzt_und_Chocolatey_Pakete_gelten_als_verwaltet()
    {
        SourceProgram[] programs = [App("Muster-Editor", "2.1.0", id: "a", elsewhere: true), App("Mozilla Firefox (x64 de)", "139.0", "Mozilla", "b")];
        SourcePackage[] apps = [Installed("firefox")];
        var catalog = Catalog();
        await catalog.RefreshAsync(programs, apps);
        var found = catalog.Matches(programs, apps);
        Assert.True(found[0] is { Program: "a", Managed: false, Package: "muster-editor" });
        Assert.True(found[1] is { Program: "b", Managed: true, Package: "firefox" });
        Assert.DoesNotContain("firefox", _asked);
        // Was Winget aktuell hält, ist nur eine Möglichkeit und wird zuletzt gefragt.
        _asked.Clear();
        File.Delete(_file);
        await Catalog().RefreshAsync([programs[0], App("Unbekannt", "1.0", id: "c")], []);
        Assert.Equal("unbekannt", _asked[0]);
    }

    [Fact]
    public async Task Zwei_Programme_zu_einem_Paket_sind_unsicher()
    {
        SourceProgram[] programs = [App("Mozilla Firefox (x64 de)", "139.0", "Mozilla", "a"), App("Mozilla Firefox (x86 en-US)", "138.0", "Mozilla", "b")];
        var catalog = Catalog();
        await catalog.RefreshAsync(programs, []);
        var found = catalog.Matches(programs, []);
        Assert.Equal(2, found.Count);
        Assert.All(found, m => Assert.False(m.Sure || m.Newer));
    }

    [Fact]
    public async Task Fragt_sparsam_und_merkt_sich_Antworten()
    {
        SourceProgram[] programs = [App("Muster-Editor", "2.1.0"), App("Unbekannt", "1.0", id: "y")];
        await Catalog().RefreshAsync(programs, []);
        Assert.Equal(["mustereditor", "muster-editor", "unbekannt"], _asked);
        _asked.Clear();
        await Catalog().RefreshAsync(programs, []); // neu gestarteter Agent, gleiche Datei
        Assert.Empty(_asked);
        _now += TimeSpan.FromHours(21);
        await Catalog().RefreshAsync(programs, []);
        Assert.Equal(["muster-editor"], _asked);
    }

    [Fact]
    public async Task Hoert_auf_wenn_das_Verzeichnis_nicht_antwortet()
    {
        foreach (var id in new[] { "mustereditor", "unbekannt" }) _shop[id] = "(429) Too Many Requests";
        Assert.NotNull(await Catalog().RefreshAsync([App("Muster-Editor", "2.1.0"), App("Unbekannt", "1.0", id: "y")], []));
        Assert.Single(_asked);
    }

    private async Task<(string? Error, string[]? Command)> Adopt(string version, Func<SourceProgram[], SourceProgram[]>? after = null, int code = 0)
    {
        SourceProgram[] programs = [App("Muster-Editor", version, id: "alt")];
        var catalog = Catalog();
        await catalog.RefreshAsync(programs, []);
        string[]? command = null;
        var error = await catalog.AdoptAsync("muster-editor", () => programs, [], args => { command = args; if (after is not null) programs = after(programs); return Task.FromResult(code); }, _ => { });
        return (error, command);
    }

    [Fact]
    public async Task Uebernahme_installiert_das_Paket_oder_traegt_es_nur_ein()
    {
        var (error, command) = await Adopt("2.1.0", _ => [App("Muster-Editor", "3.2.0", id: "alt")]);
        Assert.Null(error);
        Assert.Equal(["install", "muster-editor", "-y", "--no-progress"], command!);
        (error, command) = await Adopt("3.2.0");
        Assert.Null(error);
        Assert.Equal("-n", command![^1]);
        (error, _) = await Adopt("2.1.0", code: 3010);
        Assert.Null(error);
    }

    [Fact]
    public async Task Uebernahme_setzt_nicht_zurueck_und_erkennt_doppelte_Programme()
    {
        var (error, command) = await Adopt("4.0.0");
        Assert.Contains("zurücksetzen", error);
        Assert.Null(command);
        (error, _) = await Adopt("2.1.0", old => [.. old, App("Muster-Editor", "3.2.0", id: "neu")]);
        Assert.Contains("alte Fassung deinstallieren", error);
        (error, _) = await Adopt("2.1.0", code: 1603);
        Assert.Contains("1603", error);
    }

    [Fact]
    public async Task Eine_Quelle_mit_dem_Paket_hebt_ein_altes_Nein_auf()
    {
        SourceProgram[] programs = [App("Unbekannt", "1.0")];
        var catalog = Catalog();
        await catalog.RefreshAsync(programs, []);
        _shop["unbekannt"] = Info("unbekannt", "2.0", "Unbekannt");
        catalog.Exists(["Unbekannt"]);
        await catalog.RefreshAsync(programs, []);
        Assert.True(Assert.Single(catalog.Matches(programs, [])) is { Sure: true, Latest: "2.0" });
    }
}
