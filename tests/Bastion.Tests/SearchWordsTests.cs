using Bastion.Server.Search;

namespace Bastion.Tests;

/// <summary>Mehrere Wörter in der Suche (0.70.4).</summary>
public class SearchWordsTests
{
    private static SearchWord Word(string text, Guid? id = null, string why = "") => new(text, "%" + text + "%", id is { } g ? new Dictionary<Guid, string> { [g] = why } : [], SearchWords.KindsWith(text));

    [Fact]
    public void Words_are_split_once_each()
    {
        Assert.Equal(["muster", "dc01"], SearchWords.Split("  muster\tdc01 MUSTER "));
        Assert.Equal(SearchWords.Max, SearchWords.Split("a b c d e f g h i j").Length);
    }

    [Theory]
    [InlineData("24.12.2026", "2026-12-24")]
    [InlineData("1.2.26", "2026-02-01")]
    [InlineData("12.2026", "2026-12")]
    [InlineData("10.0", null)]
    [InlineData("dc01", null)]
    public void German_dates_find_stored_dates(string word, string? expected) => Assert.Equal(expected, SearchWords.IsoDate(word));

    /// <summary>Suche in den Vorlagen (0.97.1), auf der Seite und über „list_templates“.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("router", true)]
    [InlineData("check-paket mikrotik", true)]
    [InlineData("anschluesse", true)]
    [InlineData("anschlusse internet", true)]
    [InlineData("router drucker", false)]
    [InlineData("zuweisung", false)]
    public void Templates_are_found_by_every_word(string text, bool found)
        => Assert.Equal(found, Bastion.Server.Pages.Templates.IndexModel.Finds(new("package", "mikrotik", "MikroTik-Router", "Zustand, Anschlüsse, Internet", true, false, false, null, "", 9), text));

    [Fact]
    public void Snippet_shows_the_place()
    {
        Assert.Equal("Steht im Keller", SearchWords.Snippet("Steht\nim  Keller", "keller"));
        var text = SearchWords.Snippet(new string('x', 200) + " Schrank 7 " + new string('y', 200), "schrank");
        Assert.Contains("Schrank 7", text);
        Assert.StartsWith("… ", text);
        Assert.EndsWith(" …", text);
        Assert.True(text.Length < 90);
    }

    [Fact]
    public void Categories_match_by_part_of_their_name()
    {
        Assert.Contains("printer", SearchWords.KindsWith("druck"));
        Assert.Empty(SearchWords.KindsWith("d"));
    }

    [Fact]
    public void Only_what_is_not_visible_is_explained()
    {
        var id = Guid.NewGuid();
        string[] Why(params SearchWord[] words) => [.. SearchEndpoint.Why(words, id, ["DC-01", "Muster GmbH"], ["Kasse"], "Schlüssel liegt im Büro", "Server", ("Benutzer", "MUSTER\\anna"))];
        Assert.Empty(Why(Word("muster"), Word("dc")));
        Assert.Equal(["Tag: Kasse", "Notiz: Schlüssel liegt im Büro"], Why(Word("kass"), Word("büro")));
        Assert.Equal(["Raum: 12"], Why(Word("12", id, "Raum: 12")));
        Assert.Equal(["Benutzer: MUSTER\\anna", "Server"], Why(Word("anna"), Word("serv")));
    }
}
