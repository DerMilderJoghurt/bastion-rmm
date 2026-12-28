using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.LocalGroups;
using Bastion.Server.Search;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Infrastructure;

/// <summary>
/// Suche über alle Bereiche des Inventars und alle Geräte (ab 0.71.0). Jedes Wort muss passen, egal in welcher Reihenfolge: am Eintrag selbst oder an
/// Gerät, Kunde und Standort. Mindestens ein Wort muss am Eintrag stehen, sonst brächte ein Gerätename alles, was es auf dem Gerät gibt.
/// Durchsucht wird nur, was die Bereiche selbst zeigen, je Kunde mit demselben Recht. Kennwörter und BitLocker-Schlüssel sind nie dabei.
/// </summary>
public sealed class InfraSearch(BastionDbContext db, InfraDevices devices, InfraGroups groups, AgentConnectionTracker tracker, IOptions<BastionOptions> options)
{
    /// <summary>Treffer je Bereich auf der Seite und im Export.</summary>
    public const int PerSection = 300, PerExport = 10_000;
    public const int MinLength = 2;

    public sealed record Device(string Name, string? Customer, string? Site, bool Online, bool Server);
    public sealed record Fact(string Name, string Value, bool Mono = false);
    /// <param name="Where">Angabe, in der ein Wort steht, wenn es nicht schon im Titel steht.</param>
    /// <param name="Values">Nur bei Bereichen mit Spalten aus <see cref="SystemAreas"/>.</param>
    /// <param name="Key">Für die Einzelheiten von Software, Diensten und Rollen.</param>
    public sealed record Hit(Guid Id, string Title, string? Where, IReadOnlyList<Fact>? Facts = null, IReadOnlyDictionary<string, object>? Values = null, string? Key = null, string? Sub = null, string? Text = null);
    public sealed record Group(string Key, string Title, string Icon, int Total, IReadOnlyList<Hit> Hits, IEnumerable<object>? Columns = null);
    public sealed record Result(IReadOnlyDictionary<Guid, Device> Devices, IReadOnlyList<Group> Groups);

    /// <summary>Was die Bereiche mit eigener Form anzeigen: Schlüssel, Name und ob es ein Zeitpunkt ist. Die erste Angabe ist der Titel.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Key, string Name, string Type)[]> Labels = new Dictionary<string, (string, string, string)[]>
    {
        ["hardware"] = [("model", "Modell", ""), ("manufacturer", "Hersteller", ""), ("serial", "Seriennummer", "mono"), ("os", "Betriebssystem", ""), ("osFeature", "Funktionsupdate", ""), ("osBuild", "Build", "mono"), ("cpu", "Prozessor", ""), ("gpu", "Grafikkarte", ""), ("class", "Geräteklasse", ""), ("virtual", "Virtualisierung", "")],
        ["age"] = [("state", "Einschätzung", ""), ("age", "Alter in Jahren", "num"), ("year", "Baujahr um", ""), ("cpu", "Prozessor", ""), ("model", "Modell", ""), ("bios", "BIOS-Datum", "day"), ("source", "Geschätzt aus", ""), ("serial", "Seriennummer", "mono")],
        ["support"] = [("os", "Betriebssystem", ""), ("release", "Ausgabe", ""), ("state", "Updates", ""), ("end", "Ende", "day"), ("newer", "Neue Version", ""), ("text", "Hinweis", "")],
        ["bitlocker"] = [("drive", "Laufwerke", ""), ("protection", "Schutz", ""), ("method", "Verschlüsselung", ""), ("key", "Schlüssel", ""), ("note", "Hinweis", "")],
        ["passwords"] = [("account", "Konto", ""), ("state", "Zustand", ""), ("note", "Hinweis", ""), ("changed", "Letzter Wechsel", "date")],
        ["network"] = [("ip", "IP-Adresse", "mono"), ("mac", "MAC-Adresse", "mono"), ("gateway", "Gateway", "mono"), ("dns", "DNS-Server", "mono"), ("publicIp", "Öffentliche IP", "mono"), ("domain", "Domäne", "")],
        ["certificates"] = [("subject", "Ausgestellt für", ""), ("names", "Weitere Namen", ""), ("issuer", "Aussteller", ""), ("from", "Gültig ab", "date"), ("expires", "Läuft ab", "date"), ("state", "Zustand", ""), ("uses", "Benutzt von", ""), ("thumbprint", "Fingerabdruck", "mono"), ("store", "Speicherort", "mono")],
        ["shares"] = [("share", "Freigabe", ""), ("path", "Ordner", "mono"), ("type", "Art", ""), ("description", "Beschreibung", "")],
        ["printers"] = [("printer", "Drucker", ""), ("driver", "Treiber", ""), ("address", "Adresse", "mono"), ("port", "Anschluss", "mono"), ("shareName", "Freigegeben als", ""), ("status", "Status", ""), ("location", "Standort", ""), ("comment", "Kommentar", "")],
        ["rustdesk"] = [("id", "RustDesk-ID", "mono"), ("access", "Zugriff", ""), ("state", "Stand", ""), ("version", "Version", "mono")],
    };

