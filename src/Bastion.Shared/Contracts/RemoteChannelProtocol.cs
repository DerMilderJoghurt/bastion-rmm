namespace Bastion.Shared.Contracts;

/// <summary>Art eines Relay-Kanals zwischen Browser und Agent.</summary>
public static class RemoteChannelKinds
{
    public const string Shell = "shell";
    public const string Files = "files";
    public const string Tunnel = "tunnel";
    /// <summary>VM-Konsole (Proxmox-QEMU über vncproxy): roher RFB-Bytestrom, erste Nachricht = JSON-Text mit dem VNC-Kennwort.</summary>
    public const string Console = "console";
    /// <summary>SSH, RDP und VPN (ab Agent 0.48.0), siehe <see cref="RemoteNetProtocol"/>. Option: "port:&lt;Nummer&gt;", "device" oder "network".</summary>
    public const string Net = "net";
}

/// <summary>Auftrag an den Agent, einen Kanal (Remote-Shell oder Dateibrowser) über das Relay aufzubauen.</summary>
/// <param name="Option">Bei der Shell: "powershell", "cmd", "pwsh", "bash" oder "sh", optional mit "@&lt;Sitzungs-ID&gt;"
/// (Windows: als der in dieser Sitzung angemeldete Benutzer statt als SYSTEM), oder "pct:&lt;vmid&gt;" (Proxmox-Container betreten).
/// Bei der VM-Konsole: "&lt;knoten&gt;:&lt;vmid&gt;".</param>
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
    /// <summary>Option des Kanals, mit der der Dateibrowser als angemeldeter Benutzer läuft (ab 0.79.0): „user:MUSTER\erika“. Ohne sie läuft er als Dienst.</summary>
    private const string AsUser = "user:";
    public static string UserOption(string account) => AsUser + account;
    public static string? AccountOf(string? option) => option?.StartsWith(AsUser, StringComparison.Ordinal) == true && option.Length > AsUser.Length ? option[AsUser.Length..] : null;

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
    /// <summary>Desktop des angemeldeten Benutzers (Ziel für Dateien aus dem Fernwartungsfenster).</summary>
    public const string OpHome = "home";

    /// <summary>Dateien/Ordner (Paths) in den Ordner Target kopieren. Gibt es den Namen schon: „… - Kopie“.</summary>
    public const string OpCopy = "copy";
    /// <summary>Dateien/Ordner (Paths) in den Ordner Target verschieben.</summary>
    public const string OpMove = "move";
    /// <summary>Dateien/Ordner (Paths) als ZIP-Datei Name im Ordner Target packen.</summary>
    public const string OpZip = "zip";
    /// <summary>Dateien/Ordner (Paths) als ZIP herunterladen (wird unterwegs gepackt, Größe vorher unbekannt).</summary>
    public const string OpDownloadZip = "downloadzip";
    /// <summary>Speicheranalyse: Größe aller Einträge eines Ordners (Unterordner rekursiv).</summary>
    public const string OpUsage = "usage";
    /// <summary>Eigenschaften einer Datei oder eines Ordners.</summary>
    public const string OpProperties = "properties";
    /// <summary>Größe eines Ordners rekursiv berechnen (ab 0.27.0; Eigenschaften rechnen Ordner nicht mehr sofort).</summary>
    public const string OpSize = "size";
    /// <summary>Attribute setzen (ab 0.27.0): ReadOnly, Hidden (nur Windows).</summary>
    public const string OpAttributes = "attrs";

    /// <summary>Dateien und Ordner nach Namen, Endung, Größe und Datum suchen (ab Agent 0.66.0). Ohne Path in allen Laufwerken.
    /// Treffer kommen laufend mit Done = false.</summary>
    public const string OpSearch = "search";
    /// <summary>Zeigt, was sich aufräumen lässt (ab Agent 0.66.0).</summary>
    public const string OpCleanup = "cleanup";
    /// <summary>Räumt die in Paths genannten Bereiche auf (<see cref="CleanupKeys"/>), ab Agent 0.66.0. Pfade nimmt der Agent hier nicht an.</summary>
    public const string OpCleanupRun = "cleanuprun";

    /// <summary>Vor dem Hochladen ganzer Ordner (ab Agent 0.84.0): Welche der Dateien in Paths gibt es unter Path schon? Ändert nichts.
    /// Die Antwort nennt sie in Entries, Name ist dabei der Pfad ab Path. Folders sind die Unterordner, die entstehen sollen.</summary>
    public const string OpUploadCheck = "uploadcheck";
    /// <summary>Unterordner (Folders) unter Path anlegen, vorhandene bleiben (ab Agent 0.84.0).</summary>
    public const string OpMkdirs = "mkdirs";

    /// <summary>
    /// Prüft einen Pfad innerhalb des Zielordners, wie ihn der Browser beim Hochladen von Ordnern schickt („Fotos/2026“): nur Namen mit
    /// „/“ dazwischen, nichts davon führt nach oben oder an eine andere Stelle.
    /// </summary>
    public static bool IsInside(string? path)
        => path is { Length: > 0 and <= 4096 } && path.Split('/') is { Length: <= 100 } parts
            && parts.All(p => p.Trim() is { Length: > 0 and <= 255 } name && name is not ("." or "..") && !p.Contains('\\') && !p.Any(char.IsControl));

    /// <summary>Operationen, die nur lesen (Recht „Dateien ansehen“).</summary>
    public static bool IsReadOnly(string? op) => op is OpRoots or OpList or OpDownload or OpHome or OpDownloadZip or OpUsage or OpProperties or OpSize or OpSearch or OpCleanup;
}

