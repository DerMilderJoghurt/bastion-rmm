using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>Warum eine Sicherung an einem Speicherort nicht liegt oder sich dort nicht löschen ließ.</summary>
public sealed record StoreFailure(string Store, string Message)
{
    public override string ToString() => $"„{Store}“: {Message}";
}

/// <summary>Legt Sicherungen an den Speicherorten ab, prüft sie dort, räumt alte weg und holt sie zurück (ab 0.108.0).</summary>
public sealed class BackupCopies(IServiceScopeFactory scopes, IDataProtectionProvider protection, TimeProvider time, ILogger<BackupCopies> logger)
{
    /// <summary>Ordner im Container für „Lokal“, eingebunden über die compose-Datei.</summary>
    public const string LocalFolder = "/sicherungen";
    /// <summary>Kommt so lange kein Prozent dazu, bricht Bastion ab. Sonst hinge die Wartung für immer.</summary>
    internal static readonly TimeSpan Stall = TimeSpan.FromMinutes(20);

    private IDataProtector Protector => protection.CreateProtector("Bastion.BackupStores.v1");

    public string? Protect(StoreSecret secret) => secret.Empty ? null : Protector.Protect(JsonSerializer.Serialize(secret, JsonSerializerOptions.Web));

    public static StoreSettings SettingsOf(BackupStoreEntity s)
    {
        try { return JsonSerializer.Deserialize<StoreSettings>(s.SettingsJson, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public StoreSecret SecretOf(BackupStoreEntity s)
    {
        if (s.Secret is null) return StoreSecret.None;
        try { return JsonSerializer.Deserialize<StoreSecret>(Protector.Unprotect(s.Secret), JsonSerializerOptions.Web) ?? StoreSecret.None; }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { throw new StoreException("Die Zugangsdaten sind nicht mehr lesbar.", "Trag sie am Speicherort neu ein.", ex); }
    }

    public PackageStorage Open(BackupStoreEntity s) => PackageStorage.Create(s.Kind, SettingsOf(s), SecretOf(s), null);

    internal static string Clip(string s) => s.Length <= 1000 ? s : s[..1000];

    /// <summary>Führt etwas am Speicherort aus und bricht ab, wenn sich zu lange nichts tut.</summary>
    /// <param name="work">Der zweite Wert meldet, dass es weitergeht.</param>
    internal static async Task GuardAsync(Func<CancellationToken, Action, Task> work, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Stall);
        try { await work(limit.Token, () => limit.CancelAfter(Stall)); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new StoreException("Der Speicherort hat zu lange nicht geantwortet.", "Prüfe die Verbindung dorthin.", ex); }
    }

    /// <summary>In einfachen Worten, was schiefging. Unerwartetes steht zusätzlich ganz im Log.</summary>
    private string Explain(Exception ex, string store)
    {
        if (ex is not StoreException known)
        {
            logger.LogError(ex, "Sicherung, Speicherort „{Store}“: unerwarteter Fehler", store);
            return "Der Speicherort lässt sich nicht benutzen. Einzelheiten stehen unter Einstellungen, Wartung, Protokolle.";
        }
        logger.LogWarning("Sicherung, Speicherort „{Store}“: {Message} ({Cause})", store, known.Message, known.InnerException?.Message ?? "keine weiteren Angaben");
        return Clip(known.Missing ? "Die Sicherung ist am Speicherort nicht da." : known.Full);
    }

    // ---------- Ablegen ----------

    /// <summary>Legt eine fertige Sicherung an den Speicherorten ab und liest sie dort einmal ganz zurück.</summary>
    /// <param name="only">Nur diese Speicherorte, null = alle.</param>
    /// <returns>Wo es klappte und wo nicht.</returns>
    public async Task<(IReadOnlyList<string> Good, IReadOnlyList<StoreFailure> Failed)> PutAsync(string path, BackupHeader header, IReadOnlyCollection<Guid>? only, Action<JobProgress>? progress, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var stores = await db.BackupStores.Where(s => only == null || only.Contains(s.Id)).OrderBy(s => s.CreatedUtc).ToListAsync(ct);
        List<string> good = []; List<StoreFailure> failed = [];
        if (stores.Count == 0) return (good, failed);
        var name = Path.GetFileName(path);
        string hash;
        await using (var file = File.OpenRead(path)) hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        foreach (var store in stores)
        {
            await SweepAsync(db, store, ct);
            var row = await db.BackupCopies.FirstOrDefaultAsync(c => c.StoreId == store.Id && c.Name == name, ct);
            if (row is null) db.BackupCopies.Add(row = new() { StoreId = store.Id, Name = name });
            (row.Size, row.Reason, row.Version, row.CreatedUtc, row.State, row.Error, row.AtUtc) = (new FileInfo(path).Length, header.Reason, header.Version, header.CreatedUtc, BackupCopyEntity.Running, null, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            string? error = null;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await GuardAsync((limit, alive) => CopyAsync(store, path, row.Size, hash, progress, alive, limit), ct);
                logger.LogInformation("Sicherung {Name} liegt geprüft auf „{Store}“ ({Kind}), {Size} in {Seconds} s", name, store.Name, StoreKinds.Label(store.Kind), StorageReport.Text(row.Size), (int)watch.Elapsed.TotalSeconds);
                good.Add(store.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                error = Explain(ex, store.Name);
                failed.Add(new(store.Name, error));
                await TryRemoveAsync(store, name);
            }
            (row.State, row.Error, row.AtUtc) = (error is null ? BackupCopyEntity.Good : BackupCopyEntity.Failed, error, time.GetUtcNow());
            (store.TestedUtc, store.Error) = (row.AtUtc, error);
            await db.SaveChangesAsync(ct);
        }
        return (good, failed);
    }

    private async Task CopyAsync(BackupStoreEntity store, string path, long size, string hash, Action<JobProgress>? progress, Action alive, CancellationToken ct)
    {
        var name = Path.GetFileName(path);
        void Tell(string text, int percent) { alive(); progress?.Invoke(new(text, percent)); }
        using var storage = Open(store);
        store.FreeBytes = await storage.FreeAsync(ct);
        if (store.FreeBytes < size) throw new StoreException("Am Speicherort ist kein Platz mehr frei.", $"Frei sind dort {StorageReport.Text(store.FreeBytes.Value)}, die Sicherung braucht {StorageReport.Text(size)}.");
        await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var counted = new ProgressStream(file, size, p => Tell($"Die Sicherung wird auf „{store.Name}“ abgelegt", p)))
            await storage.PutAsync(name, counted, size, ct);
        // Erst was wieder ganz zurückkommt, zählt als Sicherung.
        await using (var back = new HashStream())
        {
            await using var counted = new ProgressStream(back, size, p => Tell($"Die Sicherung wird auf „{store.Name}“ geprüft", p));
            await storage.GetAsync(name, counted, ct);
            if (back.Length != size || back.Hash() != hash) throw new StoreException("Die Sicherung kam vom Speicherort verändert zurück.", "Prüfe den Speicherort, dort stimmt etwas nicht.");
        }
        store.FreeBytes = await storage.FreeAsync(ct) ?? store.FreeBytes;
    }

    /// <summary>Ein halber Versuch soll am Speicherort keinen Platz belegen. Klappt das nicht, bleibt es dabei.</summary>
    private async Task TryRemoveAsync(BackupStoreEntity store, string name)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            using var storage = Open(store);
            await storage.DeleteAsync(name, limit.Token);
        }
        catch (Exception ex) { logger.LogDebug("Sicherung {Name} auf „{Store}“ nicht weggeräumt: {Message}", name, store.Name, ex.Message); }
    }

