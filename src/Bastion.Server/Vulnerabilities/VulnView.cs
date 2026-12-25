using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bastion.Server.Vulnerabilities;

/// <param name="Severity">1 bis 4 = mindestens dieser Schweregrad, <see cref="Exploited"/> = ausgenutzte, <see cref="Conditional"/> = bedingte, je ein- oder ausgeschlossen.</param>
/// <param name="Kind">installed (mit System und Paketen), portable oder setup.</param>
/// <param name="Epss">0.01, 0.1 oder 0.5 = mindestens diese Angriffswahrscheinlichkeit laut EPSS, ein- oder ausgeschlossen (ab 0.79.0).</param>
/// <param name="Unfixed">Auch Lücken in Linux-Paketen, für die es noch keine Korrektur gibt.</param>
public sealed record VulnFilter(Picked? Severity = null, Picked? Kind = null, bool Unfixed = false, string? Query = null, Picked? Epss = null)
{
    public const int Exploited = 9, Conditional = 8;
    public Picked Severity { get; init; } = Severity ?? Picked.None;
    public Picked Kind { get; init; } = Kind ?? Picked.None;
    public Picked Epss { get; init; } = Epss ?? Picked.None;
    public static readonly IReadOnlyList<(string Value, string Text)> EpssSteps = [("0.5", "Ab 50 %"), ("0.1", "Ab 10 %"), ("0.01", "Ab 1 %")];

    /// <summary>Die kleinste gewählte Schwelle, null = keine.</summary>
    internal static float? Lowest(string[] values)
        => values.Select(v => float.TryParse(v, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 1 ? n : (float?)null).Min();

    internal bool FitsEpss(float? score) => (Lowest(Epss.In) is not { } from || score >= from) && !(Lowest(Epss.Out) is { } to && score >= to);

    /// <summary>Alle Einträge des Filters, zu denen eine Lücke gehört: „kritisch“ ist auch „ab hoch“.</summary>
    internal static string[] LevelsOf(int severity, bool exploited, bool conditional)
        => [.. Enumerable.Range(1, Math.Max(0, severity)).Select(n => n.ToString()), .. exploited ? ["9"] : Array.Empty<string>(), .. conditional ? ["8"] : Array.Empty<string>()];
}

/// <summary>Anzahl je Schweregrad, dazu ausgenutzte und davon überfällige.</summary>
/// <param name="Epss">Höchste Angriffswahrscheinlichkeit darunter, null = keine bekannt.</param>
/// <remarks>Gezählt werden immer verschiedene CVEs. Dieselbe CVE in zwei Programmen oder auf zwei Geräten zählt einmal, <paramref name="Findings"/> nennt die Funde (je Programm und Gerät). Bedingte zählen nur in <paramref name="Conditional"/>, siehe <see cref="VulnNeeds"/>.</remarks>
public sealed record VulnCounts(int Critical, int High, int Medium, int Low, int None, int Exploited, int Overdue, int Findings = 0, int Conditional = 0, float? Epss = null)
{
    public int Total => Critical + High + Medium + Low + None;

