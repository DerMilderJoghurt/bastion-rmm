using System.Diagnostics;
using Bastion.Server.About;
using Bastion.Server.Api;
using Bastion.Server.Branding;
using Bastion.Server.Data;
using Bastion.Server.Errors;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Server.Upkeep;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

/// <summary>
/// „Über …“ (ab 0.98.0): Version, Kontakt, Lizenz und Komponenten für jeden Angemeldeten, das Fehler-Protokoll nur mit eigenem Recht.
/// Der Name kommt aus dem Branding, dass Bastion RMM darunter steckt, bleibt auch mit eigenem Namen lesbar.
/// </summary>
public sealed class AboutModel(BastionDbContext db, UserAccess users, AuditLog audit, ErrorLogWriter writer, AgentReleases releases, ConnectSetup connect, BrandSettings brand, IOptions<BastionOptions> options, ILogger<AboutModel> logger) : PageModel
{
    /// <summary>Eine Zeile im Fehler-Protokoll, so wie sie Tabelle, Fenster und API zeigen.</summary>
    /// <param name="Cause">Ausnahme und Code oder der Grund, etwa das fehlende Recht.</param>
    /// <param name="Status">Antwort des Servers, 0 = keine.</param>
    /// <param name="Label">Was im Feld „Status“ steht.</param>
    /// <param name="Way">GET, POST, „Agent-Verbindung“ oder „Hintergrund“.</param>
    public sealed record ErrorRow(Guid Id, string Title, string Cause, int Status, string Label, string Badge, string Place, string Way, IReadOnlyList<Person> Who, long Count, DateTimeOffset FirstUtc, DateTimeOffset LastUtc)
    {
        public string FirstAt => At(FirstUtc);
        public string LastAt => At(LastUtc);
    }

    /// <param name="Label">Name, bei API-Keys und KI-Programmen mit der Art davor.</param>
    /// <param name="Href">Seite des Geräts, wenn der Benutzer sie öffnen darf.</param>
    public sealed record Person(string Label, string Type, string? Href, string? AgentVersion);

    private static readonly DateTimeOffset Started = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    public bool CanErrors { get; private set; }
    public bool CanApi { get; private set; }
    public IReadOnlyList<ErrorRow> Errors { get; private set; } = [];
    public IReadOnlyList<Component> Parts { get; private set; } = [];
    public string Postgres { get; private set; } = "";
    public string? AgentVersion => releases.All.FirstOrDefault(r => r.Released)?.Version;
    public string? ConnectVersion => connect.Version;
    public string Platform => Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true" ? "Docker" : OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
    public DateTimeOffset StartedUtc => Started;
    public BrandSettings Brand => brand;
    public string SourceUrl => options.Value.SourceUrl;
    [TempData] public string? Message { get; set; }

    public static string At(DateTimeOffset time) => time.ToLocalTime().ToString("dd.MM.yyyy, HH:mm");

    /// <summary>„1 Tag, 15 Stunden“, nur die zwei größten Einheiten.</summary>
    public static string Uptime(TimeSpan time)
    {
        static string Unit(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        string days = Unit(time.Days, "Tag", "Tage"), hours = Unit(time.Hours, "Stunde", "Stunden"), minutes = Unit(time.Minutes, "Minute", "Minuten");
        if (time.Days > 0) return time.Hours > 0 ? $"{days}, {hours}" : days;
        if (time.Hours > 0) return time.Minutes > 0 ? $"{hours}, {minutes}" : hours;
        return time.Minutes > 0 ? minutes : "Weniger als eine Minute";
    }

    /// <summary>Datei im Quellcode. Den Aufbau solcher Adressen kennt Bastion nur bei GitHub.</summary>
    public string? SourceFile(string name) => Uri.TryCreate(SourceUrl, UriKind.Absolute, out var uri) && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? $"{SourceUrl.TrimEnd('/')}/blob/main/{name}" : null;

    public async Task OnGetAsync(CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        (CanErrors, CanApi) = (access.HasGlobal(Permissions.ErrorsView), access.HasGlobal(Permissions.Any.ApiManage));
        Postgres = await UpdateChecks.PostgresVersionAsync(db, ct);
        Parts = Components.All(Postgres);
        if (CanErrors) Errors = await RowsAsync(access, ct);
    }

    /// <summary>Komponenten für die API.</summary>
    public async Task<IActionResult> OnGetComponentsAsync(CancellationToken ct)
        => new JsonResult(Components.All(await UpdateChecks.PostgresVersionAsync(db, ct)).Select(c => new { c.Name, c.Version, c.Area, c.Use, c.License, c.Url }));

    /// <summary>Das ganze Protokoll für die API, ohne technische Angaben.</summary>
    public async Task<IActionResult> OnGetErrorsAsync(CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        return access.HasGlobal(Permissions.ErrorsView) ? new JsonResult(await RowsAsync(access, ct)) : Forbid();
    }

    /// <summary>Ein Eintrag mit Erklärung und technischen Angaben.</summary>
    public async Task<IActionResult> OnGetErrorAsync(Guid id, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        if (!access.HasGlobal(Permissions.ErrorsView)) return Forbid();
        await writer.FlushAsync(ct);
        if (await db.ServerErrors.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct) is not { } error) return NotFound();
        var row = (await ShapeAsync([error], access, ct))[0];
        var said = ErrorTexts.Of(error);
        return new JsonResult(new { row.Id, row.Title, said.Text, said.Advice, row.Cause, row.Status, row.Label, row.Badge, row.Place, row.Way, row.Who, row.Count, row.FirstUtc, row.LastUtc, row.FirstAt, row.LastAt, error.Version, reason = error.Message, error.Detail });
    }

