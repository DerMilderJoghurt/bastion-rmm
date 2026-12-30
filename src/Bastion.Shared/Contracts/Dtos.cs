namespace Bastion.Shared.Contracts;

public sealed record RegisterRequest(
    string EnrollmentToken,
    string Hostname,
    string OsPlatform,
    string AgentVersion,
    int ProtocolVersion,
    PreviousRegistration? Previous = null);

/// <summary>
/// Zugangsdaten von vor der letzten Deinstallation (ab Agent 0.65.0). Wer sie hat, war dieses Gerät und bekommt seinen Eintrag zurück.
/// </summary>
public sealed record PreviousRegistration(Guid AgentId, string AgentSecret);

public sealed record RegisterResponse(Guid AgentId, string AgentSecret);

public sealed record HeartbeatDto(DateTimeOffset AgentTimeUtc, TimeSpan Uptime);

/// <param name="Incomplete">Bereiche, bei denen das Gerät nicht alles beantwortet hat (ab Agent 0.80.1). Dafür behält der Server, was er schon weiß.</param>
public sealed record InventoryDto(
    string Hostname,
    string OsPlatform,
    string OsDescription,
    string OsVersion,
    string Architecture,
    string CpuModel,
    int CpuCores,
    long TotalMemoryBytes,
    string AgentVersion,
    string? RuntimeIdentifier = null,
    SystemDetailsDto? Details = null,
    IReadOnlyList<DriveDto>? Drives = null,
    IReadOnlyList<NetworkAdapterDto>? Network = null,
    AgentHealthDto? Health = null,
    IReadOnlyList<SoftwareDto>? Software = null,
    IReadOnlyList<ServiceDto>? Services = null,
    HardwareDto? Hardware = null,
    LocalUsersDto? Users = null,
    IReadOnlyList<RoleDto>? Roles = null,
    IReadOnlyDictionary<string, string>? Snapshots = null,
    IReadOnlyList<BitLockerVolumeDto>? BitLocker = null,
    BitLockerIssueDto? BitLockerIssue = null,
    InventorySyncDto? Sync = null,
    IReadOnlyDictionary<string, string>? SnapshotErrors = null,
    IReadOnlyList<string>? Incomplete = null,
    SmallAgentDto? Small = null,
    string? OldAgent = null);

/// <summary>Meldet nur der kleine Agent in Go (ab 0.81.0): was er auf diesem System kann. Alles andere bietet der Server dort nicht an.</summary>
/// <param name="System">opnsense, pfsense, openwrt, synology, qnap, unraid, truenas, alpine …, sonst freebsd oder linux.</param>
/// <param name="Service">Dienstverwaltung, z. B. openrc, procd, freebsd oder systemd; leer = keine erkannt.</param>
/// <param name="Actions">Aufträge aus <see cref="AgentActions"/>.</param>
/// <param name="Channels">Kanäle aus <see cref="RemoteChannelKinds"/>.</param>
public sealed record SmallAgentDto(string? System, string? Service, IReadOnlyList<string>? Actions, IReadOnlyList<string>? Channels);

/// <summary>Hardware-Reiter (ab 0.21.0): Firmware, Mainboard, Netzwerkadapter, Arbeitsspeicher, Monitore, Grafik.</summary>
public sealed record HardwareDto(
    FirmwareDto? Firmware,
    IReadOnlyList<NicDto>? Adapters,
    IReadOnlyList<MemoryModuleDto>? Memory,
    IReadOnlyList<MonitorDto>? Monitors,
    IReadOnlyList<GpuDto>? Gpus);

/// <param name="ChassisType">Bauform nach SMBIOS, z. B. 3 = Desktop, 10 = Notebook, 23 = Rack (Agent ab 0.49.0).</param>
/// <param name="MachineId">Woran der Host diese Maschine erkennt: in einer Hyper-V-VM ihre VM-Kennung, sonst die UUID aus dem SMBIOS (Agent ab 0.82.0).</param>
public sealed record FirmwareDto(
    string? Cpu, int LogicalCores, int PhysicalCores, int Sockets, string? Architecture,
    string? BiosVendor, string? BiosVersion, string? BiosDate,
    string? BoardVendor, string? BoardModel, string? BoardSerial,
    int? ChassisType = null, string? MachineId = null);

/// <param name="Type">ethernet, wireless, tunnel, loopback, other.</param>
/// <param name="Addresses">IPv6 und IPv4 (IPv6 zuerst).</param>
/// <param name="Dhcp">null = unbekannt.</param>
/// <param name="Prefixes">Netzgröße zu jeder Adresse, 24 = 255.255.255.0 (Agent ab 0.78.0).</param>
public sealed record NicDto(
    string Name, string? Description, string Type, bool Up, string? Mac,
    IReadOnlyList<string> Addresses, IReadOnlyList<string> Gateways, IReadOnlyList<string> Dns,
    long SpeedBps, bool? Dhcp, int? Metric, bool Primary, IReadOnlyList<int>? Prefixes = null);

public sealed record MemoryModuleDto(string Slot, long CapacityBytes, string? Type, int? SpeedMhz, string? Manufacturer, string? PartNumber);

/// <param name="Connection">VGA, DVI, HDMI, DisplayPort, intern …</param>
/// <param name="DiagonalInch">Aus der Bildgröße im EDID.</param>
public sealed record MonitorDto(string Name, int? Width, int? Height, int? RefreshHz, string? Manufacturer, string? Connection, string? Serial, double? DiagonalInch);

public sealed record GpuDto(string Name, string? Driver, long? MemoryBytes);

/// <summary>Zustand des Agents und des Geräts für die Geräteseite (ab 0.17.0).</summary>
/// <param name="WindowsUpdate">
/// Automatische Updates laut Richtlinie: "default", "disabled" (Dienst aus), "blocked" (NoAutoUpdate),
/// "notify", "download", "scheduled", "local". Leer außerhalb von Windows.
/// </param>
/// <param name="RebootPending">Das System wartet auf einen Neustart (z. B. nach Updates).</param>
/// <param name="RebootReasons">Woran der ausstehende Neustart erkannt wurde.</param>
/// <param name="Problems">Warnungen und Fehler, die sich wiederholen und noch nicht erledigt sind.</param>
/// <param name="HyperV">Hyper-V-Rolle installiert (Dienst vmms vorhanden; ab 0.19.0).</param>
/// <param name="Server">Windows Server (Rollen und Features abfragbar; ab 0.19.0).</param>
/// <param name="Docker">Docker läuft (Socket /var/run/docker.sock vorhanden; ab 0.22.0).</param>
/// <param name="Proxmox">Proxmox VE Host (pvesh vorhanden; ab 0.22.0).</param>
/// <param name="AppUpdateList">Ausstehende Software-Updates aus winget, Homebrew und Erweiterungen (ohne Windows-/Linux-System-Updates; ab 0.42.0).</param>
/// <param name="OsUpdateList">Ausstehende Windows-Updates (nur Windows; ab 0.44.0), null = noch nicht gesucht.</param>
/// <param name="TerminalServer">Rolle „Remotedesktop-Sitzungshost“ installiert (ab 0.46.0).</param>
/// <param name="FailedServices">Dienste mit Autostart, die mit einem Fehler beendet sind (ab Agent 0.54.0).</param>
/// <param name="Desktop">Grafische Oberfläche installiert (nur Linux; ab Agent 0.61.0). Nur dann gibt es dort Fernwartung und Agent-Fenster.</param>
/// <param name="Firewall">Welche Firewall das System hat (<see cref="FirewallDto.Kind"/>, ab Agent 0.66.0), null = keine erkannt.</param>
/// <param name="Office">Microsoft 365 bzw. Office auf Windows (ab Agent 0.67.0).</param>
/// <param name="ProxmoxVersion">Version von Proxmox VE, z. B. 8.4.1 (ab Agent 0.67.0).</param>
/// <param name="Extensions">Stand der Erweiterungen (ab Agent 0.69.0).</param>
/// <param name="PackageTool">Chocolatey mit den Paketquellen aus Bastion (ab Agent 0.70.0), null = keine Quelle gilt.</param>
/// <param name="Wsus">Windows holt seine Updates von einem WSUS (ab Agent 0.94.0), null = älterer Agent oder kein Windows.</param>
/// <param name="OptionalUpdates">Optionale Windows-Updates (ab Agent 0.94.4). Sie stehen getrennt, damit nichts sie als ausstehend zählt.</param>
/// <param name="Roles">Dienste aus <see cref="ServerServices"/>, die es auf dem Gerät gibt (ab Agent 0.98.0), null = älterer Agent.</param>
/// <param name="UpdatesHeld">Bastion hat die automatischen Updates von Windows ausgeschaltet (ab Agent 0.94.0), null = älterer Agent oder kein Windows.</param>
public sealed record AgentHealthDto(
    string? WindowsUpdate,
    bool? RebootPending,
    IReadOnlyList<string>? RebootReasons,
    IReadOnlyList<AgentProblemDto>? Problems,
    bool? HyperV = null,
    bool? Server = null,
    bool? Docker = null,
    bool? Proxmox = null,
    int? OsUpdates = null,
    int? AppUpdates = null,
    IReadOnlyList<AppVersionDto>? AppUpdateList = null,
    IReadOnlyList<UpdateDto>? OsUpdateList = null,
    bool? TerminalServer = null,
    SecurityStatusDto? Security = null,
    IReadOnlyList<string>? FailedServices = null,
    bool? Desktop = null,
    string? Firewall = null,
    OfficeDto? Office = null,
    string? ProxmoxVersion = null,
    IReadOnlyList<ExtensionStatusDto>? Extensions = null,
    PackageToolDto? PackageTool = null,
    bool? UpdatesHeld = null,
    bool? Wsus = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<UpdateDto>? OptionalUpdates = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Roles = null);

/// <summary>Virenschutz und Verschlüsselung (nur Windows; ab Agent 0.54.0).</summary>
/// <param name="BitLocker">BitLocker schützt das Systemlaufwerk; null = unbekannt.</param>
/// <param name="FullScanUtc">Ende des letzten vollständigen Scans von Microsoft Defender.</param>
public sealed record SecurityStatusDto(IReadOnlyList<AntivirusDto> Antivirus, bool? BitLocker, DateTimeOffset? FullScanUtc);

/// <param name="Active">Der Schutz läuft.</param>
/// <param name="Outdated">Signaturen älter als 48 Stunden bzw. laut Windows veraltet; null = unbekannt.</param>
public sealed record AntivirusDto(string Name, bool Active, bool? Outdated, DateTimeOffset? SignaturesUtc);

