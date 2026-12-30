namespace Bastion.Server.Data;

/// <summary>Benutzer der Weboberfläche. Passwort als PBKDF2-Hash (ASP.NET Core PasswordHasher).</summary>
public sealed class UserEntity
{
    public Guid Id { get; set; }
    public string Username { get; set; } = "";
    /// <summary>Kleingeschrieben, eindeutig. Anmeldung ohne Rücksicht auf Groß-/Kleinschreibung.</summary>
    public string NormalizedUsername { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool Disabled { get; set; }
    /// <summary>Benutzer muss das Passwort bei der nächsten Anmeldung ändern.</summary>
    public bool MustChangePassword { get; set; }
    /// <summary>Benutzer muss eine Zwei-Faktor-Anmeldung einrichten, bevor er arbeiten kann.</summary>
    public bool RequireTwoFactor { get; set; }
    /// <summary>Von der globalen 2FA-Pflicht ausgenommen (ab 0.76.1). Was für einen Benutzer gilt, sagt TwoFactorSettings.</summary>
    public bool TwoFactorExempt { get; set; }
    /// <summary>Ändert sich bei Passwortwechsel, Sperre oder 2FA-Reset und beendet damit alle Sitzungen.</summary>
    public string SecurityStamp { get; set; } = "";

    /// <summary>TOTP-Geheimnis, mit Data Protection verschlüsselt. Gesetzt, aber nicht aktiv: Einrichtung läuft.</summary>
    public string? TotpSecretProtected { get; set; }
    public bool TotpEnabled { get; set; }
    /// <summary>Letzter verwendeter 30-s-Schritt, damit ein Code nur einmal gilt.</summary>
    public long TotpLastStep { get; set; }
    /// <summary>SHA-256 (hex) der noch nicht benutzten Wiederherstellungscodes.</summary>
    public string[] RecoveryCodeHashes { get; set; } = [];

    public int FailedLogins { get; set; }
    public DateTimeOffset? LockedUntilUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastLoginUtc { get; set; }
    public DateTimeOffset PasswordChangedUtc { get; set; }
    /// <summary>Zuletzt verwendete Geräte (ab 0.39.0): JSON [{"id":…,"pinned":…}], neueste zuerst. Gilt auf jedem Rechner.</summary>
    public string? RecentDevicesJson { get; set; }
    /// <summary>Filter-Vorlagen der Geräteliste (ab 0.41.0): JSON [{"name":…,"state":{…},"scope":…}].</summary>
    public string? DeviceViewsJson { get; set; }
    /// <summary>Filter-Vorlagen des Activity Feeds (ab 0.46.0), gleiche Form wie <see cref="DeviceViewsJson"/>.</summary>
    public string? AuditViewsJson { get; set; }
    /// <summary>Vorlagen der Seite „Alarme“ (ab 0.76.0).</summary>
    public string? AlarmViewsJson { get; set; }
    /// <summary>Filtervorlagen der Check-Pakete (ab 0.76.0).</summary>
    public string? PackageViewsJson { get; set; }
    /// <summary>Ansicht und Spalten der Seite „Alarme“ (ab 0.76.0), siehe AlarmPrefs; null = wie ab Werk.</summary>
    public string? AlarmPrefsJson { get; set; }
    /// <summary>Nach „Jetzt ausführen“ nicht melden, was die Checks ergeben haben (ab 0.76.0). Fehlschläge werden immer gemeldet.</summary>
    public bool QuietRuns { get; set; }
    /// <summary>Tabellen zeigen alle Einträge der Seite untereinander, statt am unteren Fensterrand zu enden (ab 0.79.0), siehe fit.js.</summary>
    public bool LongTables { get; set; } = true;
    /// <summary>Alle Reiter bei Geräten und Kunden, was nicht in eine Zeile passt, steht in einer zweiten (ab 0.98.0, ab Werk ein). Aus: Was nicht passt, steht unter „Mehr“, siehe tab-row.js.</summary>
    public bool OneRowTabs { get; set; } = true;
    /// <summary>Filter-Vorlagen des Reiters „Zeiten“ (ab 0.70.3).</summary>
    public string? WorkViewsJson { get; set; }
    /// <summary>Gewählte Spalten der Geräteliste (ab 0.43.0): JSON ["customer","site",…,"cf:&lt;id&gt;"]; null = Standard.</summary>
    public string? DeviceColumnsJson { get; set; }
    /// <summary>Aufbau des Cockpits (ab 0.55.0), siehe CockpitLayout. In 0.54.0 stand hier die Liste der ausgeblendeten Kacheln; null = Standard.</summary>
    public string? CockpitJson { get; set; }
    /// <summary>Filter der Karte „Aktuelle Alarme“ im Cockpit (ab 0.76.1), siehe AlarmCardFilter; null = alles, zehn Zeilen.</summary>
    public string? AlarmCardJson { get; set; }
    /// <summary>Einträge pro Seite in allen Listen (ab 0.45.0), einer der Werte aus PageSizes.All.</summary>
    public int PageSize { get; set; } = Bastion.Server.Users.PageSizes.Default;

    /// <summary>Eigene, strengere Regel zum automatischen Abmelden (ab 0.70.3), siehe SignOutRule; null = Vorgabe.</summary>
    public string? SignOutJson { get; set; }

    /// <summary>Filter-Vorlagen der Benutzerliste (ab 0.46.0), gleiche Form wie <see cref="DeviceViewsJson"/>.</summary>
    public string? UserViewsJson { get; set; }

    /// <summary>Filter-Vorlagen des Inventars (ab 0.56.0), gleiche Form wie <see cref="DeviceViewsJson"/>; Scope ist der Bereich.</summary>
    public string? InfraViewsJson { get; set; }
    /// <summary>Gewählte Spalten der Hardware-Liste (ab 0.56.0), gleiche Form wie <see cref="DeviceColumnsJson"/>.</summary>
    public string? HardwareColumnsJson { get; set; }

    /// <summary>Spalten und Breiten der übrigen Tabellen (ab 0.70.1), siehe TableLayouts; null = alle wie ab Werk.</summary>
    public string? TableLayoutsJson { get; set; }

    /// <summary>Das Auge in allen Dateibrowsern (ab 0.71.0): versteckte Dateien und Ordner zeigen.</summary>
    public bool ShowHiddenFiles { get; set; }
    /// <summary>Bereiche, die in der normalen Suche (Strg+K) fehlen, siehe <see cref="Search.SearchAreas"/> (ab 0.76.1).</summary>
    public string[] SearchHidden { get; set; } = [];
    /// <summary>Bereiche, die im Menü nach „/“ fehlen.</summary>
    public string[] SlashHidden { get; set; } = [];

    /// <summary>Sprache der Weboberfläche (ab 0.73.0), z. B. „en“; null = Vorgabe aus den Einstellungen.</summary>
    public string? Language { get; set; }
    /// <summary>Schreibweise von Datum und Zeit (ab 0.73.0), siehe DateStyle; null = Vorgabe.</summary>
    public string? DateFormat { get; set; }

    /// <summary>Selbst verschobene Kästen der Topologie (ab 0.70.4), siehe TopologyMoves; null = keine.</summary>
    public string? TopologyJson { get; set; }

    /// <summary>Einstellungen der Fernwartung (ab 0.64.0), siehe RemotePrefs; null = noch nie geändert.</summary>
    public string? RemotePrefsJson { get; set; }

    /// <summary>Wann der Benutzer der Lizenz der Sysinternals-Werkzeuge zugestimmt hat (ab 0.70.0); null = noch nicht.</summary>
    public DateTimeOffset? SysinternalsAcceptedUtc { get; set; }

    /// <summary>Genau eine Rolle je Benutzer (ab 0.46.0, vorher Gruppen); null = keine.</summary>
    public Guid? RoleId { get; set; }
    public RoleEntity? Role { get; set; }
    public List<PasskeyEntity> Passkeys { get; set; } = [];

    public string Label => DisplayName.Length > 0 ? DisplayName : Username;
}

/// <summary>Offener Link aus „Kennwort vergessen“ (ab 0.113.0). Vom Link selbst steht hier nur die Prüfsumme.</summary>
public sealed class PasswordResetEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public byte[] TokenHash { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public string Ip { get; set; } = "";
}

/// <summary>Anbieter für Single Sign-on (ab 0.113.0), siehe SignIn.ProviderConfig.</summary>
public sealed class LoginProviderEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>oidc, github, saml oder ldap</summary>
    public string Kind { get; set; } = "";
    public string Template { get; set; } = "";
    public bool Enabled { get; set; }
    public int Order { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public DateTimeOffset CreatedUtc { get; set; }
    /// <summary>Zuletzt hat sich hierüber jemand mit Vollzugriff angemeldet. Leer nach jeder Änderung an der Verbindung.</summary>
    public DateTimeOffset? ProvedUtc { get; set; }
}

/// <summary>Verbindet ein Konto beim Anbieter mit einem Benutzer.</summary>
public sealed class LoginLinkEntity
{
    public Guid Id { get; set; }
    public Guid ProviderId { get; set; }
    public Guid UserId { get; set; }
    public string Subject { get; set; } = "";
    /// <summary>Wie das Konto beim Anbieter heißt, nur zur Anzeige.</summary>
    public string Name { get; set; } = "";
    /// <summary>Der Anbieter hat das Konto angelegt und bestimmt seine Rolle.</summary>
    public bool Managed { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
}

/// <summary>Rolle mit Rechten (ab 0.46.0, vorher Gruppe).</summary>
public sealed class RoleEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Administrator: immer alle Rechte, lässt sich weder ändern noch löschen.</summary>
    public bool IsSystem { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public List<UserEntity> Users { get; set; } = [];
}

/// <summary>
/// Ein Recht für einen Benutzer oder eine Rolle (genau eins von beiden), entweder für alle Kunden
/// (<see cref="CustomerId"/> leer) oder nur für einen Kunden.
/// </summary>
public sealed class PermissionGrantEntity
{
    public Guid Id { get; set; }
    public Guid? UserId { get; set; }
    public Guid? RoleId { get; set; }
    public string Permission { get; set; } = "";
    public Guid? CustomerId { get; set; }
}

/// <summary>WebAuthn-Anmeldedaten (Passkey oder Sicherheitsschlüssel) als zweiter Faktor.</summary>
public sealed class PasskeyEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public byte[] CredentialId { get; set; } = [];
    /// <summary>Öffentlicher Schlüssel im COSE-Format.</summary>
    public byte[] PublicKey { get; set; } = [];
    public long SignCount { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
}

/// <summary>Gesperrte Adresse (ab 0.89.0), von Hand oder nach zu vielen fehlgeschlagenen Anmeldungen.</summary>
public sealed class IpBlockEntity
{
    public Guid Id { get; set; }
    /// <summary>IP-Adresse, Netz (CIDR) oder Hostname.</summary>
    public string Address { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>Wer gesperrt hat, bei <see cref="Auto"/> leer.</summary>
    public string By { get; set; } = "";
    public bool Auto { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    /// <summary>null = dauerhaft</summary>
    public DateTimeOffset? UntilUtc { get; set; }
    /// <summary>So viele Anfragen hat diese Sperre abgewiesen.</summary>
    public long Hits { get; set; }
    public DateTimeOffset? LastHitUtc { get; set; }
}

/// <summary>Eine Anmeldung oder ein Versuch (ab 0.89.0), Zeile im Anmeldeverlauf.</summary>
public sealed class LoginAttemptEntity
{
    public long Id { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public Guid? UserId { get; set; }
    /// <summary>So, wie er eingegeben wurde. Diesen Benutzer muss es nicht geben.</summary>
    public string UserName { get; set; } = "";
    public string Ip { get; set; } = "";
    /// <summary>Kürzel (ISO 3166) zum Zeitpunkt der Anmeldung; null = nicht bekannt oder lokales Netz.</summary>
    public string? Country { get; set; }
    public string Browser { get; set; } = "";
    /// <summary>Einer der Werte aus <see cref="Users.LoginLog"/>: ok, failed, locked, blocked.</summary>
    public string Result { get; set; } = "";
    /// <summary>Womit angemeldet oder warum nicht.</summary>
    public string Details { get; set; } = "";
    /// <summary>Jemand hat den Fehlversuch zur Kenntnis genommen. Erfolgreiche Anmeldungen brauchen das nicht.</summary>
    public bool Seen { get; set; }
}

/// <summary>Protokoll sicherheitsrelevanter Aktionen (Anmeldungen, Rechte, Fernwartung, Entfernen …).</summary>
public sealed class AuditEntity
{
    public long Id { get; set; }
    public DateTimeOffset TimeUtc { get; set; }
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    /// <summary>Art des Ziels (ab 0.46.0), siehe AuditActions.Types.</summary>
    public string TargetType { get; set; } = "";
    /// <summary>Id von Kunde, Standort, Benutzer, Rolle …, ohne Fremdschlüssel: Der Eintrag überlebt das Ziel.</summary>
    public Guid? TargetId { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? CustomerId { get; set; }
    /// <summary>Kundenname zum Zeitpunkt des Eintrags.</summary>
    public string CustomerName { get; set; } = "";
    public string Details { get; set; } = "";
    /// <summary>true = erfolgreich, false = fehlgeschlagen, null = läuft noch auf dem Gerät.</summary>
    public bool? Success { get; set; } = true;
    public string Error { get; set; } = "";
    /// <summary>Auftrag auf dem Gerät, dessen Ergebnis nachgetragen wird.</summary>
    public string? JobId { get; set; }
    /// <summary>Wann das Ergebnis des Auftrags kam (ab 0.70.3).</summary>
    public DateTimeOffset? FinishedUtc { get; set; }
    /// <summary>Vorher und nachher je Angabe (ab 0.70.3), siehe <see cref="Users.AuditChanges"/>.</summary>
    public string? ChangesJson { get; set; }
    public string Ip { get; set; } = "";

    public const short Waiting = 0, Open = 1, Closed = 2;
    /// <summary>Schon in der Kette (ab 0.113.0)? <see cref="Open"/> = der Eintrag ja, das Ergebnis des Auftrags noch nicht. Siehe <see cref="Users.AuditChain"/>.</summary>
    public short Sealed { get; set; }
}

/// <summary>Kette der Prüfsummen über den Activity Feed (ab 0.113.0), siehe <see cref="Users.AuditChain"/>.</summary>
public sealed class AuditChainEntity
{
    public const short Entry = 1, Result = 2;

    /// <summary>Lückenlos fortlaufend.</summary>
    public long Seq { get; set; }
    public long EntryId { get; set; }
    /// <summary><see cref="Entry"/> oder <see cref="Result"/>, das nachgetragene Ergebnis eines Auftrags.</summary>
    public short Kind { get; set; }
    /// <summary>Zeitpunkt des Eintrags, nach ihm richtet sich die Aufbewahrung.</summary>
    public DateTimeOffset TimeUtc { get; set; }
    /// <summary>SHA-256 über den Inhalt.</summary>
    public byte[] Hash { get; set; } = [];
    /// <summary>HMAC über den Vorgänger und diese Zeile.</summary>
    public byte[] Mac { get; set; } = [];
}

/// <summary>Wie lange jemand mit einem Werkzeug an einem Gerät war (ab 0.70.3, Activity Feed → „Zeiten“). Überlebt Gerät, Kunde und Benutzer.</summary>
public sealed class WorkTimeEntity
{
    public Guid Id { get; set; }
    /// <summary>Siehe <see cref="Users.WorkTypes"/>.</summary>
    public string Type { get; set; } = "";
    public Guid? AgentId { get; set; }
    public string DeviceName { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public string CustomerName { get; set; } = "";
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    public DateTimeOffset StartUtc { get; set; }
    /// <summary>Letztes Lebenszeichen. Startet der Server neu, gilt es als Ende.</summary>
    public DateTimeOffset SeenUtc { get; set; }
    /// <summary>null = läuft, oder bei <see cref="Unknown"/> weiß niemand, wann Schluss war.</summary>
    public DateTimeOffset? EndUtc { get; set; }
    /// <summary>Bastion sieht nur den Start, etwa bei RustDesk.</summary>
    public bool Unknown { get; set; }
}
