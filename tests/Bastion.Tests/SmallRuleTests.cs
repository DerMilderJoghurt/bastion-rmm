using Bastion.Agent.Actions;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Kleinere Regeln ab 0.70.2: ausgenommene Dienste, Zeitraum der Verfügbarkeit, Voraussetzungen von Schwachstellen, Verknüpfungen, Skripte, Zeitzonen.</summary>
public class SmallRuleTests
{
    [Theory]
    [InlineData("Spooler", "Spooler", "Druckwarteschlange", true)]
    [InlineData("druck*", "Spooler", "Druckwarteschlange", true)]
    [InlineData("edge%update*", "edgeupdatem", null, true)]
    [InlineData("*update", "edgeupdatem", null, false)]
    [InlineData("a*a", "a", null, false)]
    [InlineData("CDPUserSvc", "CDPUserSvc_1a2b3c", null, true)]
    [InlineData("Dienst", "Dienst_neu", null, false)]
    public void Ausgenommene_Dienste(string entry, string name, string? title, bool expected) => Assert.Equal(expected, ServiceExclusions.Match([entry], name, title) is not null);

    [Fact]
    public void Ausgenommene_Dienste_werden_bereinigt()
    {
        Assert.Equal(["Spooler", "edge*"], ServiceExclusions.Parse(" Spooler \n\nspooler\r\nedge*\0\n"));
        Assert.True(ServiceExclusions.MatchesEverything("*%"));
        Assert.False(ServiceExclusions.MatchesEverything("a*"));
    }

    [Fact]
    public void Zeitraum_der_Verfuegbarkeit()
    {
        Assert.Equal(("6 Stunden", "7 Tage", "30 Tage"), (AvailabilityWindow.HoursText(6), AvailabilityWindow.HoursText(168), AvailabilityWindow.DaysText(30)));
        Assert.True(AvailabilityWindow.IsValid(24, 30));
        Assert.False(AvailabilityWindow.IsValid(0, 30));
        Assert.False(AvailabilityWindow.IsValid(24, 100_000));
    }

    [Fact]
    public void Voraussetzungen_einer_Luecke()
    {
        VulnNeed editor = new("a", "muster", "editor", "2.0", false, "3.0", true), hardware = new("h", "muster", "scanner_x1");
        var text = VulnNeeds.Write([[editor], [hardware]])!;
        var blocks = VulnNeeds.Read(text);
        Assert.Equal(editor, blocks[0].Needs.Single());
        Assert.Equal(hardware, blocks[1].Needs.Single());
        var windows = new VulnNeeds([], [], "windows", true);
        var open = windows.Check(VulnNeeds.Write([[hardware]])!);
        Assert.False(open.Missing);
        Assert.StartsWith("Nur mit der Hardware Muster Scanner", open.Open);
        Assert.True(windows.Check(VulnNeeds.Write([[new("o", "", VulnNames.Mac.ToString())]])!).Missing);
        Assert.Equal(VulnNeedState.Met, windows.Check(VulnNeeds.Write([[new("o", "", VulnNames.Windows.ToString())]])!));
        // Visio fehlt nachweislich auf einem vollständig gescannten Windows.
        Assert.True(windows.Check(VulnNeeds.Write([[new("a", "microsoft", "visio")]])!).Missing);
        Assert.NotNull(new VulnNeeds([], [], "windows", false).Check(VulnNeeds.Write([[new("a", "microsoft", "visio")]])!).Open);
        Assert.Null(VulnNeeds.Write([]));
    }

    [Theory]
    [InlineData("wiki.example/a", "https://wiki.example/a")]
    [InlineData("http://nas.example", "http://nas.example/")]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("", null)]
    public void Adresse_einer_Verknuepfung(string input, string? expected) => Assert.Equal(expected, WebLinks.NormalizeUrl(input));

    [Fact]
    public async Task Skript_fuellt_ein_Feld()
    {
        if (!OperatingSystem.IsLinux()) return;
        Task<FieldScriptResultDto> Run(string script, int seconds = 10) => FieldScriptRunner.RunAsync(new(Guid.NewGuid(), script), TimeSpan.FromSeconds(seconds), default);
        var ok = await Run("echo eins\necho zwei");
        Assert.Equal(("eins\nzwei", null), (ok.Output.Trim(), ok.Error));
        Assert.Equal("", (await Run("printf \"$BASTION_FIELD_SCRIPT\"")).Output);
        Assert.Contains("kaputt", (await Run("echo kaputt >&2; exit 3")).Error);
        Assert.Contains("länger als 1 Sekunden", (await Run("sleep 30", 1)).Error);
        Assert.True((await Run("head -c 300000 /dev/zero | tr '\\0' x")).Output.Length <= FieldScriptResultDto.MaxOutput);
    }

    [Fact]
    public void Verfuegbarkeit_je_Ebene_ausblenden()
    {
        var rules = new AvailabilityRules();
        Assert.True(rules.Shows("Laptop", Guid.NewGuid(), null, null));
        Assert.True(rules.Shows("Server", Guid.NewGuid(), null, null));
        Assert.Null(ScheduleZones.DeviceZone("Gibt/Es nicht"));
        Assert.Equal("Europe/Berlin", ScheduleZone.Name(ScheduleZones.DeviceZone("Europe/Berlin (UTC+01:00)")!));
    }
}