/// <summary>Sitzung auf einem Terminalserver (ab 0.46.0).</summary>
/// <param name="State">"active", "connected", "disconnected" oder "other".</param>
/// <param name="IdleSeconds">Zeit seit der letzten Eingabe, null = unbekannt.</param>
/// <param name="Client">Name des Rechners, von dem aus der Benutzer verbunden ist.</param>
/// <param name="Console">Sitzung am Bildschirm des Servers.</param>
public sealed record TerminalSessionDto(uint Id, string User, string State, DateTimeOffset? Logon, long? IdleSeconds, string? Client, bool Console);

/// <summary>Wiederkehrende Warnung oder wiederkehrender Fehler aus dem Agent-Log.</summary>
public sealed record AgentProblemDto(string Level, string Source, string Message, int Count, DateTimeOffset LastUtc)
{
    /// <summary>So lange nach dem letzten Vorkommen gilt ein Problem noch als bestehend.</summary>
    public static readonly TimeSpan CurrentFor = TimeSpan.FromHours(1);
}

/// <summary>Netzwerkkarte mit MAC-Adresse (für Wake-on-LAN) und IPv4-Adressen.</summary>
public sealed record NetworkAdapterDto(string Name, string Mac, IReadOnlyList<string> IPv4, bool Up);

/// <summary>Weitere Angaben zum Gerät. Alles optional, je nach Plattform und Rechten.</summary>
/// <param name="DeviceType">"Server" oder "Workstation".</param>
/// <param name="LastUser">Aktuell angemeldeter Benutzer an der Konsole, leer wenn niemand.</param>
/// <param name="Virtualization">VM, Container oder eigene Hardware, siehe <see cref="VirtualKinds"/> (ab 0.80.0, nur Linux). In einem Container fehlen Hersteller, Modell und Seriennummer, sie gehören dem Host.</param>
public sealed record SystemDetailsDto(
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    string? Domain,
    string? DeviceType,
    string? LastUser,
    DateTimeOffset? BootTimeUtc,
    string? OsBuild,
    string? OsDisplayVersion,
    string? TimeZone,
    bool? IsLaptop = null,
    string? AdOu = null,
    string? Virtualization = null);

/// <summary>Ein festes Laufwerk bzw. Dateisystem.</summary>
/// <param name="Name">Laufwerk ("C:") bzw. Einhängepunkt; bei Partitionen ohne Buchstaben leer.</param>
/// <param name="Ssd">Liegt auf einer SSD (nur Windows).</param>
/// <param name="Kind">Bei Partitionen ohne Buchstaben: "efi", "recovery" oder "volume" (ab 0.17.0).</param>
public sealed record DriveDto(string Name, string? Label, string? Format, long TotalBytes, long FreeBytes, bool IsSystem,
    bool Ssd = false, string? Kind = null);

/// <summary>Eckdaten des Servers, die der Agent beim Verbinden erhält.</summary>
/// <param name="UpdatePublicKey">Öffentlicher Ed25519-Schlüssel (Base64), mit dem der Server Updates signiert.</param>
/// <param name="Extensions">Eingeschaltete Erweiterungen (ab 0.68.5). Kommt bei jeder Änderung neu, null = Server ohne Erweiterungen.</param>
/// <param name="InventoryMinutes">Abstand der Inventarisierung (ab 0.68.8), null = <see cref="AgentProtocol.InventoryInterval"/>.</param>
/// <param name="InventorySync">Der Server vergleicht Prüfsummen und nimmt nur, was sich geändert hat (ab 0.70.4).</param>
/// <param name="UninstallReports">Der Server wartet nach <see cref="IAgentHubServer.UninstallStarted"/> auf das Ende der Deinstallation (ab 0.98.0).</param>
/// <param name="Addresses">Adressen des Servers, die Hauptadresse zuerst (ab 0.113.0). null = der Agent bleibt bei seiner.</param>
public sealed record ServerInfoDto(string ServerVersion, string UpdatePublicKey, IReadOnlyList<ExtensionOfferDto>? Extensions = null, int? InventoryMinutes = null, bool InventorySync = false, bool UninstallReports = false,
    IReadOnlyList<string>? Addresses = null);

/// <summary>Erweiterung, die der Agent beim Server holen und laden soll. Was hier fehlt, entfernt er wieder.</summary>
public sealed record ExtensionOfferDto(string Id, string Version, string MinAgent, string Sha256);

/// <summary>Stand einer Erweiterung auf dem Gerät.</summary>
/// <param name="Version">Geladene Version der Erweiterung, null = nicht geladen, <paramref name="Error"/> nennt den Grund.</param>
/// <param name="ToolVersion">Version der Paketverwaltung auf dem Gerät, null = nicht installiert.</param>
/// <param name="SelfUpdatedUtc">Wann der Agent die Paketverwaltung zuletzt von sich aus aktualisiert hat.</param>
public sealed record ExtensionStatusDto(string Id, string? Version, string? ToolVersion, string? Error = null, DateTimeOffset? SelfUpdatedUtc = null, string? SelfUpdatedFrom = null);

/// <summary>Programm, zu dem eine Erweiterung ein Paket kennt.</summary>
/// <param name="Source">Kurzname der Paketquelle.</param>
/// <param name="App">Kennung des Programms in der Software-Liste.</param>
/// <param name="Version">Neueste Version des Pakets.</param>
/// <param name="Sure">Das Paket ist sicher dasselbe Programm.</param>
/// <param name="Newer">Das Paket ist neuer als das installierte Programm.</param>
/// <param name="Elsewhere">Andere Quelle, die das Programm schon aktuell hält, z. B. winget (ab Agent 0.70.0).</param>
/// <param name="Managed">Schon über diese Paketquelle installiert.</param>
public sealed record PackageMatchDto(string Source, string App, string Package, string Name, string? Installed, string Version, bool Sure, bool Newer, bool Managed = false, string? Title = null, string? Elsewhere = null);

/// <summary>Auftrag, eine Fernwartungssitzung über das Relay aufzubauen.</summary>
/// <param name="ViewOnly">Der Techniker sieht nur zu (ab 0.61.0 für den Text der Frage).</param>
/// <param name="User">Frage und Meldung am Gerät (ab Agent 0.61.0), null = beides nicht.</param>
/// <param name="Background">Hintergrundmodus statt des Bildschirms (ab Agent 0.74.0). Ältere Agents dürfen das nie bekommen, sie zeigten sonst den echten Bildschirm.</param>
/// <param name="Sealed">Der Browser beginnt mit dem Schlüsselaustausch (ab Agent 0.107.0). Der Server sieht dann keine Eingaben mehr und kann nichts filtern, das macht der Agent.</param>
/// <param name="Deny">Arten von Nachrichten, die der Agent vom Browser nicht annehmen darf (ab Agent 0.107.0), siehe <see cref="RemoteDesktopProtocol"/>.</param>
public sealed record RemoteDesktopRequest(Guid SessionId, string RequestedBy, bool ViewOnly = false, RemoteUserDto? User = null, bool Background = false, bool Sealed = false, IReadOnlyList<int>? Deny = null)
{
    /// <summary>Darf der Browser diese Nachricht schicken?</summary>
    public bool Allows(byte type) => (!ViewOnly || RemoteDesktopProtocol.IsViewOnlyAllowed(type)) && Deny?.Contains(type) != true;
}

/// <summary>Was der Benutzer am Gerät von einer Fernwartung mitbekommt.</summary>
/// <param name="Ask">Erst verbinden, wenn er zustimmt. Das setzt der Agent durch.</param>
/// <param name="Seconds">Wartezeit der Frage.</param>
/// <param name="ConnectAfter">Ohne Antwort verbinden statt ablehnen.</param>
/// <param name="Nobody">Ist niemand angemeldet, ohne Frage verbinden.</param>
/// <param name="Notice">Meldung zeigen, solange jemand verbunden ist.</param>
/// <param name="Logo">Bild als Base64 (PNG oder JPEG), null = Logo von Bastion.</param>
/// <param name="LockAfter">Nach der letzten Sitzung den Bildschirm sperren (ab Agent 0.77.0).</param>
/// <param name="ShowDuration">Am Ende kurz zeigen, wie lange es gedauert hat (ab Agent 0.77.0).</param>
public sealed record RemoteUserDto(bool Ask, int Seconds, bool ConnectAfter, bool Nobody, bool Notice, string Company = "", string Color = "", string? Logo = null, bool LockAfter = false, bool ShowDuration = false);

/// <summary>Ausgang der Frage am Gerät.</summary>
public static class RemoteAnswers
{
    public const string Accepted = "accepted", Declined = "declined", TimeoutConnected = "timeout.connected", TimeoutDeclined = "timeout.declined",
        NobodyConnected = "nobody.connected", NobodyDeclined = "nobody.declined", Failed = "failed";

    /// <summary>Ab Agent 0.107.0: was der Techniker in der laufenden Sitzung macht. Mit Verschlüsselung erfährt es der Server nur so.</summary>
    public const string InputLocked = "input.locked", InputFree = "input.free", RecordStarted = "record.started", RecordStopped = "record.stopped";
}

/// <summary>Angebot einer neuen Agent-Version. Die Signatur deckt Plattform, Version und SHA-256 des Pakets ab.</summary>
/// <param name="Now">Von Hand angestoßen: Die Wartezeit nach einem gescheiterten Versuch entfällt (ab 0.59.0).</param>
public sealed record UpdateOfferDto(string Version, string RuntimeIdentifier, string Sha256, long SizeBytes, string Signature, bool Now = false);

/// <param name="Stage">Siehe <see cref="AgentUpdateStage"/>.</param>
public sealed record AgentUpdateReportDto(string Version, string Stage, string? Message = null);

/// <summary>Stand des Wächters (ab Agent 0.88.0).</summary>
/// <param name="Kind">Siehe <see cref="GuardKind"/>.</param>
/// <param name="Problem">Warum er nicht aufpasst. Ist <paramref name="Active"/> wahr, fehlt nur ein Teil, etwa die geplante Aufgabe.</param>
/// <param name="PausedUntilUtc">null bei einer Pause heißt: bis jemand sie beendet.</param>
public sealed record GuardStatusDto(string Kind, bool Active, string? Problem = null, bool Paused = false, DateTimeOffset? PausedUntilUtc = null, string? PausedBy = null);

/// <summary>Ein Eingriff des Wächters.</summary>
/// <param name="Reason">Siehe <see cref="GuardReason"/>.</param>
/// <param name="DownSinceUtc">Seit wann der Agent nicht lief oder nichts mehr tat, soweit bekannt.</param>
/// <param name="Detail">Beim Beenden das Programm, von dem es ausging, beim Absturz die Fehlermeldung.</param>
public sealed record GuardEventDto(string Id, DateTimeOffset AtUtc, string Reason, DateTimeOffset? DownSinceUtc = null, string? Detail = null);

public sealed record GuardReportDto(GuardStatusDto Status, IReadOnlyList<GuardEventDto>? Events = null);

