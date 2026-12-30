using System.Globalization;
using System.Text.Json;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Recent;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

/// <summary>Seite „Alarme“ (ab 0.76.0): alle Checks aller Geräte, die der Benutzer sehen darf. Filter und Seiten rechnet der Server.</summary>
public sealed partial class AlarmsModel(BastionDbContext db, UserAccess userAccess, AlarmBoard board, CheckService checks, JobService jobs, AuditLog audit, TimeProvider time, IOptions<JsonOptions> json) : PageModel
{
    public const int MaxItems = 1000, MaxValues = 2000;
    /// <summary>Ab so vielen Alarmen in 30 Tagen gilt ein Check als wiederkehrend gestört.</summary>
    public const int Recurring = 3;

    public string DataJson { get; private set; } = "{}";
    /// <summary>Die erste Seite der Liste, damit sie gleich mit dem Rest erscheint (ab 0.76.2). Ansicht und Länge gehören dazu: Passen sie nicht, fragt alarms.js wie immer nach.</summary>
    public (string View, int Per, string Json)? First { get; private set; }

    /// <summary>Die Reiter „Checks“ und „Jobs“ (ab 0.100.0) mit der Zahl ihrer offenen Alarme.</summary>
    public bool HasChecks { get; private set; }
    public bool HasJobs { get; private set; }
    public bool OnJobs { get; private set; }
    public int OpenChecks { get; private set; }
    public int OpenJobs { get; private set; }
    /// <summary>Vorlagen beider Reiter. Speichern darf sie, wer Checks sehen darf, sonst steht hier null.</summary>
    public string ViewsJson { get; private set; } = "null";

    private static object Views(string? json) => DeviceViews.Parse(json).Select(v => new { name = v.Name, value = v.State, scope = v.Scope, color = v.Color, @default = v.Default });

