using Bastion.Server.Data;
using Bastion.Server.Recent;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Infrastructure;

/// <summary>
/// Programme, Dienste und Rollen über viele Geräte (ab 0.56.0). Gruppiert, gefiltert und geblättert wird in der Datenbank,
/// weil dabei schnell Tausende Einträge zusammenkommen. Es zählen nur die übergebenen Geräte, also die, die der Benutzer sehen darf.
/// </summary>
public sealed class InfraGroups(BastionDbContext db)
{
    public const int MaxPerPage = 10_000, MaxDevices = 5_000;

    /// <param name="Key">Mit <paramref name="Sub"/> der Schlüssel für <see cref="DevicesAsync"/>.</param>
    /// <param name="Sub">Software: Publisher. Rollen: übergeordnete Rolle.</param>
    /// <param name="Kind">Rollen: role, roleservice oder feature.</param>
    /// <param name="Extra">Software: Zahl der Versionen. Dienste: Geräte, auf denen der Dienst läuft.</param>
    /// <param name="Total">Einträge insgesamt, über alle Seiten.</param>
    public sealed record Group(string Key, string Title, string Sub, string Kind, int Extra, int Devices, int Total);

    /// <param name="Text">Software: Version. Dienste: Status.</param>
    /// <param name="More">Software: Installationsdatum. Dienste: Starttyp.</param>
    public sealed record Entry(Guid Id, string Text, string More);

    /// <param name="Columns">Gewählte Werte je Spalte (title, sub, kind, extra, devices), ab 0.68.8. Ein leerer Wert heißt „ohne Angabe“, „!“ davor schließt aus.</param>
    public sealed record Filter(string? Search = null, string? Sub = null, string? Sort = null, bool Descending = false, int Page = 1, int PerPage = 50,
        IReadOnlyDictionary<string, string[]>? Columns = null);

    /// <summary>So nennt der Browser im Spaltenkopf einen Eintrag ohne Angabe.</summary>
    private const string Empty = "(leer)";

    public sealed record Value(string Text, int Count);

    // Spalten der Übersicht mit ihrem Ausdruck; {5} bis {9} sind die eingeschlossenen Werte in dieser Reihenfolge, {10} bis {14} die ausgeschlossenen.
    private static readonly (string Key, string Sql)[] Filterable =
        [("title", "g.\"Title\""), ("sub", "g.\"Sub\""), ("kind", "g.\"Kind\""), ("extra", "g.\"Extra\"::text"), ("devices", "g.\"Devices\"::text")];

    // {0} = Geräte. Jede Quelle liefert id, key, title, sub, kind, text und more.
    private const string Software = """
        SELECT a.id, btrim(p->>'name') AS key, btrim(p->>'name') AS title, coalesce(btrim(p->>'publisher'), '') AS sub, '' AS kind,
               coalesce(btrim(p->>'version'), '') AS text, coalesce(p->>'installed', '') AS more
          FROM agents a CROSS JOIN LATERAL jsonb_path_query(a.software_json, '$[*]') p
         WHERE a.id = ANY({0}) AND jsonb_typeof(p) = 'object' AND btrim(p->>'name') <> ''
        """;

    // Dienste je Anmeldung heißen unter Windows „Name_1a2b3“, mit derselben Endung auch im Anzeigenamen. Ohne sie zählt jeder nur einmal.
    private const string Services = """
        SELECT a.id, left(p->>'name', length(p->>'name') - e.n) AS key, left(d.title, length(d.title) - e.n) AS title, '' AS sub, '' AS kind,
               coalesce(p->>'status', '') AS text, coalesce(p->>'startType', '') AS more
          FROM agents a CROSS JOIN LATERAL jsonb_path_query(a.services_json, '$[*]') p
         CROSS JOIN LATERAL (SELECT coalesce(nullif(btrim(p->>'displayName'), ''), p->>'name') AS title) d
         CROSS JOIN LATERAL (SELECT substring(p->>'name' from '.(_[0-9a-f]{{4,8}})$') AS tail) t
         CROSS JOIN LATERAL (SELECT CASE WHEN t.tail IS NOT NULL AND right(d.title, length(t.tail)) = t.tail AND length(d.title) > length(t.tail) THEN length(t.tail) ELSE 0 END AS n) e
         WHERE a.id = ANY({0}) AND jsonb_typeof(p) = 'object' AND btrim(p->>'name') <> ''
        """;

