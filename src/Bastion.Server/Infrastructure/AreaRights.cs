using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Infrastructure;

/// <summary>Welches Recht ein Bereich aus dem Reiter „System“ und dem Inventar braucht (ab 0.107.0). Vorher war es für alle dasselbe.</summary>
public static class AreaRights
{
    private static readonly Dictionary<string, string> Known = new()
    {
        [AgentActions.SystemShares] = Permissions.ServicesViewShares,
        [AgentActions.SystemPrinters] = Permissions.ServicesViewPrinters,
        [AgentActions.SystemCertificates] = Permissions.ServicesViewCertificates,
        [AgentActions.SystemDrivers] = Permissions.ServicesViewPeripherals,
        ["sys.attached"] = Permissions.ServicesViewPeripherals,
        ["sys.mobile"] = Permissions.ServicesViewPeripherals,
        ["sys.battery"] = Permissions.ServicesViewPeripherals,
        [AgentActions.SystemNetwork] = Permissions.ServicesViewPorts,
        [AgentActions.SystemPorts] = Permissions.ServicesViewPorts,
        ["sys.wifi"] = Permissions.ServicesViewPorts,
        ["sys.vpn"] = Permissions.ServicesViewPorts,
        [AgentActions.SystemSecurity] = Permissions.ServicesViewHardening,
        ["sys.secureboot"] = Permissions.ServicesViewHardening,
        ["sys.hardening"] = Permissions.ServicesViewHardening,
        ["sys.macsecurity"] = Permissions.ServicesViewHardening,
        ["sys.audit"] = Permissions.ServicesViewAudit,
        ["sys.sshkeys"] = Permissions.ServicesViewKeys,
        ["sys.macprofiles"] = Permissions.ServicesViewKeys,
        ["sys.privacy"] = Permissions.ServicesViewPrivacy,
        ["sys.profiles"] = Permissions.ServicesViewProfiles,
        ["sys.drives"] = Permissions.ServicesViewUserdata,
        ["sys.onedrive"] = Permissions.ServicesViewUserdata,
        ["sys.outlook"] = Permissions.ServicesViewUserdata,
        ["sys.entra"] = Permissions.ServicesViewCloud,
        ["sys.policies"] = Permissions.ServicesViewPolicies,
        ["sys.extensions"] = Permissions.ServicesViewApps,
        ["sys.storeapps"] = Permissions.ServicesViewApps,
        ["sys.office"] = Permissions.ServicesViewOffice,
        ["sys.remotetools"] = Permissions.ServicesViewRemotetools,
        ["sys.defaults"] = Permissions.ServicesViewDefaults,
        [PowerRules.Area] = Permissions.ServicesViewPower,
        [AvArea.Area] = Permissions.ServicesViewAntivirus,
        [DefenderExclusions.Area] = Permissions.ServicesViewDefender,
        [BackupAreas.Jobs] = Permissions.ServicesViewBackups,
        [BackupAreas.Runs] = Permissions.ServicesViewBackups,
        [BackupAreas.Space] = Permissions.ServicesViewBackups,
        [SystemAreas.HomeAssistantBackups] = Permissions.ServicesViewBackups,
    };

    /// <summary>Alles ohne eigenen Eintrag gehört zu „Übrige Bereiche des Systems ansehen“, auch Bereiche aus späteren Versionen.</summary>
    public static string For(string kind) => Known.GetValueOrDefault(kind, Permissions.ServicesViewOther);

    /// <summary>Darf jemand mit diesen Rechten den Bereich sehen? Der Stand des Virenscanners gehört auch zu den Einstellungen von Defender.</summary>
    public static bool May(string kind, Func<string, bool> may) => may(For(kind)) || kind == AvArea.Area && may(Permissions.ServicesViewDefender);
}
