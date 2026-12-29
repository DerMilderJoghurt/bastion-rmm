using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bastion.Agent.Discovery;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;
using Lextm.SharpSnmpLib;
using Lextm.SharpSnmpLib.Messaging;
using Lextm.SharpSnmpLib.Security;

namespace Bastion.Tests;

/// <summary>MIBs lesen und SNMP-Werte zeigen. Alle Beispiele sind selbst geschrieben, 32473 ist die Nummer für Beispiele (RFC 5612).</summary>
public class SnmpMibTests
{
    private const string Types = """
        BEISPIEL-TC DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, enterprises, Integer32 FROM SNMPv2-SMI TEXTUAL-CONVENTION FROM SNMPv2-TC;
        beispiel MODULE-IDENTITY
            LAST-UPDATED "202612240000Z" ORGANIZATION "Beispiel" CONTACT-INFO "-" DESCRIPTION "Wurzel"
            ::= { enterprises 32473 }
        Zustand ::= TEXTUAL-CONVENTION
            STATUS current DESCRIPTION "Zustand eines Teils"
            SYNTAX INTEGER { ok(1), warning(2), failed(3) }
        Zehntel ::= TEXTUAL-CONVENTION DISPLAY-HINT "d-1" STATUS current DESCRIPTION "" SYNTAX Integer32
        END
        """;

    private const string Nas = """
        -- Kopfzeile ----------------------------
        BEISPIEL-NAS-MIB DEFINITIONS ::= BEGIN
        IMPORTS
            OBJECT-TYPE, NOTIFICATION-TYPE, Integer32 FROM SNMPv2-SMI
            DisplayString, MacAddress, DateAndTime FROM SNMPv2-TC
            beispiel, Zustand, Zehntel FROM BEISPIEL-TC;
        nasSystem OBJECT IDENTIFIER ::= { beispiel 1 }
        nasModel OBJECT-TYPE
            SYNTAX DisplayString (SIZE (0..64)) MAX-ACCESS read-only STATUS current
            DESCRIPTION "Modell des
                         Geräts" ::= { nasSystem 1 }
        nasTemperature OBJECT-TYPE SYNTAX Zehntel UNITS "°C" MAX-ACCESS read-only STATUS current DESCRIPTION "Temperatur" ::= { nasSystem 2 }
        nasMac OBJECT-TYPE SYNTAX MacAddress MAX-ACCESS read-only STATUS current DESCRIPTION "" ::= { nasSystem 3 }
        nasClock OBJECT-TYPE SYNTAX DateAndTime MAX-ACCESS read-only STATUS current DESCRIPTION "" ::= { nasSystem 4 }
        nasFlags OBJECT-TYPE SYNTAX BITS { raid(0), crypt(1), cache(9) } MAX-ACCESS read-write STATUS current DESCRIPTION "" ::= { nasSystem 5 }
        nasDiskTable OBJECT-TYPE SYNTAX SEQUENCE OF NasDiskEntry MAX-ACCESS not-accessible STATUS current DESCRIPTION "Platten" ::= { beispiel 2 }
        nasDiskEntry OBJECT-TYPE SYNTAX NasDiskEntry MAX-ACCESS not-accessible STATUS current DESCRIPTION "" INDEX { nasDiskIndex } ::= { nasDiskTable 1 }
        NasDiskEntry ::= SEQUENCE { nasDiskIndex Integer32, nasDiskName DisplayString, nasDiskState Zustand }
        nasDiskIndex OBJECT-TYPE SYNTAX Integer32 (1..64) MAX-ACCESS not-accessible STATUS current DESCRIPTION "" ::= { nasDiskEntry 1 }
        nasDiskName OBJECT-TYPE SYNTAX DisplayString MAX-ACCESS read-only STATUS current DESCRIPTION "" ::= { nasDiskEntry 2 }
        nasDiskState OBJECT-TYPE SYNTAX Zustand MAX-ACCESS read-only STATUS current DESCRIPTION "" ::= { nasDiskEntry 3 }
        nasAlarm NOTIFICATION-TYPE OBJECTS { nasDiskState } STATUS current DESCRIPTION "Platte defekt" ::= { beispiel 0 1 }
        END
        """;

