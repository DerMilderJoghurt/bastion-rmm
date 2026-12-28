using Bastion.Server.Users;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Welches Recht ein Bereich, ein Formular oder eine Aktion am MikroTik braucht (ab 0.107.0).</summary>
public static class RosRights
{
    private static readonly HashSet<string> Connections = ["ppp-active", "hotspot-active", "ipsec", "sessions", "wifi-clients", "wireless-clients"];

    public static string Of(RosArea area) => area.Power ? area.Key is "users" or "user-groups" ? Permissions.MikroTikCommandUsers : Permissions.MikroTikCommandScripts
        : Connections.Contains(area.Key) ? Permissions.MikroTikManageRestart
        : area.Group switch
        {
            "Firewall" => Permissions.MikroTikManageFirewall,
            "WLAN" or "Bandbreite" or "Gäste" => Permissions.MikroTikManageWifi,
            _ => Permissions.MikroTikManageNetwork,
        };

    public static string OfForm(string? key) => key == "update" ? Permissions.MikroTikManageUpdate : Permissions.MikroTikManageNetwork;

    public static string Of(RosAction action) => action.Power ? Permissions.MikroTikCommandScripts : action.Key switch
    {
        "check-update" or "update" or "firmware" => Permissions.MikroTikManageUpdate,
        "static" or "renew" or "poe" or "flush-dns" => Permissions.MikroTikManageNetwork,
        "wifi-scan" or "wireless-scan" => Permissions.MikroTikManageWifi,
        _ => Permissions.MikroTikManageRestart,
    };
}