    /// <summary>Spalten je Bereich, die auf der Seite stehen. Die versteckten sind nur für Aktionen da und zählen nicht.</summary>
    private static readonly string VisibleJson = JsonSerializer.Serialize(SystemAreas.All.ToDictionary(a => a.Kind, a => a.Columns.Where(c => c.Type != "hidden").Select(c => c.Key)));

    private sealed record Place(Guid Id, string Name, string? System, string? Customer, Guid? CustomerId, string? Site, bool Online, bool Server)
    {
        public bool Has(string word) => SearchWords.Has(Name, word) || SearchWords.Has(System, word) || SearchWords.Has(Customer, word) || SearchWords.Has(Site, word);
    }

    /// <param name="only">Nur diese Bereiche, dann auch ohne die passenden Geräte selbst.</param>
    public async Task<Result> FindAsync(EffectiveAccess access, string text, int per, CancellationToken ct, Func<string, bool>? only = null)
    {
        var words = SearchWords.Split(CleanText.Of(text) ?? "");
        if (words.Length == 0 || words.All(w => w.Length < MinLength)) return new(new Dictionary<Guid, Device>(), []);
        var sections = InfraSection.All.Where(s => s.Allowed(access) && only?.Invoke(s.Key) != false).ToList();
        if (sections.Count == 0) return new(new Dictionary<Guid, Device>(), []);

        // Viele Bereiche haben dasselbe Recht, dann sind es auch dieselben Geräte.
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var byRight = new Dictionary<string, Dictionary<Guid, Place>>();
        foreach (var section in sections.DistinctBy(s => s.Permission))
            byRight[section.Permission] = (await InfraDevices.Query(db, access, section, new()).Select(a => new { a.Id, a.Hostname, a.SystemHostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Site = a.Site == null ? null : a.Site.Name, a.LastSeenUtc, Type = a.DeviceTypeOverride ?? a.DeviceType }).ToListAsync(ct))
                .ToDictionary(a => a.Id, a => new Place(a.Id, a.Hostname, a.SystemHostname, a.Customer, a.CustomerId, a.Site, tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff, AgentEntity.IsServerLike(AgentEntity.Normalize(a.Type))));

        var found = new List<Group>();
        var places = byRight.Values.SelectMany(p => p).DistinctBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value);
        var named = places.Values.Where(p => words.All(p.Has)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (named.Count > 0 && only is null) found.Add(new("devices", "Geräte", "M3 4h18v12H3zM8 20h8M12 16v4", named.Count, [.. named.Take(per).Select(p => new Hit(p.Id, p.Name, null))]));

        var areas = await AreasAsync(sections.Where(s => s.Area is not null).ToList(), byRight, words, per, ct);
        foreach (var section in sections)
        {
            var known = byRight[section.Permission];
            var group = section.Area is not null ? areas.GetValueOrDefault(section.Key)
                : section.Grouped ? await GroupedAsync(section, known, words, per, ct)
                : section.Key == "groups" ? await LocalGroupsAsync(section, known, words, per, ct)
                : await RowsAsync(access, section, known, words, per, ct);
            if (group is { Total: > 0 }) found.Add(group);
        }
        var used = found.SelectMany(g => g.Hits).Select(h => h.Id).Distinct().ToDictionary(id => id, id => { var p = places[id]; return new Device(p.Name, p.Customer, p.Site, p.Online, p.Server); });
        return new(used, found);
    }

