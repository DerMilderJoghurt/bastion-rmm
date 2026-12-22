using System.Net;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Netzverbindungen vom PC des Technikers (Programm „Bastion Connect“) über Server und Agent. Der PC beendet TCP und UDP
/// selbst, übertragen werden nur die Datenströme: Beim Kunden braucht es keinen Treiber und keine Route.
/// Rahmen: Typ (1 Byte), Nummer (u32, Little Endian), Nutzdaten. Gegenstück: src/Bastion.Connect/proto.go.
/// </summary>
public static class RemoteNetProtocol
{
    // PC → Agent
    /// <summary>Verbindung öffnen: u8 Protokoll (6 = TCP, 17 = UDP), 4 Bytes IPv4 (0.0.0.0 = das Gerät selbst), u16 Port (Big Endian).</summary>
    public const byte Open = 0xA0;
    public const byte ClientData = 0xA1;
    /// <summary>PC sendet nichts mehr (halb geschlossen).</summary>
    public const byte ClientEof = 0xA2;
    public const byte ClientClose = 0xA3;
    /// <summary>u32: So viele weitere Bytes darf die Gegenseite senden.</summary>
    public const byte ClientWindow = 0xA4;
    /// <summary>Ping: 4 Bytes IPv4 (0.0.0.0 = Gerät).</summary>
    public const byte Ping = 0xA5;
    /// <summary>Stand des Programms als JSON. Nur für den Server, der Agent bekommt ihn nicht.</summary>
    public const byte ClientState = 0xAF;

    // Agent → PC
    /// <summary>Erste Nachricht als JSON (<see cref="NetHello"/>).</summary>
    public const byte Hello = 0xB0;
    public const byte Opened = 0xB1;
    public const byte AgentData = 0xB2;
    public const byte AgentEof = 0xB3;
    /// <summary>Verbindung zu oder nicht zustande gekommen, optional mit Grund als Text.</summary>
    public const byte AgentClose = 0xB4;
    public const byte AgentWindow = 0xB5;
    public const byte Pong = 0xB6;

    // Server → PC
    /// <summary>Auftrag als JSON, kommt vor allem anderen.</summary>
    public const byte Config = 0xC0;

    public const byte Tcp = 6, Udp = 17;
    public const int ChunkSize = 32 * 1024;
    /// <summary>Fenster je TCP-Verbindung und Richtung. Genug für 100 MBit/s bei 80 ms Laufzeit.</summary>
    public const int Window = 1024 * 1024;
    public const int MaxFlows = 1024;

    public const string ScopeDevice = "device", ScopeNetwork = "network", ScopePort = "port:";

    public static bool IsFromClient(byte type) => type is >= Open and <= Ping;
}

/// <param name="Address">Eigene LAN-Adresse des Geräts.</param>
/// <param name="Networks">Netze hinter dem Agent in der Form 192.0.2.0/24, nur beim VPN ins Agent-Netzwerk.</param>
public sealed record NetHello(string? Address, IReadOnlyList<string> Networks);

/// <summary>IPv4-Netz mit Länge, z. B. 192.0.2.0/24.</summary>
public readonly record struct NetPrefix(uint Network, int Bits)
{
    private uint Mask => Bits == 0 ? 0 : uint.MaxValue << (32 - Bits);

    public static uint ToNumber(IPAddress ip) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.MapToIPv4().GetAddressBytes());
    public static NetPrefix Of(IPAddress ip, int bits) => new NetPrefix(ToNumber(ip), bits) is var p ? new(p.Network & p.Mask, bits) : default;

    /// <summary>Rechneradressen des Netzes, ohne Netz- und Broadcast-Adresse.</summary>
    public bool ContainsHost(IPAddress ip)
    {
        var n = ToNumber(ip);
        return (n & Mask) == Network && (Bits >= 31 || (n != Network && n != (Network | ~Mask)));
    }

    public override string ToString() => $"{Network >> 24}.{Network >> 16 & 255}.{Network >> 8 & 255}.{Network & 255}/{Bits}";
}
