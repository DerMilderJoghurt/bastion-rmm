using Bastion.Server.NetworkDevices.Vmware;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>
/// Welche Funktion welche Agent-Version braucht (ab 0.48.0). Server und Agent haben eigene Versionen, ein neuer Server
/// arbeitet also mit älteren Agents weiter. Kommt eine Funktion dazu, die der Agent können muss, gehört sie hierher.
/// </summary>
public static class AgentFeatures
{
    /// <param name="Label">Name für die Geräteseite.</param>
    /// <param name="Kinds">Aufträge aus <see cref="AgentActions"/>, die sie braucht; leer, wenn der Agent von sich aus meldet.</param>
    /// <param name="Ops">Nur diese Werte von „op“; null = alle.</param>
    /// <param name="Applies">Geräte, bei denen es die Funktion gibt; null = alle.</param>
    public sealed record Feature(string Label, string MinVersion, string[] Kinds, string[]? Ops = null, Func<AgentEntity, bool>? Applies = null);

    public const string SensorStateMinVersion = "0.83.0", RenameComputerMinVersion = "0.83.0", MoreAreasMinVersion = "0.83.0";
    /// <summary>Lädt PowerShell 7 und ffmpeg beim Hersteller und meldet, was auf dem Gerät liegt.</summary>
    public const string ToolSourceMinVersion = "0.84.0";
    /// <summary>Erkennt Container (LXC, Docker und andere) und die Plattform von VMs selbst.</summary>
    public const string VirtualKindMinVersion = "0.84.0";
    /// <summary>Reiht alle Installationen ein, wartet auf fremde und meldet die Warteschlange.</summary>
    public const string InstallQueueMinVersion = "0.84.0";
    /// <summary>„Neu installieren“, darüber oder nach einer Deinstallation.</summary>
    public const string ReinstallMinVersion = "0.84.0";
    /// <summary>Ganze Ordner im Dateibrowser hochladen.</summary>
    public const string FolderUploadMinVersion = "0.84.0", ExtraNetsMinVersion = "0.84.0", LiveSectionMinVersion = "0.84.0";
    /// <summary>Reiter „Virenscanner“ und Vorgaben für Windows Defender.</summary>
    public const string AntivirusMinVersion = "0.97.0";
    private static readonly HashSet<string> MoreAreas = [SystemAreas.RuntimeArea, SystemAreas.UsageArea, "sys.battery", "sys.secureboot", "sys.hardening", "sys.audit", "sys.privacy"];
    /// <summary>Ab diesem Agent gibt es den Bereich im Inventar.</summary>
    public static string AreaMinVersion(string kind) => MoreAreas.Contains(kind) ? MoreAreasMinVersion : kind == BackupAreas.Space ? VeeamSpaceMinVersion : ManageMinVersion;
    /// <summary>Liest die eigenen Schnittstellen mit ihren Zählern.</summary>
    public const string PortsMinVersion = "0.87.0";
    public const string SshMinVersion = "0.87.0", RestMinVersion = "0.87.0";
    /// <summary>Hat einen Wächter, der sich pausieren lässt und seine Eingriffe meldet.</summary>
    public const string GuardMinVersion = "0.88.0";
    /// <summary>OPNsense lesen und ändern (ab 0.85.0).</summary>
    public const string OpnManageMinVersion = "0.89.0";
    /// <summary>Führt Skripte aus und meldet die Ausgabe, wenn sie fertig sind (KI-Befehle).</summary>
    public const string ScriptsMinVersion = "0.93.0";
    /// <summary>Meldet Kategorien von Windows-Updates, schaltet die automatischen Updates aus und fragt vor einem Neustart den Benutzer.</summary>
    public const string PatchMinVersion = "0.94.0";
    /// <summary>Meldet nach der Deinstallation, dass der Agent weg ist oder was geblieben ist.</summary>
    public const string UninstallReportMinVersion = "0.95.0";
    /// <summary>Paketlisten aus APT und DNF, Kiosk, Parameter auch beim Aktualisieren und unter Linux, winget beim Benutzer mit erhöhten Rechten.</summary>
    public const string PackagesMinVersion = "0.96.0";
    /// <summary>Richtet eine fehlende Paketverwaltung vor der Installation selbst ein und prüft vor jedem Auftrag, ob sie aktuell ist.</summary>
    public const string PackageSetupMinVersion = "0.96.1";
    /// <summary>Neustart und Herunterfahren aus Jobs mit Rückfrage oder Vorwarnung, auch ohne Zwang und mit Abbrechen.</summary>
    public const string JobRestartMinVersion = "0.97.0";
    /// <summary>Bestätigt einen Neustart aus einem Job kurz nach dem Hochfahren. Vorher wartete die Meldung auf das erste vollständige Inventar.</summary>
    public const string RestartConfirmedMinVersion = "0.103.4";
    /// <summary>Eigene Pakete aus Bastion.</summary>
    public const string OwnPackagesMinVersion = "0.98.0";
    /// <summary>Weitere Backup-Programme, abbrechen, aufräumen und die Angaben für den Eintrag „Backup“. Welche davon ein Auftrag kann, steht in seiner Zeile, ältere Agents schicken sie einfach nicht mit.</summary>
    public const string BackupMinVersion = "0.99.0";
    /// <summary>Liest und ändert Active Directory, liest Gruppenrichtlinien samt Grund und Entra Connect.</summary>
    public const string AdMinVersion = "0.100.0";
    /// <summary>Liest und ändert Dienste im Reiter „Serverrollen“ wie DHCP, DNS und Dateiserver.</summary>
    public const string RolesMinVersion = "0.101.0";
    /// <summary>Reicht auch SOAP weiter, für ESXi und vCenter.</summary>
    public const string VmwareMinVersion = "0.102.0";
    /// <summary>DHCP, DNS, Dateiserver, Druckserver, Terminalserver, WSUS, Zertifizierungsstelle, Failover-Cluster und Hyper-V-Replikation. Ältere Agents melden diese Dienste nicht, dann fehlt nur der Eintrag.</summary>
    public const string MoreRolesMinVersion = "0.102.0";
    /// <summary>Karten „Agent-Status“ und „Neustart-Status“ einzeln live abfragen.</summary>
    public const string LiveStatusMinVersion = "0.103.0";
    /// <summary>Als eigenen Computer eintragen, am Gerät gefragt oder bei der Installation.</summary>
    public const string OwnComputerMinVersion = "0.104.0";
    public const string SnmpTrapsMinVersion = "0.105.0";

