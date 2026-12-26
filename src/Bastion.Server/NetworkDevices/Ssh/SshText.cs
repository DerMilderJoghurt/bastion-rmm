using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices;

/// <summary>Kleinigkeiten zum Auswerten von Befehlsausgaben.</summary>
internal static partial class SshText
{
    /// <summary>Bleibt nach einem Neustart gleich, anders als viele Nummern im Gerät. Der Agent rechnet bei seinen eigenen Schnittstellen genauso (FNV-1a).</summary>
    public static int Index(string name)
    {
        var h = 2166136261u;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(name)) h = (h ^ b) * 16777619u;
        return (int)(h & 0x7fffffff);
    }

    [GeneratedRegex(@"^[0-9a-f]{12}$", RegexOptions.IgnoreCase)] private static partial Regex Hex12();

    /// <summary>02:00:5E:10:00:01, egal ob das Gerät 0200.5e10.0001, 02-00-5e-10-00-01 oder 02005e-100001 schreibt.</summary>
    public static string? Mac(string? text)
    {
        var hex = (text ?? "").Trim().Replace(":", "").Replace("-", "").Replace(".", "");
        return Hex12().IsMatch(hex) && hex.Trim('0').Length > 0 ? string.Join(':', hex.ToUpperInvariant().Chunk(2).Select(c => new string(c))) : null;
    }

    public static long Long(string? text) => long.TryParse((text ?? "").Trim().Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    public static ulong? Count(string? text) => ulong.TryParse((text ?? "").Trim().Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
    public static double? Number(string? text) => double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    public static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');
    public static string[] Words(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    public static string? Found(Match m, int group = 1) => m.Success && m.Groups[group].Value.Trim() is { Length: > 0 } t ? t : null;
    public static string? First(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    [GeneratedRegex(@"(\d+)\s*(years?|weeks?|days?|hours?|minutes?|mins?|seconds?|secs?|[ywdhms])\b", RegexOptions.IgnoreCase)] private static partial Regex Spans();
    [GeneratedRegex(@"\b(\d+):(\d\d)(?::(\d\d))?\b")] private static partial Regex Clock();

    /// <summary>„1 year, 2 weeks, 3 days, 4 hours, 5 minutes“, „12d3h“ oder „5 days, 03:12:45“ in Sekunden.</summary>
    public static long? Uptime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        long total = 0;
        var any = false;
        foreach (Match m in Spans().Matches(text))
        {
            any = true;
            var unit = m.Groups[2].Value.ToLowerInvariant();
            total += Long(m.Groups[1].Value) * (unit[0] switch { 'y' => 31_536_000, 'w' => 604_800, 'd' => 86_400, 'h' => 3600, 's' => 1, _ => 60 });
        }
        if (Clock().Match(text) is { Success: true } c)
        {
            any = true;
            total += Long(c.Groups[1].Value) * 3600 + Long(c.Groups[2].Value) * 60 + (c.Groups[3].Success ? Long(c.Groups[3].Value) : 0);
        }
        return any ? total : null;
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*([GMK]?)(?:b(?:it)?(?:/s|ps)|bit/sec)?\b", RegexOptions.IgnoreCase)] private static partial Regex SpeedPattern();

    /// <summary>„1000Mbps“, „10 Gb/s“ oder „2500 Mbit/s“ in Bit pro Sekunde. Ohne Einheit sind es Mbit/s.</summary>
    public static long Speed(string? text)
    {
        if (SpeedPattern().Match(text ?? "") is not { Success: true } m || Number(m.Groups[1].Value) is not { } n) return 0;
        return (long)(n * (m.Groups[2].Value.ToUpperInvariant() switch { "G" => 1e9, "K" => 1e3, _ => 1e6 }));
    }

    public const int Ethernet = 6, Ppp = 23, Loopback = 24, Virtual = 53, Wifi = 71, Tunnel = 131, Vlan = 135, Bond = 161, Bridge = 209;

    public static SnmpInterfaceDto Port(string name, string? alias, int type, long speed, string? mac, bool enabled, string status, ulong? input, ulong? output,
        long inErrors = 0, long outErrors = 0, long inDrops = 0, long outDrops = 0, bool? duplex = null)
        => new(Index(name), name, string.IsNullOrWhiteSpace(alias) || alias == name ? null : alias.Trim(), type, status == "up" ? speed : 0, Mac(mac), enabled, status, input, output, true, inErrors, outErrors, inDrops, outDrops, status == "up" ? duplex : null);
}
