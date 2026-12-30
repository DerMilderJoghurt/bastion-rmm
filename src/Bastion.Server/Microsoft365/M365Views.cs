using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Microsoft365;

/// <summary>Ein Bereich in einer Zeile: für die Übersicht, den Kunden und die API.</summary>
/// <param name="Number">Die Zahl dazu, null = nicht bekannt.</param>
/// <param name="Unit">„%“, „bytes“ oder leer.</param>
/// <param name="Text">Was auffällt, sonst was dazugehört.</param>
/// <param name="Tone">bad, warn, ok oder leer.</param>
/// <param name="At">Stand der Angaben. Leer = noch nie gelesen.</param>
/// <param name="Problem">Warum das letzte Lesen nicht ging.</param>
public sealed record M365Tile([property: AsIs] string Key, string Title, double? Number, [property: AsIs] string Unit, string Text, [property: AsIs] string Tone, DateTimeOffset? At, string? Problem);

/// <summary>Macht aus dem, was in der Datenbank steht, was die Seiten und die API zeigen.</summary>
public static class M365Views
{
    private static string N(double n) => n.ToString("#,0.#", System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
    private static string Some(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{N(n)} {many}";

    /// <param name="match">Nur für die Geräte, null = ohne Vergleich mit den Agents.</param>
    public static M365Tile Tile(string area, M365AreaEntity? row, M365Match? match, DateTimeOffset now)
    {
        var (number, unit, text, tone) = row?.AtUtc is null ? (null, "", row?.Problem is null ? "Noch nicht gelesen" : "Nicht lesbar", "") : Of(area, row.DataJson, match, now);
        // Hat Microsoft das Wichtigste verweigert, ist „Keine Störung“ oder „0 Postfächer“ keine Auskunft.
        if (row?.AtUtc is not null && tone is "" or "ok" && Core(area) is { } right && M365Areas.Read<M365Plain>(row!.DataJson).Closed.TryGetValue(right, out var why) && !(area == M365Areas.Security && M365Areas.Read<M365Security>(row.DataJson).Mfa is not null))
            (number, unit, text, tone) = (null, "", why == "right" ? "Das Recht dafür fehlt noch" : "Microsoft gibt das nicht heraus", "");
        return new(area, M365Areas.Title(area), number, unit, text, tone, row?.AtUtc, row?.Problem);
    }

    private static string? Core(string area) => area switch { M365Areas.Security => M365Reader.ScoreRight, M365Areas.Mailboxes or M365Areas.Storage => M365Reader.ReportRight, M365Areas.Health => M365Reader.HealthRight, _ => null };

    /// <summary>Warum in einem Bereich etwas fehlt, wenn es an den Rechten der Anwendung liegt.</summary>
    internal static string? RightsNote(IReadOnlyDictionary<string, string> closed, DateTimeOffset connected, DateTimeOffset now)
    {
        var rights = string.Join(", ", closed.Where(c => c.Value == "right").Select(c => c.Key).Order(StringComparer.Ordinal));
        return rights.Length == 0 ? null : now - connected < M365Tenants.Settling ? $"Microsoft hat diese Rechte noch nicht freigeschaltet: {rights}. Nach dem Verbinden dauert das meist ein paar Minuten, Bastion liest dann von selbst noch einmal."
            : $"Der Anwendung fehlen bei Microsoft diese Rechte: {rights}. Deshalb ist hier nicht alles zu sehen. Lies jetzt neu, und hilft das nicht, verbinde dieses Microsoft 365 neu.";
    }

    private static (double? Number, string Unit, string Text, string Tone) Of(string area, string json, M365Match? match, DateTimeOffset now)
    {
        switch (area)
        {
            case M365Areas.Users:
            {
                var d = M365Areas.Read<M365Users>(json);
                int guests = d.Users.Count(u => u.Guest), blocked = d.Users.Count(u => u is { Guest: false, Enabled: false });
                return (d.Users.Count(u => u is { Guest: false, Enabled: true }), "", $"{Some(guests, "Gast", "Gäste")}, {N(blocked)} gesperrt", "");
            }
            case M365Areas.Security:
            {
                var d = M365Areas.Read<M365Security>(json);
                var open = (d.Mfa ?? []).Where(m => m is { Enabled: true, Guest: false, Registered: false }).ToList();
                var (admins, risky) = (open.Count(m => m.Admin), (d.RiskyUsers ?? []).Count(u => u.Level is "medium" or "high"));
                var (text, tone) = admins > 0 ? (Some(admins, "Administrator ohne Mehrfaktor", "Administratoren ohne Mehrfaktor"), "bad") : risky > 0 ? (Some(risky, "gefährdetes Konto", "gefährdete Konten"), "bad")
                    : open.Count > 0 ? (Some(open.Count, "Benutzer ohne Mehrfaktor", "Benutzer ohne Mehrfaktor"), "warn") : d.Mfa is null ? ("Sicherheitsbewertung", "") : ("Alle haben Mehrfaktor", "ok");
                return (d.Score?.Percent, "%", text, tone);
            }
            case M365Areas.Licenses:
            {
                var d = M365Areas.Read<M365Licenses>(json);
                var paid = d.Skus.Where(s => !s.Gratis).ToList();
                var free = paid.Sum(s => s.Free);
                var states = d.Terms.Where(t => !M365Skus.Free(t.Part, t.Total)).Select(d.State).ToList();
                int locked = states.Count(s => s == "locked"), grace = states.Count(s => s == "grace");
                var (text, tone) = paid.Any(s => s.Over > 0) ? ("Mehr vergeben als gekauft", "bad") : locked > 0 ? (Some(locked, "Abo gesperrt", "Abos gesperrt"), "bad") : grace > 0 ? (Some(grace, "Abo in der Nachfrist", "Abos in der Nachfrist"), "warn")
                    : d.Idle.Count > 0 ? (Some(d.Idle.Count, "bezahlt für ein gesperrtes Konto", "bezahlt für gesperrte Konten"), "warn") : ($"{N(free)} frei", "");
                return (paid.Sum(s => s.Used), "", text, tone);
            }
            case M365Areas.Mailboxes:
            {
                var d = M365Areas.Read<M365Mailboxes>(json);
                int full = d.Boxes.Count(b => b.Percent >= 90), away = d.Forwards.Count(f => f is { External: true, Enabled: true });
                var (text, tone) = full > 0 ? (Some(full, "Postfach fast voll", "Postfächer fast voll"), d.Boxes.Any(b => b.Percent >= 98) ? "bad" : "warn") : away > 0 ? (Some(away, "Weiterleitung nach außen", "Weiterleitungen nach außen"), "warn")
                    : (Some(d.Boxes.Count(b => b.Kind == "shared"), "freigegebenes Postfach", "freigegebene Postfächer"), "");
                return (d.Boxes.Count, "", text, tone);
            }
            case M365Areas.Storage:
            {
                var d = M365Areas.Read<M365Storage>(json);
                int full = d.Drives.Count(x => x.Percent >= 90) + d.Sites.Count(x => x.Percent >= 90), alone = d.Teams.Count(t => t.Owners is { Count: 0 });
                var (text, tone) = full > 0 ? ($"{N(full)} fast voll", "warn") : alone > 0 ? (Some(alone, "Team ohne Besitzer", "Teams ohne Besitzer"), "warn") : (Some(d.Teams.Count, "Team", "Teams"), "");
                return (d.Drives.Sum(x => (double)x.Used) + d.Sites.Sum(x => (double)x.Used), "bytes", text, tone);
            }
            case M365Areas.Devices:
            {
                var d = M365Areas.Read<M365Devices>(json);
                int bad = d.Devices.Count(x => x.Compliance == "noncompliant"), missing = match is null ? 0 : d.Devices.Count(x => Lacks(x, match, now));
                var (text, tone) = missing > 0 ? (Some(missing, "PC ohne Agent", "PCs ohne Agent"), "warn") : bad > 0 ? ($"{N(bad)} gegen die Richtlinien", "warn") : ($"{N(d.Devices.Count(x => x.Pc))} PCs", "");
                return (d.Devices.Count, "", text, tone);
            }
            case M365Areas.Apps:
            {
                var d = M365Areas.Read<M365Apps>(json);
                var ends = d.Apps.Where(a => a.Enabled && a.Keys.Count > 0 && a.Keys.All(k => k.End is not null)).Select(a => a.Keys.Max(k => k.End!.Value)).Where(e => e > now.AddDays(-30)).ToList();
                int gone = ends.Count(e => e < now), soon = ends.Count(e => e >= now && e < now.AddDays(30));
                var (text, tone) = gone > 0 ? (Some(gone, "Schlüssel abgelaufen", "Schlüssel abgelaufen"), "bad") : soon > 0 ? (Some(soon, "Schlüssel läuft bald ab", "Schlüssel laufen bald ab"), "warn") : ($"{N(d.Apps.Count(a => a.Strong))} mit weitreichenden Rechten", "");
                return (d.Apps.Count, "", text, tone);
            }
            case M365Areas.Health:
            {
                var d = M365Areas.Read<M365Health>(json);
                var bad = d.Issues.Count(i => i.Incident && !new M365Service("", i.Status).Ok);
                return (bad, "", bad == 0 ? "Keine Störung" : "gerade bei Microsoft offen", bad == 0 ? "ok" : "warn");
            }
            default:
            {
                var d = M365Areas.Read<M365Domains>(json);
                var bad = d.Domains.Where(x => x.Mail).Count(x => new[] { x.Spf, x.Dkim, x.Dmarc }.Any(r => r is { State: "bad" }));
                return (d.Domains.Count, "", bad == 0 ? "SPF, DKIM und DMARC geprüft" : Some(bad, "Domain braucht einen Eintrag im DNS", "Domains brauchen einen Eintrag im DNS"), bad == 0 ? "" : "warn");
            }
        }
    }

    /// <summary>Ein PC der Firma, der in den letzten 30 Tagen da war, aber keinen Agent hat. Dieselbe Regel wie der Check „Agent fehlt“ ab Werk.</summary>
    public static bool Lacks(M365Device d, M365Match match, DateTimeOffset now) => d is { Pc: true, Enabled: true, Join: not "registered", Private: not true } && d.Seen >= now.AddDays(-30) && match.Find(d) is null;

    public static async Task<List<M365Tile>> TilesAsync(BastionDbContext db, Guid tenant, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.M365Areas.AsNoTracking().Where(a => a.TenantId == tenant).ToDictionaryAsync(a => a.Kind, ct);
        var match = rows.ContainsKey(M365Areas.Devices) ? await M365Match.LoadAsync(db, tenant, ct) : null;
        return [.. M365Areas.All.Select(a => Tile(a.Key, rows.GetValueOrDefault(a.Key), match, now))];
    }

    /// <summary>
    /// Alles aus einem Bereich, so wie Microsoft es nennt. Nur die Hinweise von Bastion sind übersetzt. Lizenzen stehen mit Namen da, Geräte mit ihrem Agent.
    /// </summary>
    public static async Task<JsonObject> AreaAsync(BastionDbContext db, M365TenantEntity t, string area, Func<Guid, bool> online, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.M365Areas.AsNoTracking().FirstOrDefaultAsync(a => a.TenantId == t.Id && a.Kind == area, ct);
        JsonObject data = row?.AtUtc is null ? [] : JsonNode.Parse(row.DataJson) as JsonObject ?? [];
        var notes = data["notes"] as JsonArray ?? [];
        data.Remove("notes");
        if (row?.AtUtc is not null && RightsNote(M365Areas.Read<M365Plain>(row.DataJson).Closed, t.ConnectedUtc, now) is { } lacking) notes.Insert(0, lacking);
        switch (area)
        {
            case M365Areas.Users:
                var names = M365Areas.Read<M365Licenses>(await db.M365Areas.AsNoTracking().Where(a => a.TenantId == t.Id && a.Kind == M365Areas.Licenses).Select(a => a.DataJson).FirstOrDefaultAsync(ct)).Skus.DistinctBy(s => s.Id).ToDictionary(s => s.Id, s => s.Name, StringComparer.OrdinalIgnoreCase);
                foreach (var u in Items(data, "users"))
                    if (u["skus"] is JsonArray skus) u["skus"] = new JsonArray([.. skus.Select(s => (string?)s).OfType<string>().Select(s => (JsonNode?)JsonValue.Create(names.GetValueOrDefault(s, s)))]);
                break;
            case M365Areas.Devices:
                var match = await M365Match.LoadAsync(db, t.Id, ct);
                foreach (var d in Items(data, "devices"))
                {
                    if (d.Deserialize<M365Device>(M365Areas.Json) is not { } device) continue;
                    if (match.Find(device) is { } agent) d["agent"] = new JsonObject { ["id"] = agent.Id, ["name"] = agent.Name, ["online"] = online(agent.Id) };
                    else d["lacks"] = Lacks(device, match, now);
                }
                break;
            case M365Areas.Licenses:
                var licenses = M365Areas.Read<M365Licenses>(row?.DataJson);
                foreach (var d in Items(data, "terms"))
                    if (d.Deserialize<M365Term>(M365Areas.Json) is { } term) d["state"] = licenses.State(term);
                break;
            case M365Areas.Domains:
                foreach (var d in Items(data, "domains"))
                    foreach (var key in new[] { "spf", "dkim", "dmarc" })
                        if (d[key] is JsonObject dns) dns["text"] = Texts.Say((string?)dns["text"]);
                break;
        }
        return new()
        {
            ["ok"] = true, ["area"] = area, ["title"] = Texts.Say(M365Areas.Title(area)), ["at"] = row?.AtUtc, ["tried"] = row?.TriedUtc, ["problem"] = row?.Problem is { } p ? Texts.Say(p) : null,
            ["notes"] = new JsonArray([.. notes.Select(n => (string?)n).OfType<string>().Select(n => (JsonNode?)JsonValue.Create(Texts.Say(n)))]), ["data"] = data,
        };
        static IEnumerable<JsonObject> Items(JsonObject data, string key) => (data[key] as JsonArray ?? []).OfType<JsonObject>();
    }

    /// <summary>Was auf der Seite und in der API von einem Microsoft 365 steht. Nie das Geheimnis.</summary>
    public static object Head(M365TenantEntity t, string? reading, bool demo = false) => new
    {
        id = t.Id, customerId = t.CustomerId, name = new Pages.Patching.IndexModel.Raw(t.Name), organization = new Pages.Patching.IndexModel.Raw(t.Organization), domain = new Pages.Patching.IndexModel.Raw(t.Domain), directory = new Pages.Patching.IndexModel.Raw(t.Directory),
        intervalHours = t.IntervalHours, exchange = t.Exchange, byHand = t.Service.Length == 0, connected = t.ConnectedUtc, connectedAs = new Pages.Patching.IndexModel.Raw(t.ConnectedAs), createdBy = new Pages.Patching.IndexModel.Raw(t.CreatedBy), until = t.SecretUntil?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        read = t.ReadUtc, error = t.Error, errorSince = t.ErrorSinceUtc, reading = reading is null ? null : reading.Length == 0 ? "Wartet …" : M365Areas.Title(reading), demo,
    };
}