    /// <summary>Sperrt bei der Fernwartung Maus und Tastatur am Gerät. Der Mac kann es nicht verlässlich.</summary>
    public const string InputLockMinVersion = "0.107.0";
    /// <summary>Kennt beide Adressen des Servers, weicht aus und zieht um.</summary>
    public const string AddressesMinVersion = "0.107.0";
    /// <summary>Lässt sich ein neues Zertifikat vom Server nachweisen und bleibt so verbunden.</summary>
    public const string CertificateMinVersion = "0.108.0";
    /// <summary>Verschlüsselt die Fernwartung bis zum Browser, prüft dabei selbst die Verbote und zeigt am Gerät, dass aufgenommen wird.</summary>
    public const string RemoteSealMinVersion = "0.107.0";

    /// <summary>Skripte aus der Bibliothek mit Eingaben, PowerShell 7, 32 Bit oder als angemeldeter Benutzer.</summary>
    public const string LibraryScriptsMinVersion = "0.106.0";
    /// <summary>Liest nach einem Skript dessen Variablen aus, für Rückgaben und den Test im Editor.</summary>
    public const string ScriptVariablesMinVersion = "0.108.0";
    /// <summary>Bereich „Übersicht“ im Agent-Fenster.</summary>
    public const string WindowHomeMinVersion = "0.108.0";
    /// <summary>Knöpfe für freigegebene Workflows im Agent-Fenster.</summary>
    public const string UserActionsMinVersion = "0.106.0";
    /// <summary>Dateien und Werte der Registrierung für Bedingungen.</summary>
    public const string ConditionPathsMinVersion = "0.106.0";
    public const string SnmpWalkMoreMinVersion = "0.82.0", ChecksMinVersion = "0.81.0", LogPagesMinVersion = "0.74.0", ChatMinVersion = "0.74.0", ChatFilesMinVersion = "0.75.0", NoticeMinVersion = "0.75.0", AdminAccessMinVersion = "0.75.0", LocalGroupsMinVersion = "0.75.0", AllGroupsMinVersion = "0.76.0", FoldersMinVersion = "0.77.0", BrandingMinVersion = "0.77.0", SpeedTestStopMinVersion = "0.76.0", FieldScriptsMinVersion = "0.76.0", UpdateBatchMinVersion = "0.75.0", VulnFoldersMinVersion = "0.75.0", BackgroundMinVersion = "0.74.0", AdminAccountMinVersion = "0.74.0", VulnScanMinVersion = "0.73.0", ConnectMinVersion = "0.48.0", ConnectUnixMinVersion = "0.52.0", PublicIpMinVersion = "0.50.0", InterfaceMinVersion = "0.53.0", BitLockerMinVersion = "0.54.0", InterfaceTerminalMinVersion = "0.54.0", BitLockerControlMinVersion = "0.55.0", MacInventoryMinVersion = "0.56.0", InterfaceMacMinVersion = "0.60.0", InterfaceLinuxMinVersion = "0.61.0", RemoteUnixMinVersion = "0.61.0", PackageArgsMinVersion = "0.61.2", NetScanMinVersion = "0.61.2", NetScanRangesMinVersion = "0.61.3", VpnNamesMinVersion = "0.61.2", NetDeviceMinVersion = "0.62.0", NetControlMinVersion = "0.63.0", NetControlRangeMinVersion = "0.64.0", RejoinMinVersion = "0.65.0", UninstallQuestionMinVersion = "0.65.0", StorageMinVersion = "0.66.0", FirewallMinVersion = "0.66.0", MoreUpdatesMinVersion = "0.67.0", UpdateFailuresMinVersion = "0.67.1", RegistryUsersMinVersion = "0.68.0", GuestDetailMinVersion = "0.68.0", ExtensionsMinVersion = "0.69.0", PackageRepositoriesMinVersion = "0.70.0", AutostartMinVersion = "0.71.0", SpeedTestMinVersion = "0.72.0", TaskEditMinVersion = "0.72.0", InventoryIntervalMinVersion = "0.72.0", LogFileMinVersion = "0.72.0", AgentRestartMinVersion = "0.72.0", SystemMinVersion = "0.78.0", FlatpakMinVersion = "0.78.0", ToolRefreshMinVersion = "0.78.0", SnmpWalkMinVersion = "0.78.0", SessionsMinVersion = "0.78.0", ManageMinVersion = "0.79.0", VeeamSpaceMinVersion = "0.80.0", LogUploadMinVersion = "0.80.0", DefenderMinVersion = "0.80.0", GapsMinVersion = "0.80.1";

