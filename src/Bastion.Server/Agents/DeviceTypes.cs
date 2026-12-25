using Bastion.Server.Virtual;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Geräte mit Agent, die weder Server noch Arbeitsplatz sind (ab 0.82.1): Firewall, Router und NAS. Die Agents selbst melden dort „Server“.</summary>
public static class DeviceTypes
{
    public const string Nas = "NAS", Firewall = "Firewall", Router = "Router";
    // Auf diesen NAS läuft ein gewöhnliches Linux und damit der große Agent, erkennbar nur am Hersteller. Andere Geräte bauen sie nicht.
    private static readonly string[] NasMakers = ["Synology", "QNAP", "ASUSTOR", "TerraMaster", "UGREEN"];

    /// <summary>Eins der drei erkannten, ohne das von Hand gewählte „Netzwerkgerät“.</summary>
    public static bool IsNetwork(string? type) => type is Nas or Firewall or Router;

    /// <summary>Hat ein Netz nach außen und eins nach innen.</summary>
    public static bool IsRouter(string? system) => system is "opnsense" or "pfsense" or "openwrt";

    /// <summary>null = kein Netzwerkgerät, dann gilt, was der Agent meldet.</summary>
    public static string? Of(string? platform, string? system, SystemDetailsDto details) => system switch
    {
        "opnsense" or "pfsense" => Firewall,
        "openwrt" => Router,
        "synology" or "qnap" or "unraid" or "truenas" => Nas,
        // Eine VM auf einem NAS nennt es ebenfalls als Hersteller.
        _ => platform == "linux" && details.Manufacturer is { } maker && NasMakers.Any(m => maker.StartsWith(m, StringComparison.OrdinalIgnoreCase))
            && !MachineKind.Of(details.Virtualization, maker, details.Model).IsVirtual && details.Model?.Contains("Virtual", StringComparison.OrdinalIgnoreCase) != true ? Nas : null,
    };
}