    public async Task<IActionResult> OnPostDeleteErrorAsync(Guid id, CancellationToken ct)
    {
        if (!(await users.GetAsync(ct)).HasGlobal(Permissions.ErrorsViewDelete)) return Forbid();
        var error = await db.ServerErrors.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (error is null || await writer.DeleteAsync(db, id, ct) == 0) return InnerCall.Of(HttpContext) is not null ? NotFound() : Done("Der Eintrag war schon gelöscht.");
        var title = ErrorTexts.Of(error).Title;
        await audit.WriteAsync("errors.delete", title, $"{ErrorTexts.StatusOf(error)}, {ErrorTexts.Place(error)}, {error.Count} ×", ct);
        logger.LogInformation("Fehler-Protokoll: Eintrag „{Title}“ ({Id}) gelöscht von {User}", title, id, users.UserName);
        return Done("Eintrag gelöscht.");
    }

    public async Task<IActionResult> OnPostClearErrorsAsync(CancellationToken ct)
    {
        if (!(await users.GetAsync(ct)).HasGlobal(Permissions.ErrorsViewDelete)) return Forbid();
        var gone = await writer.DeleteAsync(db, null, ct);
        if (gone > 0) await audit.WriteAsync("errors.clear", "Fehler-Protokoll", gone == 1 ? "1 Eintrag" : $"{gone} Einträge", ct);
        logger.LogInformation("Fehler-Protokoll: {Count} Einträge gelöscht von {User}", gone, users.UserName);
        return Done("Fehler-Protokoll geleert.");
    }

    private RedirectToPageResult Done(string message)
    {
        Message = message;
        return RedirectToPage(new { tab = "errors" });
    }

    private async Task<List<ErrorRow>> RowsAsync(EffectiveAccess access, CancellationToken ct)
    {
        // Was gerade erst passiert ist, soll schon dabei sein.
        await writer.FlushAsync(ct);
        return await ShapeAsync(await db.ServerErrors.AsNoTracking().OrderByDescending(e => e.LastUtc).ThenBy(e => e.Id).Take(ErrorLog.Max).ToListAsync(ct), access, ct);
    }

    private async Task<List<ErrorRow>> ShapeAsync(List<ServerErrorEntity> errors, EffectiveAccess access, CancellationToken ct)
    {
        var who = errors.ToDictionary(e => e.Id, e => ErrorWho.Parse(e.WhoJson));
        var ids = who.Values.SelectMany(w => w).Where(w => w.Kind == ErrorWho.Device).Select(w => w.Id).OfType<Guid>().Distinct().ToList();
        var devices = ids.Count == 0 ? [] : await UserAccess.FilterDevices(db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)), access, Permissions.DevicesView).Select(a => new { a.Id, a.AgentVersion }).ToDictionaryAsync(a => a.Id, a => a.AgentVersion, ct);
        Person Shape(ErrorWho w) => w.Id is { } id && devices.TryGetValue(id, out var version) ? new(w.Name, w.Kind, $"/devices/{id}", version) : new(ErrorTexts.Who(w), w.Kind, null, null);
        return [.. errors.Select(e => new ErrorRow(e.Id, ErrorTexts.Of(e).Title, ErrorTexts.Kind(e), e.Status, ErrorTexts.StatusOf(e), ErrorTexts.Badge(e), ErrorTexts.Place(e), ErrorTexts.Way(e), [.. who[e.Id].Select(Shape)], e.Count, e.FirstUtc, e.LastUtc))];
    }
}
