using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Audit;

/// <summary>
/// Activity Feed: alles, was Benutzer, Agents und der Server getan haben, mit Ergebnis (ab 0.46.0 mit Filtern je Spalte).
/// Alle Filter stehen in der Adresse; wwwroot/js/audit.js tauscht nur die Tabelle aus.
/// </summary>
[RequirePermission(Permissions.AuditView, global: true)]
[HandlerPermission(Permissions.AuditViewExport, "Export")]
[HandlerPermission(Permissions.AuditVerify, "Verify")]
[HandlerPermission(Permissions.AuditAccept, "Accept")]
public sealed class IndexModel(BastionDbContext db, UserAccess access, AuditChain chain, AuditLog audit) : AuditPage(db, access)
{
    /// <summary>Stand der Prüfung auf Veränderungen (ab 0.113.0).</summary>
    public object ChainView => new
    {
        at = chain.Report?.At, since = chain.Since, count = chain.Report?.Count ?? 0, broken = chain.Report?.Broken == true || chain.Trouble is not null, trouble = chain.Trouble,
        fresh = chain.Report?.Fresh ?? 0, problems = chain.Report?.Problems.Select((p, i) => new { p.Key, p.Kind, p.Text, p.Entry, p.At, Accepted = i >= chain.Report.Fresh }) ?? [],
    };

    /// <summary>Stand der letzten Prüfung.</summary>
    public IActionResult OnGetChain()
    {
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(ChainView);
    }

    /// <summary>Prüft die ganze Kette noch einmal.</summary>
    public async Task<IActionResult> OnPostVerifyAsync(CancellationToken ct)
    {
        await chain.VerifyAsync(ct);
        return new JsonResult(ChainView);
    }

    /// <summary>Bestätigt die Abweichungen, die der Benutzer gesehen hat. Kommt inzwischen eine dazu, warnt sie weiter.</summary>
    public async Task<IActionResult> OnPostAcceptAsync(string[] keys, CancellationToken ct)
    {
        var seen = (chain.Report?.Problems ?? []).Take(chain.Report?.Fresh ?? 0).Where(p => keys.Contains(p.Key)).ToList();
        if (seen.Count == 0) return BadRequest(new { error = "Es gibt nichts zu bestätigen." });
        await chain.AcceptAsync(seen.ConvertAll(p => p.Key), ct);
        await audit.WriteAsync("audit.accept", null, $"{seen.Count} Abweichungen: {string.Join(" ", seen.Select(p => p.Text))}", ct);
        return new JsonResult(ChainView);
    }

    public const int MaxExport = 50_000;
    /// <summary>So lange gilt ein Auftrag ohne Rückmeldung als laufend, danach ist sein Ergebnis unbekannt.</summary>
    public static readonly TimeSpan JobPatience = TimeSpan.FromHours(6);

