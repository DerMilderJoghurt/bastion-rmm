using Bastion.Server.Data;
using Bastion.Server.Tls;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bastion.Server.Upkeep;

/// <summary>
/// Spielt eine Sicherung ein, bevor Bastion startet (ab 0.75.0). Dann arbeitet nichts mit der Datenbank, und kein Dienst schreibt mit altem Stand hinein.
/// Datenbank und Dateien passen auch nach einem Absturz zusammen: Ob die Datenbank schon umgestellt ist, steht in ihr selbst, danach geht es nur noch vorwärts.
/// </summary>
public static class StartupRestore
{
    private const string Marker = "restore.id";

    public static async Task RunAsync(TlsOptions tls, string connectionString, TimeProvider time, ILogger logger)
    {
        var folders = new UpkeepFolders(tls);
        // Hochgeladene Dateien ohne Auftrag und halb fertige Sicherungen vom letzten Mal.
        Clean(folders, logger);
        if (!File.Exists(folders.Order)) return;
        if (UpkeepFolders.Load<RestoreOrder>(folders.Order) is not { } order)
        {
            logger.LogError("Der Auftrag zum Einspielen einer Sicherung ist nicht lesbar und wird verworfen");
            File.Delete(folders.Order);
            return;
        }

        await using var page = await RestorePage.StartAsync(tls, logger);
        var options = BackupContent.OptionsFor(connectionString);
        var state = await StateAsync(options, logger);
        BackupHeader? header = null;
        try
        {
            if (state.Restored != order.Id.ToString())
            {
                if (order.Rollback && !state.Newer)
                {
                    logger.LogInformation("Die neue Version hat an der Datenbank nichts geändert, sie bleibt wie sie ist");
                    File.Delete(folders.Order);
                    return;
                }
                foreach (var folder in new[] { folders.NewFiles, folders.OldFiles }) if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                File.Delete(folders.Swapped);
                Directory.CreateDirectory(folders.NewFiles);
                await using var file = new FileStream(order.File, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
                header = BackupFile.ReadHeader(file);
                file.Position = 0;
                logger.LogWarning("Sicherung vom {Created:u} (Bastion {Version}) wird eingespielt", header.CreatedUtc, header.Version);
                var shown = -1;
                await using var db = new BastionDbContext(options);
                await BackupContent.RestoreAsync(db, file, order.Key, folders.NewFiles, c => CommitAsync(c, order.Id), p =>
                {
                    page?.Percent = p.Percent;
                    if (p.Percent is { } now && now / 10 != shown) { shown = now / 10; logger.LogInformation("{Text}: {Percent} %", p.Text, now); }
                }, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Die Sicherung ließ sich nicht einspielen, Bastion startet mit dem bisherigen Stand");
            Finish(folders, order, new(order.Id, false, ex is BackupException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}", header?.Version ?? "", header?.CreatedUtc, time.GetUtcNow(), order.UserName, order.Rollback));
            return;
        }

        // Die Datenbank ist umgestellt. Schlägt jetzt etwas fehl, darf Bastion nicht mit gemischtem Stand starten: Der nächste Start macht hier weiter.
        Swap(folders);
        if (header is null) try { await using var file = File.OpenRead(order.File); header = BackupFile.ReadHeader(file); } catch (Exception ex) when (ex is IOException or BackupException) { }
        Finish(folders, order, new(order.Id, true, "", header?.Version ?? "", header?.CreatedUtc, time.GetUtcNow(), order.UserName, order.Rollback));
        logger.LogWarning("Die Sicherung ist eingespielt");
    }

    private static void Clean(UpkeepFolders folders, ILogger logger)
    {
        try
        {
            var keep = UpkeepFolders.Load<RestoreOrder>(folders.Order)?.File;
            if (Directory.Exists(folders.Restore)) foreach (var file in Directory.EnumerateFiles(folders.Restore, "*" + BackupFile.Extension)) if (file != keep) File.Delete(file);
            if (Directory.Exists(folders.Backups)) foreach (var file in Directory.EnumerateFiles(folders.Backups, "*.tmp")) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Alte Dateien der Wartung ließen sich nicht löschen: {Message}", ex.Message); }
    }

    /// <summary>Wartet, bis PostgreSQL erreichbar ist, und schaut, was in der Datenbank steckt.</summary>
    private static async Task<(string? Restored, bool Newer)> StateAsync(DbContextOptions<BastionDbContext> options, ILogger logger)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var db = new BastionDbContext(options);
                var applied = await db.Database.GetAppliedMigrationsAsync();
                if (!applied.Any()) return (null, false);
                var known = db.Database.GetMigrations().ToHashSet();
                var restored = await db.Database.SqlQuery<string>($"select value as \"Value\" from settings where key = {Marker}").FirstOrDefaultAsync();
                return (restored, applied.Any(a => !known.Contains(a)));
            }
            catch (Exception ex) when (attempt < 30 && ex is NpgsqlException { SqlState: null or "57P03" } or TimeoutException)
            {
                logger.LogWarning("Datenbank nicht erreichbar (Versuch {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }

    /// <summary>Letzter Schritt derselben Transaktion: was aus der Sicherung nicht weiterleben darf.</summary>
    private static async Task CommitAsync(NpgsqlConnection connection, Guid id)
    {
        async Task RunAsync(string sql, params object[] values)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            foreach (var v in values) command.Parameters.Add(new NpgsqlParameter { Value = v });
            await command.ExecuteNonQueryAsync();
        }
        async Task<bool> HasAsync(string table, string column)
        {
            await using var command = new NpgsqlCommand("select exists (select 1 from information_schema.columns where table_schema = current_schema() and table_name = $1 and column_name = $2)", connection) { Parameters = { new() { Value = table }, new() { Value = column } } };
            return (bool)(await command.ExecuteScalarAsync())!;
        }
        await RunAsync("delete from settings where key = $1", Marker);
        await RunAsync("insert into settings (key, value) values ($1, $2)", Marker, id.ToString());
        // Alle melden sich neu an.
        await RunAsync("update users set security_stamp = upper(replace(gen_random_uuid()::text, '-', ''))");
        // Vorgemerkte Aufträge sind womöglich längst erledigt oder zurückgenommen worden. Ein Neustart oder eine Deinstallation soll nicht noch einmal laufen.
        if (await HasAsync("queued_actions", "args_protected"))
            await RunAsync("update queued_actions set state = 'cancelled', args_protected = null, finished_utc = now(), message = 'Beim Einspielen einer Sicherung zurückgenommen.' where state in ('waiting', 'running')");
    }

    /// <summary>Tauscht die Dateien aus. Lässt sich an jeder Stelle unterbrechen und wiederholen.</summary>
    internal static void Swap(UpkeepFolders folders)
    {
        if (!File.Exists(folders.Swapped))
        {
            // Fehlen die neuen Dateien, war der Tausch schon fertig.
            if (!Directory.Exists(folders.NewFiles)) return;
            foreach (var name in Own(folders.Data)) Move(Path.Combine(folders.Data, name), Path.Combine(folders.OldFiles, name));
            File.WriteAllText(folders.Swapped, "");
        }
        if (Directory.Exists(folders.NewFiles))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folders.NewFiles).ToList()) Move(entry, Path.Combine(folders.Data, Path.GetFileName(entry)));
            Directory.Delete(folders.NewFiles, recursive: true);
        }
        // Die Sicherung liest erst die Datenbank und dann die Dateien. Das gemerkte Ende des Activity Feeds kann deshalb neuer sein als sein Inhalt.
        if (Directory.Exists(Path.Combine(folders.Data, "keys"))) File.Delete(Path.Combine(folders.Data, "keys", Users.AuditChain.EndFileName));
        if (Directory.Exists(folders.OldFiles)) Directory.Delete(folders.OldFiles, recursive: true);
        File.Delete(folders.Swapped);
    }

    private static List<string> Own(string folder) => [.. Directory.EnumerateFileSystemEntries(folder).Select(e => Path.GetFileName(e)).Where(n => !BackupContent.Skips(n))];

    /// <summary>Umbenennen geht nur innerhalb eines Laufwerks. Liegt ein Ordner auf einem eigenen Volume, wandert sein Inhalt einzeln.</summary>
    private static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (File.Exists(from)) { File.Move(from, to, overwrite: true); return; }
        if (!Directory.Exists(to)) try { Directory.Move(from, to); return; } catch (IOException) { }
        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from).ToList()) Move(entry, Path.Combine(to, Path.GetFileName(entry)));
        try { Directory.Delete(from); } catch (IOException) { }
    }

    private static void Finish(UpkeepFolders folders, RestoreOrder order, RestoreResult result)
    {
        UpkeepFolders.Save(folders.Result, result);
        File.Delete(folders.Order);
        // Sicherungen aus der Liste bleiben, nur die eigens hochgeladene Datei wird nicht mehr gebraucht.
        if (Path.GetDirectoryName(order.File) == folders.Restore) File.Delete(order.File);
        if (Directory.Exists(folders.NewFiles)) Directory.Delete(folders.NewFiles, recursive: true);
    }
}
