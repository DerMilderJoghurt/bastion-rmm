using System.Text.Json;
using Bastion.Server.Community;

namespace Bastion.Tests;

/// <summary>Verlauf eines Wunsches, wie GitHub ihn liefert.</summary>
public class CommunityTalkTests
{
    private const string Issue = """{"number":7,"title":"[Fehler] Suche geht nicht","state":"STATE","created_at":"2026-12-01T10:00:00Z","user":{"login":"melder","id":1},"labels":[LABELS],"body":"<!-- bastion:wish {\"kind\":\"bug\"} -->\nSie findet nichts.\n\n---\nBastion 0.113.0, Windows 11"}""";

    private static CommunityTalk Read(string events, string labels = "", string state = "open")
        => CommunityTalk.Read(JsonDocument.Parse(Issue.Replace("LABELS", labels).Replace("STATE", state)).RootElement, JsonDocument.Parse($"[{events}]").RootElement.EnumerateArray(), "Betreiber");

    private static string Said(string text, string at, string who = "melder", int id = 1, string type = "User", string role = "NONE")
        => JsonSerializer.Serialize(new { @event = "commented", id = 5, body = text, created_at = at, author_association = role, user = new { login = who, id, type } });

    private static string Did(string what, string at, string? label = null, int by = 2)
        => JsonSerializer.Serialize(new { @event = what, created_at = at, label = label is null ? null : new { name = label }, actor = new { login = "betreiber", id = by } });

    [Fact]
    public void TextIsWithoutMarksAndFooter()
    {
        var t = Read("");
        Assert.Equal(("bug", "Suche geht nicht", "Sie findet nichts.", "open", "melder"), (t.Kind, t.Title, t.Text, t.State, t.Author));
        Assert.Empty(t.Lines);
    }

    [Fact]
    public void HiddenNotesAndRobotsStayOut()
    {
        var t = Read(string.Join(',', Said("@betreiber Neuer Fehler gemeldet.", "2026-12-01T10:01:00Z", "github-actions[bot]", 9, "Bot"), Said("<!-- bastion:log {} -->", "2026-12-01T10:02:00Z", "betreiber", 2),
            Said("Schauen wir uns an.", "2026-12-01T11:00:00Z", "betreiber", 2, role: "OWNER"), Said("Danke!", "2026-12-01T12:00:00Z")));
        Assert.Equal(["Schauen wir uns an.", "Danke!"], t.Lines.Select(l => l.Text));
        Assert.Equal([true, false], t.Lines.Select(l => l.Team));
        Assert.Equal(1, t.Unread(null, 1));
        Assert.Equal(0, t.Unread(DateTimeOffset.Parse("2026-12-01T11:00:00Z"), 1));
    }

    [Fact]
    public void EveryChangeOfStateIsALine()
    {
        var t = Read(string.Join(',', Did("labeled", "2026-12-01T10:01:00Z", "Fehler"), Did("labeled", "2026-12-02T10:00:00Z", "geplant"), Did("unlabeled", "2026-12-03T10:00:00Z", "geplant"),
            // Fertig: Etikett weg, Etikett dran, geschlossen. Das ist eine Änderung.
            Did("labeled", "2026-12-04T10:00:00Z", "geplant"), Did("unlabeled", "2026-12-05T10:00:00Z", "geplant"), Did("labeled", "2026-12-05T10:00:02Z", "fertig"), Did("closed", "2026-12-05T10:00:04Z")), """{"name":"fertig"},{"name":"Fehler"}""", "closed");
        Assert.Equal(["planned", "open", "planned", "done"], t.Lines.Select(l => l.State));
        Assert.Equal(("done", 0, 4), (t.State, t.Answers, t.Unread(null, 1)));
    }

    [Fact]
    public void BackAndForthAtOnceIsNoChange()
        => Assert.Empty(Read(string.Join(',', Did("labeled", "2026-12-02T10:00:00Z", "geplant"), Did("unlabeled", "2026-12-02T10:00:05Z", "geplant"))).Lines);

    [Fact]
    public void RefusedAndClosedAreShown()
    {
        Assert.Equal("refused", Read(Did("labeled", "2026-12-02T10:00:00Z", "abgelehnt"), """{"name":"abgelehnt"}""", "closed").State);
        Assert.Equal("closed", Read(Did("closed", "2026-12-02T10:00:00Z"), "", "closed").Lines.Single().State);
    }
}
