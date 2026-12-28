using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Bastion.Server.Upkeep;

public sealed record BackupTable(string Name, IReadOnlyList<string> Columns);

/// <summary>Inhaltsverzeichnis, der erste Eintrag jeder Sicherung.</summary>
/// <param name="Migrations">Stand der Datenbank. Beim Einspielen entsteht zuerst genau dieser, erst der nächste Start bringt ihn auf den neuesten.</param>
public sealed record BackupManifest(string Version, DateTimeOffset CreatedUtc, IReadOnlyList<string> Migrations, IReadOnlyList<BackupTable> Tables, int Files, long FileBytes, int Devices, int Customers, int Users);

/// <param name="Percent">null = lässt sich nicht sagen.</param>
public sealed record JobProgress(string Text, int? Percent);

/// <summary>
/// Was eine Sicherung enthält und wie es zurückkommt (ab 0.75.0): alle Tabellen der Datenbank und alle Dateien im Datenordner. Neue Tabellen und Ordner sind damit
/// von selbst dabei. Eingespielt wird in einer einzigen Transaktion: Geht etwas schief, bleibt alles, wie es war.
/// </summary>
public static class BackupContent
{
    private const string Manifest = "manifest.json", TablePrefix = "table/", FilePrefix = "file/", Rows = "rows.json", History = "__EFMigrationsHistory";

    /// <summary>Eigene Ordner der Wartung und die Dateien eigener Pakete. Sie gehören nicht in die Sicherung und bleiben beim Einspielen stehen. Installationsprogramme würden jede Sicherung um viele GB vergrößern.</summary>
    public const string BackupFolder = "backups", RestoreFolder = "restore", UpdaterFolder = "updater", LogFolder = "logs", PackageFolder = OwnPackages.OwnFiles.FolderName;
    internal static bool IsOwn(string name) => name is BackupFolder or RestoreFolder or UpdaterFolder or LogFolder or PackageFolder;
    /// <summary>Den Ordner legt das Dateisystem selbst an, lesen darf ihn nur root.</summary>
    internal static bool Skips(string name) => IsOwn(name) || name == "lost+found";

