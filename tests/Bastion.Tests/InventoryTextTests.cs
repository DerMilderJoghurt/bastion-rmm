using System.Text.Json;
using Bastion.Server.Agents;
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
}
