using System.Globalization;
using System.Text;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Device = Bastion.Server.Customers.MaintenanceWindows.Device;
using Plans = Bastion.Server.Customers.MaintenanceWindows;

namespace Bastion.Server.Pages.Maintenances;

/// <summary>
/// Wartungen (ab 0.97.2, vorher nur das Fenster „Regelmäßige Wartungsfenster“): die Seite und alles, was der Reiter am Gerät und das Fenster „Wartungsmodus setzen“ davon brauchen.
/// Beides zeichnet maintenances.js. Sehen darf ein Fenster, wer eins seiner Geräte sieht, ändern nur, wer alle in Wartung setzen darf.
/// </summary>
[RequirePermission(Permissions.DevicesViewMaintenance)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, MaintenanceService maintenance, ScheduleZones zones, AuditLog audit, TimeProvider time) : PageModel
{
    public const int MaxDevices = 500;
    /// <summary>So viele Geräte eines Fensters stehen höchstens einzeln im Activity Feed.</summary>
    private const int MaxSays = 50;
    private const string Gone = "Das Wartungsfenster gibt es nicht mehr.", Time = "dd.MM.yyyy, HH:mm";

    /// <param name="Kind">customer, site oder devices = nur einzelne Geräte.</param>
    /// <param name="Customers">Bei einzelnen Geräten kann es mehrere geben.</param>
    /// <param name="Text">Wann es gilt, in Worten.</param>
    /// <param name="Next">Beginn des nächsten Fensters, in <paramref name="Zone"/>.</param>
    /// <param name="Start">Beginn und Ende des laufenden, sonst des nächsten Fensters.</param>
    /// <param name="Devices">So viele Geräte sind (noch) dabei.</param>
    /// <param name="Day">Nur monatlich.</param>
    /// <param name="From">Nur einmalig, für Eingabefelder.</param>
    /// <param name="Assignment">Kommt aus einer Zuweisung und wird dort geändert.</param>
    /// <param name="Own">Nur in der Liste eines Geräts: wie es um dieses Gerät steht.</param>
    public sealed record Row(Guid Id, [property: AsIs] string Name, [property: AsIs] string Description, string Kind, Guid? Target, [property: AsIs] IReadOnlyList<string> Customers, [property: AsIs] string? Site, string Type, string TypeText, string Origin, string OriginText, string Text,
        string State, string StateText, bool Running, string? Next, long? NextAt, string? Start, long? StartAt, string? End, long? EndAt, string Zone, int Devices, bool OnlyAlarms, bool Enabled, int Days, int? Day, string? Time, int? Minutes, string? From, string? To,
        bool CanEdit, bool CanDelete, string? Assignment, [property: AsIs] string CreatedBy, string Created, Part? Own);

    /// <summary>Ein Gerät in einem Fenster.</summary>
    /// <param name="State">active, waiting, released = gehört nicht mehr dazu, skipped = nur dieses eine Mal nicht, ended.</param>
    /// <param name="CanLeave">Lässt sich herausnehmen, sonst steht in <paramref name="Why"/> der Grund.</param>
    public sealed record Part(Guid Id, bool Network, [property: AsIs] string Name, [property: AsIs] string? Customer, [property: AsIs] string? Site, string Href, string State, string StateText, string? Note, bool CanLeave, bool CanJoin, string? Why);

    /// <summary>Nur Wartungen von hier, siehe <see cref="PlaceAsync"/>.</summary>
    public string? Only { get; private set; }
    public string? OnlyName { get; private set; }
    public string? OnlyHref { get; private set; }
    public bool CanCreate { get; private set; }

    private string By => User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, Guid? id = null) => new(new { ok, message = Texts.Say(message), id });

    // ---------- Für wen ----------

    private sealed record Place(string Kind, Guid Id, string Name, string Href, Guid? Customer, TimeZoneInfo Zone, AuditTarget Audit);

    /// <param name="kind">customer, site, device oder network.</param>
    private async Task<Place?> PlaceAsync(string? kind, Guid id, string permission, CancellationToken ct)
    {
        var place = kind switch
        {
            "device" => await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct) is { } a ? new Place(kind, id, a.Hostname, $"/devices/{id}", a.Site?.CustomerId, zones.For(a.Id, a.SiteId, null, a.Site?.CustomerId, null, a.TimeZone).Zone, a) : null,
            "network" => await db.NetworkDevices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) is { } d ? new(kind, id, d.Name, $"/network-devices/{id}", d.CustomerId, zones.ForScope(d.SiteId, null, d.CustomerId, null).Zone, d) : null,
            "site" => await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } s ? new(kind, id, s.Name, $"/sites/{id}", s.CustomerId, zones.ForScope(id, null, s.CustomerId, null).Zone, s) : null,
            "customer" => await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c ? new(kind, id, c.Name, $"/customers/{id}", id, zones.ForScope(null, null, id, null).Zone, c) : null,
            _ => null,
        };
        return place is not null && (await userAccess.GetAsync(ct)).Has(permission, place.Customer) ? place : null;
    }

    private static (string? Kind, Guid Id) Split(string? place)
        => place?.Split(':') is [var kind, var id] && Guid.TryParse(id, out var guid) ? (kind, guid) : (null, default);

    // ---------- Ansehen ----------

    /// <param name="at">Nur Wartungen dieses Kunden, Standorts oder Geräts, zum Beispiel „customer:Id“.</param>
    public async Task<IActionResult> OnGetAsync([FromQuery(Name = "for")] string? at, CancellationToken ct)
    {
        CanCreate = (await userAccess.GetAsync(ct)).HasAny(Permissions.Any.DevicesMaintenance);
        if (Split(at) is not ({ } kind, var id)) return Page();
        if (await PlaceAsync(kind, id, Permissions.DevicesViewMaintenance, ct) is not { } p) return NotFound();
        (Only, OnlyName, OnlyHref) = ($"{p.Kind}:{p.Id}", p.Name, p.Href);
        CanCreate = (await userAccess.GetAsync(ct)).Has(Permissions.Any.DevicesMaintenance, p.Customer);
        return Page();
    }

    /// <param name="kind">Ohne Angabe alle. Am Gerät und Standort stehen auch die, die über Standort oder Kunde gelten.</param>
    public async Task<IActionResult> OnGetListAsync(string? kind, Guid id, CancellationToken ct)
        => await RowsAsync(kind, id, ct) is { } r ? new JsonResult(new { ok = true, zone = ScheduleZone.Name(r.Zone), rows = r.Rows }) : NotFound();

    /// <summary>Ein Fenster mit allen Geräten, die der Benutzer sehen darf.</summary>
    public async Task<IActionResult> OnGetOneAsync(Guid window, CancellationToken ct)
    {
        if (await ViewAsync(window, ct) is not { } v) return NotFound();
        var assignments = await AssignmentsAsync([v.Window], ct);
        var parts = v.Seen.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => PartOf(v, d));
        return new JsonResult(new { ok = true, window = RowOf(v, null, assignments), devices = parts, hidden = v.Members.Count - v.Seen.Count });
    }

    /// <summary>Was sich in einer neuen Wartung auswählen lässt, oder mit Ziel nur dessen Zeitzone.</summary>
    public async Task<IActionResult> OnGetOptionsAsync(string? kind, Guid id, CancellationToken ct)
    {
        if (kind is not null) return await PlaceAsync(kind, id, Permissions.Any.DevicesMaintenance, ct) is { } p ? new JsonResult(new { ok = true, zone = ScheduleZone.Name(p.Zone), now = Local(time.GetUtcNow(), p.Zone), name = new Raw(p.Name) }) : NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.Any.DevicesMaintenance)) return Forbid();
        var allowed = access.CustomerIds(Permissions.Any.DevicesMaintenance)?.ToList();
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.Any.DevicesMaintenance).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var now = time.GetUtcNow();
        var devices = await maintenance.DevicesAsync(db, UserAccess.FilterDevices(db.Agents, access, Permissions.Any.DevicesMaintenance), db.NetworkDevices.Where(d => allowed == null || allowed.Contains(d.CustomerId)), ct);
        return new JsonResult(new
        {
            ok = true,
            customers = customers.Select(c => { var zone = zones.ForScope(null, null, c.Id, null).Zone; return new { c.Id, name = new Raw(c.Name), zone = ScheduleZone.Name(zone), now = Local(now, zone) }; }),
            devices = devices.Where(d => d.Customer is not null).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new { d.Id, name = new Raw(d.Name), site = new Raw(d.SiteName ?? ""), siteId = d.Site, d.Customer, d.Network, zone = ScheduleZone.Name(d.Zone) }),
        });
    }

    public async Task<IActionResult> OnGetExportAsync(string? kind, Guid id, CancellationToken ct)
    {
        if (await RowsAsync(kind, id, ct) is not { } r) return NotFound();
        var csv = new StringBuilder("\ufeffName;Beschreibung;Kunde;Standort;Typ;Herkunft;Zeitplan;Nächster Slot;Beginn;Ende;Zeitzone;Geräte;Checks;Status;Angelegt von\r\n");
        foreach (var w in r.Rows)
            csv.AppendJoin(';', new[]
            {
                w.Name, w.Description, string.Join(", ", w.Customers), w.Site, w.TypeText, w.OriginText, w.Text, w.Next, w.Start, w.End, w.Zone, w.Devices.ToString(CultureInfo.InvariantCulture), w.OnlyAlarms ? "laufen weiter" : "pausieren", w.StateText, w.CreatedBy,
            }.Select(AuditPage.Csv)).Append("\r\n");
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"wartungen-{DateTime.Now:yyyy-MM-dd}.csv");
    }

    /// <summary>Text eines Benutzers, den Bastion nicht übersetzt.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(RawText))]
    internal sealed record Raw(string Text);
    private sealed class RawText : System.Text.Json.Serialization.JsonConverter<Raw>
    {
        public override Raw Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => new(reader.GetString() ?? "");
        public override void Write(System.Text.Json.Utf8JsonWriter writer, Raw value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value.Text);
    }

    // ---------- Zeilen ----------

    /// <param name="Members">Alle Geräte, für die es gedacht ist.</param>
    /// <param name="Seen">Davon die, die der Benutzer sehen darf.</param>
    private sealed record View(MaintenanceWindowEntity Window, List<Device> Members, List<Device> Seen, TimeZoneInfo Zone, EffectiveAccess Access)
    {
        public Guid? Customer => Window.CustomerId ?? (Window.SiteId is null ? null : Members.FirstOrDefault()?.Customer);
    }

    private async Task<List<View>> ViewsAsync(List<MaintenanceWindowEntity> windows, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var devices = await maintenance.DevicesAsync(db, windows, ct);
        List<Guid> places = [.. windows.Select(w => w.SiteId).OfType<Guid>().Distinct()];
        var owners = await db.Sites.AsNoTracking().Where(s => places.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.CustomerId, ct);
        var all = access.HasGlobal(Permissions.DevicesViewMaintenance);
        List<View> list = [];
        foreach (var w in windows)
        {
            var members = Plans.Members(w, devices).ToList();
            var seen = all ? members : members.FindAll(d => access.Has(Permissions.DevicesViewMaintenance, d.Customer));
            var customer = w.CustomerId ?? (w.SiteId is { } s && owners.TryGetValue(s, out var c) ? c : null);
            if (all || seen.Count > 0 || customer is not null && access.Has(Permissions.DevicesViewMaintenance, customer)) list.Add(new(w, members, seen, maintenance.ZoneOf(w, devices), access));
        }
        return list;
    }

    private async Task<View?> ViewAsync(Guid window, CancellationToken ct, bool track = false)
    {
        var set = track ? db.MaintenanceWindows : db.MaintenanceWindows.AsNoTracking();
        return await set.Include(w => w.Devices).FirstOrDefaultAsync(w => w.Id == window, ct) is { } w ? (await ViewsAsync([w], ct)).FirstOrDefault() : null;
    }

    private async Task<(List<Row> Rows, TimeZoneInfo Zone)?> RowsAsync(string? kind, Guid id, CancellationToken ct)
    {
        var query = db.MaintenanceWindows.AsNoTracking().Include(w => w.Devices).AsQueryable();
        Place? place = null;
        if (!string.IsNullOrEmpty(kind))
        {
            if ((place = await PlaceAsync(kind, id, Permissions.DevicesViewMaintenance, ct)) is null) return null;
            Guid? site = kind switch { "site" => id, "device" => await db.Agents.Where(a => a.Id == id).Select(a => a.SiteId).FirstOrDefaultAsync(ct), "network" => await db.NetworkDevices.Where(d => d.Id == id).Select(d => d.SiteId).FirstOrDefaultAsync(ct), _ => null };
            var customer = place.Customer;
            query = kind switch
            {
                "customer" => query.Where(w => w.CustomerId == id || w.SiteId != null && db.Sites.Any(s => s.Id == w.SiteId && s.CustomerId == id) || w.Devices.Any(d => db.Agents.Any(a => a.Id == d.AgentId && a.Site!.CustomerId == id) || db.NetworkDevices.Any(n => n.Id == d.NetworkDeviceId && n.CustomerId == id))),
                "site" => query.Where(w => w.CustomerId == customer && customer != null || w.SiteId == id || w.Devices.Any(d => db.Agents.Any(a => a.Id == d.AgentId && a.SiteId == id) || db.NetworkDevices.Any(n => n.Id == d.NetworkDeviceId && n.SiteId == id))),
                _ => query.Where(w => w.CustomerId == customer && customer != null || w.SiteId == site && site != null || w.Devices.Any(d => d.AgentId == id || d.NetworkDeviceId == id)),
            };
        }
        var views = await ViewsAsync(await query.ToListAsync(ct), ct);
        var assignments = await AssignmentsAsync(views.Select(v => v.Window), ct);
        if (kind is "device" or "network")
            return ([.. views.Where(v => v.Seen.Exists(d => d.Id == id)).Select(v => RowOf(v, v.Seen.Find(d => d.Id == id), assignments)).OrderByDescending(r => r.StartAt ?? long.MaxValue).ThenBy(r => r.Name)], place!.Zone);
        List<string> order = [Plans.Active, Plans.Standby, Plans.Planned, Plans.Recurring, Plans.Off, Plans.Ended];
        return ([.. views.Select(v => RowOf(v, null, assignments)).OrderBy(r => order.IndexOf(r.State)).ThenBy(r => r.State == Plans.Ended ? -r.EndAt ?? 0 : r.NextAt ?? r.StartAt ?? 0).ThenBy(r => r.Name)], place?.Zone ?? TimeZoneInfo.Local);
    }

    /// <summary>Zu welcher Zuweisung ein Fenster gehört. Ohne das Recht darauf bleibt es leer.</summary>
    private async Task<Dictionary<Guid, string>> AssignmentsAsync(IEnumerable<MaintenanceWindowEntity> windows, CancellationToken ct)
        => windows.Any(w => w.RuleId is not null) && (await userAccess.GetAsync(ct)).HasAny(Permissions.AssignmentsView) ? (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id, t => t.Href) : [];

    private static DateTime LocalTime(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).DateTime;
    private static string Local(DateTimeOffset at, TimeZoneInfo zone) => LocalTime(at, zone).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
    private static string? Shown(DateTimeOffset? at, TimeZoneInfo zone) => at is { } t && t != Plans.Forever ? TimeZoneInfo.ConvertTime(t, zone).ToString(Time, CultureInfo.InvariantCulture) : null;

    /// <summary>Ändern darf es nur, wer jedes Gerät darin in Wartung setzen darf. Fenster aus Zuweisungen ändert man dort.</summary>
    private static bool May(View v, string right) => v.Window.RuleId is null && (v.Window.CustomerId is { } c ? v.Access.Has(right, c)
        : v.Members.Count == 0 ? v.Access.HasGlobal(right) : v.Members.TrueForAll(d => v.Access.Has(right, d.Customer)));

    /// <summary>Einmalige Wartungen sind der Wartungsmodus eines Geräts. Für wiederkehrende gibt es ein eigenes Recht (ab 0.107.0).</summary>
    private static string RightFor(string kind) => kind == Plans.Once ? Permissions.DevicesMaintenanceSwitch : Permissions.DevicesMaintenanceEdit;

    /// <param name="own">Nur in der Liste eines Geräts. Dann zählt seine Uhr.</param>
    private Row RowOf(View v, Device? own, Dictionary<Guid, string> assignments)
    {
        var (w, now) = (v.Window, time.GetUtcNow());
        var zone = own?.Zone ?? v.Zone;
        var (state, over) = (Plans.State(w, zone, now), Plans.Over(w, now));
        var next = Plans.Next(w, zone, now);
        var slot = Plans.Running(w, zone, now) is { } running && w.Enabled && over is null ? running : !Plans.Repeats(w.Kind) && w.StartUtc is { } start ? new(start, over ?? w.EndUtc ?? Plans.Forever) : next is { } at ? new(at, at.AddMinutes(w.Minutes)) : (Plans.Slot?)null;
        var end = slot is { End: var e } && e != Plans.Forever ? e : (DateTimeOffset?)null;
        // Was Bastion selbst angelegt hat, darf auch übersetzt sein.
        string Own(string text) => w.Origin == Plans.Update || text == MaintenanceService.Unnamed ? Texts.Say(text) : text;
        return new(w.Id, Own(w.Name), Own(w.Description), w.CustomerId is not null ? "customer" : w.SiteId is not null ? "site" : "devices", w.CustomerId ?? w.SiteId, [.. v.Seen.Select(d => d.CustomerName).OfType<string>().Distinct().Order(StringComparer.CurrentCultureIgnoreCase)],
            w.SiteId is null ? null : v.Seen.FirstOrDefault()?.SiteName, w.Kind, Plans.Label(Plans.Kinds, w.Kind), w.Origin, Plans.Label(Plans.Origins, w.Origin), Plans.Text(w), state, Plans.Label(Plans.States, state), Plans.Current(w, zone, now) is not null,
            Shown(next, zone), next?.ToUnixTimeSeconds(), Shown(slot?.Start, zone), slot?.Start.ToUnixTimeSeconds(), Shown(end, zone), end?.ToUnixTimeSeconds(), ScheduleZone.Name(zone), v.Seen.Count(d => w.Devices.Find(r => r.Device == d.Id) is not { LeftBy: not null }), !w.PauseChecks, w.Enabled,
            w.Days, w.Kind == Plans.Monthly ? w.MonthDay : null, Plans.Repeats(w.Kind) ? Plans.TimeText(w.StartMinute) : null, Plans.Repeats(w.Kind) ? w.Minutes : null, w.Kind == Plans.Once && w.StartUtc is { } f ? Local(f, zone) : null, w.Kind == Plans.Once && w.EndUtc is { } t ? Local(t, zone) : null,
            May(v, RightFor(w.Kind)), May(v, Permissions.DevicesMaintenanceDelete), w.RuleId is { } rule && assignments.TryGetValue(rule, out var assignment) ? assignment : null, w.CreatedBy, Shown(w.CreatedUtc, zone)!, own is null ? null : PartOf(v, own));
    }

    private Part PartOf(View v, Device d)
    {
        var (w, now) = (v.Window, time.GetUtcNow());
        var row = w.Devices.Find(r => r.Device == d.Id);
        var over = Plans.Over(w, now) is not null;
        var (state, label) = row?.LeftUtc is not null ? ("released", "Wartung vorbei") : over ? ("ended", "Beendet") : Plans.Current(w, d.Zone, now, default, row?.SkipUntilUtc) is not null ? ("active", "In Wartung")
            : !w.Enabled ? ("waiting", "Ausgeschaltet") : row?.SkipUntilUtc > now || w.SkipUntilUtc > now ? ("skipped", "Dieses Mal beendet") : ("waiting", Plans.Repeats(w.Kind) ? "Wiederkehrend" : "Geplant");
        var note = row?.LeftUtc is { } left ? $"Freigegeben am {TimeZoneInfo.ConvertTime(left, d.Zone):dd.MM.yyyy, HH:mm:ss} ({(row.LeftBy is null ? "Gerät wieder online" : $"entfernt von {row.LeftBy}")})" : null;
        var may = v.Access.Has(Permissions.DevicesMaintenanceExempt, d.Customer);
        var why = !may ? "Dafür fehlt dir das Recht." : over ? "Die Wartung ist schon beendet." : Plans.Repeats(w.Kind) && v.Members.TrueForAll(m => m.Id == d.Id || w.Devices.Exists(r => r.Device == m.Id && r.LeftUtc is not null)) ? Last : null;
        return new(d.Id, d.Network, d.Name, d.CustomerName, d.SiteName, d.Href, state, label, note, row?.LeftUtc is null && why is null, row?.LeftUtc is not null && may && !over, why);
    }

    private const string Last = "Sonst ist kein Gerät mehr in diesem Fenster. Lösche es oder schalte es aus.";

    // ---------- Ändern ----------

    /// <summary>Wen eine Änderung betrifft, für den Activity Feed.</summary>
    private async Task WriteAsync(MaintenanceWindowEntity w, IEnumerable<Device> members, string text, CancellationToken ct)
    {
        List<AuditTarget> whom = [];
        if (w.CustomerId is { } c) { if (await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c, ct) is { } customer) whom.Add(customer); }
        else if (w.SiteId is { } s) { if (await db.Sites.AsNoTracking().FirstOrDefaultAsync(x => x.Id == s, ct) is { } site) whom.Add(site); }
        else whom.AddRange(members.Take(MaxSays).Select(MaintenanceService.AuditOf));
        foreach (var target in whom.DefaultIfEmpty("")) await audit.WriteAsync("maintenance.window", target, text, ct);
    }

    /// <summary>Trägt die Zeiten aus dem Formular ein.</summary>
    /// <returns>Was daran nicht geht, sonst null.</returns>
    private string? Fill(MaintenanceWindowEntity w, TimeZoneInfo zone, string? name, string? description, string? type, DateTime? from, DateTime? to, int days, int day, string? start, int minutes, bool onlyAlarms)
    {
        var now = time.GetUtcNow();
        name = name?.Trim() ?? ""; description = description?.Trim() ?? "";
        if (name.Length > Plans.MaxName) return $"Der Name ist zu lang, höchstens {Plans.MaxName} Zeichen.";
        if (description.Length > Plans.MaxDescription) return $"Die Beschreibung ist zu lang, höchstens {Plans.MaxDescription} Zeichen.";
        if (Plans.Kinds.All(k => k.Key != type)) return "Diese Art von Wartung gibt es nicht.";
        var known = w.Id != default;
        if (known && w.Kind != type && Plans.Standby is var standby && (w.Kind == standby || type == standby)) return "Von und zu Hot Standby lässt sich eine Wartung nicht umstellen. Lege dafür eine neue an.";
        if (known && w.Origin == Plans.Update && type != Plans.Once) return "Ein Update-Neustart ist immer einmalig.";
        var before = (w.Kind, w.StartUtc, w.EndUtc, w.Days, w.MonthDay, w.StartMinute, w.Minutes);
        (w.Name, w.Description, w.PauseChecks) = (name, description, !onlyAlarms);
        if (type == Plans.Once)
        {
            // Die Felder kennen keine Sekunden. Wer sie nicht ändert, soll nichts verschieben.
            DateTimeOffset? Read(DateTime? value, DateTimeOffset? old) => value is not { } v ? null : old is { } o && Local(o, zone) == v.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) ? old : ScheduleZones.ToUtc(v, zone);
            var wasOnce = w.Kind == Plans.Once;
            w.StartUtc = Read(from, wasOnce ? w.StartUtc : null) ?? (known && wasOnce ? w.StartUtc : now);
            w.EndUtc = Read(to, wasOnce ? w.EndUtc : null);
        }
        else if (type != Plans.Standby) (w.StartUtc, w.EndUtc) = (null, null);
        else w.StartUtc ??= now;
        w.Kind = type!;
        (w.Days, w.MonthDay) = (type == Plans.Weekly ? days : 0, type == Plans.Monthly ? day : 0);
        (w.StartMinute, w.Minutes) = Plans.Repeats(type!) ? (FixedTime.Parse(start) ?? -1, minutes) : (0, 0);
        if (Plans.Problem(w) is { } why) return why;
        if (before == (w.Kind, w.StartUtc, w.EndUtc, w.Days, w.MonthDay, w.StartMinute, w.Minutes)) return null;
        if (w.Kind == Plans.Once && w.EndUtc <= now) return "Das Ende liegt in der Vergangenheit.";
        // Mit neuen Zeiten beginnt es von vorn, auch wenn es schon beendet war.
        if (w.EndedUtc is not null || known && before.Kind == Plans.Once && before.EndUtc <= now) foreach (var r in w.Devices) (r.LeftUtc, r.LeftBy, r.AwayUtc, r.BackUtc) = (null, null, null, null);
        (w.EndedUtc, w.SkipUntilUtc) = (null, null);
        foreach (var r in w.Devices) r.SkipUntilUtc = null;
        return null;
    }

    /// <summary>Früher gab es nur wöchentliche. Wer über die API nur Wochentage angibt, bekommt sie weiter.</summary>
    private static string TypeOf(string? type, int days) => !string.IsNullOrEmpty(type) ? type : days != 0 ? Plans.Weekly : Plans.Once;

    /// <param name="kind">customer, site, device oder network, dann gilt es für alles dort. Ohne Angabe zählen die Geräte in <paramref name="devices"/>.</param>
    /// <param name="devices">Kennungen mit Komma getrennt, Geräte mit Agent und Netzwerkgeräte.</param>
    /// <param name="from">Beginn einer einmaligen Wartung in Ortszeit. Leer = jetzt.</param>
    /// <param name="to">Ende einer einmaligen Wartung. Leer = bis auf Weiteres.</param>
    /// <param name="start">Uhrzeit einer wiederkehrenden Wartung.</param>
    public async Task<IActionResult> OnPostCreateAsync(string? kind, Guid id, string? devices, string? name, string? description, string? type, DateTime? from, DateTime? to, int? days, int? day, string? start, int? minutes, bool? onlyAlarms, CancellationToken ct)
    {
        MaintenanceWindowEntity w = new() { Enabled = true };
        List<Device> members;
        TimeZoneInfo zone;
        var right = RightFor(TypeOf(type, days ?? 0));
        if (!string.IsNullOrEmpty(kind))
        {
            if (await PlaceAsync(kind, id, right, ct) is not { } p) return NotFound();
            zone = p.Zone;
            if (kind == "customer") w.CustomerId = id; else if (kind == "site") w.SiteId = id; else w.Devices.Add(new() { AgentId = kind == "device" ? id : null, NetworkDeviceId = kind == "network" ? id : null });
            members = kind is "customer" or "site" ? [] : await maintenance.DevicesAsync(db, [w], ct);
        }
        else
        {
            var ids = (devices ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var g) ? g : default).Where(g => g != default).Distinct().ToList();
            if (ids.Count == 0) return Answer(false, "Bitte mindestens ein Gerät auswählen.");
            if (ids.Count > MaxDevices) return Answer(false, $"Mehr als {MaxDevices} Geräte gehen nicht auf einmal.");
            var access = await userAccess.GetAsync(ct);
            members = await maintenance.DevicesAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), db.NetworkDevices.Where(d => ids.Contains(d.Id)), ct);
            if (members.Count != ids.Count || members.Exists(d => !access.Has(right, d.Customer))) return NotFound();
            w.Devices.AddRange(members.Select(d => new MaintenanceWindowDeviceEntity { AgentId = d.Network ? null : d.Id, NetworkDeviceId = d.Network ? d.Id : null }));
            zone = maintenance.ZoneOf(w, members);
        }
        if (Fill(w, zone, name, description, TypeOf(type, days ?? 0), from, to, days ?? 0, day ?? 0, start, minutes ?? 0, onlyAlarms ?? true) is { } why) return Answer(false, why);
        var now = time.GetUtcNow();
        var live = db.MaintenanceWindows.Where(x => x.EndedUtc == null && (x.Kind != Plans.Once || x.EndUtc == null || x.EndUtc > now) && x.RuleId == null);
        var own = w.Devices.Select(r => r.Device).ToList();
        var most = w.CustomerId is { } c ? await live.CountAsync(x => x.CustomerId == c, ct) : w.SiteId is { } s ? await live.CountAsync(x => x.SiteId == s, ct)
            : (await live.Where(x => x.CustomerId == null && x.SiteId == null).SelectMany(x => x.Devices).Select(d => d.AgentId ?? d.NetworkDeviceId).Where(d => own.Contains(d!.Value)).ToListAsync(ct)).GroupBy(d => d).Select(g => g.Count()).DefaultIfEmpty().Max();
        if (most >= Plans.MaxPerTarget) return Answer(false, $"Mehr als {Plans.MaxPerTarget} Wartungsfenster gehen nicht.");
        (w.Id, w.CreatedUtc, w.CreatedBy, w.UpdatedUtc, w.UpdatedBy) = (Guid.CreateVersion7(), now, By, now, By);
        db.MaintenanceWindows.Add(w);
        await db.SaveChangesAsync(ct);
        await maintenance.RunAsync(false, CancellationToken.None);
        await WriteAsync(w, members, $"angelegt: {w.Name}, {Describe(w, zone)}", ct);
        return Answer(true, Plans.Current(w, zone, now) is not null ? "Wartungsmodus ist an." : "Wartungsfenster angelegt.", w.Id);
    }

    private static string Describe(MaintenanceWindowEntity w, TimeZoneInfo zone)
        => w.Kind == Plans.Once ? $"{Maintenance.Stamp(w.StartUtc!.Value, zone)} {(w.EndUtc is { } end ? "bis " + Maintenance.Stamp(end, zone) : "bis auf Weiteres")}" : Plans.Text(w);

    /// <summary>Fenster zum Ändern laden.</summary>
    /// <param name="right">null = das Recht für diese Art von Wartung.</param>
    private async Task<(View? View, IActionResult? Denied)> EditAsync(Guid window, string? right, CancellationToken ct)
    {
        if (await ViewAsync(window, ct, track: true) is not { } v) return (null, Answer(false, Gone));
        if (v.Window.RuleId is not null) return (null, Answer(false, "Dieses Fenster kommt aus einer Zuweisung und wird dort geändert."));
        return May(v, right ?? RightFor(v.Window.Kind)) ? (v, null) : (null, Forbid());
    }

    /// <param name="type">Leer = bleibt.</param>
    /// <param name="enabled">Leer = bleibt.</param>
    public async Task<IActionResult> OnPostSaveAsync(Guid window, string? name, string? description, string? type, DateTime? from, DateTime? to, int? days, int? day, string? start, int? minutes, bool? onlyAlarms, bool? enabled, CancellationToken ct)
    {
        var (v, denied) = await EditAsync(window, null, ct);
        if (v is null) return denied!;
        var w = v.Window;
        // Wer nur einmalige Wartungen darf, macht daraus keine wiederkehrende.
        if (!string.IsNullOrEmpty(type) && type != w.Kind && !May(v, RightFor(type))) return Forbid();
        // Zeigt das Formular einen übersetzten Text und niemand ändert ihn, bleibt der ursprüngliche.
        if (name == Texts.Say(w.Name)) name = w.Name;
        if (description == Texts.Say(w.Description)) description = w.Description;
        // Wer über die API nur den Namen ändert, soll die Zeiten nicht noch einmal nennen müssen.
        if (string.IsNullOrEmpty(type) && (from, to, days, day, start, minutes) == (null, null, null, null, null, null))
            (from, to, days, day, start, minutes) = (w.StartUtc is { } f ? LocalTime(f, v.Zone) : null, w.EndUtc is { } t ? LocalTime(t, v.Zone) : null, w.Days, w.MonthDay, Plans.TimeText(w.StartMinute), w.Minutes);
        if (Fill(w, v.Zone, name, description, string.IsNullOrEmpty(type) ? w.Kind : type, from, to, days ?? 0, day ?? 0, start, minutes ?? 0, onlyAlarms ?? !w.PauseChecks) is { } why) return Answer(false, why);
        if (enabled is { } on && on != w.Enabled) (w.Enabled, w.SkipUntilUtc) = (on, null);
        (w.UpdatedUtc, w.UpdatedBy) = (time.GetUtcNow(), By);
        await db.SaveChangesAsync(ct);
        await maintenance.RunAsync(false, CancellationToken.None);
        await WriteAsync(w, v.Members, $"geändert: {w.Name}, {Describe(w, v.Zone)}{(w.Enabled ? "" : ", ausgeschaltet")}", ct);
        return Answer(true, "Gespeichert.", w.Id);
    }

    public async Task<IActionResult> OnPostToggleAsync(Guid window, bool on, CancellationToken ct)
    {
        var (v, denied) = await EditAsync(window, null, ct);
        if (v is null) return denied!;
        (v.Window.Enabled, v.Window.SkipUntilUtc, v.Window.UpdatedUtc, v.Window.UpdatedBy) = (on, null, time.GetUtcNow(), By);
        await db.SaveChangesAsync(ct);
        await maintenance.RunAsync(false, CancellationToken.None);
        await WriteAsync(v.Window, v.Members, $"{(on ? "eingeschaltet" : "ausgeschaltet")}: {v.Window.Name}", ct);
        return Answer(true, on ? "Eingeschaltet." : "Ausgeschaltet.", window);
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid window, CancellationToken ct)
    {
        var (v, denied) = await EditAsync(window, Permissions.DevicesMaintenanceDelete, ct);
        if (v is null) return denied!;
        db.MaintenanceWindows.Remove(v.Window);
        await db.SaveChangesAsync(ct);
        await maintenance.RunAsync(false, CancellationToken.None);
        await WriteAsync(v.Window, v.Members, $"gelöscht: {v.Window.Name}", ct);
        return Answer(true, $"„{v.Window.Name}“ gelöscht.");
    }

    /// <summary>Ein Gerät aus dem Fenster nehmen. Für die anderen gilt es weiter.</summary>
    public Task<IActionResult> OnPostLeaveAsync(Guid window, Guid device, CancellationToken ct) => MoveAsync(window, device, true, ct);
    /// <summary>Ein herausgenommenes Gerät wieder aufnehmen.</summary>
    public Task<IActionResult> OnPostJoinAsync(Guid window, Guid device, CancellationToken ct) => MoveAsync(window, device, false, ct);

    private async Task<IActionResult> MoveAsync(Guid window, Guid device, bool leave, CancellationToken ct)
    {
        if (await ViewAsync(window, ct, track: true) is not { } v) return Answer(false, Gone);
        if (v.Seen.Find(d => d.Id == device) is not { } d) return Answer(false, "Dieses Gerät gehört nicht zu dem Fenster.");
        if (!v.Access.Has(Permissions.DevicesMaintenanceExempt, d.Customer)) return Forbid();
        var part = PartOf(v, d);
        if (leave ? !part.CanLeave : !part.CanJoin) return Answer(false, part.Why ?? (leave ? "Das Gerät ist schon herausgenommen." : "Das Gerät ist schon dabei."));
        if (leave) MaintenanceService.TakeOut(v.Window, d, v.Members, time.GetUtcNow(), By);
        else { var row = MaintenanceService.RowOf(v.Window, d); (row.LeftUtc, row.LeftBy, row.AwayUtc, row.BackUtc) = (null, null, null, null); }
        await db.SaveChangesAsync(ct);
        await maintenance.RunAsync(false, CancellationToken.None);
        await audit.WriteAsync("maintenance.window", MaintenanceService.AuditOf(d), $"{(leave ? "Gerät aus Fenster entfernt" : "Gerät wieder aufgenommen")}: {v.Window.Name}", ct);
        return Answer(true, leave ? $"„{d.Name}“ ist nicht mehr in diesem Fenster." : $"„{d.Name}“ ist wieder in diesem Fenster.");
    }
}
