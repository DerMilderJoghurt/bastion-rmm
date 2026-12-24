using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Nullzeichen aus der Registrierung ließen PostgreSQL das ganze Inventar ablehnen (behoben in 0.52.1).</summary>
public class InventoryTextTests
{
    private static readonly JsonSerializerOptions Protocol = CleanTextConverter.Web;

    [Fact]
    public void Null_characters_disappear_from_every_text()
    {
        var sent = JsonSerializer.Serialize(new Dictionary<string, string[]> { ["a\0"] = ["Beispiel Player\0", "\0\0", "Größe \\u0000", ""] });
        var read = JsonSerializer.Deserialize<Dictionary<string, string[]>>(sent, Protocol)!;
        Assert.Equal(["Beispiel Player", "", "Größe \\u0000", ""], read["a"]);
    }

    [Fact]
    public void Stored_list_from_a_live_query_is_clean()
    {
        var json = JsonSerializer.Serialize(new[] { new { id = "x", name = "Beispiel Player\0", version = "1.0\0", source = "reg", scope = "user" } });
        var stored = SnapshotStore.Normalize(AgentActions.Software, json)!;
        Assert.DoesNotContain("\\u0000", stored);
        Assert.Contains("Beispiel Player", stored);
    }

    /// <summary>Der Scan schickt seine Listen als fertiges JSON in einer Antwort. Dort ist das Zeichen noch eine Escape-Folge (behoben in 0.70.0).</summary>
    [Theory]
    [InlineData("[{\"name\":\"Beispiel Player\\u0000\"}]", "[{\"name\":\"Beispiel Player\"}]")]
    [InlineData("{\"path\":\"C:\\\\u0000\",\"x\":\"\\u0000a\\\\\\u0000\"}", "{\"path\":\"C:\\\\u0000\",\"x\":\"a\\\\\"}")]
    [InlineData("Text mit \\u0000 und sonst nichts", "Text mit \\u0000 und sonst nichts")]
    [InlineData(null, null)]
    public void Null_characters_disappear_from_json_answers(string? sent, string? expected) => Assert.Equal(expected, CleanText.Json(sent));

    [Fact]
    public void Scan_answer_with_null_characters_can_be_stored()
    {
        var scan = new VulnScanDto(false, 1, DateTimeOffset.UtcNow, [new SoftwareDto("HKLM|x", "Beispiel Player\0", "1.0\0", "Beispiel\0", null, "exe", "machine", null, null, null, false)], null, null);
        var read = JsonSerializer.Deserialize<VulnScanDto>(CleanText.Json(JsonSerializer.Serialize(scan, JsonSerializerOptions.Web))!, JsonSerializerOptions.Web)!;
        Assert.DoesNotContain("\\u0000", SoftwareStore.Serialize(read.Software!));
        Assert.Equal("Beispiel Player", read.Software![0].Name);
    }

    [Fact]
    public void Status_names_the_parts_that_were_not_saved()
    {
        var now = DateTimeOffset.UtcNow;
        var own = new AgentProblemDto("WARN", "UpdateManager", "Suche fehlgeschlagen", 2, now);
        var list = AgentProblems.WithFailed([own], ["Software", "Dienste"], now).ToList();
        Assert.Contains("Software, Dienste", list[0].Message);
        Assert.Equal("Inventarisierung", AgentProblems.Area(list[0].Source));
        Assert.Equal(own, list[1]);
        Assert.Equal([own], AgentProblems.WithFailed([own], [], now));
    }

    /// <summary>Der Agent sendet schon sauber, der Server räumt trotzdem auf: Ältere Agents tun es nicht.</summary>
    [Fact]
    public void Both_ends_of_the_connection_clean_texts_and_json_inside_texts()
    {
        var result = new AgentActionResult(true, "Fertig\0", "[{\"name\":\"Beispiel Player\\u0000\"}]");
        var sent = JsonSerializer.Serialize(result, CleanTextConverter.Web);
        Assert.Equal(new AgentActionResult(true, "Fertig", "[{\"name\":\"Beispiel Player\"}]"), JsonSerializer.Deserialize<AgentActionResult>(sent, JsonSerializerOptions.Web));
        var old = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        Assert.Equal(new AgentActionResult(true, "Fertig", "[{\"name\":\"Beispiel Player\"}]"), JsonSerializer.Deserialize<AgentActionResult>(old, CleanTextConverter.Web));
    }

    [Fact]
    public void Database_never_gets_a_null_character()
    {
        using var command = new Npgsql.NpgsqlCommand();
        command.Parameters.AddWithValue("PC\0");
        command.Parameters.AddWithValue("[{\"name\":\"Beispiel Player\\u0000\"}]");
        command.Parameters.AddWithValue(new[] { "a\0", "b" });
        command.Parameters.AddWithValue(5);
        CleanTextInterceptor.Clean(command);
        Assert.Equal<object?>(["PC", "[{\"name\":\"Beispiel Player\"}]", new[] { "a", "b" }, 5], command.Parameters.Select(p => p.Value));
    }

    /// <summary>Wer etwas Neues ausliest, soll nicht daran denken müssen: Texte aus Registrierung und WMI kommen nur über CleanReads.</summary>
    [Fact]
    public void Agent_reads_registry_and_wmi_only_through_clean_reads()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Agent"))) root = Path.GetDirectoryName(root)!;
        var raw = new System.Text.RegularExpressions.Regex("""(\.GetValue\([^()]*\)|\["[A-Za-z-]+"\]) (as|is) string\b(?!\[)|\["[A-Za-z-]+"\]\?\.ToString\(\)""");
        var found = Directory.EnumerateFiles(Path.Combine(root, "src", "Bastion.Agent"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && Path.GetFileName(f) != "CleanReads.cs" && File.ReadAllText(f) is var t && (t.Contains("Microsoft.Win32") || t.Contains("System.Management")))
            .SelectMany(f => File.ReadLines(f).Where(l => raw.IsMatch(l)).Select(l => Path.GetFileName(f) + ": " + l.Trim())).ToList();
        Assert.Empty(found);
    }

    /// <summary>
    /// Der Agent läuft ohne Sprachdaten: Jede Kultur außer der neutralen wirft dort eine Ausnahme, und CurrentCulture liest keine deutschen Daten.
    /// Hier in den Tests fällt das nicht auf, weil sie mit Sprachdaten laufen.
    /// </summary>
    [Fact]
    public void Agent_uses_no_cultures()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Agent"))) root = Path.GetDirectoryName(root)!;
        var bad = new System.Text.RegularExpressions.Regex(@"GetCultureInfo\(|new (System\.Globalization\.)?(CultureInfo|RegionInfo)\(|CultureInfo\.(CurrentCulture|CurrentUICulture|InstalledUICulture|CreateSpecificCulture)\b");
        var found = new[] { "Bastion.Agent", "Bastion.Shared" }.SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, "src", p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//") && bad.IsMatch(l)).Select(l => Path.GetFileName(f) + ": " + l.Trim())).ToList();
        Assert.Empty(found);
    }

    [Theory]
    [InlineData(2.0, "0.#", "2")]
    [InlineData(7.5, "0.#", "7,5")]
    [InlineData(12.04, "0.0", "12,0")]
    public void German_numbers_without_cultures(double value, string format, string text) => Assert.Equal(text, Bastion.Agent.Platform.GermanNumbers.Text(value, format));
}
