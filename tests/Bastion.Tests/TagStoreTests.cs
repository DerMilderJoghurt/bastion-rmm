using Bastion.Server.Assignments;
using Bastion.Server.Customers;

namespace Bastion.Tests;

/// <summary>Tags mit Farbe, umbenennen und Verwendung in Bedingungen (ab 0.71.0).</summary>
public class TagStoreTests
{
    private static FilterNode Node(string field, string cmp, string value) => new() { Field = field, Cmp = cmp, Value = value };

    [Fact]
    public void Bedingungen_nennen_ihre_Tags()
    {
        Assert.Equal(["Kasse, vorn"], TagStore.TagsOf(Node("tags", "contains", " Kasse, vorn ")));
        Assert.Equal(["Kasse", "Lager"], TagStore.TagsOf(Node("customerTags", "in", "Kasse; Lager")));
        Assert.Empty(TagStore.TagsOf(Node("tags", "empty", "")));
        Assert.Empty(TagStore.TagsOf(Node("hostname", "contains", "Kasse")));
    }

    [Fact]
    public void Umbenennen_wirkt_in_Bedingungen_Ausnahmen_und_frueheren_Fassungen()
    {
        var node = Node("tags", "notin", "lager, Kasse");
        Assert.True(TagStore.Rename(node, "KASSE", "Theke"));
        Assert.Equal("lager, Theke", node.Value);
        Assert.False(TagStore.Rename(node, "Kasse", "x"));

        var state = new AssignmentState("A", 100, "all", true, true, null, null, [new(Guid.NewGuid(), null, new() { Op = "and", Items = [Node("tags", "contains", "kasse")] })],
            Exceptions: [new(Kind: "tag", Tag: "Kasse"), new(Guid.NewGuid())], Tags: ["Kasse", "B"], InheritedTags: ["kasse"]);
        var next = TagStore.Rename(state, "Kasse", "Theke")!;
        Assert.Equal(["Theke", "B"], next.Tags!);
        Assert.Equal(["Theke"], next.InheritedTags!);
        Assert.Equal("Theke", next.Exceptions![0].Tag);
        Assert.Equal("Theke", next.Rules![0].Filter!.Items![0].Value);
        Assert.Null(TagStore.Rename(next, "Kasse", "x"));
    }

    [Fact]
    public void Farben_brechen_nicht_aus_dem_Stylesheet_aus()
    {
        var css = TagStore.Css([("a\"]{}*{display:none}</style>", "#f05252"), ("Büro 1", "#123456")]);
        Assert.DoesNotContain("</style", css);
        Assert.DoesNotContain("{display", css);
        Assert.Contains("[data-tag-name=\"Büro\\20 1\" i]{--tag:#123456}", css);
        Assert.Equal("", TagStore.Css([]));
    }

    [Theory]
    [InlineData("#F05252", "#f05252")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("red", null)]
    [InlineData("#fff;}", null)]
    public void Nur_echte_Farben(string? input, string? expected) => Assert.Equal(expected, TagStore.CleanColor(input));

    [Fact]
    public void Drei_Stufen_beim_Vergeben()
    {
        Check(["B", "Neu"], [], TagStore.With(["B"], [], "Neu", "here"));
        Check(["B", "neu"], ["neu"], TagStore.With(["B", "Neu"], [], "neu", "both"));
        Check(["B"], ["neu"], TagStore.With(["B", "Neu"], [], "neu", "pass"));
        static void Check(string[] tags, string[] passing, (List<string> Tags, List<string> Passing) got)
        {
            Assert.Equal(tags, got.Tags);
            Assert.Equal(passing, got.Passing);
        }
    }

    [Fact]
    public void Namen()
    {
        Assert.Null(TagStore.NameError("Büro 1"));
        Assert.NotNull(TagStore.NameError(""));
        Assert.NotNull(TagStore.NameError("a,b"));
        Assert.NotNull(TagStore.NameError(new string('x', 41)));
    }
}
