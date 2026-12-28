namespace Bastion.Server.Users;

/// <summary>Ein Recht, wie es in der Oberfläche erscheint.</summary>
/// <param name="CustomerScoped">Lässt sich auf einzelne Kunden beschränken.</param>
/// <param name="Implies">Rechte, die automatisch mit gelten (z. B. „Bearbeiten“ schließt „Ansehen“ ein).</param>
public sealed record PermissionInfo(string Key, string Area, string Label, string Description, bool CustomerScoped, string[] Implies);

/// <summary>Alle Rechte von Bastion. Neue Funktionen bekommen hier ihren Eintrag.</summary>
public static class Permissions
{
    /// <summary>Vollzugriff: alle Rechte, auch künftige. Nur für alle Kunden.</summary>
    public const string FullAccess = "*";

    public const string DevicesView = "devices.view";
    public const string DevicesEdit = "devices.edit";
    public const string DevicesRemove = "devices.remove";
    public const string AgentsUninstall = "agents.uninstall";
    public const string DevicesInventory = "devices.inventory";
    public const string DevicesPower = "devices.power";
    public const string DevicesComputerName = "devices.computername";
    public const string DevicesMessage = "devices.message";
    public const string DevicesConfigure = "devices.configure";
    public const string DevicesMaintenance = "devices.maintenance";
    public const string AgentsUpdate = "agents.update";
    /// <summary>Pakete hochladen und freigeben. Alle Agents führen sie als SYSTEM bzw. root aus.</summary>
    public const string AgentsRelease = "agents.release";
    public const string AgentsLog = "agents.log";
    public const string DevicesSpeedTest = "devices.speedtest";
    public const string BitLockerView = "bitlocker.view";
    public const string BitLockerManage = "bitlocker.manage";
    public const string ConfigBackup = "configbackup";
    public const string RustDeskConnect = "rustdesk.connect";
    public const string RustDeskManage = "rustdesk.manage";
    public const string RustDeskPasswords = "rustdesk.passwords";
    public const string RemoteView = "remote.view";
    public const string RemoteControl = "remote.control";
    public const string RemoteBackground = "remote.background";
    public const string RemoteShell = "remote.shell";
    /// <summary>KI-Befehle ansehen und auf Geräten starten (ab 0.96.0).</summary>
    public const string CommandsRun = "commands.run";
    /// <summary>Über die API oder den MCP-Server eigene Skripte vorschlagen und nach Bestätigung ausführen.</summary>
    public const string CommandsScript = "commands.script";
    public const string CommandsManage = "commands.manage";
    public const string FilesView = "files.view";
    public const string FilesEdit = "files.edit";
    public const string FilesSession = "files.session";
    public const string RemoteTunnel = "remote.tunnel";
    public const string VpnDevice = "vpn.device";
    public const string VpnNetwork = "vpn.network";
    /// <summary>Weitere Netze eintragen, die ein Gerät erreicht (ab 0.80.0). Beim Kunden und Standort braucht es zusätzlich <see cref="CustomersEdit"/>.</summary>
    public const string NetworksEdit = "networks.edit";
    public const string RoutersControl = "routers.control";
    public const string MikroTikManage = "mikrotik.manage";
    public const string MikroTikCommand = "mikrotik.command";
    public const string OpnSenseManage = "opnsense.manage";
    public const string EventsView = "events.view";
    public const string RegistryView = "registry.view";
    public const string RegistryEdit = "registry.edit";
    public const string ProcessesView = "processes.view";
    public const string ProcessesKill = "processes.kill";
    public const string ServicesView = "services.view";
    public const string ServicesControl = "services.control";
    public const string ServicesDelete = "services.delete";
    public const string SharesManage = "shares.manage";
    public const string PrintersManage = "printers.manage";
    public const string ProfilesDelete = "profiles.delete";
    public const string BackupStart = "backup.start";
    public const string BackupWarnings = "backup.warnings";
    public const string DefenderManage = "defender.manage";
    public const string DefaultAppsManage = "defaultapps.manage";
    public const string PowerManage = "power.manage";
    public const string AutostartView = "autostart.view";
    public const string AutostartManage = "autostart.manage";
    public const string AutostartEdit = "autostart.edit";
    public const string FirewallView = "firewall.view";
    public const string FirewallManage = "firewall.manage";
    public const string VulnerabilitiesView = "vulnerabilities.view";
    public const string VulnerabilitiesManage = "vulnerabilities.manage";
    public const string ChecksView = "checks.view";
    public const string ChecksEdit = "checks.edit";
    public const string SoftwareView = "software.view";
    public const string SoftwareUninstall = "software.uninstall";
    public const string SoftwareInstall = "software.install";
    public const string RolesView = "roles.view";
    public const string HyperVView = "hyperv.view";
    public const string HyperVControl = "hyperv.control";
    public const string HyperVCheckpoints = "hyperv.checkpoints";
    public const string HyperVConsole = "hyperv.console";
    public const string TerminalView = "terminal.view";
    public const string TerminalLogoff = "terminal.logoff";
    public const string DockerView = "docker.view";
    public const string DockerControl = "docker.control";
    public const string ProxmoxView = "proxmox.view";
    public const string ProxmoxControl = "proxmox.control";
    public const string ProxmoxSnapshots = "proxmox.snapshots";
    public const string ProxmoxConsole = "proxmox.console";
    public const string LocalUsersView = "localusers.view";
    public const string LocalUsersPassword = "localusers.password";
    public const string LocalUsersManage = "localusers.manage";
    public const string AdminPasswordsView = "adminpasswords.view";
    public const string AdminPasswordsRotate = "adminpasswords.rotate";
    public const string LocalGroupsManage = "localgroups.manage";
    public const string ChatView = "chat.view";
    public const string ChatWrite = "chat.write";
    public const string UpdatesView = "updates.view";
    public const string UpdatesInstall = "updates.install";
    public const string PatchingManage = "patching.manage";
    public const string CustomersView = "customers.view";
    public const string CustomersEdit = "customers.edit";
    public const string CustomersCreate = "customers.create";
    public const string CustomersDelete = "customers.delete";
    public const string CustomersSetup = "customers.setup";
    public const string TokensView = "tokens.view";
    public const string TokensRenew = "tokens.renew";
    public const string UsersView = "users.view";
    public const string UsersManage = "users.manage";
    public const string AuditView = "audit.view";
    /// <summary>Fehler-Protokoll des Servers unter „Über …“ (ab 0.98.0).</summary>
    public const string ErrorsView = "errors.view";
    /// <summary>Kommt dem Vollzugriff gleich: Wer eine Sicherung einspielt, bestimmt damit auch alle Benutzer und Rechte.</summary>
    public const string SystemMaintain = "system.maintain";
    /// <summary>Wer das hat, kann jede Rolle weitergeben, die er selbst abdeckt.</summary>
    public const string ApiManage = "api.manage";
    public const string AssignmentsView = "assignments.view";
    public const string AssignmentsEdit = "assignments.edit";
    public const string SettingsManage = "settings.manage";
    /// <summary>Skripte an eigenen Feldern: Sie laufen auf allen passenden Geräten als SYSTEM bzw. root.</summary>
    public const string CustomFieldsScripts = "customfields.scripts";
    public const string TagsManage = "tags.manage";
    public const string CustomFieldsManage = "customfields.manage";