/// <summary>Bereiche beim Aufräumen.</summary>
public static class CleanupKeys
{
    public const string Temp = "temp", Trash = "trash", UpdateDownloads = "updates", UpdateComponents = "components", Packages = "packages";
}

/// <param name="Path">Ordner oder Datei. Bei upload/mkdir der Zielordner.</param>
/// <param name="Name">Neuer Name (upload, mkdir, rename).</param>
/// <param name="Size">Dateigröße beim Hochladen.</param>
/// <param name="Paths">Mehrere Quellen (copy, move, zip, downloadzip).</param>
/// <param name="Target">Zielordner (copy, move, zip).</param>
/// <param name="Sub">Beim Hochladen ganzer Ordner der Unterordner von Path, mit „/“ getrennt (ab Agent 0.84.0).</param>
/// <param name="Folders">Unterordner von Path, mit „/“ getrennt (uploadcheck, mkdirs).</param>
/// <param name="Refresh">Speicheranalyse neu berechnen, statt das gemerkte Ergebnis zu nehmen (ab Agent 0.66.0).</param>
public sealed record FileRequest(uint Id, string Op, string? Path = null, string? Name = null, long Size = 0, bool Overwrite = false,
    IReadOnlyList<string>? Paths = null, string? Target = null, bool? ReadOnly = null, bool? Hidden = null,
    FileSearch? Search = null, bool Refresh = false, string? Sub = null, IReadOnlyList<string>? Folders = null);

/// <summary>Suche im Dateibrowser. Alle Angaben gelten zusammen, leere zählen nicht.</summary>
/// <param name="Text">Wörter, die alle im Namen stehen müssen. Ein Wort mit * oder ? muss auf den ganzen Namen passen.</param>
/// <param name="Extensions">Endungen ohne Punkt, eine davon muss passen.</param>
/// <param name="Folders">true = nur Ordner, false = nur Dateien, null = beides.</param>
public sealed record FileSearch(string? Text = null, IReadOnlyList<string>? Extensions = null, long? MinSize = null, long? MaxSize = null,
    DateTimeOffset? After = null, DateTimeOffset? Before = null, bool? Folders = null);

/// <summary>Eigenschaften einer Datei oder eines Ordners (bei Ordnern Inhalt rekursiv gezählt).</summary>
public sealed record FileProperties(string Path, bool Dir, long Size, long Files, long Folders, DateTimeOffset? Created,
    DateTimeOffset? Modified, DateTimeOffset? Accessed, string Attributes, string? Owner, bool Incomplete,
    bool SizeKnown = true, bool ReadOnly = false, bool Hidden = false, string? Group = null, string? Mode = null,
    IReadOnlyList<FileAccessEntry>? Access = null, bool CanHide = false);

/// <summary>Ein Eintrag der Berechtigungen (ab 0.27.0). Windows: ACL-Eintrag; Linux/macOS: Besitzer, Gruppe, Andere bzw. POSIX-ACL.</summary>
public sealed record FileAccessEntry(string Account, string Rights, bool Allow, bool Inherited = false);

/// <param name="Path">Ganzer Pfad, nur bei Treffern der Suche.</param>
/// <param name="Mount">Anderes Laufwerk, das in diesem Ordner hängt. Die Speicheranalyse zählt es nicht mit.</param>
public sealed record FileEntry(string Name, bool Dir, long Size, DateTimeOffset? Modified, bool Hidden = false, string? Path = null, bool Mount = false);