    private static MibIndex Index(params string[] files) => new([.. files.SelectMany(f => MibParser.Parse(f))]);
    private static readonly MibIndex Both = Index(Nas, Types);
    private const string Root = "1.3.6.1.4.1.32473";
    private static SnmpValueDto V(string oid, string type, string value) => new(oid, type, value);
    private static string Show(string oid, string type, string value) => SnmpFormat.Value(V(oid, type, value), Both.Find(oid).Node, Both);

    [Fact]
    public void Names_get_their_numbers_across_modules_in_any_order()
    {
        var temperature = Both.ByOid[Root + ".1.2"];
        Assert.Equal(("nasTemperature", "BEISPIEL-NAS-MIB", MibKind.Scalar, "°C"), (temperature.Name, temperature.Module, temperature.Kind, temperature.Units));
        Assert.Equal(("INTEGER", "d-1"), (temperature.Type!.Base, temperature.Type.Hint));
        Assert.Equal("Modell des Geräts", Both.ByOid[Root + ".1.1"].Description);
        Assert.Equal([MibKind.Table, MibKind.Row, MibKind.Column, MibKind.Notification], new[] { ".2", ".2.1", ".2.1.3", ".0.1" }.Select(o => Both.ByOid[Root + o].Kind));
        Assert.All(Both.Modules.Values, s => Assert.Equal((0, 0), (s.Missing.Count, s.Open)));
    }

    [Fact]
    public void Missing_module_is_named_and_comes_later()
    {
        var alone = Index(Nas);
        Assert.Equal(["BEISPIEL-TC"], alone.Modules["BEISPIEL-NAS-MIB"].Missing);
        Assert.True(alone.Modules["BEISPIEL-NAS-MIB"].Open > 5);
        Assert.Empty(Both.Modules["BEISPIEL-NAS-MIB"].Missing);
    }

