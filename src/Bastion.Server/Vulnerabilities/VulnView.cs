using Bastion.Server.Agents;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bastion.Server.Vulnerabilities;

/// <param name="Severity">Mindestens dieser Schweregrad; null = alle, <see cref="Exploited"/> = nur ausgenutzte.</param>
/// <param name="Kind">installed (mit System und Paketen), portable oder setup; null = alles.</param>
/// <param name="Unfixed">Auch Lücken in Linux-Paketen, für die es noch keine Korrektur gibt.</param>
public sealed record VulnFilter(int? Severity = null, string? Kind = null, bool Unfixed = false, string? Query = null)
{
    public const int Exploited = 9;
}

/// <summary>Anzahl je Schweregrad, dazu ausgenutzte und davon überfällige.</summary>
public sealed record VulnCounts(int Critical, int High, int Medium, int Low, int None, int Exploited, int Overdue)
{
    public int Total => Critical + High + Medium + Low + None;
}

public sealed record VulnDeviceRow(Guid Id, VulnCounts Counts);
public sealed record VulnSoftwareRow(string Group, string Kind, string? Publisher, string[] Versions, int Devices, int Cves, VulnCounts Counts);
public sealed record VulnProgramRow(VulnProgramEntity Program, VulnCounts Counts);

/// <summary>Wertet die gefundenen Lücken aus (ab 0.69.0): für das Gerät, den Kunden und „Sicherheit“. Ignorierte und Fehlalarme zählen nie mit.</summary>
/// <param name="Fixed">Behoben ab dieser Version, null = noch keine Korrektur.</param>
public sealed record VulnAffected(Guid Agent, string Program, string Version, string? Fixed);

public static class VulnView
{
    // Ein Ausschnitt für diese Abfrage. Danach zählt jede Auswertung nur noch in dieser Tabelle.
    private const string Slice = """
        create temp table vuln_slice on commit drop as
        select p.agent_id, p.id program_id, p.group_name, p.version, p.publisher, case when p.kind in ('portable','setup') then p.kind else 'installed' end kind,
               f.cve, c.severity, (e.cve is not null) exploited, coalesce(e.due < @today, false) overdue
          from vuln_programs p
          join agents a on a.id = p.agent_id
          left join sites s on s.id = a.site_id
          left join customers k on k.id = s.customer_id
          join vuln_findings f on f.program_id = p.id
          join vuln_cves c on c.id = f.cve
          left join vuln_exploited e on e.cve = f.cve
         where p.agent_id = any(@ids)
           and (@unfixed or p.kind <> 'package' or f.fixed_version is not null)
           and (@severity is null or (@severity = 9 and e.cve is not null) or (@severity < 9 and c.severity >= @severity))
           and (@kind is null or @kind = case when p.kind in ('portable','setup') then p.kind else 'installed' end)
           and (@cve is null or f.cve = @cve)
           and (@like is null or p.name ilike @like or p.publisher ilike @like or p.packages ilike @like or a.hostname ilike @like or k.name ilike @like)
           and not exists (select 1 from vuln_hidden h where h.cve = f.cve and h.group_name = p.group_name
                 and (h.agent_id = p.agent_id or h.site_id = a.site_id or h.customer_id = s.customer_id or (h.agent_id is null and h.site_id is null and h.customer_id is null)))
        """;
    private const string Counts = """
        (count(*) filter (where severity = 4))::int, (count(*) filter (where severity = 3))::int, (count(*) filter (where severity = 2))::int, (count(*) filter (where severity = 1))::int,
        (count(*) filter (where severity = 0))::int, (count(*) filter (where exploited))::int, (count(*) filter (where overdue))::int
        """;

    private static VulnCounts Read(NpgsqlDataReader r, int i) => new(r.GetInt32(i), r.GetInt32(i + 1), r.GetInt32(i + 2), r.GetInt32(i + 3), r.GetInt32(i + 4), r.GetInt32(i + 5), r.GetInt32(i + 6));

    private static async Task<T> SliceAsync<T>(BastionDbContext db, IReadOnlyCollection<Guid> agents, VulnFilter filter, Func<Func<string, Func<NpgsqlDataReader, Task>, Task>, Task<T>> work, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var query = filter.Query?.Trim();
        var cve = CveId.Parse(query);
        await using (var command = new NpgsqlCommand(Slice, connection))
        {
            void Add(string name, NpgsqlTypes.NpgsqlDbType type, object? value) => command.Parameters.Add(new NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
            Add("ids", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Uuid, agents.ToArray());
            Add("today", NpgsqlTypes.NpgsqlDbType.Date, DateOnly.FromDateTime(DateTime.UtcNow));
            Add("unfixed", NpgsqlTypes.NpgsqlDbType.Boolean, filter.Unfixed);
            Add("severity", NpgsqlTypes.NpgsqlDbType.Integer, filter.Severity);
            Add("kind", NpgsqlTypes.NpgsqlDbType.Text, filter.Kind);
            Add("cve", NpgsqlTypes.NpgsqlDbType.Bigint, cve);
            Add("like", NpgsqlTypes.NpgsqlDbType.Text, cve is null && !string.IsNullOrEmpty(query) ? "%" + query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%" : null);
            await command.ExecuteNonQueryAsync(ct);
        }
        var result = await work(async (sql, row) =>
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) await row(reader);
        });
        await transaction.CommitAsync(ct);
        return result;
    }

