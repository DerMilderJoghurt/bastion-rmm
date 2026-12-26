using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <param name="Protocol">6 = TCP, 17 = UDP.</param>
public readonly record struct Flow(IPAddress Source, IPAddress Target, int SourcePort, int TargetPort, int Protocol, long Bytes);

/// <summary>
/// Liest NetFlow Version 5 und 9 und IPFIX. Bei 9 und IPFIX beschreibt der Router den Aufbau in eigenen Paketen, die er nur ab und zu schickt. Bis das erste da ist, bleiben seine Daten unlesbar.
/// </summary>
public sealed class FlowParser
{
    private readonly record struct Field(int Type, int Length);
    private readonly ConcurrentDictionary<(string From, uint Source, int Template), Field[]> _templates = new();

    // Nummern der Felder, bei NetFlow 9 und IPFIX dieselben
    private const int Bytes = 1, Protocol = 4, SourcePort = 7, Source4 = 8, TargetPort = 11, Target4 = 12, Source6 = 27, Target6 = 28, TotalBytes = 85, NatSource4 = 225, NatTarget4 = 226;

    /// <returns>Pakete, die nicht dazu passen, ergeben nichts.</returns>
    public IReadOnlyList<Flow> Read(string from, ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 16) return [];
        var flows = new List<Flow>();
        switch (U16(packet))
        {
            case 5: Five(packet, flows); break;
            case 9 when packet.Length >= 20: Sets(from, U32(packet[16..]), packet[20..], 0, flows); break;
            case 10: Sets(from, U32(packet[12..]), packet[16..Math.Clamp(U16(packet[2..]), 16, packet.Length)], 2, flows); break;
        }
        return flows;
    }

    private static void Five(ReadOnlySpan<byte> packet, List<Flow> flows)
    {
        int count = U16(packet[2..]);
        for (var i = 0; i < count && 24 + (i + 1) * 48 <= packet.Length; i++)
        {
            var r = packet.Slice(24 + i * 48, 48);
            flows.Add(new(new(r[..4]), new(r[4..8]), U16(r[32..]), U16(r[34..]), r[38], U32(r[20..])));
        }
    }

    /// <param name="templates">Nummer des Blocks mit dem Aufbau: 0 bei NetFlow 9, 2 bei IPFIX.</param>
    private void Sets(string from, uint source, ReadOnlySpan<byte> rest, int templates, List<Flow> flows)
    {
        while (rest.Length >= 4)
        {
            int id = U16(rest), length = U16(rest[2..]);
            if (length < 4 || length > rest.Length) return;
            var set = rest[4..length];
            rest = rest[length..];
            if (id == templates) Templates(from, source, set, templates == 2);
            else if (id >= 256 && _templates.TryGetValue((from, source, id), out var fields)) Data(set, fields, flows);
        }
    }

    private void Templates(string from, uint source, ReadOnlySpan<byte> set, bool ipfix)
    {
        while (set.Length >= 4)
        {
            int id = U16(set), count = U16(set[2..]);
            set = set[4..];
            if (id < 256 || count > 200) return;
            var fields = new Field[count];
            for (var i = 0; i < count; i++)
            {
                if (set.Length < 4) return;
                int type = U16(set), length = U16(set[2..]);
                set = set[4..];
                // Ein gesetztes oberstes Bit heißt: eigenes Feld eines Herstellers, vier Bytes mehr.
                if (ipfix && (type & 0x8000) != 0) { if (set.Length < 4) return; set = set[4..]; type = -1; }
                fields[i] = new(type, length);
            }
            if (fields.Sum(f => f.Length == 65535 ? 1 : f.Length) == 0 || _templates.Count > 5000) return;
            _templates[(from, source, id)] = fields;
        }
    }

    private static void Data(ReadOnlySpan<byte> set, Field[] fields, List<Flow> flows)
    {
        while (set.Length >= fields.Sum(f => f.Length == 65535 ? 1 : f.Length))
        {
            IPAddress? source = null, target = null, natSource = null, natTarget = null;
            int sourcePort = 0, targetPort = 0, protocol = 0;
            long bytes = 0;
            foreach (var (type, fixedLength) in fields)
            {
                var length = fixedLength;
                if (length == 65535)
                {
                    if (set.Length < 1) return;
                    length = set[0]; set = set[1..];
                    if (length == 255) { if (set.Length < 2) return; length = U16(set); set = set[2..]; }
                }
                if (set.Length < length) return;
                var v = set[..length];
                set = set[length..];
                switch (type)
                {
                    case Bytes or TotalBytes: bytes = Math.Max(bytes, (long)Math.Min(Number(v), long.MaxValue)); break;
                    case Protocol: protocol = (int)Number(v); break;
                    case SourcePort: sourcePort = (int)Number(v); break;
                    case TargetPort: targetPort = (int)Number(v); break;
                    case Source4 or Source6 when length is 4 or 16: source = new(v); break;
                    case Target4 or Target6 when length is 4 or 16: target = new(v); break;
                    case NatSource4 when length == 4: natSource = new(v); break;
                    case NatTarget4 when length == 4: natTarget = new(v); break;
                }
            }
            if (source is null || target is null) continue;
            // Antworten aus dem Internet gehen an die Adresse des Routers. Wer dahinter gemeint ist, steht erst nach NAT fest.
            if (!Inside(target) && natTarget is not null && Inside(natTarget)) target = natTarget;
            if (!Inside(source) && natSource is not null && Inside(natSource)) source = natSource;
            flows.Add(new(source, target, sourcePort, targetPort, protocol, bytes));
        }
    }

    /// <summary>Adresse aus einem privaten Netz oder an alle (Multicast, Broadcast), also kein Ziel im Internet.</summary>
    public static bool Inside(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var b = ip.GetAddressBytes();
        return b.Length == 4 ? b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 100 && b[1] is >= 64 and < 128 || b[0] == 169 && b[1] == 254 || b[0] >= 224 || b[0] is 0 or 127 : (b[0] & 0xFE) == 0xFC || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || IPAddress.IsLoopback(ip);
    }

    private static int U16(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt16BigEndian(b);
    private static uint U32(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32BigEndian(b);
    private static ulong Number(ReadOnlySpan<byte> b)
    {
        ulong n = 0;
        foreach (var x in b.Length > 8 ? b[^8..] : b) n = n << 8 | x;
        return n;
    }
}
