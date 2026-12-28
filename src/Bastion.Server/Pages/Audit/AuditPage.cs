using System.Globalization;
using System.Linq.Expressions;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Audit;

/// <summary>Was die Reiter „Activity Feed“ und „Zeiten“ gemeinsam haben (ab 0.70.3): Zeitraum, Kunde, Gerät, Mitarbeiter, Tags, Sortierung und Seiten.</summary>
public abstract class AuditPage(BastionDbContext db, UserAccess access) : PageModel
{
    protected readonly BastionDbContext Db = db;
    protected readonly UserAccess Access = access;

    [BindProperty(SupportsGet = true, Name = "from")] public string? From { get; set; }
    [BindProperty(SupportsGet = true, Name = "to")] public string? To { get; set; }
    [BindProperty(SupportsGet = true, Name = "customer")] public string[] CustomerIds { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "device")] public string[] DeviceIds { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "user")] public string[] UserFilter { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "ctag")] public string[] CustomerTag { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "dtag")] public string[] DeviceTag { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "sort")] public string? Sort { get; set; }
    [BindProperty(SupportsGet = true, Name = "dir")] public string? Dir { get; set; }
    [BindProperty(SupportsGet = true, Name = "per")] public int Per { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNo { get; set; } = 1;

    public int Total { get; protected set; }
    public int Pages => Math.Max(1, (int)Math.Ceiling(Total / (double)Per));
    public bool Descending => Dir != "asc";

    public IReadOnlyList<(Guid Id, string Name)> Customers { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> Devices { get; private set; } = [];
    public IReadOnlyList<string> UserNames { get; private set; } = [];
    public IReadOnlyList<string> CustomerTags { get; private set; } = [];
    public IReadOnlyList<string> DeviceTags { get; private set; } = [];
    public IReadOnlyList<DeviceViews.View> Views { get; private set; } = [];

    protected async Task StartAsync(CancellationToken ct) { if (!PageSizes.All.Contains(Per)) Per = await Access.GetPageSizeAsync(ct); }

    protected async Task LoadChoicesAsync(IQueryable<string> users, Expression<Func<UserEntity, string?>> views, CancellationToken ct)
    {
        Customers = (await Db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => (c.Id, c.Name)).ToList();
        Devices = (await Db.Agents.AsNoTracking().OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, Customer = a.Site != null ? a.Site.Customer!.Name : null }).ToListAsync(ct))
            .Select(a => (a.Id, a.Customer is null ? a.Hostname : $"{a.Hostname} · {a.Customer}")).ToList();
        UserNames = await users.Distinct().OrderBy(n => n).Take(500).ToListAsync(ct);
        CustomerTags = (await Db.Customers.AsNoTracking().Select(c => c.Tags).ToListAsync(ct)).SelectMany(t => t).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        DeviceTags = await Bastion.Server.Customers.TagInheritance.NamesAsync(Db, Db.Agents.AsNoTracking(), null, ct);
        if (Access.UserId is { } uid) Views = DeviceViews.Parse(await Db.Users.AsNoTracking().Where(u => u.Id == uid).Select(views).FirstOrDefaultAsync(ct));
    }

    /// <summary>Geräte mit einem dieser Tags, getrennt nach eingeschlossen und ausgeschlossen.</summary>
    protected async Task<IQueryable<T>> TaggedAsync<T>(IQueryable<T> query, Func<IReadOnlyCollection<Guid>, Expression<Func<T, bool>>> match, CancellationToken ct)
    {
        var picked = Picked.Parse(DeviceTag);
        if (!picked.Any) return query;
        var plus = picked.In.Length > 0 ? await Bastion.Server.Customers.TagInheritance.DevicesWithAsync(Db, picked.In, ct) : [];
        var minus = picked.Out.Length > 0 ? await Bastion.Server.Customers.TagInheritance.DevicesWithAsync(Db, picked.Out, ct) : [];
        return query.Where(picked, values => match(ReferenceEquals(values, picked.In) ? plus : minus));
    }

    /// <summary>Einträge an diesen Tagen in der Zeitzone des Servers. Aufeinanderfolgende Tage werden ein Zeitraum.</summary>
    internal static Expression<Func<T, bool>> OnDays<T>(Expression<Func<T, DateTimeOffset>> time, IEnumerable<string> days)
    {
        Expression body = Expression.Constant(false);
        DateOnly? from = null, to = null;
        void Add()
        {
            if (from is not { } first || to is not { } last) return;
            DateTimeOffset start = Midnight(first), end = Midnight(last.AddDays(1));
            body = Expression.OrElse(body, Expression.AndAlso(Expression.GreaterThanOrEqual(time.Body, Expression.Constant(start)), Expression.LessThan(time.Body, Expression.Constant(end))));
        }
        foreach (var day in days.Select(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", out var p) && p.Year is > 1970 and < 9999 ? p : (DateOnly?)null).OfType<DateOnly>().Distinct().Order().Take(400))
        {
            if (to is { } last && day == last.AddDays(1)) { to = day; continue; }
            Add();
            (from, to) = (day, day);
        }
        Add();
        return Expression.Lambda<Func<T, bool>>(body, time.Parameters);
        static DateTimeOffset Midnight(DateOnly day) => new DateTimeOffset(DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Local)).ToUniversalTime();
    }

    /// <summary>Wert eines datetime-local-Felds in Serverzeit (TZ des Containers, dieselbe wie in der Spalte „Zeitpunkt“).</summary>
    internal static DateTimeOffset? LocalTime(string? value)
        => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var t) ? new DateTimeOffset(t, TimeSpan.Zero) : null;

    /// <summary>Feld für Excel: in Anführungszeichen, wenn nötig, und ohne dass ein Gerätename als Formel ausgeführt wird.</summary>
    internal static string Csv(string? value)
    {
        var v = (value ?? "").ReplaceLineEndings(" ");
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t') v = "'" + v;
        return v.AsSpan().IndexOfAny(";\"") >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
    }

    /// <summary>Seitenzahlen für die Fußzeile; 0 steht für „…“.</summary>
    internal static List<int> PageNumbers(int current, int pages)
    {
        if (pages <= 7) return Enumerable.Range(1, pages).ToList();
        var from = Math.Clamp(current - 2, 1, pages - 4);
        var list = new List<int>();
        if (from > 1) { list.Add(1); if (from > 2) list.Add(0); }
        list.AddRange(Enumerable.Range(from, 5));
        if (from + 4 < pages) { if (from + 4 < pages - 1) list.Add(0); list.Add(pages); }
        return list;
    }
}
