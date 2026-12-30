using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Library;
using Bastion.Server.Packages;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Jobs ab 0.113.0: Software installieren, fertige Aktionen, Wellen. Dazu das Gedächtnis der Paketsuche.</summary>
public sealed class JobExtrasTests
{
    private static JobEntity Job(string kind, JobOptions options) => new() { Name = "Probe", Kind = kind, OptionsJson = JobRules.ToJson(JobRules.Clean(kind, options)) };

    [Fact]
    public void Installieren_ergaenzt_die_Quelle_und_nimmt_nur_gueltige_Pakete()
    {
        var o = JobRules.Options(Job(JobKinds.Install, new() { Source = "apt", Programs = [new("curl", ""), new("apt:curl", "curl"), new(" ", "leer")], RunAs = "quatsch" }));
        Assert.Equal("apt:curl", Assert.Single(o.Programs!).Id);
        Assert.Equal(PackageRules.System, o.RunAs);
        Assert.False(o.Upgrade);
    }

    [Fact]
    public void Nachfragen_nur_bei_Eingriffen()
    {
        ScriptValue Mode(string m) => new(ScriptValue.Fixed, m);
        Assert.True(JobRules.Disturbs(Job(JobKinds.Power, new() { Op = JobRules.Restart })));
        Assert.False(JobRules.Disturbs(Job(JobKinds.Service, new() { Op = JobRules.Start })));
        Assert.True(JobRules.Disturbs(Job(JobKinds.Block, new() { Block = "cleanup" })));
        Assert.False(JobRules.Disturbs(Job(JobKinds.Block, new() { Block = "cleanup", Values = new Dictionary<string, ScriptValue> { ["was"] = Mode("check") } })));
        Assert.False(JobRules.Disturbs(Job(JobKinds.Install, new())));
    }

    [Fact]
    public void Wellen_lassen_sich_ein_und_ausschalten_ohne_die_uebrigen_Angaben_zu_verlieren()
    {
        var (j, settings) = (Job(JobKinds.Scan, new()), new JobSettings());
        Assert.Null(new JobInput { InWaves = true, Waves = new() { First = 3, Stop = 50 }, Holidays = JobHolidays.Skip }.Apply(j, settings));
        Assert.Equal(3, JobWaves.Of(j)!.First);
        Assert.Null(new JobInput { Name = "Neu" }.Apply(j, settings));
        Assert.Equal((3, JobHolidays.Skip), (JobWaves.Of(j)!.First, j.Holidays));
        Assert.Null(new JobInput { InWaves = false }.Apply(j, settings));
        Assert.Null(j.WavesJson);
    }

    [Fact]
    public void Installiert_kommt_immer_vom_eigenen_Geraet()
    {
        IReadOnlyList<AppVersionDto> hits = [new("Eins", "eins", "1.0", null, "quelle", true), new("Zwei", "zwei", "2.0", null, "quelle")];
        var state = new UpdateStateDto(null, null, [], [], null, 0, null, null, false, true, Apps: [new("Zwei", "ZWEI", "1.9", null, "quelle"), new("Eins", "eins", "1.0", null, "andere")]);
        var here = PackageMemory.For(hits, "quelle", state);
        // Die Version des fremden Geräts gilt hier nicht.
        Assert.Equal((null, ""), (here[0].Installed, here[0].Version));
        Assert.True(here[1].Installed);
        Assert.Equal("2.0", here[1].Version);
    }
}