    /// <summary>Kennzahlen, Geräte und Software. Eine Lücke zählt je Gerät einmal, auch wenn sie in mehreren Programmen steckt.</summary>
    public static Task<(VulnCounts Total, List<VulnDeviceRow> Devices, List<VulnSoftwareRow> Software)> SummaryAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, VulnFilter filter, CancellationToken ct)
        => SliceAsync(db, agents, filter, async query =>
        {
            var total = new VulnCounts(0, 0, 0, 0, 0, 0, 0);
            var (devices, software) = (new List<VulnDeviceRow>(), new List<VulnSoftwareRow>());
            await query($"select agent_id, {Counts} from (select distinct agent_id, cve, severity, exploited, overdue from vuln_slice) x group by 1", r =>
            {
                var c = Read(r, 1);
                devices.Add(new(r.GetGuid(0), c));
                total = new(total.Critical + c.Critical, total.High + c.High, total.Medium + c.Medium, total.Low + c.Low, total.None + c.None, total.Exploited + c.Exploited, total.Overdue + c.Overdue);
                return Task.CompletedTask;
            });
            await query($"""
                select x.group_name, x.kind, p.publisher, p.versions, p.devices, {Counts}
                  from (select distinct group_name, kind, cve, severity, exploited, overdue from vuln_slice) x
                  join (select group_name, kind, max(publisher) publisher, (array_agg(distinct version))[1:20] versions, count(distinct agent_id)::int devices from vuln_slice group by 1, 2) p using (group_name, kind)
                 group by 1, 2, 3, 4, 5
                """, r =>
            {
                var c = Read(r, 5);
                software.Add(new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetFieldValue<string[]>(3), r.GetInt32(4), c.Total, c));
                return Task.CompletedTask;
            });
            return (total, devices, software);
        }, ct);

    /// <summary>Auf welchen Geräten eine Lücke in welchem Programm steckt, ohne Ignoriertes. Für die Suche.</summary>
    public static Task<List<VulnAffected>> AffectedAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, long cve, CancellationToken ct)
        => SliceAsync(db, agents, new VulnFilter(null, null, true, CveId.Text(cve)), async query =>
        {
            var list = new List<VulnAffected>();
            await query("""
                select x.agent_id, x.group_name, x.version, f.fixed_version from (select distinct agent_id, program_id, group_name, version, cve from vuln_slice) x
                  join vuln_findings f on f.program_id = x.program_id and f.cve = x.cve
                 order by x.group_name, x.version
                """, r => { list.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3))); return Task.CompletedTask; });
            return list;
        }, ct);

    /// <summary>Programme mit Lücken, für ein Gerät oder für ein Programm auf vielen Geräten.</summary>
    public static async Task<List<VulnProgramRow>> ProgramsAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, VulnFilter filter, string? group, CancellationToken ct)
    {
        var counts = await SliceAsync(db, agents, filter, async query =>
        {
            var map = new Dictionary<long, VulnCounts>();
            await query($"select program_id, {Counts} from vuln_slice group by 1", r => { map[r.GetInt64(0)] = Read(r, 1); return Task.CompletedTask; });
            return map;
        }, ct);
        var ids = counts.Keys.ToArray();
        return (await db.VulnPrograms.AsNoTracking().Where(p => ids.Contains(p.Id) && (group == null || p.Group == group)).ToListAsync(ct)).Select(p => new VulnProgramRow(p, counts[p.Id])).ToList();
    }

    /// <summary>Ab wann die Lücken der Programme behoben sind, zusammengefasst.</summary>
    internal static async Task<ILookup<long, VulnGap>> GapsAsync(BastionDbContext db, IReadOnlyCollection<long> programs, CancellationToken ct)
    {
        var ids = programs.ToArray();
        return (await db.VulnFindings.AsNoTracking().Where(f => ids.Contains(f.ProgramId)).GroupBy(f => new { f.ProgramId, f.Fixed, f.Last, f.Note })
            .Select(g => new { g.Key.ProgramId, Gap = new VulnGap(g.Key.Fixed, g.Key.Last, g.Key.Note, g.Count()) }).ToListAsync(ct)).ToLookup(g => g.ProgramId, g => g.Gap);
    }

    /// <summary>Je Programm das passende Update, soweit es eines gibt.</summary>
    public static async Task<Dictionary<long, VulnFix>> FixesAsync(BastionDbContext db, IReadOnlyCollection<VulnProgramEntity> programs, CancellationToken ct)
    {
        var open = programs.Where(p => p.Kind is "os" or "package" or "installed").ToList();
        var agents = open.Select(p => p.AgentId).Distinct().ToArray();
        var health = (await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).Select(a => new { a.Id, a.OsPlatform, a.HealthJson }).ToListAsync(ct)).ToDictionary(a => a.Id, a => (a.OsPlatform, Health: HealthStore.Parse(a.HealthJson)));
        var gaps = await GapsAsync(db, open.Where(p => health.TryGetValue(p.AgentId, out var h) && (h.Health?.OsUpdateList?.Count > 0 || h.Health?.AppUpdateList?.Count > 0)).Select(p => p.Id).ToList(), ct);
        var result = new Dictionary<long, VulnFix>();
        foreach (var p in open)
            if (health.TryGetValue(p.AgentId, out var h) && VulnFixes.Find(p, gaps[p.Id].ToList(), h.Health, h.OsPlatform) is { } fix) result[p.Id] = fix;
        return result;
    }
}
