namespace Bastion.Shared.Contracts;

/// <summary>
/// Gemeinsame Konstanten für die Verbindung zwischen Agent und Server.
/// </summary>
public static class AgentProtocol
{
    /// <summary>Version des Agent-Protokolls. Wird bei inkompatiblen Änderungen erhöht.</summary>
    public const int Version = 1;

    /// <summary>REST-Endpunkt, an dem sich ein neuer Agent mit einem Enrollment-Token registriert.</summary>
    public const string RegisterPath = "/api/agent/register";

    /// <summary>Ergebnis einer Deinstallation (ab Agent 0.95.0), ausgewiesen mit dem Beleg aus <see cref="IAgentHubServer.UninstallStarted"/>.</summary>
    public const string UninstalledPath = "/api/agent/uninstalled";

    /// <summary>SignalR-Hub, zu dem der Agent eine dauerhafte, ausgehende Verbindung aufbaut.</summary>
    public const string HubPath = "/hubs/agent";

    /// <summary>Hier zeigt der Server, dass er es wirklich ist, bevor ein Agent die Adresse wechselt (ab Agent 0.107.0), siehe <see cref="ServerProof"/>.</summary>
    public const string ProofPath = "/api/agent/proof";

    /// <summary>Hier zeigt der Server, dass ein neues Zertifikat seines ist (ab Agent 0.108.0), siehe <see cref="ServerCertificateProof"/>.</summary>
    public const string CertificatePath = "/api/server/certificate";

    /// <summary>Hub für die Probeverbindung einer neuen Agent-Version neben der laufenden (ab 0.59.0).</summary>
    public const string TrialHubPath = "/hubs/agent-trial";

    /// <summary>HTTP-Header mit der Agent-ID beim Verbindungsaufbau.</summary>
    public const string AgentIdHeader = "X-Bastion-Agent-Id";

    /// <summary>HTTP-Header mit dem Agent-Geheimnis beim Verbindungsaufbau.</summary>
    public const string AgentSecretHeader = "X-Bastion-Agent-Secret";

    /// <summary>Relay für Fernwartung: WebSocket des Agents (<c>{0}</c> = Sitzungs-ID).</summary>
    public const string RelayAgentPathFormat = "/relay/{0:N}/agent";

    /// <summary>Download des Agent-Pakets für das Auto-Update (<c>{0}</c> = Runtime-ID, z. B. win-x64).</summary>
    public const string UpdateDownloadPathFormat = "/api/agent/update/{0}";

    /// <summary>Download eines Zusatzprogramms (<c>{0}</c> = Name, <c>{1}</c> = Runtime-ID).</summary>
    public const string ToolDownloadPathFormat = "/api/agent/tools/{0}/{1}";
    /// <summary>Datei einer eingeschalteten Erweiterung, siehe <see cref="ExtensionOfferDto"/>.</summary>
    public const string ExtensionDownloadPathFormat = "/api/agent/extensions/{0}";

    /// <summary>Paket eines Sensors (<c>{0}</c> = Kurzname, <c>{1}</c> = Version), siehe <see cref="SensorOfferDto"/>.</summary>
    public const string SensorDownloadPathFormat = "/api/agent/sensors/{0}/{1}";

    /// <summary>Speedtest mit dem eigenen Server (ab Agent 0.71.0): GET misst die Antwortzeit, dazu /down und /up.</summary>
    public const string SpeedTestPath = "/api/agent/speedtest";

    /// <summary>Wie oft der Agent einen Heartbeat sendet.</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);

    /// <summary>Wie oft der Agent sein Inventar erneut meldet, solange der Server nichts anderes vorgibt (<see cref="ServerInfoDto.InventoryMinutes"/>).</summary>
    public static readonly TimeSpan InventoryInterval = TimeSpan.FromHours(1);
}

/// <summary>Warum sich ein Agent angekündigt abmeldet.</summary>
public static class ShutdownKind
{
    public const string Shutdown = "shutdown";
    public const string Restart = "restart";
    /// <summary>Der Agent wird am Gerät selbst deinstalliert (ab Agent 0.62.0).</summary>
    public const string Removed = "removed";
}

