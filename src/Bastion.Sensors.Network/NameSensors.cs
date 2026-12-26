using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Bastion.Sensors.Network;

/// <summary>Antwortet ein DNS-Server, und stimmt die Antwort?</summary>
public sealed class DnsSensor : ISensor
{
    public async Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct)
    {
        var (server, name) = (input.Text("address"), input.Text("name").TrimEnd('.'));
        var number = (ushort)Random.Shared.Next(ushort.MaxValue);
        if (Question(number, name) is not { } question) return new("Der gesuchte Name ist ungültig.", new Dictionary<string, double>(), SensorStatus.Unknown);
        if (await Net.ResolveAsync(server, ct) is { } address)
            for (var i = 0; i < 2; i++) // UDP darf einmal verloren gehen
            {
                using var udp = new UdpClient(address.AddressFamily);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(2500);
                var clock = Stopwatch.StartNew();
                try
                {
                    udp.Connect(address, 53);
                    await udp.SendAsync(question, limit.Token);
                    while (true)
                    {
                        var data = (await udp.ReceiveAsync(limit.Token)).Buffer;
                        if (data.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(data) == number && (data[2] & 0x80) != 0) return Judge(server, name, input.Text("expect"), data, Math.Round(clock.Elapsed.TotalMilliseconds, 2));
                    }
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { }
            }
        return Net.Bad($"Der DNS-Server {server} antwortet nicht");
    }

    internal static SensorReading Judge(string server, string name, string wanted, byte[] data, double took)
    {
        var values = new Dictionary<string, double> { ["time"] = took };
        var (code, found) = (data[3] & 0x0f, Addresses(data));
        if (code == 3) return Net.Bad($"Der DNS-Server {server} kennt {name} nicht", values);
        if (code != 0) return Net.Bad($"Der DNS-Server {server} meldet Fehler {code}", values);
        if (found.Count == 0) return Net.Bad($"Zu {name} gibt es keine Adresse", values);
        if (wanted.Length > 0 && !found.Contains(wanted)) return Net.Bad($"{name} führt zu {string.Join(", ", found)} statt {wanted}", values);
        return new($"{name} ist {found[0]}, {Net.N(took)} ms", values);
    }

    internal static byte[]? Question(ushort number, string name)
    {
        List<byte> m = [(byte)(number >> 8), (byte)number, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0]; // eine Frage, der Server soll selbst weiterfragen
        foreach (var label in name.Split('.'))
        {
            if (label.Length is 0 or > 63) return null;
            m.Add((byte)label.Length);
            m.AddRange(Encoding.ASCII.GetBytes(label));
        }
        m.AddRange([0, 0, 1, 0, 1]); // Art A, Internet
        return [.. m];
    }

    internal static List<string> Addresses(byte[] m)
    {
        int Skip(int at)
        {
            while (at < m.Length) { if (m[at] == 0) return at + 1; if (m[at] >= 0xc0) return at + 2; at += m[at] + 1; }
            return m.Length + 1;
        }
        List<string> list = [];
        if (m.Length < 12) return list;
        var pos = 12;
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(4)); i++) pos = Skip(pos) + 4;
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(6)); i++)
        {
            pos = Skip(pos);
            if (pos + 10 > m.Length) break;
            var (kind, size) = (BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(pos)), BinaryPrimitives.ReadUInt16BigEndian(m.AsSpan(pos + 8)));
            pos += 10;
            if (pos + size > m.Length) break;
            if (kind == 1 && size == 4) list.Add(new IPAddress(m.AsSpan(pos, 4)).ToString());
            pos += size;
        }
        return list;
    }
}

