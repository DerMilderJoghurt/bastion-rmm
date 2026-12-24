using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Bastion.Server.Customers;
using Bastion.Server.Recent;

namespace Bastion.Tests;

public sealed class TableLayoutsTests
{
    [Fact]
    public void Merkt_sich_jede_Tabelle_fuer_sich()
    {
        var json = TableLayouts.Set(null, "tokens", new(["kunde", "status"], ["notiz"], new() { ["kunde"] = 180 }, Auto: false));
        json = TableLayouts.Set(json, "users", new(Hidden: ["2fa"]));
        var all = TableLayouts.Parse(json);
        Assert.Equal(["kunde", "status"], all["tokens"].Columns);
        Assert.Equal(["notiz"], all["tokens"].Hidden);
        Assert.Equal(180, all["tokens"].Widths!["kunde"]);
        Assert.False(all["tokens"].Auto);
        Assert.Equal(["2fa"], all["users"].Hidden);
    }

    [Fact]
    public void Wie_ab_Werk_braucht_keinen_Eintrag()
    {
        var json = TableLayouts.Set(null, "tokens", new(Hidden: ["notiz"]));
        Assert.Null(TableLayouts.Set(json, "tokens", new()));
        Assert.Null(TableLayouts.Set(json, "tokens", null));
        Assert.Null(TableLayouts.Set(null, "tokens", new([], [], [], Auto: false)));
    }

    [Fact]
    public void Nimmt_nur_brauchbare_Schluessel_und_Breiten()
    {
        var clean = new TableLayout(["kunde", "kunde", "<b>", "", new string('x', 61)], null, new() { ["kunde"] = 1, ["system"] = 99999, ["a b"] = 100 }, Auto: false).Clean();
        Assert.Equal(["kunde"], clean.Columns);
        Assert.Equal(new Dictionary<string, int> { ["kunde"] = ColumnLayout.MinWidth, ["system"] = ColumnLayout.MaxWidth }, clean.Widths);
        Assert.False(TableLayouts.IsKey("a\0b"));
    }

    [Fact]
    public void Begrenzt_die_Zahl_der_Tabellen()
    {
        string? json = null;
        for (var i = 0; i < TableLayouts.MaxTables + 5; i++) json = TableLayouts.Set(json, "t" + i, new(Hidden: ["a"]));
        Assert.Equal(TableLayouts.MaxTables, TableLayouts.Parse(json).Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{kaputt")]
    [InlineData("null")]
    public void Kaputtes_heisst_ab_Werk(string? json) => Assert.Empty(TableLayouts.Parse(json));

    /// <summary>Regel für jede Tabelle: Spalten lassen sich einstellen, oder data-cols="off" sagt ausdrücklich, dass es dort nichts bringt.</summary>
    [Fact]
    public void Jede_Tabelle_hat_einen_Namen_fuer_ihre_Spalten()
    {
        var names = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Server(), "Pages"), "*.cshtml", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), "<table class=\"devices[^\"]*\"[^\n]*?>"))
            {
                var name = Regex.Match(m.Value, "data-cols=\"([^\n]+?)\"( |>)");
                Assert.True(name.Success, $"{Path.GetFileName(file)}: {m.Value} braucht data-cols");
                names.Add(name.Groups[1].Value);
            }
        Assert.NotEmpty(names);
        var own = names.Where(n => n is not ("off" or "own")).ToList();
        Assert.Equal(own.Count, own.Distinct().Count());
        Assert.All(own.Where(n => !n.Contains('@')), n => Assert.True(TableLayouts.IsKey(n), n));
    }

    private static string Server([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Bastion.Server"));

    [Theory]
    [InlineData("windows", null, "windows")]
    [InlineData("windows", "linux", null)]
    [InlineData("windows", "windows", null)]
    [InlineData("any", null, null)]
    [InlineData("any", "linux", "linux")]
    [InlineData("any", "macos", "macos")]
    [InlineData("any", "any", null)]
    [InlineData("any", "../x", null)]
    public void Skript_Adresse_nennt_das_System_nur_bei_Tokens_fuer_alle(string token, string? asked, string? expected) => Assert.Equal(expected, InstallTokens.SystemFor(token, asked));

    [Theory]
    [InlineData("any", 0, 0, "Alle, unbegrenzt gültig")]
    [InlineData("windows", 1, 1, "Windows, gültig 1 Tag, höchstens 1 Gerät")]
    [InlineData("macos", 30, 50, "macOS, gültig 30 Tage, höchstens 50 Geräte")]
    public void Beschreibt_das_Token_im_Activity_Feed(string os, int days, int uses, string expected) => Assert.Equal(expected, InstallTokens.Describe(os, days, uses));
}
