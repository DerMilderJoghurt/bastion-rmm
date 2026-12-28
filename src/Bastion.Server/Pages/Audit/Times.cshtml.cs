using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Audit;

/// <summary>Reiter „Zeiten“ (ab 0.70.3): wie lange Fernwartung, Terminal, Dateibrowser und andere Werkzeuge offen waren.</summary>
[RequirePermission(Permissions.AuditViewTimes, global: true)]
[HandlerPermission(Permissions.AuditViewExport, "Export")]
public sealed class TimesModel(BastionDbContext db, UserAccess access) : AuditPage(db, access)
{
    [BindProperty(SupportsGet = true, Name = "type")] public string[] TypeFilter { get; set; } = [];
    // Filter im Spaltenkopf
    [BindProperty(SupportsGet = true, Name = "fcustomer")] public string[] InCustomers { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "fdevice")] public string[] InDevices { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "fuser")] public string[] InUsers { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "ftype")] public string[] InTypes { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "start")] public string[] StartDays { get; set; } = [];
    /// <summary>Tage, dazu „running“ und „unknown“.</summary>
    [BindProperty(SupportsGet = true, Name = "end")] public string[] EndDays { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "length")] public string[] Lengths { get; set; } = [];

    public bool HasColumnFilter => InCustomers.Length + InDevices.Length + InUsers.Length + InTypes.Length + StartDays.Length + EndDays.Length + Lengths.Length > 0;
    public static readonly string[] SortKeys = ["customer", "device", "user", "type", "start", "end", "length"];

    internal static readonly (string Key, string Label, int From, int To)[] Buckets =
    [
        ("1", "Unter 1 Minute", 0, 60), ("5", "1 bis 5 Minuten", 60, 300), ("15", "5 bis 15 Minuten", 300, 900), ("60", "15 Minuten bis 1 Stunde", 900, 3600), ("more", "Über 1 Stunde", 3600, int.MaxValue),
    ];

    public IReadOnlyList<WorkTimeEntity> Rows { get; private set; } = [];
    public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;
    /// <summary>Summe über alle gefilterten Sitzungen, nicht nur diese Seite. Gleichzeitig offene zählen einzeln.</summary>
    public TimeSpan Sum { get; private set; }
    public int WithoutLength { get; private set; }
    private HashSet<Guid> _alive = [];
    public string? DeviceLink(WorkTimeEntity w) => w.AgentId is { } d && _alive.Contains(d) ? $"/devices/{d}" : null;

    /// <summary>Alle Angaben für die Leiste „Einzelheiten“ als JSON, dazu die Einträge derselben Sitzung aus dem Activity Feed.</summary>
    public string MoreOf(WorkTimeEntity w)
    {
        return JsonSerializer.Serialize(new
        {
            title = WorkTypes.Label(w.Type), color = WorkTypes.Color(w.Type), start = Time(w.StartUtc), end = w.EndUtc is { } end ? Time(end) : w.Unknown ? "unbekannt, Bastion sieht hier nur den Start" : "läuft noch",
            length = Length(w) is { } l ? RelayEndpoints.Duration(l) : null, device = w.DeviceName, deviceId = w.AgentId is { } d && _alive.Contains(d) ? w.AgentId : null,
            customer = w.CustomerName, customerId = w.CustomerId is { } c && _alive.Contains(c) ? w.CustomerId : null, user = w.UserName, userId = w.UserId is { } u && _alive.Contains(u) ? w.UserId : null,
            feed = w.AgentId is null ? null : QueryString.Create(new Dictionary<string, string?> { ["device"] = w.AgentId.ToString(), ["user"] = w.UserName, ["from"] = Input(w.StartUtc.AddMinutes(-1)), ["to"] = Input((w.EndUtc ?? w.StartUtc).AddMinutes(1)) }).Value,
        }, Texts.Web);

        static string Input(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
    }

    public async Task OnGetAsync(CancellationToken ct)
    {
        await StartAsync(ct);
        if (!SortKeys.Contains(Sort)) Sort = "start";
        var query = await FilteredAsync(ct);
        Total = await query.CountAsync(ct);
        WithoutLength = await query.CountAsync(w => w.Unknown, ct);
        Sum = TimeSpan.FromSeconds(await query.Where(w => !w.Unknown).SumAsync(w => ((w.EndUtc ?? Now) - w.StartUtc).TotalSeconds, ct));
        PageNo = Math.Clamp(PageNo, 1, Pages);
        Rows = await Ordered(query).Skip((PageNo - 1) * Per).Take(Per).ToListAsync(ct);
        var rights = await Access.GetAsync(ct);
        var ids = Rows.Where(w => w.AgentId is not null).Select(w => w.AgentId!.Value).Distinct().ToList();
        if (rights.HasAny(Permissions.DevicesView)) _alive = [.. await Db.Agents.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct)];
        ids = Rows.SelectMany(w => new[] { w.CustomerId, w.UserId }).OfType<Guid>().Distinct().ToList();
        if (rights.HasAny(Permissions.CustomersView)) _alive.UnionWith(await Db.Customers.Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct));
        if (rights.HasAny(Permissions.UsersView)) _alive.UnionWith(await Db.Users.Where(u => ids.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct));
        await LoadChoicesAsync(Db.WorkTimes.Select(w => w.UserName).Where(n => n != ""), u => u.WorkViewsJson, ct);
    }

    /// <summary>Werte für den Filter im Spaltenkopf als [Wert, Anzahl, Beschriftung].</summary>
    public async Task<IActionResult> OnGetValuesAsync(string? col, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        IEnumerable<(string Value, int Count, string Label)> values;
        switch (col)
        {
            case "fcustomer": InCustomers = []; values = Named((await (await FilteredAsync(ct)).GroupBy(w => w.CustomerName).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => (g.Key, g.Count))); break;
            case "fdevice": InDevices = []; values = Named((await (await FilteredAsync(ct)).GroupBy(w => w.DeviceName).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => (g.Key, g.Count))); break;
            case "fuser": InUsers = []; values = Named((await (await FilteredAsync(ct)).GroupBy(w => w.UserName).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => (g.Key, g.Count))); break;
            case "ftype": InTypes = []; values = (await (await FilteredAsync(ct)).GroupBy(w => w.Type).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct)).Select(g => (g.Key, g.Count, WorkTypes.Label(g.Key))); break;
            case "start": StartDays = []; values = Days(await (await FilteredAsync(ct)).Select(w => w.StartUtc).ToListAsync(ct)); break;
            case "end":
                EndDays = [];
                var ends = await (await FilteredAsync(ct)).Select(w => new { w.EndUtc, w.Unknown }).ToListAsync(ct);
                values = new[] { ("running", ends.Count(e => e.EndUtc is null && !e.Unknown), "läuft"), ("unknown", ends.Count(e => e.Unknown), "unbekannt") }.Where(v => v.Item2 > 0)
                    .Concat(Days(ends.Where(e => e.EndUtc is not null).Select(e => e.EndUtc!.Value)));
                break;
            case "length":
                Lengths = [];
                var all = await (await FilteredAsync(ct)).Select(w => new { w.StartUtc, w.EndUtc, w.Unknown }).ToListAsync(ct);
                values = Buckets.Select(b => (b.Key, all.Count(w => !w.Unknown && ((w.EndUtc ?? Now) - w.StartUtc).TotalSeconds is var s && s >= b.From && s < b.To), b.Label)).Append(("none", all.Count(w => w.Unknown), "Ohne Dauer")).Where(v => v.Item2 > 0);
                break;
            default: return BadRequest();
        }
        return new JsonResult(values.Select(v => new object[] { v.Value, v.Count, v.Label }));

        static IEnumerable<(string, int, string)> Named(IEnumerable<(string Key, int Count)> groups) => groups.Select(g => g.Key.Length > 0 ? (g.Key, g.Count, g.Key) : ("-", g.Count, "(leer)"));
        static IEnumerable<(string, int, string)> Days(IEnumerable<DateTimeOffset> times) => times.GroupBy(t => t.ToLocalTime().Date).OrderByDescending(g => g.Key)
            .Select(g => (g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), g.Count(), g.Key.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)));
    }

    public async Task<IActionResult> OnGetExportAsync(CancellationToken ct)
    {
        if (!SortKeys.Contains(Sort)) Sort = "start";
        var rows = await Ordered(await FilteredAsync(ct)).Take(IndexModel.MaxExport).ToListAsync(ct);
        // Die Dauer zusätzlich in Stunden, damit sie sich in Excel zusammenzählen lässt.
        var csv = new StringBuilder("\ufeffKunde;Gerät;Mitarbeiter;Typ;Start;Ende;Dauer;Dauer in Stunden\r\n");
        foreach (var w in rows)
            csv.AppendJoin(';', new[]
            {
                w.CustomerName, w.DeviceName, w.UserName, WorkTypes.Label(w.Type), Time(w.StartUtc), w.Unknown ? "unbekannt" : w.EndUtc is { } end ? Time(end) : "läuft",
                Length(w) is { } l ? RelayEndpoints.Duration(l) : "", Length(w)?.TotalHours.ToString("0.00", CultureInfo.GetCultureInfo("de-DE")) ?? "",
            }.Select(Csv)).Append("\r\n");
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"zeiten-{DateTime.Now:yyyy-MM-dd}.csv");
    }

    public static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
    public TimeSpan? Length(WorkTimeEntity w) => w.Unknown ? null : (w.EndUtc ?? Now) - w.StartUtc;

    private async Task<IQueryable<WorkTimeEntity>> FilteredAsync(CancellationToken ct)
    {
        var query = Db.WorkTimes.AsNoTracking();
        // Zählt, was in den Zeitraum hineinragt, nicht nur, was darin begonnen hat.
        if (LocalTime(From) is { } from) query = query.Where(w => (w.Unknown ? w.StartUtc : w.EndUtc ?? Now) >= from);
        if (LocalTime(To) is { } to) { var end = to.AddMinutes(1); query = query.Where(w => w.StartUtc < end); }
        query = query.Where(CustomerIds, x => { var ids = x.Ids(); return w => w.CustomerId != null && ids.Contains(w.CustomerId.Value); });
        query = query.Where(DeviceIds, x => { var ids = x.Ids(); return w => w.AgentId != null && ids.Contains(w.AgentId.Value); });
        query = query.Where(UserFilter, x => w => x.Contains(w.UserName));
        query = query.Where(TypeFilter, x => w => x.Contains(w.Type));
        query = query.Where(CustomerTag, x => w => Db.Customers.Any(c => c.Id == w.CustomerId && c.Tags.Any(t => x.Contains(t))));
        query = await TaggedAsync(query, tagged => w => w.AgentId != null && tagged.Contains(w.AgentId.Value), ct);
        query = query.Where(InCustomers, x => w => x.Contains(w.CustomerName == "" ? "-" : w.CustomerName));
        query = query.Where(InDevices, x => w => x.Contains(w.DeviceName == "" ? "-" : w.DeviceName));
        query = query.Where(InUsers, x => w => x.Contains(w.UserName == "" ? "-" : w.UserName));
        query = query.Where(InTypes, x => w => x.Contains(w.Type));
        query = query.Where(StartDays, x => OnDays<WorkTimeEntity>(w => w.StartUtc, x));
        query = query.Where(EndDays, x =>
        {
            bool running = x.Contains("running"), unknown = x.Contains("unknown");
            // Offene Sitzungen haben kein Ende und fallen bei den Tagen von selbst heraus (1. Januar 1).
            return PickedQuery.Or<WorkTimeEntity>(w => w.EndUtc == null && (w.Unknown ? unknown : running), OnDays<WorkTimeEntity>(w => w.EndUtc ?? DateTimeOffset.MinValue, x));
        });
        query = query.Where(Lengths, x =>
        {
            bool none = x.Contains("none"), a = x.Contains("1"), b = x.Contains("5"), c = x.Contains("15"), d = x.Contains("60"), e = x.Contains("more");
            return w => w.Unknown ? none
                : ((w.EndUtc ?? Now) - w.StartUtc).TotalSeconds < 60 ? a : ((w.EndUtc ?? Now) - w.StartUtc).TotalSeconds < 300 ? b
                : ((w.EndUtc ?? Now) - w.StartUtc).TotalSeconds < 900 ? c : ((w.EndUtc ?? Now) - w.StartUtc).TotalSeconds < 3600 ? d : e;
        });
        return query;
    }

    /// <summary>Arten nach dem Namen, den man liest.</summary>
    private static readonly List<string> ByLabel = [.. WorkTypes.All.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).Select(t => t.Key)];

    private IQueryable<WorkTimeEntity> Ordered(IQueryable<WorkTimeEntity> q) => (Sort switch
    {
        "customer" => Descending ? q.OrderByDescending(w => w.CustomerName) : q.OrderBy(w => w.CustomerName),
        "device" => Descending ? q.OrderByDescending(w => w.DeviceName) : q.OrderBy(w => w.DeviceName),
        "user" => Descending ? q.OrderByDescending(w => w.UserName) : q.OrderBy(w => w.UserName),
        "type" => Descending ? q.OrderByDescending(w => ByLabel.IndexOf(w.Type)) : q.OrderBy(w => ByLabel.IndexOf(w.Type)),
        "end" => Descending ? q.OrderByDescending(w => w.Unknown ? w.StartUtc : w.EndUtc ?? Now) : q.OrderBy(w => w.Unknown ? w.StartUtc : w.EndUtc ?? Now),
        "length" => Descending ? q.OrderByDescending(w => w.Unknown ? TimeSpan.Zero : (w.EndUtc ?? Now) - w.StartUtc) : q.OrderBy(w => w.Unknown ? TimeSpan.Zero : (w.EndUtc ?? Now) - w.StartUtc),
        _ => Descending ? q.OrderByDescending(w => w.StartUtc) : q.OrderBy(w => w.StartUtc),
    }).ThenByDescending(w => w.StartUtc).ThenBy(w => w.Id);
}