/// <summary>Wer den Agent am Laufen hält, siehe <see cref="GuardStatusDto"/>.</summary>
public static class GuardKind
{
    /// <summary>Windows: eigener Dienst, den eine geplante Aufgabe am Laufen hält.</summary>
    public const string Service = "service";
    /// <summary>Alle anderen: Aufruf alle fünf Minuten aus dem Zeitplan des Systems.</summary>
    public const string Schedule = "schedule";
    /// <summary>Home Assistant: nur der Supervisor. Der Agent prüft sich selbst auf Stillstand.</summary>
    public const string System = "system";

    public static readonly IReadOnlyList<string> All = [Service, Schedule, System];
}

/// <summary>Warum der Wächter eingegriffen hat.</summary>
public static class GuardReason
{
    /// <summary>Ordentlich beendet, aber nicht wieder gestartet.</summary>
    public const string Stopped = "stopped";
    /// <summary>Abgestürzt oder hart beendet.</summary>
    public const string Crashed = "crashed";
    /// <summary>Lief noch, tat aber nichts mehr.</summary>
    public const string Hung = "hung";
    /// <summary>Nach dem Einschalten nicht gestartet.</summary>
    public const string Boot = "boot";
    /// <summary>Der Wächter selbst lief nicht, der Agent hat ihn gestartet.</summary>
    public const string Guard = "guard";

    public static readonly IReadOnlyList<string> All = [Stopped, Crashed, Hung, Boot, Guard];
}

/// <summary>Schritte eines Agent-Updates, wie der Agent sie meldet (ab Agent 0.57.0).</summary>
public static class AgentUpdateStage
{
    public const string Downloading = "downloading";
    /// <summary>Die neue Version läuft neben der alten und prüft ihre Verbindung.</summary>
    public const string Testing = "testing";
    public const string Installing = "installing";
    public const string Done = "done";
    /// <summary>Gescheitert, bevor etwas getauscht wurde.</summary>
    public const string Failed = "failed";
    /// <summary>Die neue Version kam nach dem Wechsel nicht zum Server, die alte läuft wieder.</summary>
    public const string RolledBack = "rolledback";

    public static readonly IReadOnlyList<string> All = [Downloading, Testing, Installing, Done, Failed, RolledBack];
}

/// <summary>Einzige Methode der Probeverbindung, siehe <see cref="AgentProtocol.TrialHubPath"/>.</summary>
public interface IAgentTrialHubServer
{
    /// <summary>Liefert den öffentlichen Update-Schlüssel des Servers, den der Agent mit dem gemerkten vergleicht.</summary>
    Task<string> Check(string version);
}

/// <summary>Methoden, die der Agent auf dem Server aufruft.</summary>
public interface IAgentHubServer
{
    Task Heartbeat(HeartbeatDto heartbeat);
    Task ReportInventory(InventoryDto inventory);

    /// <summary>Welche Bereiche der Server ganz braucht (ab 0.70.4), siehe <see cref="InventorySyncDto"/>.</summary>
    Task<IReadOnlyList<string>> CompareInventory(InventorySyncDto sync);

    /// <summary>Der Agent fängt an zu inventarisieren, egal wer es ausgelöst hat (ab 0.61.2). Anzeige „Läuft“ am Gerät.</summary>
    Task ReportInventoryStarted();

    /// <summary>Agent bestätigt den Deinstallationsauftrag, der Server löscht daraufhin das Gerät. So machen es Agents vor 0.95.0.</summary>
    Task ConfirmUninstall();

    /// <summary>
    /// Der Agent beginnt mit der Deinstallation (ab 0.95.0). Das Gerät bleibt stehen, bis das Ergebnis unter <see cref="AgentProtocol.UninstalledPath"/> ankommt.
    /// null heißt: Das Entfernen ist nicht mehr gewollt, der Agent bleibt.
    /// </summary>
    Task<UninstallTicketDto?> UninstallStarted();

    /// <summary>Ein Netzwerkscan ist fertig (ab 0.61.2).</summary>
    Task ReportNetworkScan(NetScanDto scan);

    /// <summary>Ein Teil der SNMP-Werte eines Netzwerkgeräts (ab Agent 0.78.0). false = der Server will nichts mehr davon.</summary>
    Task<bool> ReportSnmpWalk(SnmpWalkPart part);

