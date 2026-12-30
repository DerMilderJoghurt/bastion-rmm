using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Reiter „Ausgenommene Dienste“ (ab 0.70.2).</summary>
public sealed partial class MonitoringModel
{
    private sealed record ServiceRow(string Name, string Title, int Devices);

    /// <summary>Alle Dienste, die der Benutzer sehen darf, je Name und Anzeigename einmal.</summary>
    private async Task<List<ServiceRow>> ServicesAsync(EffectiveAccess access, CancellationToken ct)
    {
        var ids = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.ServicesView).Where(a => a.RemovalRequestedUtc == null).Select(a => a.Id).ToArrayAsync(ct);
        return await db.Database.SqlQuery<ServiceRow>($"""
            SELECT p->>'name' AS "Name", coalesce(p->>'displayName', '') AS "Title", count(DISTINCT a.id)::int AS "Devices"
              FROM agents a CROSS JOIN LATERAL jsonb_path_query(a.services_json, '$[*]') p
             WHERE a.id = ANY({ids}) AND jsonb_typeof(p) = 'object' AND btrim(p->>'name') <> '' GROUP BY 1, 2
            """).ToListAsync(ct);
    }

    /// <summary>Was die Einträge im Eingabefeld gerade treffen, auch vor dem Speichern.</summary>
    public async Task<IActionResult> OnPostServiceHitsAsync(string? entries, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.ServicesView)) return new JsonResult(new { denied = true });
        var list = ServiceExclusions.Parse(entries);
        var hits = (await ServicesAsync(access, ct)).Select(s => (Service: s, Entry: ServiceExclusions.Match(list, s.Name, s.Title))).Where(x => x.Entry is not null)
            .OrderBy(x => x.Service.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        // Ein Eintrag, den schon ein früherer abdeckt, hat trotzdem Treffer.
        var used = hits.Select(x => x.Entry!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var empty = list.Where(e => !used.Contains(e) && !hits.Any(h => ServiceExclusions.Match([e], h.Service.Name, h.Service.Title) is not null)).ToList();
        var devices = hits.Count == 0 ? 0 : await DevicesWithAsync(access, hits.Select(h => h.Service.Name).ToArray(), null).CountAsync(ct);
        return new JsonResult(new { services = hits.Count, devices, rows = hits.Take(2000).Select(x => new { x.Service.Name, x.Service.Title, entry = x.Entry, x.Service.Devices }), empty });
    }

    private IQueryable<AgentEntity> DevicesWithAsync(EffectiveAccess access, string[] names, string? title)
        => UserAccess.FilterDevices(db.Agents.FromSql($"""
            SELECT * FROM agents WHERE archived_utc IS NULL AND EXISTS (SELECT 1 FROM jsonb_path_query(services_json, '$[*]') p WHERE jsonb_typeof(p) = 'object' AND p->>'name' = ANY({names}) AND ({title}::text IS NULL OR coalesce(p->>'displayName', '') = {title}::text))
            """).AsNoTracking(), access, Permissions.ServicesView).Where(a => a.RemovalRequestedUtc == null);

    public async Task<IActionResult> OnGetServiceDevicesAsync(string name, string? title, CancellationToken ct)
        => new JsonResult(await DevicesWithAsync(await userAccess.GetAsync(ct), [name], title ?? "").OrderBy(a => a.Hostname).Take(2000)
            .Select(a => new { a.Id, Name = a.Hostname, Customer = a.Site!.Customer!.Name, Site = a.Site.Name }).ToListAsync(ct));

    public async Task<IActionResult> OnPostServicesAsync(string? entries, CancellationToken ct)
    {
        var (added, removed) = await exclusions.SaveAsync(db, entries, ct);
        if (added + removed > 0) await audit.WriteAsync("settings.services", null, $"{added} dazu, {removed} entfernt, jetzt {exclusions.Entries.Count}", ct);
        Message = "Liste gespeichert.";
        return RedirectToPage(new { tab = "services" });
    }
}
