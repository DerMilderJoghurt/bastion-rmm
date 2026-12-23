using System.Globalization;
using Bastion.Server.Agents;
using Bastion.Server.Tls;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bastion.Server.Data;

/// <summary>Wie viel Platz Bastion belegt (ab 0.69.0). Was sich von hier aus nicht messen lässt, ist null und steht so auch in der Oberfläche.</summary>
/// <param name="Database">Größe der Datenbank von Bastion.</param>
/// <param name="Volume">Alle Datenbanken des PostgreSQL-Servers samt Protokoll (WAL), also ungefähr der Inhalt des Volumes.</param>
/// <param name="Tables">Größe je Tabelle samt Indizes.</param>
/// <param name="Files">Dateien im Datenordner des Servers.</param>
public sealed record StorageReport(long Database, long? Volume, long? Wal, IReadOnlyDictionary<string, long> Tables, string Folder, long? Files, long? Free, long? Total)
{
    public long Of(params string[] tables) => tables.Sum(t => Tables.GetValueOrDefault(t));

    /// <summary>„412 KB“, „1,4 GB“.</summary>
    public static string Text(long bytes)
    {
        string[] units = ["Byte", "KB", "MB", "GB", "TB"];
        var (value, unit) = ((double)bytes, 0);
        while (value >= 1000 && unit < units.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 || value >= 100 ? "0" : "0.#", CultureInfo.GetCultureInfo("de-DE")) + " " + units[unit];
    }

    public static async Task<StorageReport> LoadAsync(BastionDbContext db, TlsOptions options, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            async Task<long?> One(string sql)
            {
                // Bei einem eigenen PostgreSQL darf der Benutzer von Bastion fremde Datenbanken oder das WAL womöglich nicht sehen.
                try { await using var command = new NpgsqlCommand(sql, connection); return await command.ExecuteScalarAsync(ct) is long n ? n : null; }
                catch (PostgresException) { return null; }
            }
            var tables = new Dictionary<string, long>();
            await using (var command = new NpgsqlCommand("select c.relname, pg_total_relation_size(c.oid) from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.relkind = 'r' and n.nspname = current_schema()", connection))
            await using (var reader = await command.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) tables[reader.GetString(0)] = reader.GetInt64(1);
            var own = await One("select pg_database_size(current_database())") ?? 0;
            var all = await One("select sum(pg_database_size(oid))::bigint from pg_database");
            var wal = await One("select sum(size)::bigint from pg_ls_waldir()");
            var (files, free, total) = Measure(options.DataDirectory);
            return new(own, all + (wal ?? 0), wal, tables, options.DataDirectory, files, free, total);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static (long? Files, long? Free, long? Total) Measure(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return default;
            var files = new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);
            // Der genaueste Einhängepunkt zählt: im Container ist das Volume einer für sich.
            var full = Path.GetFullPath(path);
            var drive = DriveInfo.GetDrives().Where(d => d.IsReady && (full == d.Name || full.StartsWith(d.Name.TrimEnd('/') + "/", StringComparison.Ordinal))).MaxBy(d => d.Name.Length);
            return (files, drive?.AvailableFreeSpace, drive?.TotalSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }
}
