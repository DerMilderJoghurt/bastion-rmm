using Bastion.Server;
using Bastion.Server.About;
using Bastion.Server.Languages;
using Bastion.Server.Pages;

namespace Bastion.Tests;

/// <summary>Die Liste auf der Seite „Über …“: Kommt ein Paket dazu, muss sein Name mit Lizenz hinein, die Version folgt von selbst.</summary>
public class ComponentsTests
{
    [Fact]
    public void Every_package_and_module_is_listed()
    {
        var listed = Components.Entries.SelectMany(e => e.From).ToHashSet();
        // Eigene Projekte und Werkzeuge, die nur beim Bau laufen, stecken nicht im Programm.
        var missing = Components.Versions.Keys.Where(k => !listed.Contains(k) && !k.StartsWith("docker:", StringComparison.Ordinal) && !k.Contains("Analyzers", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "Fehlt in About/Components.cs (und in THIRD-PARTY-NOTICES.md): " + string.Join(", ", missing));
        Assert.True(Components.Versions.Keys.Select(k => k.Split(':')[0]).Distinct().Count() == Components.Projects.Length + Components.Modules.Length + Components.Libraries.Length + 1, "Eine Datei liefert keine Versionen.");
    }

    [Fact]
    public void Every_listed_source_exists_and_has_a_version()
    {
        foreach (var from in Components.Entries.SelectMany(e => e.From).Where(f => !f.StartsWith("run:", StringComparison.Ordinal)))
            Assert.True(Components.Versions.TryGetValue(from, out var version) && version.Any(char.IsAsciiDigit), "Keine Version für " + from);
        var all = Components.All("18.1");
        Assert.Equal("18.1", all.Single(c => c.Name == "PostgreSQL").Version);
        Assert.All(all, c => Assert.False(c.Version.Contains("0.0.0", StringComparison.Ordinal) || c.Version.StartsWith('v'), $"{c.Name}: {c.Version}"));
        Assert.All(all, c => Assert.True(Uri.TryCreate(c.Url, UriKind.Absolute, out var u) && u.Scheme == "https" && c.License.Length > 0, c.Name));
        Assert.Equal(all.Count, all.Select(c => (c.Name, c.Area)).Distinct().Count());
        Assert.All(all, c => Assert.Contains(Components.Groups, g => g.Key == c.Group));
    }

    [Theory]
    [InlineData("v1.8.17", "1.8.17")]
    [InlineData("v0.0.0-20261024220952-b3bc704ef0ee", "Stand 24.10.2026")]
    [InlineData("8.1.3-1018", "8.1.3-1018")]
    [InlineData("", "")]
    public void Versions_are_readable(string raw, string shown) => Assert.Equal(shown, Components.Plain(raw));

    [Fact]
    public void Uses_and_areas_are_translated()
    {
        foreach (var text in Components.Entries.SelectMany(e => new[] { e.Area, e.Use }).Concat(Components.Groups.Select(g => g.Label)).Distinct())
            Assert.True(LanguageStore.Known.Contains(text) || text is "Server" or "Agent" or "Bastion Connect", "Fehlt in en.json: " + text);
    }

    /// <summary>Der Docker-Bau hat kein Git und kein Netz zu GitHub. Was die Liste liest, muss deshalb ausdrücklich in die Bau-Stufe kopiert werden.</summary>
    [Fact]
    public void The_docker_build_gets_every_file_the_list_reads()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Dockerfile"))) root = root.Parent;
        var server = File.ReadAllText(Path.Combine(root.FullName, "Dockerfile")).Split("RUN dotnet publish src/Bastion.Server")[0];
        foreach (var file in new[] { "src/Bastion.Agent/Bastion.Agent.csproj src/Bastion.Agent/", "src/Bastion.Agent.Go/go.mod", "src/Bastion.Connect/go.mod src/Bastion.Connect/", "COPY Dockerfile ./", "src/Bastion.Sensors.Hardware/", "src/Bastion.Server/ src/Bastion.Server/" }) Assert.Contains(file, server);
    }

    [Fact]
    public void The_build_day_is_known() => Assert.InRange(AppInfo.BuiltOn!.Value, new DateOnly(2026, 12, 27), DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)));

    [Theory]
    [InlineData(0, 0, 0, "Weniger als eine Minute")]
    [InlineData(0, 0, 1, "1 Minute")]
    [InlineData(0, 2, 0, "2 Stunden")]
    [InlineData(1, 15, 3, "1 Tag, 15 Stunden")]
    [InlineData(12, 0, 9, "12 Tage")]
    public void Uptime_names_the_two_largest_units(int days, int hours, int minutes, string text) => Assert.Equal(text, AboutModel.Uptime(new TimeSpan(days, hours, minutes, 0)));
}
