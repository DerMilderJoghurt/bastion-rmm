using System.Text;
using Bastion.Agent.Sensors;
using Bastion.Sensors;
using Bastion.Server.Sensors;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Tests;

/// <summary>Sensorpakete, ihre Signatur und die Prüfung von Eingaben (0.76.0).</summary>
public sealed class SensorTests
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(n => (byte)n)];
    private static readonly string Public = Convert.ToBase64String(Ed25519.PublicKeyOf(Key));

    private static string Folder()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Sensors.Ping"))) root = Path.GetDirectoryName(root)!;
        return Path.Combine(root, "src", "Bastion.Sensors.Ping");
    }

    private static readonly byte[] Json = File.ReadAllBytes(Path.Combine(Folder(), "sensor.json"));
    private static readonly byte[] Zip = SensorPackage.Pack(Json, [1, 2, 3]);
    private static readonly SensorManifest Ping = SensorPackage.Open(Zip).Manifest;

    private static byte[] Signed(byte[] zip, string head = "BASTION-SENSOR 1") => [.. Encoding.ASCII.GetBytes($"{head}\n{Convert.ToBase64String(Ed25519.Sign(Key, SensorPackage.PublisherPayload(zip)))}\n"), .. zip];

    [Fact]
    public void Ein_signiertes_Paket_wird_angenommen()
    {
        var package = SensorPackage.OpenSigned(Signed(Zip), Public);
        Assert.Equal(("ping", SensorPackage.HashOf(Zip)), (package.Manifest.Id, package.Sha256));
        Assert.Equal(Zip, SensorPackage.Pack(Json, [1, 2, 3]));
    }

    [Fact]
    public void Veraendertes_und_Fremdes_nicht()
    {
        var file = Signed(Zip);
        file[^1] ^= 1;
        Assert.Contains("nicht vom Herausgeber", Assert.Throws<SensorException>(() => SensorPackage.OpenSigned(file, Public)).Message);
        Assert.Contains("nicht vom Herausgeber", Assert.Throws<SensorException>(() => SensorPackage.OpenSigned(Signed(Zip))).Message);
        Assert.Contains("kein signierter Sensor", Assert.Throws<SensorException>(() => SensorPackage.OpenSigned(Zip, Public)).Message);
        Assert.Contains("nicht lesbar", Assert.Throws<SensorException>(() => SensorPackage.OpenSigned(Signed([9, 9, 9]), Public)).Message);
        Assert.Contains("neuere Version", Assert.Throws<SensorException>(() => SensorPackage.Open(SensorPackage.Pack(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Json).Replace("\"api\": 1", "\"api\": 99")), [1]))).Message);
        Assert.Contains("ungültig", Assert.Throws<SensorException>(() => SensorPackage.Open(SensorPackage.Pack(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Json).Replace("\"id\": \"ping\"", "\"id\": \"../ping\"")), [1]))).Message);
    }

    [Fact]
    public void Das_Geraet_nimmt_nur_was_sein_Server_anbietet()
    {
        var offer = new SensorOfferDto("ping", "1.0.0", SensorPackage.HashOf(Zip), "0.81.0", "");
        offer = offer with { Signature = Convert.ToBase64String(Ed25519.Sign(Key, UpdateSignature.SensorPayload(offer.Id, offer.Version, offer.Sha256))) };
        Assert.True(SensorHost.Verify(offer, Public));
        Assert.False(SensorHost.Verify(offer with { Version = "1.0.1" }, Public));
        Assert.False(SensorHost.Verify(offer, null));
        Assert.False(SensorHost.Verify(offer with { Signature = "kein Base64!" }, Public));
    }

    [Theory]
    [InlineData("192.0.2.1", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("server.example.com", true)]
    [InlineData("müller.example", true)]
    [InlineData("nas_01", true)]
    [InlineData("192.0.2", false)]
    [InlineData("http://server.example.com", false)]
    [InlineData("server.example.com/pfad", false)]
    [InlineData("-n 5", false)]
    [InlineData("a b", false)]
    public void Adresse_ist_Name_oder_IP(string value, bool ok) => Assert.Equal(ok, SensorRules.IsHost(value));

    [Fact]
    public void Einstellungen_und_Grenzwerte_werden_geprueft()
    {
        Dictionary<string, string> Given(string address, string count = "4") => new() { ["address"] = address, ["count"] = count, ["fremd"] = "x" };
        var (settings, problem) = SensorRules.Settings(Ping, Given(" 192.0.2.1 "));
        Assert.Null(problem);
        Assert.Equal(["192.0.2.1", "4", "1000"], [settings["address"], settings["count"], settings["timeout"]]);
        Assert.False(settings.ContainsKey("fremd"));
        Assert.Equal("Bitte „Adresse“ ausfüllen.", SensorRules.Settings(Ping, Given("")).Problem);
        Assert.Contains("ohne http://", SensorRules.Settings(Ping, Given("http://192.0.2.1")).Problem);
        Assert.Equal("„Anzahl Pings“ muss zwischen 1 und 20 liegen.", SensorRules.Settings(Ping, Given("192.0.2.1", "21")).Problem);
        // Zahlen mit Punkt für die Tausender, auch ohne Sprachdaten.
        Assert.Contains("zwischen 1 und 10.000", SensorRules.Limits(Ping, new Dictionary<string, double> { ["avgError"] = 20000 }).Problem);
        Assert.Equal(["avgError", "avgWarning", "lossError"], SensorRules.UsualLimits(Ping).Keys.Order());
    }

    [Fact]
    public void Der_schlimmste_Grenzwert_gilt()
    {
        SensorStatus Rate(double avg, double loss, SensorStatus own = SensorStatus.Ok) => SensorRules.Rate(Ping, SensorRules.UsualLimits(Ping), new("", new Dictionary<string, double> { ["avg"] = avg, ["loss"] = loss }, own));
        Assert.Equal([SensorStatus.Ok, SensorStatus.Warning, SensorStatus.Error, SensorStatus.Error], [Rate(20, 0), Rate(200, 0), Rate(500, 0), Rate(20, 50)]);
        Assert.Equal(SensorStatus.Error, Rate(20, 0, SensorStatus.Error));
        Assert.Equal(SensorStatus.Unknown, Rate(900, 100, SensorStatus.Unknown));
    }

    [Fact]
    public void Aus_dem_gemeinsamen_Release_zaehlt_je_Sensor_die_hoechste_neue_Version()
    {
        AgentSource.GitHubAsset File(string name) => new(name, new Uri("https://example.com/" + name));
        var found = SensorSource.Newest([File("bastion-sensor-ping-1.2.0.bastion-sensor"), File("bastion-sensor-ping-1.10.0.bastion-sensor"), File("bastion-sensor-disk-1.0.0.bastion-sensor"), File("bastion-sensor-dns-1.0.0.zip"), File("SHA256SUMS")],
            [("disk", "1.0.0"), ("ping", "1.2.0")]);
        Assert.Equal([("ping", "1.10.0")], found.Select(f => (f.Id, f.Version)));
    }
}