/// <summary>Antwortet im Netz ein DHCP-Server, und nur der richtige? Fragt nur nach Angeboten und nimmt keins an.</summary>
public sealed class DhcpSensor : ISensor
{
    public async Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct)
    {
        var wish = input.Text("interface");
        if (Card(wish) is not var (mac, own, spread))
            return wish.Length > 0 ? new($"Die Schnittstelle {wish} gibt es nicht oder sie hat keine Adresse.", new Dictionary<string, double>(), SensorStatus.Unknown) : Missing("Auf diesem Gerät gibt es kein Netz, in dem es nach DHCP suchen könnte.");
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.EnableBroadcast = true;
            // Unter Windows geht eine Nachricht an alle nur über die Karte, deren Adresse der Absender hat.
            socket.Bind(new IPEndPoint(OperatingSystem.IsWindows() ? own : IPAddress.Any, 68));
        }
        catch (SocketException) { return Missing("Den Port für DHCP benutzt auf diesem Gerät schon ein anderes Programm."); }
        var number = (uint)Random.Shared.NextInt64(uint.MaxValue);
        var message = Discover(number, mac);
        SortedSet<string> servers = new(StringComparer.Ordinal);
        var buffer = new byte[1500];
        for (var i = 0; i < 2 && servers.Count == 0; i++)
        {
            foreach (var to in new[] { IPAddress.Broadcast, spread })
                try { await socket.SendToAsync(message, new IPEndPoint(to, 67), ct); } catch (SocketException) { }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                while (true)
                {
                    var got = await socket.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), limit.Token);
                    if (Offer(buffer.AsSpan(0, got.ReceivedBytes), number) is { } server) servers.Add(server == "0.0.0.0" ? ((IPEndPoint)got.RemoteEndPoint).Address.ToString() : server);
                }
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { }
        }
        return Judge([.. servers], input.Text("servers"), input.Text("expect") != "false");
    }

    private static SensorReading Missing(string why) => new(why, new Dictionary<string, double>(), SensorStatus.NotAvailable);

    internal static SensorReading Judge(IReadOnlyList<string> servers, string allowed, bool expect)
    {
        var values = new Dictionary<string, double> { ["servers"] = servers.Count };
        var known = allowed.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (servers.Count == 0) return expect ? Net.Bad("Kein DHCP-Server antwortet", values) : new("Kein DHCP-Server im Netz", values);
        if (known.Length > 0 && servers.Except(known).ToList() is { Count: > 0 } strange) return Net.Bad($"Fremder DHCP-Server: {string.Join(", ", strange)}", values);
        if (known.Length == 0 && servers.Count > 1) return new($"Mehrere DHCP-Server im Netz: {string.Join(", ", servers)}", values, SensorStatus.Warning);
        return new($"DHCP-Server {string.Join(", ", servers)} antwortet", values);
    }

    /// <summary>Die genannte Schnittstelle, sonst die, über die das Gerät ins Internet geht.</summary>
    private static (byte[] Mac, IPAddress Own, IPAddress Spread)? Card(string name)
    {
        IPAddress? preferred = null;
        try
        {
            // Schickt nichts, fragt nur die Routen.
            using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            probe.Connect(IPAddress.Parse("192.0.2.1"), 9);
            preferred = (probe.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException) { }
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetPhysicalAddress().GetAddressBytes().Length == 6 && (name.Length == 0 || n.Name == name)))
            foreach (var a in card.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && (name.Length > 0 || a.Address.Equals(preferred))))
            {
                var (own, mask) = (a.Address.GetAddressBytes(), a.IPv4Mask.GetAddressBytes());
                return (card.GetPhysicalAddress().GetAddressBytes(), a.Address, new IPAddress(own.Zip(mask, (o, m) => (byte)(o | ~m)).ToArray()));
            }
        return null;
    }

    internal static byte[] Discover(uint number, byte[] mac)
    {
        var m = new byte[300];
        (m[0], m[1], m[2]) = (1, 1, 6);
        BinaryPrimitives.WriteUInt32BigEndian(m.AsSpan(4), number);
        m[10] = 0x80; // Antwort bitte an alle, das Gerät nimmt die Adresse ja nicht an
        mac.CopyTo(m, 28);
        new byte[] { 99, 130, 83, 99, 53, 1, 1, 55, 3, 1, 3, 6, 255 }.CopyTo(m, 236);
        return m;
    }

    /// <summary>Server hinter einem Angebot, null = etwas anderes.</summary>
    internal static string? Offer(ReadOnlySpan<byte> m, uint number)
    {
        if (m.Length < 244 || m[0] != 2 || BinaryPrimitives.ReadUInt32BigEndian(m[4..]) != number) return null;
        var (server, offer) = ("0.0.0.0", false);
        for (var i = 240; i + 1 < m.Length && m[i] != 255;)
        {
            if (m[i] == 0) { i++; continue; }
            var size = m[i + 1];
            if (i + 2 + size > m.Length) break;
            var value = m.Slice(i + 2, size);
            if (m[i] == 53 && size == 1) offer = value[0] == 2;
            if (m[i] == 54 && size == 4) server = new IPAddress(value).ToString();
            i += 2 + size;
        }
        return offer ? server : null;
    }
}