    /// <summary>Ein Speedtest ist fertig (ab Agent 0.71.0).</summary>
    Task ReportSpeedTest(SpeedTestDto test);

    /// <summary>Ergebnis eines Auftrags, der länger lief als die Antwort auf RunAction (ab 0.46.0).</summary>
    Task ReportJobResult(JobResultDto result);

    /// <summary>Ausgang einer Installation, Aktualisierung oder Deinstallation, bei einem Fehler samt Protokoll (ab 0.82.0).</summary>
    Task ReportInstall(InstallReportDto report);

    /// <summary>Wie weit ein Agent-Update ist (ab 0.59.0).</summary>
    Task ReportAgentUpdate(AgentUpdateReportDto report);

    /// <summary>Stand des Wächters und was er seit der letzten Meldung getan hat (ab Agent 0.88.0). Bricht der Aufruf ab, schickt der Agent die Eingriffe noch einmal.</summary>
    Task ReportGuard(GuardReportDto report);

    /// <summary>Das Gerät fährt gerade kontrolliert herunter (<see cref="ShutdownKind"/>; ab 0.47.0). Ohne diese Meldung gilt ein Ausfall als ungeplant.</summary>
    Task ReportShutdown(string kind);

    /// <summary>Nimmt ein Stück des Agent-Logs an (ab Agent 0.80.0). Ohne Stück sagt die Antwort nur, wo es weitergeht.</summary>
    Task<AgentLogReply> StoreLog(AgentLogPart? part);

    /// <summary>Auf diesem PC ging ein Link aus dem Menü „VPN“ auf (ab 0.50.0). Antwort: wer was aufbauen will; null, wenn der Link nicht gilt.</summary>
    Task<ConnectLinkInfo?> ConnectLinkOpened(string ticket);

    /// <summary>Ergebnis dazu: Windows-Konto, das den Zugriff erlaubt hat, oder der Grund, warum es nicht geht.</summary>
    Task ConnectLinkAnswered(string ticket, string? account, string? error);

    /// <summary>
    /// Bei der Installation hieß es „Das ist mein Computer“, und jetzt ist jemand am Bildschirm angemeldet (ab Agent 0.104.0). Wessen Computer das wird, weiß der Server
    /// vom Installations-Token.
    /// </summary>
    Task<OwnComputerClaimDto> ClaimOwnComputer(string account);

    /// <summary>Auf diesem PC wird „Bastion Connect“ gebraucht (ab 0.59.0). Der Server bietet es darauf als Zusatzprogramm an.</summary>
    Task ConnectProgramWanted();

    /// <summary>Antwort auf <see cref="IAgentHubClient.FindPublicIp"/> (ab 0.50.0).</summary>
    Task ReportPublicIp(string ip);

    /// <summary>Jemand hat im Agent-Fenster an diesem Gerät etwas ausgelöst (<see cref="InterfaceActions"/>; ab 0.53.0).</summary>
    Task ReportInterfaceAction(string action, string account, string details, string? jobId);

    /// <summary>Programme, die Benutzer an diesem Gerät selbst installieren dürfen (ab Agent 0.96.0).</summary>
    Task<IReadOnlyList<KioskGroupDto>> KioskList();

    /// <summary>Ein Benutzer installiert, aktualisiert oder entfernt im Kiosk ein Programm. Ob er das darf, entscheidet der Server.</summary>
    /// <param name="session">Windows-Sitzung des Benutzers, null = unbekannt oder kein Windows.</param>
    /// <returns>null = angenommen, sonst denied, busy oder ein Text.</returns>
    Task<string?> KioskStart(string account, int? session, Guid group, string package, string action);

    /// <summary>Inhalt des Bereichs „Übersicht“ im Agent-Fenster (ab Agent 0.108.0), null = hier ausgeschaltet.</summary>
    Task<WindowHomeDto?> WindowHome(string account);

    /// <summary>Hängt an eine eben gemeldete Störung die offenen Warnungen und letzten Fehler des Geräts an.</summary>
    /// <returns>null = erledigt, sonst denied oder ein Text.</returns>
    Task<string?> WindowReport(string account);

    /// <summary>Ein Benutzer plant den Neustart seines Computers oder sagt seinen eigenen wieder ab.</summary>
    /// <param name="at">null = absagen.</param>
    /// <returns>null = erledigt, sonst denied oder ein Text.</returns>
    Task<string?> WindowRestart(string account, DateTimeOffset? at);

