namespace Bastion.Server.Data;

/// <summary>Eigenes Paket (ab 0.101.0): ein Programm, dessen Installationsdateien in Bastion hochgeladen sind.</summary>
public sealed class OwnPackageEntity
{
    public Guid Id { get; set; }
    /// <summary>Teil der Kennung „own:beispiel-warenwirtschaft“. Bleibt gleich, auch wenn der Name sich ändert.</summary>
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Nur für diesen Kunden, null = für alle.</summary>
    public Guid? CustomerId { get; set; }
    /// <summary>Name in der Programmliste von Windows, Sterne stehen für beliebigen Text. null = wie das Paket oder wie bei der ersten Installation gesehen.</summary>
    public string? InstalledAs { get; set; }
    /// <summary>Namen ohne Version, unter denen das Programm nach einer Installation in der Programmliste stand.</summary>
    public List<string> FoundNames { get; set; } = [];
    /// <summary>Hinterlässt keinen Eintrag in der Programmliste, zum Beispiel Vorlagen oder Schriften. Dann zählt, was Bastion selbst installiert hat.</summary>
    public bool Unlisted { get; set; }
    /// <summary>Eigene Frist für alte Versionen in Tagen, 0 = nie löschen, null = wie in den Einstellungen (ab 0.106.0).</summary>
    public int? KeepDays { get; set; }
    /// <summary>So viele der letzten Versionen bleiben in jedem Fall, null = wie in den Einstellungen.</summary>
    public int? KeepVersions { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
    public List<OwnVersionEntity> Versions { get; set; } = [];
}

/// <summary>Eine hochgeladene Version eines eigenen Pakets. Verteilt wird nur, was freigegeben ist.</summary>
public sealed class OwnVersionEntity
{
    public Guid Id { get; set; }
    public Guid PackageId { get; set; }
    public string Version { get; set; } = "";
    /// <summary>Art des Installationsprogramms, siehe <see cref="OwnPackages.InstallerKinds"/>.</summary>
    public string Kind { get; set; } = "exe";
    /// <summary>Merkmal, an dem Bastion die Art erkannt hat.</summary>
    public string? Mark { get; set; }
    public string? Publisher { get; set; }
    public string? Signer { get; set; }
    public string? Arch { get; set; }
    /// <summary>Kennungen von Windows Installer aus der Datei.</summary>
    public string? ProductCode { get; set; }
    public string? UpgradeCode { get; set; }
    /// <summary>So nennt sich diese Version in der Programmliste, gelernt aus der ersten Installation.</summary>
    public string? Shown { get; set; }
    /// <summary>Verschlüsselt, Parameter können einen Lizenzschlüssel enthalten.</summary>
    public string InstallArgs { get; set; } = "";
    public string UninstallArgs { get; set; } = "";
    public int TimeoutMinutes { get; set; } = 60;
    /// <summary>Liste von <see cref="Shared.Contracts.OwnExitCode"/> als JSON.</summary>
    public string CodesJson { get; set; } = "[]";
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    /// <summary>null = noch nicht freigegeben. Der Test davor ist freiwillig.</summary>
    public DateTimeOffset? ReleasedUtc { get; set; }
    public string? ReleasedBy { get; set; }
    /// <summary>Letzter Testlauf.</summary>
    public Guid? TestJobId { get; set; }
    /// <summary>Die erste Datei ist das Installationsprogramm.</summary>
    public List<OwnVersionFileEntity> Files { get; set; } = [];
}

public sealed class OwnVersionFileEntity
{
    public Guid VersionId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

/// <summary>Hochgeladene Datei. Dieselbe Datei liegt nur einmal da, auch wenn mehrere Versionen sie benutzen.</summary>
public sealed class OwnFileEntity
{
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    /// <summary>Speicherort, an dem sie liegt. null = noch in den Daten von Bastion, unterwegs zu <see cref="MoveTo"/>.</summary>
    public Guid? StoreId { get; set; }
    public Guid? MoveTo { get; set; }
    /// <summary>Warum der letzte Versuch gescheitert ist.</summary>
    public string? Error { get; set; }
    public int Tries { get; set; }
    public DateTimeOffset? TriedUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Speicherort für eigene Pakete.</summary>
public sealed class OwnStoreEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Siehe <see cref="OwnPackages.Storage.StoreKinds"/>.</summary>
    public string Kind { get; set; } = "local";
    /// <summary>Neue Pakete landen hier. Es gibt genau einen.</summary>
    public bool Standard { get; set; }
    /// <summary><see cref="OwnPackages.Storage.StoreSettings"/> als JSON, ohne Geheimnisse.</summary>
    public string SettingsJson { get; set; } = "{}";
    /// <summary>Verschlüsselte Zugangsdaten.</summary>
    public string? Secret { get; set; }
    public DateTimeOffset? TestedUtc { get; set; }
    /// <summary>null = in Ordnung oder noch nie geprüft, siehe <see cref="TestedUtc"/>.</summary>
    public string? Error { get; set; }
    public long? FreeBytes { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Was Bastion auf einem Gerät von einem eigenen Paket installiert hat. Damit steht die Version auch dann fest, wenn die Programmliste sie anders nennt.</summary>
public sealed class OwnInstallEntity
{
    public Guid AgentId { get; set; }
    public Guid PackageId { get; set; }
    public string Version { get; set; } = "";
    /// <summary>Version in der Programmliste gleich danach. Steht dort inzwischen eine andere, hat jemand das Programm auf anderem Weg geändert.</summary>
    public string? Shown { get; set; }
    public DateTimeOffset AtUtc { get; set; }
}