/// <summary>
/// Zusatzprogramm, das der Server für den Agent bereithält (z. B. portable PowerShell 7, ffmpeg).
/// Signiert wie Updates, siehe <see cref="UpdateSignature.ToolPayload"/>.
/// </summary>
/// <param name="Source">Offizielle Adresse im Internet (ab 0.80.0). Der Agent versucht sie zuerst und nimmt sonst das Paket vom Server.</param>
/// <param name="Now">Von Hand angestoßen: Auch nach einem gescheiterten Versuch sofort noch einmal.</param>
public sealed record ToolOfferDto(string Name, string Version, string RuntimeIdentifier, string Sha256, long SizeBytes, string Signature, ToolSourceDto? Source = null, bool Now = false);

/// <summary>Dasselbe Programm direkt beim Herausgeber. Die Datei kann anders gepackt sein und hat deshalb eine eigene Prüfsumme samt Signatur.</summary>
public sealed record ToolSourceDto(string Url, string Sha256, long SizeBytes, string Signature);

/// <summary>Was von einem Zusatzprogramm auf dem Gerät liegt (ab 0.80.0).</summary>
/// <param name="Version">Von Bastion eingerichtete Version, null = keine.</param>
/// <param name="From">Woher sie kam: <see cref="Internet"/> oder <see cref="Server"/>.</param>
/// <param name="Own">Auf dem Gerät selbst installiert (PowerShell 7). Bastion lässt es in Ruhe und richtet kein eigenes ein.</param>
public sealed record ToolStateDto(string Name, string? Version, string? From = null, string? FailedVersion = null, string? Error = null, string? Own = null)
{
    public const string Internet = "internet", Server = "server";
}

/// <summary>
/// Auftrag an den Agent aus dem „…“-Menü der Geräteseite. Der Agent antwortet mit <see cref="AgentActionResult"/>.
/// </summary>
/// <param name="Kind">Siehe <see cref="AgentActions"/>.</param>
/// <param name="Args">Parameter je nach Auftrag (z. B. "delay", "message", "timezone", "macs", "lines").</param>
public sealed record AgentActionRequest(string Kind, IReadOnlyDictionary<string, string> Args, string RequestedBy);

/// <param name="Output">Optionaler Text, z. B. das Agent-Log.</param>
/// <param name="Partial">Bereiche, bei denen etwas nicht geantwortet hat (ab Agent 0.80.1): anzeigen, aber nicht über den gespeicherten Stand schreiben.</param>
public sealed record AgentActionResult(bool Ok, string Message, string? Output = null, IReadOnlyList<string>? Partial = null);

/// <summary>Ergebnis eines Auftrags, den der Agent im Hintergrund ausgeführt hat (ab 0.46.0).</summary>
/// <param name="Reboot">Windows braucht nach diesen Updates einen Neustart (ab Agent 0.94.0), null = unbekannt oder etwas anderes.</param>
/// <param name="Partial">Windows Update hat nicht alles fehlerfrei installiert, aber auch nicht alles verfehlt (ab Agent 0.94.5).</param>
public sealed record JobResultDto(string JobId, bool Ok, string Message, bool? Reboot = null, bool Partial = false);

public static class AgentActions
{
    /// <summary>So beginnt <see cref="AgentActionResult.Output"/>, wenn der Agent das Ergebnis später per ReportJobResult nachreicht.</summary>
    public const string JobPrefix = "job:";
    /// <summary>So beginnt <see cref="AgentActionResult.Output"/> bei einem Fehler, zu dem der Agent gleich Ursache und Protokoll nachreicht (ab 0.82.0).</summary>
    public const string ReportPrefix = "report:";

    /// <summary>
    /// Skript ausführen, das ein KI-Befehl oder ein KI-Programm mitbringt (ab Agent 0.93.0): Args id, shell (<see cref="ScriptShells"/>), script und limit (Sekunden).
    /// Der Agent antwortet gleich mit <see cref="JobPrefix"/> und meldet die Ausgabe später über ReportScript. Das Skript gehört nie ins Log.
    /// </summary>
    public const string ScriptRun = "script.run";

    /// <summary>
    /// Bedingungen zu Dateien und zur Registrierung (ab Agent 0.106.0): Args items (JSON-Liste aus „file|Pfad“ und „registry|Schlüssel\\Name“, höchstens <see cref="PathFactDto.Max"/>).
    /// Der Agent sieht nur genau dort nach. Ausgabe: JSON-Objekt aus Eintrag und <see cref="PathFactDto"/>.
    /// </summary>
    public const string ConditionPaths = "condition.paths";

    /// <summary>Geladene Werkzeuge im Hintergrundmodus erneuern (ab Agent 0.78.0): Args session, tools (JSON-Liste aus <see cref="BackgroundLaunch"/>). Das Ergebnis kommt als Auftrag nach.</summary>
    public const string BackgroundRefresh = "background.refresh";
    /// <summary>Programm im Hintergrundmodus starten (ab Agent 0.74.0): Args session, launch (JSON <see cref="BackgroundLaunch"/>).</summary>
    public const string BackgroundRun = "background.run";

    /// <summary>
    /// Checks (ab Agent 0.81.0): Args op (test, run). test misst einmal, ohne den Check anzulegen, mit check (JSON <see cref="CheckDto"/>) und sensor (JSON
    /// <see cref="SensorOfferDto"/>). run führt die Checks mit den Kennungen aus ids (kommagetrennt, leer = alle) sofort aus. Output: JSON-Liste von <see cref="CheckResultDto"/>.
    /// </summary>
    public const string Check = "check";

    /// <summary>Verknüpfung aufheben: Args userId.</summary>
    public const string ConnectUnlink = "connect.unlink";
    /// <summary>SSH, RDP oder VPN von diesem Rechner aus öffnen: Args userId, mode, ticket.</summary>
    public const string ConnectOpen = "connect.open";
    /// <summary>Am Bildschirm fragen, ob das ein Computer des Benutzers werden soll (ab Agent 0.104.0): Args userId, userName, seconds. Output: Konto, das zugestimmt hat.</summary>
    public const string ConnectLink = "connect.link";

    /// <summary>Netz des Geräts durchsuchen (ab 0.61.2): Args op (start, state), bei start ports (kommagetrennt), ranges (ab 0.61.3, siehe <see cref="ScanRanges"/>, leer = Netz des Geräts) und local (1 = dessen Netz zusätzlich). Output: JSON <see cref="NetScanDto"/>.</summary>
    public const string NetScan = "net.scan";
    /// <summary>Erreicht das Gerät diese Netze (nets, durch Komma getrennt)? Antwort: <see cref="NetCheckDto"/> (ab 0.84.0).</summary>
    public const string NetCheck = "net.check";
    /// <summary>Einen Teil des Inventars sofort neu melden (ab Agent 0.84.0): Args section, siehe <see cref="LiveSections"/>.</summary>
    public const string InventorySection = "inventory.section";
    /// <summary>
    /// Geräte ohne Agent abfragen (ab 0.62.0): Args targets, JSON-Liste von <see cref="NetDeviceTarget"/>. Output: JSON-Liste von <see cref="NetDeviceResult"/>.
    /// Die Args enthalten Zugangsdaten und dürfen nie ins Log.
    /// </summary>
    public const string NetDevice = "net.device";
    /// <summary>Eigene Schnittstellen mit ihren Zählern lesen (ab Agent 0.87.0). Output: JSON <see cref="AgentPortsDto"/>.</summary>
    public const string NetPorts = "net.ports";
    /// <summary>Router über TR-064 steuern (ab 0.63.0): Args command, JSON <see cref="Tr064Command"/>. Output: JSON <see cref="Tr064Answer"/>. Auch hier nie die Args ins Log.</summary>
    public const string NetControl = "net.control";
    /// <summary>Gerät ohne Agent über SSH abfragen oder steuern (ab Agent 0.87.0): Args order, JSON <see cref="SshOrder"/>. Output: <see cref="SshAnswer.Pack"/>. Weder Args noch Ausgaben gehören ins Log.</summary>
    public const string Ssh = "net.ssh";
    /// <summary>REST-Schnittstelle eines Geräts ohne Agent aufrufen (ab Agent 0.87.0): Args order, JSON <see cref="RestOrder"/>. Output: <see cref="RestAnswer"/>, gepackt. Weder Args noch Ausgaben gehören ins Log.</summary>
    public const string Rest = "net.rest";
    /// <summary>
    /// NetFlow und IPFIX von Routern empfangen (ab Agent 0.87.0): Args port, sources (erlaubte Absender, mit Komma). Output: <see cref="FlowAnswer"/>, gepackt.
    /// Der Agent lauscht ab der ersten Frage und hört auf, wenn der Server fünf Minuten nicht mehr fragt. Leere sources beenden es sofort.
    /// </summary>
    public const string Flow = "net.flow";
    /// <summary>
    /// Meldungen empfangen, die Geräte von sich aus schicken (SNMP-Traps, ab Agent 0.105.0): Args port, sources (Namen oder IP-Adressen der Absender, mit Komma). Output und Ende wie bei
    /// <see cref="Flow"/>, nur steht in From der Absender so, wie ihn der Server genannt hat. In einem Paket steckt die Community, deshalb gehört die Ausgabe nicht ins Log.
    /// </summary>
    public const string SnmpTraps = "net.traps";

    /// <summary>Alle SNMP-Werte eines Geräts ohne Agent lesen (ab 0.78.0): Args op (start, stop), bei start order (JSON <see cref="SnmpWalkOrder"/>), bei stop id. Die Werte kommen in Teilen über ReportSnmpWalk.</summary>
    public const string SnmpWalk = "net.walk";
    /// <summary>
    /// Der Agent soll einen früheren Eintrag desselben Geräts weiterführen (ab 0.65.0): Args id, secret. Er speichert sie und verbindet sich
    /// damit neu. Das Geheimnis steht in den Args, sie gehören nie ins Log.
    /// </summary>
    public const string Rejoin = "agent.rejoin";
    /// <summary>Linux und macOS: zurück auf den bisherigen .NET-Agent, der seit dem Umstieg auf Go auf dem Gerät liegt (ab 0.86.0). Keine Args.</summary>
    public const string OldAgent = "agent.old";

    /// <summary>Nur den Dienst des Agents neu starten (ab Agent 0.72.0).</summary>
    public const string AgentRestart = "agent.restart";

    /// <summary>Wächter pausieren (ab Agent 0.88.0): Args minutes, 0 = fortsetzen, leer = bis jemand ihn fortsetzt.</summary>
    public const string GuardPause = "guard.pause";

    /// <summary>
    /// Name im Betriebssystem ändern (ab Agent 0.83.0): Args name, bei Geräten in einer Domäne wahlweise joinUser und joinPassword. Windows braucht danach einen Neustart, der ist
    /// ein eigener Auftrag.
    /// </summary>
    public const string ComputerName = "computername";

