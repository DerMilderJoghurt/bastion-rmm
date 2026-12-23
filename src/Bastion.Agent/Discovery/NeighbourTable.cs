using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;

namespace Bastion.Agent.Discovery;

/// <summary>IPv4-Nachbarn mit MAC-Adresse aus der ARP-Tabelle des Systems.</summary>
internal static partial class NeighbourTable
{
    public static async Task<IReadOnlyDictionary<IPAddress, string>> ReadAsync()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return Windows();
            if (OperatingSystem.IsLinux()) return ParseLinux(await File.ReadAllLinesAsync("/proc/net/arp"));
            var psi = new ProcessStartInfo("/usr/sbin/arp", "-an") { RedirectStandardOutput = true, UseShellExecute = false };
            using var p = Bastion.Agent.Actions.VerboseLog.Start(psi)!;
            var text = await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
            return ParseMac(text.Split('\n'));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or TimeoutException) { return new Dictionary<IPAddress, string>(); }
    }

    private static void Add(Dictionary<IPAddress, string> table, IPAddress ip, byte[] mac)
    {
        // Rundsendungen und Multicast sind keine Geräte.
        if (mac.Length == 6 && (mac[0] & 1) == 0 && NetworkCollector.FormatMac(new PhysicalAddress(mac)) is { } text) table[ip] = text;
    }

    /// <summary>„192.0.2.1  0x1  0x2  00:00:5e:00:53:01  *  eth0“; Bit 2 der zweiten Zahl heißt: Adresse bekannt.</summary>
    internal static IReadOnlyDictionary<IPAddress, string> ParseLinux(IEnumerable<string> lines)
    {
        var table = new Dictionary<IPAddress, string>();
        foreach (var line in lines)
            if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var ip, _, ['0', 'x', .. var flags], var mac, ..]
                && int.TryParse(flags, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var f) && (f & 2) != 0
                && IPAddress.TryParse(ip, out var address) && Bytes(mac) is { } bytes) Add(table, address, bytes);
        return table;
    }

    [GeneratedRegex(@"\((?<ip>[0-9.]+)\) at (?<mac>[0-9a-f:]+) on ")] private static partial Regex MacLine();

    /// <summary>„? (192.0.2.1) at 0:0:5e:0:53:1 on en0 ifscope [ethernet]“, führende Nullen fehlen.</summary>
    internal static IReadOnlyDictionary<IPAddress, string> ParseMac(IEnumerable<string> lines)
    {
        var table = new Dictionary<IPAddress, string>();
        foreach (var line in lines)
            if (MacLine().Match(line) is { Success: true } m && IPAddress.TryParse(m.Groups["ip"].Value, out var ip) && Bytes(m.Groups["mac"].Value) is { } bytes) Add(table, ip, bytes);
        return table;
    }

    private static byte[]? Bytes(string mac)
    {
        var parts = mac.Split(':');
        var bytes = new byte[6];
        if (parts.Length != 6) return null;
        for (var i = 0; i < 6; i++)
            if (!byte.TryParse(parts[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i])) return null;
        return bytes;
    }

    // MIB_IPNET_ROW2: SOCKADDR_INET (28), Index (4), LUID (8), MAC (32), Länge der MAC (4), Zustand (4), Flags (4), Zeit (4)
    private const int RowSize = 88, FirstRow = 8, AddressAt = 4, MacAt = 40, MacLengthAt = 72, StateAt = 76;
    private const ushort InterNetwork = 2;
    /// <summary>Darunter ist der Nachbar unerreichbar oder noch gar nicht gefunden.</summary>
    private const int FirstKnownState = 2;

    [LibraryImport("iphlpapi.dll")] private static partial int GetIpNetTable2(ushort family, out nint table);
    [LibraryImport("iphlpapi.dll")] private static partial void FreeMibTable(nint table);

    [SupportedOSPlatform("windows")]
    private static Dictionary<IPAddress, string> Windows()
    {
        if (GetIpNetTable2(InterNetwork, out var pointer) is var error and not 0) throw new Win32Exception(error);
        try
        {
            var table = new Dictionary<IPAddress, string>();
            var count = Marshal.ReadInt32(pointer);
            for (var i = 0; i < count; i++)
            {
                var row = pointer + FirstRow + i * RowSize;
                if (Marshal.ReadInt32(row, StateAt) < FirstKnownState || Marshal.ReadInt32(row, MacLengthAt) != 6) continue;
                var ip = new byte[4];
                var mac = new byte[6];
                Marshal.Copy(row + AddressAt, ip, 0, ip.Length);
                Marshal.Copy(row + MacAt, mac, 0, mac.Length);
                Add(table, new IPAddress(ip), mac);
            }
            return table;
        }
        finally { FreeMibTable(pointer); }
    }
}
