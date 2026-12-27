using Bastion.Server.Data;
using Bastion.Server.Users;

namespace Bastion.Server.Remote;

/// <summary>Eine Funktion, die sich je Geräteart erlauben oder sperren lässt (ab 0.70.3).</summary>
/// <param name="Groups">Gerätearten, für die es sie gibt, siehe <see cref="RemoteFunctions.Groups"/>.</param>
public sealed record RemoteFunction(string Key, string Label, string Hint, string Area, string Groups, string Icon);

public static class RemoteFunctions
{
    public const string Remote = "remote", Background = "background", RustDesk = "rustdesk", Console = "console", Shell = "shell", Files = "files", Registry = "registry", Events = "events",
        Processes = "processes", Services = "services", Autostart = "autostart", Ssh = "ssh", Rdp = "rdp", Vpn = "vpn", Network = "vpnnet", Web = "web", Router = "router";

    public const char Workstation = 'w', Server = 's', AgentNetwork = 'a', NetworkDevice = 'n';
    public static readonly IReadOnlyList<(char Key, string Label)> Groups = [(Workstation, "Workstations und Macs"), (Server, "Server"), (AgentNetwork, "Netzwerkgeräte mit Agent"), (NetworkDevice, "Netzwerkgeräte")];

    private const string Control = "Fernsteuern", System = "Befehle, Dateien und System", Net = "Netzwerk";

    public static readonly IReadOnlyList<RemoteFunction> All =
    [
        new(Remote, "Fernwartung", "Bildschirm sehen und steuern", Control, "wsa", "M3 4h18v12H3zM8 20h8M12 16v4"),
        new(Background, "Hintergrundmodus", "Programme auf einer verborgenen Arbeitsfläche", Control, "wsa", "M3 4h12v9H3zM9 13v5h12V9h-6"),
        new(RustDesk, "RustDesk", "Öffnen und Passwort anzeigen. Wer das Passwort schon kennt, kommt weiter auf das Gerät.", Control, "wsa", "M3 4h18v12H3zM8 20h8M12 16v4M9 7.5L6.5 10 9 12.5M15 7.5l2.5 2.5-2.5 2.5"),
        new(Console, "Konsole virtueller Maschinen", "Hyper-V, Proxmox und Container", Control, "wsa", "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z"),
        new(Shell, "Terminal", "PowerShell, cmd und bash, auch als Benutzer, dazu KI-Befehle", System, "wsa", "M3 4h18v16H3zM7 9l3 3-3 3M12 15h5"),
        new(Files, "Dateibrowser", "Auch im Fenster der Fernwartung", System, "wsa", "M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"),
        new(Registry, "Registrierungs-Editor", "", System, "wsa", "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 16.5h7M16.5 13v7"),
        new(Events, "Ereignisanzeige", "", System, "wsa", "M4 4h16v16H4zM8 9h8M8 13h8M8 17h5"),
        new(Processes, "Taskmanager", "", System, "wsa", "M3 12h4l3-8 4 16 3-8h4"),
        new(Services, "Dienste", "", System, "wsa", "M4 5h16v6H4zM4 13h16v6H4zM8 8h.01M8 16h.01"),
        new(Autostart, "Autostart und Aufgaben", "", System, "wsa", "M12 7v5l3 3M12 21a9 9 0 1 1 0-18 9 9 0 0 1 0 18z"),
        new(Ssh, "SSH", "Über Bastion Connect", Net, "wsan", "M5 8l4 4-4 4M11 16h8"),
        new(Rdp, "RDP", "Über Bastion Connect", Net, "wsan", "M3 4h18v12H3zM8 20h8M10 8l4 2-4 2z"),
        new(Vpn, "VPN zum Gerät", "Alle Ports dieses Geräts", Net, "wsa", "M12 3l8 3v6c0 4.5-3.2 7.8-8 9-4.8-1.2-8-4.5-8-9V6z"),
        new(Network, "VPN ins Netz", "Zum Netz hinter dem Gerät, auch Netzwerkscan", Net, "wsan", "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4"),
        new(Web, "Weboberflächen im Netz", "Ohne VPN direkt im Browser, zum Beispiel Router und NAS", Net, "wsan", "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18"),
        new(Router, "Router und Firewalls steuern", "FRITZ!Box, MikroTik und OPNsense ändern und neu starten", Net, "san", "M4 14h16v5H4zM8 16.5h.01M12 16.5h.01M8 14V7M16 14V7"),
    ];

    /// <summary>Alle Schlüssel wie „w.shell“.</summary>
    public static readonly IReadOnlyList<string> Keys = [.. All.SelectMany(f => f.Groups.Select(g => Of(g, f.Key)))];
    private static readonly HashSet<string> Known = [.. Keys];
    public static bool IsKnown(string key) => Known.Contains(key);
    public static string Of(char group, string function) => $"{group}.{function}";
    public static RemoteFunction Find(string key) => All.First(f => f.Key == key);

    public static char GroupOf(AgentEntity agent) => agent.EffectiveDeviceType switch { "Server" => Server, NetworkDevices.NetworkDeviceKinds.AgentClass => AgentNetwork, _ => Workstation };
    /// <summary>Kunde, Standort und Zuweisung legen für alle Gerätearten fest.</summary>
    public const string AllGroups = "wsan";

    /// <summary>Die Funktion hinter einem Recht. SSH, RDP und VPN zum Gerät teilen sich eins, die unterscheidet <see cref="ForConnect"/>.</summary>
    public static string? For(string permission) => permission switch
    {
        Permissions.RemoteView or Permissions.RemoteControl => Remote,
        Permissions.RemoteBackground => Background,
        Permissions.RustDeskConnect or Permissions.RustDeskPasswords => RustDesk,
        Permissions.ProxmoxConsole or Permissions.HyperVConsole => Console,
        Permissions.RemoteShell or Permissions.CommandsRun or Permissions.CommandsScript => Shell,
        Permissions.FilesView or Permissions.FilesEdit or Permissions.FilesSession => Files,
        Permissions.RegistryView or Permissions.RegistryEdit => Registry,
        Permissions.EventsView => Events,
        Permissions.ProcessesView or Permissions.ProcessesKill => Processes,
        Permissions.ServicesView or Permissions.ServicesControl or Permissions.ServicesDelete => Services,
        Permissions.AutostartView or Permissions.AutostartEdit or Permissions.AutostartManage => Autostart,
        Permissions.VpnNetwork => Network,
        Permissions.RemoteTunnel => Web,
        Permissions.RoutersControl or Permissions.MikroTikManage or Permissions.MikroTikCommand or Permissions.OpnSenseManage => Router,
        _ => null,
    };

    /// <summary>Was eine Verbindung über Bastion Connect braucht. Der Port zählt mit, sonst ginge RDP über ein SSH-Fenster mit Port 3389.</summary>
    /// <param name="behind">Das Ziel steht im Netz hinter dem Gerät.</param>
    public static string[] ForConnect(string mode, int port, bool behind)
    {
        HashSet<string> needed = [mode switch { ConnectModes.Ssh => Ssh, ConnectModes.Rdp => Rdp, ConnectModes.Network => Network, _ => Vpn }];
        if (!ConnectModes.IsVpn(mode))
        {
            if (port == ConnectModes.DefaultPort(ConnectModes.Rdp)) needed.Add(Rdp);
            if (port == ConnectModes.DefaultPort(ConnectModes.Ssh)) needed.Add(Ssh);
            if (behind) needed.Add(Network);
        }
        return [.. needed];
    }
}
