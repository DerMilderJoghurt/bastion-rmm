using System.Buffers;
using System.Security.Cryptography;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>Anlass einer Sicherung. Steht lesbar im Kopf der Datei.</summary>
public static class BackupReasons
{
    public const string Manual = "manual", BeforeRestore = "before-restore", BeforeUpdate = "before-update";
    public static string Label(string reason) => reason switch { BeforeRestore => "Vor dem Einspielen", BeforeUpdate => "Vor dem Update", _ => "Von Hand" };
}

/// <param name="Problem">Warum sie sich nicht lesen lässt, sonst null.</param>
public sealed record StoredBackup(string Name, long Size, DateTimeOffset CreatedUtc, string Version, string Reason, string? Problem);

/// <summary>Was in einer geprüften Sicherung steckt.</summary>
/// <param name="Missing">Geräte, die erst nach der Sicherung dazukamen.</param>
public sealed record BackupSummary(Guid Check, string Name, long Size, DateTimeOffset CreatedUtc, string Version, int Devices, int Customers, int Users, int Files, long FileBytes, IReadOnlyList<string> Missing, int MissingCount);

/// <summary>Was die Wartung gerade tut oder zuletzt getan hat. Es läuft immer nur eins.</summary>
/// <param name="Kind">create, check oder restore.</param>
/// <param name="Restarts">Bastion beendet sich gleich und startet neu.</param>
public sealed record UpkeepJob(Guid Id, string Kind, string Text, int? Percent, bool Done, string? Error, string? File = null, BackupSummary? Summary = null, bool Restarts = false);

/// <summary>Sicherungen von Bastion selbst: erstellen, auflisten, prüfen und das Einspielen vorbereiten (ab 0.75.0).</summary>
public sealed class BackupService(UpkeepFolders folders, IServiceScopeFactory scopes, IConfiguration configuration, UpdateService updates, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<BackupService> logger)
{
    public sealed record Actor(Guid? UserId, string Name, string Ip);
    /// <summary>Eine geprüfte Sicherung mit ihrem Schlüssel und dem für eine neue mit demselben Kennwort. Das Kennwort selbst merkt sich Bastion nicht.</summary>
    private sealed record Checked(Guid Id, string Path, byte[] Key, BackupManifest Manifest, BackupHeader NextHeader, byte[] NextKey, DateTimeOffset Until);

    public static readonly TimeSpan CheckedFor = TimeSpan.FromMinutes(30);
    private readonly Lock _lock = new();
    private UpkeepJob? _job;
    private Checked? _checked;

    public UpkeepJob? Job => _job;
    public bool Busy => _job is { Done: false };
    /// <summary>Der Server beendet sich gleich. Ab dann beginnt nichts Neues mehr.</summary>
    public bool Restarting { get; private set; }

    public IReadOnlyList<StoredBackup> List()
    {
        if (!Directory.Exists(folders.Backups)) return [];
        return [.. new DirectoryInfo(folders.Backups).EnumerateFiles("*" + BackupFile.Extension).Select(f =>
        {
            try { using var file = f.OpenRead(); var h = BackupFile.ReadHeader(file); return new StoredBackup(f.Name, f.Length, h.CreatedUtc, h.Version, h.Reason, null); }
            catch (Exception ex) when (ex is BackupException or IOException or UnauthorizedAccessException) { return new StoredBackup(f.Name, f.Length, f.LastWriteTimeUtc, "", BackupReasons.Manual, ex is BackupException ? ex.Message : "Die Datei ist nicht lesbar."); }
        }).OrderByDescending(b => b.CreatedUtc)];
    }

    /// <summary>Weg zu einer Sicherung aus der Liste, sonst null. Der Name kommt aus dem Browser.</summary>
    public string? PathOf(string? name) => name is { Length: > 0 and < 200 } && Path.GetFileName(name) == name && name.EndsWith(BackupFile.Extension, StringComparison.Ordinal) && !name.Contains('\0') && File.Exists(Path.Combine(folders.Backups, name)) ? Path.Combine(folders.Backups, name) : null;

