namespace Bastion.Server.Data;

/// <summary>Konfiguration für Programmpakete einer Quelle (ab 0.99.0). Für welche Geräte sie gilt, sagen Zuweisungen. Treffen mehrere ein Gerät, gelten alle.</summary>
public sealed class PackageConfigEntity : Patching.ITimetable
{
    public Guid Id { get; set; }
    /// <summary>winget, brew, apt, dnf, flatpak, snap oder die Kennung einer weiteren Paketquelle, siehe <see cref="Packages.PackageRules"/>.</summary>
    public string Source { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    /// <summary>Regeln aus Zuweisungen. Eine Regel darf zu mehreren Konfigurationen gehören.</summary>
    public List<Guid> Rules { get; set; } = [];
    /// <summary>Bastion verteilt nach dem Zeitplan.</summary>
    public bool Auto { get; set; } = true;
    /// <summary>Benutzer sehen die Pakete im Agent-Fenster und installieren sie selbst.</summary>
    public bool Kiosk { get; set; }
    /// <summary>Benutzer dürfen die Pakete im Kiosk auch deinstallieren.</summary>
    public bool KioskRemove { get; set; }
    /// <summary>system oder user = angemeldeter Benutzer mit erhöhten Rechten.</summary>
    public string RunAs { get; set; } = "system";
    /// <summary>keep, update oder all, siehe <see cref="Packages.PackageRules.Kinds"/>.</summary>
    public string What { get; set; } = "keep";
    /// <summary>Liste von <see cref="Packages.ConfigPackage"/> als JSON.</summary>
    public string PackagesJson { get; set; } = "[]";
    /// <summary>Für dieses Softwarepaket hat Bastion die Konfiguration angelegt, als jemand es in einer Zuweisung ausgewählt hat.</summary>
    public Guid? SetId { get; set; }
    /// <summary>Programme aus den Softwarepaketen. Nicht gespeichert, <see cref="Packages.PackageService"/> füllt es beim Laden.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped, System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Packages.ConfigPackage> FromSets { get; set; } = [];
    /// <summary>Nur zum Ordnen und Suchen, sie gelten für keine Geräte.</summary>
    public List<string> Tags { get; set; } = [];
    public string Schedule { get; set; } = "timed";
    public List<int> Times { get; set; } = [];
    public string Missed { get; set; } = "next";
    public bool AtBoot { get; set; }
    public int Every { get; set; } = 240;
    public bool FromBoot { get; set; }
    /// <summary>Ortszeit des Geräts, deshalb ohne Zeitzone gespeichert.</summary>
    public DateTime? OnceAt { get; set; }
    public string Repeat { get; set; } = "daily";
    public int Days { get; set; }
    public int MonthDay { get; set; }
    public int MonthWeek { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Paket, das Bastion nicht installiert und nicht aktualisiert (ab 0.99.0), auch nicht von Hand oder im Kiosk.</summary>
public sealed class PackageExceptionEntity
{
    public Guid Id { get; set; }
    public string Source { get; set; } = "";
    /// <summary>„winget:Mozilla.Firefox“, so wie der Agent das Paket nennt.</summary>
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
    /// <summary>Nur für diesen Kunden. Ohne Kunde und Regel gilt sie überall.</summary>
    public Guid? CustomerId { get; set; }
    /// <summary>Nur für die Geräte dieser Regel aus einer Zuweisung.</summary>
    public Guid? RuleId { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
}

/// <summary>Ein Durchgang einer Konfiguration auf einem Gerät (ab 0.99.0). Er bleibt stehen, damit derselbe Termin nicht zweimal läuft.</summary>
public sealed class PackagePassEntity
{
    /// <summary>Wartet auf das Gerät, sucht dort nach Updates, hat gesucht, ist verteilt oder ausgefallen.</summary>
    public const string Waiting = "waiting", Scanning = "scanning", Ready = "ready", Done = "done", Missed = "missed";
    public Guid Id { get; set; }
    public Guid ConfigId { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>slot, late oder boot, siehe <see cref="Patching.PatchRules.Occasions"/>.</summary>
    public string Occasion { get; set; } = "slot";
    public DateTimeOffset SlotUtc { get; set; }
    public DateTimeOffset UntilUtc { get; set; }
    public string State { get; set; } = Waiting;
    /// <summary>Suche nach Updates, auf die der Durchgang wartet.</summary>
    public string? ScanJobId { get; set; }
    public DateTimeOffset? ScanUtc { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Ein Paket auf einem Gerät: installiert, aktualisiert, deinstalliert oder übersprungen (ab 0.99.0).</summary>
public sealed class PackageJobEntity
{
    /// <summary>Waiting = noch nicht am Gerät, Running = in der Warteschlange des Agents, Reboot = fertig nach einem Neustart.</summary>
    public const string Waiting = "waiting", Running = "running", Ok = "ok", Reboot = "reboot", Failed = "failed", Skipped = "skipped", Undelivered = "undelivered";
    /// <summary>Nur eigene Pakete: Ein Feld für die Parameter ist leer, deshalb ging nichts an das Gerät.</summary>
    public const string Blocked = "blocked";
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>null = direkt aus dem Katalog.</summary>
    public Guid? ConfigId { get; set; }
    /// <summary>Name der Konfiguration zu diesem Zeitpunkt oder wer es angestoßen hat.</summary>
    public string By { get; set; } = "";
    /// <summary>slot, late, boot, manual, kiosk oder test.</summary>
    public string Occasion { get; set; } = "manual";
    public string Source { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>install, upgrade oder uninstall.</summary>
    public string Action { get; set; } = "install";
    public string? FromVersion { get; set; }
    public string? Version { get; set; }
    /// <summary>Eine bestimmte Version war verlangt, sonst die neueste.</summary>
    public bool Pinned { get; set; }
    public string RunAs { get; set; } = "system";
    /// <summary>Windows-Sitzung, in der jemand den Kiosk bedient hat. Dort läuft die Installation, wenn sie als angemeldeter Benutzer läuft.</summary>
    public int? Session { get; set; }
    /// <summary>Weitere Parameter, nur solange der Auftrag noch nicht am Gerät ist. Sie können einen Lizenzschlüssel enthalten.</summary>
    public string? Parameters { get; set; }
    /// <summary>Es waren weitere Parameter dabei.</summary>
    public bool Custom { get; set; }
    public string State { get; set; } = Waiting;
    /// <summary>Nur bei übersprungenen: warum, siehe <see cref="Packages.PackageRules.Skips"/>.</summary>
    public string? Reason { get; set; }
    public string? JobId { get; set; }
    public int? Code { get; set; }
    public int? Inner { get; set; }
    /// <summary>Siehe <see cref="Shared.Contracts.InstallCauses"/>.</summary>
    public string? Cause { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset UntilUtc { get; set; }
    public DateTimeOffset? StartedUtc { get; set; }
    /// <summary>Wann es zuletzt etwas Neues gab, danach sortiert die History.</summary>
    public DateTimeOffset AtUtc { get; set; }
}

/// <summary>Liste einer Paketquelle, so wie sie geholt wurde (ab 0.99.0): der ganze Index von WinGet, Homebrew oder ein Repository von APT und DNF.</summary>
public sealed class PackageFeedEntity
{
    /// <summary>„winget“, „brew“, „cask“ oder „apt|Ubuntu|noble|main“.</summary>
    public string Id { get; set; } = "";
    public string Manager { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>Betriebssysteme der Geräte mit diesem Repository, zum Beispiel „Ubuntu 24.04“.</summary>
    public List<string> Systems { get; set; } = [];
    /// <summary>Repository eines Herstellers, nicht der Distribution.</summary>
    public bool Foreign { get; set; }
    /// <summary>Woran sich erkennen lässt, ob es etwas Neues gibt: ETag oder Prüfsumme.</summary>
    public string? Stamp { get; set; }
    public int Count { get; set; }
    /// <summary>Gepackter Inhalt, nur bei APT und DNF. Daraus entsteht der gemeinsame Katalog.</summary>
    public byte[]? Data { get; set; }
    public DateTimeOffset? FetchedUtc { get; set; }
    public DateTimeOffset? CheckedUtc { get; set; }
    public DateTimeOffset? SeenUtc { get; set; }
    public string? Error { get; set; }
}

/// <summary>Ein Paket im Katalog (ab 0.99.0).</summary>
public sealed class PackageCatalogEntity
{
    public string Manager { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Moniker { get; set; } = "";
    /// <summary>Schlagwörter und Befehle, mit Leerzeichen getrennt.</summary>
    public string Tags { get; set; } = "";
    public string Commands { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Neueste zuerst.</summary>
    public List<string> Versions { get; set; } = [];
    /// <summary>APT und DNF: wofür es das Paket gibt.</summary>
    public List<string> Systems { get; set; } = [];
    /// <summary>APT und DNF: aus welchen Repositorys es kommt.</summary>
    public string Origin { get; set; } = "";
}
