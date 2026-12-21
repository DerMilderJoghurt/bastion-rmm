namespace Bastion.Shared.Contracts;

/// <summary>Art eines Relay-Kanals zwischen Browser und Agent.</summary>
public static class RemoteChannelKinds
{
    public const string Shell = "shell";
    public const string Files = "files";
}

/// <summary>Auftrag an den Agent, einen Kanal (Remote-Shell oder Dateibrowser) über das Relay aufzubauen.</summary>
/// <param name="Option">Bei der Shell: "powershell", "cmd", "pwsh", "bash" oder "sh", optional mit "@&lt;Sitzungs-ID&gt;"
/// (Windows: als der in dieser Sitzung angemeldete Benutzer statt als SYSTEM).</param>
public sealed record RemoteChannelRequest(Guid SessionId, string Kind, string RequestedBy, string? Option = null);

/// <summary>
/// Remote-Shell: Der Agent startet eine Shell als Dienstkonto (Windows: SYSTEM, sonst root) in einer Pseudo-Konsole
/// und reicht den VT-Bytestrom durch (Terminal im Browser: xterm.js). Erstes Byte = Typ.
/// </summary>
public static class RemoteShellProtocol
{
    // Browser → Agent
    /// <summary>Tastatureingaben als UTF-8 (wie vom Terminal erzeugt, inkl. Steuerzeichen und Escape-Folgen).</summary>
    public const byte Input = 0x60;
    /// <summary>Shell beenden und neu starten.</summary>
    public const byte Restart = 0x61;
    /// <summary>Terminalgröße: u16 Spalten, u16 Zeilen. Kommt auch als erste Nachricht vor dem Start.</summary>
    public const byte Resize = 0x62;

    // Agent → Browser
    /// <summary>Ausgabe des Terminals (VT-Bytestrom).</summary>
    public const byte Stdout = 0x70;
    /// <summary>Shell beendet: i32 Exit-Code.</summary>
    public const byte Exited = 0x72;
    /// <summary>Hinweis vom Agent (z. B. "PowerShell 5.1 als SYSTEM gestartet").</summary>
    public const byte Info = 0x73;
    /// <summary>Angemeldete Benutzersitzungen als UTF-8-JSON (Liste von <see cref="RemoteSessionEntry"/>), nur Windows.</summary>
    public const byte Sessions = 0x74;

    /// <summary>Zerlegt die Option in Shell und Benutzersitzung ("pwsh@2" → ("pwsh", 2)).</summary>
    public static (string? Shell, uint? Session) ParseOption(string? option)
    {
        if (string.IsNullOrEmpty(option)) return (null, null);
        var at = option.IndexOf('@');
        if (at < 0) return (option, null);
        var shell = at == 0 ? null : option[..at];
        return (shell, uint.TryParse(option[(at + 1)..], out var id) && id > 0 ? id : null);
    }

    public const int MaxInput = 64 * 1024;
}

/// <summary>
/// Dateibrowser: Anfragen und Antworten als JSON, Dateiinhalte als Binärstücke.
/// Erstes Byte = Typ. Anfragen tragen eine Nummer (id), Antworten und Stücke beziehen sich darauf.
/// </summary>
public static class RemoteFilesProtocol
{
    // Browser → Agent
    /// <summary>Anfrage als UTF-8-JSON (<see cref="FileRequest"/>).</summary>
    public const byte Request = 0x40;
    /// <summary>Stück einer hochgeladenen Datei: u32 id, Bytes.</summary>
    public const byte UploadChunk = 0x41;
    /// <summary>Übertragung abbrechen: u32 id.</summary>
    public const byte Cancel = 0x42;

    // Agent → Browser
    /// <summary>Antwort als UTF-8-JSON (<see cref="FileResponse"/>).</summary>
    public const byte Response = 0x50;
    /// <summary>Stück einer heruntergeladenen Datei: u32 id, Bytes.</summary>
    public const byte DownloadChunk = 0x51;

    public const int ChunkSize = 256 * 1024;

    public const string OpRoots = "roots";
    public const string OpList = "list";
    public const string OpDownload = "download";
    public const string OpUpload = "upload";
    public const string OpMkdir = "mkdir";
    public const string OpRename = "rename";
    public const string OpDelete = "delete";

    /// <summary>Operationen, die nur lesen (Recht „Dateien ansehen“).</summary>
    public static bool IsReadOnly(string? op) => op is OpRoots or OpList or OpDownload;
}

/// <param name="Path">Ordner oder Datei. Bei upload/mkdir der Zielordner.</param>
/// <param name="Name">Neuer Name (upload, mkdir, rename).</param>
/// <param name="Size">Dateigröße beim Hochladen.</param>
public sealed record FileRequest(uint Id, string Op, string? Path = null, string? Name = null, long Size = 0, bool Overwrite = false);

public sealed record FileEntry(string Name, bool Dir, long Size, DateTimeOffset? Modified, bool Hidden = false);

/// <param name="Done">Bei Downloads: true im letzten Paket (nach allen Stücken).</param>
public sealed record FileResponse(uint Id, bool Ok, string? Error = null, string? Path = null, IReadOnlyList<FileEntry>? Entries = null,
    long Size = 0, bool Done = true);
