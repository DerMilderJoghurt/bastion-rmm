using Bastion.Server.Library;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;
using Xunit;

namespace Bastion.Tests;

/// <summary>Skriptbibliothek und SNMP-Vorlagen: alles, was ohne Datenbank und Gerät geht.</summary>
public class LibraryTests
{
    // ---- Sprache und Eingaben erkennen ----
    [Theory]
    [InlineData("a.ps1", "echo hallo", "powershell", ScriptSetupDto.Five, true)]
    [InlineData("a.sh", "echo hallo", "bash", ScriptSetupDto.Five, true)]
    [InlineData("a.bat", "echo hallo", "cmd", ScriptSetupDto.Five, true)]
    [InlineData("skript", "#!/bin/bash\necho hallo", "bash", ScriptSetupDto.Five, true)]
    [InlineData("skript", "#!/usr/bin/env pwsh\n'x'", "powershell", ScriptSetupDto.Seven, true)]
    [InlineData("a.ps1", "#Requires -Version 7.0\nGet-Date", "powershell", ScriptSetupDto.Seven, true)]
    [InlineData("a.txt", "$x = Get-Service\nWrite-Output $x", "powershell", ScriptSetupDto.Five, false)]
    [InlineData("a.txt", "if [ -f /etc/x ]; then\n  systemctl restart x\nfi", "bash", ScriptSetupDto.Five, false)]
    [InlineData("a.txt", "@echo off\nset A=%TEMP%\ngoto ende", "cmd", ScriptSetupDto.Five, false)]
    public void RecognizesLanguage(string file, string text, string shell, string edition, bool sure)
        => Assert.Equal((shell, edition, sure), ScriptReader.Language(file, text));

    [Fact]
    public void DecodesWindowsFilesAndRefusesBinaries()
    {
        Assert.Equal("Größe\n", ScriptReader.Decode([0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("Größe\r\n")]));
        Assert.Equal("Größe", ScriptReader.Decode(System.Text.Encoding.Latin1.GetBytes("Größe")));
        Assert.Equal("Größe", ScriptReader.Decode([0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("Größe")]));
        Assert.Null(ScriptReader.Decode([0x4D, 0x5A, 0x00, 0x01]));
    }

    [Fact]
    public void ReadsParametersOfPowerShell()
    {
        var inputs = ScriptReader.Inputs("powershell", """
            param(
                [Parameter(Mandatory = $true)][string]$Dienst,
                [ValidateSet('Kurz','Lang')][string]$Art = 'Kurz',
                [int]$Tage = 7,
                [switch]$Leise,
                [securestring]$Kennwort
            )
            """);
        Assert.Equal(["Dienst", "Art", "Tage", "Leise", "Kennwort"], inputs.Select(i => i.Name));
        Assert.Equal([ScriptTypes.Text, ScriptTypes.Choice, ScriptTypes.Number, ScriptTypes.Bool, ScriptTypes.Password], inputs.Select(i => i.Type));
        Assert.True(inputs[0].Required);
        Assert.Equal(["Kurz", "Lang"], inputs[1].Options);
        Assert.Equal(("Kurz", "7"), (inputs[1].Default, inputs[2].Default));
    }

    // ---- Regeln ----
    [Fact]
    public void MaskFieldNeedsItsInput()
    {
        var d = new ScriptDefinition { Script = "Get-Date", Inputs = [new("Tage", "Tage", ScriptTypes.Number, "7")], Mask = [new("Tage")] };
        Assert.Null(ScriptRules.Check(d).Problem);
        Assert.Contains("Wochen", ScriptRules.Check(d with { Mask = [new("Wochen")] }).Problem);
        // Ältere Fassungen mit einer unpassenden Maske bleiben lesbar.
        var loose = ScriptRules.Check(d with { Mask = [new("Wochen")] }, strict: false);
        Assert.Null(loose.Problem);
        Assert.Empty(loose.Clean!.Mask);
    }

