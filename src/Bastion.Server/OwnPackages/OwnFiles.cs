using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Tls;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.OwnPackages;

/// <summary>Datei zum Ausliefern.</summary>
/// <param name="Path">null = noch nicht da, siehe <paramref name="Error"/>.</param>
/// <param name="Error">Warum sie gerade nicht zu holen ist. null und kein Pfad = sie ist unterwegs.</param>
public sealed record OwnReady(string? Path, string? Error = null);

/// <summary>
/// Dateien eigener Pakete (ab 0.101.0). Neue liegen zuerst im Datenordner, der Hintergrund bringt sie an ihren Speicherort. Dateien von entfernten Speicherorten
/// hält ein Zwischenspeicher bereit. Umgezogen wird so: kopieren, Prüfsumme vergleichen, erst dann am alten Ort löschen.
/// </summary>
public sealed class OwnFiles(IServiceScopeFactory scopes, TlsOptions tls, IDataProtectionProvider protection, OwnSettings settings, TimeProvider time, ILogger<OwnFiles> logger) : BackgroundService
{
    private const string Purpose = "Bastion.PackageStores.v1";
    public const string DefaultFolder = "/pakete";
    public const string FolderName = "packages";

    private string Root => Path.GetFullPath(Path.Combine(tls.DataDirectory, FolderName));
    /// <summary>Ablage, wenn /pakete nicht eingebunden ist.</summary>
    public string Fallback => Path.Combine(Root, "files");
    /// <summary>Unterwegs zum Speicherort oder von dort geholt.</summary>
    private string Cache => Path.Combine(Root, "cache");
    private string PathOf(string sha) => Path.Combine(Cache, sha);

    private readonly SemaphoreSlim _wake = new(0, 1), _work = new(1, 1);
    private readonly ConcurrentDictionary<string, Task> _fetching = new();
    private readonly ConcurrentDictionary<string, (string Error, DateTimeOffset At)> _failed = new();
    private readonly ConcurrentDictionary<string, int> _percent = new();
    /// <summary>Fortschritt einer Datei, die gerade kopiert wird.</summary>
    public int? PercentOf(string sha) => _percent.TryGetValue(sha, out var p) ? p : null;

    // ---------- Speicherorte ----------