    /// <summary>Neustart: Args delay (Sekunden), message (optional).</summary>
    public const string Restart = "restart";
    /// <summary>Herunterfahren: Args wie <see cref="Restart"/>.</summary>
    public const string Shutdown = "shutdown";
    /// <summary>Benachrichtigung an angemeldete Benutzer: Args title, message, timeout (Sekunden).</summary>
    public const string Message = "message";
    /// <summary>Zeitzone setzen: Args timezone (IANA-ID, z. B. Europe/Berlin).</summary>
    public const string TimeZone = "timezone";
    /// <summary>Wake-on-LAN-Paket ins lokale Netz senden: Args macs (kommagetrennt).</summary>
    public const string WakeOnLan = "wol";
    /// <summary>Letzte Zeilen des Agent-Logs: Args lines, level. Ab Agent 0.74.0 mit page=1 in Teilen (cursor, q), Output dann <see cref="AgentLogPage"/>.</summary>
    public const string Log = "log";
    /// <summary>Ausführliches Log (ab Agent 0.74.0): Args on (1, 0; ohne nur abfragen). Output: Ende als Zeitpunkt, leer = aus.</summary>
    public const string LogVerbose = "log.verbose";
    /// <summary>Wer am Gerät angemeldet ist und chatten kann, als Liste von <see cref="ChatPersonDto"/> (ab Agent 0.74.0).</summary>
    public const string ChatPeople = "chat.people";
    /// <summary>Nachricht im eigenen Fenster mit Rückmeldung (ab Agent 0.75.0), „notice“ = <see cref="NoticeDto"/> als JSON. Davor <see cref="Message"/>.</summary>
    public const string Notice = "notice";
    /// <summary>Windows-Ereignisprotokolle auflisten. Output: JSON-Liste von <see cref="EventLogInfo"/>.</summary>
    public const string EventLogs = "events.logs";
    /// <summary>Ereignisse lesen (neueste zuerst): Args log, levels (z. B. "1,2,3"), before (Datensatznummer), max, search, eventId.
    /// Output: JSON <see cref="EventPage"/>.</summary>
    public const string Events = "events.query";
    /// <summary>Registrierung lesen: Args path ("" = Hauptschlüssel), user (SID für HKEY_CURRENT_USER, auch bei den übrigen Aufträgen, ab Agent 0.68.0). Output: JSON <see cref="RegistryKeyDto"/>.</summary>
    public const string RegistryList = "reg.list";
    /// <summary>Wert setzen: Args path, name, type (REG_SZ …), data.</summary>
    public const string RegistrySet = "reg.set";
    /// <summary>Löschen: Args path, name (Wert) oder ohne name den ganzen Schlüssel.</summary>
    public const string RegistryDelete = "reg.delete";
    /// <summary>Unterschlüssel anlegen: Args path, name.</summary>
    public const string RegistryCreateKey = "reg.createkey";
    /// <summary>
    /// Werkzeuge der Registrierung (ab 0.79.0): Args op. rename (path, user, name alt, to neu; ohne name der Schlüssel selbst), permissions (path, user),
    /// search (query als JSON <see cref="RegistryQuery"/>), export (path, user oder id einer Suche), state (id, from), stop (id). Suche und Export antworten mit <see cref="RegistryJobDto"/>.
    /// </summary>
    public const string RegistryTool = "reg.tool";

    /// <summary>Prozesse und Auslastung. Output: JSON <see cref="ProcessSnapshot"/>.</summary>
    public const string Processes = "proc.list";
    /// <summary>Prozess beenden: Args pid, tree ("1" = mit Unterprozessen).</summary>
    public const string ProcessKill = "proc.kill";
    /// <summary>Dienste auflisten. Output: JSON-Liste von <see cref="ServiceDto"/>.</summary>
    public const string Services = "svc.list";
    /// <summary>Dienst steuern: Args name, op (start, stop, restart, starttype), bei starttype type (auto, delayed, manual, disabled; Linux nur auto und manual). Ab 0.79.0 auch inspect, delete, deleted und restore (id).</summary>
    public const string ServiceControl = "svc.control";

    /// <summary>
    /// Reiter „System“ (ab 0.78.0): Sicherheit, Netzwerk, offene Ports, Freigaben, Drucker, Treiber, Zertifikate und Fehler aus dem Ereignisprotokoll.
    /// Kommen nur mit dem Inventar oder zusammen über <see cref="SystemList"/>. Args kind, leer = alle. Output: JSON, Art → Stand.
    /// </summary>
    public const string SystemList = "sys.list", SystemSecurity = "sys.security", SystemNetwork = "sys.network", SystemPorts = "sys.ports", SystemShares = "sys.shares", SystemPrinters = "sys.printers",
        SystemDrivers = "sys.drivers", SystemCertificates = "sys.certs", SystemEvents = "sys.events";
    /// <summary>Bereiche mit eigener Form, dazu alle aus <see cref="SystemAreas"/> (ab 0.79.0).</summary>
    public static readonly IReadOnlyList<string> SystemKinds = [SystemSecurity, SystemNetwork, SystemPorts, SystemShares, SystemPrinters, SystemDrivers, SystemCertificates, SystemEvents, AvArea.Area, .. SystemAreas.All.Select(a => a.Kind)];
    /// <summary>
    /// Etwas in einem Bereich des Reiters „System“ ändern (ab 0.79.0): Args area (Art des Bereichs), op und data (JSON, je nach Bereich).
    /// Output ist bei einer Abfrage die Antwort, nach einer Änderung der neue Stand des Bereichs wie bei <see cref="SystemList"/>.
    /// </summary>
    public const string SystemAction = "sys.action";
    /// <summary>Dienst im Reiter „Serverrollen“ neu lesen (ab Agent 0.98.0): Args service (<see cref="ServerService.Key"/>). Output: <see cref="ServiceStateDto"/>.</summary>
    public const string RoleList = "srv.list";
    /// <summary>
    /// Etwas an einem Dienst abfragen oder ändern (ab Agent 0.98.0): Args service, op (<see cref="ServiceOp.Key"/>), ids (JSON-Liste) und values (JSON-Objekt).
    /// Output: <see cref="ServiceReplyDto"/>.
    /// </summary>
    public const string RoleAction = "srv.action";
    /// <summary>Überschrift eines Bereichs im Reiter „System“, null = gehört nicht dazu.</summary>
    public static string? SystemTitle(string kind) => kind switch
    {
        SystemSecurity => "Sicherheit", SystemNetwork => "Netzwerk", SystemPorts => "Offene Ports", SystemShares => "Freigaben", SystemPrinters => "Drucker", SystemDrivers => "Treiber",
        SystemCertificates => "Zertifikate", SystemEvents => "Fehler und Warnungen", AvArea.Area => "Virenscanner", _ => SystemAreas.Find(kind)?.Title,
    };
    /// <summary>Einzelheiten aller VMs, Gäste oder Container (ab 0.78.0): JSON, Kennung → Einzelheiten.</summary>
    public const string HyperVDetails = "hv.details", ProxmoxDetails = "pve.details", ProxmoxAllSnapshots = "pve.snaps", DockerDetails = "docker.details";

    /// <summary>Größter Stand je Reiter in <see cref="InventoryDto.Snapshots"/> (ab 0.46.0); größere lässt der Agent weg.</summary>
    public const int MaxSnapshotChars = 300_000;

    /// <summary>Ganze Konfiguration einer OPNsense oder pfSense (ab 0.81.0). Output: JSON mit title, account, changed, version, size, sha256 und data (gzip, Base64). Enthält Geheimnisse, nie ins Log.</summary>
    public const string FirewallConfig = "opn.config";
    /// <summary>Einstellungen einer OPNsense lesen (ab Agent 0.89.0): Args plan (JSON mit areas, legacy und calls). Output: gzip, Base64. Kennwörter und private Schlüssel fehlen darin.</summary>
    public const string OpnRead = "opn.read";
    /// <summary>Aktion einer OPNsense aufrufen, die an den Einstellungen nichts ändert, etwa Gutscheine erzeugen (ab Agent 0.89.0): Args plan (JSON mit calls). Output wie <see cref="OpnRead"/>.</summary>
    public const string OpnCall = "opn.call";
    /// <summary>Einstellungen einer OPNsense ändern (ab Agent 0.89.0): Args plan. Der Agent sichert vorher und nimmt alles zurück, wenn Bastion danach nicht mehr erreichbar ist.</summary>
    public const string OpnChange = "opn.change";
    /// <summary>Stand der letzten Änderung abfragen, sie behalten oder zurücknehmen (ab Agent 0.89.0): Args op (state, keep, undo), id.</summary>
    public const string OpnGuard = "opn.guard";

    /// <summary>Installierte Anwendungen. Output: JSON-Liste von <see cref="SoftwareDto"/>.</summary>
    public const string Software = "sw.list";
    /// <summary>Anwendung still deinstallieren: Args id (aus <see cref="SoftwareDto.Id"/>).</summary>
    public const string SoftwareUninstall = "sw.uninstall";
    /// <summary>Laufwerke aus Sicht von BitLocker (ab 0.55.0). Output: JSON <see cref="BitLockerStatusDto"/>.</summary>
    public const string BitLockerStatus = "bl.status";
    /// <summary>
    /// BitLocker steuern (ab 0.55.0): Args drive, op. prepare legt den Wiederherstellungsschlüssel an (Output: JSON <see cref="BitLockerPreparedDto"/>),
    /// encrypt startet nur mit dessen Kennung (keyId, full, test), cancel nimmt ihn zurück (keyId), suspend (restarts 0 bis 15), resume, decrypt (clear).
    /// </summary>
    public const string BitLockerAction = "bl.action";

    /// <summary>Installierte Rollen und Features. Output: JSON-Liste von <see cref="RoleDto"/>.</summary>
    public const string Roles = "roles.list";
    /// <summary>Virtuelle Maschinen. Output: JSON-Liste von <see cref="VmDto"/>.</summary>
    public const string HyperVList = "hv.list";
    /// <summary>Details einer VM: Args id. Output: JSON <see cref="VmDetailDto"/>.</summary>
    public const string HyperVDetail = "hv.detail";
    /// <summary>VM steuern: Args id, op (start, stop, shutdown, pause, resume, save, checkpoint, restore, deletecheckpoint), name, checkpoint.</summary>
    public const string HyperVAction = "hv.action";
    /// <summary>Hyper-V: vmconnect für eine VM in der Sitzung am Bildschirm starten (ab 0.22.0). Args: id.</summary>
    public const string HyperVConsole = "hv.console";

    /// <summary>Angemeldete Benutzer eines Terminalservers (ab 0.46.0). Output: JSON-Liste von <see cref="TerminalSessionDto"/>.</summary>
    public const string TerminalSessions = "ts.list";
    /// <summary>Benutzer am Terminalserver abmelden (ab 0.46.0): Args id (Sitzung), user (muss noch in dieser Sitzung angemeldet sein).</summary>
    public const string TerminalLogoff = "ts.logoff";