    public async Task<IActionResult> OnGetAsync(string? view, string? sort, string? dir, int p, string? tab, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        (HasChecks, HasJobs) = (access.HasAny(Permissions.ChecksViewAlarms), access.HasAny(Permissions.JobsView));
        if (!HasChecks && !HasJobs) return Forbid();
        OnJobs = HasJobs && (tab == "jobs" || !HasChecks);
        if (HasJobs) OpenJobs = await jobs.OpenAlarmsAsync(db, d => access.Has(Permissions.JobsView, d.Customer), ct);
        if (HasChecks && HasJobs) OpenChecks = (await RowsAsync(ct))!.Count(r => r is { Enabled: true, Situation: "open" });
        if (OnJobs)
        {
            if (HasChecks) ViewsJson = Texts.Json(Views(userAccess.UserId is { } me ? await db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.AlarmViewsJson).FirstOrDefaultAsync(ct) : null));
            return Page();
        }
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.ChecksViewAlarms).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var saved = userAccess.UserId is { } user ? await db.Users.AsNoTracking().Where(u => u.Id == user).Select(u => new { u.AlarmViewsJson, u.AlarmPrefsJson }).FirstOrDefaultAsync(ct) : null;
        var prefs = AlarmPrefs.Parse(saved?.AlarmPrefsJson);
        DataJson = Texts.Json(new
        {
            prefs,
            sensors = CheckViews.Sensors(checks, null, null), canEdit = access.HasAny(Permissions.ChecksEditAlarms), customers = customers.Select(c => new { id = c.Id, name = c.Name }),
            kinds = AlarmBoard.Kinds.Select(k => new { id = k, label = AlarmBoard.KindTitle(k) }),
            views = Views(saved?.AlarmViewsJson),
        });
        var (shown, per) = (view is "list" or "table" or "devices" ? view : prefs.View, await userAccess.GetPageSizeAsync(ct));
        if (await OnGetDataAsync(shown, sort, dir, p, per, ct) is JsonResult { Value: { } first }) First = (shown, per, JsonSerializer.Serialize(first, json.Value.JsonSerializerOptions));
        return Page();
    }

    private async Task<List<AlarmRow>?> RowsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return access.HasAny(Permissions.ChecksViewAlarms) ? await board.RowsAsync(db, UserAccess.FilterDevices(db.Agents, access, Permissions.ChecksViewAlarms), NetworkDeviceService.Filter(db.NetworkDevices, access, Permissions.ChecksViewAlarms), customer => access.Has(Permissions.ChecksEditAlarms, customer), ct, Bastion.Server.Microsoft365.M365Tenants.Filter(db.M365Tenants, access, Permissions.ChecksViewAlarms)) : null;
    }

    // ---------- Filter ----------

    private const string Empty = "";
    /// <summary>Wonach sich filtern lässt: Wert und Beschriftung je Zeile.</summary>
    private static IEnumerable<(string Value, string Label)> Of(AlarmRow r, string column, TimeZoneInfo zone) => column switch
    {
        "sensor" => [(r.Sensor, Texts.Say(r.SensorTitle))],
        "kind" => [(r.Kind, Texts.Say(r.KindTitle))],
        "customer" => [(r.CustomerId?.ToString() ?? Empty, r.Customer ?? Texts.Say("Ohne Kunde"))],
        "site" => [(r.SiteId?.ToString() ?? Empty, r.Site ?? Texts.Say("Ohne Standort"))],
        "ctag" => r.CustomerTags.Select(t => (t, t)),
        "dtag" => r.DeviceTags.Select(t => (t, t)),
        "device" => [(r.Agent.ToString(), r.Device)],
        "check" => [(r.Name, r.Name)],
        "status" => [(r.Status, Texts.Say(CheckViews.StatusText(r.Status)))],
        "online" => r.Cloud ? [("cloud", "Microsoft 365")] : r.Net ? [(r.Online ? "net" : "net-off", Texts.Say(r.Online ? "Wird geprüft" : "Nicht geprüft"))] : [(r.Online ? "1" : "0", r.Online ? "Online" : "Offline")],
        "state" => [(r.Situation, r.Situation switch { "open" => Texts.Say("Offen"), "ack" => Texts.Say("Bestätigt"), "snoozed" => Texts.Say("Zurückgestellt"), _ => Texts.Say("Kein Alarm") })],
        "reason" => r.Reason is { } why ? [(why, Texts.Say(why))] : [],
        "message" => [(r.Message, r.Message.Length == 0 ? Texts.Say("(leer)") : Texts.Say(r.Message))],
        "day" => Day(r.At, zone),
        "every" => [(r.Every ?? Empty, r.Every is null ? Texts.Say("(leer)") : Texts.Say(r.Every))],
        _ => [],
    };
    private static (string, string)[] Day(DateTimeOffset? time, TimeZoneInfo zone) => [time is { } at ? (TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), TimeZoneInfo.ConvertTime(at, zone).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)) : (Empty, Texts.Say("(leer)"))];
    private static readonly string[] Columns = ["sensor", "kind", "customer", "site", "ctag", "dtag", "device", "check", "status", "online", "state", "reason", "message", "day", "every"];

    /// <summary>Alles außer Schwere und Zustand, damit deren Anzahl nicht davon abhängt, was dort gerade gewählt ist.</summary>
    /// <param name="without">Diese Spalte auslassen, für die Werte in ihrer eigenen Auswahl.</param>
    private IEnumerable<AlarmRow> Narrow(IEnumerable<AlarmRow> rows, TimeZoneInfo zone, string? without = null)
    {
        foreach (var column in Columns.Where(c => c != without))
        {
            HashSet<string?> wanted = [.. Request.Query[column]], unwanted = [.. Request.Query["ohne." + column]];
            if (wanted.Count > 0) rows = rows.Where(r => Of(r, column, zone).Any(v => wanted.Contains(v.Value)));
            if (unwanted.Count > 0) rows = rows.Where(r => !Of(r, column, zone).Any(v => unwanted.Contains(v.Value)));
        }
        if (Request.Query["live"] == "1") rows = rows.Where(r => r.Online);
        if (Request.Query["off"] != "1") rows = rows.Where(r => r.Enabled);
        if (Request.Query["repeat"] == "1") rows = rows.Where(r => r.Times >= Recurring);
        foreach (var word in (Request.Query["q"].ToString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(10))
            rows = rows.Where(r => new[] { r.Device, r.Customer, r.Site, r.Name, r.Address, r.Message, r.SensorTitle, r.State?.Note }.Any(t => t?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true) || Texts.Say(r.Message).Contains(word, StringComparison.CurrentCultureIgnoreCase));
        return rows;
    }

    // „bad,warn“ nimmt eins davon, „!ok“ alles andere.
    private Picked Picks(string name) => Picked.Parse(Request.Query[name].ToString().Replace(',', '\n'));

    private IEnumerable<AlarmRow> Chosen(IEnumerable<AlarmRow> rows)
    {
        // Schwere und Zustand gelten zusammen. Wer „OK“ selbst wählt, sieht es auch neben „Offen“, denn einen Zustand haben nur Alarme.
        var (severity, situation) = (Picks("s"), Picks("z"));
        return Counted(rows).Where(r => severity.Fits(r.Severity) && (situation.Fits(r.Situation) || !r.Bad && severity.In.Contains(r.Severity)));
    }

    /// <summary>Bestätigte und zurückgestellte Alarme zählen nicht mehr mit und fehlen in der Liste (ab 0.79.0), außer jemand fragt über den Zustand oder den Schalter nach ihnen.</summary>
    private IEnumerable<AlarmRow> Counted(IEnumerable<AlarmRow> rows)
    {
        if (Request.Query["done"] == "1") return rows;
        HashSet<string?> asked = [.. Picks("z").In, .. Request.Query["state"]];
        return rows.Where(r => !r.Bad || r.State is null || asked.Contains(r.State.Kind));
    }

    private static int Rank(string severity) => severity switch { "bad" => 0, "warn" => 1, "silent" => 2, "never" => 3, "ok" => 4, _ => 5 };

    public async Task<IActionResult> OnGetDataAsync(string? view, string? sort, string? dir, int p, int per, CancellationToken ct)
    {
        if (await RowsAsync(ct) is not { } all) return Forbid();
        var zone = TimeZoneInfo.Local;
        var narrow = Narrow(all, zone).ToList();
        var rows = Chosen(narrow).ToList();
        var (counted, situation) = (Counted(narrow).ToList(), Picks("z"));
        var known = await SolvedAsync(ct);
        var counts = counted.Where(r => !r.Bad || situation.Fits(r.Situation)).GroupBy(r => r.Severity).ToDictionary(g => g.Key, g => g.Count());
        counts["devices"] = counted.Select(r => r.Agent).Distinct().Count();
        var states = narrow.Where(r => r.Bad).GroupBy(r => r.Situation).ToDictionary(g => g.Key, g => g.Count());
        var (size, desc) = (PageSizes.Clean(per), dir == "desc");

        if (view is not ("table" or "devices"))
        {
            sort = sort is "customer" or "device" or "sensor" or "message" or "at" or "every" or "online" or "state" ? sort : "severity";
            var text = StringComparer.CurrentCultureIgnoreCase;
            IOrderedEnumerable<AlarmRow> By<T>(Func<AlarmRow, T> key, IComparer<T>? comparer = null) => desc ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);
            var sorted = sort switch
            {
                "customer" => By(r => r.Customer ?? "", text), "device" => By(r => r.Device, text), "sensor" => By(r => r.Name, text), "message" => By(r => r.Message, text), "at" => By(r => r.At ?? DateTimeOffset.MinValue),
                "every" => desc ? rows.OrderBy(r => r.Every is null).ThenByDescending(r => r.Interval) : rows.OrderBy(r => r.Every is null).ThenBy(r => r.Interval),
                "online" => By(r => (r.Net, !r.Online)), "state" => By(r => r.Situation switch { "open" => 0, "ack" => 1, "snoozed" => 2, _ => 3 }), _ => By(r => Rank(r.Severity)),
            };
            var (page, part) = Part(sorted.ThenBy(r => Rank(r.Severity)).ThenBy(r => r.State is not null).ThenByDescending(r => r.Since).ThenBy(r => r.Device, text).ThenBy(r => r.Id), rows.Count, p, size);
            return new JsonResult(new { ok = true, counts, states, any = all.Count > 0, page, size, total = rows.Count, sort, desc, rows = part.Select(r => known(r) ? r with { Solved = true } : r) });
        }

        var devices = rows.GroupBy(r => r.Agent).Select(g => new
        {
            Row = g.First(), Counts = g.GroupBy(r => r.Severity).ToDictionary(x => x.Key, x => x.Count()), Worst = g.Min(r => Rank(r.Severity)),
            Checks = g.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).Select(r => new { r.Id, r.Name, r.Sensor, r.Severity, r.Reason, Handled = r.State is not null }).ToList(),
        }).ToList();
        sort = view == "devices" && sort is "device" or "site" or "kind" or "checks" ? sort : "customer";
        {
            var text = StringComparer.CurrentCultureIgnoreCase;
            var sorted = sort switch
            {
                "device" => devices.OrderBy(d => d.Row.Device, text), "site" => devices.OrderBy(d => d.Row.Site is null).ThenBy(d => d.Row.Site, text), "kind" => devices.OrderBy(d => AlarmBoard.Kinds.ToList().IndexOf(d.Row.Kind)),
                "checks" => devices.OrderByDescending(d => d.Worst).ThenBy(d => d.Counts.Values.Sum()), _ => devices.OrderBy(d => d.Row.Customer is null).ThenBy(d => d.Row.Customer, text).ThenBy(d => d.Row.CustomerId).ThenBy(d => d.Row.Site is null).ThenBy(d => d.Row.Site, text).ThenBy(d => d.Row.SiteId).ThenBy(d => AlarmBoard.Kinds.ToList().IndexOf(d.Row.Kind)),
            };
            var list = sorted.ThenBy(d => d.Row.Device, text).ThenBy(d => d.Row.Agent).ToList();
            if (desc && view == "devices") list.Reverse();
            var (inCustomer, inSite, inKind) = (devices.CountBy(d => d.Row.CustomerId ?? Guid.Empty).ToDictionary(), devices.CountBy(d => (d.Row.CustomerId, d.Row.SiteId)).ToDictionary(), devices.CountBy(d => (d.Row.CustomerId, d.Row.SiteId, d.Row.Kind)).ToDictionary());
            var (page, part) = Part(list, devices.Count, p, size);
            var visible = view == "table" ? (part = [.. part]).SelectMany(d => Groups(d.Row)).ToHashSet() : [];
            return new JsonResult(new
            {
                // Zugeklappt zeigt eine Gruppe den schlimmsten Status aller ihrer Geräte, auch der auf anderen Seiten.
                groups = visible.Count == 0 ? null : rows.SelectMany(r => Groups(r).Where(visible.Contains).Select(key => (key, r))).GroupBy(x => x.key)
                    .ToDictionary(g => g.Key, g => g.GroupBy(x => x.r.Sensor).ToDictionary(s => s.Key, s => { var worst = s.MinBy(x => (Rank(x.r.Severity), x.r.State is not null)).r; return new { severity = worst.Severity, handled = worst.State is not null, count = s.Count(x => x.r.Severity == worst.Severity) }; })),
                ok = true, counts, states, any = all.Count > 0, page, size, total = devices.Count, sort, desc,
                sensors = rows.Select(r => (r.Sensor, r.SensorTitle)).Distinct().OrderBy(x => x.SensorTitle, text).Select(x => new { id = x.Sensor, title = x.SensorTitle }),
                rows = part.Select(d => new DeviceLine(d.Row.Agent, d.Row.Device, d.Row.Customer, d.Row.CustomerId, d.Row.Site, d.Row.SiteId, d.Row.Kind, d.Row.KindTitle, d.Row.Online, d.Row.Net, d.Row.Cloud, d.Row.Edit, d.Counts,
                    view == "table" ? d.Checks.Select(c => new { id = c.Id, name = c.Name, sensor = c.Sensor, severity = c.Severity, reason = c.Reason, handled = c.Handled }) : null,
                    inCustomer[d.Row.CustomerId ?? Guid.Empty], inSite[(d.Row.CustomerId, d.Row.SiteId)], inKind[(d.Row.CustomerId, d.Row.SiteId, d.Row.Kind)])),
            });
        }
    }

    /// <summary>Kunde, Standort und Geräteart, unter denen das Gerät in der Tabelle steht. Dieselben Schlüssel wie in alarms.js.</summary>
    private static string[] Groups(AlarmRow r) => [$"c{r.CustomerId}", $"s{r.CustomerId}/{r.SiteId}", $"k{r.CustomerId}/{r.SiteId}/{r.Kind}"];

    private sealed record DeviceLine(Guid Agent, [property: AsIs] string Device, string? Customer, Guid? CustomerId, string? Site, Guid? SiteId, string Kind, string KindTitle, bool Online, bool Net, bool Cloud, bool Edit, Dictionary<string, int> Counts, object? Checks, int InCustomer, int InSite, int InKind);

    private static (int Page, IEnumerable<T> Part) Part<T>(IEnumerable<T> list, int total, int page, int size)
    {
        page = Math.Clamp(page, 1, Math.Max(1, (total + size - 1) / size));
        return (page, list.Skip((page - 1) * size).Take(size));
    }

    /// <summary>Werte einer Spalte mit ihrer Anzahl, so wie der übrige Filter gerade steht.</summary>
    public async Task<IActionResult> OnGetValuesAsync(string? col, CancellationToken ct)
    {
        if (col is null || !Columns.Contains(col)) return BadRequest();
        if (await RowsAsync(ct) is not { } all) return Forbid();
        var zone = TimeZoneInfo.Local;
        // Den Zustand selbst muss man auch wählen können, wenn er gerade ausgeblendet ist.
        var narrow = Narrow(all, zone, col);
        var values = (col == "state" ? narrow.Where(r => Picks("s").Fits(r.Severity)) : Chosen(narrow)).SelectMany(r => Of(r, col, zone)).GroupBy(v => v.Value).Select(g => (g.Key, Count: g.Count(), g.First().Label));
        var sorted = col == "day" ? values.OrderByDescending(v => v.Key, StringComparer.Ordinal) : values.OrderBy(v => v.Key.Length == 0).ThenBy(v => v.Label, StringComparer.CurrentCultureIgnoreCase);
        return new JsonResult(sorted.Take(MaxValues).Select(v => new object[] { v.Key, v.Count, v.Label }));
    }

    // ---------- Bestätigen, zurückstellen ----------

    private static JsonResult Answer(bool ok, string message) => new(new { ok, message });

    /// <param name="items">„Check:Gerät“, durch Komma getrennt.</param>
    private async Task<(List<AlarmRow>? Rows, IActionResult? Denied)> PickAsync(string? items, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.ChecksEditAlarms)) return (null, Forbid());
        var wanted = (items ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(MaxItems + 1).Select(i => i.Split(':')).Where(i => i.Length == 2).Select(i => (Guid.TryParse(i[0], out var c) ? c : default, Guid.TryParse(i[1], out var a) ? a : default)).ToHashSet();
        if (wanted.Count is 0 or > MaxItems) return (null, BadRequest());
        var agents = wanted.Select(w => w.Item2).Distinct().ToList();
        var rows = (await board.RowsAsync(db, UserAccess.FilterDevices(db.Agents, access, Permissions.ChecksEditAlarms).Where(a => agents.Contains(a.Id)), NetworkDeviceService.Filter(db.NetworkDevices, access, Permissions.ChecksEditAlarms).Where(d => agents.Contains(d.Id)), _ => true, ct, Bastion.Server.Microsoft365.M365Tenants.Filter(db.M365Tenants, access, Permissions.ChecksEditAlarms).Where(t => agents.Contains(t.Id)))).Where(r => wanted.Contains((r.Id, r.Agent))).ToList();
        return rows.Count == 0 ? (null, Answer(false, "Diesen Check gibt es nicht mehr.")) : (rows, null);
    }

    private string Actor => User.FindFirst("bastion:display")?.Value is { Length: > 0 } name ? name : User.Identity?.Name ?? "";

    private async Task<IActionResult> HandleAsync(string? items, string action, Action<CheckAlarmEntity> change, string details, Func<int, string> done, CancellationToken ct)
    {
        var (rows, denied) = await PickAsync(items, ct);
        if (rows is null) return denied!;
        rows.RemoveAll(r => !r.Bad);
        if (rows.Count == 0) return Answer(false, "Der Alarm ist inzwischen vorbei.");
        var (devices, keys, n) = (rows.Select(r => r.Agent).Distinct().ToList(), rows.Select(r => (r.Id, r.Agent)).ToHashSet(), 0);
        foreach (var alarm in await db.CheckAlarms.Where(a => a.EndedUtc == null && devices.Contains(a.DeviceId)).ToListAsync(ct))
            if (keys.Contains((alarm.CheckId ?? AlarmBoard.Contact, alarm.DeviceId))) { change(alarm); n++; }
        await db.SaveChangesAsync(ct);
        await LogAsync(rows, action, details, ct);
        return Answer(true, done(n));
    }

    private async Task LogAsync(List<AlarmRow> rows, string action, string details, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Agent).Distinct().ToList();
        var agents = await db.Agents.AsNoTracking().Include(a => a.Site).Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var networks = await db.NetworkDevices.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var clouds = await db.M365Tenants.AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        foreach (var group in rows.GroupBy(r => r.Agent))
            if ((agents.TryGetValue(group.Key, out var agent) ? agent : networks.TryGetValue(group.Key, out var network) ? network : clouds.TryGetValue(group.Key, out var cloud) ? cloud : (AuditTarget?)null) is { } target) await audit.WriteAsync(action, target, string.Join(", ", group.Select(r => r.Name)) + details, ct);
    }

    private static string? Note(string? note) => Bastion.Server.Customers.Validation.Clean(note, 500) is { Length: > 0 } text ? text : null;

    public Task<IActionResult> OnPostAckAsync(string? items, string? note, CancellationToken ct)
    {
        var (text, now, by) = (Note(note), time.GetUtcNow(), Actor);
        return HandleAsync(items, "check.confirmed", s => (s.HandledUtc, s.HandledBy, s.HandledNote, s.SnoozeUntilUtc) = (now, by, text, null), text is null ? "" : $": {text}", n => n == 1 ? "Alarm bestätigt." : $"{n} Alarme bestätigt.", ct);
    }

    /// <param name="until">Zeitpunkt des Browsers mit Zeitzone.</param>
    /// <param name="note">Darf leer sein (ab 0.79.0).</param>
    public async Task<IActionResult> OnPostSnoozeAsync(string? items, string? note, DateTimeOffset? until, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (until?.ToUniversalTime() is not { } end || end <= now) return Answer(false, "Der Zeitpunkt muss in der Zukunft liegen.");
        if (end > now.AddYears(1)) return Answer(false, "Zurückstellen geht höchstens für ein Jahr.");
        var (text, by) = (Note(note), Actor);
        var words = TimeZoneInfo.ConvertTime(end, TimeZoneInfo.Local).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        return await HandleAsync(items, "check.snooze", a => (a.HandledUtc, a.HandledBy, a.HandledNote, a.SnoozeUntilUtc) = (now, by, text, end), $", bis {words}{(text is null ? "" : $": {text}")}", n => n == 1 ? "Alarm zurückgestellt." : $"{n} Alarme zurückgestellt.", ct);
    }

    public Task<IActionResult> OnPostReopenAsync(string? items, CancellationToken ct) => HandleAsync(items, "check.reopen", s => s.Reopen(), "", n => n == 1 ? "Der Alarm ist wieder offen." : $"{n} Alarme sind wieder offen.", ct);

    /// <summary>Checks aus einem Paket sind nur an diesem Gerät still.</summary>
    public async Task<IActionResult> OnPostSilentAsync(string? items, bool on, CancellationToken ct)
    {
        var (rows, denied) = await PickAsync(items, ct);
        if (rows is null) return denied!;
        rows.RemoveAll(r => r.Contact || r.Silent == on || !on && r.SilentInPackage);
        foreach (var row in rows)
            if (await db.Checks.FirstOrDefaultAsync(c => c.Id == row.Id, ct) is not { } check) continue;
            else if (check.PackageId is not null) (await checks.OverrideAsync(db, check.Id, row.Agent, User.Identity?.Name ?? "", ct)).Silent = on;
            else (check.Silent, check.UpdatedUtc, check.UpdatedBy) = (on, time.GetUtcNow(), User.Identity?.Name ?? "");
        await db.SaveChangesAsync(ct);
        checks.Touch();
        await checks.SettleAsync(db, ct);
        await LogAsync(rows, on ? "check.silent" : "check.loud", "", ct);
        return Answer(true, on ? "Der Check misst weiter, löst aber keinen Alarm mehr aus." : "Der Check löst wieder Alarm aus.");
    }
}