    /// <summary>Für jedes Wort die Geräte, an denen es schon steht.</summary>
    private static Guid[][] AtDevice(Dictionary<Guid, Place> known, string[] words) => [.. words.Select(w => known.Values.Where(p => p.Has(w)).Select(p => p.Id).ToArray())];

    internal static bool Matches(string[] words, Func<string, bool> device, IEnumerable<string> texts)
    {
        var list = texts as IReadOnlyCollection<string> ?? texts.ToList();
        var here = false;
        foreach (var word in words)
            if (list.Any(t => SearchWords.Has(t, word))) here = true;
            else if (!device(word)) return false;
        return here;
    }

    internal static string? WhereOf(string[] words, string title, IEnumerable<Fact> facts)
    {
        foreach (var word in words.Where(w => !SearchWords.Has(title, w)))
            if (facts.FirstOrDefault(f => SearchWords.Has(f.Value, word)) is { } fact) return $"{fact.Name}: {SearchWords.Snippet(fact.Value, word)}";
        return null;
    }

    // ---- Bereiche aus SystemAreas, alle in einer Abfrage ----
    private sealed record AreaHit(Guid Id, string Kind, string Json, int Total);

    private async Task<Dictionary<string, Group>> AreasAsync(List<InfraSection> sections, Dictionary<string, Dictionary<Guid, Place>> byRight, string[] words, int per, CancellationToken ct)
    {
        var result = new Dictionary<string, Group>();
        foreach (var same in sections.GroupBy(s => s.Permission))
        {
            var known = byRight[same.Key];
            // Erst grob über den ganzen Stand, dann genau über die sichtbaren Werte jeder Zeile.
            object[] arguments = [known.Keys.ToArray(), same.Select(s => s.Area!.Kind).ToArray(), VisibleJson, words.Select(w => InfraGroups.Like(w.Replace("\\", "\\\\").Replace("\"", "\\\""))).ToArray(), per,
                .. words.Select(InfraGroups.Like), .. AtDevice(known, words)];
            // Zusammengesetzt sind nur feste Bausteine und Platzhalter, die Wörter selbst gehen als Parameter hinein.
            var sql = $$"""
                SELECT h."Id", h."Kind", h."Json", h."Total" FROM (
                    SELECT s.agent_id AS "Id", s.kind AS "Kind", e.row::text AS "Json", (count(*) OVER (PARTITION BY s.kind))::int AS "Total", row_number() OVER (PARTITION BY s.kind ORDER BY s.agent_id, e.nr) AS nr
                      FROM (SELECT * FROM agent_snapshots WHERE agent_id = ANY({0}) AND kind = ANY({1}) AND data_json::text ILIKE ANY({3}) AND jsonb_typeof(data_json) = 'array') s
                     CROSS JOIN LATERAL jsonb_array_elements(s.data_json) WITH ORDINALITY e(row, nr)
                     CROSS JOIN LATERAL (SELECT string_agg(v.value #>> ARRAY[]::text[], chr(10)) AS hay FROM jsonb_each(CASE WHEN jsonb_typeof(e.row) = 'object' THEN e.row ELSE jsonb_build_object() END) v
                                          WHERE jsonb_typeof(v.value) = 'string' AND jsonb_exists({2}::jsonb -> s.kind, v.key)) t
                     WHERE {{InfraGroups.WordSql(words.Length, 5, "t.hay", "s.agent_id")}}) h
                 WHERE h.nr <= {4} ORDER BY h."Kind", h.nr
                """;
            var rows = await db.Database.SqlQueryRaw<AreaHit>(sql, arguments).ToListAsync(ct);
            foreach (var kind in rows.GroupBy(r => r.Kind))
            {
                var section = same.First(s => s.Area!.Kind == kind.Key);
                var columns = section.Area!.Columns.Where(c => c.Type != "hidden").ToList();
                result[section.Key] = new(section.Key, section.Title, section.Icon, kind.First().Total, [.. kind.Select(r =>
                {
                    var values = AreaRows.Short(kind.Key, AreaRows.Read($"[{r.Json}]").First());
                    var facts = columns.Where(c => values.GetValueOrDefault(c.Key) is string).Select(c => new Fact(c.Title, (string)values[c.Key])).ToList();
                    var title = values.GetValueOrDefault("title") as string ?? facts.FirstOrDefault()?.Value ?? "";
                    return new Hit(r.Id, title, WhereOf(words, title, facts), Values: values.Where(v => v.Key is SystemAreas.Tone or "more" || columns.Any(c => c.Key == v.Key)).ToDictionary());
                })], columns.Select(SystemMenu.Column));
            }
        }
        return result;
    }

