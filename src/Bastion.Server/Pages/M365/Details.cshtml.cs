using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.M365;

/// <summary>Ein Microsoft 365 eines Kunden (ab 0.115.0): was Bastion zuletzt gelesen hat, je Bereich ein Reiter, dazu seine Checks. Gezeichnet in m365.js. Verbinden und Trennen liegt beim Kunden.</summary>
public sealed partial class DetailsModel(BastionDbContext db, UserAccess userAccess, AuditLog audit, M365Tenants clouds, AgentConnectionTracker tracker, DemoMode demo) : PageModel
{
    public const string ChecksTab = "checks", RunsTab = "runs", TargetTab = "target", Overview = "overview";
    private static readonly Dictionary<string, string> Icons = new()
    {
        [M365Areas.Users] = "M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM2.5 20a6.5 6.5 0 0 1 13 0M16 4.5a3.5 3.5 0 0 1 0 6.5M18 14.5a6.5 6.5 0 0 1 3.5 5.5", [M365Areas.Security] = "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7zM9 12l2 2 4-4",
        [M365Areas.Licenses] = "M4 5h16v14H4zM8 10h8M8 14h5", [M365Areas.Mailboxes] = "M3 6h18v12H3zM3 7l9 7 9-7", [M365Areas.Storage] = "M4 6c0-2 16-2 16 0v12c0 2-16 2-16 0zM4 6c0 2 16 2 16 0M4 12c0 2 16 2 16 0",
        [M365Areas.Devices] = "M3 4h18v12H3zM8 20h8M12 16v4", [M365Areas.Apps] = "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z", [M365Areas.Health] = "M3 12h4l3-8 4 16 3-8h4", [M365Areas.Alerts] = "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7zM12 8v5M12 16v.5", [M365Areas.Audit] = "M12 7v5l3 2M3 12a9 9 0 1 0 3-6.7M3 4v4h4", [M365Areas.Domains] = "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18",
    };

    public M365TenantEntity Tenant { get; private set; } = new();
    public string Tab { get; private set; } = Overview;
    public bool CanConnect { get; private set; }
    public bool CanDisconnect { get; private set; }
    public bool CanRead { get; private set; }
    public bool OneRowTabs { get; private set; }
    public string Json { get; private set; } = "{}";
    public IEnumerable<(string Key, string Title, string Icon)> Tabs => [(Overview, "Übersicht", "M4 4h16v16H4zM8 8h8M8 12h8M8 16h5"), .. M365Areas.All.Take(2).Select(a => (a.Key, a.Title, Icons[a.Key])), (TargetTab, "Sollzustand", "M4 5h10M4 12h7M4 19h7M14 16l3 3 5-6"), .. M365Areas.All.Skip(2).Select(a => (a.Key, a.Title, Icons[a.Key])), (RunsTab, "Verlauf", "M4 6h16M4 12h16M4 18h10"), .. CanChecks ? [(ChecksTab, "Checks", "M4 12l5 5L20 6")] : Array.Empty<(string, string, string)>()];

    private async Task<IActionResult?> AuthorizeAsync(Guid id, string permission, CancellationToken ct)
    {
        var tenant = await db.M365Tenants.Include(t => t.Customer).FirstOrDefaultAsync(t => t.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (tenant is null || !access.Has(Permissions.M365View, tenant.CustomerId) || !access.Has(Permissions.CustomersView, tenant.CustomerId)) return NotFound();
        if (!access.Has(permission, tenant.CustomerId)) return Forbid();
        Tenant = tenant;
        return null;
    }

    public async Task<IActionResult> OnGetAsync(Guid id, string? tab, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        var access = await userAccess.GetAsync(ct);
        (CanConnect, CanDisconnect, CanRead) = (access.Has(Permissions.M365Connect, Tenant.CustomerId), access.Has(Permissions.M365Disconnect, Tenant.CustomerId), access.Has(Permissions.M365Read, Tenant.CustomerId));
        LoadChecks(access);
        OneRowTabs = await userAccess.GetOneRowTabsAsync(ct);
        Tab = Tabs.Any(t => t.Key == tab) ? tab! : Overview;
        // Der gewählte Reiter ist gleich dabei, dann steht er ohne Nachladen da.
        Json = Texts.Json(new { state = await StateAsync(ct), canConnect = CanConnect, canDisconnect = CanDisconnect, canRead = CanRead, devices = access.Has(Permissions.DevicesView, Tenant.CustomerId), can = Rights(access) });
        return Page();
    }

    private async Task<object> StateAsync(CancellationToken ct) => new { ok = true, tenant = M365Views.Head(Tenant, clouds.Reading(Tenant.Id), demo.Enabled), tiles = await M365Views.TilesAsync(db, Tenant, DateTimeOffset.UtcNow, ct) };

    /// <summary>Kopf und Übersicht.</summary>
    public async Task<IActionResult> OnGetStateAsync(Guid id, CancellationToken ct) => await AuthorizeAsync(id, Permissions.M365View, ct) ?? new JsonResult(await StateAsync(ct));

    /// <summary>Ein Bereich mit allem, was darin steht.</summary>
    /// <param name="area">users, security, licenses, mailboxes, storage, devices, apps, domains, alerts, audit oder health</param>
    public async Task<IActionResult> OnGetAreaAsync(Guid id, string? area, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.M365View, ct) is { } denied) return denied;
        if (area is null || M365Areas.All.All(a => a.Key != area)) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var data = await M365Views.AreaAsync(db, Tenant, area, tracker.IsConnected, DateTimeOffset.UtcNow, ct);
        // Wer die Geräte des Kunden nicht sehen darf, erfährt sie auch hier nicht.
        if (area == M365Areas.Devices && !access.Has(Permissions.DevicesView, Tenant.CustomerId) && data["data"]?["devices"] is JsonArray devices)
            foreach (var d in devices.OfType<JsonObject>()) { d.Remove("agent"); d.Remove("lacks"); }
        return Content(data.ToJsonString(M365Areas.Json), "application/json");
    }
}