    /// <summary>Was beim letzten Mal mittendrin abbrach, zum Beispiel weil der Server ausging.</summary>
    private async Task SweepAsync(BastionDbContext db, BackupStoreEntity store, CancellationToken ct)
    {
        foreach (var half in await db.BackupCopies.Where(c => c.StoreId == store.Id && c.State == BackupCopyEntity.Running).ToListAsync(ct))
        {
            await TryRemoveAsync(store, half.Name);
            (half.State, half.Error) = (BackupCopyEntity.Failed, "Bastion wurde beendet, bevor die Sicherung ganz dort lag.");
        }
    }

    // ---------- Löschen ----------

    /// <summary>Löscht eine Sicherung an allen Speicherorten, an denen Bastion sie abgelegt hat.</summary>
    /// <returns>Wo es nicht ging, dort bleibt sie auch in der Liste.</returns>
    public async Task<(int Gone, IReadOnlyList<StoreFailure> Failed)> DeleteAsync(string name, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var rows = await db.BackupCopies.Where(c => c.Name == name).Join(db.BackupStores, c => c.StoreId, s => s.Id, (c, s) => new { Copy = c, Store = s }).ToListAsync(ct);
        List<StoreFailure> failed = [];
        foreach (var r in rows.Where(r => r.Copy.State != BackupCopyEntity.Running))
            if (r.Copy.State == BackupCopyEntity.Failed) db.Remove(r.Copy);
            else if (await RemoveAsync(db, r.Store, r.Copy, ct) is { } failure) failed.Add(failure);
        await db.SaveChangesAsync(ct);
        return (rows.Count - failed.Count, failed);
    }