    private const string Roles = """
        SELECT a.id, p->>'name' AS key, coalesce(nullif(btrim(p->>'displayName'), ''), p->>'name') AS title,
               coalesce((SELECT o->>'displayName' FROM jsonb_path_query(a.roles_json, '$[*]') o WHERE o->>'name' = p->>'parent' LIMIT 1), p->>'parent', '') AS sub,
               coalesce(p->>'type', '') AS kind, '' AS text, '' AS more
          FROM agents a CROSS JOIN LATERAL jsonb_path_query(a.roles_json, '$[*]') p
         WHERE a.id = ANY({0}) AND jsonb_typeof(p) = 'object' AND btrim(p->>'name') <> ''
        """;

    private static string SourceOf(string section) => section switch
    {
        "software" => Software, "services" => Services, "roles" => Roles,
        _ => throw new ArgumentOutOfRangeException(nameof(section), section, null),
    };

    // Dasselbe Programm verschiedener Publisher sind zwei Einträge. Bei Rollen ist „sub“ nur eine Angabe dazu.
    private static string GroupKey(string section) => section == "software" ? "lower(key), lower(sub)" : "lower(key)";

    public async Task<IReadOnlyList<Group>> ListAsync(string section, Guid[] devices, Filter filter, CancellationToken ct)
    {
        var per = Math.Clamp(filter.PerPage, 1, MaxPerPage);
        var skip = Math.Max(0, Math.Min(filter.Page, 1_000_000) - 1L) * per;
        var direction = filter.Descending ? "DESC" : "ASC";
        var order = filter.Sort switch
        {
            "sub" => $"lower(g.\"Sub\") {direction}, ",
            "kind" => $"g.\"Kind\" {direction}, ",
            "extra" => $"g.\"Extra\" {direction}, ",
            "devices" => $"g.\"Devices\" {direction}, ",
            _ => $"lower(g.\"Title\") {direction}, ",
        };
        // Werte gehen nur als Parameter hinein; zusammengesetzt sind allein die festen Bausteine.
        var sql = $"""
            SELECT g.*, (count(*) OVER ())::int AS "Total" FROM ({GroupSql(section)}) g
             WHERE {ColumnSql(null)} ORDER BY {order}lower(g."Title"), g."Key", g."Sub" LIMIT {"{3}"} OFFSET {"{4}"}
            """;
        return await db.Database.SqlQueryRaw<Group>(sql, Arguments(section, devices, filter, per, skip)).ToListAsync(ct);
    }

    /// <summary>Werte einer Spalte mit Anzahl, unter allen Filtern außer dem der Spalte selbst.</summary>
    public async Task<IReadOnlyList<Value>> ValuesAsync(string section, Guid[] devices, string column, Filter filter, CancellationToken ct)
    {
        var expression = Filterable.First(c => c.Key == column).Sql;
        var sql = $"""
            SELECT {expression} AS "Text", count(*)::int AS "Count" FROM ({GroupSql(section)}) g
             WHERE {ColumnSql(column)} GROUP BY 1 ORDER BY 2 DESC, 1 LIMIT {"{3}"} OFFSET {"{4}"}
            """;
        return await db.Database.SqlQueryRaw<Value>(sql, Arguments(section, devices, filter, MaxPerPage, 0)).ToListAsync(ct);
    }

    public static bool CanFilter(string? column) => Filterable.Any(c => c.Key == column);

    /// <summary>Filter der Spalten; die übersprungene wird nur auf ihren Parameter geprüft, damit alle Platzhalter vorkommen.</summary>
    private static string ColumnSql(string? except)
        => string.Join(" AND ", Filterable.Select((c, i) => $"(cardinality({{{i + 5}}}) = 0 OR {(c.Key == except ? "true" : $"{c.Sql} = ANY({{{i + 5}}})")}) AND (cardinality({{{i + 10}}}) = 0 OR {(c.Key == except ? "true" : $"{c.Sql} <> ALL({{{i + 10}}})")})"));

