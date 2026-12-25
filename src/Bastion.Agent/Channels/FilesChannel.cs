using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Dateibrowser: Laufwerke und Ordner auflisten, Dateien herunter- und hochladen, Ordner anlegen, umbenennen, löschen.
/// Läuft mit den Rechten des Dienstes, mit <c>user</c> mit denen eines angemeldeten Benutzers. Hochgeladene Dateien landen erst unter einem temporären Namen.
/// </summary>
internal sealed class FilesChannel(ChannelSocket socket, ILogger<FilesChannel> logger, UserFiles? user = null, string? problem = null)
{
    public const long MaxUpload = 4L * 1024 * 1024 * 1024;
    private const string UploadSuffix = ".bastion-upload";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Letzte Speicheranalyse dieser Sitzung.</summary>
    private volatile SpaceAnalysis? _analysis;
    private readonly ConcurrentDictionary<uint, CancellationTokenSource> _downloads = new();
    private readonly Dictionary<uint, Upload> _uploads = new();
    /// <summary>Endet mit der Sitzung. Nur damit darf ein laufendes Senden abbrechen, sonst reißt das Abbrechen einer Übertragung die Verbindung mit.</summary>
    private CancellationToken _session;

    private sealed class Upload(FileStream stream, string temp, string target, long size)
    {
        public FileStream Stream { get; } = stream;
        public string Temp { get; } = temp;
        public string Target { get; } = target;
        public long Size { get; } = size;
        public long Received { get; set; }
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var ct = _session = session.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var msg = await socket.ReceiveAsync(RemoteFilesProtocol.ChunkSize + 64 * 1024, ct);
                if (msg is null || msg.Length == 0) break;
                switch (msg[0])
                {
                    case RemoteFilesProtocol.Request:
                        var request = JsonSerializer.Deserialize<FileRequest>(msg.AsSpan(1), Json);
                        if (request is not null) await HandleAsync(request, ct);
                        break;
                    case RemoteFilesProtocol.UploadChunk when msg.Length >= 5:
                        await ChunkAsync(BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(1)), msg.AsMemory(5), ct);
                        break;
                    case RemoteFilesProtocol.Cancel when msg.Length >= 5:
                        CancelTransfer(BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(1)));
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException or InvalidDataException or JsonException) { }
        finally
        {
            session.Cancel();
            foreach (var id in _uploads.Keys.ToList()) CancelTransfer(id);
        }
    }

    private Task ReplyAsync(FileResponse response, CancellationToken ct)
        => socket.SendAsync(RemoteFilesProtocol.Response, JsonSerializer.SerializeToUtf8Bytes(response, Json), ct, line: _session);

    private async Task HandleAsync(FileRequest r, CancellationToken ct)
    {
        try
        {
            if (problem is not null) throw new InvalidOperationException(problem);
            switch (r.Op)
            {
                case RemoteFilesProtocol.OpRoots:
                    Background(r.Id, ct, _ =>
                    {
                        var drives = Drives();
                        if (user is not null && OperatingSystem.IsWindows()) drives.AddRange(user.Network());
                        return new FileResponse(r.Id, true, Entries: drives.Select(d => new FileEntry(d.Name, true, d.TotalBytes, null)).ToList(), Drives: drives);
                    });
                    break;
                case RemoteFilesProtocol.OpHome:
                    var home = user is not null && OperatingSystem.IsWindows() ? user.Desktop() : UserDesktop();
                    await ReplyAsync(new FileResponse(r.Id, true, Path: home.Path, User: home.User), ct);
                    break;
                case RemoteFilesProtocol.OpList:
                    var dir = Full(r.Path);
                    await ReplyAsync(new FileResponse(r.Id, true, Path: dir, Entries: List(dir)), ct);
                    break;
                case RemoteFilesProtocol.OpDownload:
                    StartDownload(r.Id, Full(r.Path), ct);
                    break;
                case RemoteFilesProtocol.OpUpload:
                    BeginUpload(r);
                    await ReplyAsync(new FileResponse(r.Id, true, Done: false), ct);
                    if (r.Size == 0) await CompleteEmptyAsync(r.Id, ct);
                    break;
                case RemoteFilesProtocol.OpUploadCheck:
                {
                    var into = Full(r.Path);
                    Background(r.Id, ct, token => new FileResponse(r.Id, true, Path: into, Entries: FolderUpload.Existing(into, r.Folders ?? [], r.Paths ?? [], token)));
                    break;
                }
                case RemoteFilesProtocol.OpMkdirs:
                {
                    var into = Full(r.Path);
                    Background(r.Id, ct, token =>
                    {
                        var made = FolderUpload.Create(into, r.Folders ?? [], token);
                        if (made > 0) logger.LogInformation("Dateibrowser: {Count} Ordner angelegt in {Path}", made, into);
                        return new FileResponse(r.Id, true, Path: into, Size: made);
                    });
                    break;
                }
                case RemoteFilesProtocol.OpMkdir:
                    var created = Path.Combine(Full(r.Path), SafeName(r.Name));
                    Directory.CreateDirectory(created);
                    logger.LogInformation("Dateibrowser: Ordner angelegt {Path}", created);
                    await ReplyAsync(new FileResponse(r.Id, true, Path: created), ct);
                    break;
                case RemoteFilesProtocol.OpRename:
                    var source = Full(r.Path);
                    var dest = Path.Combine(Path.GetDirectoryName(source) ?? throw new InvalidOperationException("Ungültiger Pfad."), SafeName(r.Name));
                    if (Directory.Exists(source)) Directory.Move(source, dest); else File.Move(source, dest);
                    logger.LogInformation("Dateibrowser: {Source} umbenannt in {Dest}", source, dest);
                    await ReplyAsync(new FileResponse(r.Id, true, Path: dest), ct);
                    break;
                case RemoteFilesProtocol.OpDelete:
                    var target = Full(r.Path);
                    if (Path.GetPathRoot(target) == target) throw new InvalidOperationException("Ein Laufwerk lässt sich nicht löschen.");
                    Background(r.Id, ct, _ =>
                    {
                        var analysis = _analysis;
                        var size = analysis?.SizeOf(target) ?? 0;
                        try { if (Directory.Exists(target)) Directory.Delete(target, recursive: true); else File.Delete(target); }
                        catch { _analysis = null; throw; } // vielleicht fehlt schon ein Teil
                        analysis?.Removed(target, size);
                        logger.LogInformation("Dateibrowser: gelöscht {Path}", target);
                        return new FileResponse(r.Id, true);
                    });
                    break;
                case RemoteFilesProtocol.OpCopy or RemoteFilesProtocol.OpMove:
                {
                    var sources = Sources(r);
                    var targetDir = Full(r.Target);
                    var move = r.Op == RemoteFilesProtocol.OpMove;
                    Background(r.Id, ct, token =>
                    {
                        var done = FileOperations.Transfer(sources, targetDir, move, r.Overwrite, token);
                        logger.LogInformation("Dateibrowser: {Count} Einträge {Action} nach {Target}", done.Count, move ? "verschoben" : "kopiert", targetDir);
                        return new FileResponse(r.Id, true, Path: targetDir, Size: done.Count);
                    });
                    break;
                }
                case RemoteFilesProtocol.OpZip:
                {
                    var sources = Sources(r);
                    var targetDir = Full(r.Target);
                    var name = SafeName(r.Name);
                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name += ".zip";
                    Background(r.Id, ct, token =>
                    {
                        var zipPath = FileOperations.UniqueTarget(targetDir, name, isDir: false);
                        int skipped;
                        try
                        {
                            using (var file = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write))
                                skipped = FileOperations.WriteZip(sources, file, token);
                        }
                        catch
                        {
                            try { File.Delete(zipPath); } catch (Exception) { }
                            throw;
                        }
                        logger.LogInformation("Dateibrowser: ZIP erstellt {Path}", zipPath);
                        return new FileResponse(r.Id, true, Path: zipPath, Size: skipped);
                    });
                    break;
                }
                case RemoteFilesProtocol.OpDownloadZip:
                    StartZipDownload(r.Id, Sources(r), ct);
                    break;
                case RemoteFilesProtocol.OpUsage:
                {
                    var usageDir = Full(r.Path);
                    Background(r.Id, ct, token =>
                    {
                        var analysis = _analysis;
                        if (r.Refresh || analysis?.Show(usageDir) is not { } shown)
                        {
                            analysis = SpaceAnalysis.Run(usageDir, TimeSpan.FromMinutes(30),
                                (scan, size) => Progress(new FileResponse(r.Id, true, Path: usageDir, Size: size, Done: false, Scan: scan), token), token);
                            shown = analysis.Show(usageDir)!.Value;
                            _analysis = analysis;
                        }
                        return new FileResponse(r.Id, true, analysis!.Incomplete ? "Nach 30 Minuten beendet, Werte unvollständig." : null,
                            Path: usageDir, Entries: shown.Entries, Size: shown.Total, Scan: shown.Scan);
                    });
                    break;
                }
                case RemoteFilesProtocol.OpSearch:
                {
                    var search = r.Search ?? new FileSearch();
                    var roots = r.Path is null ? Drives().Select(d => d.Name).ToList() : [Full(r.Path)];
                    Background(r.Id, ct, token =>
                    {
                        var scan = new FileSearcher(search, (hits, at) => Progress(new FileResponse(r.Id, true, Entries: hits, Done: false, Scan: at), token), token).Run(roots);
                        return new FileResponse(r.Id, true, Scan: scan);
                    });
                    break;
                }
                case RemoteFilesProtocol.OpCleanup or RemoteFilesProtocol.OpCleanupRun when user is not null:
                    throw new InvalidOperationException("Aufräumen geht nur mit den Rechten des Dienstes.");
                case RemoteFilesProtocol.OpCleanup:
                    Background(r.Id, ct, token => new FileResponse(r.Id, true, Cleanup: DiskCleanup.Measure(token)));
                    break;
                case RemoteFilesProtocol.OpCleanupRun:
                {
                    var areas = r.Paths ?? [];
                    Background(r.Id, ct, token =>
                    {
                        _analysis = null;
                        var done = DiskCleanup.Run(areas, key => Progress(new FileResponse(r.Id, true, Path: key, Done: false), token), token);
                        logger.LogInformation("Dateibrowser: aufgeräumt {Areas}, {Size} Bytes frei", string.Join(", ", areas), done.Sum(d => d.Size ?? 0));
                        return new FileResponse(r.Id, true, Cleanup: done);
                    });
                    break;
                }
                case RemoteFilesProtocol.OpProperties:
                {
                    var path = Full(r.Path);
                    Background(r.Id, ct, token => new FileResponse(r.Id, true, Path: path,
                        Properties: FileOperations.Properties(path, TimeSpan.FromSeconds(30), token, computeSize: false)));
                    break;
                }
                case RemoteFilesProtocol.OpSize:
                {
                    var path = Full(r.Path);
                    Background(r.Id, ct, token => new FileResponse(r.Id, true, Path: path,
                        Properties: FileOperations.Properties(path, TimeSpan.FromMinutes(2), token)));
                    break;
                }
                case RemoteFilesProtocol.OpAttributes:
                {
                    var path = Full(r.Path);
                    FileOperations.SetAttributes(path, r.ReadOnly, r.Hidden);
                    logger.LogInformation("Dateibrowser: Attribute {Path} schreibgeschützt={ReadOnly} versteckt={Hidden}", path, r.ReadOnly, r.Hidden);
                    await ReplyAsync(new FileResponse(r.Id, true, Path: path,
                        Properties: FileOperations.Properties(path, TimeSpan.Zero, ct, computeSize: false)), ct);
                    break;
                }
                default:
                    await ReplyAsync(new FileResponse(r.Id, false, "Unbekannte Anfrage."), ct);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            await ReplyAsync(new FileResponse(r.Id, false, ex.Message), ct);
        }
    }

    private static List<string> Sources(FileRequest r)
    {
        var list = (r.Paths is { Count: > 0 } ? r.Paths : r.Path is null ? [] : [r.Path]).Select(Full).Distinct().ToList();
        if (list.Count == 0) throw new ArgumentException("Nichts ausgewählt.");
        if (list.Count > 10_000) throw new ArgumentException("Zu viele Einträge auf einmal.");
        return list;
    }

    private void Progress(FileResponse response, CancellationToken ct) => ReplyAsync(response, ct).GetAwaiter().GetResult();

    /// <summary>Länger laufende Aufgaben im Hintergrund, damit der Dateibrowser weiter bedienbar bleibt. Abbrechbar wie Downloads.</summary>
    private void Background(uint id, CancellationToken ct, Func<CancellationToken, FileResponse> work)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _downloads[id] = cts;
        _ = Task.Run(async () =>
        {
            try { await ReplyAsync(work(cts.Token), ct); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                try { await ReplyAsync(new FileResponse(id, false, ex.Message), ct); } catch (Exception) { }
            }
            finally
            {
                _downloads.TryRemove(id, out _);
                cts.Dispose();
            }
        }, CancellationToken.None);
    }

    /// <summary>Als ZIP herunterladen: unterwegs packen und in Stücken schicken, Größe steht erst am Ende fest.</summary>
    private void StartZipDownload(uint id, List<string> sources, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _downloads[id] = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await ReplyAsync(new FileResponse(id, true, Size: -1, Done: false), cts.Token);
                await using var output = new ChunkStream(socket, id, cts.Token, _session);
                var skipped = await Task.Run(() => FileOperations.WriteZip(sources, output, cts.Token), cts.Token);
                await output.FlushAsync(cts.Token);
                await ReplyAsync(new FileResponse(id, true, skipped > 0 ? $"{skipped} Dateien ließen sich nicht lesen." : null, Size: output.Total), cts.Token);
                logger.LogInformation("Dateibrowser: als ZIP heruntergeladen {Paths}", string.Join(", ", sources.Take(5)));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                try { await ReplyAsync(new FileResponse(id, false, ex.Message), ct); } catch (Exception) { }
            }
            finally
            {
                _downloads.TryRemove(id, out _);
                cts.Dispose();
            }
        }, CancellationToken.None);
    }

    /// <summary>Schreibstrom, der in Stücken über den Kanal geht (für ZIP-Downloads).</summary>
    private sealed class ChunkStream(ChannelSocket socket, uint id, CancellationToken ct, CancellationToken session) : Stream
    {
        private readonly byte[] _buffer = new byte[RemoteFilesProtocol.ChunkSize];
        private int _count;
        public long Total { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Total; set => throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> data)
        {
            while (data.Length > 0)
            {
                var n = Math.Min(data.Length, _buffer.Length - _count);
                data[..n].CopyTo(_buffer.AsSpan(_count));
                _count += n;
                Total += n;
                data = data[n..];
                if (_count == _buffer.Length) Flush();
            }
        }
        public override void Flush()
        {
            if (_count == 0) return;
            socket.SendAsync(RemoteFilesProtocol.DownloadChunk, _buffer.AsMemory(0, _count), ct, id, session).GetAwaiter().GetResult();
            _count = 0;
        }
        public override Task FlushAsync(CancellationToken cancellationToken) { Flush(); return Task.CompletedTask; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) Flush(); base.Dispose(disposing); }
    }

    internal static string Full(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0')) throw new ArgumentException("Pfad fehlt.");
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Netzwerkpfade sind nicht erlaubt.");
        return full;
    }

    /// <summary>Nur ein Dateiname, keine Pfadteile.</summary>
    internal static string SafeName(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.Contains('/') || name.Contains('\\') || name.Length > 255)
            throw new ArgumentException("Ungültiger Name.");
        return name;
    }

    /// <summary>
    /// Desktop des an der Konsole angemeldeten Benutzers (Windows, auch bei umgeleitetem Desktop), sonst der öffentliche
    /// Desktop. Linux/macOS: Heimatordner des Dienstes. User = Anzeigename des Benutzers (leer, wenn keiner angemeldet ist).
    /// </summary>
    public static (string Path, string User) UserDesktop()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var session = WindowsDesktopFolder.ConsoleSession();
                if (WindowsDesktopFolder.Desktop(session) is { } desktop && Directory.Exists(desktop.Path)) return desktop;
            }
            catch (Exception) { }
            var pub = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            return (Directory.Exists(pub) ? pub : Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "");
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return (Directory.Exists(home) ? home : "/tmp", "");
    }

    /// <summary>Laufwerke, in denen der Dateibrowser anfangen kann. Partitionen ohne Buchstaben gehören nicht dazu.</summary>
    internal static List<DriveDto> Drives()
    {
        if (!OperatingSystem.IsWindows())
        {
            var mounted = DriveCollector.Collect().OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
            if (mounted.All(d => d.Name != "/")) mounted.Insert(0, Describe(new DriveInfo("/"), true));
            return mounted;
        }
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        var result = new List<DriveDto>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady) result.Add(Describe(d, d.Name.Equals(system, StringComparison.OrdinalIgnoreCase))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    private static DriveDto Describe(DriveInfo d, bool system)
        => new(d.Name, OperatingSystem.IsWindows() ? d.VolumeLabel : null, d.DriveFormat, d.TotalSize, d.AvailableFreeSpace, system, Kind: d.DriveType == DriveType.Removable ? "removable" : null);

    private static List<FileEntry> List(string dir)
    {
        var info = new DirectoryInfo(dir);
        if (!info.Exists) throw new IOException("Ordner nicht gefunden.");
        var entries = new List<FileEntry>();
        foreach (var e in info.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
        {
            try
            {
                var isDir = e is DirectoryInfo;
                // Versteckt: Windows-Attribute Hidden/System, unter Linux/macOS führender Punkt.
                var hidden = (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || e.Name.StartsWith('.');
                entries.Add(new FileEntry(e.Name, isDir, isDir ? 0 : ((FileInfo)e).Length, e.LastWriteTimeUtc, hidden));
            }
            catch (Exception) { }
            if (entries.Count >= 10000) break;
        }
        return entries.OrderByDescending(e => e.Dir).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Herunterladen ----
    private void StartDownload(uint id, string path, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _downloads[id] = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
                await ReplyAsync(new FileResponse(id, true, Path: path, Size: file.Length, Done: false), cts.Token);
                var buffer = new byte[RemoteFilesProtocol.ChunkSize];
                int n;
                while ((n = await file.ReadAsync(buffer, cts.Token)) > 0)
                    await socket.SendAsync(RemoteFilesProtocol.DownloadChunk, buffer.AsMemory(0, n), cts.Token, id, ct);
                await ReplyAsync(new FileResponse(id, true, Path: path, Size: file.Length), cts.Token);
                logger.LogInformation("Dateibrowser: heruntergeladen {Path}", path);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { await ReplyAsync(new FileResponse(id, false, ex.Message), ct); } catch (Exception) { }
            }
            finally
            {
                _downloads.TryRemove(id, out _);
                cts.Dispose();
            }
        }, CancellationToken.None);
    }

    // ---- Hochladen ----
    private void BeginUpload(FileRequest r)
    {
        if (r.Size < 0 || r.Size > MaxUpload) throw new InvalidOperationException("Datei zu groß (höchstens 4 GB).");
        var dir = Full(r.Path);
        if (!Directory.Exists(dir)) throw new IOException("Zielordner nicht gefunden.");
        if (r.Sub is { Length: > 0 }) dir = FolderUpload.Inside(dir, r.Sub);
        if (!Directory.Exists(dir)) throw new IOException("Zielordner nicht gefunden.");
        var target = Path.Combine(dir, SafeName(r.Name));
        if (Directory.Exists(target)) throw new IOException("Hier gibt es schon einen Ordner mit diesem Namen.");
        if (File.Exists(target) && !r.Overwrite) throw new IOException("Datei existiert bereits.");
        var temp = target + UploadSuffix;
        var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        _uploads[r.Id] = new Upload(stream, temp, target, r.Size);
    }

    private async Task ChunkAsync(uint id, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        if (!_uploads.TryGetValue(id, out var up)) return;
        try
        {
            if (up.Received + data.Length > up.Size) throw new IOException("Mehr Daten als angekündigt.");
            await up.Stream.WriteAsync(data, ct);
            up.Received += data.Length;
            if (up.Received < up.Size) return;
            await up.Stream.DisposeAsync();
            _uploads.Remove(id);
            File.Move(up.Temp, up.Target, overwrite: true);
            logger.LogInformation("Dateibrowser: hochgeladen {Path} ({Size} Bytes)", up.Target, up.Size);
            await ReplyAsync(new FileResponse(id, true, Path: up.Target, Size: up.Size), ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CancelTransfer(id);
            await ReplyAsync(new FileResponse(id, false, ex.Message), ct);
        }
    }

    /// <summary>Leere Datei: Es kommt kein Stück, daher sofort abschließen.</summary>
    internal async Task CompleteEmptyAsync(uint id, CancellationToken ct) => await ChunkAsync(id, ReadOnlyMemory<byte>.Empty, ct);

    private void CancelTransfer(uint id)
    {
        if (_downloads.TryRemove(id, out var cts)) { try { cts.Cancel(); } catch (ObjectDisposedException) { } }
        if (_uploads.Remove(id, out var up))
        {
            try { up.Stream.Dispose(); File.Delete(up.Temp); } catch (Exception) { }
        }
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class WindowsDesktopFolder
{
    private static readonly Guid FolderDesktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");

    public static uint ConsoleSession() => WTSGetActiveConsoleSessionId();

    public static (string Path, string User)? Desktop(uint session)
    {
        if (session == 0xFFFFFFFF || !WTSQueryUserToken(session, out var token)) return null;
        try
        {
            if (SHGetKnownFolderPath(FolderDesktop, 0, token, out var ptr) != 0) return null;
            try
            {
                var path = System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr) ?? "";
                using var identity = new System.Security.Principal.WindowsIdentity(token);
                return (path, identity.Name);
            }
            finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ptr); }
        }
        finally { CloseHandle(token); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [System.Runtime.InteropServices.DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [System.Runtime.InteropServices.DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