    /// <summary>Weg zu einer hochgeladenen Datei, sonst null.</summary>
    private string? UploadOf(Guid id) => Path.Combine(folders.Restore, id.ToString("N") + BackupFile.Extension) is var path && File.Exists(path) ? path : null;

    public bool Delete(string name)
    {
        if (PathOf(name) is not { } path) return false;
        lock (_lock) { if (Busy && _job?.File == name || Restarting) return false; if (_checked?.Path == path) _checked = null; }
        File.Delete(path);
        return true;
    }

    /// <returns>null, wenn schon etwas läuft.</returns>
    private UpkeepJob? Begin(string kind, string text, Func<Action<JobProgress>, Task<UpkeepJob>> work, Func<string?, Task>? after = null)
    {
        UpkeepJob job;
        lock (_lock)
        {
            if (Busy || Restarting) return null;
            _job = job = new(Guid.NewGuid(), kind, text, null, false, null);
        }
        _ = Task.Run(async () =>
        {
            string? error = null;
            try { _job = (await work(p => { if (_job != job with { Text = p.Text, Percent = p.Percent }) _job = job with { Text = p.Text, Percent = p.Percent }; })) with { Id = job.Id, Kind = kind, Done = true, Percent = 100 }; }
            catch (Exception ex)
            {
                error = ex switch { BackupException => ex.Message, IOException when Free() is < 1024 * 1024 => "Auf dem Server ist kein Platz mehr frei.", _ => $"{ex.GetType().Name}: {ex.Message}" };
                if (ex is not BackupException) logger.LogError(ex, "Wartung: {Kind} fehlgeschlagen", kind);
                _job = job with { Done = true, Error = error };
            }
            if (after is not null) try { await after(error); } catch (Exception ex) { logger.LogError(ex, "Wartung: Eintrag im Activity Feed fehlgeschlagen"); }
        });
        return job;
    }