    public static readonly IReadOnlyList<PermissionInfo> All =
    [
        new(DevicesView, "Geräte", "Geräte ansehen", "Geräteliste, Geräteseite, Inventar und Verfügbarkeit.", true, []),
        new(DevicesEdit, "Geräte", "Geräte bearbeiten", "Standort ändern, Notizen und Tags pflegen.", true, [DevicesView]),
        new(DevicesRemove, "Geräte", "Geräte entfernen", "Gerät aus Bastion löschen (Agent bleibt installiert).", true, [DevicesView]),
        new(AgentsUninstall, "Geräte", "Agent deinstallieren", "Beim Entfernen den Agent vom Gerät löschen lassen.", true, [DevicesRemove, DevicesView]),
        new(DevicesInventory, "Geräte", "Inventar anfordern", "„Jetzt inventarisieren“: Agent meldet Inventar sofort neu.", true, [DevicesView]),
        new(DevicesPower, "Geräte", "Neustarten und Herunterfahren", "Sofort oder geplant neu starten, herunterfahren, per Wake-on-LAN wecken.", true, [DevicesView]),
        new(DevicesComputerName, "Geräte", "Computername ändern", "Den Namen im Betriebssystem des Geräts ändern. Freigaben, Verknüpfungen und die Domäne hängen daran. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(DevicesMessage, "Geräte", "Benachrichtigung senden", "Nachricht auf dem Bildschirm der angemeldeten Benutzer anzeigen.", true, [DevicesView]),
        new(DevicesConfigure, "Geräte", "Geräteeinstellungen ändern", "Gerätetyp und Zeitzone des Geräts festlegen.", true, [DevicesView]),
        new(DevicesMaintenance, "Geräte", "Wartungsmodus", "Wartungsmodus ein- und ausschalten.", true, [DevicesView]),
        new(AgentsUpdate, "Geräte", "Agent aktualisieren", "Agent sofort auf die freigegebene Version bringen.", true, [DevicesView]),
        new(AgentsLog, "Geräte", "Agent-Log abrufen", "Die letzten Log-Zeilen des Agents ansehen und herunterladen.", true, [DevicesView]),
        new(DevicesSpeedTest, "Geräte", "Speedtest", "Geschwindigkeit der Internetverbindung vom Gerät aus messen und frühere Ergebnisse ansehen. Lastet die Leitung kurz aus und verbraucht Daten. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(BitLockerView, "Geräte", "BitLocker-Schlüssel ansehen", "Wiederherstellungsschlüssel der Laufwerke anzeigen und kopieren. Damit lässt sich ein verschlüsseltes Laufwerk öffnen, deshalb hat es nach dem Update nur der Vollzugriff.", true, [DevicesView]),
        new(ConfigBackup, "Geräte", "Firewall-Einstellungen sichern", "Einstellungen von OPNsense, pfSense und MikroTik sichern, herunterladen, zurückspielen und Sicherungen löschen. Sie enthalten Kennwörter und private Schlüssel, deshalb hat es nach dem Update nur der Vollzugriff.", true, [DevicesView]),
        new(BitLockerManage, "Geräte", "BitLocker steuern", "Laufwerke verschlüsseln und entschlüsseln, den Schutz anhalten und fortsetzen. Zeigt keine Schlüssel. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(RemoteView, "Fernzugriff", "Bildschirm ansehen", "Fernwartung starten, nur zusehen.", true, [DevicesView]),
        new(RemoteControl, "Fernzugriff", "Gerät steuern", "Fernwartung mit Maus, Tastatur und Strg+Alt+Entf.", true, [RemoteView, DevicesView]),
        new(RustDeskConnect, "Fernzugriff", "Mit RustDesk verbinden", "Gerät mit RustDesk sehen und steuern. Bei unbeaufsichtigtem Zugriff bekommt der Benutzer dafür das Passwort des Geräts. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(RustDeskManage, "Fernzugriff", "RustDesk am Gerät einstellen", "RustDesk installieren und entfernen, Abfrage oder unbeaufsichtigten Zugriff für ein Gerät festlegen und ein schon vorhandenes RustDesk übernehmen. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(RustDeskPasswords, "Fernzugriff", "RustDesk-Passwörter ansehen", "Übersicht aller RustDesk-IDs im Inventar, Passwörter einzeln anzeigen und kopieren. Damit lässt sich ein Gerät auch ohne Bastion steuern, deshalb hat es nach dem Update nur der Vollzugriff.", true, [DevicesView]),
        new(RemoteBackground, "Fernzugriff", "Hintergrundmodus", "Programme als SYSTEM auf einer verborgenen Arbeitsfläche starten und bedienen, der Benutzer am Gerät sieht davon nichts. Gibt volle Kontrolle über das Gerät. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(RemoteShell, "Fernzugriff", "Remote-Shell", "PowerShell, cmd oder bash auf dem Gerät als SYSTEM bzw. root. Gibt volle Kontrolle über das Gerät.", true, [DevicesView]),
        new(FilesView, "Fernzugriff", "Dateien ansehen", "Dateibrowser öffnen, Ordner durchsuchen und Dateien herunterladen.", true, [DevicesView]),
        new(FilesEdit, "Fernzugriff", "Dateien bearbeiten", "Dateien hochladen, Ordner anlegen, umbenennen und löschen.", true, [FilesView, DevicesView]),
        new(FilesSession, "Fernzugriff", "Dateien als angemeldeter Benutzer", "Den Dateibrowser unter Windows mit den Rechten eines angemeldeten Benutzers öffnen, samt seinen Netzlaufwerken. Nach dem Update nur im Vollzugriff enthalten.", true, [FilesView, DevicesView]),
        new(VpnDevice, "Fernzugriff", "SSH, RDP und VPN zum Gerät", "Vom eigenen PC aus alle Ports des Geräts erreichen, mit dem Programm Bastion Connect.", true, [DevicesView]),
        new(VpnNetwork, "Fernzugriff", "VPN ins Agent-Netzwerk und Netzwerkscan", "Vom eigenen PC aus alle Geräte im Netz des Agents erreichen, auch solche ohne Agent, und das Netz danach durchsuchen (Netzwerkscan).", true, [DevicesView, VpnDevice]),
        new(NetworksEdit, "Fernzugriff", "Weitere Netze eintragen", "Netze festlegen, die über das VPN ins Agent-Netzwerk zusätzlich erreichbar sind. Bei Kunden und Standorten braucht es dazu das Recht „Kunden bearbeiten“. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(RemoteTunnel, "Fernzugriff", "URL im Agentennetz öffnen", "Webseiten von Geräten im Netz des Agents (Router, Drucker, NAS) über den Agent im Browser öffnen.", true, [DevicesView]),
        new(RoutersControl, "Fernzugriff", "Router steuern", "FRITZ!Box und andere Router über TR-064 steuern: neu starten, Internet neu verbinden, WLAN und Steckdosen schalten, Geräte wecken und sperren, Updates installieren, Portfreigaben ändern, Einstellungen sichern. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(MikroTikManage, "Fernzugriff", "MikroTik ändern", "Einstellungen von MikroTik-Routern ändern: Firewall, Netze, DHCP, VPN, WLAN, Bandbreite und Gäste. Dazu neu starten, aktualisieren und Verbindungen trennen. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(MikroTikCommand, "Fernzugriff", "MikroTik: Befehle, Skripte und Benutzer", "Eigene Befehle an MikroTik-Router senden, Vorlagen anwenden, Skripte, Zeitpläne und Benutzer am Router ändern. Gibt volle Kontrolle über den Router. Nach dem Update nur im Vollzugriff enthalten.", true, [MikroTikManage, DevicesView]),
        new(OpnSenseManage, "Fernzugriff", "OPNsense ändern", "Einstellungen von OPNsense-Firewalls ändern: Regeln, NAT, Aliase, Netze, DHCP, DNS, VPN, Bandbreite und Gäste. Dazu Vorlagen anwenden und Gutscheine erstellen. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(EventsView, "Fernzugriff", "Ereignisanzeige", "Ereignisprotokolle von Windows und Protokolle von Home Assistant lesen.", true, [DevicesView]),
        new(RegistryView, "Fernzugriff", "Registrierung ansehen", "Registrierungs-Editor öffnen, Schlüssel und Werte lesen.", true, [DevicesView]),
        new(RegistryEdit, "Fernzugriff", "Registrierung bearbeiten", "Werte und Schlüssel anlegen, ändern und löschen.", true, [RegistryView, DevicesView]),
        new(ProcessesView, "Taskmanager & Dienste", "Taskmanager ansehen", "Laufende Prozesse und die Auslastung des Geräts live ansehen.", true, [DevicesView]),
        new(ProcessesKill, "Taskmanager & Dienste", "Prozesse beenden", "Prozesse im Taskmanager beenden.", true, [ProcessesView, DevicesView]),
        new(ServicesView, "Taskmanager & Dienste", "Dienste ansehen", "Dienste mit Status und Starttyp ansehen.", true, [DevicesView]),
        new(ServicesControl, "Taskmanager & Dienste", "Dienste steuern", "Dienste starten, stoppen und neu starten.", true, [ServicesView, DevicesView]),
        new(ServicesDelete, "Taskmanager & Dienste", "Dienste löschen", "Dienste löschen, die nicht zum Betriebssystem gehören, und gelöschte wiederherstellen. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(SharesManage, "System am Gerät", "Freigaben ändern", "Ordner freigeben, Freigaben ändern und entfernen, dazu die Rechte an diesen Ordnern setzen. Damit lassen sich Daten eines Geräts für andere öffnen. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(ProfilesDelete, "System am Gerät", "Benutzerprofile löschen", "Unter Windows das Profil eines nicht angemeldeten Benutzers samt allen Dateien endgültig löschen. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(PrintersManage, "System am Gerät", "Drucker ändern", "Drucker umbenennen, freigeben, auf eine andere IP-Adresse umstellen, anhalten und löschen, Warteschlange leeren. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(BackupStart, "System am Gerät", "Datensicherung starten", "Sicherungen von Veeam, Windows und Home Assistant von Hand starten, auch als Vollbackup. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(DefenderManage, "System am Gerät", "Defender-Ausnahmen ändern", "Festlegen, was der Virenschutz von Windows nicht prüft. Eine falsche Ausnahme lässt Schadsoftware durch. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(BackupWarnings, "System am Gerät", "Veeam-Platzwarnungen ändern", "Beim Veeam Agent für Windows einstellen, ab wann er bei wenig freiem Platz warnt, oder die Warnungen abschalten. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(DefaultAppsManage, "System am Gerät", "Standardprogramme vorgeben", "Unter Windows festlegen, womit Webseiten, E-Mail-Links, PDF- und andere Dateien aufgehen. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(PowerManage, "System am Gerät", "Energieeinstellungen ändern", "Energiesparplan, Zeiten für Bildschirm und Energiesparmodus, Netzschalter, Zuklappen, Schnellstart und Energiemenü ändern. Nach dem Update nur im Vollzugriff enthalten.", true, [ServicesView, DevicesView]),
        new(AutostartView, "Taskmanager & Dienste", "Autostart und Aufgaben ansehen", "Programme im Autostart und geplante Aufgaben mit Befehl, Zeitplan und letztem Ergebnis ansehen. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(AutostartManage, "Taskmanager & Dienste", "Autostart und Aufgaben ändern", "Einträge ein- und ausschalten und Aufgaben von Hand starten. Nach dem Update nur im Vollzugriff enthalten.", true, [AutostartView, DevicesView]),
        new(AutostartEdit, "Taskmanager & Dienste", "Autostart löschen, Aufgaben anlegen und bearbeiten", "Einträge löschen und geplante Aufgaben anlegen und bearbeiten. Eine Aufgabe kann jeden Befehl als SYSTEM bzw. root ausführen und gibt damit volle Kontrolle über das Gerät. Nach dem Update nur im Vollzugriff enthalten.", true, [AutostartManage, AutostartView, DevicesView]),
        new(FirewallView, "Taskmanager & Dienste", "Firewall ansehen", "Zustand der Firewall und ihre Regeln ansehen. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(FirewallManage, "Taskmanager & Dienste", "Firewall ändern", "Firewall ein- und ausschalten, Regeln anlegen, ändern und löschen. Kann ein Gerät für andere im Netz öffnen. Nach dem Update nur im Vollzugriff enthalten.", true, [FirewallView, DevicesView]),
        new(VulnerabilitiesView, "Sicherheit", "Schwachstellen ansehen", "Bekannte Sicherheitslücken in Programmen und Systemen ansehen, am Gerät, beim Kunden und unter „Sicherheit“. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(VulnerabilitiesManage, "Sicherheit", "Schwachstellen scannen und ausblenden", "Scans von Hand starten und Schwachstellen mit Begründung ausblenden. Zum Beheben braucht es zusätzlich die Rechte für Updates. Nach dem Update nur im Vollzugriff enthalten.", true, [VulnerabilitiesView, DevicesView]),
        new(ChecksView, "Überwachung", "Checks ansehen", "Checks eines Geräts mit Status, Messwerten und Verlauf ansehen, für alle Kunden auch die Check-Pakete. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(ChecksEdit, "Überwachung", "Checks ändern und ausführen", "Checks anlegen, ändern, löschen, ein- und ausschalten und von Hand ausführen, für alle Kunden auch die Check-Pakete. Nach dem Update nur im Vollzugriff enthalten.", true, [ChecksView, DevicesView]),
        new(SoftwareView, "Software & Updates", "Software ansehen", "Installierte Anwendungen eines Geräts ansehen.", true, [DevicesView]),
        new(SoftwareUninstall, "Software & Updates", "Software deinstallieren", "Anwendungen still deinstallieren.", true, [SoftwareView, DevicesView]),
        new(SoftwareInstall, "Software & Updates", "Software installieren", "Anwendungen über winget und andere Paketquellen suchen, installieren und aktualisieren, fehlende Paketverwaltungen einrichten.", true, [SoftwareView, DevicesView]),
        new(RolesView, "Software & Updates", "Rollen und Features ansehen", "Installierte Rollen und Features von Windows Servern ansehen.", true, [DevicesView]),
        new(HyperVView, "Hyper-V", "Hyper-V ansehen", "Virtuelle Maschinen, ihre Details und Prüfpunkte ansehen.", true, [DevicesView]),
        new(HyperVControl, "Hyper-V", "Hyper-V steuern", "VMs starten, herunterfahren, ausschalten, anhalten und speichern.", true, [HyperVView, DevicesView]),
        new(HyperVCheckpoints, "Hyper-V", "Hyper-V-Prüfpunkte verwalten", "Prüfpunkte anlegen, VMs darauf zurücksetzen und Prüfpunkte löschen.", true, [HyperVView, DevicesView]),
        new(HyperVConsole, "Hyper-V", "Hyper-V-Konsole öffnen", "Die Konsole einer VM auf dem Host öffnen (vmconnect) und über die Fernwartung bedienen.", true, [HyperVView, RemoteControl, RemoteView, DevicesView]),
        new(TerminalView, "Terminalserver", "Terminalserver ansehen", "Angemeldete Benutzer eines Terminalservers mit Status, Anmeldezeit und Leerlauf ansehen.", true, [DevicesView]),
        new(TerminalLogoff, "Terminalserver", "Benutzer am Terminalserver abmelden", "Sitzungen auf dem Terminalserver beenden. Nicht gespeicherte Arbeit geht verloren.", true, [TerminalView, DevicesView]),
        new(DockerView, "Docker", "Docker ansehen", "Container mit Status, Image, Ports, Auslastung und Logs ansehen.", true, [DevicesView]),
        new(DockerControl, "Docker", "Docker steuern", "Container starten, stoppen, neu starten, anhalten und fortsetzen.", true, [DockerView, DevicesView]),
        new(ProxmoxView, "Proxmox", "Proxmox ansehen", "VMs und Container (LXC) eines Proxmox-Hosts und ihre Snapshots ansehen.", true, [DevicesView]),
        new(ProxmoxControl, "Proxmox", "Proxmox steuern", "VMs und Container starten, herunterfahren, ausschalten, neu starten, anhalten und fortsetzen.", true, [ProxmoxView, DevicesView]),
        new(ProxmoxSnapshots, "Proxmox", "Proxmox-Snapshots verwalten", "Snapshots anlegen, Gäste darauf zurücksetzen und Snapshots löschen.", true, [ProxmoxView, DevicesView]),
        new(ProxmoxConsole, "Proxmox", "Proxmox-Konsole öffnen", "Bildschirm von VMs (noVNC) und Konsole von Containern (als root im Container) bedienen.", true, [ProxmoxView, DevicesView]),
        new(LocalUsersView, "Benutzer auf Geräten", "Benutzer ansehen", "Lokale Benutzer eines Geräts bzw. AD-Benutzer auf Domänencontrollern ansehen.", true, [DevicesView]),
        new(LocalUsersPassword, "Benutzer auf Geräten", "Kennwörter zurücksetzen", "Kennwörter lokaler Benutzer bzw. von AD-Benutzern setzen und Konten entsperren.", true, [LocalUsersView, DevicesView]),
        new(LocalUsersManage, "Benutzer auf Geräten", "Benutzer verwalten", "Lokale Benutzer anlegen, Admin-Rechte geben oder entziehen, Benutzer aktivieren und deaktivieren.", true, [LocalUsersView, DevicesView]),
        new(AdminPasswordsView, "Benutzer auf Geräten", "Admin-Kennwörter ansehen", "Kennwörter der von Bastion verwalteten Admin-Konten einzeln anzeigen und kopieren, auch frühere und die entfernter Geräte. Damit lässt sich alles auf dem Gerät ändern, deshalb hat es nach dem Update nur der Vollzugriff.", true, [DevicesView]),
        new(AdminPasswordsRotate, "Benutzer auf Geräten", "Admin-Kennwörter wechseln", "Kennwort eines verwalteten Admin-Kontos sofort wechseln, ohne es zu sehen. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(LocalGroupsManage, "Benutzer auf Geräten", "Lokale Gruppen festlegen", "Alle lokalen Gruppen sehen und bestimmen, wer in den Windows-Gruppen „Administratoren“ und „Benutzer“ stehen darf, und Geräte automatisch angleichen. Damit lassen sich Admin-Rechte geben und nehmen, deshalb hat es nach dem Update nur der Vollzugriff.", true, [LocalUsersView, DevicesView]),
        new(ChatView, "Benutzer auf Geräten", "Chats lesen", "Unterhaltungen mit den Benutzern am Gerät lesen, auch die von anderen Technikern. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(ChatWrite, "Benutzer auf Geräten", "Mit Benutzern chatten", "Nachrichten an Benutzer schreiben, Unterhaltungen übernehmen und als erledigt markieren. Nach dem Update nur im Vollzugriff enthalten.", true, [ChatView, DevicesView]),
        new(UpdatesView, "Software & Updates", "Updates ansehen", "Verfügbare und installierte Updates ansehen und nach Updates suchen.", true, [DevicesView]),
        new(UpdatesInstall, "Software & Updates", "Updates installieren", "Updates auf dem Gerät installieren und einplanen.", true, [UpdatesView, DevicesView]),
        new(PatchingManage, "Software & Updates", "Patchmanagement verwalten", "Richtlinien, Sperr-Regeln und Kategorien für Windows-Updates anlegen, ändern und löschen. Damit installieren Geräte aller Kunden Updates von selbst und starten neu. Nach dem Update nur im Vollzugriff enthalten.", false, [UpdatesView, DevicesView, AssignmentsView]),
        new(CustomersView, "Kunden & Standorte", "Kunden ansehen", "Kunden und Standorte anzeigen.", true, []),
        new(CustomersEdit, "Kunden & Standorte", "Kunden bearbeiten", "Kunden umbenennen, Standorte anlegen und bearbeiten.", true, [CustomersView]),
        new(CustomersCreate, "Kunden & Standorte", "Kunden anlegen", "Neue Kunden anlegen.", false, [CustomersView]),
        new(CustomersSetup, "Kunden & Standorte", "Inbetriebnahme ändern", "Kunden und Standorte scharfschalten und stilllegen. Ist etwas stillgelegt, laufen dort keine Checks und es gibt keine Alarme. Nach dem Update nur im Vollzugriff enthalten.", true, [CustomersView]),
        new(CustomersDelete, "Kunden & Standorte", "Kunden und Standorte löschen", "Kunden und Standorte löschen. Sind noch Geräte darin, braucht es dazu auch „Geräte entfernen“ und „Agent deinstallieren“.", true, [CustomersView]),
        new(TokensView, "Installation", "Agent installieren", "Installationsbefehle und Tokens der Standorte sehen, Agent-Pakete laden.", true, [CustomersView]),
        new(TokensRenew, "Installation", "Tokens erneuern", "Neues Installations-Token für einen Standort erzeugen.", true, [TokensView, CustomersView]),
        new(AssignmentsView, "Automation", "Zuweisungen ansehen", "Zuweisungs-Regeln und die Geräte, die sie treffen, ansehen.", false, []),
        new(AssignmentsEdit, "Automation", "Zuweisungen bearbeiten", "Zuweisungs-Regeln anlegen, ändern, duplizieren und löschen.", false, [AssignmentsView]),
        new(CommandsRun, "Automation", "KI-Befehle ausführen", "KI-Befehle ansehen und auf Geräten starten. Sie laufen als SYSTEM bzw. root. Ein API-Key und ein KI-Programm sehen nur Befehle mit KI-Freigabe. Nach dem Update nur im Vollzugriff enthalten.", true, [DevicesView]),
        new(CommandsScript, "Automation", "Eigene Skripte der KI", "Ein KI-Programm darf eigene Skripte vorschlagen. Jedes läuft erst, wenn ein Mensch den Plan mit dem ganzen Skript bestätigt hat, dann aber mit vollen Rechten auf dem Gerät. Sind für den Zugang „Änderungen ohne Plan“ erlaubt, läuft es ohne diese Bestätigung. Nach dem Update nur im Vollzugriff enthalten.", true, [CommandsRun, DevicesView]),
        new(CommandsManage, "Automation", "KI-Befehle verwalten", "KI-Befehle anlegen, ändern, löschen und für die KI freigeben. Die Skripte laufen mit vollen Rechten auf den Geräten. Nach dem Update nur im Vollzugriff enthalten.", false, [CommandsRun, DevicesView]),
        new(SettingsManage, "Verwaltung", "Globale Einstellungen ändern", "Einstellungen, die für ganz Bastion gelten, zum Beispiel ab wann ein Server als Störung gilt.", false, []),
        new(AgentsRelease, "Verwaltung", "Agent-Versionen verteilen", "Agent-Pakete hochladen, an Testgeräte geben und für alle Geräte freigeben, Erweiterungen verwalten. Der Agent läuft mit vollen Rechten auf jedem Gerät, deshalb hat es nach dem Update nur der Vollzugriff.", false, []),
        new(CustomFieldsManage, "Verwaltung", "Eigene Felder verwalten", "Eigene Felder für Geräte, Kunden und Standorte anlegen, ändern und löschen. Werte setzt, wer das Gerät bzw. den Kunden bearbeiten darf.", false, []),
        new(TagsManage, "Verwaltung", "Tags verwalten", "Alle Tags mit ihrer Verwendung sehen, anlegen, umbenennen und löschen. Das wirkt bei allen Kunden und Geräten zugleich. Tags eintragen und färben kann, wer das Gerät, den Kunden oder die Zuweisung bearbeiten darf.", false, []),
        new(CustomFieldsScripts, "Verwaltung", "Skripte für eigene Felder", "Skripte an eigenen Feldern anlegen, ändern und auf einem Gerät testen. Sie laufen bei jeder Inventarisierung mit vollen Rechten auf allen passenden Geräten, deshalb hat es nach dem Update nur der Vollzugriff.", false, [CustomFieldsManage]),
        new(UsersView, "Verwaltung", "Benutzer ansehen", "Benutzer, Rollen und deren Rechte anzeigen.", false, []),
        new(UsersManage, "Verwaltung", "Benutzer verwalten", "Benutzer und Rollen anlegen, ändern, löschen und Rechte vergeben.", false, [UsersView]),
        new(SystemMaintain, "Verwaltung", "Wartung und Sicherung", "Bastion sichern und Sicherungen einspielen, neu starten, nach Updates suchen und sie installieren. Eine Sicherung enthält alles, auch Benutzer und Schlüssel, deshalb kommt dieses Recht dem Vollzugriff gleich. Nach dem Update nur im Vollzugriff enthalten.", false, []),
        new(ApiManage, "Verwaltung", "API-Keys verwalten", "API-Keys anlegen, anzeigen, ändern, widerrufen und entfernen. Dazu KI-Programme verbinden und trennen. Key und Programm bekommen höchstens die Rechte, die man selbst hat. Nach dem Update nur im Vollzugriff enthalten.", false, []),
        new(ErrorsView, "Verwaltung", "Fehler-Protokoll ansehen", "Unter „Über …“ sehen, welche Anfragen der Server mit einem Fehler beantwortet hat und was im Hintergrund abgestürzt ist, und Einträge löschen. Darin stehen auch Namen von Benutzern und Geräten sowie IP-Adressen. Nach dem Update nur im Vollzugriff enthalten.", false, []),
        new(AuditView, "Verwaltung", "Protokoll ansehen", "Anmeldungen und Änderungen im Protokoll ansehen.", false, []),
    ];

    private static readonly Dictionary<string, PermissionInfo> ByKey = All.ToDictionary(p => p.Key);

    public static PermissionInfo? Find(string key) => ByKey.GetValueOrDefault(key);

    public static bool IsKnown(string key) => key == FullAccess || ByKey.ContainsKey(key);

    public static string LabelOf(string key) => key == FullAccess ? "Vollzugriff" : ByKey.TryGetValue(key, out var p) ? p.Label : key;

    /// <summary>Ein Recht samt allem, was es einschließt.</summary>
    public static IEnumerable<string> Expand(string key)
    {
        if (key == FullAccess)
        {
            yield return FullAccess;
            foreach (var p in All) yield return p.Key;
            yield break;
        }
        yield return key;
        if (ByKey.TryGetValue(key, out var info))
            foreach (var implied in info.Implies) yield return implied;
    }
}