    [BindProperty(SupportsGet = true, Name = "class")] public string[] DeviceClass { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "q")] public string? Q { get; set; }
    [BindProperty(SupportsGet = true, Name = "actor")] public string[] Actors { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "type")] public string[] Types { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "action")] public string[] Actions { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "result")] public string[] Results { get; set; } = [];
    /// <summary>Tage (yyyy-MM-dd) aus dem Filter der Spalte „Zeitpunkt“, ab 0.68.8.</summary>
    [BindProperty(SupportsGet = true, Name = "day")] public string[] Days { get; set; } = [];
    /// <summary>Reiter aus der Spalte „Kontext“, „-“ steht für Einträge ohne Kontext.</summary>
    /// <summary>Schweregrade (ab 0.70.3), aus Aktion und Ergebnis berechnet.</summary>
    [BindProperty(SupportsGet = true, Name = "severity")] public string[] Severities { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "ip")] public string[] Ips { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "area")] public string[] Areas { get; set; } = [];

    public bool HasColumnFilter => Actors.Length + Types.Length + Actions.Length + Results.Length + Days.Length + Areas.Length + Severities.Length + Ips.Length > 0;

    public static readonly string[] SortKeys = ["severity", "time", "actor", "target", "action", "result", "context", "ip"];

    public IReadOnlyList<AuditEntity> Entries { get; private set; } = [];

    /// <summary>Ziele der gezeigten Einträge, die es noch gibt; nur sie werden verlinkt.</summary>
    private readonly HashSet<Guid> _alive = [];
    private bool _fields, _api;

    public async Task OnGetAsync(CancellationToken ct)
    {
        await StartAsync(ct);
        if (!SortKeys.Contains(Sort)) Sort = "time";
        var query = await FilteredAsync(ct);
        Total = await query.CountAsync(ct);
        PageNo = Math.Clamp(PageNo, 1, Pages);
        Entries = await Ordered(query).Skip((PageNo - 1) * Per).Take(Per).ToListAsync(ct);
        await LoadAliveAsync(ct);

        // Gelöschte Kunden und Geräte findet die Suche weiterhin über den Namen im Eintrag.
        await LoadChoicesAsync(Db.AuditLog.Select(a => a.UserName).Where(n => n != "" && n != AuditLog.AgentActor && n != AuditLog.SystemActor), u => u.AuditViewsJson, ct);
    }

    /// <summary>Werte für den Filter im Spaltenkopf als [Wert, Anzahl, Beschriftung], unter allen Filtern außer dem der Spalte selbst.</summary>
    public async Task<IActionResult> OnGetValuesAsync(string? col, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        IEnumerable<(string Value, int Count, string Label)> values;
        switch (col)
        {
            case "actor":
                Actors = [];
                values = (await (await FilteredAsync(ct)).GroupBy(a => a.UserName).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => g.Key.Length > 0 ? (g.Key, g.Count, g.Key) : ("-", g.Count, "(leer)"));
                break;
            case "type":
                Types = [];
                values = (await (await FilteredAsync(ct)).GroupBy(a => a.TargetType).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => g.Key.Length > 0 ? (g.Key, g.Count, AuditActions.TypeLabel(g.Key)) : ("-", g.Count, "(leer)"));
                break;
            case "action":
                Actions = [];
                values = (await (await FilteredAsync(ct)).GroupBy(a => a.Action).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => (g.Key, g.Count, AuditActions.Describe(g.Key)));
                break;
            case "result":
                Results = [];
                values = (await (await FilteredAsync(ct)).GroupBy(a => a.Success).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
                    .Select(g => g.Key switch { true => ("ok", g.Count, "Erfolgreich"), false => ("failed", g.Count, "Fehlgeschlagen"), _ => ("running", g.Count, "Läuft oder unbekannt") });
                break;
            case "severity":
                Severities = [];
                values = (await (await FilteredAsync(ct)).GroupBy(a => new { a.Action, a.Success }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
                    .GroupBy(g => AuditActions.Severity(g.Key.Action, g.Key.Success)).Select(g => (g.Key, g.Sum(x => x.Count), AuditActions.SeverityLabel(g.Key)));
                break;
            case "ip":
                Ips = [];
                values = (await (await FilteredAsync(ct)).GroupBy(a => a.Ip).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => g.Key.Length > 0 ? (g.Key, g.Count, g.Key) : ("-", g.Count, "(leer)"));
                break;
            case "area":
                Areas = [];
                values = (await (await FilteredAsync(ct)).GroupBy(a => a.Action).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
                    .GroupBy(g => AuditActions.Area(g.Key) ?? "-").Select(g => (g.Key, g.Sum(x => x.Count), g.Key == "-" ? "(leer)" : AuditActions.AreaLabel(g.Key)));
                break;
            case "day":
                Days = [];
                // Die Datenbank zählt je Stunde in UTC, der Tag richtet sich nach der Zeitzone des Servers wie in der Spalte.
                values = (await (await FilteredAsync(ct)).GroupBy(a => new { a.TimeUtc.Year, a.TimeUtc.Month, a.TimeUtc.Day, a.TimeUtc.Hour }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
                    .GroupBy(g => new DateTimeOffset(g.Key.Year, g.Key.Month, g.Key.Day, g.Key.Hour, 0, 0, TimeSpan.Zero).ToLocalTime().Date)
                    .Select(g => (g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), g.Sum(x => x.Count), g.Key.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)));
                break;
            default: return BadRequest();
        }
        return new JsonResult(values.Select(v => new object[] { v.Value, v.Count, v.Label }));
    }

    /// <summary>Alle Treffer der aktuellen Filter als CSV (höchstens <see cref="MaxExport"/> Zeilen).</summary>
    public async Task<IActionResult> OnGetExportAsync(CancellationToken ct)
    {
        if (!SortKeys.Contains(Sort)) Sort = "time";
        var rows = await Ordered(await FilteredAsync(ct)).Take(MaxExport).ToListAsync(ct);
        var csv = new StringBuilder("\ufeffSchweregrad;Zeitpunkt;Akteur;Zielart;Ziel;Kunde;Aktion;Details;Ergebnis;Fehler;IP\r\n");
        foreach (var a in rows)
            csv.AppendJoin(';', new[]
            {
                AuditActions.SeverityLabel(AuditActions.Severity(a.Action, a.Success)),
                a.TimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture), a.UserName, AuditActions.TypeLabel(a.TargetType), a.Target,
                a.CustomerName, AuditActions.Describe(a.Action), a.Details, ResultOf(a).Label, a.Error, a.Ip,
            }.Select(Csv)).Append("\r\n");
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"activity-feed-{DateTime.Now:yyyy-MM-dd}.csv");
    }

    private async Task<IQueryable<AuditEntity>> FilteredAsync(CancellationToken ct)
    {
        var query = Db.AuditLog.AsNoTracking();
        if (LocalTime(From) is { } from) query = query.Where(a => a.TimeUtc >= from);
        // „bis 14:30“ schließt die ganze Minute ein.
        if (LocalTime(To) is { } to) { var end = to.AddMinutes(1); query = query.Where(a => a.TimeUtc < end); }
        query = query.Where(CustomerIds, x => { var ids = x.Ids(); return a => a.CustomerId != null && ids.Contains(a.CustomerId.Value); });
        query = query.Where(DeviceIds, x => { var ids = x.Ids(); return a => a.AgentId != null && ids.Contains(a.AgentId.Value); });
        query = query.Where(DeviceClass, x =>
        {
            bool server = x.Contains("Server"), other = x.Contains("Workstation"), network = x.Contains(NetworkDevices.NetworkDeviceKinds.AgentClass), agentless = x.Contains(NetworkDevices.NetworkDeviceKinds.Class);
            var networks = AgentEntity.NetworkTypes;
            // Wie AgentEntity.TypeOf, nur für die Datenbank.
            return a => agentless && a.TargetType == "network" || Db.Agents.Where(d => d.Id == a.AgentId).Select(d => d.DeviceTypeOverride ?? ((d.OsPlatform == "linux" || d.OsPlatform == "freebsd") && !networks.Contains(d.DeviceType) ? "Server" : d.DeviceType))
                .Any(t => t != null && (t == "Server" ? server : networks.Contains(t) ? network : other));
        });
        query = query.Where(UserFilter, x => a => x.Contains(a.UserName));
        query = query.Where(CustomerTag, x => a => Db.Customers.Any(c => c.Id == a.CustomerId && c.Tags.Any(t => x.Contains(t))));
        query = await TaggedAsync(query, tagged => a => a.AgentId != null && tagged.Contains(a.AgentId.Value), ct);
        query = query.Where(Actors, x => a => x.Contains(a.UserName == "" ? "-" : a.UserName));
        query = query.Where(Types, x => a => x.Contains(a.TargetType == "" ? "-" : a.TargetType));
        query = query.Where(Actions, x => a => x.Contains(a.Action));
        query = query.Where(Results, x =>
        {
            bool ok = x.Contains("ok"), failed = x.Contains("failed"), running = x.Contains("running");
            return a => (ok && a.Success == true) || (failed && a.Success == false) || (running && a.Success == null);
        });
        query = query.Where(Severities, OfSeverity);
        query = query.Where(Ips, x => a => x.Contains(a.Ip == "" ? "-" : a.Ip));
        query = query.Where(Days, x => OnDays<AuditEntity>(a => a.TimeUtc, x));
        query = query.Where(Areas, x =>
        {
            bool none = x.Contains("-");
            var known = AuditActions.TabPrefixes.Select(p => p.Prefix + ".").ToArray();
            var wanted = AuditActions.TabPrefixes.Where(p => x.Contains(p.Tab)).Select(p => p.Prefix + ".").ToArray();
            return a => wanted.Any(p => a.Action.StartsWith(p)) || (none && !known.Any(p => a.Action.StartsWith(p)));
        });
        if (Q?.Trim() is { Length: > 0 } q)
        {
            var pattern = $"%{q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            var named = AuditActions.Matching(q);
            query = query.Where(a => named.Contains(a.Action) || EF.Functions.ILike(a.UserName, pattern) || EF.Functions.ILike(a.Target, pattern) || EF.Functions.ILike(a.CustomerName, pattern)
                || EF.Functions.ILike(a.Details, pattern) || EF.Functions.ILike(a.Error, pattern) || EF.Functions.ILike(a.Ip, pattern));
        }
        return query;
    }

    internal static Expression<Func<AuditEntity, bool>> OfSeverity(IReadOnlyCollection<string> wanted)
    {
        bool info = wanted.Contains(AuditActions.Info), warn = wanted.Contains(AuditActions.Warning), critical = wanted.Contains(AuditActions.Critical);
        return a => AuditActions.CriticalActions.Contains(a.Action) ? critical : a.Success == false || AuditActions.WarningActions.Contains(a.Action) ? warn : info;
    }

    // IP-Adressen zählen nach ihrem Wert, 10.0.0.9 steht vor 10.0.0.10. Aktionen zählen nach dem Namen, den man liest.
    private const string V4 = @"^((25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(25[0-5]|2[0-4]\d|1?\d?\d)$";
    private static readonly List<string> ByLabel = AuditActions.ByLabel;

    private IOrderedQueryable<AuditEntity> Ordered(IQueryable<AuditEntity> q) => (Sort switch
    {
        "actor" => Descending ? q.OrderByDescending(a => a.UserName) : q.OrderBy(a => a.UserName),
        "target" => Descending ? q.OrderByDescending(a => a.Target) : q.OrderBy(a => a.Target),
        "action" => Descending ? q.OrderByDescending(a => ByLabel.IndexOf(a.Action)) : q.OrderBy(a => ByLabel.IndexOf(a.Action)),
        "result" => Descending ? q.OrderByDescending(a => a.Success == null ? 1 : a.Success == false ? 2 : 0) : q.OrderBy(a => a.Success == null ? 1 : a.Success == false ? 2 : 0),
        "context" => Descending ? q.OrderByDescending(a => a.AgentId != null).ThenByDescending(a => a.Target) : q.OrderBy(a => a.AgentId != null).ThenBy(a => a.Target),
        "ip" => Descending ? q.OrderByDescending(a => Regex.IsMatch(a.Ip!, V4) ? 1 : 0).ThenByDescending(a => Regex.IsMatch(a.Ip!, V4) ? IPAddress.Parse(a.Ip!) : null).ThenByDescending(a => a.Ip)
            : q.OrderBy(a => Regex.IsMatch(a.Ip!, V4) ? 0 : 1).ThenBy(a => Regex.IsMatch(a.Ip!, V4) ? IPAddress.Parse(a.Ip!) : null).ThenBy(a => a.Ip),
        "severity" => Descending ? q.OrderByDescending(a => AuditActions.CriticalActions.Contains(a.Action) ? 2 : a.Success == false || AuditActions.WarningActions.Contains(a.Action) ? 1 : 0)
            : q.OrderBy(a => AuditActions.CriticalActions.Contains(a.Action) ? 2 : a.Success == false || AuditActions.WarningActions.Contains(a.Action) ? 1 : 0),
        _ => Descending ? q.OrderByDescending(a => a.TimeUtc) : q.OrderBy(a => a.TimeUtc),
    }) is var o && Sort == "time" && !Descending ? o.ThenBy(a => a.Id) : o.ThenByDescending(a => a.Id);

    /// <summary>Wohin ein Eintrag führt: nur zu dem, was es noch gibt und was der Benutzer öffnen darf.</summary>
    private async Task LoadAliveAsync(CancellationToken ct)
    {
        var rights = await Access.GetAsync(ct);
        (_fields, _api) = (rights.HasGlobal(Permissions.CustomFieldsManageView), rights.HasGlobal(Permissions.Any.ApiManage));
        var agents = rights.HasAny(Permissions.DevicesView) ? Entries.Where(a => a.AgentId is not null).Select(a => a.AgentId!.Value).Distinct().ToList() : [];
        if (agents.Count > 0) _alive.UnionWith(await Db.Agents.Where(a => agents.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct));
        var ids = Entries.SelectMany(a => new[] { a.TargetId, a.CustomerId, a.UserId }).OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return;
        if (rights.HasAny(Permissions.CustomersView)) _alive.UnionWith(await Db.Customers.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.CustomersViewSites)) _alive.UnionWith(await Db.Sites.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.DevicesViewNetdevices)) _alive.UnionWith(await Db.NetworkDevices.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.UsersView)) _alive.UnionWith(await Db.Users.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.UsersViewRoles)) _alive.UnionWith(await Db.Roles.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.ChecksViewPackages)) _alive.UnionWith(await Db.CheckPackages.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.JobsView)) _alive.UnionWith(await Db.Jobs.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.CommandsView)) _alive.UnionWith(await Db.AiCommands.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.AssignmentsView)) _alive.UnionWith(await Db.AssignmentRules.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
    }

    public string? TargetLink(AuditEntity a) => a switch
    {
        { TargetType: "device", AgentId: { } d } when _alive.Contains(d) => $"/devices/{d}",
        { TargetType: "customfield" } when _fields => "/settings/fields",
        { TargetId: { } t } when _alive.Contains(t) => a.TargetType switch
        {
            "customer" => $"/customers/{t}",
            "site" => $"/sites/{t}",
            "network" => $"/network-devices/{t}",
            "user" => $"/settings/users/{t}",
            "role" => $"/settings/roles/{t}",
            "assignment" => $"/assignments/{t}",
            "checkpackage" => $"/check-packages/{t}",
            "job" => $"/jobs?open={t}",
            "workflow" => $"/workflows/{t}",
            "aicommand" => $"/ai-commands?open={t}",
            "apikey" or "mcp" when _api => "/settings/api",
            _ => null,
        },
        _ => null,
    };

    /// <summary>Kontext: Bereich, bei Geräten mit Reiter samt Verweis dorthin.</summary>
    public (string Text, string? Link)? Context(AuditEntity a)
        => AuditActions.Area(a.Action) is not { } area ? null
            : (AuditActions.AreaLabel(area), a.AgentId is { } d && _alive.Contains(d) && AuditActions.DeviceTab(a.Action) is { } tab ? $"/devices/{d}?tab={tab}" : null);

    /// <summary>Was nur in der Leiste „Einzelheiten“ steht (ab 0.70.3), als JSON für audit.js.</summary>
    public string MoreOf(AuditEntity a) => JsonSerializer.Serialize(new
    {
        customerId = a.CustomerId is { } c && _alive.Contains(c) ? a.CustomerId : null, userId = a.UserId is { } u && _alive.Contains(u) ? a.UserId : null,
        deviceId = a.AgentId is { } d && _alive.Contains(d) ? a.AgentId : null, length = LengthOf(a), changes = AuditChanges.Parse(a.ChangesJson), run = RunOf(a),
    }, Texts.Web);

    /// <summary>Ausführung eines KI-Befehls, deren Ausgabe sich ansehen lässt.</summary>
    internal static string? RunOf(AuditEntity a) => a.Action.StartsWith("command.", StringComparison.Ordinal) ? a.JobId : null;

    /// <summary>Dauer einer Sitzung oder eines Auftrags auf dem Gerät.</summary>
    internal static string? LengthOf(AuditEntity a) => RelayEndpoints.ParseDuration(a.Details) is { } t ? RelayEndpoints.Duration(t) : a.FinishedUtc is { } end ? RelayEndpoints.Duration(end - a.TimeUtc) : null;

    public static (string Label, string Css) ResultOf(AuditEntity a) => a.Success switch
    {
        true => ("Erfolgreich", "ok"),
        false => ("Fehlgeschlagen", "bad"),
        _ when a.JobId?.StartsWith(Queue.ActionQueue.JobPrefix, StringComparison.Ordinal) == true => ("Vorgemerkt", "info"),
        _ => DateTimeOffset.UtcNow - a.TimeUtc < JobPatience ? ("Läuft", "info") : ("Unbekannt", "warn"),
    };

    public static string ActorKind(AuditEntity a) => a.UserId is not null ? "Benutzer" : a.UserName is AuditLog.AgentActor or AuditLog.SystemActor ? "Automatisch" : a.UserName.StartsWith(Api.ApiKeys.UserPrefix, StringComparison.Ordinal) ? "API-Key" : a.UserName.StartsWith(Api.McpConnections.UserPrefix, StringComparison.Ordinal) ? "KI-Programm" : a.UserName.Length > 0 ? "Benutzer" : "Unbekannt";
}