    /// <summary>Workflows, die Benutzer an diesem Gerät selbst starten dürfen (ab Agent 0.106.0).</summary>
    Task<IReadOnlyList<UserActionDto>> ActionList();

    /// <summary>Ein Benutzer drückt so einen Knopf. Ob er das darf und ob die Antworten passen, entscheidet der Server.</summary>
    /// <returns>null = angenommen, sonst denied, busy oder ein Text.</returns>
    Task<string?> ActionStart(string account, Guid id, IReadOnlyDictionary<string, string> answers);

    /// <summary>Was der Benutzer am Gerät auf die Frage zur Fernwartung geantwortet hat (<see cref="RemoteAnswers"/>; ab 0.61.0).</summary>
    Task ReportRemoteAnswer(Guid sessionId, string answer, string account);

    /// <summary>Stand von RustDesk, als Antwort auf <see cref="IAgentHubClient.ConfigureRustDesk"/> (ab 0.58.0).</summary>
    Task ReportRustDesk(RustDeskStatusDto status);

    /// <summary>Nachrichten einer Unterhaltung nach <paramref name="after"/>, höchstens die letzten <see cref="ChatLimits.Page"/> (ab Agent 0.74.0).</summary>
    Task<ChatPageDto?> ChatMessages(string account, long after);

    /// <summary>Ein Benutzer am Gerät hat etwas geschrieben. Mit derselben <paramref name="id"/> kommt es nur einmal an.</summary>
    Task<ChatWriteResult> ChatWrite(string account, string name, Guid id, string text);

    /// <summary>Bis hier hat der Benutzer die Nachrichten bekommen bzw. gelesen.</summary>
    Task ChatSeen(string account, long id, bool read);

    /// <summary>Der Benutzer schreibt gerade. Kommt alle paar Sekunden, solange er tippt (ab Agent 0.75.0).</summary>
    Task ChatTyping(string account);

    /// <summary>Das eigene Admin-Konto wurde am Gerät ein- oder ausgeschaltet, auch nachträglich für die Zeit ohne Verbindung (ab Agent 0.75.0).</summary>
    Task ReportAdminAccess(AdminAccessDto access);

    /// <summary>Ergebnisse von Checks, höchstens 200 auf einmal (ab Agent 0.81.0). Auch nachträglich für die Zeit ohne Verbindung.</summary>
    Task ReportChecks(IReadOnlyList<CheckResultDto> results);

    /// <summary>Einzelne Messungen von Checks im Live-Betrieb, nur zum Anzeigen (ab Agent 0.81.0). Gespeichert wird, was über <see cref="ReportChecks"/> kommt.</summary>
    Task ReportLive(CheckResultDto result);

    /// <summary>Alle Sensoren, die das Gerät braucht, mit ihrer Fassung (ab Agent 0.83.0). Nach dem Verbinden und wenn sich etwas ändert.</summary>
    Task ReportSensors(IReadOnlyList<SensorStateDto> sensors);

    /// <summary>Welche Zusatzprogramme auf dem Gerät liegen (ab Agent 0.84.0), beim Verbinden und nach jeder Änderung.</summary>
    Task ReportTools(IReadOnlyList<ToolStateDto> tools);

    /// <summary>Warteschlange der Installationen nach dem Verbinden und bei jeder Änderung, ohne Ausgaben (ab Agent 0.84.0).</summary>
    Task ReportInstallQueue(IReadOnlyList<InstallJobDto> jobs);

    /// <summary>Ergebnisse der Skripte aus <see cref="IAgentHubClient.RunFieldScripts"/> (ab Agent 0.76.0).</summary>
    Task ReportFieldScripts(Guid run, IReadOnlyList<FieldScriptResultDto> results);

    /// <summary>Ein Skript aus <see cref="AgentActions.ScriptRun"/> ist fertig (ab Agent 0.93.0). Bricht der Aufruf ab, meldet der Agent es nach dem nächsten Verbinden noch einmal.</summary>
    Task ReportScript(ScriptResultDto result);

    /// <summary>Wer angemeldet ist, gesperrt oder getrennt (ab Agent 0.78.0). Nach dem Verbinden und bei jeder Änderung.</summary>
    Task ReportSessions(DeviceSessionsDto sessions);

