using System.Globalization;
using System.Text;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Sites;

/// <summary>Ausfallbericht eines Standorts für den Internetanbieter (ab 0.83.0).</summary>
public sealed class OutagesModel(BastionDbContext db, UserAccess userAccess, LogRetention retention, TimeProvider time) : PageModel
{
    public SiteEntity Site { get; private set; } = new();
    public OutageReport Report { get; private set; } = null!;
    /// <summary>Erster und letzter Tag, in der Zeitzone des Servers.</summary>
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    /// <summary>Kürzere Ausfälle zählen nicht.</summary>
    [BindProperty(SupportsGet = true)] public int Min { get; set; } = 1;
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.Local).DateTime);
    /// <summary>Weiter zurück ist nichts mehr gespeichert.</summary>
    public bool Shortened { get; private set; }

    private async Task<bool> LoadAsync(Guid id, CancellationToken ct)
    {
        var site = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (site is null || !(await userAccess.GetAsync(ct)).Has(Permissions.DevicesViewReports, site.CustomerId)) return false;
        Site = site;
        if (!OutageReport.MinMinutes.Contains(Min)) Min = 1;
        if (To is null || To > Today) To = Today;
        if (From is null || From > To) From = To.Value.AddDays(-29);
        if (From < To.Value.AddDays(-366)) From = To.Value.AddDays(-366);
        var now = time.GetUtcNow();
        var (start, end) = (Midnight(From.Value), Midnight(To.Value.AddDays(1)));
        Report = await OutageReport.LoadAsync(db, site, start, end < now ? end : now, Min, retention.Limit(LogRetention.Availability, now), ct);
        Shortened = Report.From > start;
        return true;
    }

    /// <summary>Tagesbeginn in der Zeitzone des Servers, als UTC: Etwas anderes nimmt PostgreSQL in einer Abfrage nicht an.</summary>
    public static DateTimeOffset Midnight(DateOnly day, TimeZoneInfo? zone = null) { var t = day.ToDateTime(TimeOnly.MinValue); return new DateTimeOffset(t, (zone ?? TimeZoneInfo.Local).GetUtcOffset(t)).ToUniversalTime(); }
    public static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);
    public string Address => string.Join(", ", new[] { Site.Street, $"{Site.Zip} {Site.City}".Trim() }.Where(x => !string.IsNullOrWhiteSpace(x)));

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct) => await LoadAsync(id, ct) ? Page() : NotFound();

    public async Task<IActionResult> OnGetExportAsync(Guid id, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        var csv = new StringBuilder("\ufeffArt;Beginn;Ende;Dauer;Dauer in Minuten;Hinweis\r\n");
        void Line(string kind, DateTimeOffset start, DateTimeOffset? end, TimeSpan length, string note)
            => csv.AppendJoin(';', new[] { kind, Time(start), end is { } e ? Time(e) : "dauert an", OutageReport.Text(length), length.TotalMinutes.ToString("0", CultureInfo.InvariantCulture), note }.Select(AuditPage.Csv)).Append("\r\n");
        foreach (var o in Report.Outages) Line("Ausfall", o.Start, o.End, o.Duration, o.Elsewhere ? "Auch andere Standorte waren weg, zählt nicht mit" : "");
        foreach (var f in Report.Faults) Line("Störung", f.Start, f.End, f.Duration, $"{f.Device}: {f.Message}");
        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", $"ausfaelle-{From:yyyy-MM-dd}-bis-{To:yyyy-MM-dd}.csv");
    }

    /// <summary>Text zum Einfügen in eine Mail oder ein Kontaktformular.</summary>
    public string Letter()
    {
        var text = new StringBuilder();
        text.AppendLine($"Ausfälle des Internetanschlusses, {Time(Report.From)} bis {Time(Report.To)}");
        text.AppendLine($"Standort: {Site.Name}{(Address.Length > 0 ? ", " + Address : "")}");
        var rows = Report.Counted.OrderBy(o => o.Start).ToList();
        text.AppendLine(rows.Count == 0 ? "Keine Ausfälle." : $"{rows.Count} {(rows.Count == 1 ? "Ausfall" : "Ausfälle")}, zusammen {OutageReport.Text(Report.Total)}, der längste {OutageReport.Text(Report.Longest)}.");
        text.AppendLine();
        for (var i = 0; i < rows.Count; i++) text.AppendLine($"{i + 1}. {Time(rows[i].Start)} bis {(rows[i].End is { } end ? Time(end) : "jetzt")} ({OutageReport.Text(rows[i].Duration)})");
        if (Report.Faults.Count > 0)
        {
            text.AppendLine().AppendLine("Vor Ort gemessene Störungen:");
            foreach (var f in Report.Faults.OrderBy(f => f.Start).Take(200)) text.AppendLine($"- {Time(f.Start)} bis {Time(f.End)} ({OutageReport.Text(f.Duration)}): {f.Message}");
        }
        return text.AppendLine().Append($"Zeitzone: {Bastion.Server.Assignments.ScheduleZone.Name(TimeZoneInfo.Local)}").ToString();
    }
}