    /// <summary>Lokale Benutzer bzw. AD-Benutzer auf Domänencontrollern. Output: JSON <see cref="LocalUsersDto"/>.</summary>
    public const string LocalUsers = "users.list";
    /// <summary>Benutzer ändern: Args op (create, password, admin, enable, disable, unlock), name, fullname, password, admin (1/0), mustchange (1/0).
    /// Auf Domänencontrollern gelten die Aktionen für AD-Benutzer (nur password, unlock, enable, disable).</summary>
    public const string LocalUserAction = "users.action";
    /// <summary>Updates: zuletzt gesuchter Stand und laufender Auftrag. Beim kleinen Agent (ab 0.85.0) heißt Args scan = 1 „jetzt neu suchen“. Output: JSON <see cref="UpdateStateDto"/>.</summary>
    public const string Updates = "updates.list";
    /// <summary>Updates steuern: Args op (scan, install; unter Windows auch appscan, appinstall, appupgrade, appuninstall mit id "winget:…", wingetinstall, sourceinstall), ids (durch Komma getrennt, leer = alle verfügbaren).</summary>
    public const string UpdateAction = "updates.action";
    /// <summary>Eigenes Paket installieren, aktualisieren oder deinstallieren (ab Agent 0.98.0), siehe <see cref="OwnPackageOrder"/>.</summary>
    public const string OwnPackage = "packages.own";
    /// <summary>
    /// Vorgaben aus dem Patchmanagement (nur Windows, ab Agent 0.94.0): Args hold (1 = automatische Updates von Windows aus, 0 = so wie vorher) und
    /// blocked (gesperrte Updates, durch Komma getrennt). Der Agent merkt sich beides.
    /// </summary>
    public const string PatchState = "patch.state";
    /// <summary>
    /// Neustart nach Updates mit Rückfrage beim Benutzer (nur Windows, ab Agent 0.94.0): Args postpone (1 = darf verschieben), asks (so oft wird gefragt),
    /// every (Minuten bis zur nächsten Frage). Wie es ausgeht, kommt als Auftrag nach.
    /// </summary>
    public const string PatchRestart = "patch.restart";
    /// <summary>Paketquelle von diesem Gerät aus testen (ab 0.70.0): Args repository, JSON <see cref="PackageRepositoryDto"/>. Mit Zugangsdaten, nie ins Log.</summary>
    public const string PackageTest = "packages.test";

    /// <summary>Suche in einer Paketquelle: Args manager (z. B. winget), q. Output: JSON-Liste von <see cref="AppVersionDto"/>.</summary>
    public const string AppSearch = "apps.search";
    /// <summary>Verfügbare Versionen eines Pakets (ab 0.23.0). Args: manager, id.</summary>
    public const string AppVersions = "apps.versions";
    /// <summary>
    /// Paketlisten der eingerichteten Repositorys (nur APT und DNF, ab Agent 0.96.0). Ohne Args: JSON-Liste von <see cref="PackageFeedDto"/>. Mit feed (deren Id): alle Pakete daraus,
    /// ein Paket je Zeile, die Spalten Name, Versionen (neueste zuerst, durch Leerzeichen getrennt) und Beschreibung mit Tabulator getrennt, das Ganze gepackt (<see cref="Packed"/>).
    /// </summary>
    public const string AppCatalog = "apps.catalog";

    /// <summary>
    /// Active Directory, Gruppenrichtlinien und Entra Connect lesen (ab Agent 0.98.0): Args op. state (kind aus <see cref="AdKinds"/>), detail (id, Output
    /// <see cref="AdDetailDto"/>) und policy (id, Output <see cref="GpoContentDto"/>). Den Baum packt der Agent mit <see cref="Packed"/>.
    /// </summary>
    public const string AdRead = "ad.read";
    /// <summary>
    /// Verzeichnis ändern (ab Agent 0.98.0): Args op aus <see cref="AdOps"/>, ids (durch Komma getrennt), data (JSON <see cref="AdChangeDto"/>), password und admin (1 = darf auch Admin-Konten).
    /// Output: JSON-Liste von <see cref="AdChangedDto"/>. Kennwort und Angaben gehören nie ins Log.
    /// </summary>
    public const string AdAction = "ad.action";
    /// <summary>Entra Connect steuern (ab Agent 0.98.0): Args op aus <see cref="EntraOps"/>.</summary>
    public const string EntraAction = "entra.action";
    /// <summary>Gruppenrichtlinien auf dem Gerät neu laden, wie gpupdate (ab Agent 0.98.0). Keine Args.</summary>
    public const string GpoRefresh = "gpo.refresh";

    /// <summary>Docker-Container. Output: JSON-Liste von <see cref="ContainerDto"/>.</summary>
    public const string DockerList = "docker.list";
    /// <summary>Container steuern: Args id, op (start, stop, restart, pause, unpause).</summary>
    public const string DockerAction = "docker.action";
    /// <summary>Letzte Log-Zeilen eines Containers: Args id, tail. Output: Text.</summary>
    public const string DockerLogs = "docker.logs";
    /// <summary>Einzelheiten zu einem Container (ab 0.68.0): Args id. Output: JSON <see cref="ContainerDetailDto"/>.</summary>
    public const string DockerDetail = "docker.detail";
    /// <summary>Proxmox: VMs und Container (LXC). Output: JSON-Liste von <see cref="PveGuestDto"/>.</summary>
    public const string ProxmoxList = "pve.list";
    /// <summary>Snapshots eines Gasts: Args id (z. B. qemu/100), node. Output: JSON-Liste von <see cref="PveSnapshotDto"/>.</summary>
    public const string ProxmoxSnapshots = "pve.snapshots";
    /// <summary>Einzelheiten zu einem Gast (ab 0.68.0): Args id, node. Output: JSON <see cref="PveDetailDto"/>.</summary>
    public const string ProxmoxDetail = "pve.detail";
    /// <summary>Gast steuern: Args id, node, op (start, shutdown, stop, reboot, suspend, resume, snapshot, rollback, delsnapshot), name, description.</summary>
    public const string ProxmoxAction = "pve.action";

    /// <summary>Firewall mit Profilen und Regeln (ab 0.66.0). Output: <see cref="FirewallDto"/>, gepackt mit <see cref="FirewallDto.Pack"/>.</summary>
    public const string Firewall = "fw.list";
    /// <summary>
    /// Firewall ändern (ab 0.66.0): Args op. profile (profile, on), rule (id, on), delete (id), add und edit (id bei edit; name, dir in/out,
    /// action allow/block, scopes, protocol, port, program, remote). Output wie <see cref="Firewall"/> mit dem neuen Stand.
    /// </summary>
    public const string FirewallAction = "fw.action";

    /// <summary>Autostart und geplante Aufgaben (ab 0.71.0). Output: <see cref="AutostartDto"/>, gepackt mit <see cref="AutostartDto.Pack"/>.</summary>
    public const string Autostart = "auto.list";
    /// <summary>
    /// Args op (toggle mit on, run; ab 0.72.0 delete, edit und create mit plan, plan) und id. Output wie <see cref="Autostart"/> mit dem neuen Stand,
    /// bei „plan“ die Aufgabe zum Bearbeiten als <see cref="TaskPlanDto"/>.
    /// </summary>
    public const string AutostartAction = "auto.action";
    /// <summary>Speedtest (ab 0.71.0): Args op (start, state, stop ab 0.76.0), bei start target (<see cref="SpeedTestTargets"/>). Output: JSON <see cref="SpeedTestDto"/>.</summary>
    public const string SpeedTest = "net.speed";
    /// <summary>Schwachstellen-Scan (ab Agent 0.73.0). op = start (files=1: auch Programme ohne Installation und Setup-Dateien suchen) oder state; Antwort VulnScanDto.</summary>
    public const string VulnScan = "vuln.scan";
    /// <summary>Verwaltetes Admin-Konto (ab Agent 0.74.0). op = check, set, rename oder open; account, existing, bei set dazu id, password und old. Ab 0.75.0 dazu identity und known (Kennung und Name des eigenen Kontos), hide, demand, offline und open (Minuten). Antwort AdminAccountReply.</summary>
    public const string AdminAccount = "admin.account";
    /// <summary>Lokale Gruppen (ab Agent 0.75.0). op = read, check oder apply; bei den letzten beiden steht in order ein <see cref="GroupOrder"/> als JSON. Ab 0.77.0 member: group, sid oder name, add = 1/0.</summary>
    public const string LocalGroups = "local.groups";
    /// <summary>Ordner auf dem Gerät ansehen (ab Agent 0.77.0). path = Ordner, leer = Laufwerke. Antwort <see cref="FolderListDto"/>.</summary>
    public const string Folders = "folders.list";

    /// <summary>Höchstens so viel Text in einer Antwort (SignalR-Nachrichten sind auf 256 KB begrenzt).</summary>
    public const int MaxOutputChars = 200_000;
    /// <summary>Das Agent-Log darf länger sein (ab 0.72.0), muss aber in eine Nachricht an den Server passen.</summary>
    public const int MaxLogChars = 1_500_000;
}

/// <param name="Path">Dieser Ordner; leer = Liste der Laufwerke.</param>
/// <param name="Parent">Ordner darüber; leer = Liste der Laufwerke, null = ganz oben.</param>
/// <param name="More">Es gibt mehr, als hier steht.</param>
public sealed record FolderListDto(string Path, string? Parent, IReadOnlyList<FolderEntryDto> Folders, bool More = false);
/// <param name="Label">Bezeichnung des Laufwerks.</param>
public sealed record FolderEntryDto(string Name, string Path, bool Hidden, string? Label);

public sealed record EventLogInfo(string Name, long? Records);

public sealed record EventEntryDto(long RecordId, DateTimeOffset? Time, int Level, string LevelName, string Provider, int EventId,
    string Task, string User, string Message);

/// <param name="More">Es gibt ältere Einträge; nächste Seite mit before = kleinste RecordId.</param>
public sealed record EventPage(string Log, IReadOnlyList<EventEntryDto> Entries, bool More);

public sealed record RegistryValueDto(string Name, string Type, string Display, string Data);

public sealed record RegistryKeyDto(string Path, IReadOnlyList<string> SubKeys, IReadOnlyList<RegistryValueDto> Values,
    IReadOnlyList<RegistryUserDto>? Users = null);

/// <summary>Benutzer für die Auswahl unter HKEY_CURRENT_USER.</summary>
/// <param name="Active">Sitzt gerade am Gerät, wird vorausgewählt.</param>
/// <param name="Loaded">Angemeldet, sein Zweig ist unter HKEY_USERS geladen.</param>
public sealed record RegistryUserDto(string Sid, string Name, bool Active, bool Loaded);

/// <summary>Ein laufender Prozess. Cpu in Prozent der Gesamtleistung aller Kerne.</summary>
public sealed record ProcessDto(int Pid, string Name, double Cpu, long Memory, string? User, int Session);

