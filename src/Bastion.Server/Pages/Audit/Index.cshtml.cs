using System.Globalization;
using System.Text;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Audit;

/// <summary>
/// Activity Feed: alles, was Benutzer, Agents und der Server getan haben, mit Ergebnis (ab 0.46.0 mit Filtern je Spalte).
/// Alle Filter stehen in der Adresse; wwwroot/js/audit.js tauscht nur die Tabelle aus.
/// </summary>
[RequirePermission(Permissions.AuditView, global: true)]
public sealed class IndexModel(BastionDbContext db, UserAccess access) : PageModel
{
    public const int MaxExport = 50_000;
    /// <summary>So lange gilt ein Auftrag ohne Rückmeldung als laufend, danach ist sein Ergebnis unbekannt.</summary>
    public static readonly TimeSpan JobPatience = TimeSpan.FromHours(6);

    [BindProperty(SupportsGet = true, Name = "from")] public string? From { get; set; }
    [BindProperty(SupportsGet = true, Name = "to")] public string? To { get; set; }
    [BindProperty(SupportsGet = true, Name = "customer")] public Guid? CustomerId { get; set; }
    [BindProperty(SupportsGet = true, Name = "device")] public Guid? DeviceId { get; set; }
    [BindProperty(SupportsGet = true, Name = "class")] public string? DeviceClass { get; set; }
    [BindProperty(SupportsGet = true, Name = "user")] public string? UserFilter { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? Q { get; set; }
    [BindProperty(SupportsGet = true, Name = "ctag")] public string? CustomerTag { get; set; }
    [BindProperty(SupportsGet = true, Name = "dtag")] public string? DeviceTag { get; set; }
    [BindProperty(SupportsGet = true, Name = "actor")] public string[] Actors { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "type")] public string[] Types { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "action")] public string[] Actions { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "result")] public string[] Results { get; set; } = [];
    [BindProperty(SupportsGet = true, Name = "sort")] public string? Sort { get; set; }
    [BindProperty(SupportsGet = true, Name = "dir")] public string? Dir { get; set; }
    [BindProperty(SupportsGet = true, Name = "per")] public int Per { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNo { get; set; } = 1;

    public static readonly string[] SortKeys = ["time", "actor", "target", "action", "result", "context"];

    public IReadOnlyList<AuditEntity> Entries { get; private set; } = [];
    public int Total { get; private set; }
    public int Pages => Math.Max(1, (int)Math.Ceiling(Total / (double)Per));
    public bool Descending => Dir != "asc";

    public IReadOnlyList<(Guid Id, string Name)> Customers { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> Devices { get; private set; } = [];
    public IReadOnlyList<string> UserNames { get; private set; } = [];
    public IReadOnlyList<string> ActorNames { get; private set; } = [];
    public IReadOnlyList<string> CustomerTags { get; private set; } = [];
    public IReadOnlyList<string> DeviceTags { get; private set; } = [];
    public IReadOnlyList<(string Key, string Label)> UsedActions { get; private set; } = [];
    public IReadOnlyList<DeviceViews.View> Views { get; private set; } = [];
    /// <summary>Ziele der gezeigten Einträge, die es noch gibt; nur sie werden verlinkt.</summary>
    private readonly HashSet<Guid> _alive = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (!PageSizes.All.Contains(Per)) Per = await access.GetPageSizeAsync(ct);
        if (!SortKeys.Contains(Sort)) Sort = "time";
        var query = Filtered();
        Total = await query.CountAsync(ct);
        PageNo = Math.Clamp(PageNo, 1, Pages);
        Entries = await Ordered(query).Skip((PageNo - 1) * Per).Take(Per).ToListAsync(ct);
        await LoadAliveAsync(ct);

        // Gelöschte Kunden und Geräte findet die Suche weiterhin über den Namen im Eintrag.
        Customers = (await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => (c.Id, c.Name)).ToList();
        Devices = (await db.Agents.AsNoTracking().OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, Customer = a.Site != null ? a.Site.Customer!.Name : null }).ToListAsync(ct))
            .Select(a => (a.Id, a.Customer is null ? a.Hostname : $"{a.Hostname} · {a.Customer}")).ToList();
        ActorNames = await db.AuditLog.AsNoTracking().Select(a => a.UserName).Where(n => n != "").Distinct().OrderBy(n => n).Take(500).ToListAsync(ct);
        UserNames = ActorNames.Where(n => n is not (AuditLog.AgentActor or AuditLog.SystemActor)).ToList();
        UsedActions = (await db.AuditLog.AsNoTracking().Select(a => a.Action).Distinct().ToListAsync(ct))
            .Select(a => (a, AuditActions.Describe(a))).OrderBy(a => a.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
        CustomerTags = (await db.Customers.AsNoTracking().Select(c => c.Tags).ToListAsync(ct)).SelectMany(t => t).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        DeviceTags = (await db.Agents.AsNoTracking().Select(a => a.Tags).ToListAsync(ct)).SelectMany(t => t).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (access.UserId is { } uid)
            Views = DeviceViews.Parse(await db.Users.AsNoTracking().Where(u => u.Id == uid).Select(u => u.AuditViewsJson).FirstOrDefaultAsync(ct));
    }

    /// <summary>Alle Treffer der aktuellen Filter als CSV (höchstens <see cref="MaxExport"/> Zeilen).</summary>
    public async Task<IActionResult> OnGetExportAsync(CancellationToken ct)
    {
        if (!SortKeys.Contains(Sort)) Sort = "time";
        var rows = await Ordered(Filtered()).Take(MaxExport).ToListAsync(ct);
        var csv = new StringBuilder("\ufeffZeitpunkt;Akteur;Zielart;Ziel;Kunde;Aktion;Details;Ergebnis;Fehler;IP\r\n");
        foreach (var a in rows)
            csv.AppendJoin(';', new[]
            {
                a.TimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture), a.UserName, AuditActions.TypeLabel(a.TargetType), a.Target,
                a.CustomerName, AuditActions.Describe(a.Action), a.Details, ResultOf(a).Label, a.Error, a.Ip,
            }.Select(Csv)).Append("\r\n");
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"activity-feed-{DateTime.Now:yyyy-MM-dd}.csv");
    }

    /// <summary>Feld für Excel: in Anführungszeichen, wenn nötig, und ohne dass ein Gerätename als Formel ausgeführt wird.</summary>
    internal static string Csv(string? value)
    {
        var v = (value ?? "").ReplaceLineEndings(" ");
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t') v = "'" + v;
        return v.AsSpan().IndexOfAny(";\"") >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
    }

    private IQueryable<AuditEntity> Filtered()
    {
        var query = db.AuditLog.AsNoTracking();
        if (LocalTime(From) is { } from) query = query.Where(a => a.TimeUtc >= from);
        // „bis 14:30“ schließt die ganze Minute ein.
        if (LocalTime(To) is { } to) { var end = to.AddMinutes(1); query = query.Where(a => a.TimeUtc < end); }
        if (CustomerId is { } customer) query = query.Where(a => a.CustomerId == customer);
        if (DeviceId is { } device) query = query.Where(a => a.AgentId == device);
        if (DeviceClass is "Server")
            query = query.Where(a => db.Agents.Any(d => d.Id == a.AgentId && (d.DeviceTypeOverride ?? (d.OsPlatform == "linux" ? "Server" : d.DeviceType)) == "Server"));
        else if (DeviceClass is "Workstation")
            query = query.Where(a => db.Agents.Any(d => d.Id == a.AgentId && (d.DeviceTypeOverride ?? (d.OsPlatform == "linux" ? "Server" : d.DeviceType)) != "Server"
                && (d.DeviceTypeOverride ?? (d.OsPlatform == "linux" ? "Server" : d.DeviceType)) != null));
        if (!string.IsNullOrEmpty(UserFilter)) query = query.Where(a => a.UserName == UserFilter);
        if (!string.IsNullOrEmpty(CustomerTag)) query = query.Where(a => db.Customers.Any(c => c.Id == a.CustomerId && c.Tags.Contains(CustomerTag)));
        if (!string.IsNullOrEmpty(DeviceTag)) query = query.Where(a => db.Agents.Any(d => d.Id == a.AgentId && d.Tags.Contains(DeviceTag)));
        if (Actors.Length > 0) query = query.Where(a => Actors.Contains(a.UserName));
        if (Types.Length > 0) query = query.Where(a => Types.Contains(a.TargetType));
        if (Actions.Length > 0) query = query.Where(a => Actions.Contains(a.Action));
        if (Results.Length > 0)
        {
            bool ok = Results.Contains("ok"), failed = Results.Contains("failed"), running = Results.Contains("running");
            query = query.Where(a => (ok && a.Success == true) || (failed && a.Success == false) || (running && a.Success == null));
        }
        if (Q?.Trim() is { Length: > 0 } q)
        {
            var pattern = $"%{q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            var named = AuditActions.Matching(q);
            query = query.Where(a => named.Contains(a.Action) || EF.Functions.ILike(a.UserName, pattern) || EF.Functions.ILike(a.Target, pattern) || EF.Functions.ILike(a.CustomerName, pattern)
                || EF.Functions.ILike(a.Details, pattern) || EF.Functions.ILike(a.Error, pattern) || EF.Functions.ILike(a.Ip, pattern));
        }
        return query;
    }

    private IOrderedQueryable<AuditEntity> Ordered(IQueryable<AuditEntity> q) => (Sort switch
    {
        "actor" => Descending ? q.OrderByDescending(a => a.UserName) : q.OrderBy(a => a.UserName),
        "target" => Descending ? q.OrderByDescending(a => a.Target) : q.OrderBy(a => a.Target),
        "action" => Descending ? q.OrderByDescending(a => a.Action) : q.OrderBy(a => a.Action),
        "result" => Descending ? q.OrderByDescending(a => a.Success == null ? 1 : a.Success == false ? 2 : 0) : q.OrderBy(a => a.Success == null ? 1 : a.Success == false ? 2 : 0),
        "context" => Descending ? q.OrderByDescending(a => a.AgentId != null).ThenByDescending(a => a.Target) : q.OrderBy(a => a.AgentId != null).ThenBy(a => a.Target),
        _ => Descending ? q.OrderByDescending(a => a.TimeUtc) : q.OrderBy(a => a.TimeUtc),
    }) is var o && Sort == "time" && !Descending ? o.ThenBy(a => a.Id) : o.ThenByDescending(a => a.Id);

    /// <summary>Wert eines datetime-local-Felds in Serverzeit (TZ des Containers, dieselbe wie in der Spalte „Zeitpunkt“).</summary>
    internal static DateTimeOffset? LocalTime(string? value)
        => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var t) ? new DateTimeOffset(t, TimeSpan.Zero) : null;

    private async Task LoadAliveAsync(CancellationToken ct)
    {
        var agents = Entries.Where(a => a.AgentId is not null).Select(a => a.AgentId!.Value).Distinct().ToList();
        if (agents.Count > 0) _alive.UnionWith(await db.Agents.Where(a => agents.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct));
        var ids = Entries.Where(a => a.TargetId is not null).Select(a => a.TargetId!.Value).Distinct().ToList();
        if (ids.Count == 0) return;
        _alive.UnionWith(await db.Customers.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        _alive.UnionWith(await db.Sites.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        _alive.UnionWith(await db.NetworkDevices.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        _alive.UnionWith(await db.Users.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        _alive.UnionWith(await db.Roles.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
        _alive.UnionWith(await db.AssignmentRules.Where(x => ids.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct));
    }

    public string? TargetLink(AuditEntity a) => a switch
    {
        { TargetType: "device", AgentId: { } d } when _alive.Contains(d) => $"/devices/{d}",
        { TargetType: "customfield" } => "/settings",
        { TargetId: { } t } when _alive.Contains(t) => a.TargetType switch
        {
            "customer" => $"/customers/{t}",
            "site" => $"/sites/{t}",
            "network" => $"/network-devices/{t}",
            "user" => $"/users/{t}",
            "role" => $"/settings/roles/{t}",
            "assignment" => $"/assignments/{t}",
            _ => null,
        },
        _ => null,
    };

    /// <summary>Kontext: Gerät mit dem passenden Reiter, z. B. „PC-01: Software“.</summary>
    public (string Text, string Link)? Context(AuditEntity a)
    {
        if (a.AgentId is not { } d || !_alive.Contains(d) || AuditActions.DeviceTab(a.Action) is not { } tab) return null;
        var host = a.TargetType == "device" ? a.Target : a.Details.Split(':')[0].Replace("Gerät ", "");
        return ($"{host}: {TabLabel(tab)}", $"/devices/{d}?tab={tab}");
    }

    private static string TabLabel(string tab) => tab switch
    {
        "processes" => "Taskmanager", "services" => "Dienste", "autostart" => "Autostart", "firewall" => "Firewall", "software" => "Software", "updates" => "Updates", "users" => "Benutzer",
        "docker" => "Docker", "proxmox" => "Proxmox", "hyperv" => "Hyper-V", "sessions" => "Terminalserver", "custom" => "Eigene Felder", _ => tab,
    };

    public static (string Label, string Css) ResultOf(AuditEntity a) => a.Success switch
    {
        true => ("Erfolgreich", "ok"),
        false => ("Fehlgeschlagen", "bad"),
        _ => DateTimeOffset.UtcNow - a.TimeUtc < JobPatience ? ("Läuft", "info") : ("Unbekannt", "warn"),
    };

    public static string ActorKind(AuditEntity a) => a.UserId is not null ? "Benutzer" : a.UserName is AuditLog.AgentActor or AuditLog.SystemActor ? "Automatisch" : a.UserName.Length > 0 ? "Benutzer" : "Unbekannt";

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
