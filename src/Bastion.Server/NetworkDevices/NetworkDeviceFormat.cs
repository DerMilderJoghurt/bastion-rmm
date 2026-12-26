using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices;

/// <summary>Messwerte von Netzwerkgeräten in Worten.</summary>
public static partial class NetworkDeviceFormat
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static string Ms(double ms) => ms < 1 ? "unter 1 ms" : ms.ToString(ms < 10 ? "0.#" : "0", De) + " ms";

    /// <summary>Bit pro Sekunde, in Tausenderschritten wie auf Netzwerkgeräten üblich.</summary>
    public static string Rate(long bits) => bits switch
    {
        >= 1_000_000_000 => (bits / 1e9).ToString("0.##", De) + " Gbit/s",
        >= 1_000_000 => (bits / 1e6).ToString("0.#", De) + " Mbit/s",
        >= 1000 => (bits / 1e3).ToString("0", De) + " kbit/s",
        _ => bits + " bit/s",
    };

    public static string Duration(long seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.Days > 0 ? $"{t.Days} {(t.Days == 1 ? "Tag" : "Tage")}, {t.Hours} Std" : t.Hours > 0 ? $"{t.Hours} Std {t.Minutes} Min" : $"{t.Minutes} Min";
    }

    [GeneratedRegex(@"^\d+\.0?(\d+\.\d+)")] private static partial Regex FritzVersion();

    /// <summary>Die FRITZ!Box stellt ihrer Version die Nummer des Modells voran, zum Beispiel 154.08.02 für FRITZ!OS 8.02.</summary>
    public static string? Firmware(Tr064Dto? router)
        => router?.Firmware is { } version && router.Model?.Contains("FRITZ", StringComparison.OrdinalIgnoreCase) == true && FritzVersion().Match(version) is { Success: true } m ? $"FRITZ!OS {m.Groups[1].Value}" : router?.Firmware;

    /// <summary>Frequenz eines WLANs, wie der Router sie nennt (2400, 5000, 6000).</summary>
    public static string? Band(string? band) => band switch { "2400" => "2,4 GHz", "5000" => "5 GHz", "6000" => "6 GHz", _ => null };

    public static string Percent(double percent) => percent.ToString("0", De) + " %";
    public static string Celsius(double degrees) => degrees.ToString("0.#", De) + " °C";
    public static string Bytes(long bytes) => bytes >= 1L << 40 ? (bytes / (double)(1L << 40)).ToString("0.#", De) + " TB" : Pages.IndexModel.FormatBytes(bytes);

    public static string Watts(double watts) => watts.ToString("0.#", De) + " W";

    /// <summary>Zustand einer Schnittstelle: CSS-Klasse und Bezeichnung.</summary>
    public static (string Key, string Label) Status(SnmpInterfaceDto i) => !i.Enabled ? ("unknown", "Abgeschaltet") : i.Status switch
    {
        "up" => ("online", "Verbunden"),
        "down" or "lowerLayerDown" => ("offline", "Getrennt"),
        "notPresent" => ("unknown", "Nicht vorhanden"),
        "dormant" => ("unknown", "Wartet"),
        "testing" => ("unknown", "Im Test"),
        _ => ("unknown", "Unbekannt"),
    };

    /// <summary>Häufige Arten aus IANAifType.</summary>
    public static string InterfaceType(int type) => type switch
    {
        6 or 62 or 69 or 117 => "Ethernet",
        23 or 108 => "PPP",
        24 => "Loopback",
        53 => "Virtuell",
        71 => "WLAN",
        131 or 150 => "Tunnel",
        135 or 136 => "VLAN",
        161 => "Bündel (LAG)",
        209 => "Bridge",
        _ => $"Typ {type}",
    };
}