    private async Task<StoreFailure?> RemoveAsync(BastionDbContext db, BackupStoreEntity store, BackupCopyEntity copy, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            using var storage = Open(store);
            await storage.DeleteAsync(copy.Name, limit.Token);
            db.Remove(copy);
            logger.LogInformation("Sicherung {Name} auf „{Store}“ gelöscht", copy.Name, store.Name);
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(store.Name, "Der Speicherort hat zu lange nicht geantwortet. Prüfe die Verbindung dorthin."); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return new(store.Name, Explain(ex, store.Name)); }
    }

    /// <summary>Welche automatischen Sicherungen über die letzten <paramref name="keep"/> hinausgehen.</summary>
    internal static IReadOnlyList<T> Surplus<T>(IEnumerable<T> all, Func<T, string> reason, Func<T, DateTimeOffset> created, int keep)
        => [.. all.Where(b => reason(b) == BackupReasons.Automatic).OrderByDescending(created).Skip(Math.Max(1, keep))];

    /// <summary>Räumt alte automatische Sicherungen weg, aber nur dort, wo die neue geprüft liegt.</summary>
    /// <param name="fresh">Name der neuen Sicherung.</param>
    public async Task<int> CleanAsync(string fresh, int keep, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var gone = 0;
        foreach (var store in await db.BackupStores.AsNoTracking().ToListAsync(ct))
        {
            var here = await db.BackupCopies.Where(c => c.StoreId == store.Id && c.State == BackupCopyEntity.Good).ToListAsync(ct);
            if (!here.Exists(c => c.Name == fresh)) continue;
            foreach (var old in Surplus(here, c => c.Reason, c => c.CreatedUtc, keep)) if (await RemoveAsync(db, store, old, ct) is null) gone++;
        }
        await db.SaveChangesAsync(ct);
        return gone;
    }

    /// <summary>Vergisst gescheiterte Versuche, deren Sicherung es auch auf dem Server nicht mehr gibt.</summary>
    public async Task ForgetAsync(IReadOnlyCollection<string> local, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().BackupCopies.Where(c => c.State == BackupCopyEntity.Failed && !local.Contains(c.Name)).ExecuteDeleteAsync(ct);
    }

    // ---------- Holen ----------

    /// <summary>Lädt eine Sicherung vom Speicherort in eine neue Datei.</summary>
    public async Task GetAsync(PackageStorage storage, string name, string path, long free, Action<JobProgress> progress)
    {
        try
        {
            await GuardAsync(async (ct, alive) =>
            {
                var size = await storage.SizeAsync(name, ct) ?? throw new StoreException("Die Sicherung ist am Speicherort nicht da.");
                if (free < size) throw new StoreException($"Auf dem Server sind nur {StorageReport.Text(free)} frei.", "Mach dort Platz und versuch es noch einmal.");
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using var file = new FileStream(path, options);
                await using var counted = new ProgressStream(file, size, p => { alive(); progress(new("Die Sicherung wird geladen", p)); });
                await storage.GetAsync(name, counted, ct);
            }, default);
            logger.LogInformation("Sicherung {Name} vom Speicherort geladen, {Size}", name, StorageReport.Text(new FileInfo(path).Length));
        }
        catch (StoreException ex)
        {
            logger.LogWarning("Sicherung {Name} nicht geladen: {Message} ({Cause})", name, ex.Message, ex.InnerException?.Message ?? "keine weiteren Angaben");
            throw new BackupException(ex.Missing ? "Die Sicherung ist am Speicherort nicht da." : ex.Full);
        }
    }
}
