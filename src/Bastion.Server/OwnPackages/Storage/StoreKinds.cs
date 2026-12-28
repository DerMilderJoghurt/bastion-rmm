namespace Bastion.Server.OwnPackages.Storage;

/// <summary>Art eines Speicherorts, für Paketdateien und ab 0.108.0 auch für die Sicherungen von Bastion.</summary>
public sealed record StoreKind(string Key, string Label, string Hint);

public static class StoreKinds
{
    public const string Local = "local", S3 = "s3", Smb = "smb", Nfs = "nfs", Sftp = "sftp", Ftps = "ftps", WebDav = "webdav";

    public static readonly IReadOnlyList<StoreKind> All =
    [
        new(Local, "Lokal", "Ordner auf dem Host"),
        new(S3, "S3", "AWS, Wasabi, MinIO und andere"),
        new(Smb, "SMB", "Windows-Freigabe oder NAS"),
        new(Nfs, "NFS", "Über Docker eingebunden"),
        new(Sftp, "SFTP", "Über SSH, Kennwort oder Schlüssel"),
        new(Ftps, "FTPS", "FTP mit Verschlüsselung"),
        new(WebDav, "WebDAV", "Zum Beispiel Nextcloud"),
    ];

    public static string Label(string? key) => All.FirstOrDefault(k => k.Key == key)?.Label ?? "Unbekannt";

    /// <summary>Das Symbol als Pfad für ein SVG mit 24 mal 24 Punkten.</summary>
    public static string Icon(string? key) => key switch
    {
        S3 => "M7 18a4 4 0 0 1-.500-8A6 6 0 0 1 18 9.500a4.200 4.200 0 0 1-.500 8.500z",
        Smb => "M4 4h7v6H4zM13 14h7v6h-7zM7.500 10v7H13",
        Nfs => "M4 6h6l2 2h8v11H4z",
        Sftp => "M4 5h16v14H4zM8 9l3 3-3 3M13 15h3",
        Ftps => "M6 11h12v9H6zM9 11V8a3 3 0 0 1 6 0v3",
        WebDav => "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3c3 3 3 15 0 18M12 3c-3 3-3 15 0 18",
        _ => "M4 5h16v6H4zM4 13h16v6H4zM8 8h.01M8 16h.01",
    };
}

/// <summary>Angaben zu einem Speicherort ohne Geheimnisse. Was die Art nicht kennt, bleibt leer.</summary>
/// <param name="Address">S3 und WebDAV: Adresse mit https://. S3 bei AWS: leer.</param>
/// <param name="Server">SMB, SFTP, FTPS: Name oder IP-Adresse.</param>
/// <param name="Share">SMB: Name der Freigabe. S3: Name des Buckets.</param>
/// <param name="Folder">Ordner am Speicherort. Lokal und NFS: Ordner im Container.</param>
/// <param name="User">S3: Access-Key.</param>
/// <param name="ByKey">SFTP: Anmeldung mit Schlüssel statt mit Kennwort.</param>
/// <param name="Implicit">FTPS: verschlüsselt ab dem ersten Byte, üblich ist Port 990.</param>
/// <param name="Direct">S3: Geräte laden mit einem befristeten Link direkt vom Speicher.</param>
/// <param name="Fingerprint">SFTP: Schlüssel des Servers. Sonst: Zertifikat, dem der Admin ausdrücklich vertraut. SHA-256.</param>
public sealed record StoreSettings(string? Address = null, string? Server = null, int? Port = null, string? Share = null, string? Folder = null, string? User = null, string? Domain = null,
    string? Region = null, bool ByKey = false, bool Implicit = false, bool Direct = false, string? Fingerprint = null)
{
    /// <summary>Wohin die Zugangsdaten gehen. Ändert sich das, müssen sie neu eingegeben werden, sonst ließen sie sich an einen fremden Server schicken.</summary>
    public string Target(string kind) => kind switch
    {
        StoreKinds.S3 or StoreKinds.WebDav => (Uri.TryCreate(Address, UriKind.Absolute, out var a) ? a.GetLeftPart(UriPartial.Authority) : "aws:" + Region).ToLowerInvariant(),
        StoreKinds.Local or StoreKinds.Nfs => "",
        _ => $"{Server?.ToLowerInvariant()}:{Port}:{Implicit}",
    };

    /// <summary>So steht der Ort in der Liste, ohne Zugangsdaten.</summary>
    public string Text(string kind) => kind switch
    {
        StoreKinds.S3 => $"{(Uri.TryCreate(Address, UriKind.Absolute, out var a) ? a.Authority : $"s3.{Region}.amazonaws.com")} · Bucket {Share}{(string.IsNullOrEmpty(Folder) ? "" : " · " + Folder)}",
        StoreKinds.Smb => $@"\\{Server}\{Share}{(string.IsNullOrEmpty(Folder) ? "" : @"\" + Folder.Replace('/', '\\').Trim('\\'))}",
        StoreKinds.Sftp or StoreKinds.Ftps => $"{Server}:{Port ?? DefaultPort(kind, Implicit)} · {Folder ?? "/"}",
        StoreKinds.WebDav => $"{Address?.TrimEnd('/')}{(string.IsNullOrEmpty(Folder) ? "" : "/" + Folder.Trim('/'))}",
        _ => Folder ?? "",
    };

    public static int DefaultPort(string kind, bool @implicit = false) => kind switch { StoreKinds.Sftp => 22, StoreKinds.Ftps => @implicit ? 990 : 21, _ => 445 };
}

/// <summary>Zugangsdaten. Sie stehen nur verschlüsselt in der Datenbank und nie im Log.</summary>
/// <param name="Password">Kennwort, bei S3 der Secret-Key.</param>
/// <param name="Key">SFTP: privater Schlüssel.</param>
/// <param name="Passphrase">SFTP: Kennwort des Schlüssels.</param>
public sealed record StoreSecret(string? Password = null, string? Key = null, string? Passphrase = null)
{
    public static readonly StoreSecret None = new();
    public bool Empty => string.IsNullOrEmpty(Password) && string.IsNullOrEmpty(Key);
    public override string ToString() => "StoreSecret";
}

/// <summary>Fehler am Speicherort in einfachen Worten.</summary>
/// <param name="message">Was los ist, ein kurzer Satz.</param>
/// <param name="help">Was man tun kann.</param>
public sealed class StoreException(string message, string? help = null, Exception? inner = null) : Exception(message, inner)
{
    public string? Help => help;
    /// <summary>Der Server zeigt ein Zertifikat, dem Bastion nicht vertraut. Der Admin kann es ausdrücklich erlauben.</summary>
    public string? Fingerprint { get; init; }
    /// <summary>Die Datei gibt es dort nicht.</summary>
    public bool Missing { get; init; }
    public string Full => help is null ? Message : $"{Message} {help}";
}