/// <summary>Installierte Anwendung. Source: msi, msi32, exe, exe32, dpkg, rpm, flatpak, snap. Scope: machine oder user.</summary>
/// <param name="Detail">Kurzbeschreibung bzw. Kennung unter dem Namen (Linux, ab Agent 0.78.0).</param>
/// <param name="FromSource">Quellpaket (dpkg, rpm; ab Agent 0.73.0). Die Distributionen führen Schwachstellen je Quellpaket. „-“: gehört nicht dazu, z. B. ein Kernel, der gerade nicht läuft.</param>
/// <param name="SourceVersion">Version des Quellpakets, bei rpm mit Epoche.</param>
/// <param name="File">Programmdatei und ihre eigene Version (Windows, ab Agent 0.73.0). Manche Programme aktualisieren sich, ohne den Eintrag in der Registrierung zu ändern.</param>
public sealed record SoftwareDto(string Id, string Name, string? Version, string? Publisher, string? Location, string Source, string Scope,
    string? User, DateOnly? Installed, long? SizeBytes, bool CanUninstall,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? FromSource = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? SourceVersion = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? File = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? FileVersion = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Detail = null);

/// <summary>Programm ohne Installation oder Setup-Datei, gefunden beim Schwachstellen-Scan (ab Agent 0.73.0).</summary>
/// <param name="Kind">portable oder setup.</param>
/// <param name="Copies">Wie oft dieselbe Version noch vorkommt.</param>
/// <param name="Others">Wo die weiteren Kopien liegen, höchstens <see cref="MaxOthers"/> (ab Agent 0.75.0).</param>
public sealed record FoundProgramDto(string Kind, string Name, string Version, string? Publisher, string Path, int Copies = 0, IReadOnlyList<string>? Others = null)
{
    public const int MaxOthers = 100;
}

/// <summary>Antwort auf <see cref="AgentActions.VulnScan"/>.</summary>
/// <param name="Running">Die Suche läuft noch.</param>
/// <param name="Note">Hinweis, z. B. dass die Suche an ihrer Zeitgrenze endete.</param>
/// <param name="Progress">Wie weit die Suche ist (ab Agent 0.75.0).</param>
/// <param name="Skipped">Ordner, die laut Vorgabe nicht durchsucht wurden, höchstens <see cref="MaxSkipped"/> (ab Agent 0.75.0).</param>
public sealed record VulnScanDto(bool Running, int Files, DateTimeOffset? FinishedUtc = null, IReadOnlyList<SoftwareDto>? Software = null, IReadOnlyList<FoundProgramDto>? Found = null, string? Note = null,
    ScanProgressDto? Progress = null, IReadOnlyList<string>? Skipped = null)
{
    public const int MaxFound = 5000, MaxSkipped = 200;
}

/// <summary>Stand einer laufenden Suche nach Schwachstellen.</summary>
/// <param name="Step"><see cref="Software"/> oder <see cref="Folders"/>.</param>
/// <param name="Part">Anteil dieses Schritts von 0 bis 1.</param>
/// <param name="About">true: Es gibt noch keinen früheren Scan zum Vergleichen, der Anteil ist geschätzt.</param>
public sealed record ScanProgressDto(string Step, double Part, bool About = false, string? Drive = null, int FolderCount = 0)
{
    public const string Software = "software", Folders = "folders";
}

/// <summary>Ein Treffer, den der Agent am Gerät nachprüfen soll (op „check“ von <see cref="AgentActions.VulnScan"/>, ab Agent 0.73.0).</summary>
/// <param name="Kind">os, installed, package, portable oder setup.</param>
/// <param name="Packages">Paketnamen (Linux), durch Leerzeichen getrennt.</param>
public sealed record VulnCheckRequestDto(string Key, string Kind, string Name, string Version, string? Path = null, string? Packages = null);

/// <summary>Ergebnis der Nachprüfung.</summary>
/// <param name="State"><see cref="Confirmed"/>, <see cref="Differs"/>, <see cref="Missing"/> oder <see cref="Unknown"/>.</param>
/// <param name="Steps">Was geprüft wurde und was dabei herauskam, je Zeile ein Schritt.</param>
public sealed record VulnCheckDto(string Key, string State, IReadOnlyList<string> Steps)
{
    /// <summary>Programm ist da, die Version passt.</summary>
    public const string Confirmed = "confirmed";
    /// <summary>Programm ist da, aber in einer anderen Version.</summary>
    public const string Differs = "differs";
    /// <summary>Es gibt nur noch den Eintrag, nicht mehr das Programm.</summary>
    public const string Missing = "missing";
    /// <summary>Am Gerät ließ sich nichts Eindeutiges feststellen.</summary>
    public const string Unknown = "unknown";
    /// <summary>So viele Treffer gehen auf einmal an den Agent.</summary>
    public const int Batch = 60;
}

/// <summary>Rolle, Rollendienst oder Feature (Windows Server) bzw. optionales Windows-Feature. Type: role, roleservice, feature.</summary>
public sealed record RoleDto(string Name, string DisplayName, string Type, string? Parent);

/// <summary>Virtuelle Maschine. State: running, off, paused, saved, starting, stopping, other. Uptime in Sekunden.</summary>
public sealed record VmDto(string Id, string Name, string State, int Cpu, long MemoryAssigned, long MemoryDemand, long Uptime, int Checkpoints);

public sealed record VmNetworkDto(string Name, string? Switch, IReadOnlyList<string> Addresses, string? Mac, int? Vlan);
public sealed record VmDiskDto(string Path, string Controller, string? Type, string? Format, long Size, long Used);
/// <param name="ParentId">Kennung des Prüfpunkts darüber (ab Agent 0.84.0), der Name allein ist nicht eindeutig.</param>
/// <param name="Current">Die VM läuft auf diesem Prüfpunkt weiter (ab Agent 0.84.0, davor null).</param>
public sealed record VmCheckpointDto(string Id, string Name, DateTimeOffset? Created, string? Parent, string? ParentId = null, bool? Current = null);

public sealed record VmDetailDto(VmDto Vm, string? GuestOs, string? GuestName, int Generation, string? Version, string? Integration,
    string? AutoStart, int Processors, long MemoryStartup, bool DynamicMemory, long MemoryMin, long MemoryMax,
    IReadOnlyList<VmNetworkDto> Network, IReadOnlyList<VmDiskDto> Disks, IReadOnlyList<VmCheckpointDto> Checkpoints);

/// <summary>
/// Lokaler Benutzer des Betriebssystems. Zeiten in UTC, null = unbekannt bzw. nie.
/// Source: null = Betriebssystem, "pve" = Benutzer der Proxmox-Oberfläche (Name mit Realm, z. B. max@pve; ab 0.35.0).
/// </summary>
public sealed record LocalUserDto(string Name, string? FullName, bool Enabled, bool Admin, bool BuiltIn, DateTimeOffset? PasswordChanged,
    DateTimeOffset? LastLogon, string? Description, bool Locked = false, string? Container = null, bool NeverExpires = false,
    string? Source = null);

/// <summary>Antwort auf <see cref="AgentActions.LocalUsers"/>. Mode: local oder ad (Domänencontroller: AD-Benutzer der Domäne).</summary>
public sealed record LocalUsersDto(string Mode, string? Domain, IReadOnlyList<LocalUserDto> Users);

/// <summary>Ein Update. Status: available, downloaded, installed, failed, pending (wartet auf Neustart).</summary>
/// <param name="Reason">Fehlernummer eines fehlgeschlagenen Eintrags im Verlauf (Windows, ab Agent 0.67.1).</param>
/// <param name="Categories">Kennungen aller Kategorien laut Windows Update, durch Komma getrennt (ab Agent 0.94.0).</param>
/// <param name="Client">Programm, das ein Update im Verlauf angestoßen hat, so wie Windows es nennt (ab Agent 0.94.0).</param>
/// <param name="Optional">Windows bietet es nur zur Auswahl an, zum Beispiel eine Vorschau (ab Agent 0.94.4). Zählt nirgends als fehlend.</param>
/// <param name="DriverClass">Klasse eines Treibers, so wie sie im Treiber steht, zum Beispiel Net oder Firmware (ab Agent 0.94.4).</param>
public sealed record UpdateDto(string Id, string Title, string? Kb, string? Category, string? Severity, long? SizeBytes, string Status,
    DateTimeOffset? Date, bool RebootRequired, string? Source = null, string? CurrentVersion = null, string? NewVersion = null, string? Reason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Categories = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Client = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Optional = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? DriverClass = null);

/// <summary>Kategorie laut Windows Update (ab Agent 0.94.0).</summary>
/// <param name="Id">Auf allen Geräten gleich, der Name hängt von der Sprache ab.</param>
/// <param name="Type">UpdateClassification, Product, ProductFamily oder Company.</param>
public sealed record UpdateCategoryDto(string Id, string Name, string? Description, string? Type);

/// <summary>Anwendung aus einer Paketquelle für den Abgleich mit der Software-Liste (ab 0.22.0). Available leer = aktuell.</summary>
/// <param name="Origin">Quellen eines Treffers: bei Flatpak die Namen, durch Komma getrennt, bei Snap der Herausgeber (ab Agent 0.78.0).</param>
/// <param name="Classic">Snap ohne Abschottung, voller Zugriff auf das System.</param>
public sealed record AppVersionDto(string Name, string Id, string Version, string? Available, string Source, bool? Installed = null, string? Description = null, string? Note = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Origin = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Classic = null);

/// <summary>Ein Repository von APT oder DNF, so wie es am Gerät eingerichtet ist (ab Agent 0.96.0).</summary>
/// <param name="Id">Auf Geräten mit demselben Repository gleich, zum Beispiel „apt|Ubuntu|noble|main“.</param>
/// <param name="Label">Für die Oberfläche: „Ubuntu noble/main“ oder „apt.postgresql.org“.</param>
/// <param name="System">Betriebssystem des Geräts, zum Beispiel „Ubuntu 24.04“.</param>
/// <param name="Foreign">Repository eines Herstellers, nicht der Distribution.</param>
/// <param name="Stamp">Ändert sich, sobald es neue Pakete gibt.</param>
public sealed record PackageFeedDto(string Id, string Label, string System, bool Foreign, string Stamp);

/// <summary>Flatpak am Gerät (ab Agent 0.78.0): eingerichtete Quellen für alle Benutzer und die Benutzer, für die sich einzeln installieren lässt.</summary>
public sealed record FlatpakDto(IReadOnlyList<string> Remotes, IReadOnlyList<string> Users);

