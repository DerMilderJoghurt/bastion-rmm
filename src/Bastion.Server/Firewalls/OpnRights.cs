using Bastion.Server.Users;

namespace Bastion.Server.Firewalls;

/// <summary>Welches Recht ein Bereich oder Formular der OPNsense braucht (ab 0.107.0).</summary>
public static class OpnRights
{
    public static string Of(string? area) => area == OpnCatalog.Legacy ? Permissions.OpnSenseManageRules : ByGroup(OpnCatalog.Find(area)?.Group);

    public static string OfForm(string? key) => ByGroup(OpnCatalog.FindForm(key)?.Group);

    private static string ByGroup(string? group) => group switch
    {
        OpnCatalog.Firewall => Permissions.OpnSenseManageRules,
        OpnCatalog.Vpn => Permissions.OpnSenseManageVpn,
        OpnCatalog.Speed => Permissions.OpnSenseManageShaper,
        OpnCatalog.Guests => Permissions.OpnSenseManageGuests,
        _ => Permissions.OpnSenseManageNetwork,
    };
}
