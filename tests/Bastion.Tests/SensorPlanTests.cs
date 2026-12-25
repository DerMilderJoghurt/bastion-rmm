using System.Text;
using Bastion.Sensors;
using Bastion.Server.Sensors;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Tests;

/// <summary>Liste der geplanten Sensoren (0.76.1): im Image, signiert von GitHub, und eigene Standardwerte je Sensor.</summary>
public class SensorPlanTests
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(n => (byte)n)];
    private static readonly string Public = Convert.ToBase64String(Ed25519.PublicKeyOf(Key));

    private static string Root()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Server"))) root = Path.GetDirectoryName(root)!;
        return root;
    }

    private static readonly byte[] Json = File.ReadAllBytes(Path.Combine(Root(), "src/Bastion.Server/Sensors/plans.json"));
    private static byte[] Signed(byte[] json, string head = SensorPlans.Header) => [.. Encoding.ASCII.GetBytes($"{head}\n{Convert.ToBase64String(Ed25519.Sign(Key, SensorPlans.Payload(json)))}\n"), .. json];

    [Fact]
    public void The_list_is_complete_in_both_languages()
    {
        var list = SensorPlans.Open(Json);
        Assert.True(list.Plans.Count >= 100);
        var english = list.Texts!["en"];
        Assert.DoesNotContain(list.Plans.SelectMany(p => new[] { p.Title, p.Text, p.Category }), t => !english.TryGetValue(t, out var e) || string.IsNullOrWhiteSpace(e));
        // Was es schon gibt, steht nicht mehr in der Vorschau.
        Assert.DoesNotContain(list.Plans, p => p.Id == "ping");
    }

    [Fact]
    public void Only_the_publisher_can_send_a_list()
    {
        Assert.Equal(SensorPlans.Open(Json).Plans.Count, SensorPlans.OpenSigned(Signed(Json), Public).Plans.Count);
        var changed = Signed(Json); changed[^10] ^= 1;
        Assert.Throws<SensorException>(() => SensorPlans.OpenSigned(changed, Public));
        Assert.Throws<SensorException>(() => SensorPlans.OpenSigned(Signed(Json)));
        Assert.Throws<SensorException>(() => SensorPlans.OpenSigned(Signed(Json, "BASTION-SENSOR 1"), Public));
        Assert.Throws<SensorException>(() => SensorPlans.OpenSigned(Json, Public));
        Assert.Throws<SensorException>(() => SensorPlans.OpenSigned([], Public));
    }

    [Theory]
    [InlineData("""{"format":2,"version":"1.0.0","plans":[]}""")]
    [InlineData("""{"format":1,"version":"neu","plans":[]}""")]
    [InlineData("""{"format":1,"version":"1.0.0"}""")]
    [InlineData("""{"format":1,"version":"1.0.0","plans":[{"id":"a","title":"A","category":"B","text":"C"},{"id":"a","title":"A","category":"B","text":"C"}]}""")]
    [InlineData("""{"format":1,"version":"1.0.0","plans":[{"id":"../a","title":"A","category":"B","text":"C"}]}""")]
    [InlineData("""{"format":1,"version":"1.0.0","plans":[{"id":"a","title":"A","category":"B","text":"C","icon":"\"/><script>"}]}""")]
    [InlineData("kein json")]
    public void Invalid_lists_are_rejected(string json) => Assert.Throws<SensorException>(() => SensorPlans.Open(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Only_a_newer_list_is_fetched()
    {
        AgentSource.GitHubAsset File(string name) => new(name, new Uri("https://example.org/" + name));
        AgentSource.GitHubAsset[] files = [File("bastion-plans-1.0.0.bastion-plans"), File("bastion-plans-1.10.0.bastion-plans"), File("bastion-plans-1.9.0.bastion-plans"), File("bastion-sensor-ping-2.0.0.bastion-sensor"), File("bastion-plans-9.0.0.zip")];
        Assert.Equal("1.10.0", SensorSource.NewestPlans(files, "1.0.0")!.Value.Version);
        Assert.Null(SensorSource.NewestPlans(files, "1.10.0"));
        Assert.Null(SensorSource.NewestPlans([], "1.0.0"));
    }

    [Fact]
    public void Own_defaults_follow_a_new_version_of_the_sensor()
    {
        var ping = SensorPackage.Open(SensorPackage.Pack(File.ReadAllBytes(Path.Combine(Root(), "src/Bastion.Sensors.Ping/sensor.json")), [1])).Manifest;
        var usual = SensorStart.Of(ping);
        Assert.DoesNotContain(ping.Subject!, usual.Settings.Keys);
        var limit = ping.Limits.First(l => l.Default is not null);
        var own = usual with { IntervalSeconds = 900, Confirm = 3, Silent = true, Limits = new() { [limit.Key] = limit.Default!.Value + 1, ["gibt-es-nicht"] = 5 }, Settings = new(usual.Settings) { ["gibt-es-nicht"] = "x" }, Known = [.. ping.Limits.Select(l => l.Key)] };
        var start = own.For(ping);
        Assert.Equal((900, 3, true), (start.IntervalSeconds, start.Confirm, start.Silent));
        Assert.Equal(limit.Default + 1, start.Limits[limit.Key]);
        Assert.DoesNotContain("gibt-es-nicht", start.Limits.Keys);
        Assert.DoesNotContain("gibt-es-nicht", start.Settings.Keys);
        // Ein geleerter Grenzwert bleibt leer, ein erst später dazugekommener beginnt mit seiner Vorgabe.
        Assert.DoesNotContain(limit.Key, (own with { Limits = [] }).For(ping).Limits.Keys);
        Assert.Equal(limit.Default, (own with { Limits = [], Known = [] }).For(ping).Limits[limit.Key]);
        var check = start.ToCheck(ping);
        Assert.Equal(("ping", 900, 3), (check.Sensor, check.IntervalSeconds, check.Confirm));
    }
}