    /// <summary>Kann die Fernwartung den Bildschirm zeigen? Mac und Linux ab 0.65.0, Linux nur mit grafischer Oberfläche.</summary>
    public static bool HasRemoteDesktop(AgentEntity a)
        => Windows(a) || a.SmallJson is null && Supports(a.AgentVersion, RemoteUnixMinVersion) && (Mac(a) || Linux(a) && HasDesktop(a));

    /// <summary>Linux mit grafischer Oberfläche, so wie der Agent es ab 0.61.0 meldet.</summary>
    public static bool HasDesktop(AgentEntity a) => HealthStore.Parse(a.HealthJson)?.Desktop == true;

    private static bool Windows(AgentEntity a) => a.OsPlatform == "windows";
    private static bool Linux(AgentEntity a) => a.OsPlatform == "linux";
    private static bool Mac(AgentEntity a) => a.OsPlatform == "macos";
    private static bool Server(AgentEntity a) => a.EffectiveDeviceType == "Server";

    public static readonly IReadOnlyList<Feature> All =
    [
        new("Ereignisanzeige", "0.11.0", [AgentActions.EventLogs, AgentActions.Events], Applies: Windows),
        new("Registrierung", "0.11.0", [AgentActions.RegistryList, AgentActions.RegistrySet, AgentActions.RegistryDelete, AgentActions.RegistryCreateKey], Applies: Windows),
        new("Netzwerkverkehr und Schnittstellen", PortsMinVersion, [AgentActions.NetPorts], Applies: a => a.EffectiveDeviceType == NetworkDevices.NetworkDeviceKinds.AgentClass),
        new("Taskmanager", "0.18.0", [AgentActions.Processes, AgentActions.ProcessKill]),
        new("Dienste", "0.18.0", [AgentActions.Services, AgentActions.ServiceControl]),
        new("Software", "0.19.0", [AgentActions.Software, AgentActions.SoftwareUninstall]),
        new("Rollen und Features", "0.19.0", [AgentActions.Roles], Applies: Windows),
        new("Hyper-V", "0.19.0", [AgentActions.HyperVList, AgentActions.HyperVDetail, AgentActions.HyperVAction], Applies: a => Windows(a) && Server(a)),
        new("Benutzer verwalten", "0.20.0", [AgentActions.LocalUsers, AgentActions.LocalUserAction]),
        new("Updates", "0.20.0", [AgentActions.Updates, AgentActions.UpdateAction]),
        new("Benutzer löschen", "0.21.0", [AgentActions.LocalUserAction], ["delete"]),
        new("Software installieren", "0.22.0", [AgentActions.AppSearch]),
        new("Hyper-V-Konsole", "0.22.0", [AgentActions.HyperVConsole], Applies: a => Windows(a) && Server(a)),
        new("Docker und Proxmox", "0.22.0", [AgentActions.DockerList, AgentActions.DockerAction, AgentActions.DockerLogs,
            AgentActions.ProxmoxList, AgentActions.ProxmoxSnapshots, AgentActions.ProxmoxAction], Applies: Linux),
        new("Paketversion wählen", "0.23.0", [AgentActions.AppVersions]),
        new("Starttyp von Diensten", "0.46.0", [AgentActions.ServiceControl], ["starttype"]),
        new("Terminalserver", "0.46.0", [AgentActions.TerminalSessions, AgentActions.TerminalLogoff], Applies: a => Windows(a) && Server(a)),
        new("Gespeicherter Stand in allen Reitern", "0.46.0", []),
        new("Herunterfahren ankündigen", "0.47.0", [], Applies: a => Windows(a) || Linux(a)),
        new("SSH, RDP und VPN", ConnectMinVersion, [AgentActions.ConnectUnlink, AgentActions.ConnectOpen]),
        new("Als eigener Computer auswählen", OwnComputerMinVersion, [AgentActions.ConnectLink], Applies: a => !Windows(a) || !Server(a)),
        new("Öffentliche IP selbst ermitteln", PublicIpMinVersion, []),
        new("Eigenen PC für VPN selbst erkennen", "0.50.0", [], Applies: a => Windows(a) && !Server(a)),
        new("Agent-Fenster mit Symbol", InterfaceMinVersion, [], Applies: a => Windows(a) && a.Architecture == "x64"),
        new("Agent-Fenster in der Menüleiste", InterfaceMacMinVersion, [], Applies: Mac),
        new("Vollständige Übersicht auf dem Mac", InterfaceMacMinVersion, [], Applies: Mac),
        new("Virenschutz und BitLocker melden", BitLockerMinVersion, [], Applies: Windows),
        new("BitLocker steuern", BitLockerControlMinVersion, [AgentActions.BitLockerStatus, AgentActions.BitLockerAction], Applies: Windows),
        new("Dienste und Software auf dem Mac", MacInventoryMinVersion, [], Applies: Mac),
        new("Herunterfahren am Mac ankündigen", MacInventoryMinVersion, [], Applies: Mac),
        new("RustDesk einrichten", RustDesk.RustDeskPackages.AgentMinVersion, []),
        new("Fernwartung", RemoteUnixMinVersion, [], Applies: Mac),
        new("Fernwartung und Agent-Fenster (nur mit Desktop)", RemoteUnixMinVersion, [], Applies: Linux),
        new("Abfrage und Meldung bei der Fernwartung", RemoteUnixMinVersion, [], Applies: a => Windows(a) || Mac(a)),
        new("„Läuft“ bei jeder Inventarisierung", PackageArgsMinVersion, []),
        new("Neustart sicher vom Herunterfahren unterscheiden", PackageArgsMinVersion, [], Applies: a => Windows(a) || Mac(a)),
        new("Weitere Parameter für winget", PackageArgsMinVersion, [], Applies: Windows),
        new("Netzwerkscan", NetScanMinVersion, [AgentActions.NetScan]),
        new("Wächter, der den Agent am Laufen hält", GuardMinVersion, [AgentActions.GuardPause]),
        new("Netzwerkgeräte überwachen", NetDeviceMinVersion, [AgentActions.NetDevice]),
        new("Netzwerkgeräte per SSH auslesen", SshMinVersion, [AgentActions.Ssh]),
        new("MikroTik über REST und NetFlow", RestMinVersion, [AgentActions.Rest, AgentActions.Flow]),
        new("ESXi und vCenter abfragen", VmwareMinVersion, [AgentActions.Rest], [VimClient.Mark]),
        new("OPNsense ansehen und ändern (ab OPNsense 24.7)", OpnManageMinVersion, [AgentActions.OpnRead, AgentActions.OpnCall, AgentActions.OpnChange, AgentActions.OpnGuard], Applies: a => SmallAgents.SystemOf(a) == "opnsense"),
        new("Router über TR-064 steuern", NetControlMinVersion, [AgentActions.NetControl]),
        new("Portbereiche am Router freigeben", NetControlRangeMinVersion, []),
        new("Nach Neuinstallation wiedererkennen", RejoinMinVersion, [AgentActions.Rejoin]),
        new("Dateisuche, Aufräumen und schnelle Speicheranalyse", StorageMinVersion, []),
        new("Firewall ansehen und ändern", FirewallMinVersion, [AgentActions.Firewall, AgentActions.FirewallAction]),
        new("Patchmanagement für Windows-Updates", PatchMinVersion, [AgentActions.PatchState, AgentActions.PatchRestart], Applies: Windows),
        new("Neustart aus Jobs mit Rückfrage beim Benutzer", JobRestartMinVersion, [], Applies: Windows),
        new("Eigene Pakete installieren", OwnPackagesMinVersion, [AgentActions.OwnPackage], Applies: Windows),
        new("Kiosk mit freigegebenen Programmen", PackagesMinVersion, [], Applies: a => !Linux(a)),
        new("Übersicht im Agent-Fenster mit Ampel, Hinweisen und „Problem melden“", WindowHomeMinVersion, []),
        new("Knöpfe für Benutzer aus Workflows", UserActionsMinVersion, []),
        new("Bedingungen zu Dateien und zur Registrierung", ConditionPathsMinVersion, [AgentActions.ConditionPaths]),
        new("Paketlisten aus APT und DNF für den Katalog", PackagesMinVersion, [AgentActions.AppCatalog], Applies: a => Linux(a)),
        new("Weitere Paketquellen vor jedem Auftrag einrichten und aktualisieren", PackageSetupMinVersion, [], Applies: Windows),
        new("Office, Store, BIOS und Treiber aktualisieren", MoreUpdatesMinVersion, [AgentActions.UpdateAction], ["extra"], Windows),
        new("Einzelheiten zu Containern und Proxmox-Gästen", GuestDetailMinVersion, [AgentActions.DockerDetail, AgentActions.ProxmoxDetail], Applies: Linux),
        new("Flatpak und Snap installieren, Pakete aus der Software-Liste entfernen", FlatpakMinVersion, [], Applies: Linux),
        new("Snap, Flatpak, Docker-Images, Firmware und Dienste mit altem Stand prüfen", MoreUpdatesMinVersion, [], Applies: Linux),
        new("macOS, Apps ohne Homebrew und Microsoft-Programme prüfen", MoreUpdatesMinVersion, [], Applies: Mac),
        new("Fehlgeschlagene Updates mit Grund melden", UpdateFailuresMinVersion, []),
        new("Registrierung je Benutzer", RegistryUsersMinVersion, [], Applies: Windows),
        new("Paketquellen aus Erweiterungen", ExtensionsMinVersion, [], Applies: Windows),
        new("Chocolatey mit eigener Paketquelle", PackageRepositoriesMinVersion, [AgentActions.PackageTest], Applies: Windows),
        new("Autostart und geplante Aufgaben", AutostartMinVersion, [AgentActions.Autostart, AgentActions.AutostartAction]),
        new("Geplante Aufgaben anlegen und bearbeiten", TaskEditMinVersion, []),
        new("Schwachstellen-Scan mit Programmen ohne Installation", VulnScanMinVersion, [AgentActions.VulnScan]),
        new("Fortschritt beim Schwachstellen-Scan und Ordner auslassen", VulnFoldersMinVersion, []),
        new("Wechselnde Admin-Kennwörter", AdminAccountMinVersion, [AgentActions.AdminAccount]),
        new("Admin-Konto umbenennen, ausblenden und nur bei Bedarf einschalten", AdminAccessMinVersion, []),
        new("Weitere Quellen gesammelt aktualisieren, Programme dafür beenden und wieder starten", UpdateBatchMinVersion, []),
        new("Mitglieder der lokalen Gruppen festlegen", LocalGroupsMinVersion, [AgentActions.LocalGroups], Applies: Windows),
        new("Alle lokalen Gruppen anzeigen", AllGroupsMinVersion, [], Applies: a => Windows(a) || Linux(a) || Mac(a)),
        new("Ordner beim Schwachstellen-Scan am Gerät auswählen", FoldersMinVersion, [AgentActions.Folders]),
        new("Konten in lokale Gruppen aufnehmen und entfernen", FoldersMinVersion, [AgentActions.LocalGroups], ["member"]),
        new("Lokale Gruppen anlegen, umbenennen und löschen", ManageMinVersion, [AgentActions.LocalGroups], ["create", "edit", "delete"], Applies: a => Windows(a) || Linux(a) || Mac(a)),
        new("Dienste löschen und wiederherstellen", ManageMinVersion, [AgentActions.ServiceControl], ["inspect", "delete", "deleted", "restore"]),
        new("Registrierung durchsuchen, umbenennen, exportieren und Berechtigungen ansehen", ManageMinVersion, [AgentActions.RegistryTool], Applies: Windows),
        new("Dateibrowser in der Sitzung eines angemeldeten Benutzers", ManageMinVersion, [], Applies: Windows),
        new("Freigaben und Drucker ändern", ManageMinVersion, [AgentActions.SystemAction]),
        new("Energieeinstellungen ändern", ManageMinVersion, []),
        new("Datensicherung, OneDrive, Entra ID und weitere Bereiche im Inventar", ManageMinVersion, []),
        new("Datensicherungen von Proxmox, Synology, Cove, NAKIVO und Acronis, dazu abbrechen und aufräumen", BackupMinVersion, [], Applies: a => a.OsPlatform != "macos"),
        new("Platzwarnungen des Veeam Agent ansehen und ändern", VeeamSpaceMinVersion, [], Applies: Windows),
        new("Defender-Ausnahmen anlegen und entfernen", DefenderMinVersion, [], Applies: Windows),
        new("Virenscanner erkennen und steuern", AntivirusMinVersion, []),
        new("Benutzerprofile löschen und Standardprogramme vorgeben", ManageMinVersion, [], Applies: Windows),
        new("Cronjobs anlegen und bearbeiten", ManageMinVersion, [], Applies: a => Linux(a) || Mac(a)),
        new("Nach der Fernwartung sperren und die Dauer zeigen", FoldersMinVersion, [], Applies: a => Windows(a) || Mac(a) || HasRemoteDesktop(a)),
        new("Maus und Tastatur bei der Fernwartung sperren", InputLockMinVersion, [], Applies: a => Windows(a) || Linux(a) && HasRemoteDesktop(a)),
        new("Fernwartung Ende-zu-Ende verschlüsseln und aufnehmen", RemoteSealMinVersion, [], Applies: a => Windows(a) || Mac(a) || HasRemoteDesktop(a)),
        new("Zweite Adresse des Servers", AddressesMinVersion, []),
        new("Neues Zertifikat des Servers von selbst annehmen", CertificateMinVersion, []),
        new("Agent-Log auf dem Server, auch bei ausgeschaltetem Gerät", LogUploadMinVersion, []),
        new("Ausführliches Agent-Log", LogPagesMinVersion, [AgentActions.LogVerbose]),
        new("Chat mit Benutzern", ChatMinVersion, [AgentActions.ChatPeople]),
        new("Dateien und „schreibt gerade“ im Chat", ChatFilesMinVersion, []),
        new("Nachricht an Benutzer mit Auswahl, Rückmeldung und Antwort", NoticeMinVersion, [AgentActions.Notice]),
        new("Hintergrundmodus", BackgroundMinVersion, [AgentActions.BackgroundRun], Applies: Windows),
        new("Tools im Hintergrundmodus aktualisieren", ToolRefreshMinVersion, [AgentActions.BackgroundRefresh], Applies: Windows),
        new("Speedtest", SpeedTestMinVersion, [AgentActions.SpeedTest]),
        new("Speedtest abbrechen", SpeedTestStopMinVersion, [AgentActions.SpeedTest], ["stop"]),
        new("Eigene Felder per Skript füllen", FieldScriptsMinVersion, []),
        new("Deinstallation am Gerät melden", NetDeviceMinVersion, []),
        new("Namen aus dem Kundennetz im VPN", VpnNamesMinVersion, []),
        new("Fehlgeschlagene Dienste melden", BitLockerMinVersion, [], Applies: a => Windows(a) || Linux(a)),
        new("Alle SNMP-Werte von Netzwerkgeräten lesen", SnmpWalkMinVersion, [AgentActions.SnmpWalk]),
        new("Meldungen von Netzwerkgeräten empfangen (SNMP-Traps)", SnmpTrapsMinVersion, [AgentActions.SnmpTraps]),
        new("Computername ändern", RenameComputerMinVersion, [AgentActions.ComputerName]),
        new("Laufzeitumgebungen, Härtung, Akku und selten benutzte Programme im Inventar", MoreAreasMinVersion, []),
        new("Version der Sensoren melden", SensorStateMinVersion, []),
        new("Warteschlange für alle Installationen", InstallQueueMinVersion, [AgentActions.UpdateAction], ["appcancel"]),
        new("Weitere Netze im VPN ins Agent-Netzwerk", ExtraNetsMinVersion, [AgentActions.NetCheck]),
        new("Einzelne Karten am Gerät live abfragen", LiveSectionMinVersion, [AgentActions.InventorySection]),
        new("Agent-Status und Neustart-Status live abfragen", LiveStatusMinVersion, []),
        new("VMs und Container jede Minute abgleichen", ExtraNetsMinVersion, [], Applies: a => Windows(a) || Linux(a)),
        new("Ganze Ordner hochladen", FolderUploadMinVersion, []),
        new("Software neu installieren", ReinstallMinVersion, [AgentActions.UpdateAction], [Reinstall.Op]),
        new("PowerShell 7 und ffmpeg direkt vom Hersteller laden", ToolSourceMinVersion, [], Applies: Windows),
        new("Container und Art der virtuellen Maschine selbst erkennen", VirtualKindMinVersion, [], Applies: Linux),
        new("KI-Befehle", ScriptsMinVersion, [AgentActions.ScriptRun]),
        new("Skripte aus der Bibliothek mit Eingaben, PowerShell 7, 32 Bit oder als angemeldeter Benutzer", LibraryScriptsMinVersion, []),
        new("Rückgaben aus den Variablen eines Skripts", ScriptVariablesMinVersion, []),
        new("Active Directory und Entra Connect", AdMinVersion, [AgentActions.AdRead, AgentActions.AdAction, AgentActions.EntraAction], Applies: a => Windows(a) && Server(a)),
        new("Gruppenrichtlinien neu laden und den Grund sehen, warum eine nicht ankommt", AdMinVersion, [AgentActions.GpoRefresh], Applies: Windows),
        new("Checks", ChecksMinVersion, [AgentActions.Check]),
        new("Reiter „System“ und Inventar nur mit Änderungen", SystemMinVersion, [AgentActions.SystemList]),
        new("Serverrollen verwalten", RolesMinVersion, [AgentActions.RoleList, AgentActions.RoleAction], Applies: Server),
        new("DHCP und weitere Windows-Dienste unter „Serverrollen“", MoreRolesMinVersion, [], Applies: a => Windows(a) && Server(a)),
    ];

