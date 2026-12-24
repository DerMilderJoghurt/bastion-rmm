using System.Globalization;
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

    private static async Task RunAsync(NpgsqlConnection connection, string sql, CancellationToken ct, params (string, object)[] args)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 1800 };
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync(ct);
    }

    private const string RangeColumns = "cve, vendor, product, version_from, from_exclusive, version_to, to_inclusive, note, platforms, needs";
    private const string TempTables = """
        set local work_mem = '64MB';
        create temp table tmp_cves (id bigint, score real, severity smallint, vector text, description text, published_utc timestamptz, modified_utc timestamptz, rank smallint) on commit drop;
        create temp table tmp_ranges (cve bigint, vendor text, product text, version_from text, from_exclusive boolean, version_to text, to_inclusive boolean, note text, platforms smallint, needs text) on commit drop;
        create temp table tmp_gone (id bigint) on commit drop;
        """;

    /// <summary>Ersetzt die Bereiche der genannten Lücken. <paramref name="items"/> darf eine Lücke nur einmal enthalten.</summary>
    public static async Task ReplaceAsync(BastionDbContext db, short feed, IReadOnlyCollection<VulnItem> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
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
            {Upsert}
            delete from vuln_ranges r using tmp_gone g where r.cve = g.id;
            delete from vuln_cves c using tmp_gone g where c.id = g.id;
            """, ct);
        // Unverändertes bleibt stehen, das hält die Tabelle klein.
        await RunAsync(connection, $"""
            delete from vuln_ranges r using tmp_cves c where r.cve = c.id and r.feed = @feed and not exists (select 1 from tmp_ranges t where {Same});
            insert into vuln_ranges (feed, {RangeColumns}) select @feed, {RangeColumns} from tmp_ranges t where not exists (select 1 from vuln_ranges r where r.feed = @feed and {Same});
            """, ct, ("feed", feed));
        await transaction.CommitAsync(ct);
    }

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
            create index on tmp_unique (cve); analyze tmp_unique; analyze tmp_cves;
            {Upsert}
            delete from vuln_ranges r where r.feed = @feed and not exists (select 1 from tmp_unique t where {Same});
            insert into vuln_ranges (feed, {RangeColumns}) select @feed, {RangeColumns} from tmp_unique t where not exists (select 1 from vuln_ranges r where r.feed = @feed and {Same});
            """, ct, ("feed", feed));
        await transaction.CommitAsync(ct);
    }

    public static async Task ReplaceExploitedAsync(BastionDbContext db, IReadOnlyCollection<ExploitedRow> rows, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.VulnExploited.ExecuteDeleteAsync(ct);
        db.VulnExploited.AddRange(rows.Select(r => new VulnExploitedEntity { Cve = r.Cve, Added = r.Added, Due = r.Due, Ransomware = r.Ransomware }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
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