    /// <param name="hits">Alle Funde. Steckt eine CVE irgendwo ohne Bedingung, zählt sie normal.</param>
    public static VulnCounts Of(IReadOnlyCollection<VulnHit> hits)
    {
        var one = hits.GroupBy(h => h.Cve).Select(g => g.OrderBy(h => h.Conditional).First()).ToList();
        var list = one.Where(h => !h.Conditional).ToList();
        int Level(short s) => list.Count(h => h.Severity == s);
        return new(Level(4), Level(3), Level(2), Level(1), Level(0), list.Count(h => h.Exploited), list.Count(h => h.Overdue), hits.Count(h => !h.Conditional), one.Count - list.Count, list.Max(h => h.Epss));
    }
}

/// <summary>Ein Fund: eine Lücke in einem Programm auf einem Gerät.</summary>
public sealed record VulnHit(long Program, long Cve, short Severity, bool Exploited, bool Overdue, bool Conditional = false, float? Epss = null);

public sealed record VulnDeviceRow(Guid Id, VulnCounts Counts);
public sealed record VulnSoftwareRow(string Group, string Kind, string? Publisher, string[] Versions, int Devices, int Cves, VulnCounts Counts);
public sealed record VulnProgramRow(VulnProgramEntity Program, VulnCounts Counts);

/// <summary>Wertet die gefundenen Lücken aus (ab 0.69.0): für das Gerät, den Kunden und „Sicherheit“. Ignorierte und Fehlalarme zählen nie mit.</summary>
/// <param name="Fixed">Behoben ab dieser Version, null = noch keine Korrektur.</param>
public sealed record VulnAffected(Guid Agent, string Program, string Version, string? Fixed);

public static class VulnView
{
    // Ein Ausschnitt für diese Abfrage. Danach zählt jede Auswertung nur noch in dieser Tabelle. Wo „Schwachstellen anzeigen“ aus ist (VulnDisplays), fehlt alles.
    private const string Slice = """
        create temp table vuln_slice on commit drop as
        select p.agent_id, p.id program_id, p.group_name, p.version, p.publisher, case when p.kind in ('portable','setup') then p.kind else 'installed' end kind,
               f.cve, c.severity, (e.cve is not null) exploited, coalesce(e.due < @today, false) overdue, (f.condition is not null) conditional, ep.score epss
          from vuln_programs p
          join agents a on a.id = p.agent_id
          left join sites s on s.id = a.site_id
          left join customers k on k.id = s.customer_id
          join vuln_findings f on f.program_id = p.id
          join vuln_cves c on c.id = f.cve
          left join vuln_exploited e on e.cve = f.cve
          left join vuln_epss ep on ep.cve = f.cve
         where p.agent_id = any(@ids) and p.ignored_by is null
           and coalesce((select (r.json->>'show')::boolean from scope_rules r where r.kind = 'vuln.show' and r.scope = 'site' and r.target = a.site_id),
                        (select (r.json->>'show')::boolean from scope_rules r where r.kind = 'vuln.show' and r.scope = 'customer' and r.target = s.customer_id), true)
           and (@unfixed or p.kind <> 'package' or f.fixed_version is not null)
           and (cardinality(@levels) = 0 or (9 = any(@levels) and e.cve is not null) or (8 = any(@levels) and f.condition is not null) or coalesce(c.severity >= (select min(x) from unnest(@levels) x where x < 8), false))
           and not (cardinality(@nolevels) > 0 and ((9 = any(@nolevels) and e.cve is not null) or (8 = any(@nolevels) and f.condition is not null) or coalesce(c.severity >= (select min(x) from unnest(@nolevels) x where x < 8), false)))
           and (cardinality(@kinds) = 0 or case when p.kind in ('portable','setup') then p.kind else 'installed' end = any(@kinds))
           and case when p.kind in ('portable','setup') then p.kind else 'installed' end <> all(@nokinds)
           and (@epss is null or ep.score >= @epss) and not coalesce(ep.score >= @noepss, false)
           and (@cve is null or f.cve = @cve)
           and (@like is null or p.name ilike @like or p.publisher ilike @like or p.packages ilike @like or a.hostname ilike @like or k.name ilike @like)
           and not exists (select 1 from vuln_hidden h where h.cve = f.cve and h.group_name = p.group_name
                 and (h.agent_id = p.agent_id or h.site_id = a.site_id or h.customer_id = s.customer_id or (h.agent_id is null and h.site_id is null and h.customer_id is null)))
        """;
    private const string Counts = """
        (count(*) filter (where severity = 4 and not conditional))::int, (count(*) filter (where severity = 3 and not conditional))::int, (count(*) filter (where severity = 2 and not conditional))::int, (count(*) filter (where severity = 1 and not conditional))::int,
        (count(*) filter (where severity = 0 and not conditional))::int, (count(*) filter (where exploited and not conditional))::int, (count(*) filter (where overdue and not conditional))::int, coalesce(sum(n), 0)::int, (count(*) filter (where conditional))::int, max(epss) filter (where not conditional)
        """;

    private static VulnCounts Read(NpgsqlDataReader r, int i) => new(r.GetInt32(i), r.GetInt32(i + 1), r.GetInt32(i + 2), r.GetInt32(i + 3), r.GetInt32(i + 4), r.GetInt32(i + 5), r.GetInt32(i + 6), r.GetInt32(i + 7), r.GetInt32(i + 8), r.IsDBNull(i + 9) ? null : r.GetFloat(i + 9));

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
            static int[] Levels(string[] values) => [.. values.Select(v => int.TryParse(v, out var n) ? n : 0).Where(n => n is >= 1 and <= 4 or VulnFilter.Exploited or VulnFilter.Conditional)];
            Add("levels", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Integer, Levels(filter.Severity.In));
            Add("nolevels", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Integer, Levels(filter.Severity.Out));
            Add("kinds", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text, filter.Kind.In);
            Add("nokinds", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text, filter.Kind.Out);
            Add("epss", NpgsqlTypes.NpgsqlDbType.Real, VulnFilter.Lowest(filter.Epss.In));
            Add("noepss", NpgsqlTypes.NpgsqlDbType.Real, VulnFilter.Lowest(filter.Epss.Out));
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

