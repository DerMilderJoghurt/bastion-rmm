using Bastion.Server.Agents;
using Bastion.Server.NetworkDevices;

namespace Bastion.Server.Data;

public sealed class AgentEntity : Customers.IMaintainable
{
    public Guid Id { get; set; }

    /// <summary>SHA-256 des Agent-Geheimnisses. Das Geheimnis selbst wird nie gespeichert.</summary>
    public byte[] SecretHash { get; set; } = [];

    /// <summary>Standort des Geräts (und damit der Kunde). Leer: noch nicht zugeordnet.</summary>
    public Guid? SiteId { get; set; }
    public SiteEntity? Site { get; set; }

    /// <summary>So heißt das Gerät in Bastion: der Computername oder, wenn <see cref="SystemHostname"/> gesetzt ist, ein eigener Name.</summary>
    public string Hostname { get; set; } = "";
    /// <summary>Computername laut Gerät, solange in Bastion ein eigener Name gilt (ab 0.70.2). Null = <see cref="Hostname"/> kommt vom Gerät.</summary>
    public string? SystemHostname { get; set; }
    /// <summary>Computername laut Gerät. Für alles Technische, etwa Namen im VPN oder das Wiedererkennen nach einer Neuinstallation.</summary>
    public string ComputerName => SystemHostname ?? Hostname;
    public string OsPlatform { get; set; } = "";
    public string OsDescription { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string Architecture { get; set; } = "";
    public string CpuModel { get; set; } = "";
    public int CpuCores { get; set; }
    public long TotalMemoryBytes { get; set; }
    public string AgentVersion { get; set; } = "";
    /// <summary>Kennung des Pakets, aus dem der Agent stammt, z. B. „linux-x64“ oder „go-freebsd-x64“ (ab 0.81.0); null = noch nicht gemeldet.</summary>
    public string? AgentRid { get; set; }
    /// <summary>Was der kleine Agent auf diesem Gerät kann (JSON SmallAgentDto; ab 0.81.0), null = der große Agent. Ausgewertet in <see cref="Agents.SmallAgents"/>.</summary>
    public string? SmallJson { get; set; }
    /// <summary>Einstellungen der Firewall nicht von selbst sichern, siehe <see cref="ConfigBackupEntity"/>.</summary>
    public bool ConfigBackupOff { get; set; }
    /// <summary>Braucht keine Datensicherung: der Grund (ab 0.102.0). null = steht auf der Seite „Backups“ unter „Ohne Backup“, solange Bastion keine kennt.</summary>
    public string? BackupExempt { get; set; }
    public string? BackupExemptBy { get; set; }
    public DateTimeOffset? BackupExemptUtc { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastSeenUtc { get; set; }
    public DateTimeOffset? LastInventoryUtc { get; set; }
    /// <summary>Angekündigtes Herunterfahren (<see cref="Bastion.Shared.Contracts.ShutdownKind"/>; ab 0.47.0), leer nach dem nächsten Verbinden.</summary>
    public string? ShutdownKind { get; set; }
    public DateTimeOffset? ShutdownUtc { get; set; }
    /// <summary>Bis hierher liegt das Agent-Log auf dem Server (ab 0.74.0), siehe <see cref="Bastion.Shared.Contracts.AgentLogPart"/>.</summary>
    public string? LogPosition { get; set; }
    /// <summary>Warnung und Störung zeigen, wenn das Gerät ohne Ankündigung fehlt (ab 0.47.0 für Server, ab 0.76.1 für alle); null = Vorgabe, siehe <see cref="Watched"/>.</summary>
    public bool? OfflineMonitoring { get; set; }
    public string? LastRemoteIp { get; set; }
    /// <summary>Über welche Adresse von Bastion der Agent zuletzt da war (ab 0.113.0), siehe <see cref="Agents.ServerAddresses"/>. null = seitdem nicht verbunden.</summary>
    public string? ServerHost { get; set; }
    /// <summary>Vom Agent erfragte öffentliche IPv4, wenn <see cref="LastRemoteIp"/> keine ist (ab 0.51.0).</summary>
    public string? PublicIp { get; set; }

    /// <summary>
    /// Gesetzt, wenn das Gerät entfernt und der Agent deinstalliert werden soll. Der Agent bekommt den
    /// Auftrag beim nächsten Verbinden; meldet er sich nicht, löscht der Server den Eintrag nach der Frist.
    /// </summary>
    public DateTimeOffset? RemovalRequestedUtc { get; set; }

    // ---- Laufende Deinstallation (ab 0.98.0), siehe Agents/Uninstalls.cs ----
    /// <summary>Seit wann der Agent dabei ist, sich zu deinstallieren.</summary>
    public DateTimeOffset? UninstallStartedUtc { get; set; }
    /// <summary>SHA-256 des Belegs, mit dem das Gerät das Ergebnis meldet.</summary>
    public byte[]? UninstallTicketHash { get; set; }
    /// <summary>Wie oft es der Agent seit der Anforderung schon versucht hat.</summary>
    public int UninstallTries { get; set; }
    public DateTimeOffset? UninstallFailedUtc { get; set; }
    /// <summary>Warum es nicht geklappt hat (UninstallFailure).</summary>
    public string? UninstallFailureJson { get; set; }

    /// <summary>Jemand hat die Frage „Gab es dieses Gerät schon?“ verneint (ab 0.67.0).</summary>
    public bool PredecessorDismissed { get; set; }

    // ---- Erweitertes Inventar (ab 0.6.0) ----
    public string? Manufacturer { get; set; }
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public string? Domain { get; set; }
    /// <summary>"Server", "Workstation" (ältere Agents melden noch "Laptop", das zählt als Workstation) oder ein Wort aus <see cref="NetworkTypes"/>, siehe <see cref="DeviceTypes"/>.</summary>
    public string? DeviceType { get; set; }
    /// <summary>Zuletzt an der Konsole angemeldeter Benutzer (bleibt stehen, wenn sich niemand mehr anmeldet).</summary>
    public string? LastUser { get; set; }
    public DateTimeOffset? LastUserSeenUtc { get; set; }
    /// <summary>Wer gerade angemeldet, gesperrt oder getrennt ist (DeviceSessionsDto, Agent ab 0.78.0). Gilt nur, solange das Gerät verbunden ist.</summary>
    public string? SessionsJson { get; set; }
    public DateTimeOffset? BootTimeUtc { get; set; }
    /// <summary>Wann das Gerät gestartet ist, nach der Uhr von Bastion (ab 0.97.2). Danach richtet sich <see cref="Checks.StartDelay"/>.</summary>
    public DateTimeOffset? StartedUtc { get; set; }
    public string? OsBuild { get; set; }
    public string? OsDisplayVersion { get; set; }
    public string? TimeZone { get; set; }
    /// <summary>Laufwerke als JSON (Liste von DriveDto).</summary>
    public string? DrivesJson { get; set; }
    /// <summary>Netzwerkkarten als JSON (Liste von NetworkAdapterDto), u. a. MAC-Adressen für Wake-on-LAN (ab 0.9.0).</summary>
    public string? NetworkJson { get; set; }

    // ---- Aktionen aus dem „…“-Menü (ab 0.9.0) ----
    /// <summary>Vom Admin gesetzter Gerätetyp, hat Vorrang vor dem erkannten.</summary>
    public string? DeviceTypeOverride { get; set; }
    /// <summary>Wartungsmodus bis zu diesem Zeitpunkt (null = aus).</summary>
    public DateTimeOffset? MaintenanceUntilUtc { get; set; }
    /// <summary>Hängt an diesem Gerät (ab 0.83.0), siehe <see cref="Topology.Dependencies"/>. null = von selbst.</summary>
    public Guid? DependsOnId { get; set; }
    public string? MaintenanceNote { get; set; }
    /// <summary>Wer die Wartung wann gesetzt hat (ab 0.46.0).</summary>
    public string? MaintenanceBy { get; set; }
    public DateTimeOffset? MaintenanceSetUtc { get; set; }
    /// <summary>Checks laufen in dieser Wartung nicht (ab 0.97.2).</summary>
    public bool MaintenancePaused { get; set; }
    /// <summary>Fenster, aus dem die Wartung kommt (ab 0.97.2).</summary>
    public Guid? MaintenanceWindowId { get; set; }
    /// <summary>Geplanter Neustart; der Server löst ihn zur Zeit aus, sobald das Gerät online ist.</summary>
    public DateTimeOffset? ScheduledRestartUtc { get; set; }
    public string? ScheduledRestartBy { get; set; }
    public string? ScheduledRestartMessage { get; set; }

    /// <summary>Angezeigter Gerätetyp: vom Admin gesetzt oder erkannt.</summary>
    // Linux und FreeBSD zählen immer als Server, außer der Admin setzt es anders (ab 0.21.0).
    /// <summary>Server überwacht Bastion von selbst. Arbeitsplätze dürfen aus sein, dort muss es jemand einschalten.</summary>
    public bool Watched => OfflineMonitoring ?? ServerLike;
    public string? EffectiveDeviceType => TypeOf(OsPlatform, DeviceType, DeviceTypeOverride);
    /// <summary>Server und Netzwerkgeräte mit Agent (ab 0.82.1). Beide laufen immer, deshalb gelten für sie dieselben Vorgaben, etwa bei der Überwachung.</summary>
    public bool ServerLike => IsServerLike(EffectiveDeviceType);
    public static bool IsServerLike(string? type) => type is "Server" or NetworkDeviceKinds.AgentClass;
    /// <summary>Ein NAS mit Notebook-Prozessor meldet mitunter das Gehäuse eines Notebooks.</summary>
    public bool IsNotebook => IsLaptop == true && EffectiveDeviceType != NetworkDeviceKinds.AgentClass;

    /// <summary>Was in der Datenbank für ein Netzwerkgerät mit Agent steht: erkannt oder von Hand gewählt, bis 0.82.1 ohne „mit Agent“.</summary>
    public static readonly string[] NetworkTypes = [DeviceTypes.Nas, DeviceTypes.Firewall, DeviceTypes.Router, NetworkDeviceKinds.AgentClass, NetworkDeviceKinds.Class];
    public static string? TypeOf(string? platform, string? detected, string? chosen)
        => Normalize(chosen ?? (platform is "linux" or "freebsd" && !NetworkTypes.Contains(detected) ? "Server" : detected));

    /// <summary>Bastion unterscheidet Server, Workstation und Netzwerkgerät mit Agent. Geräte ohne Agent stehen in einer eigenen Tabelle.</summary>
    public static string? Normalize(string? type) => type switch { null or "" => null, "Server" => "Server", _ => NetworkTypes.Contains(type) ? NetworkDeviceKinds.AgentClass : "Workstation" };

    /// <summary>Agent-Zustand als JSON (AgentHealthDto: Windows-Update, ausstehender Neustart, wiederkehrende Fehler; ab 0.17.0).</summary>
    public string? HealthJson { get; set; }
    /// <summary>Update-Vorgaben, die der Agent zuletzt übernommen hat (ab 0.98.0), siehe <see cref="Patching.PatchBook.StateFor"/>.</summary>
    public string? PatchState { get; set; }

    /// <summary>Installierte Software aus der Inventarisierung (JSON-Liste von SoftwareDto; ab 0.20.0).</summary>
    public string? SoftwareJson { get; set; }
    public DateTimeOffset? SoftwareUtc { get; set; }

    /// <summary>Dienste aus der Inventarisierung (JSON-Liste von ServiceDto) für die Anzeige, wenn das Gerät offline ist (ab 0.20.0).</summary>
    public string? ServicesJson { get; set; }

    /// <summary>Benutzer aus dem letzten Inventar (ab 0.26.0), JSON <c>LocalUsersDto</c>.</summary>
    public string? UsersJson { get; set; }
    public DateTimeOffset? UsersUtc { get; set; }
    public DateTimeOffset? ServicesUtc { get; set; }

    /// <summary>Notebook laut Gehäusetyp (ab 0.29.0), null = unbekannt.</summary>
    public bool? IsLaptop { get; set; }
    /// <summary>Was der Agent über VM oder Container festgestellt hat (ab 0.80.0), siehe <see cref="VirtualKinds"/>. Ausgewertet in <see cref="Virtual.MachineKind"/>.</summary>
    public string? Virtualization { get; set; }
    /// <summary>Organisationseinheit des Computerkontos im AD, z. B. „OU=Clients,DC=firma,DC=local“ (ab 0.29.0).</summary>
    public string? AdOu { get; set; }

    /// <summary>Rollen und Features aus dem letzten Inventar (JSON-Liste von RoleDto; nur Windows Server; ab 0.29.0).</summary>
    public string? RolesJson { get; set; }
    public DateTimeOffset? RolesUtc { get; set; }

    /// <summary>Hardware-Reiter als JSON (HardwareDto; ab 0.21.0).</summary>
    public string? HardwareJson { get; set; }
    public DateTimeOffset? HardwareUtc { get; set; }
    /// <summary>Wann einzelne Karten zuletzt live abgefragt wurden (ab 0.80.0), JSON Name aus <see cref="Bastion.Shared.Contracts.LiveSections"/> zu Zeitpunkt.</summary>
    public string? LiveSectionsJson { get; set; }

    /// <summary>Prüfsummen der gespeicherten Bereiche des Inventars (JSON; ab 0.70.4), siehe <see cref="Bastion.Server.Agents.InventorySync"/>.</summary>
    public string? InventorySumsJson { get; set; }
    /// <summary>Bereiche, die das Gerät beim letzten Inventar nicht lesen konnte (JSON, Art → Grund; ab 0.71.0), null = keine.</summary>
    public string? InventoryErrorsJson { get; set; }
    /// <summary>Letzter voller Abgleich, bei dem alle Bereiche kamen.</summary>
    public DateTimeOffset? FullInventoryUtc { get; set; }

    /// <summary>Eigene Regel für das Agent-Fenster als JSON (InterfaceRule; ab 0.64.0), null = erbt.</summary>
    public string? AgentInterfaceJson { get; set; }
    /// <summary>Warum das letzte Inventar keine BitLocker-Laufwerke hatte (ab 0.70.2), siehe <see cref="Bastion.Server.Agents.BitLockerIssue"/>; null = alles gelesen.</summary>
    public string? BitLockerIssueJson { get; set; }
    /// <summary>Eigene Regel für die Fernwartung als JSON (<see cref="Remote.RemoteRule"/>; ab 0.65.0), null = erbt.</summary>
    public string? RemoteRuleJson { get; set; }
    /// <summary>Eigene Vorgaben für Microsoft Defender (ab 0.100.0), siehe <see cref="Bastion.Server.Defender.DefenderRule"/>. null = erbt alles.</summary>
    public string? DefenderRuleJson { get; set; }
    /// <summary>Letzte Meldung zum eigenen Update als JSON (AgentUpdateStatus; ab 0.59.0).</summary>
    public string? AgentUpdateJson { get; set; }
    /// <summary>Stand des Wächters und seine letzten Eingriffe als JSON (<see cref="Agents.AgentGuardState"/>; ab 0.84.0), null = der Agent hat noch keinen.</summary>
    public string? GuardJson { get; set; }
    /// <summary>Version des bisherigen .NET-Agents, der auf dem Gerät noch bereitliegt (nur Linux und macOS; ab 0.82.0), null = keiner.</summary>
    public string? OldAgentVersion { get; set; }
    /// <summary>Umstieg von .NET auf Go bei diesem Gerät, siehe <see cref="Updates.AgentSwitch"/>. null = nichts festgelegt.</summary>
    public string? AgentSwitch { get; set; }
    public DateTimeOffset? AgentSwitchUtc { get; set; }

    // ---- Vom Admin gepflegt ----
    /// <summary>Fester Ansprechpartner (Bastion-Benutzer) für das Gerät.</summary>
    public Guid? ContactUserId { get; set; }
    public UserEntity? ContactUser { get; set; }
    public string Notes { get; set; } = "";
    public List<string> Tags { get; set; } = [];

    /// <summary>
    /// Archiviert (ab 0.114.0): Das Gerät bleibt samt Verlauf erhalten, kommt aber nirgends mehr vor. Abfragen lassen es von selbst weg, siehe <see cref="Agents.DeviceArchive"/>.
    /// Meldet sich der Agent wieder, ist das Gerät zurück.
    /// </summary>
    public DateTimeOffset? ArchivedUtc { get; set; }
    public string? ArchivedBy { get; set; }
    /// <summary>Warum, zum Beispiel „Ersetzt durch PC-07“.</summary>
    public string? ArchivedNote { get; set; }
}
