namespace Bastion.Server;

public sealed class BastionOptions
{
    public const string SectionName = "Bastion";

    /// <summary>Globales Token für neue Agents ohne Standort. Optional, jeder Standort hat sein eigenes Token.</summary>
    public string EnrollmentToken { get; set; } = "";

    /// <summary>
    /// Öffentliche Adresse des Servers, z. B. https://rmm.example.de. Steht in den Installationsbefehlen
    /// für die Agents. Leer: wird aus der aktuellen Anfrage abgeleitet (hinter einem Proxy nur korrekt,
    /// wenn <c>TrustedProxies</c> gesetzt ist).
    /// </summary>
    public string PublicUrl { get; set; } = "";

    /// <summary>Zweite Adresse aus den Einstellungen, siehe <see cref="Agents.ServerAddresses"/>. Leer = keine.</summary>
    internal string SecondUrl { get; set; } = "";

    /// <summary>Verzeichnis mit den Agent-Paketen. Leer: Ordner <c>agents</c> neben dem Server.</summary>
    public string AgentPackagesPath { get; set; } = "";
    /// <summary>Ordner für hochgeladene Agent-Pakete (ab 0.59.0). Leer: agent-packages im Datenverzeichnis.</summary>
    public string AgentUploadsPath { get; set; } = "";
    /// <summary>Schnittstelle, über die Bastion nach neuen Agents sucht. Nur für einen eigenen Spiegel oder Tests ändern.</summary>
    public string AgentSourceApi { get; set; } = "https://api.github.com";
    /// <summary>Rohdateien auf GitHub, für Skripte aus Quellen ohne Token (ab 0.111.0).</summary>
    public string ScriptSourceRaw { get; set; } = "https://raw.githubusercontent.com";
    /// <summary>Anmeldung bei GitHub zum Teilen (ab 0.111.0). Nur für Tests ändern.</summary>
    public string GitHubWeb { get; set; } = "https://github.com";
    /// <summary>Anmeldung bei Microsoft 365. Nur für Tests oder eine eigene Cloud von Microsoft ändern.</summary>
    public string MicrosoftLogin { get; set; } = "https://login.microsoftonline.com";
    public string MicrosoftGraph { get; set; } = "https://graph.microsoft.com";
    /// <summary>Verwaltung von Exchange Online, für die Weiterleitungen an Postfächern.</summary>
    public string MicrosoftExchange { get; set; } = "https://outlook.office365.com";
    /// <summary>Verzeichnis einer anderen Zertifizierungsstelle mit ACME, z. B. einer eigenen. Leer = Let's Encrypt.</summary>
    public string AcmeDirectory { get; set; } = "";
    /// <summary>Repository der Community.</summary>
    public string Community { get; set; } = "DerMilderJoghurt/bastion-community";
    /// <summary>Öffentliche Kennung der GitHub-App, mit der sich Bastion zum Teilen anmeldet. Ein Geheimnis gibt es dazu nicht. Leer = Anmelden geht nicht, teilen nur als Datei.</summary>
    public string CommunityApp { get; set; } = "Iv23ligRqPDIyrR51fCw";
    /// <summary>Quellcode dieser Fassung, in der Seitenleiste verlinkt. Wer Bastion ändert und anderen bereitstellt, trägt hier seinen ein (AGPL-3.0, §13).</summary>
    public string SourceUrl { get; set; } = "https://github.com/DerMilderJoghurt/bastion-rmm";
    /// <summary>Ordner mit „Bastion Connect“ für den PC des Technikers. Leer = Ordner connect neben dem Server.</summary>
    public string ConnectPath { get; set; } = "";

    /// <summary>
    /// Agents automatisch auf die freigegebene Version aktualisieren (Standard: an). Pakete sind
    /// mit dem Update-Schlüssel des Servers signiert.
    /// </summary>
    public bool AgentAutoUpdate { get; set; } = true;

    /// <summary>
    /// So lange bleibt ein zum Entfernen vorgemerktes, aber offline Gerät stehen. Danach wird nur der Eintrag
    /// gelöscht, der Agent bleibt dann auf dem Gerät installiert.
    /// </summary>
    public TimeSpan RemovalGracePeriod { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Notausgang (ab 0.89.0): „off“ schaltet Länderregel, Erlaubt- und Sperrliste ab, wenn man sich ausgesperrt hat. Text statt bool, damit ein Tippfehler den Start nicht verhindert.</summary>
    public string AccessRules { get; set; } = "on";
    /// <summary>BASTION_PASSWORD_LOGIN: „on“ = Notausgang, die Anmeldung mit Kennwort geht auch, wenn sie in den Einstellungen gesperrt ist.</summary>
    public string PasswordLogin { get; set; } = "";
    public bool AccessRulesOff => (AccessRules ?? "").Trim().ToLowerInvariant() is "off" or "false" or "0" or "no";

    public AdminOptions Admin { get; set; } = new();

    /// <summary>Nach dieser Zeit ohne Heartbeat gilt ein Gerät auch ohne Verbindungsabbruch als offline.</summary>
    public TimeSpan OfflineAfter { get; set; } = TimeSpan.FromSeconds(90);
}

/// <summary>
/// Erster Administrator. Wird beim ersten Start mit 0.7.0 oder neuer als Benutzer übernommen, danach
/// gilt die Benutzerverwaltung. <see cref="Recover"/> setzt das Konto auf diese Werte zurück (Notfall).
/// </summary>
public sealed class AdminOptions
{
    public string Username { get; set; } = "admin";
    public string Password { get; set; } = "";
    public bool Recover { get; set; }
}