    /// <summary>Kennzahlen, Geräte und Software. Eine Lücke zählt überall einmal, auch wenn sie in mehreren Programmen steckt.</summary>
    public static Task<(VulnCounts Total, List<VulnDeviceRow> Devices, List<VulnSoftwareRow> Software)> SummaryAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, VulnFilter filter, CancellationToken ct)
        => SliceAsync(db, agents, filter, async query =>
        {
            var total = new VulnCounts(0, 0, 0, 0, 0, 0, 0);
            var (devices, software) = (new List<VulnDeviceRow>(), new List<VulnSoftwareRow>());
            await query($"select {Counts} from (select cve, severity, exploited, overdue, epss, bool_and(conditional) conditional, count(*) filter (where not conditional) n from vuln_slice group by 1, 2, 3, 4, 5) x", r => { total = Read(r, 0); return Task.CompletedTask; });
            await query($"select agent_id, {Counts} from (select agent_id, cve, severity, exploited, overdue, epss, bool_and(conditional) conditional, count(*) filter (where not conditional) n from vuln_slice group by 1, 2, 3, 4, 5, 6) x group by 1", r => { devices.Add(new(r.GetGuid(0), Read(r, 1))); return Task.CompletedTask; });
            await query($"""
                select x.group_name, x.kind, p.publisher, p.versions, p.devices, {Counts}
                  from (select group_name, kind, cve, severity, exploited, overdue, epss, bool_and(conditional) conditional, count(*) filter (where not conditional) n from vuln_slice group by 1, 2, 3, 4, 5, 6, 7) x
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
            await query($"select program_id, {Counts} from (select *, case when conditional then 0 else 1 end n from vuln_slice) x group by 1", r => { map[r.GetInt64(0)] = Read(r, 1); return Task.CompletedTask; });
            return map;
        }, ct);
        var ids = counts.Keys.ToArray();
        return (await db.VulnPrograms.AsNoTracking().Where(p => ids.Contains(p.Id) && (group == null || p.Group == group)).ToListAsync(ct)).Select(p => new VulnProgramRow(p, counts[p.Id])).ToList();
    }

    /// <summary>Alle Funde eines Geräts, die mitzählen. Gefiltert wird danach im Speicher, damit sich gefilterte und gesamte Zahlen vergleichen lassen.</summary>
    public static async Task<(List<VulnProgramEntity> Programs, List<VulnHit> Hits)> DeviceAsync(BastionDbContext db, Guid agent, bool unfixed, CancellationToken ct)
    {
        var hits = await SliceAsync(db, [agent], new VulnFilter(Unfixed: unfixed), async query =>
        {
            var list = new List<VulnHit>();
            await query("select program_id, cve, severity, exploited, overdue, conditional, epss from vuln_slice", r => { list.Add(new(r.GetInt64(0), r.GetInt64(1), r.GetInt16(2), r.GetBoolean(3), r.GetBoolean(4), r.GetBoolean(5), r.IsDBNull(6) ? null : r.GetFloat(6))); return Task.CompletedTask; });
            return list;
        }, ct);
        var ids = hits.Select(h => h.Program).Distinct().ToArray();
        return (await db.VulnPrograms.AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct), hits);
    }

    /// <summary>Trifft die Suche das Programm selbst? Nach Name, Hersteller, Pfad oder Paket.</summary>
    internal static bool Matches(VulnProgramEntity p, string query)
        => new[] { p.Name, p.Publisher, p.Path, p.Places, p.Packages, p.Version }.Any(t => t?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);

    /// <summary>Filter am Gerät: welche Funde bleiben.</summary>
    /// <param name="update">true: Programme, die sich über Bastion aktualisieren lassen, false: die anderen.</param>
    internal static List<VulnHit> Pick(IReadOnlyList<VulnProgramEntity> programs, IEnumerable<VulnHit> hits, VulnFilter filter, Picked update, Func<long, bool> fixable)
    {
        var query = filter.Query?.Trim() ?? "";
        // „2025-80“ kann eine angefangene CVE sein, aber auch in einem Pfad stehen.
        var cves = CveId.Range(query);
        var named = programs.Where(p => query.Length == 0 || Matches(p, query)).Select(p => p.Id).ToHashSet();
        var allowed = programs.Where(p => filter.Kind.Fits(p.Kind is "portable" or "setup" ? p.Kind : "installed") && update.Fits(fixable(p.Id) ? "true" : "false")).Select(p => p.Id).ToHashSet();
        return hits.Where(h => allowed.Contains(h.Program) && filter.Severity.Fits(VulnFilter.LevelsOf(h.Severity, h.Exploited, h.Conditional)) && filter.FitsEpss(h.Epss)
            && (named.Contains(h.Program) || cves?.Any(r => h.Cve >= r.From && h.Cve < r.To) == true)).ToList();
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