    public static StoreSettings SettingsOf(OwnStoreEntity s)
    {
        try { return JsonSerializer.Deserialize<StoreSettings>(s.SettingsJson, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public string? Protect(StoreSecret secret) => secret.Empty ? null : protection.CreateProtector(Purpose).Protect(JsonSerializer.Serialize(secret, JsonSerializerOptions.Web));
    public StoreSecret SecretOf(OwnStoreEntity s)
    {
        if (s.Secret is null) return StoreSecret.None;
        try { return JsonSerializer.Deserialize<StoreSecret>(protection.CreateProtector(Purpose).Unprotect(s.Secret), JsonSerializerOptions.Web) ?? StoreSecret.None; }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { throw new StoreException("Die Zugangsdaten sind nicht mehr lesbar.", "Trag sie am Speicherort neu ein.", ex); }
    }
    public PackageStorage Open(OwnStoreEntity s) => PackageStorage.Create(s.Kind, SettingsOf(s), SecretOf(s), Fallback);

    /// <summary>Beim ersten Start gibt es genau einen Speicherort: den Ordner auf dem Host.</summary>
    public async Task InitializeAsync(BastionDbContext db, CancellationToken ct = default)
    {
        await settings.LoadAsync(db, ct);
        if (await db.OwnStores.AnyAsync(ct)) return;
        db.OwnStores.Add(new() { Id = Guid.CreateVersion7(), Name = "Lokal", Kind = StoreKinds.Local, Standard = true, SettingsJson = JsonSerializer.Serialize(new StoreSettings(Folder: DefaultFolder), JsonSerializerOptions.Web), CreatedUtc = time.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Paketspeicher: „Lokal“ angelegt, {State}", FolderStorage.IsMounted(DefaultFolder) ? FolderStorage.IsLocked(DefaultFolder) ? $"{DefaultFolder} ist eingebunden, aber Bastion darf dort nicht schreiben. Die Dateien liegen so lange in {Fallback}" : $"{DefaultFolder} ist eingebunden" : $"{DefaultFolder} ist nicht eingebunden, die Dateien liegen in {Fallback}");
    }

    /// <summary>Prüft einen Speicherort und hält das Ergebnis fest.</summary>
    public async Task TestAsync(BastionDbContext db, OwnStoreEntity s, CancellationToken ct)
    {
        (s.TestedUtc, s.Error) = (time.GetUtcNow(), null);
        try
        {
            using var storage = Open(s);
            await storage.TestAsync(ct);
            s.FreeBytes = await storage.FreeAsync(ct);
            logger.LogInformation("Paketspeicher „{Name}“ ({Kind}): Verbindung steht", s.Name, StoreKinds.Label(s.Kind));
        }
        catch (StoreException ex)
        {
            s.Error = Clip(ex.Full);
            logger.LogWarning("Paketspeicher „{Name}“ ({Kind}): {Message} ({Cause})", s.Name, StoreKinds.Label(s.Kind), ex.Message, ex.InnerException?.Message ?? "keine weiteren Angaben");
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Freier Platz auf dem Datenträger, auf dem der lokale Speicher liegt.</summary>
    public long FreeHere()
    {
        // Vor der ersten Datei gibt es den Ordner noch nicht.
        try { return new DriveInfo(FolderStorage.IsMounted(DefaultFolder) && !FolderStorage.IsLocked(DefaultFolder) ? DefaultFolder : Directory.Exists(Root) ? Root : tls.DataDirectory).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { logger.LogDebug("Freier Platz nicht lesbar: {Message}", ex.Message); return 0; }
    }

    private static string Clip(string s) => s.Length <= 1000 ? s : s[..1000];

    // ---------- Platz ----------

    /// <summary>Warum für so viele Bytes kein Platz ist, null = es passt.</summary>
    public async Task<string?> RoomAsync(BastionDbContext db, long bytes, Guid? store, CancellationToken ct)
    {
        var limits = settings.Limits;
        Directory.CreateDirectory(Cache);
        var free = new DriveInfo(Cache).AvailableFreeSpace;
        if (free - bytes < limits.KeepFree * OwnLimits.Gb) return $"Auf dem Server ist nicht genug Platz frei. {limits.KeepFree} GB bleiben immer frei, das steht unter Einstellungen, Paketspeicher.";
        var target = store ?? await db.OwnStores.Where(s => s.Standard).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        if (limits.LocalMax > 0 && await db.OwnStores.AnyAsync(s => s.Id == target && s.Kind == StoreKinds.Local, ct)
            && await db.OwnFiles.Where(f => (f.MoveTo ?? f.StoreId) == target).SumAsync(f => (long?)f.Size, ct) + bytes > limits.LocalMax * OwnLimits.Gb)
            return $"Der lokale Speicher ist mit {limits.LocalMax} GB voll. Lösche alte Versionen, nimm einen anderen Speicherort oder erhöhe die Grenze unter Einstellungen, Paketspeicher.";
        return null;
    }

    // ---------- Annehmen ----------

    /// <summary>Übernimmt eine fertig hochgeladene Datei. Gibt es sie schon, bleibt sie, wo sie ist.</summary>
    /// <param name="store">Wunsch-Speicherort, null = der Standard.</param>
    public async Task AddAsync(BastionDbContext db, string path, string sha, long size, Guid? store, CancellationToken ct)
    {
        var known = await db.OwnFiles.FirstOrDefaultAsync(f => f.Sha256 == sha, ct);
        if (known is not null)
        {
            // Sonst räumte der Hintergrund eine gerade unbenutzte Datei weg, bevor die neue Version gespeichert ist.
            known.CreatedUtc = time.GetUtcNow();
            if (await ThereAsync(db, known, ct)) { File.Delete(path); return; }
            logger.LogWarning("Paketspeicher: {File} war verloren gegangen und wird neu abgelegt", sha[..12]);
        }
        var target = store is { } wanted && await db.OwnStores.AnyAsync(s => s.Id == wanted, ct) ? wanted : await db.OwnStores.Where(s => s.Standard).Select(s => s.Id).FirstAsync(ct);
        Directory.CreateDirectory(Cache);
        File.Move(path, PathOf(sha), overwrite: true);
        if (known is null) db.OwnFiles.Add(new() { Sha256 = sha, Size = size, MoveTo = target, CreatedUtc = time.GetUtcNow() });
        else (known.StoreId, known.MoveTo, known.Error, known.Tries, known.TriedUtc) = (null, target, null, 0, null);
        _failed.TryRemove(sha, out _);
    }

    /// <summary>Ist die Datei wirklich noch da? Ein Speicherort, der gerade nicht antwortet, zählt als ja.</summary>
    private async Task<bool> ThereAsync(BastionDbContext db, OwnFileEntity file, CancellationToken ct)
    {
        if (File.Exists(PathOf(file.Sha256))) return true;
        if (await db.OwnStores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == file.StoreId, ct) is not { } store) return false;
        try { using var storage = Open(store); return await storage.SizeAsync(file.Sha256, ct) == file.Size; }
        catch (StoreException ex) { return !ex.Missing; }
    }

    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    // ---------- Ausliefern ----------

    /// <summary>Liegt die Datei hier schon bereit? Sonst holt Bastion sie im Hintergrund.</summary>
    public async Task<OwnReady> ReadyAsync(BastionDbContext db, string sha, CancellationToken ct)
    {
        var file = await db.OwnFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Sha256 == sha, ct);
        if (file is null) return new(null, "Die Datei gibt es in Bastion nicht mehr.");
        var cached = PathOf(sha);
        if (File.Exists(cached)) { Touch(cached); return new(cached); }
        if (await db.OwnStores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == file.StoreId, ct) is not { } store) return new(null, "Die Datei ist auf dem Server verloren gegangen. Lade die Version noch einmal hoch.");
        if (store.Kind is StoreKinds.Local or StoreKinds.Nfs)
        {
            using var folder = (FolderStorage)Open(store);
            return folder.Find(sha) is { } path ? new(path) : new(null, FolderStorage.NotThere().Full);
        }
        if (_failed.TryGetValue(sha, out var failed) && time.GetUtcNow() - failed.At < TimeSpan.FromMinutes(1)) return new(null, failed.Error);
        _ = _fetching.GetOrAdd(sha, _ => Task.Run(() => FetchAsync(store, sha, file.Size)));
        return new(null);
    }

    /// <summary>Link direkt zum Speicher, wenn der Speicherort das kann und der Admin es eingeschaltet hat.</summary>
    public async Task<string?> DirectAsync(BastionDbContext db, string sha, TimeSpan lifetime, CancellationToken ct)
    {
        var store = await db.OwnFiles.AsNoTracking().Where(f => f.Sha256 == sha && f.StoreId != null).Join(db.OwnStores, f => f.StoreId, s => s.Id, (f, s) => s).FirstOrDefaultAsync(ct);
        if (store is not { Kind: StoreKinds.S3 } || !SettingsOf(store).Direct) return null;
        try
        {
            using var storage = Open(store);
            return storage.DirectUrl(sha, lifetime, time.GetUtcNow());
        }
        catch (StoreException ex) { logger.LogWarning("Paketspeicher „{Name}“: kein direkter Link, {Message}", store.Name, ex.Message); return null; }
    }

    private static void Touch(string path) { try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    private async Task FetchAsync(OwnStoreEntity store, string sha, long size)
    {
        try
        {
            await LoadAsync(store, sha, size, CancellationToken.None);
            _failed.TryRemove(sha, out _);
        }
        catch (Exception ex)
        {
            var text = ex is StoreException s ? s.Full : "Die Datei ließ sich nicht vom Speicherort holen.";
            _failed[sha] = (text, time.GetUtcNow());
            logger.LogWarning(ex is StoreException ? ex.InnerException : ex, "Paketspeicher „{Name}“: {File} nicht geholt, {Message}", store.Name, sha[..12], text);
        }
        finally { _fetching.TryRemove(sha, out _); }
    }

    /// <summary>Holt eine Datei in den Zwischenspeicher. Sie steht dort erst unter ihrem Namen, wenn die Prüfsumme stimmt.</summary>
    private async Task LoadAsync(OwnStoreEntity store, string sha, long size, CancellationToken ct)
    {
        Directory.CreateDirectory(Cache);
        if (new DriveInfo(Cache).AvailableFreeSpace - size < settings.Limits.KeepFree * OwnLimits.Gb) MakeRoom(size);
        var part = PathOf(sha) + ".teil";
        var started = time.GetTimestamp();
        try
        {
            using var storage = Open(store);
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            await using (var counting = new ProgressStream(file, size, p => _percent[sha] = p))
            {
                await storage.GetAsync(sha, counting, ct);
                await counting.FlushAsync(ct);
                file.Position = 0;
                if (!Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)).Equals(sha, StringComparison.Ordinal)) throw new StoreException("Die Datei am Speicherort ist beschädigt.", "Lade die Version noch einmal hoch.");
            }
            File.Move(part, PathOf(sha), overwrite: true);
            logger.LogInformation("Paketspeicher „{Name}“: {File} mit {Size} geholt, {Seconds:0.0} s", store.Name, sha[..12], Size(size), time.GetElapsedTime(started).TotalSeconds);
        }
        finally
        {
            _percent.TryRemove(sha, out _);
            File.Delete(part);
        }
    }

    public static string Size(long bytes) => StorageReport.Text(bytes);

    // ---------- Hintergrund ----------

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning(ex, "Paketspeicher nicht abgeglichen"); }
            try { await _wake.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bringt Dateien an ihren Speicherort und räumt auf.</summary>
    internal async Task RunAsync(CancellationToken ct)
    {
        await _work.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var now = time.GetUtcNow();
            foreach (var sha in await db.OwnFiles.AsNoTracking().Where(f => f.MoveTo != null).OrderBy(f => f.StoreId != null).ThenBy(f => f.CreatedUtc).Select(f => f.Sha256).ToListAsync(ct))
            {
                var file = await db.OwnFiles.FirstOrDefaultAsync(f => f.Sha256 == sha, ct);
                if (file?.MoveTo is null || file.TriedUtc is { } tried && now - tried < Wait(file.Tries)) continue;
                await MoveAsync(db, file, ct);
            }
            await CleanAsync(db, now, ct);
        }
        finally { _work.Release(); }
    }

    private static TimeSpan Wait(int tries) => tries switch { 0 => TimeSpan.Zero, 1 => TimeSpan.FromMinutes(1), 2 => TimeSpan.FromMinutes(5), 3 => TimeSpan.FromMinutes(15), _ => TimeSpan.FromHours(1) };

    private async Task MoveAsync(BastionDbContext db, OwnFileEntity file, CancellationToken ct)
    {
        var (sha, from) = (file.Sha256, file.StoreId is { } old ? await db.OwnStores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == old, ct) : null);
        var to = await db.OwnStores.AsNoTracking().FirstAsync(s => s.Id == file.MoveTo, ct);
        if (from?.Id == to.Id) { file.MoveTo = null; await db.SaveChangesAsync(ct); return; }
        try
        {
            // Aus einem Ordner auf dem Server geht es ohne Umweg über den Zwischenspeicher.
            string? source = File.Exists(PathOf(sha)) ? PathOf(sha) : null;
            if (source is null && from is not null)
            {
                if (from.Kind is StoreKinds.Local or StoreKinds.Nfs) { using var folder = (FolderStorage)Open(from); source = folder.Find(sha) ?? throw FolderStorage.NotThere(); }
                else { await LoadAsync(from, sha, file.Size, ct); source = PathOf(sha); }
            }
            if (source is null) throw new StoreException("Die Datei ist auf dem Server verloren gegangen.", "Lade die Version noch einmal hoch.") { Missing = true };
            using var target = Open(to);
            await using (var content = new FileStream(source, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.SequentialScan }))
            await using (var counting = new ProgressStream(content, file.Size, p => _percent[sha] = p))
                await target.PutAsync(sha, counting, file.Size, ct);
            if (await target.SizeAsync(sha, ct) != file.Size) throw new StoreException("Die Datei kam am Speicherort nicht vollständig an.", "Bastion versucht es von selbst noch einmal.");
            // Bevor am alten Ort etwas verschwindet, muss die Kopie lesbar und gleich sein.
            if (from is not null)
            {
                await using var check = new HashStream();
                await target.GetAsync(sha, check, ct);
                if (check.Hash() != sha) throw new StoreException("Die Kopie am neuen Speicherort ist beschädigt.", "Am alten Ort ist nichts gelöscht. Bastion versucht es von selbst noch einmal.");
            }
            (file.StoreId, file.MoveTo, file.Error, file.Tries, file.TriedUtc) = (to.Id, null, null, 0, null);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Paketspeicher: {File} mit {Size} liegt jetzt in „{Name}“{From}", sha[..12], Size(file.Size), to.Name, from is null ? "" : $", vorher in „{from.Name}“");
            if (to.Kind is StoreKinds.Local or StoreKinds.Nfs) Quiet(PathOf(sha));
            if (from is not null)
                try { using var before = Open(from); await before.DeleteAsync(sha, ct); }
                catch (StoreException ex) { logger.LogWarning("Paketspeicher „{Name}“: {File} dort nicht gelöscht, {Message}", from.Name, sha[..12], ex.Message); }
        }
        catch (StoreException ex)
        {
            (file.Error, file.Tries, file.TriedUtc) = (Clip(ex.Full), file.Tries + 1, time.GetUtcNow());
            // Was am alten Ort fehlt, taucht nicht von selbst wieder auf. Weitere Versuche würden nur das Fenster „Pakete umziehen“ blockieren.
            if (ex.Missing && from is not null) (file.MoveTo, file.Tries) = (null, 0);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Paketspeicher „{Name}“: {File} nicht übertragen (Versuch {Try}), {Message} ({Cause})", to.Name, sha[..12], file.Tries, ex.Message, ex.InnerException?.Message ?? "keine weiteren Angaben");
        }
        finally { _percent.TryRemove(sha, out _); }
    }

    /// <summary>Löscht Dateien, die kein Paket mehr braucht, und hält den Zwischenspeicher in seiner Grenze.</summary>
    private async Task CleanAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var before = now.AddMinutes(-10);
        foreach (var f in await db.OwnFiles.Where(f => f.CreatedUtc < before && !db.OwnVersionFiles.Any(v => v.Sha256 == f.Sha256) && !db.BlockFiles.Any(b => b.Sha256 == f.Sha256)).OrderBy(f => f.CreatedUtc).Take(100).ToListAsync(ct))
        {
            if (f.TriedUtc is { } tried && now - tried < Wait(f.Tries)) continue;
            try
            {
                if (await db.OwnStores.AsNoTracking().FirstOrDefaultAsync(s => s.Id == f.StoreId, ct) is { } store) { using var storage = Open(store); await storage.DeleteAsync(f.Sha256, ct); }
                Quiet(PathOf(f.Sha256));
                db.Remove(f);
                logger.LogInformation("Paketspeicher: {File} mit {Size} gelöscht, kein Paket braucht die Datei mehr", f.Sha256[..12], Size(f.Size));
            }
            catch (StoreException ex)
            {
                (f.Error, f.Tries, f.TriedUtc) = (Clip(ex.Full), f.Tries + 1, now);
                logger.LogWarning("Paketspeicher: {File} nicht gelöscht, {Message}", f.Sha256[..12], ex.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        if (!Directory.Exists(Cache)) return;
        var known = (await db.OwnFiles.AsNoTracking().Select(f => new { f.Sha256, f.StoreId }).ToListAsync(ct)).ToDictionary(f => f.Sha256, f => f.StoreId);
        foreach (var f in new DirectoryInfo(Cache).EnumerateFiles().Where(f => !known.ContainsKey(f.Name) && f.LastWriteTimeUtc < now.UtcDateTime.AddDays(-1))) Quiet(f.FullName);
        MakeRoom(0, [.. known.Where(k => k.Value is null).Select(k => k.Key)]);
    }

    /// <summary>Wirft aus dem Zwischenspeicher, was am längsten niemand geladen hat.</summary>
    /// <param name="waiting">Noch nicht am Speicherort angekommen, die bleiben.</param>
    private void MakeRoom(long needed, HashSet<string>? waiting = null)
    {
        if (waiting is null)
        {
            using var scope = scopes.CreateScope();
            waiting = [.. scope.ServiceProvider.GetRequiredService<BastionDbContext>().OwnFiles.AsNoTracking().Where(f => f.StoreId == null).Select(f => f.Sha256)];
        }
        var files = new DirectoryInfo(Cache).GetFiles().Where(f => f.Extension.Length == 0 && !waiting.Contains(f.Name)).OrderBy(f => f.LastAccessTimeUtc).ToList();
        var limits = settings.Limits;
        var used = files.Sum(f => f.Length);
        foreach (var f in files)
        {
            // Ohne Zwischenspeicher bleibt eine Datei trotzdem kurz da, sonst käme sie nie bei einem Gerät an.
            if (limits.Cache == 0 && needed == 0 && f.LastAccessTimeUtc > time.GetUtcNow().UtcDateTime.AddMinutes(-15)) return;
            if (used + needed <= limits.Cache * OwnLimits.Gb && (needed == 0 || new DriveInfo(Cache).AvailableFreeSpace - needed >= limits.KeepFree * OwnLimits.Gb)) return;
            used -= f.Length;
            Quiet(f.FullName);
            logger.LogInformation("Paketspeicher: {File} aus dem Zwischenspeicher entfernt", f.Name[..Math.Min(12, f.Name.Length)]);
        }
    }

    private void Quiet(string path)
    {
        // Unter Linux darf eine Datei verschwinden, während sie noch jemand liest.
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("{Path} nicht gelöscht: {Message}", path, ex.Message); }
    }
}

/// <summary>Meldet, wie viel schon durchgelaufen ist.</summary>
internal sealed class ProgressStream(Stream inner, long size, Action<int> told) : Stream
{
    private long _done;
    private int _last = -1;
    private int Count(int n)
    {
        _done += n;
        var percent = size > 0 ? (int)Math.Min(100, _done * 100 / size) : 100;
        if (percent != _last) told(_last = percent);
        return n;
    }
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set { inner.Position = value; _done = value; } }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Count(await inner.ReadAsync(buffer, cancellationToken));
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override long Seek(long offset, SeekOrigin origin) => _done = inner.Seek(offset, origin);
    public override void SetLength(long value) => inner.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); Count(count); }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { await inner.WriteAsync(buffer, cancellationToken); Count(buffer.Length); }
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
}

/// <summary>Nimmt nur die Prüfsumme und behält nichts.</summary>
internal sealed class HashStream : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _length;
    public string Hash() => Convert.ToHexStringLower(_hash.GetHashAndReset());
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _length;
    public override long Position { get => _length; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer) { _hash.AppendData(buffer); _length += buffer.Length; }
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) { Write(buffer.Span); return ValueTask.CompletedTask; }
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) { Write(buffer.AsSpan(offset, count)); return Task.CompletedTask; }
    protected override void Dispose(bool disposing) { if (disposing) _hash.Dispose(); base.Dispose(disposing); }
}