/// <summary>
/// Eintrag aus einer weiteren Update-Quelle (ab Agent 0.67.0): Docker-Images, Firmware, Dienste mit altem Stand, macOS, Apps ohne
/// Homebrew, Store-Apps, BIOS und Treiber. Gehört nie zu „Alle installieren“ bei den verfügbaren Updates.
/// </summary>
/// <param name="Source">macos, brewadopt, sparkle, docker, firmware, service, msproducts, store, vendor oder without:… (Paketquelle aus einer Erweiterung).</param>
/// <param name="Action">Was per Klick geht: install, adopt, takeover, restart, enable, trigger, scan oder setup; null = nur anzeigen.</param>
/// <param name="Note">Erklärung für den Techniker, z. B. warum es nur eine Anzeige ist.</param>
/// <param name="App">Kennung desselben Programms in der Software-Liste (Mac, ab Agent 0.67.1).</param>
public sealed record ExtraUpdateDto(string Id, string Name, string Source, string? Version, string? Available, string? Action = null, string? Note = null, bool RebootRequired = false, string? App = null);

/// <summary>Microsoft 365 bzw. Office als Klick-und-Los-Installation (nur Windows; ab Agent 0.67.0).</summary>
/// <param name="Products">Produktkennungen, z. B. O365BusinessRetail.</param>
/// <param name="Channel">GUID des Update-Kanals aus der Adresse in UpdateChannel.</param>
/// <param name="Blocked">Warum Office sich nicht aktualisieren lässt: policy (Gruppenrichtlinie), off (in Office abgeschaltet); null = geht.</param>
public sealed record OfficeDto(string Products, string Version, string? Channel, string? Architecture, string? Blocked = null);

/// <summary>Stand der Updates. Job: null, scan oder install; Progress 0–100. Output = Ausgabe der laufenden oder letzten Installation (ab 0.60.0).</summary>
/// <param name="Extras">Weitere Quellen (ab Agent 0.67.0), null = älterer Agent oder noch nicht gesucht.</param>
/// <param name="ExtraNotes">Quellen, die sich nicht prüfen ließen, mit Grund.</param>
/// <param name="Compared">Kennungen aus der Software-Liste, deren neueste Version bekannt ist: aktuell, wenn kein Update dazu genannt ist (Mac, ab Agent 0.67.1).</param>
/// <param name="Matches">Programme mit passendem Paket in einer Erweiterung (ab Agent 0.69.0).</param>
/// <param name="Runs">Programme des laufenden oder letzten Auftrags; null = älterer Agent, der weitere Quellen nur einzeln annimmt.</param>
/// <param name="Categories">Kategorien der ausstehenden Windows-Updates (ab Agent 0.94.0).</param>
/// <param name="Optional">Optionale Windows-Updates, stehen nicht in Available (ab Agent 0.94.4).</param>
/// <param name="Queue">Der Agent reiht alles ein (ab 0.84.0), auch während er sucht oder installiert.</param>
/// <param name="Failures">Fehlgeschlagene Updates, die der Agent selbst eingespielt hat; der Server ergänzt die aus dem Verlauf (<see cref="FailedUpdates"/>).</param>
public sealed record UpdateStateDto(DateTimeOffset? ScannedUtc, string? Source, IReadOnlyList<UpdateDto> Available, IReadOnlyList<UpdateDto> History,
    string? Job, int Progress, string? JobMessage, string? LastError, bool RebootPending, bool Supported,
    IReadOnlyList<AppVersionDto>? Apps = null, IReadOnlyList<string>? Managers = null, IReadOnlyList<string>? Installable = null,
    IReadOnlyList<InstallJobDto>? Installs = null, string? Output = null,
    IReadOnlyList<ExtraUpdateDto>? Extras = null, IReadOnlyList<string>? ExtraNotes = null, OfficeDto? Office = null, IReadOnlyList<string>? Compared = null,
    IReadOnlyList<FailedUpdateDto>? Failures = null, IReadOnlyList<PackageMatchDto>? Matches = null, IReadOnlyList<UpdateRunDto>? Runs = null, FlatpakDto? Flatpak = null, bool Queue = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<UpdateCategoryDto>? Categories = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<UpdateDto>? Optional = null);

/// <summary>Ein Programm im laufenden oder letzten Auftrag (ab Agent 0.75.0).</summary>
/// <param name="State">waiting, running, done oder failed.</param>
/// <param name="Text">Läuft: der Schritt; fehlgeschlagen: der Grund.</param>
public sealed record UpdateRunDto(string Id, string Name, string State, string? Text = null);

/// <summary>
/// Eine Installation, Aktualisierung oder Deinstallation aus dem Dialog „Software installieren“ (ab 0.23.0).
/// Status: queued, running, ok, failed. Output = Konsolenausgabe (Ende, gekürzt).
/// Ab Agent 0.84.0 stehen hier alle Wege: Op ist dann auch install, extra, uninstall und die Einrichtung einer Paketverwaltung.
/// </summary>
/// <param name="Place">Platz unter den wartenden, 0 = wartet nicht.</param>
/// <param name="Wait">Worauf es wartet, wenn es nicht an der Reihenfolge liegt.</param>
/// <param name="Missing">Das Neuinstallieren hat das Programm entfernt und konnte es nicht wieder installieren.</param>
/// <param name="Items">Kennungen darin; null = alle verfügbaren Updates oder ein älterer Agent.</param>
public sealed record InstallJobDto(string Id, string Op, string Name, string Package, string Manager, string? Version, string RunAs,
    string Status, string Output, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc, int? ExitCode, string? Message, int Place = 0, string? Wait = null, IReadOnlyList<string>? Items = null, bool Missing = false);

/// <summary>Auslastung des Geräts. Raten in Bytes pro Sekunde, -1 = unbekannt.</summary>
public sealed record SystemLoadDto(double Cpu, long MemoryUsed, long MemoryTotal, long DiskRead, long DiskWrite, long NetReceive, long NetSend);

public sealed record ProcessSnapshot(SystemLoadDto Load, IReadOnlyList<ProcessDto> Processes, int Total);

/// <summary>Ein Dienst. Status: running, stopped, starting, stopping, paused. StartType: auto, delayed, manual, disabled, boot, system.</summary>
/// <param name="Own">Gehört nicht zum Betriebssystem und lässt sich löschen (ab 0.79.0), sonst null.</param>
public sealed record ServiceDto(string Name, string DisplayName, string Status, string StartType, int Pid, string? Description, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Own = null);

/// <summary>Einzelheiten vor dem Löschen (ab 0.79.0). Locked: warum es nicht geht. Found: Das Programm ist noch da, null = unbekannt.</summary>
public sealed record ServiceInfoDto(string Name, string Display, string? Program, bool? Found, string? Account, bool Running, IReadOnlyList<ServiceNeedDto> Needed, string? Locked);
/// <summary>Ein Dienst, der den anderen braucht.</summary>
public sealed record ServiceNeedDto(string Name, string Display, bool Running);
public sealed record DeletedServiceDto(string Id, string Name, string Display, string? Program, DateTimeOffset Utc, string By);

/// <summary>Docker-Container (ab 0.22.0). State: running, exited, paused, restarting, created, dead.</summary>
public sealed record ContainerDto(string Id, string Name, string Image, string State, string Status, IReadOnlyList<string> Ports,
    DateTimeOffset? Created, double? CpuPercent, long? MemoryBytes, long? MemoryLimit, string? Project, string? Health);

/// <summary>Proxmox-Gast (ab 0.22.0). Id = "qemu/100" bzw. "lxc/101"; Status: running, stopped, paused. Snapshots: ihre Zahl, null = unbekannt (Agent vor 0.84.0).</summary>
public sealed record PveGuestDto(string Id, int VmId, string Type, string Name, string Node, string Status, double Cpu, int Cpus,
    long Mem, long MaxMem, long MaxDisk, long Uptime, bool Template, string? Lock, string? Tags, int? Snapshots = null);

/// <summary>Einzelheiten zu einem Proxmox-Gast (ab Agent 0.68.0). Speicher in Bytes, null = gibt es bei dieser Art nicht.</summary>
/// <param name="GuestAgent">QEMU-Gast-Agent: on, off oder silent (eingeschaltet, antwortet aber nicht).</param>
/// <param name="MemoryMin">Untergrenze beim Ballooning, 0 = aus.</param>
/// <param name="Uuid">UUID der VM aus smbios1, dieselbe sieht auch das Gastsystem (ab Agent 0.82.0).</param>
public sealed record PveDetailDto(string Status, string? Os, string? HostName, long Uptime, bool AutoStart, string? GuestAgent, string? Machine, string? Bios, bool? Unprivileged,
    int Cpus, string? CpuLayout, string? CpuType, double Cpu, long Mem, long MaxMem, long? MemoryMin, long? Swap,
    IReadOnlyList<VmNetworkDto> Network, IReadOnlyList<VmDiskDto> Disks, string? Uuid = null, IReadOnlyList<PvePassthroughDto>? Passthrough = null);

/// <summary>Ein PCI-Gerät des Hosts, das eine VM für sich allein hat (ab Agent 0.86.2).</summary>
/// <param name="Slot">Anschluss in der VM, etwa „hostpci0“.</param>
/// <param name="Address">PCI-Adresse am Host, ohne sie der Name der Zuordnung.</param>
/// <param name="Kind">network, display, storage, usb, audio oder null.</param>
public sealed record PvePassthroughDto(string Slot, string Address, string? Name = null, string? Kind = null);

/// <summary>Einzelheiten zu einem Docker-Container (ab Agent 0.68.0).</summary>
/// <param name="CpuLimit">Kerne, null = unbegrenzt.</param>
/// <param name="Env">Nur die Namen, die Werte sind oft Kennwörter.</param>
public sealed record ContainerDetailDto(string Id, string Name, string Image, string? ImageId, string State, string? Health,
    DateTimeOffset? Created, DateTimeOffset? Started, DateTimeOffset? Finished, int ExitCode, bool OutOfMemory, string Restart, int RestartMax, int Restarts,
    string? HostName, string? Project, string? Service, bool Privileged, string? NetworkMode, double? CpuLimit, double? CpuPercent, long? MemoryBytes, long? MemoryLimit,
    IReadOnlyList<string> Ports, IReadOnlyList<ContainerNetworkDto> Networks, IReadOnlyList<ContainerMountDto> Mounts, IReadOnlyList<string> Env);

public sealed record ContainerNetworkDto(string Name, string? Ip, string? Ip6, string? Gateway, string? Mac);
/// <param name="Type">volume, bind oder tmpfs.</param>
public sealed record ContainerMountDto(string Type, string Source, string Target, bool Writable);

/// <param name="Current">Der Gast läuft auf diesem Stand weiter (ab Agent 0.84.0, davor null).</param>
public sealed record PveSnapshotDto(string Name, string? Description, DateTimeOffset? Time, string? Parent, bool VmState, bool? Current = null);