    [Theory]
    [InlineData(ScriptTypes.Number, "3,5", "3.5")]
    [InlineData(ScriptTypes.Date, "24.12.2026", "2026-12-24")]
    [InlineData(ScriptTypes.Bool, "Ja", "true")]
    [InlineData(ScriptTypes.Choice, "KURZ", "Kurz")]
    [InlineData(ScriptTypes.Text, " a\0b ", "ab")]
    public void CleansValues(string type, string raw, string expected) => Assert.Equal((expected, null), ScriptTypes.Clean(type, "Wert", raw, ["Kurz", "Lang"]));

    [Theory]
    [InlineData(ScriptTypes.Number, "viel")]
    [InlineData(ScriptTypes.Date, "gestern")]
    [InlineData(ScriptTypes.Choice, "Mittel")]
    public void RefusesWrongValues(string type, string raw) => Assert.NotNull(ScriptTypes.Clean(type, "Wert", raw, ["Kurz", "Lang"]).Problem);

    [Fact]
    public void PasswordsNeverLeave()
    {
        var d = new ScriptDefinition { Script = "x", Inputs = [new("Geheim", "Geheim", ScriptTypes.Password, "streng-geheim"), new("Name", "Name", ScriptTypes.Text, "offen")] };
        Assert.DoesNotContain("streng-geheim", d.Shown().ToJson());
        var masked = ScriptIndex.Mask(d, new Dictionary<string, ScriptValue> { ["geheim"] = new(ScriptValue.Fixed, "streng-geheim"), ["Name"] = new(ScriptValue.Fixed, "offen") });
        Assert.Equal(ScriptMask.Stars, masked["geheim"].Value);
        Assert.Equal("offen", masked["Name"].Value);
    }

    [Fact]
    public void RunsOnlyWhereItFits()
    {
        var bash = new ScriptDefinition { Shell = "bash", Platforms = ["linux"] };
        Assert.True(ScriptRules.Runs(bash, "linux"));
        Assert.False(ScriptRules.Runs(bash, "macos"));
        Assert.False(ScriptRules.Runs(bash, "windows"));
        Assert.False(ScriptRules.Fits(new ScriptDefinition { Shell = "cmd" }, "linux"));
    }

    // ---- Ergebnis ----
    private static ScriptOutcome Outcome(int? exit, string output, string errors = "", string? problem = null) => ScriptResults.Read(new(), new(Guid.Empty, exit, output, errors, problem, 10));

    [Theory]
    [InlineData(0, "fertig", ScriptOutcome.Ok, "fertig")]
    [InlineData(2, "knapp", ScriptOutcome.Warn, "knapp")]
    [InlineData(1, "kaputt", ScriptOutcome.Bad, "kaputt")]
    [InlineData(77, "", ScriptOutcome.Bad, null)]
    [InlineData(0, "Lade …\n{\"status\":\"error\",\"summary\":\"Dienst steht\",\"output\":{\"frei\":3}}", ScriptOutcome.Bad, "Dienst steht")]
    [InlineData(1, "{\"status\":\"ok\",\"summary\":\"Alles gut\"}", ScriptOutcome.Bad, "Alles gut")]
    [InlineData(0, "{\"status\":\"warning\",\"summary\":\"Wenig Platz\"}", ScriptOutcome.Warn, "Wenig Platz")]
    public void WorseOfStatusAndExitCodeCounts(int exit, string output, string state, string? message)
    {
        var o = Outcome(exit, output);
        Assert.Equal(state, o.State);
        if (message is not null) Assert.Equal(message, o.Message);
    }

    [Fact]
    public void ReadsValuesBehindText()
    {
        var o = Outcome(0, "Vorher {kein json}\n{\"status\":\"ok\",\"summary\":\"gut\",\"output\":{\"speicher\":{\"frei\":12}}}\n");
        Assert.Equal("Vorher {kein json}", o.Text.Trim());
        Assert.Equal(12, o.Data!.Value.GetProperty("speicher").GetProperty("frei").GetInt32());
        Assert.Equal(ScriptOutcome.Bad, Outcome(null, "", problem: "PowerShell 7 fehlt").State);
    }

