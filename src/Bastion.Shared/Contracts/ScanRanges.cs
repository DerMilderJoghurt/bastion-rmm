using System.Net;
using System.Net.Sockets;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Eigene IP-Bereiche für den Netzwerkscan: Netz (192.0.2.0/24), Bereich (192.0.2.10-50 oder 192.0.2.10-192.0.2.50) und einzelne
/// Adressen, getrennt durch Komma, Strichpunkt oder Zeilenumbruch. Server und Agent prüfen mit demselben Code.
/// </summary>
public static class ScanRanges
{
    /// <summary>Höchstens so viele Bereiche je Scan.</summary>
    public const int MaxRanges = 16;
    /// <summary>Höchstens so viele Adressen in allen Bereichen zusammen.</summary>
    public const int MaxAddresses = 2048;

    /// <param name="First">Erste Adresse, die durchsucht wird.</param>
    /// <param name="Text">Schreibweise für die Anzeige.</param>
    public readonly record struct Range(uint First, uint Last, string Text)
    {
        public long Count => (long)Last - First + 1;
        public IEnumerable<IPAddress> Hosts() { for (long n = First; n <= Last; n++) yield return NetPrefix.FromNumber((uint)n); }
    }

    /// <returns>Fehler ist ein Text für den Benutzer oder null.</returns>
    public static (IReadOnlyList<Range> Ranges, string? Error) Parse(string? text)
    {
        var parts = (text ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length > MaxRanges) return ([], $"Höchstens {MaxRanges} IP-Bereiche auf einmal.");
        var ranges = new List<Range>();
        foreach (var part in parts)
        {
            if (One(part) is not { } range) return ([], $"„{(part.Length > 40 ? part[..40] + "…" : part)}“ ist kein IP-Bereich. Möglich sind zum Beispiel 192.0.2.0/24, 192.0.2.10-50 oder 192.0.2.7.");
            if (!ranges.Contains(range)) ranges.Add(range);
        }
        var total = ranges.Sum(r => r.Count);
        return total > MaxAddresses ? ([], $"Das sind {total} Adressen. Möglich sind höchstens {MaxAddresses} auf einmal, das ist etwas weniger als acht Netze mit /24.") : (ranges, null);
    }

    private static Range? One(string part)
    {
        var slash = part.Split('/', StringSplitOptions.TrimEntries);
        if (slash.Length == 2)
        {
            if (Address(slash[0]) is not { } inside || !byte.TryParse(slash[1], out var bits) || bits is < 1 or > 32) return null;
            var net = NetPrefix.Of(inside, bits);
            // Netz- und Broadcast-Adresse sind keine Geräte.
            var (start, end) = bits >= 31 ? (0u, (uint)(32 - bits)) : (1u, (uint)((1L << (32 - bits)) - 2));
            return Make(net.Network + start, net.Network + end, net.ToString());
        }
        if (slash.Length != 1) return null;
        var ends = part.Split(['-', '–'], StringSplitOptions.TrimEntries);
        if (ends.Length > 2 || Address(ends[0]) is not { } from) return null;
        var first = NetPrefix.ToNumber(from);
        if (ends.Length == 1) return Make(first, first, from.ToString());
        uint last;
        if (byte.TryParse(ends[1], out var tail)) last = first & 0xFFFFFF00 | tail;
        else if (Address(ends[1]) is { } to) last = NetPrefix.ToNumber(to);
        else return null;
        return last < first ? null : Make(first, last, $"{from}-{((first ^ last) < 256 ? (last & 255).ToString() : NetPrefix.FromNumber(last))}");
    }

    /// <summary>0.x, 127.x und ab 224 (Multicast, reserviert) gehören zu keinem Gerät im Netz.</summary>
    private static Range? Make(uint first, uint last, string text)
        => first >> 24 == 0 || last >> 24 >= 224 || first >> 24 <= 127 && last >> 24 >= 127 ? null : new(first, last, text);

    /// <summary>Nur vollständige Adressen: „192.168.1“ würde sonst als 192.168.0.1 gelesen.</summary>
    private static IPAddress? Address(string text)
        => text.Count(c => c == '.') == 3 && IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork ? ip : null;
}