/// <summary>Was sich an den VMs und Containern eines Hosts geändert hat (ab Agent 0.84.0).</summary>
/// <param name="Kind"><see cref="AgentActions.HyperVList"/> oder <see cref="AgentActions.ProxmoxList"/>.</param>
/// <param name="List">Die ganze Liste als JSON.</param>
/// <param name="Details">Einzelheiten der neuen oder geänderten Gäste, je Kennung als JSON.</param>
/// <param name="Snapshots">Deren Snapshots (Proxmox). Bei Hyper-V stehen sie in den Einzelheiten.</param>
public sealed record GuestChangesDto(string Kind, string List, IReadOnlyDictionary<string, string>? Details = null, IReadOnlyDictionary<string, string>? Snapshots = null);

/// <summary>Wer mit einem Link aus dem Menü „VPN“ was aufbauen will (ab Agent 0.50.0). Mode: ssh, rdp, device, network oder <see cref="Own"/>.</summary>
/// <param name="Label">Anzeigename der Verbindungsart.</param>
public sealed record ConnectLinkInfo(string UserId, string UserName, string Mode, string Label, string Device)
{
    /// <summary>Nichts aufbauen, nur fragen, ob das ein Computer dieses Benutzers werden soll (ab Agent 0.104.0).</summary>
    public const string Own = "own";
}

/// <summary>Antwort auf <see cref="IAgentHubServer.ClaimOwnComputer"/>.</summary>
/// <param name="State">Siehe <see cref="OwnComputerClaims"/>.</param>
public sealed record OwnComputerClaimDto(string State, string? UserId = null, string? UserName = null, string? Message = null);

public static class OwnComputerClaims
{
    /// <summary>Eingetragen, der Agent merkt sich die Zustimmung.</summary>
    public const string Linked = "linked";
    /// <summary>Kommt nicht in Frage, der Agent fragt nicht noch einmal.</summary>
    public const string Refused = "refused";
    /// <summary>Noch nicht, gleich noch einmal versuchen.</summary>
    public const string Later = "later";
}

/// <summary>Kennung in <see cref="AgentActionResult.Output"/> von <see cref="AgentActions.ConnectOpen"/>.</summary>
public static class OwnComputerResults
{
    public const string NotLinked = "not-linked";
}

/// <summary>Bereiche des Agent-Fensters (ab 0.53.0), in der Reihenfolge der Leiste.</summary>
public static class InterfaceSections
{
    /// <summary>Übersicht mit Ampel, Hinweisen, Links, „Problem melden“, Neustart und „Bitte nicht stören“ (ab Agent 0.108.0), siehe <see cref="WindowHomeDto"/>.</summary>
    public const string Home = "home";
    public const string Device = "device", Hardware = "hardware", Software = "software", Search = "search", Tools = "tools", Updates = "updates", Remote = "remote", Vpn = "vpn";
    /// <summary>Gehört zur Regel für den Chat, nicht zum Agent-Fenster (ab 0.70.0).</summary>
    public const string Chat = "chat";
    /// <summary>Freigegebene Programme zum Selbstinstallieren (ab Agent 0.96.0). Erscheint von selbst, sobald eine Konfiguration am Gerät etwas im Kiosk anbietet.</summary>
    public const string Kiosk = "kiosk";
    /// <summary>Knöpfe, mit denen Benutzer freigegebene Workflows starten (ab Agent 0.106.0). Erscheint von selbst, sobald es für das Gerät einen gibt.</summary>
    public const string Actions = "actions";
    public static readonly IReadOnlyList<string> All = [Home, Device, Hardware, Software, Search, Tools, Updates, Remote, Vpn];
}

/// <summary>Regel für das Agent-Fenster samt Firmenangaben, vom Server für genau dieses Gerät berechnet (ab 0.53.0).</summary>
/// <param name="UserUpdates">Benutzer dürfen Windows-Updates installieren. Auf Servern lehnt der Agent das trotzdem ab.</param>
/// <param name="Color">Firmenfarbe als #rrggbb, leer = Farbe von Bastion.</param>
/// <param name="Logo">Bild als Base64 (PNG oder JPEG), null = Logo von Bastion.</param>
/// <param name="Pinned">Symbol unter Windows 11 immer in der Taskleiste zeigen (ab Agent 0.76.0).</param>
/// <param name="Desktop">Verknüpfung zum Fenster auf dem Desktop (ab Agent 0.77.0).</param>
/// <param name="StartMenu">Verknüpfung zum Fenster im Startmenü von Windows (ab Agent 0.77.0).</param>
/// <param name="Title">Name des Fensters, des Symbols und der Verknüpfungen aus dem Branding, null = „Bastion Agent“ (ab Agent 0.77.0).</param>
/// <param name="IconDark">Symbol für eine dunkle Leiste als Base64 (PNG), null = Symbol von Bastion (ab Agent 0.77.0).</param>
public sealed record AgentInterfaceDto(bool Enabled, IReadOnlyList<string> Sections, bool UserUpdates, string Company = "", string Color = "",
    string? Logo = null, string? PublicIp = null, IReadOnlyList<string>? QuietReboots = null, bool Pinned = false, bool Desktop = false, bool StartMenu = false,
    string? Title = null, string? Subtitle = null, string? IconDark = null, string? IconLight = null);

/// <summary>Frage, die der Benutzer vor dem Start beantwortet (ab Agent 0.106.0).</summary>
/// <param name="Type">text, number, choice, switch oder date. Kennwörter fragt das Agent-Fenster nie.</param>
/// <param name="Usual">Vorgabe.</param>
public sealed record UserQuestionDto(string Key, string Label, string Type, IReadOnlyList<string> Choices, string Usual, bool Required);

/// <summary>Knopf im Agent-Fenster, hinter dem ein Workflow steht (ab Agent 0.106.0).</summary>
/// <param name="State">ready, running, approval, done, failed oder pause.</param>
/// <param name="At">Bei done und failed das Ende des letzten Laufs, bei pause: ab dann geht es wieder.</param>
public sealed record UserActionDto(Guid Id, string Label, string Hint, string State, DateTimeOffset? At, IReadOnlyList<UserQuestionDto> Questions);

public static class UserActionStates
{
    public const string Ready = "ready", Running = "running", Approval = "approval", Done = "done", Failed = "failed", Pause = "pause";
}

/// <summary>Ein Programm im Kiosk (ab Agent 0.96.0).</summary>
/// <param name="Id">„winget:Mozilla.Firefox“.</param>
/// <param name="Source">Name der Paketquelle für die Anzeige, zum Beispiel „WinGet“.</param>
/// <param name="Installed">Installierte Version, null = nicht installiert.</param>
/// <param name="Version">Version, die der Kiosk installiert, null = nicht bekannt.</param>
/// <param name="State">Siehe <see cref="KioskStates"/>.</param>
/// <param name="Message">Was zuletzt schiefging, in Worten.</param>
public sealed record KioskItemDto(string Id, string Name, string Source, string? Installed, string? Version, string State, string? Message = null);

/// <param name="Name">Name der Konfiguration, er steht als Überschrift im Kiosk.</param>
/// <param name="Remove">Benutzer dürfen die Programme auch deinstallieren.</param>
public sealed record KioskGroupDto(Guid Id, string Name, bool Remove, IReadOnlyList<KioskItemDto> Items);

public static class KioskStates
{
    /// <summary>Nicht installiert, aktuell, es gibt ein Update, wartet, läuft, fertig nach einem Neustart oder von der IT gesperrt.</summary>
    public const string None = "none", Current = "current", Update = "update", Waiting = "waiting", Running = "running", Reboot = "reboot", Blocked = "blocked";
    /// <summary>Was ein Benutzer auslösen kann.</summary>
    public const string Install = "install", Upgrade = "upgrade", Uninstall = "uninstall";
}

/// <summary>Was jemand im Agent-Fenster auslösen kann.</summary>
public static class InterfaceActions
{
    public const string Inventory = "inventory", ScanUpdates = "updates.scan", InstallUpdates = "updates.install", EndRemote = "remote.end";
}

/// <summary>Skript eines eigenen Felds (ab Agent 0.76.0): PowerShell auf Windows, sonst /bin/sh. Seine Ausgabe wird der Wert.</summary>
public sealed record FieldScriptDto(Guid Field, string Script);

/// <param name="Output">Ausgabe ohne Nullzeichen, höchstens <see cref="MaxOutput"/> Zeichen.</param>
/// <param name="Error">Warum es keine gibt, null = in Ordnung.</param>
public sealed record FieldScriptResultDto(Guid Field, string Output, string? Error, int Milliseconds)
{
    public const int MaxOutput = 10_000;
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);
}

/// <summary>Antwort auf <see cref="AgentActions.ConditionPaths"/>.</summary>
/// <param name="Yes">Vorhanden, null = ließ sich nicht feststellen.</param>
/// <param name="Value">Nur bei einem Wert der Registrierung.</param>
public sealed record PathFactDto(bool? Yes, string? Value = null, string? Problem = null)
{
    public const int Max = 100, MaxValue = 500;
}

/// <summary>Womit ein Skript läuft, siehe <see cref="AgentActions.ScriptRun"/>.</summary>
public static class ScriptShells
{
    /// <summary>PowerShell (ohne <see cref="ScriptSetupDto"/> immer Windows PowerShell 5.1), Eingabeaufforderung (als .cmd-Datei) und bash. Fehlt bash, nimmt der Agent /bin/sh.</summary>
    public const string PowerShell = "powershell", Cmd = "cmd", Bash = "bash";
}

/// <summary>Ausgang eines Skripts aus <see cref="AgentActions.ScriptRun"/> (ab Agent 0.93.0).</summary>
/// <param name="ExitCode">null, wenn es gar nicht startete oder abgebrochen wurde.</param>
/// <param name="Output">Ausgabe ohne Nullzeichen, höchstens <see cref="MaxOutput"/> Zeichen.</param>
/// <param name="Errors">Was das Skript als Fehler ausgab, höchstens <see cref="MaxErrors"/> Zeichen.</param>
/// <param name="Problem">Warum es nicht zu Ende lief, null = in Ordnung.</param>
/// <param name="Truncated">Es gab mehr Ausgabe, als hier steht.</param>
/// <param name="Program">Womit es lief, zum Beispiel der Pfad der PowerShell (ab Agent 0.106.0).</param>
/// <param name="Variables">Variablen des Skripts (ab Agent 0.108.0). null = niemand hat danach gefragt, oder das Skript kam nicht dazu.</param>
public sealed record ScriptResultDto(Guid Id, int? ExitCode, string Output, string Errors, string? Problem, long Milliseconds, bool TimedOut = false, bool Truncated = false, string? Program = null, IReadOnlyList<ScriptVariableDto>? Variables = null)
{
    /// <summary>Unter Windows fasst eine Umgebungsvariable höchstens 32.767 Zeichen.</summary>
    public const int MaxScript = 30_000;
    public const int MaxOutput = 100_000, MaxErrors = 20_000;
    public const int DefaultSeconds = 60, MaxSeconds = 3600;
}
