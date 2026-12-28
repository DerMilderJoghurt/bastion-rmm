using System.Collections.Concurrent;
using System.Security.Cryptography;
using Bastion.Server.Data;
using Bastion.Server.Tls;

namespace Bastion.Server.OwnPackages;

/// <summary>Eine Datei, die gerade hochgeladen wird oder auf „Paket speichern“ wartet.</summary>
public sealed class OwnUpload(Guid id, string user, string name, long size, string path, DateTimeOffset at) : IDisposable
{
    public Guid Id => id;
    public string User => user;
    public string Name => name;
    public long Size => size;
    public string Path => path;
    public long Done { get; internal set; }
    public DateTimeOffset At { get; internal set; } = at;
    /// <summary>Erst wenn alles da ist.</summary>
    public string? Sha256 { get; internal set; }
    public InstallerFacts? Facts { get; internal set; }
    internal IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    public void Dispose() { Hash.Dispose(); Gate.Dispose(); }
}

/// <summary>Nimmt große Dateien in Stücken an. Bricht eins ab, schickt der Browser nur dieses noch einmal.</summary>
public sealed class OwnUploads(TlsOptions tls, OwnFiles files, OwnSettings settings, TimeProvider time, ILogger<OwnUploads> logger)
{
    /// <summary>Größe eines Stücks. Auch hinter einem Reverse Proxy mit 10 MB Grenze kommt es durch.</summary>
    public const int Piece = 8 * 1024 * 1024;
    private const int MaxPerUser = OwnPackageRules.MaxExtra + 5;
    private static readonly TimeSpan Keep = TimeSpan.FromHours(12);
    private readonly ConcurrentDictionary<Guid, OwnUpload> _open = new();
    private string Folder => Path.GetFullPath(Path.Combine(tls.DataDirectory, OwnFiles.FolderName, "uploads"));

    public OwnUpload? Find(Guid id, string user) => _open.TryGetValue(id, out var u) && u.User == user ? u : null;

    /// <param name="first">Installationsprogramm, sonst eine Zusatzdatei.</param>
    public async Task<(string? Problem, OwnUpload? Upload)> StartAsync(BastionDbContext db, string user, string? name, long size, bool first, Guid? store, CancellationToken ct)
    {
        Clean();
        var clean = OwnPackageRules.FileName(name);
        if (clean is null) return ("Dieser Dateiname geht unter Windows nicht.", null);
        if (first && Path.GetExtension(clean).ToLowerInvariant() is not (".msi" or ".exe")) return ("Bitte eine MSI- oder EXE-Datei auswählen.", null);
        if (size <= 0) return ("Die Datei ist leer.", null);
        if (size > settings.Limits.MaxFile * OwnLimits.Gb) return ($"Eine Datei darf höchstens {settings.Limits.MaxFile} GB groß sein. Die Grenze steht unter Einstellungen, Paketspeicher.", null);
        if (_open.Values.Count(u => u.User == user) >= MaxPerUser) return ("Es sind noch zu viele angefangene Dateien da. Bitte später noch einmal versuchen.", null);
        if (await files.RoomAsync(db, size + _open.Values.Sum(u => u.Size - u.Done), store, ct) is { } full) return (full, null);
        Directory.CreateDirectory(Folder);
        var id = Guid.NewGuid();
        OwnUpload upload = new(id, user, clean, size, Path.Combine(Folder, id.ToString("N")), time.GetUtcNow());
        await File.WriteAllBytesAsync(upload.Path, [], ct);
        _open[id] = upload;
        logger.LogInformation("Eigene Pakete: {User} lädt „{Name}“ mit {Size} hoch", user, Users.AuditLog.OneLine(clean), OwnFiles.Size(size));
        return (null, upload);
    }

    /// <summary>Hängt das nächste Stück an. Kam es schon einmal an, ist nichts zu tun.</summary>
    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> AppendAsync(OwnUpload u, long offset, Stream content, CancellationToken ct)
    {
        await u.Gate.WaitAsync(ct);
        try
        {
            if (offset != u.Done) return offset < u.Done ? null : "Ein Stück der Datei fehlt. Bitte noch einmal hochladen.";
            await using var file = new FileStream(u.Path, FileMode.Open, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
            // Ein abgebrochenes Stück beginnt wieder von vorn.
            file.SetLength(u.Done);
            file.Position = u.Done;
            using var piece = new MemoryStream();
            var buffer = new byte[1 << 16];
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                if (piece.Length + read > Piece || u.Done + piece.Length + read > u.Size) return "Die Datei ist größer als angekündigt.";
                piece.Write(buffer, 0, read);
            }
            var data = piece.GetBuffer().AsMemory(0, (int)piece.Length);
            await file.WriteAsync(data, ct);
            u.Hash.AppendData(data.Span);
            (u.Done, u.At) = (u.Done + data.Length, time.GetUtcNow());
            if (u.Done < u.Size) return null;
            await file.FlushAsync(ct);
            u.Sha256 = Convert.ToHexStringLower(u.Hash.GetHashAndReset());
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Eigene Pakete: Stück von „{Name}“ nicht geschrieben", u.Name);
            return "Der Server konnte die Datei nicht schreiben. Vielleicht ist der Datenträger voll.";
        }
        finally { u.Gate.Release(); }
        logger.LogInformation("Eigene Pakete: „{Name}“ ist vollständig da, Prüfsumme {Sha}", u.Name, u.Sha256);
        return null;
    }

    /// <summary>Sieht in ein fertig hochgeladenes Installationsprogramm hinein.</summary>
    /// <returns>null = das ist gar keins.</returns>
    public InstallerFacts? Read(OwnUpload u)
    {
        if (u.Facts is not null) return u.Facts;
        using var file = new FileStream(u.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        u.Facts = InstallerReader.Read(file, logger);
        logger.LogInformation("Eigene Pakete: „{Name}“ {Result}", u.Name, u.Facts is { } f ? $"erkannt als {InstallerKinds.Label(f.Kind)} (Merkmal {f.Mark ?? "keins"}), Name {f.Name ?? "–"}, Version {f.Version ?? "–"}, Aussteller {f.Signer ?? "nicht signiert"}" : "ist kein Installationsprogramm für Windows");
        return u.Facts;
    }

    public void Drop(OwnUpload u)
    {
        if (!_open.TryRemove(u.Id, out _)) return;
        try { File.Delete(u.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("Upload {Id} nicht gelöscht: {Message}", u.Id, ex.Message); }
        u.Dispose();
    }

    /// <summary>Was liegen geblieben ist, auch von vor dem letzten Neustart.</summary>
    private void Clean()
    {
        var now = time.GetUtcNow();
        foreach (var u in _open.Values.Where(u => now - u.At > Keep)) Drop(u);
        if (!Directory.Exists(Folder)) return;
        foreach (var f in new DirectoryInfo(Folder).EnumerateFiles().Where(f => f.LastWriteTimeUtc < now.UtcDateTime - Keep && !(Guid.TryParseExact(f.Name, "N", out var id) && _open.ContainsKey(id))))
            try { f.Delete(); } catch (IOException) { }
    }
}