    [Fact]
    public void Old_style_modules_work_too()
    {
        var index = Index("""
            ALT-MIB { iso 3 } DEFINITIONS ::= BEGIN
            IMPORTS enterprises, Gauge FROM RFC1155-SMI OBJECT-TYPE FROM RFC-1212 TRAP-TYPE FROM RFC-1215 DisplayString FROM RFC1213-MIB;
            alt OBJECT IDENTIFIER ::= { enterprises 32473 }
            altLast OBJECT-TYPE SYNTAX INTEGER { netz(1), akku(2) } ACCESS read-only STATUS mandatory DESCRIPTION "Quelle" ::= { alt teil(7) 1 }
            altTable OBJECT-TYPE SYNTAX SEQUENCE OF AltEntry ACCESS not-accessible STATUS mandatory ::= { alt 8 }
            altEntry OBJECT-TYPE SYNTAX AltEntry ACCESS not-accessible STATUS mandatory INDEX { altNr } ::= { altTable 1 }
            AltEntry ::= SEQUENCE { altNr INTEGER }
            altNr OBJECT-TYPE SYNTAX INTEGER ACCESS read-only STATUS mandatory ::= { altEntry 1 }
            altDown TRAP-TYPE ENTERPRISE alt DESCRIPTION "Aus" ::= 4
            END
            """);
        Assert.Equal("netz", index.ByOid[Root + ".7.1"].Type!.Names![1]);
        Assert.Equal(MibKind.Column, index.ByOid[Root + ".8.1.1"].Kind);
        Assert.Equal("altDown", index.ByOid[Root + ".0.4"].Name);
        Assert.Empty(index.Modules["ALT-MIB"].Missing);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Nicht gefunden</html>")]
    [InlineData("X DEFINITIONS ::= BEGIN a OBJECT-TYPE DESCRIPTION \"offen")]
    public void Other_files_are_refused(string text) => Assert.Throws<MibException>(() => MibParser.Parse(text));

    [Fact]
    public void Broken_modules_never_hang_or_crash()
    {
        // Verweis im Kreis, abgeschnitten, unsinnige Nummern
        var index = Index("K DEFINITIONS ::= BEGIN a OBJECT IDENTIFIER ::= { b 1 } b OBJECT IDENTIFIER ::= { a 1 } c OBJECT IDENTIFIER ::= { iso 99999999999 } T ::= T END");
        Assert.True(index.Modules["K"].Open >= 2);
        for (var i = 0; i < Nas.Length; i += 7)
            try { _ = Index(Nas[..i], Types); } catch (MibException) { }
        for (var i = 0; i < Nas.Length - 20; i += 13)
            try { _ = Index(Nas.Remove(i, 11), Types); } catch (MibException) { }
    }

    [Fact]
    public void Text_is_read_as_utf8_or_windows()
    {
        Assert.Equal("Gerät", MibParser.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("Ge\0rät")).ToArray()));
        Assert.Equal("Gerät", MibParser.Decode([0x47, 0x65, 0x72, 0xE4, 0x74]));
    }

    [Fact]
    public void Base_names_are_complete()
    {
        Assert.True(BaseNames.Nodes.Count > 170);
        Assert.Equal(BaseNames.Nodes.Count, BaseNames.Nodes.Select(n => n.Oid).Distinct().Count());
        var empty = new MibIndex([]);
        Assert.Equal("sysDescr", empty.Find("1.3.6.1.2.1.1.1.0").Node!.Name);
        Assert.Equal(MibKind.Column, empty.Find("1.3.6.1.2.1.2.2.1.2.3").Node!.Kind);
        Assert.Equal("1.3.6.1.2.1.2.2.1.2", empty.LabelColumn("1.3.6.1.2.1.2.2.1"));
        // Jede Ebene darüber hat einen Namen, sonst fehlte im Baum etwas.
        Assert.All(BaseNames.Nodes.Where(n => n.Kind is MibKind.Column or MibKind.Row), n => Assert.True(empty.ByOid.ContainsKey(MibIndex.Parent(n.Oid)!), n.Name));
    }

    [Theory]
    [InlineData(".2.1.3.4", "int", "2", "warning (2)")]
    [InlineData(".2.1.3.4", "int", "9", "9")]
    [InlineData(".1.2.0", "int", "385", "38,5 °C")]
    [InlineData(".1.3.0", "hex", "02005E0010FF", "02:00:5E:00:10:FF")]
    [InlineData(".1.4.0", "hex", "07EA0C18080F1E002B0100", "24.12.2026 08:15:30 (UTC+1)")]
    [InlineData(".1.5.0", "hex", "8040", "raid, cache")]
    [InlineData(".9.9.0", "hex", "0102FF", "01 02 FF")]
    [InlineData(".9.9.0", "counter", "1234567", "1.234.567")]
    [InlineData(".9.9.0", "ticks", "3024000", "8 Std 24 Min")]
    [InlineData(".9.9.0", "oid", "1.3.6.1.2.1.2.2.1.2.3", "ifDescr.3 (1.3.6.1.2.1.2.2.1.2.3)")]
    public void Values_are_readable(string oid, string type, string value, string expected) => Assert.Equal(expected, Show(Root + oid, type, value));

    [Theory]
    [InlineData("1x:", new byte[] { 1, 0xAB }, "01:AB")]
    [InlineData("1d.1d.1d.1d", new byte[] { 192, 0, 2, 1 }, "192.0.2.1")]
    [InlineData("255a", new byte[] { 65, 66 }, "AB")]
    [InlineData("*1x:/1d", new byte[] { 2, 1, 2, 9 }, "01:02/9")]
    [InlineData("0x", new byte[] { 1 }, null)]
    [InlineData("x", new byte[] { 1 }, null)]
    [InlineData("*0x:", new byte[] { 3, 1 }, null)]
    public void Display_hints(string hint, byte[] raw, string? expected) => Assert.Equal(expected, SnmpFormat.Octets(raw, hint));

    private static SnmpReading Reading(MibIndex index) => new(
    [
        V("1.3.6.1.2.1.1.5.0", "text", "NAS-01"), V("1.3.6.1.2.1.1.3.0", "ticks", "3024000"),
        V("1.3.6.1.2.1.2.2.1.2.1", "text", "eth0"), V("1.3.6.1.2.1.2.2.1.2.2", "text", "eth1"), V("1.3.6.1.2.1.2.2.1.8.1", "int", "1"), V("1.3.6.1.2.1.2.2.1.8.2", "int", "2"),
        V(Root + ".1.1.0", "text", "Beispiel 8"), V(Root + ".1.2.0", "int", "385"),
        V(Root + ".2.1.2.1", "text", "Einschub 1"), V(Root + ".2.1.2.2", "text", "Einschub 2"), V(Root + ".2.1.3.1", "int", "1"), V(Root + ".2.1.3.2", "int", "2"),
        V("1.3.6.1.4.1.99999.4.7.1.0", "int", "5"), V("1.3.6.1.4.1.99999.4.7.2.0", "int", "6"), V("1.0.8802.1.1.2.1.3.2.0", "text", "x"),
    ], index);

    [Fact]
    public void Tree_groups_by_vendor_table_and_row()
    {
        var r = Reading(Both);
        var tops = r.Children(null).Items;
        Assert.Equal(["mib-2", "BEISPIEL-NAS-MIB", "Ohne Namen"], tops.Where(t => t.Oid.StartsWith("1.3", StringComparison.Ordinal)).Select(t => t.Name));
        Assert.Equal("2 Werte, passende MIB fehlt", tops.Single(t => t.Oid == "1.3.6.1.4.1.99999").Text);
        Assert.Equal([("nasSystem", ".1", "2 Werte"), ("nasDiskTable", ".2", "2 Zeilen")], r.Children(Root).Items.Select(b => (b.Name, b.Short, b.Text)));
        Assert.Equal([("nasModel", ".1.1.0", "Beispiel 8"), ("nasTemperature", ".1.2.0", "38,5 °C")], r.Children(Root + ".1").Items.Select(b => (b.Name, b.Short, b.Text)));
        // Die Ebene der Zeile fehlt im Baum, darunter heißen die Zeilen nach ihrer Bezeichnung.
        Assert.Equal(["nasDiskName", "nasDiskState"], r.Children(Root + ".2").Items.Select(b => b.Name));
        Assert.Equal([("Einschub 1", ".1", "ok (1)"), ("Einschub 2", ".2", "warning (2)")], r.Children(Root + ".2.1.3").Items.Select(b => (b.Name, b.Short, b.Text)));
        Assert.Equal(["eth0", "eth1"], r.Children("1.3.6.1.2.1.2.2.1.8").Items.Select(b => b.Name));
        // Nummern ohne Namen, die nur zu einer weiteren führen, zählen nicht als eigene Ebene.
        Assert.Equal([".4.7.1.0", ".4.7.2.0"], r.Children(r.Children("1.3.6.1.4.1.99999").Items is [{ Open: true } one] ? one.Oid : "1.3.6.1.4.1.99999").Items.Select(b => b.Short));
        Assert.Equal((15, 12), (r.Count, r.Named));
    }

    /// <summary>Jeder Wert ist im Baum genau einmal erreichbar, mit und ohne passende MIB.</summary>
    [Fact]
    public void Every_value_is_in_the_tree_once()
    {
        foreach (var index in new[] { Both, new MibIndex([]) })
        {
            var r = Reading(index);
            List<string> seen = [];
            void Walk(string? oid, int depth)
            {
                Assert.True(depth < 60);
                foreach (var b in r.Children(oid).Items) if (b.Open) Walk(b.Oid, depth + 1); else seen.Add(b.Oid);
            }
            Walk(null, 0);
            Assert.Equal(r.List().Select(b => b.Oid).Order(), seen.Order());
        }
    }

    [Fact]
    public void Search_finds_names_numbers_and_values()
    {
        var r = Reading(Both);
        Assert.Equal(["nasDiskState.2"], r.Search("diskstate warning").Items.Select(b => b.Name));
        Assert.Equal(2, r.Search("99999").Total);
        Assert.Equal("sysName", Assert.Single(r.Search("nas-01").Items).Name);
        Assert.Equal(0, r.Search("gibtesnicht").Total);
    }

    [Fact]
    public void Long_levels_come_in_parts()
    {
        var r = new SnmpReading(Enumerable.Range(1, 450).Select(i => V($"{Root}.2.1.3.{i}", "int", "1")), Both);
        Assert.Equal((200, 450), (r.Children(Root + ".2.1.3").Items.Count, r.Children(Root + ".2.1.3").Total));
        Assert.Equal("Zeile 401", r.Children(Root + ".2.1.3", 400).Items[0].Name);
        Assert.Equal("450 Zeilen", Assert.Single(r.Children(Root).Items).Text);
    }

    [Fact]
    public void Stored_values_survive_packing()
    {
        SnmpValueDto[] values = [V("1.3.6.1.2.1.1.5.0", "text", "ä\n;"), V(Root + ".1", "hex", "00FF")];
        Assert.Equal(values, SnmpReading.Unpack(SnmpReading.Pack(values)));
        Assert.Empty(SnmpReading.Unpack([1, 2, 3]));
    }

    // ---- Lesen am Gerät ----
    /// <summary>Kleines Gerät, das GETNEXT und GETBULK beantwortet.</summary>
    private sealed class Device : IDisposable
    {
        private readonly UdpClient _socket = new(new IPEndPoint(IPAddress.Loopback, 0));
        public IPEndPoint At => (IPEndPoint)_socket.Client.LocalEndPoint!;
        public Device(SortedList<ObjectIdentifier, ISnmpData> values, bool loop = false) => _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var asked = await _socket.ReceiveAsync();
                    if (MessageFactory.ParseMessages(asked.Buffer, new UserRegistry())[0] is not { } m) continue;
                    var pdu = m.Pdu();
                    var from = pdu.Variables[0].Id;
                    var many = pdu.TypeCode == SnmpType.GetBulkRequestPdu ? pdu.ErrorIndex.ToInt32() : 1;
                    var next = (loop ? values : values.Where(v => v.Key > from)).Take(many).Select(v => new Variable(v.Key, v.Value)).ToList();
                    if (pdu.TypeCode == SnmpType.GetRequestPdu) next = [new(from, values.TryGetValue(from, out var own) ? own : new NoSuchInstance())];
                    else if (next.Count < many) next.Add(new(next.Count > 0 ? next[^1].Id : from, new EndOfMibView()));
                    var answer = new ResponseMessage(m.RequestId(), m.Version, m.Community(), ErrorCode.NoError, 0, next);
                    await _socket.SendAsync(answer.ToBytes(), asked.RemoteEndPoint);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException) { }
        });
        public void Dispose() => _socket.Dispose();
    }

    private static SortedList<ObjectIdentifier, ISnmpData> Values(int vendor)
    {
        SortedList<ObjectIdentifier, ISnmpData> all = new() { [new("1.3.6.1.2.1.1.5.0")] = new OctetString("NAS-01"), [new("1.3.6.1.6.3.1.1.6.1.0")] = new Integer32(7) };
        for (var i = 1; i <= vendor; i++) all[new($"{Root}.5.{i}")] = new Integer32(i);
        return all;
    }

    private static async Task<List<SnmpValueDto>> ReadAsync(Device device, bool vendor)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        List<SnmpValueDto> all = [];
        await foreach (var v in new SnmpClient(device.At, Access(device.At.Port)).WalkAsync(vendor, limit.Token)) all.Add(v);
        return all;
    }

    private static SnmpAccess Access(int port) => new("2c", port, "public");

    [Fact]
    public async Task Walk_reads_everything_and_can_leave_out_the_vendor()
    {
        using var device = new Device(Values(57));
        Assert.Equal(59, (await ReadAsync(device, true)).Count);
        Assert.Equal(["NAS-01", "7"], (await ReadAsync(device, false)).Select(v => v.Value));
    }

    /// <summary>Eine SNMP-Vorlage liest nur ihre eigenen Nummern: einzelne Werte direkt, Spalten samt allem darunter.</summary>
    [Fact]
    public async Task Walk_can_read_only_some_numbers()
    {
        using var device = new Device(Values(57));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        List<SnmpValueDto> all = [];
        await foreach (var v in new SnmpClient(device.At, Access(device.At.Port), 500).WalkAsync(["1.3.6.1.2.1.1.5.0", "1.3.6.1.2.1.1.9.0", $"{Root}.5", $"{Root}.5.3", $"{Root}.6"], limit.Token)) all.Add(v);
        Assert.Equal(58, all.Count);
        Assert.Equal("NAS-01", all[0].Value);
    }

    /// <summary>Jeder weitere Versuch wartet länger als der davor.</summary>
    [Fact]
    public async Task Each_further_try_waits_longer()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var at = (IPEndPoint)silent.Client.LocalEndPoint!;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var failure = await Assert.ThrowsAsync<SnmpFailure>(() => new SnmpClient(at, Access(at.Port), 100, 2).CheckAsync(Limit()));
        Assert.StartsWith("Keine Antwort per SNMP.", failure.Message);
        Assert.InRange(watch.ElapsedMilliseconds, 550, 5000);
    }

    [Fact]
    public async Task Walk_stops_when_the_device_repeats_itself()
    {
        using var device = new Device(Values(57), loop: true);
        await Assert.ThrowsAsync<SnmpFailure>(() => ReadAsync(device, true));
    }

    [Fact]
    public async Task Walk_reports_in_parts_and_says_when_values_are_missing()
    {
        using var device = new Device(Values(1200));
        var walks = new Bastion.Agent.Discovery.SnmpWalks(Microsoft.Extensions.Logging.Abstractions.NullLogger<Bastion.Agent.Discovery.SnmpWalks>.Instance);
        List<SnmpWalkPart> parts = [];
        var done = new TaskCompletionSource();
        walks.Report = part => { parts.Add(part); if (part.Finished) done.TrySetResult(); return Task.FromResult(true); };
        var order = new SnmpWalkOrder(Guid.NewGuid(), Guid.NewGuid(), "127.0.0.1", Access(device.At.Port), 1100, true);
        var args = new Dictionary<string, string> { ["op"] = "start", ["order"] = System.Text.Json.JsonSerializer.Serialize(order) };
        Assert.True(walks.Action(args).Ok);
        Assert.False(walks.Action(args).Ok);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((1100, true, null), (parts.Sum(p => p.Values.Count), parts[^1].Limited, parts[^1].Error));
        Assert.True(parts.Count >= 3);
    }

    /// <summary>Gerät mit SNMP v3 ohne Anmeldung. Antwortet erst mit den genannten Berichten, danach mit dem Wert.</summary>
    private static async Task AnswerV3Async(UdpClient socket, params string[] reports)
    {
        var users = new UserRegistry();
        users.Add(new OctetString("lesen"), DefaultPrivacyProvider.DefaultPair);
        var engine = new OctetString([0x80, 0, 0, 1, 5, 1, 2, 3]);
        for (var n = 0; ; n++)
        {
            UdpReceiveResult asked;
            try { asked = await socket.ReceiveAsync(); }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException) { return; }
            var m = MessageFactory.ParseMessages(asked.Buffer, users)[0];
            Pdu pdu = n < reports.Length
                ? new ReportPdu(m.RequestId(), ErrorCode.NoError, 0, [new Variable(new ObjectIdentifier(reports[n]), new Counter32(1))])
                : new ResponsePdu(m.RequestId(), ErrorCode.NoError, 0, [new Variable(new ObjectIdentifier(SnmpClient.UpTime), new TimeTicks(500))]);
            var header = new Header(new Integer32(m.MessageId()), new Integer32(Messenger.MaxMessageSize), 0);
            var parameters = new SecurityParameters(engine, new Integer32(1), new Integer32(100), n < reports.Length ? OctetString.Empty : new OctetString("lesen"), OctetString.Empty, OctetString.Empty);
            var scope = new Scope(engine, OctetString.Empty, pdu);
            ISnmpMessage answer = n < reports.Length
                ? new ReportMessage(VersionCode.V3, header, parameters, scope, DefaultPrivacyProvider.DefaultPair, null)
                : new ResponseMessage(VersionCode.V3, header, parameters, scope, DefaultPrivacyProvider.DefaultPair, false, null);
            await socket.SendAsync(answer.ToBytes(), asked.RemoteEndPoint);
        }
    }

    // Der erste Bericht gehört zum Kennenlernen, der zweite beantwortet die eigentliche Anfrage.
    private const string UnknownEngine = "1.3.6.1.6.3.15.1.1.4.0", OldClock = "1.3.6.1.6.3.15.1.1.2.0";

    [Theory]
    [InlineData("1.3.6.1.6.3.15.1.1.3.0", "Benutzer")]
    [InlineData("1.3.6.1.6.3.15.1.1.5.0", "Anmeldung")]
    [InlineData("1.3.6.1.6.3.15.1.1.6.0", "Verschlüsselung")]
    public async Task A_v3_report_is_a_failure_and_says_why(string report, string reason)
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var at = (IPEndPoint)socket.Client.LocalEndPoint!;
        _ = AnswerV3Async(socket, UnknownEngine, report);
        var failure = await Assert.ThrowsAsync<SnmpFailure>(() => new SnmpClient(at, new("3", at.Port, User: "lesen")).CheckAsync(Limit()));
        Assert.Contains(reason, failure.Message);
    }

    [Fact]
    public async Task A_v3_report_about_the_clock_leads_to_a_second_try()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var at = (IPEndPoint)socket.Client.LocalEndPoint!;
        _ = AnswerV3Async(socket, UnknownEngine, OldClock);
        await new SnmpClient(at, new("3", at.Port, User: "lesen")).CheckAsync(Limit());
    }

    private static CancellationToken Limit() => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;
}