    /// <summary>Für <see cref="RestoreAsync"/>: Migrationen laufen dort absichtlich in der Transaktion, die auch den Rest umfasst.</summary>
    public static DbContextOptions<BastionDbContext> OptionsFor(string connectionString) => new DbContextOptionsBuilder<BastionDbContext>().UseNpgsql(connectionString, o => o.CommandTimeout(0)).UseSnakeCaseNamingConvention()
        .ConfigureWarnings(w => w.Ignore(RelationalEventId.MigrationsUserTransactionWarning, RelationalEventId.PendingModelChangesWarning)).Options;

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static async Task<List<T>> QueryAsync<T>(NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> read, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        await using var reader = await command.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await reader.ReadAsync(ct)) list.Add(read(reader));
        return list;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(ct);
    }

    private static Task<List<(string Name, long Size)>> TablesAsync(NpgsqlConnection connection, CancellationToken ct)
        => QueryAsync(connection, "select c.relname::text, pg_table_size(c.oid) from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.relkind in ('r', 'p') and n.nspname = current_schema() order by 1", r => (r.GetString(0), r.GetInt64(1)), ct);

    private static async Task<Dictionary<string, List<string>>> ColumnsAsync(NpgsqlConnection connection, CancellationToken ct)
        => (await QueryAsync(connection, "select c.relname::text, a.attname::text from pg_attribute a join pg_class c on c.oid = a.attrelid join pg_namespace n on n.oid = c.relnamespace where c.relkind in ('r', 'p') and n.nspname = current_schema() and a.attnum > 0 and not a.attisdropped and a.attgenerated = '' order by c.relname, a.attnum",
            r => (Table: r.GetString(0), Column: r.GetString(1)), ct)).GroupBy(x => x.Table).ToDictionary(g => g.Key, g => g.Select(x => x.Column).ToList());

    /// <summary>Alle Dateien im Datenordner mit ihrem Weg darin („/“ als Trenner). Verknüpfungen zählen nicht.</summary>
    internal static List<(string Name, FileInfo File)> FilesOf(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        return [.. new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }).Where(e => !Skips(e.Name))
            .SelectMany(e => e is DirectoryInfo d ? d.EnumerateFiles("*", options) : [(FileInfo)e]).Select(f => (Path.GetRelativePath(folder, f.FullName).Replace('\\', '/'), f)).OrderBy(f => f.Item1, StringComparer.Ordinal)];
    }

    public static async Task<BackupManifest> WriteAsync(string connectionString, string dataFolder, Stream content, string version, DateTimeOffset now, Action<JobProgress>? progress, CancellationToken ct)
    {
        var entries = new EntryWriter(content);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        // Alles aus demselben Augenblick, während Bastion weiterarbeitet.
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var (sizes, columns) = (await TablesAsync(connection, ct), await ColumnsAsync(connection, ct));
        var tables = sizes.Where(t => t.Name != History).Select(t => new BackupTable(t.Name, columns[t.Name])).ToList();
        var migrations = await QueryAsync(connection, $"select migration_id from {Quote(History)} order by 1", r => r.GetString(0), ct);
        var counts = (await QueryAsync(connection, "select (select count(*) from agents), (select count(*) from customers), (select count(*) from users)", r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)), ct))[0];
        var files = FilesOf(dataFolder);
        var manifest = new BackupManifest(version, now, migrations, tables, files.Count, files.Sum(f => f.File.Length), (int)counts.Item1, (int)counts.Item2, (int)counts.Item3);
        var (total, done) = (sizes.Sum(s => s.Size) + manifest.FileBytes, 0L);
        void Moved(string text, long n) { done += n; progress?.Invoke(new(text, total == 0 ? null : (int)Math.Min(99, done * 100 / total))); }

        await entries.AddAsync(Manifest, new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manifest, JsonSerializerOptions.Web)), null, ct);
        var rows = new Dictionary<string, long>();
        var before = 0L;
        foreach (var table in tables)
        {
            using var copy = (StreamReader)await connection.BeginTextExportAsync($"copy {Quote(table.Name)} ({string.Join(", ", table.Columns.Select(Quote))}) to stdout", ct);
            var lines = new LineCounter(copy.BaseStream);
            if (table.Columns.Count > 0) await entries.AddAsync(TablePrefix + table.Name, lines, n => Moved("Datenbank", n), ct);
            rows[table.Name] = lines.Lines;
            // Als Text ist eine Tabelle anders groß als auf der Platte. Danach stimmt der Balken wieder.
            before += sizes.First(s => s.Name == table.Name).Size;
            done = before;
        }
        await entries.AddAsync(Rows, new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(rows)), null, ct);
        foreach (var (name, file) in files)
        {
            FileStream stream;
            // Zwischen Auflisten und Lesen räumt Bastion vielleicht auf. Alles andere ist ein Fehler, sonst fehlte unbemerkt etwas.
            try { stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { continue; }
            await using (stream) await entries.AddAsync(FilePrefix + name, stream, n => Moved("Dateien", n), ct);
        }
        entries.Finish();
        return manifest;
    }

    /// <summary>Zählt die Zeilen einer Tabelle beim Durchreichen. In COPY-Text endet jede mit einem Zeilenumbruch, die im Inhalt sind maskiert.</summary>
    private sealed class LineCounter(Stream inner) : Stream
    {
        public long Lines { get; private set; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) { var n = inner.Read(buffer); Lines += buffer[..n].Count((byte)'\n'); return n; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { var n = await inner.ReadAsync(buffer, ct); Lines += buffer.Span[..n].Count((byte)'\n'); return n; }
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static BackupManifest First(EntryReader entries)
    {
        if (entries.Next() is not { Name: Manifest } first) throw new BackupException("Die Sicherung ist beschädigt.");
        try { return JsonSerializer.Deserialize<BackupManifest>(first.Content, JsonSerializerOptions.Web) ?? throw new BackupException("Die Sicherung ist beschädigt."); }
        catch (JsonException) { throw new BackupException("Die Sicherung ist beschädigt."); }
    }

    /// <summary>Liest eine Sicherung bis zum Ende und prüft dabei jedes Stück. Danach steht fest, dass sie sich einspielen lässt.</summary>
    /// <param name="known">Migrationen dieser Version.</param>
    public static BackupManifest Verify(Stream file, byte[] key, IReadOnlyCollection<string> known, Action<JobProgress>? progress, CancellationToken ct)
    {
        try
        {
            using var content = BackupFile.Read(file, key);
            var entries = new EntryReader(content);
            var manifest = First(entries);
            CheckVersion(manifest, known);
            while (entries.Next() is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name.StartsWith(FilePrefix, StringComparison.Ordinal)) Target("/", entry.Name[FilePrefix.Length..]);
                if (file.Length > 0) progress?.Invoke(new("Sicherung wird geprüft", (int)(file.Position * 100 / file.Length)));
            }
            return manifest;
        }
        catch (InvalidDataException) { throw new BackupException("Die Sicherung ist beschädigt."); }
    }

    internal static void CheckVersion(BackupManifest manifest, IReadOnlyCollection<string> known)
    {
        if (manifest.Migrations.Count == 0 || manifest.Migrations.Any(m => !known.Contains(m)))
            throw new BackupException($"Die Sicherung stammt aus Bastion {manifest.Version}, hier läuft {AppInfo.Version}. Installiere zuerst mindestens dieselbe Version.");
    }

    /// <summary>Wohin eine Datei aus der Sicherung gehört, nie außerhalb des Ordners und nie in einen Ordner der Wartung.</summary>
    internal static string Target(string folder, string name)
    {
        var parts = name.Split('/');
        if (name.Contains('\\') || name.Contains('\0') || parts.Any(p => p is "" or "." or "..") || IsOwn(parts[0])) throw new BackupException("Die Sicherung enthält einen ungültigen Dateinamen.");
        return Path.Combine([folder, .. parts]);
    }

    /// <summary>
    /// Ersetzt den Inhalt der Datenbank und legt die Dateien nach <paramref name="staging"/>. <paramref name="commit"/> läuft in derselben Transaktion ganz am Schluss.
    /// Zuerst entsteht die Datenbank in der Fassung der Sicherung, dann kommen die Daten hinein, dann erst die Beziehungen. Das braucht keine besonderen Rechte und prüft
    /// zugleich, dass alles zusammenpasst.
    /// </summary>
    public static async Task<BackupManifest> RestoreAsync(BastionDbContext db, Stream file, byte[] key, string staging, Func<NpgsqlConnection, Task> commit, Action<JobProgress>? progress, CancellationToken ct)
    {
        await using var content = BackupFile.Read(file, key);
        var entries = new EntryReader(content);
        var manifest = First(entries);
        CheckVersion(manifest, [.. db.Database.GetMigrations()]);
        void Moved(string text) => progress?.Invoke(new(text, file.Length == 0 ? null : (int)Math.Min(99, file.Position * 100 / file.Length)));

        await db.Database.OpenConnectionAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var chunk in (await TablesAsync(connection, ct)).Chunk(50)) await RunAsync(connection, $"drop table {string.Join(", ", chunk.Select(t => Quote(t.Name)))} cascade", ct);
        foreach (var function in await QueryAsync(connection, "select p.oid::regprocedure::text from pg_proc p where p.pronamespace = current_schema()::regnamespace and p.prokind = 'f' and not exists (select 1 from pg_depend d where d.objid = p.oid and d.deptype = 'e')", r => r.GetString(0), ct))
            await RunAsync(connection, $"drop function {function} cascade", ct);
        await db.Database.UseTransactionAsync(transaction, ct);
        // EF fragt zuerst diese Tabelle ab. Gäbe es sie nicht, wäre die Transaktion nach der Fehlermeldung verloren.
        await RunAsync(connection, db.GetService<IHistoryRepository>().GetCreateScript(), ct);
        await db.GetService<IMigrator>().MigrateAsync(manifest.Migrations.Max(StringComparer.Ordinal), ct);

        var columns = await ColumnsAsync(connection, ct);
        var keys = await QueryAsync(connection, "select c.relname::text, k.conname::text, pg_get_constraintdef(k.oid) from pg_constraint k join pg_class c on c.oid = k.conrelid where k.contype = 'f' and c.relnamespace = current_schema()::regnamespace and k.conparentid = 0", r => (Table: r.GetString(0), Name: r.GetString(1), Sql: r.GetString(2)), ct);
        foreach (var k in keys) await RunAsync(connection, $"alter table {Quote(k.Table)} drop constraint {Quote(k.Name)}", ct);
        // Einige Migrationen legen selbst schon Einträge an. Es zählen nur die aus der Sicherung.
        await RunAsync(connection, $"truncate {string.Join(", ", columns.Keys.Where(t => t != History).Select(Quote))} restart identity", ct);

        var tables = manifest.Tables.ToDictionary(t => t.Name);
        Dictionary<string, long>? rows = null;
        while (entries.Next() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.Name.StartsWith(TablePrefix, StringComparison.Ordinal))
            {
                Moved("Datenbank");
                if (!tables.TryGetValue(entry.Name[TablePrefix.Length..], out var table) || !columns.TryGetValue(table.Name, out var there) || table.Name == History || table.Columns.Except(there).Any())
                    throw new BackupException("Die Sicherung passt nicht zum Aufbau der Datenbank.");
                await using var copy = (StreamWriter)await connection.BeginTextImportAsync($"copy {Quote(table.Name)} ({string.Join(", ", table.Columns.Select(Quote))}) from stdin", ct);
                await entry.Content.CopyToAsync(copy.BaseStream, 128 * 1024, ct);
            }
            else if (entry.Name.StartsWith(FilePrefix, StringComparison.Ordinal))
            {
                Moved("Dateien");
                var target = Target(staging, entry.Name[FilePrefix.Length..]);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                // Schlüssel und Zertifikat soll sonst niemand lesen, und Bastion selbst genügt das für alle Dateien.
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using var output = new FileStream(target, options);
                await entry.Content.CopyToAsync(output, ct);
                output.Flush(flushToDisk: true);
            }
            else if (entry.Name == Rows) rows = await JsonSerializer.DeserializeAsync<Dictionary<string, long>>(entry.Content, cancellationToken: ct);
        }

        progress?.Invoke(new("Datenbank wird geprüft", 99));
        foreach (var table in manifest.Tables)
            if ((await QueryAsync(connection, $"select count(*) from {Quote(table.Name)}", r => r.GetInt64(0), ct))[0] != (rows?.GetValueOrDefault(table.Name) ?? 0))
                throw new BackupException($"In der Tabelle {table.Name} fehlen nach dem Einspielen Einträge.");
        foreach (var k in keys) await RunAsync(connection, $"alter table {Quote(k.Table)} add constraint {Quote(k.Name)} {k.Sql}", ct);
        foreach (var (table, column) in await QueryAsync(connection, "select c.relname::text, a.attname::text from pg_attribute a join pg_class c on c.oid = a.attrelid where c.relnamespace = current_schema()::regnamespace and c.relkind = 'r' and a.attnum > 0 and not a.attisdropped and pg_get_serial_sequence(quote_ident(c.relname), a.attname) is not null", r => (r.GetString(0), r.GetString(1)), ct))
            await RunAsync(connection, $"select setval(pg_get_serial_sequence('{Quote(table).Replace("'", "''")}', '{column.Replace("'", "''")}'), coalesce(max({Quote(column)}), 0) + 1, false) from {Quote(table)}", ct);
        await commit(connection);
        await transaction.CommitAsync(ct);
        await using (var analyze = new NpgsqlCommand("analyze", connection) { CommandTimeout = 0 }) await analyze.ExecuteNonQueryAsync(ct);
        return manifest;
    }
}
