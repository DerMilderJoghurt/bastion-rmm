using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Schreibt die gelesenen Daten in großen Blöcken in die Datenbank.</summary>
internal static class VulnStore
{
    public const int Batch = 20_000;

    private static async Task<NpgsqlConnection> OpenAsync(BastionDbContext db, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await db.Database.OpenConnectionAsync(ct);
        return connection;
    }

    private static async Task<int> RunAsync(NpgsqlConnection connection, string sql, CancellationToken ct, params (string, object)[] args)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 1800 };
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value);
        return Math.Max(0, await command.ExecuteNonQueryAsync(ct));
    }

    private const string RangeColumns = "cve, vendor, product, version_from, from_exclusive, version_to, to_inclusive, note, platforms, needs";
    private const string TempTables = """
        set local work_mem = '64MB';
        create temp table tmp_cves (id bigint, score real, severity smallint, vector text, description text, published_utc timestamptz, modified_utc timestamptz, rank smallint) on commit drop;
        create temp table tmp_ranges (cve bigint, vendor text, product text, version_from text, from_exclusive boolean, version_to text, to_inclusive boolean, note text, platforms smallint, needs text) on commit drop;
        create temp table tmp_gone (id bigint) on commit drop;
        """;

    /// <summary>Ersetzt die Bereiche der genannten Lücken. <paramref name="items"/> darf eine Lücke nur einmal enthalten.</summary>
    public static Task ReplaceAsync(BastionDbContext db, short feed, IReadOnlyCollection<VulnItem> items, CancellationToken ct) => ReplaceAsync(db, feed, items, false, ct);

    /// <summary>
    /// Übernimmt Einträge der EUVD (ab 0.79.0). Sie zählen nur, solange weder NVD noch CVE.org oder Microsoft die CVE kennen. So steht jede Lücke einmal da,
    /// und die genaueren Angaben gewinnen. Kommt eine dieser Quellen nach, räumt <see cref="ReplaceAsync(BastionDbContext, short, IReadOnlyCollection{VulnItem}, CancellationToken)"/> die der EUVD weg.
    /// </summary>
    /// <returns>Ob sich an den betroffenen Versionen etwas geändert hat.</returns>
    public static async Task<bool> FillAsync(BastionDbContext db, short feed, IReadOnlyCollection<VulnItem> items, CancellationToken ct) => await ReplaceAsync(db, feed, items, true, ct) > 0;

    private static async Task<int> ReplaceAsync(BastionDbContext db, short feed, IReadOnlyCollection<VulnItem> items, bool fill, CancellationToken ct)
    {
        if (items.Count == 0) return 0;
        var connection = await OpenAsync(db, ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await RunAsync(connection, TempTables, ct);
        await CopyCvesAsync(connection, items.Where(i => !i.Withdrawn).Select(i => i.Cve), ct);
        await CopyRangesAsync(connection, items.SelectMany(i => i.Ranges), ct);
        await using (var writer = await connection.BeginBinaryImportAsync("copy tmp_gone (id) from stdin (format binary)", ct))
        {
            foreach (var item in items.Where(i => i.Withdrawn)) { await writer.StartRowAsync(ct); await writer.WriteAsync(item.Cve.Id, NpgsqlDbType.Bigint, ct); }
            await writer.CompleteAsync(ct);
        }
        await RunAsync(connection, $"""
            analyze tmp_cves; analyze tmp_ranges; analyze tmp_gone;
            {(fill ? Known : "")}
            {Upsert}
            {(fill ? "" : $"delete from vuln_ranges r using tmp_cves c where r.cve = c.id and r.feed = (select id from vuln_feeds where key = '{VulnFeeds.Euvd}');")}
            delete from vuln_ranges r using tmp_gone g where r.cve = g.id;
            delete from vuln_cves c using tmp_gone g where c.id = g.id;
            """, ct);
        // Beim ersten Laden kennt die Statistik der Datenbank die Quelle noch nicht. Sie rechnet dann mit einer einzigen Zeile und vergliche jede mit jeder,
        // was bei CVE.org Minuten dauert. Ohne verschachtelte Schleifen bleibt es bei Sekunden.
        await RunAsync(connection, "set local enable_nestloop = off", ct);
        // Unverändertes bleibt stehen, das hält die Tabelle klein.
        var changed = await RunAsync(connection, $"""
            delete from vuln_ranges r using tmp_cves c where r.cve = c.id and r.feed = @feed and not exists (select 1 from tmp_ranges t where {Same});
            insert into vuln_ranges (feed, {RangeColumns}) select @feed, {RangeColumns} from tmp_ranges t where not exists (select 1 from vuln_ranges r where r.feed = @feed and {Same});
            """, ct, ("feed", feed));
        await transaction.CommitAsync(ct);
        return changed;
    }

    /// <summary>Was andere Quellen schon beschreiben, fasst die EUVD nicht an.</summary>
    private const string Known = """
        delete from tmp_ranges r using vuln_cves c where c.id = r.cve and c.rank >= 0;
        delete from tmp_cves t using vuln_cves c where c.id = t.id and c.rank >= 0;
        """;

    private const string Same = """
        t.cve = r.cve and t.product = r.product and t.vendor = r.vendor and t.version_to is not distinct from r.version_to and t.version_from is not distinct from r.version_from
        and t.to_inclusive = r.to_inclusive and t.from_exclusive = r.from_exclusive and t.note is not distinct from r.note and t.platforms = r.platforms and t.needs is not distinct from r.needs
        """;

    private const string Upsert = """
        insert into vuln_cves as c (id, score, severity, vector, description, published_utc, modified_utc, rank)
        select id, score, severity, vector, description, published_utc, modified_utc, rank from tmp_cves
        on conflict (id) do update set
            score = case when excluded.score is not null and excluded.rank >= c.rank then excluded.score else c.score end,
            severity = case when excluded.score is not null and excluded.rank >= c.rank then excluded.severity else c.severity end,
            vector = case when excluded.score is not null and excluded.rank >= c.rank then excluded.vector else c.vector end,
            rank = greatest(excluded.rank, c.rank),
            description = case when length(excluded.description) > length(coalesce(c.description, '')) or excluded.rank >= c.rank and excluded.rank > 0 and excluded.published_utc is not null then coalesce(excluded.description, c.description) else c.description end,
            published_utc = coalesce(excluded.published_utc, c.published_utc),
            modified_utc = greatest(excluded.modified_utc, c.modified_utc)
        where excluded.rank >= c.rank or c.description is null or c.published_utc is null or excluded.modified_utc > c.modified_utc;
        """;

    /// <summary>Ersetzt den ganzen Bestand einer Quelle, etwa einer Distribution.</summary>
    public static async Task ReplaceAllAsync(BastionDbContext db, short feed, IEnumerable<VulnItem> items, CancellationToken ct)
    {
        var connection = await OpenAsync(db, ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await RunAsync(connection, TempTables, ct);
        var cves = new Dictionary<long, CveRow>();
        var count = 0;
        await using (var writer = await connection.BeginBinaryImportAsync($"copy tmp_ranges ({RangeColumns}) from stdin (format binary)", ct))
        {
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                cves.TryAdd(item.Cve.Id, item.Cve);
                foreach (var range in item.Ranges) { await WriteAsync(writer, range, ct); count++; }
            }
            await writer.CompleteAsync(ct);
        }
        if (count == 0) throw new InvalidDataException("Die Datei enthält keine passenden Einträge.");
        await CopyCvesAsync(connection, cves.Values, ct);
        await RunAsync(connection, $"""
            create temp table tmp_unique on commit drop as select distinct * from tmp_ranges;
            update tmp_cves set rank = -1 where rank = 0;
            create index on tmp_unique (cve); analyze tmp_unique; analyze tmp_cves;
            {Upsert}
            delete from vuln_ranges r where r.feed = @feed and not exists (select 1 from tmp_unique t where {Same});
            insert into vuln_ranges (feed, {RangeColumns}) select @feed, {RangeColumns} from tmp_unique t where not exists (select 1 from vuln_ranges r where r.feed = @feed and {Same});
            """, ct, ("feed", feed));
        await transaction.CommitAsync(ct);
    }

    /// <summary>Übernimmt eine Liste ausgenutzter Lücken. Was auch auf der anderen Liste steht, bleibt eine Zeile.</summary>
    /// <param name="eu">true: Liste der EUVD, false: Liste der CISA. Deren Datum und Frist gehen vor.</param>
    public static async Task ReplaceExploitedAsync(BastionDbContext db, IReadOnlyCollection<ExploitedRow> rows, bool eu, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.ChangeTracker.Clear();
        var known = await db.VulnExploited.ToDictionaryAsync(e => e.Cve, ct);
        foreach (var r in rows)
        {
            if (!known.Remove(r.Cve, out var row)) db.VulnExploited.Add(row = new VulnExploitedEntity { Cve = r.Cve, Added = r.Added, Cisa = false });
            if (eu) row.Eu = true;
            else (row.Cisa, row.Added, row.Due, row.Ransomware) = (true, r.Added, r.Due, r.Ransomware);
        }
        foreach (var row in known.Values)
        {
            if (eu) row.Eu = false; else (row.Cisa, row.Due, row.Ransomware) = (false, null, false);
            if (!row.Eu && !row.Cisa) db.VulnExploited.Remove(row);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    public static async Task ReplaceEpssAsync(BastionDbContext db, IEnumerable<EpssRow> rows, CancellationToken ct)
        => await ReplaceTableAsync(db, "vuln_epss", "cve bigint, score real, percentile real", rows, async (writer, r) =>
        {
            await writer.WriteAsync(r.Cve, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(r.Score, NpgsqlDbType.Real, ct);
            await writer.WriteAsync(r.Percentile, NpgsqlDbType.Real, ct);
        }, ct);

    public static async Task ReplaceEuvdAsync(BastionDbContext db, IEnumerable<(long Cve, long Number)> rows, CancellationToken ct)
        => await ReplaceTableAsync(db, "vuln_euvd", "cve bigint, number bigint", rows, async (writer, r) =>
        {
            await writer.WriteAsync(r.Cve, NpgsqlDbType.Bigint, ct);
            await writer.WriteAsync(r.Number, NpgsqlDbType.Bigint, ct);
        }, ct);

    /// <summary>Tauscht eine schmale Tabelle ganz aus. Gesperrt ist sie nur für den kurzen Moment des Umfüllens, und es bleiben keine toten Zeilen zurück.</summary>
    private static async Task ReplaceTableAsync<T>(BastionDbContext db, string table, string columns, IEnumerable<T> rows, Func<NpgsqlBinaryImporter, T, Task> write, CancellationToken ct)
    {
        var connection = await OpenAsync(db, ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await RunAsync(connection, $"create temp table tmp_rows ({columns}) on commit drop;", ct);
        var names = string.Join(", ", columns.Split(", ").Select(c => c.Split(' ')[0]));
        var count = 0;
        await using (var writer = await connection.BeginBinaryImportAsync("copy tmp_rows from stdin (format binary)", ct))
        {
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                await writer.StartRowAsync(ct);
                await write(writer, row);
                count++;
            }
            await writer.CompleteAsync(ct);
        }
        // Eine leere oder abgeschnittene Datei soll den guten Stand nicht löschen.
        if (count == 0) throw new InvalidDataException("Die Liste ist leer.");
        await RunAsync(connection, $"truncate {table}; insert into {table} ({names}) select distinct on (cve) {names} from tmp_rows order by cve, 2;", ct);
        await transaction.CommitAsync(ct);
    }

    private static string? Clean(string? text) => Bastion.Shared.Contracts.CleanText.Of(text);

    private static async Task CopyCvesAsync(NpgsqlConnection connection, IEnumerable<CveRow> rows, CancellationToken ct)
    {
        await using var writer = await connection.BeginBinaryImportAsync("copy tmp_cves from stdin (format binary)", ct);
        foreach (var row in rows)
        {
            await writer.StartRowAsync(ct);
            await writer.WriteAsync(row.Id, NpgsqlDbType.Bigint, ct);
            if (row.Score is { } score) await writer.WriteAsync(score, NpgsqlDbType.Real, ct); else await writer.WriteNullAsync(ct);
            await writer.WriteAsync(row.Severity, NpgsqlDbType.Smallint, ct);
            await TextAsync(writer, row.Vector, ct);
            await TextAsync(writer, Clean(row.Text), ct);
            foreach (var date in new[] { row.Published, row.Modified })
                if (date is { } d) await writer.WriteAsync(d.ToUniversalTime(), NpgsqlDbType.TimestampTz, ct); else await writer.WriteNullAsync(ct);
            await writer.WriteAsync(row.Rank, NpgsqlDbType.Smallint, ct);
        }
        await writer.CompleteAsync(ct);
    }

    private static async Task CopyRangesAsync(NpgsqlConnection connection, IEnumerable<RangeRow> rows, CancellationToken ct)
    {
        await using var writer = await connection.BeginBinaryImportAsync($"copy tmp_ranges ({RangeColumns}) from stdin (format binary)", ct);
        foreach (var row in rows) await WriteAsync(writer, row, ct);
        await writer.CompleteAsync(ct);
    }

    private static async Task WriteAsync(NpgsqlBinaryImporter writer, RangeRow row, CancellationToken ct)
    {
        await writer.StartRowAsync(ct);
        await writer.WriteAsync(row.Cve, NpgsqlDbType.Bigint, ct);
        await writer.WriteAsync(row.Vendor, NpgsqlDbType.Text, ct);
        await writer.WriteAsync(row.Product, NpgsqlDbType.Text, ct);
        await TextAsync(writer, Clean(row.From), ct);
        await writer.WriteAsync(row.FromExclusive, NpgsqlDbType.Boolean, ct);
        await TextAsync(writer, Clean(row.To), ct);
        await writer.WriteAsync(row.ToInclusive, NpgsqlDbType.Boolean, ct);
        await TextAsync(writer, row.Note, ct);
        await writer.WriteAsync(row.Platforms, NpgsqlDbType.Smallint, ct);
        await TextAsync(writer, Clean(row.Needs), ct);
    }

    private static Task TextAsync(NpgsqlBinaryImporter writer, string? text, CancellationToken ct)
        => text is null ? writer.WriteNullAsync(ct) : writer.WriteAsync(text, NpgsqlDbType.Text, ct);
}
