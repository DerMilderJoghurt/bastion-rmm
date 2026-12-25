using System.Text;
using Bastion.Sensors;
using Bastion.Server.Data;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Sensors;
using Bastion.Server.Updates;

namespace Bastion.Tests;

/// <summary>Updates der Sensoren und die gemeinsamen Karten mit den Agents (ab 0.78.0).</summary>
public sealed class SensorUpdateTests
{
    private static readonly byte[] Json = ReadJson();
    private static byte[] ReadJson()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Sensors.Ping"))) root = Path.GetDirectoryName(root)!;
        return File.ReadAllBytes(Path.Combine(root, "src", "Bastion.Sensors.Ping", "sensor.json"));
    }

    private static SensorVersion Ping(string version, string source = SensorPackageEntity.FromGitHub, bool released = false, bool withdrawn = false)
        => new(SensorPackage.Open(SensorPackage.Pack(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Json).Replace("\"version\": \"1.0.0\"", $"\"version\": \"{version}\"")), [1])),
            new() { Source = source, ReleasedUtc = released ? DateTimeOffset.UtcNow : null, WithdrawnUtc = withdrawn ? DateTimeOffset.UtcNow : null });

    private static string? Next(params SensorVersion[] all) => SensorUpdates.Next(all, v => v.Version == "6.6.6").SingleOrDefault()?.Version;

    [Fact]
    public void Automatic_takes_the_newest_from_github_only()
    {
        Assert.Equal("1.2.0", Next(Ping("1.1.0"), Ping("1.2.0"), Ping("1.0.5", released: true)));
        Assert.Null(Next(Ping("1.1.0"), Ping("1.2.0", released: true)));
        // Von Hand hochgeladen, zurückgezogen oder gescheitert: Das entscheidet ein Mensch.
        Assert.Null(Next(Ping("1.2.0", source: "upload")));
        Assert.Null(Next(Ping("1.2.0", withdrawn: true)));
        Assert.Null(Next(Ping("6.6.6")));
        Assert.Equal("1.1.0", Next(Ping("6.6.6"), Ping("1.1.0")));
    }

    [Fact]
    public void Both_are_automatic_unless_someone_decides_otherwise()
    {
        Assert.True(new AgentRolloutSettings().Automatic);
        Assert.False(new AgentRolloutSettings().Decided);
        Assert.True(new SensorUpdateSettings().Order.Automatic);
        // Wer den Schalter ausgemacht hat, hat eine gespeicherte Einstellung, und die bleibt.
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<AgentRolloutSettings>("""{"Automatic":false}""")!.Automatic);
    }

    [Fact]
    public void Sensors_have_their_own_interval()
    {
        var now = DateTimeOffset.UtcNow;
        var every = new SensorUpdateSettings(IntervalHours: 5);
        Assert.Equal("Alle 5 Stunden", every.IntervalLabel);
        Assert.True(every.IsDue(null, now));
        Assert.False(every.IsDue(now.AddHours(-4), now));
        Assert.True(every.IsDue(now.AddHours(-5), now));
        Assert.False((every with { Enabled = false }).IsDue(null, now));
        Assert.NotEqual(SensorSchedule.Key("ping", "1.1.0"), SensorSchedule.Key("port", "1.1.0"));
    }

    [Theory]
    [InlineData("beispiel/repo", 5, true)]
    [InlineData("https://github.com/beispiel/repo", 720, true)]
    [InlineData("beispiel/repo", 0, false)]
    [InlineData("beispiel/repo", 721, false)]
    [InlineData("kein Repository", 6, false)]
    public void Source_is_checked_for_both_pages(string repository, int interval, bool ok)
        => Assert.Equal(ok, UpdateCards.ReadSource(AgentSourceSettings.Default, repository, "", interval).Source is not null);
}