    // ---- Quellen ----
    [Theory]
    [InlineData("besitzer/repo", "repo", "besitzer/repo", "", "")]
    [InlineData("https://github.com/besitzer/repo.git", "repo", "besitzer/repo", "", "")]
    [InlineData("https://github.com/besitzer/repo/tree/main/scripts", "repo", "besitzer/repo", "main", "scripts")]
    [InlineData("https://github.com/besitzer/repo/blob/main/a/b.ps1", "file", "besitzer/repo", "main", "a/b.ps1")]
    [InlineData("https://raw.githubusercontent.com/besitzer/repo/refs/heads/main/b.ps1", "file", "besitzer/repo", "main", "b.ps1")]
    public void UnderstandsGitHubAddresses(string text, string kind, string repository, string branch, string path)
    {
        var a = SourceAddress.Parse(text)!;
        Assert.Equal((kind, repository, branch, path), (a.Kind, a.Repository, a.Branch ?? "", a.Path ?? ""));
    }

    [Theory]
    [InlineData("https://example.com/besitzer/repo")]
    [InlineData("http://github.com/besitzer/repo")]
    [InlineData("https://name:geheim@github.com/besitzer/repo")]
    [InlineData("besitzer/..")]
    [InlineData("")]
    public void RefusesOtherAddresses(string text) => Assert.Null(SourceAddress.Parse(text));

    [Fact]
    public void ComparesLineByLine()
    {
        var diff = ScriptReview.Diff("a\nb\nc", "a\nx\nc");
        Assert.Equal(2, diff.Count(d => d.Kind == "same"));
        Assert.Contains(diff, d => d.Kind != "same" && d.Text == "b");
        Assert.Contains(diff, d => d.Kind != "same" && d.Text == "x");
    }

    // ---- SNMP ----
    [Theory]
    [InlineData("{0} * 100 / {1}", 25d)]
    [InlineData("({0} + {1}) / 2", 125d)]
    [InlineData("{0} > {1}", 0d)]
    [InlineData("1 + 2 * 3", 7d)]
    [InlineData("{0} / 0", null)]
    [InlineData("{2} + 1", null)]
    public void Calculates(string formula, double? expected) => Assert.Equal(expected, SnmpFormula.Parse(formula).Evaluate([50d, 200d, null]));

    [Theory]
    [InlineData("1 +")]
    [InlineData("system(1)")]
    [InlineData("{0")]
    [InlineData("1 2")]
    public void RefusesBrokenFormulas(string formula) => Assert.Throws<SnmpFormula.Problem>(() => SnmpFormula.Parse(formula));

    [Fact]
    public void RatesTableRowsAndSkipsMissing()
    {
        static SnmpTemplateItem Item(string name, string oid, string start = "") => new() { Id = Guid.NewGuid(), Name = name, Oid = oid, Start = start };
        var reading = new SnmpReading([new("1.3.6.1.4.1.9999.1.0", "Integer32", "85"), new("1.3.6.1.4.1.9999.2.1", "Integer32", "1"), new("1.3.6.1.4.1.9999.2.2", "Integer32", "3")], new MibIndex([]));
        var lines = SnmpTemplateRules.Evaluate(
        [
            Item("Auslastung", "1.3.6.1.4.1.9999.1.0") with { Test = SnmpTemplateItem.High, Ok = "70", Warn = "80" },
            Item("Netzteil", "", "1.3.6.1.4.1.9999.2") with { Ok = "1", Map = [new("3", "Ausgefallen", "critical")] },
            Item("Gibt es nicht", "1.3.6.1.4.1.9999.7.0") with { Ok = "1" },
        ], reading);
        Assert.Equal("critical", Assert.Single(lines[0].Rows).Status);
        Assert.Equal(["ok", "critical"], lines[1].Rows.Select(r => r.Status));
        Assert.Equal("Ausgefallen", lines[1].Rows[1].Text);
        Assert.Null(lines[2].Used);
        Assert.True(lines[2].Rated);
    }

    [Fact]
    public void KnowsOidsBelow()
    {
        Assert.True(SnmpTemplateRules.Below("1.3.6.1.2", "1.3.6.1"));
        Assert.False(SnmpTemplateRules.Below("1.3.6.12", "1.3.6.1"));
        Assert.True(SnmpTemplateRules.IsOid("1.3.6.1"));
        Assert.False(SnmpTemplateRules.IsOid("1.3..6"));
    }
}