    private static object[] Arguments(string section, Guid[] devices, Filter filter, int per, long skip)
    {
        // Bei Rollen ist „sub“ die Art aus der Auswahlliste, sonst ein Suchtext.
        var sub = section == "roles" ? "" : filter.Sub?.Trim() ?? "";
        var kinds = Picked.Parse(section == "roles" ? filter.Sub : null);
        var columns = Filterable.Select(c => Picked.Parse(filter.Columns?.GetValueOrDefault(c.Key)).Select(v => v == Empty ? "" : v)).ToList();
        return [devices, Like(filter.Search), sub.Length == 0 ? sub : Like(sub), per, skip, .. columns.Select(c => c.In), .. columns.Select(c => c.Out), kinds.In, kinds.Out];
    }

    private static string GroupSql(string section)
    {
        var extra = section == "software" ? "count(DISTINCT text)" : "count(DISTINCT id) FILTER (WHERE text = 'running')";
        return $"""
                SELECT min(key) AS "Key", mode() WITHIN GROUP (ORDER BY title) AS "Title", mode() WITHIN GROUP (ORDER BY sub) AS "Sub", min(kind) AS "Kind",
                       ({extra})::int AS "Extra", count(DISTINCT id)::int AS "Devices"
                  FROM ({SourceOf(section)}) i
                 GROUP BY {GroupKey(section)}
                HAVING bool_or(title ILIKE {"{1}"} OR key ILIKE {"{1}"}) AND ({"{2}"} = '' OR min(sub) ILIKE {"{2}"})
                   AND (cardinality({"{15}"}) = 0 OR min(kind) = ANY({"{15}"})) AND min(kind) <> ALL({"{16}"})
            """;
    }

    /// <summary>Geräte mit diesem Eintrag. Ein Gerät steht mehrfach da, wenn es mehrere Versionen hat.</summary>
    /// <param name="sub">Hersteller des Programms, null = egal welcher.</param>
    public async Task<IReadOnlyList<Entry>> DevicesAsync(string section, Guid[] devices, string key, string? sub, CancellationToken ct)
    {
        var sql = $"""
            SELECT id AS "Id", text AS "Text", max(more) AS "More" FROM ({SourceOf(section)}) i
             WHERE lower(key) = lower({"{1}"}){(section == "software" && sub is not null ? " AND lower(sub) = lower({2})" : "")}
             GROUP BY id, text ORDER BY id LIMIT {MaxDevices}
            """;
        return await db.Database.SqlQueryRaw<Entry>(sql, devices, key, sub ?? "").ToListAsync(ct);
    }

    public sealed record Found(Guid Id, string Key, string Title, string Sub, string Text, int Total);

    /// <summary>Einzelne Einträge für die Suche über das ganze Inventar (ab 0.71.0), einer je Gerät und Version.</summary>
    /// <param name="atDevice">Für jedes Wort die Geräte, deren Name, Kunde oder Standort es schon enthält.</param>
    public async Task<IReadOnlyList<Found>> SearchAsync(string section, Guid[] devices, string[] words, Guid[][] atDevice, int limit, CancellationToken ct)
    {
        var sql = $"""
            SELECT i.id AS "Id", i.key AS "Key", i.title AS "Title", i.sub AS "Sub", i.text AS "Text", (count(*) OVER ())::int AS "Total"
              FROM (SELECT DISTINCT id, key, title, sub, {(section == "software" ? "text" : "'' AS text")} FROM ({SourceOf(section)}) x) i
             WHERE {WordSql(words.Length, 2, "concat_ws(chr(10), i.title, i.key, i.sub, i.text)", "i.id")}
             ORDER BY lower(i.title), i.id LIMIT {"{1}"}
            """;
        return await db.Database.SqlQueryRaw<Found>(sql, [devices, limit, .. words.Select(Like), .. atDevice]).ToListAsync(ct);
    }

    /// <summary>Jedes Wort steht am Eintrag oder am Gerät, mindestens eines am Eintrag. Ab {first} kommen erst alle Muster, dann alle Gerätelisten.</summary>
    internal static string WordSql(int count, int first, string hay, string device)
    {
        var here = Enumerable.Range(first, count).Select(i => $"{hay} ILIKE {{{i}}}").ToList();
        return $"({string.Join(" OR ", here)}) AND {string.Join(" AND ", here.Select((h, i) => $"({h} OR {device} = ANY({{{first + count + i}}}))"))}";
    }

    /// <summary>Muster für ILIKE, in dem Eingaben wie % und _ nur für sich selbst stehen.</summary>
    internal static string Like(string? text) => $"%{(text ?? "").Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
}
