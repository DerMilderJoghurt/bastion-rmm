using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bastion.Sensors;
using Bastion.Sensors.Ntp;
using Bastion.Server.Languages;

namespace Bastion.Tests;

/// <summary>Sensor „NTP-Synchronisation“. Dieselben Antworten in tests/ntp/cases.json prüft auch der Agent ohne .NET (unix/checks/ntp_test.go).</summary>
public sealed class NtpSensorTests
{
    public sealed record Case(string Name, string Data, string Sent, double TookMs, string? Message, int Status, Dictionary<string, double> Values);

    private static readonly byte[] Number = Convert.FromHexString("0123456789ABCDEF");

    private static string Root()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "tests", "ntp"))) root = Path.GetDirectoryName(root)!;
        return root;
    }

    private static Case[] Cases() => JsonSerializer.Deserialize<Case[]>(File.ReadAllBytes(Path.Combine(Root(), "tests", "ntp", "cases.json")), JsonSerializerOptions.Web)!;
    private static SensorManifest Manifest() => SensorPackage.Open(SensorPackage.Pack(File.ReadAllBytes(Path.Combine(Root(), "src", "Bastion.Sensors.Ntp", "sensor.json")), [1])).Manifest;

    [Fact]
    public void Jede_Antwort_wird_richtig_gelesen()
    {
        foreach (var c in Cases())
        {
            var r = NtpSensor.Judge("time.example.com", Convert.FromHexString(c.Data), Number, DateTime.Parse(c.Sent, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal), TimeSpan.FromMilliseconds(c.TookMs));
            Assert.Equal((c.Name, c.Message), (c.Name, r?.Message));
            if (r is null) continue;
            Assert.Equal((c.Name, c.Status), (c.Name, (int)r.Status));
            Assert.Equal(c.Values.OrderBy(v => v.Key), r.Values.OrderBy(v => v.Key));
        }
    }

    [Fact]
    public void Alle_Texte_sind_uebersetzt()
    {
        var m = Manifest();
        var english = m.Texts!["en"];
        string?[] shown = [m.Name, m.Category, m.Description, m.View.Title, .. m.Fields.SelectMany(f => new[] { f.Label, f.Hint, f.Placeholder }), .. m.Values.Select(v => v.Label), .. m.Limits.Select(l => l.Label), .. m.View.Lines.Select(l => l.Label), .. m.View.Tiles.Select(t => t.Label)];
        Assert.DoesNotContain(shown, t => t is not null && !english.ContainsKey(t));
        var store = new LanguageStore();
        store.UseSensors([m.Texts!]);
        string Say(string text) => store.Find("en")!.Say(text);
        foreach (var message in Cases().Select(c => c.Message).OfType<string>().Append("Der Zeitserver x antwortet nicht").Append("Der Name x ließ sich nicht auflösen")) Assert.NotEqual(message, Say(message));
        Assert.Equal("Clock is 12,3 s slow compared with time.example.com", Say("Uhr geht 12,3 s nach, verglichen mit time.example.com"));
    }

    [Fact]
    public void Ab_Werk_warnt_er_ab_zehn_Sekunden()
    {
        var m = Manifest();
        SensorStatus Rate(double offset) => SensorRules.Rate(m, SensorRules.UsualLimits(m), new("", new Dictionary<string, double> { ["offset"] = offset }));
        Assert.Equal([SensorStatus.Ok, SensorStatus.Warning, SensorStatus.Error], [Rate(9.999), Rate(10), Rate(60)]);
        Assert.Null(SensorRules.Settings(m, new Dictionary<string, string>()).Problem);
    }

    private static SensorInput Ask(string address) => new(new Dictionary<string, string> { ["address"] = address, ["timeout"] = "500" });

    /// <summary>Die erste Anfrage geht verloren, vor der richtigen Antwort kommt eine fremde.</summary>
    [Fact]
    public async Task Misst_an_einem_Zeitserver_auch_wenn_ein_Paket_verloren_geht()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var asked = 0;
        var work = Task.Run(async () =>
        {
            while (true)
            {
                var q = await server.ReceiveAsync();
                if (++asked == 1) continue;
                var a = new byte[48];
                (a[0], a[1]) = (0x24, 2);
                await server.SendAsync(a, q.RemoteEndPoint);
                q.Buffer.AsSpan(40, 8).CopyTo(a.AsSpan(24));
                foreach (var at in new[] { 32, 40 }) BinaryPrimitives.WriteUInt32BigEndian(a.AsSpan(at), (uint)((DateTime.UtcNow.AddMinutes(5) - new DateTime(1900, 1, 1)).Ticks / TimeSpan.TicksPerSecond));
                await server.SendAsync(a, q.RemoteEndPoint);
            }
        });
        var r = await NtpSensor.MeasureAsync(Ask("127.0.0.1"), ((IPEndPoint)server.Client.LocalEndPoint!).Port, default);
        Assert.Equal((2, SensorStatus.Ok), (asked, r.Status));
        Assert.InRange(r.Values["offset"], 298, 301);
        Assert.Matches("^Uhr geht (5,0|4,9|5,1) min nach, verglichen mit 127.0.0.1$", r.Message);
        Assert.False(work.IsCompleted);
    }

    [Fact]
    public async Task Ohne_Antwort_ist_es_keine_Messung()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)silent.Client.LocalEndPoint!).Port;
        var r = await NtpSensor.MeasureAsync(Ask("127.0.0.1"), port, default);
        Assert.Equal(("Der Zeitserver 127.0.0.1 antwortet nicht", SensorStatus.Unknown, 0), (r.Message, r.Status, r.Values.Count));
        using var stop = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NtpSensor.MeasureAsync(Ask("127.0.0.1"), port, stop.Token));
    }
}