    /// <summary>VMs oder Container dieses Hosts sind neu, weg, umgezogen, gestartet oder beendet (ab Agent 0.84.0).</summary>
    Task ReportGuests(GuestChangesDto changes);

    /// <summary>Was aus Nachrichten an Benutzer geworden ist (ab Agent 0.75.0).</summary>
    Task ReportNotices(IReadOnlyList<NoticeStateDto> states);

    /// <summary>Der Benutzer beantwortet eine Nachricht. Sie wird damit zum Anfang seiner Unterhaltung, seine Antwort folgt gleich danach.</summary>
    /// <returns>false, wenn das nicht geht, etwa weil der Chat inzwischen ausgeschaltet ist.</returns>
    Task<bool> NoticeReply(Guid notice, string account, string name);
}

/// <summary>Methoden, die der Server auf dem Agent aufruft (Rückkanal, später z. B. Skripte).</summary>
public interface IAgentHubClient
{
    /// <summary>Server bittet den Agent, sein Inventar sofort neu zu melden.</summary>
    Task RequestInventory();

    /// <summary>Server meldet beim Verbinden seine Eckdaten, u. a. den öffentlichen Update-Schlüssel.</summary>
    Task ServerInfo(ServerInfoDto info);

    /// <summary>Ein Administrator möchte den Bildschirm sehen: Agent baut die Relay-Verbindung zur Sitzung auf.</summary>
    Task StartRemoteDesktop(RemoteDesktopRequest request);

    /// <summary>Eine neuere, signierte Agent-Version steht bereit.</summary>
    Task OfferUpdate(UpdateOfferDto offer);

    /// <summary>Zusatzprogramme, die der Agent im Hintergrund holen soll, wenn sie ihm fehlen.</summary>
    Task OfferTools(IReadOnlyList<ToolOfferDto> offers);

    /// <summary>Gerät wurde im RMM entfernt: Agent bestätigt und deinstalliert sich vollständig.</summary>
    Task Uninstall();

    /// <summary>Remote-Shell oder Dateibrowser: Agent baut die Relay-Verbindung zur Sitzung auf.</summary>
    Task StartChannel(RemoteChannelRequest request);

    /// <summary>Der Server sieht keine öffentliche Adresse: Der Agent soll sie im Internet erfragen (ab 0.50.0).</summary>
    Task FindPublicIp();

    /// <summary>Was das Fenster des Agents auf diesem Gerät zeigt und darf (ab 0.53.0).</summary>
    Task ConfigureInterface(AgentInterfaceDto config);

    /// <summary>RustDesk einrichten oder entfernen (ab 0.58.0). Kommt nach jedem Inventar und bei jeder Änderung.</summary>
    Task ConfigureRustDesk(RustDeskConfigDto config);

    /// <summary>Paketquellen für dieses Gerät (ab 0.70.0), nach jedem Inventar und bei jeder Änderung.</summary>
    Task ConfigurePackages(PackageSetupDto setup);

    /// <summary>Checks für dieses Gerät (ab Agent 0.81.0), nach jedem Inventar und bei jeder Änderung.</summary>
    Task ConfigureChecks(CheckSetupDto setup);

    /// <summary>Chat mit den Benutzern am Gerät einrichten (ab Agent 0.74.0).</summary>
    Task ConfigureChat(ChatConfigDto config);

    /// <summary>In einer Unterhaltung gibt es Neues. Den Inhalt holt der Agent selbst, sobald ihn jemand sehen kann.</summary>
    Task ChatChanged(ChatRoomDto room);

    /// <summary>Welche Techniker gerade schreiben (ab Agent 0.75.0).</summary>
    Task ChatTyping(ChatTypingDto typing);

    /// <summary>Skripte ausführen, die eigene Felder füllen (ab Agent 0.76.0), nach jedem Inventar oder zum Testen.</summary>
    Task RunFieldScripts(Guid run, IReadOnlyList<FieldScriptDto> scripts);

    /// <summary>Aktion aus dem „…“-Menü ausführen (Neustart, Nachricht, Zeitzone, Wake-on-LAN, Log …).</summary>
    Task<AgentActionResult> RunAction(AgentActionRequest request);
}