    /// <summary>Älteste Agent-Version, die den Auftrag versteht; null, wenn jeder Agent ihn kennt.</summary>
    public static string? MinVersionFor(string kind, IReadOnlyDictionary<string, string> args)
        => kind == AgentActions.PatchRestart && args.GetValueOrDefault("purpose") == "job" ? JobRestartMinVersion
            : kind == AgentActions.SystemAction && args.GetValueOrDefault("area") == AvArea.Area || kind == AgentActions.SystemList && args.GetValueOrDefault("kind") == AvArea.Area ? AntivirusMinVersion
            : All.Where(f => f.Kinds.Contains(kind) && (f.Ops is null || f.Ops.Contains(args.GetValueOrDefault("op"))))
            .Select(f => f.MinVersion).MaxBy(v => v, Comparer<string>.Create(UpdateSignature.CompareVersions));

    /// <summary>Älteste Agent-Version, die diese Karte einzeln abfragen kann, siehe <see cref="LiveSections"/>.</summary>
    public static string LiveSectionVersion(string section) => section == LiveSections.Status ? LiveStatusMinVersion : LiveSectionMinVersion;

    /// <summary>Unbekannte Versionen gelten als neu genug: Dann entscheidet der Agent selbst.</summary>
    public static bool Supports(string? agentVersion, string minVersion)
        => !UpdateSignature.IsValidVersion(agentVersion) || UpdateSignature.CompareVersions(agentVersion!, minVersion) >= 0;

    /// <summary>Funktionen, die es bei diesem Gerät gäbe, für die sein Agent aber zu alt ist.</summary>
    public static IReadOnlyList<Feature> MissingFor(AgentEntity agent)
        => All.Where(f => !Supports(agent.AgentVersion, f.MinVersion) && (f.Kinds.Length > 0 ? f.Kinds.Any(k => SmallAgents.Can(agent, k)) : agent.SmallJson is null) && (f.Applies?.Invoke(agent) ?? true)).ToList();
}