/// <summary>Umfang einer Speicheranalyse oder Suche (ab Agent 0.66.0), auch als Zwischenstand.</summary>
/// <param name="Unreadable">Ordner, die sich nicht lesen ließen.</param>
/// <param name="More">Einträge, die wegen der Menge nicht einzeln in der Antwort stehen, zusammen <paramref name="MoreSize"/> Bytes.</param>
public sealed record FileScan(long Files, long Folders, long Unreadable = 0, long More = 0, long MoreSize = 0, DateTimeOffset? At = null, string? Current = null);

/// <param name="Key">Siehe <see cref="CleanupKeys"/>.</param>
/// <param name="Size">Belegter Platz, nach dem Aufräumen der freigewordene. null = vorher nicht bekannt.</param>
/// <param name="Failed">Dateien, die sich nicht löschen ließen, meist weil sie in Benutzung sind.</param>
public sealed record CleanupItem(string Key, long? Size, long Files, long Failed = 0, string? Error = null);

/// <param name="Done">Bei Downloads: true im letzten Paket (nach allen Stücken).</param>
/// <param name="Drives">Bei roots (ab Agent 0.66.0): dieselben Laufwerke mit Bezeichnung, Dateisystem und freiem Platz.</param>
public sealed record FileResponse(uint Id, bool Ok, string? Error = null, string? Path = null, IReadOnlyList<FileEntry>? Entries = null,
    long Size = 0, bool Done = true, string? User = null, FileProperties? Properties = null, IReadOnlyList<DriveDto>? Drives = null,
    FileScan? Scan = null, IReadOnlyList<CleanupItem>? Cleanup = null);

/// <summary>
/// Tunnel „URL im Agentennetz öffnen“: Der Server schickt HTTP-Anfragen über den Relay-WebSocket, der Agent stellt sie
/// an das Ziel im lokalen Netz und schickt die Antwort zurück. Mehrere Anfragen gleichzeitig, unterschieden per u32 id.
/// Erstes Byte = Typ, dann u32 id, dann Nutzdaten.
/// </summary>
public static class RemoteTunnelProtocol
{
    // Server → Agent
    /// <summary>Anfragekopf als UTF-8-JSON (<see cref="TunnelRequestHead"/>).</summary>
    public const byte RequestHead = 0x80;
    /// <summary>Stück des Anfrage-Inhalts.</summary>
    public const byte RequestBody = 0x81;
    /// <summary>Anfrage-Inhalt vollständig.</summary>
    public const byte RequestEnd = 0x82;
    /// <summary>Anfrage abbrechen (Browser hat aufgegeben).</summary>
    public const byte Cancel = 0x83;

    // Agent → Server
    /// <summary>Antwortkopf als UTF-8-JSON (<see cref="TunnelResponseHead"/>).</summary>
    public const byte ResponseHead = 0x90;
    /// <summary>Stück des Antwort-Inhalts.</summary>
    public const byte ResponseBody = 0x91;
    /// <summary>Antwort vollständig.</summary>
    public const byte ResponseEnd = 0x92;
    /// <summary>Fehler (UTF-8-Text), z. B. Ziel nicht erreichbar.</summary>
    public const byte Error = 0x93;

    public const int ChunkSize = 64 * 1024;
    /// <summary>Höchstens so viele Anfragen gleichzeitig pro Tunnel.</summary>
    public const int MaxConcurrent = 32;

    /// <summary>
    /// Ziel prüfen und auf Schema, Host und Port kürzen ("http://192.0.2.10:8080"). Nur http und https.
    /// Ohne Schema wird http angenommen.
    /// </summary>
    public static Uri? NormalizeTarget(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2000) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        return uri;
    }
}

/// <param name="Path">Pfad mit Abfrage, beginnt mit "/".</param>
/// <param name="Headers">Kopfzeilen (ohne Hop-by-Hop), Namen wie gesendet.</param>
/// <param name="Origin">Anderer Ursprung als das Tunnelziel (z. B. nach einer Umleitung auf einen anderen Host), sonst null.</param>
public sealed record TunnelRequestHead(string Method, string Path, IReadOnlyList<string[]> Headers, bool HasBody, string? Origin = null);

public sealed record TunnelResponseHead(int Status, IReadOnlyList<string[]> Headers);
