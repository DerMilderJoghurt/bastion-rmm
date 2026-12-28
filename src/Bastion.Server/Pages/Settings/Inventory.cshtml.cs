using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>„Inventar &amp; Aufträge“ (ab 0.97.0): was die Agents wann melden und wie lange Aufträge auf sie warten. Stand vorher unter „Überwachung“ und „Allgemein“.</summary>
[RequirePermission(Permissions.SettingsInventoryView, global: true, Change = Permissions.SettingsInventory)]
public sealed class InventoryModel(BastionDbContext db, PublicIpSettings publicIp, InventorySettings inventory, InventorySync sync, ExtensionCatalog agents, QueueSettings queue, AutomaticReturn returns, AuditLog audit) : PageModel
{
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
        => OldAgents = (await db.Agents.Select(a => a.AgentVersion).ToListAsync(ct)).Count(v => !AgentFeatures.Supports(v, AgentFeatures.InventoryIntervalMinVersion));

    public int InventoryMinutes => inventory.Minutes;
    /// <summary>Geräte, deren Agent die Einstellung noch nicht kennt.</summary>
    public int OldAgents { get; private set; }

    public FullInventoryPlan Full => sync.Plan;

    public async Task<IActionResult> OnPostInventoryAsync(int minutes, int full, string? when, string? at, bool catchUp, CancellationToken ct)
    {
        if (minutes is < InventorySettings.Min or > InventorySettings.Max || full is < 1 or > FullInventoryPlan.MaxHours) return BadRequest();
        var plan = new FullInventoryPlan(full, when == "fixed" ? Bastion.Server.Assignments.FixedTime.Parse(at) : null, catchUp || when != "fixed").Clean();
        if (inventory.Minutes is var old && old != minutes)
        {
            await inventory.SaveAsync(db, minutes, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Inventarisierung: {InventorySettings.Text(old)} → {InventorySettings.Text(minutes)}", ct);
            await agents.PushAsync();
        }
        if (sync.Plan is var before && before != plan)
        {
            await sync.SaveAsync(db, plan, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Voller Inventar-Abgleich: {before.Text} → {plan.Text}", ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    public bool PublicIpLookup => publicIp.Enabled;

    public async Task<IActionResult> OnPostPublicIpAsync(bool on, CancellationToken ct)
    {
        if (publicIp.Enabled != on)
        {
            await publicIp.SaveAsync(db, on, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Öffentliche IP im Internet abfragen: {(on ? "ein" : "aus")}", ct);
        }
        Message = on ? "Die öffentliche IP kommt mit der nächsten Inventarisierung." : "Die Abfrage ist ausgeschaltet.";
        return RedirectToPage();
    }

    public bool ReturnsAutomatically => returns.Enabled;

    /// <summary>Früheren Eintrag nach einer Neuinstallation von selbst übernehmen (ab 0.91.0).</summary>
    public async Task<IActionResult> OnPostReturnAsync(bool on, CancellationToken ct)
    {
        if (returns.Enabled != on)
        {
            await returns.SaveAsync(db, on, ct);
            await audit.WriteAsync("settings.general", null, $"Früheren Eintrag automatisch übernehmen: {(on ? "ein" : "aus")}", ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    public QueueSettings Queue => queue;

    /// <summary>Wie lange Aufträge für Geräte warten, die offline sind (ab 0.70.4). Was schon wartet, behält seine Frist.</summary>
    public async Task<IActionResult> OnPostQueueAsync(int days, CancellationToken ct)
    {
        if (!QueueSettings.IsValid(days)) return BadRequest();
        if (queue.Days != days)
        {
            var change = $"Vorgemerkte Aufträge verfallen nach {QueueSettings.DaysText(queue.Days)} → {QueueSettings.DaysText(days)}";
            await queue.SaveAsync(db, days, ct);
            await audit.WriteAsync("settings.general", null, change, ct);
        }
        Message = "Gespeichert. Die neue Frist gilt für alles, was ab jetzt vorgemerkt wird.";
        return RedirectToPage();
    }
}