    // ---- Software, Dienste, Rollen ----
    private async Task<Group?> GroupedAsync(InfraSection section, Dictionary<Guid, Place> known, string[] words, int per, CancellationToken ct)
    {
        var rows = await groups.SearchAsync(section.Key, [.. known.Keys], words, AtDevice(known, words), per, ct);
        if (rows.Count == 0) return null;
        return new(section.Key, section.Title, section.Icon, rows[0].Total, [.. rows.Select(r =>
        {
            Fact[] facts = section.Key switch
            {
                "software" => [new("Publisher", r.Sub), new("Version", r.Text)], "services" => [new("Dienstname", r.Key)], _ => [new("Gehört zu", r.Sub), new("Name", r.Key)],
            };
            return new Hit(r.Id, r.Title, WhereOf(words, r.Title, facts) ?? (section.Key == "software" && r.Text.Length > 0 ? $"Version: {r.Text}" : null), Key: r.Key, Sub: r.Sub, Text: r.Text);
        })]);
    }

    // ---- Bereiche mit eigener Form ----
    private async Task<Group?> RowsAsync(EffectiveAccess access, InfraSection section, Dictionary<Guid, Place> known, string[] words, int per, CancellationToken ct)
    {
        if (!Labels.TryGetValue(section.Key, out var labels)) return null;
        var (rows, _) = await devices.RowsAsync(access, section, new(), ct);
        var hits = rows.Select(r => (r.Id, Facts: FactsOf(labels, r.Values))).Where(r => r.Facts.Count > 0 && known.TryGetValue(r.Id, out var place) && Matches(words, place.Has, r.Facts.Select(f => f.Value))).ToList();
        return new(section.Key, section.Title, section.Icon, hits.Count, [.. hits.Take(per).Select(h => new Hit(h.Id, h.Facts[0].Value, WhereOf(words, h.Facts[0].Value, h.Facts), h.Facts))]);
    }

    internal static List<Fact> FactsOf((string Key, string Name, string Type)[] labels, IReadOnlyDictionary<string, object> values)
        => [.. labels.Where(l => values.GetValueOrDefault(l.Key) is not null).Select(l => new Fact(l.Name, l.Type is "date" or "day" && values[l.Key] is long ms
            ? TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), TimeZoneInfo.Local).ToString(l.Type == "day" ? "dd.MM.yyyy" : "dd.MM.yyyy HH:mm") : values[l.Key].ToString() ?? "", l.Type == "mono")).Where(f => f.Value.Length > 0)];

    // ---- Lokale Gruppen mit ihren Mitgliedern ----
    private async Task<Group?> LocalGroupsAsync(InfraSection section, Dictionary<Guid, Place> known, string[] words, int per, CancellationToken ct)
    {
        var ids = known.Keys.ToArray();
        var states = await db.LocalGroupStates.AsNoTracking().Where(s => s.GroupsJson != null && ids.Contains(s.AgentId)).ToListAsync(ct);
        var hits = states.SelectMany(s => LocalGroupService.Groups(s).Select(g => (s.AgentId, Title: LocalGroupService.Title(g), Facts: (List<Fact>)[new("Gruppe", LocalGroupService.Title(g)), .. g.Members.Count > 0 ? [new Fact("Mitglieder", string.Join('\n', g.Members.Select(m => m.Name ?? m.Sid)))] : Array.Empty<Fact>(), .. string.IsNullOrEmpty(g.Comment) ? [] : new Fact[] { new("Beschreibung", g.Comment) }])))
            .Where(h => Matches(words, known[h.AgentId].Has, h.Facts.Select(f => f.Value))).ToList();
        return new(section.Key, section.Title, section.Icon, hits.Count, [.. hits.Take(per).Select(h => new Hit(h.AgentId, h.Title, WhereOf(words, h.Title, h.Facts), h.Facts))]);
    }
}
