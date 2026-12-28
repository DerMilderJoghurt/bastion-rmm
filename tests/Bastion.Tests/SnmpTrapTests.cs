using System.Net;
using System.Net.Sockets;
using Bastion.Agent.Discovery;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Meldungen, die Geräte von sich aus schicken (ab 0.110.0): empfangen am Agent, gelesen am Server.</summary>
public class SnmpTrapTests
{
    // ---- Pakete bauen ----
    private static byte[] Tlv(byte tag, params byte[][] parts)
    {
        var body = parts.SelectMany(p => p).ToArray();
        byte[] length = body.Length < 128 ? [(byte)body.Length] : [0x82, (byte)(body.Length >> 8), (byte)body.Length];
        return [tag, .. length, .. body];
    }
    private static byte[] Int(int n) => Tlv(0x02, [(byte)n]);
    private static byte[] Text(string s) => Tlv(0x04, System.Text.Encoding.UTF8.GetBytes(s));
    private static byte[] Oid(string oid)
    {
        var n = oid.Split('.').Select(uint.Parse).ToArray();
        List<byte> bytes = [(byte)(n[0] * 40 + n[1])];
        foreach (var part in n.Skip(2))
        {
            List<byte> digits = [(byte)(part & 0x7F)];
            for (var rest = part >> 7; rest > 0; rest >>= 7) digits.Insert(0, (byte)(rest & 0x7F | 0x80));
            bytes.AddRange(digits);
        }
        return Tlv(0x06, [.. bytes]);
    }
    private static byte[] Pair(string oid, byte[] value) => Tlv(0x30, Oid(oid), value);
    private const string Alarm = "1.3.6.1.4.1.3097.2.3.0.1";
    private static byte[] V2(params byte[][] pairs) => Tlv(0x30, Int(1), Text("geheim"), Tlv(0xA7, Int(5), Int(0), Int(0),
        Tlv(0x30, [Pair("1.3.6.1.2.1.1.3.0", Tlv(0x43, [0x01, 0x02])), Pair("1.3.6.1.6.3.1.1.4.1.0", Oid(Alarm)), .. pairs])));

    [Fact]
    public void Reads_version_2()
    {
        var trap = SnmpTrapPacket.Parse(V2(Pair("1.3.6.1.4.1.3097.2.4.2.0", Text("Einbruch über WAN\0")), Pair("1.3.6.1.4.1.3097.2.4.4.0", Int(2)), Pair("1.3.6.1.2.1.4.20.1.1", Tlv(0x40, [192, 0, 2, 7])), Pair("1.3.6.1.4.1.1", Tlv(0x04, [0x00, 0x1B, 0xFF])), Pair("1.3.6.1.4.1.2", Tlv(0x02, [0xFF, 0xFE]))))!;
        Assert.Equal(Alarm, trap.Oid);
        Assert.Equal(("Einbruch über WAN", "2", "192.0.2.7", "001BFF", "-2", "258"), (trap.Values["1.3.6.1.4.1.3097.2.4.2.0"], trap.Values["1.3.6.1.4.1.3097.2.4.4.0"], trap.Values["1.3.6.1.2.1.4.20.1.1"], trap.Values["1.3.6.1.4.1.1"], trap.Values["1.3.6.1.4.1.2"], trap.Values["1.3.6.1.2.1.1.3.0"]));
        Assert.DoesNotContain(trap.Values, v => v.Value.Contains("geheim"));
        Assert.Equal(new string('x', 300), SnmpTrapPacket.Parse(V2(Pair("1.3.6.1.4.1.9", Text(new string('x', 300)))))!.Values["1.3.6.1.4.1.9"]);
    }

    [Theory]
    [InlineData(6, 1, "1.3.6.1.4.1.3097.2.3.0.1")]
    [InlineData(2, 0, "1.3.6.1.6.3.1.1.5.3")]
    [InlineData(0, 0, "1.3.6.1.6.3.1.1.5.1")]
    public void Reads_version_1(int generic, int specific, string oid)
    {
        var trap = SnmpTrapPacket.Parse(Tlv(0x30, Int(0), Text("geheim"), Tlv(0xA4, Oid("1.3.6.1.4.1.3097.2.3"), Tlv(0x40, [192, 0, 2, 1]), Int(generic), Int(specific), Tlv(0x43, [0x05]), Tlv(0x30, Pair("1.3.6.1.4.1.3097.2.4.6.0", Text("Text"))))))!;
        Assert.Equal((oid, "Text"), (trap.Oid, trap.Values["1.3.6.1.4.1.3097.2.4.6.0"]));
    }

    [Fact]
    public void Rubbish_is_no_trap()
    {
        var good = V2(Pair("1.3.6.1.4.1.9", Text("x")));
        for (var i = 0; i < good.Length; i++) Assert.Null(SnmpTrapPacket.Parse(good.AsSpan(0, i)));
        // Irgendein verändertes Byte darf höchstens etwas anderes ergeben, nie einen Absturz.
        for (var i = 0; i < good.Length; i++) foreach (var b in new byte[] { 0, 0x7F, 0x80, 0x84, 0xFF }) { var bad = (byte[])good.Clone(); bad[i] = b; SnmpTrapPacket.Parse(bad); }
        Assert.Null(SnmpTrapPacket.Parse(Tlv(0x30, Int(3), Tlv(0x30, Int(1)))));
        Assert.Null(SnmpTrapPacket.Parse([]));
    }

    private sealed class Life : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }
    }

    [Fact]
    public async Task The_agent_takes_only_named_senders()
    {
        var port = Free();
        var collector = new TrapCollector(NullLogger<TrapCollector>.Instance, new Life());
        async Task<FlowAnswer> Ask(string sources) => Zipped.Unpack<FlowAnswer>((await collector.RunAsync(new Dictionary<string, string> { ["port"] = port.ToString(), ["sources"] = sources })).Output, 1 << 20)!;
        Assert.Null((await Ask("localhost")).Error);
        using var sender = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        async Task<FlowAnswer> Send(string sources)
        {
            await sender.SendAsync(V2(), new IPEndPoint(IPAddress.Loopback, port));
            for (var i = 0; i < 40; i++) { await Task.Delay(50); if (await Ask(sources) is { Packets.Count: > 0 } got) return got; if (sources == "192.0.2.1" && i > 6) break; }
            return new([]);
        }
        // Zurück kommt der Name, den der Server genannt hat.
        var packet = Assert.Single((await Send("localhost")).Packets);
        Assert.Equal(("localhost", Alarm), (packet.From, SnmpTrapPacket.Parse(Convert.FromBase64String(packet.Data))!.Oid));
        await Ask("192.0.2.1");
        Assert.Empty((await Send("192.0.2.1")).Packets);
        // Ohne Absender hört er auf, dann ist der Port wieder frei.
        await Ask("");
        using (new UdpClient(new IPEndPoint(IPAddress.Any, port))) Assert.Contains("schon belegt", (await Ask("127.0.0.1")).Error);
        Assert.False((await collector.RunAsync(new Dictionary<string, string> { ["port"] = "161", ["sources"] = "127.0.0.1" })).Ok);
    }
    private static int Free() { using var s = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); return ((IPEndPoint)s.Client.LocalEndPoint!).Port; }
}