    public long? Free()
    {
        try { return Directory.Exists(folders.Data) ? new DriveInfo(folders.Data).AvailableFreeSpace : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public UpkeepJob? Create(string password, string reason, Actor actor)
        => Begin("create", "Datenbank", async progress =>
        {
            var header = BackupFile.NewHeader(AppInfo.Version, time.GetUtcNow(), reason);
            var (name, _) = await WriteAsync(header, BackupFile.KeyOf(password, header), progress);
            return new(default, "", "", null, true, null, File: name);
        }, error => AuditAsync(actor, "system.backup", error is null ? _job?.File ?? "" : "", BackupReasons.Label(reason), error));

    private async Task AuditAsync(Actor actor, string action, string target, string details, string? error)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(actor.UserId, actor.Name, action, target, details, error: error, ip: actor.Ip);
    }

    /// <summary>Schreibt eine Sicherung und liest sie zur Kontrolle ganz zurück, bevor sie in der Liste erscheint.</summary>
    internal async Task<(string Name, BackupManifest Manifest)> WriteAsync(BackupHeader header, byte[] key, Action<JobProgress>? progress)
    {
        Directory.CreateDirectory(folders.Backups);
        var name = $"bastion-{TimeZoneInfo.ConvertTime(header.CreatedUtc, TimeZoneInfo.Local):yyyy-MM-dd-HHmmss}-v{header.Version}{BackupFile.Extension}";
        var path = Path.Combine(folders.Backups, name);
        var part = path + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.ReadWrite, BufferSize = 1 << 16 };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            BackupManifest manifest;
            await using (var file = new FileStream(part, options))
            {
                await using (var content = BackupFile.Write(file, header, key))
                    manifest = await BackupContent.WriteAsync(DatabaseConnection.Build(configuration), folders.Data, content, header.Version, header.CreatedUtc, progress, CancellationToken.None);
                file.Flush(flushToDisk: true);
                file.Position = 0;
                BackupContent.Verify(file, key, Known(), progress, CancellationToken.None);
            }
            File.Move(part, path);
            return (name, manifest);
        }
        finally { File.Delete(part); }
    }

    private IReadOnlyCollection<string> Known()
    {
        using var scope = scopes.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<BastionDbContext>().Database.GetMigrations()];
    }

    /// <summary>Nimmt eine Datei an, ohne sie im Speicher zu halten. Alles, was keine Sicherung ist, fällt nach den ersten Bytes auf.</summary>
    /// <exception cref="BackupException">Mit einem Text für die Oberfläche.</exception>
    public async Task<(Guid Id, BackupHeader Header)> UploadAsync(Stream body, long? length, CancellationToken ct)
    {
        if (Busy || Restarting) throw new BackupException("Bastion ist gerade mit einer anderen Sicherung beschäftigt.");
        if (length is { } need && Free() is { } free && free < need) throw new BackupException($"Auf dem Server sind nur {StorageReport.Text(free)} frei.");
        Directory.CreateDirectory(folders.Restore);
        // Eine frühere Datei, die niemand eingespielt hat.
        lock (_lock) { _checked = null; }
        foreach (var old in Directory.EnumerateFiles(folders.Restore, "*" + BackupFile.Extension)) File.Delete(old);
        var id = Guid.NewGuid();
        var path = Path.Combine(folders.Restore, id.ToString("N") + BackupFile.Extension);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                var start = await body.ReadAtLeastAsync(buffer, 20 * 1024, throwOnEndOfStream: false, ct);
                var header = BackupFile.ReadHeader(new MemoryStream(buffer, 0, start));
                await file.WriteAsync(buffer.AsMemory(0, start), ct);
                await body.CopyToAsync(file, 128 * 1024, ct);
                return (id, header);
            }
        }
        catch { File.Delete(path); throw; }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>Entschlüsselt und prüft die ganze Datei, ohne etwas zu ändern.</summary>
    /// <returns>null, wenn schon etwas läuft oder es die Datei nicht gibt.</returns>
    public UpkeepJob? Check(string? name, Guid? upload, string password)
    {
        var path = upload is { } id ? UploadOf(id) : PathOf(name);
        if (path is null) return null;
        return Begin("check", "Sicherung wird geprüft", async progress =>
        {
            _checked = null;
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            var header = BackupFile.ReadHeader(file);
            var key = BackupFile.KeyOf(password, header);
            file.Position = 0;
            var manifest = BackupContent.Verify(file, key, Known(), progress, CancellationToken.None);
            // Die Dateien liegen vor dem Austausch doppelt auf dem Server.
            if (Free() is { } free && free < manifest.FileBytes) throw new BackupException($"Zum Einspielen braucht Bastion {StorageReport.Text(manifest.FileBytes)} freien Platz, es sind nur {StorageReport.Text(free)}.");
            await using var scope = scopes.CreateAsyncScope();
            var later = await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.AsNoTracking().Where(a => a.CreatedUtc > header.CreatedUtc).OrderBy(a => a.Hostname).Select(a => a.Hostname).ToListAsync();
            var next = BackupFile.NewHeader(AppInfo.Version, time.GetUtcNow(), BackupReasons.BeforeRestore);
            var found = new Checked(Guid.NewGuid(), path, key, manifest, next, BackupFile.KeyOf(password, next), time.GetUtcNow() + CheckedFor);
            _checked = found;
            return new(default, "", "", null, true, null, Summary: new(found.Id, name ?? "", file.Length, header.CreatedUtc, header.Version, manifest.Devices, manifest.Customers, manifest.Users, manifest.Files, manifest.FileBytes, [.. later.Take(20)], later.Count));
        });
    }

    /// <summary>Legt den Auftrag bereit und startet Bastion neu. Eingespielt wird erst dabei, siehe <see cref="StartupRestore"/>.</summary>
    /// <param name="safety">Vorher den jetzigen Stand sichern, mit demselben Kennwort.</param>
    public UpkeepJob? Restore(Guid check, bool safety, Actor actor)
    {
        if (_checked is not { } c || c.Id != check || c.Until < time.GetUtcNow()) return null;
        return Begin("restore", "Der jetzige Stand wird gesichert", async progress =>
        {
            string? name = null;
            if (safety) (name, _) = await WriteAsync(c.NextHeader with { CreatedUtc = time.GetUtcNow() }, c.NextKey, progress);
            // Steht in der Sicherung von eben und im Log, in der eingespielten Datenbank gibt es dafür danach einen eigenen Eintrag.
            var order = new RestoreOrder(Guid.NewGuid(), c.Path, c.Key, actor.Name);
            Directory.CreateDirectory(folders.Restore);
            File.Delete(folders.Result);
            UpkeepFolders.Save(folders.Order, order);
            logger.LogWarning("{User} spielt die Sicherung vom {Created:u} ein, Bastion startet dafür neu", actor.Name, c.Manifest.CreatedUtc);
            Stop();
            return new(order.Id, "", "", null, true, null, File: order.Id.ToString("N"), Restarts: true);
        });
    }

    /// <summary>Sichert zuerst, dann wird das Image getauscht. Startet die neue Version nicht, kommt die alte samt dieser Sicherung zurück.</summary>
    public UpkeepJob? Update(string version, string password, Actor actor)
        => Begin("update", "Der jetzige Stand wird gesichert", async progress =>
        {
            var header = BackupFile.NewHeader(AppInfo.Version, time.GetUtcNow(), BackupReasons.BeforeUpdate);
            var key = BackupFile.KeyOf(password, header);
            var (name, _) = await WriteAsync(header, key, progress);
            await AuditAsync(actor, "system.update", $"{AppInfo.Version} → {version}", "", null);
            await updates.RunAsync(version, new(Guid.NewGuid(), Path.Combine(folders.Backups, name), key, actor.Name, Rollback: true), progress);
            return new(default, "", "", null, true, null, File: name);
        });

    /// <returns>false, wenn gerade etwas läuft, das nicht abbrechen darf.</returns>
    public bool Restart()
    {
        lock (_lock)
        {
            if (Busy || Restarting) return false;
            Stop();
            return true;
        }
    }

    /// <summary>Erst antworten, dann beenden. Mit Docker-Socket startet Docker den Container neu, sonst sorgt „restart: unless-stopped“ dafür.</summary>
    public void Stop()
    {
        Restarting = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (!await updates.RestartAsync()) lifetime.StopApplication();
        });
    }

    /// <summary>Ergebnis des letzten Einspielens, nur mit seiner Kennung.</summary>
    public RestoreResult? ResultOf(string? id) => Guid.TryParse(id, out var wanted) && UpkeepFolders.Load<RestoreResult>(folders.Result) is { } r && CryptographicOperations.FixedTimeEquals(r.Id.ToByteArray(), wanted.ToByteArray()) ? r : null;

    /// <summary>Trägt nach dem Start im Activity Feed der neuen Datenbank nach, was beim Einspielen geschah.</summary>
    public async Task LogResultAsync()
    {
        if (UpkeepFolders.Load<RestoreResult>(folders.Result) is not { Logged: false } r) return;
        var what = r.BackupUtc is { } at ? $"Sicherung vom {TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local):dd.MM.yyyy, HH:mm} (Bastion {r.Version})" : "";
        await AuditAsync(new(null, r.UserName.Length > 0 ? r.UserName : AuditLog.SystemActor, ""), r.Rollback ? "system.rollback" : "system.restore", what, "", r.Ok ? null : r.Message);
        UpkeepFolders.Save(folders.Result, r with { Logged = true });
    }
}
