using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.RustDesk;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>RustDesk global und je Kunde, dazu die Geräte mit ihrem Stand (ab 0.62.0).</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class RustDeskModel(BastionDbContext db, RustDeskService rustDesk, RustDeskVersions versions, RustDeskUpdates updates, AgentConnectionTracker tracker, AuditLog audit) : PageModel
{
    public sealed record CustomerRow(Guid Id, string Name, string Number, string[] Tags, RustDeskRule? Own);
    public sealed record DeviceRow(Guid Id, string Name, string Customer, string Access, bool OwnAccess, string Label, string Style, string? Hint, string? RustDeskId, string? Version, bool Foreign, bool Online);

    public RustDeskRule Global => rustDesk.Global;
    public IReadOnlyList<CustomerRow> Customers { get; private set; } = [];
    public IReadOnlyList<string> AllTags { get; private set; } = [];
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var rows = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, c.Number, c.Tags, c.RustDeskJson }).ToListAsync(ct);
        Customers = rows.Select(c => new CustomerRow(c.Id, c.Name, c.Number, c.Tags, RustDeskRule.Parse(c.RustDeskJson))).ToList();
        AllTags = rows.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

        var states = await db.RustDeskDevices.AsNoTracking().ToDictionaryAsync(r => r.AgentId, ct);
        var agents = await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).OrderBy(a => a.Hostname).ToListAsync(ct);
        Devices = agents.Select(a => Row(a, states.GetValueOrDefault(a.Id))).OfType<DeviceRow>().ToList();
    }

    private DeviceRow? Row(AgentEntity agent, RustDeskDeviceEntity? row)
    {
        if (!RustDeskPackages.Exists(agent.OsPlatform, agent.Architecture)) return null;
        var rule = rustDesk.RuleFor(agent);
        var access = rule.AccessFor(agent, row?.Access);
        if (access == RustDeskRule.Off && row?.Access is null) return null; // dort spielt RustDesk keine Rolle
        var blocked = Pages.Devices.DetailsModel.BlockedReason(agent, rule, row);
        var (label, style) = row?.State switch
        {
            _ when row is { Access: RustDeskRule.Off, Removing: true, State: not RustDeskState.Failed } => ("Wird entfernt", "info"),
            _ when access == RustDeskRule.Off => (row is { Wanted: true, Removing: false } ? "Installiert, Zugriff aus" : "Aus", "outline"),
            _ when !RustDeskService.Supports(agent) => ("Agent zu alt", "warn"),
            _ when row?.Choice == RustDeskService.Leave => ("Unberührt", "outline"),
            _ when row is { Removing: true, State: not RustDeskState.Failed } => ("Wird entfernt", "info"),
            _ when row is null or { Wanted: false, Removing: false, Choice: null, State: not RustDeskState.Present } => ("Nicht installiert", "outline"),
            RustDeskState.Ready when blocked is null => (row!.Choice == RustDeskService.UseExisting ? "Vorhandenes in Nutzung" : "Bereit", row.Message is null ? "ok" : "warn"),
            RustDeskState.Present => ("Bereits installiert", "info"),
            RustDeskState.Installing => ("Wird installiert", "info"),
            RustDeskState.Waiting => ("Wartet auf RustDesk", "warn"),
            RustDeskState.Unsupported => ("Nicht möglich", "warn"),
            RustDeskState.Failed => ("Fehler", "bad"),
            _ => ("Wartet auf Gerät", "outline"),
        };
        return new(agent.Id, agent.Hostname, agent.Site?.Customer?.Name ?? "Nicht zugeordnet", RustDeskRule.Label(access), row?.Access is not null, label, style, access == RustDeskRule.Off ? null : blocked ?? row?.Message, row?.RustDeskId, row?.Version,
            access != RustDeskRule.Off && (row?.State == RustDeskState.Present || row?.Choice is not null), tracker.IsConnected(agent.Id));
    }

    public async Task<IActionResult> OnPostAsync(bool enabled, string? server, string? host, string? key, string? access, string? serverAccess, CancellationToken ct)
    {
        var rule = Rule(enabled, server, host, key, access, serverAccess);
        if (Problem(rule) is { } problem) { Error = problem; return RedirectToPage(); }
        if (rule.ToJson() != Global.ToJson())
        {
            var before = Global.Describe();
            await rustDesk.SaveAsync(db, rule, ct);
            await audit.Compare("Globaler Standard", before, rule.Describe()).WriteAsync("settings.rustdesk", null, rule.Describe(), ct);
            // Kunden mit eigener Regel betrifft das nicht.
            await rustDesk.PushAsync(db, db.Agents.Where(a => a.Site == null || a.Site.Customer!.RustDeskJson == null), ct);
        }
        Message = "Globaler Standard gespeichert.";
        return RedirectToPage();
    }

    public RustDeskUpdateState Updates => versions.State;
    public string CurrentVersion => versions.Current.Version;
    public string? UpdateError => updates.LastError;

    public async Task<IActionResult> OnPostUpdatesAsync(bool auto, int days, CancellationToken ct)
    {
        if (RustDeskUpdateState.Waits.All(w => w.Days != days)) return BadRequest();
        if (versions.State.Auto != auto || versions.State.Days != days)
        {
            await versions.SaveAsync(db, versions.State with { Auto = auto, Days = days }, ct);
            await audit.WriteAsync("settings.rustdeskupdates", null, auto ? $"automatisch, {RustDeskUpdateState.Waits.First(w => w.Days == days).Label}" : "nur von Hand", ct);
        }
        Message = "RustDesk-Updates gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSearchAsync(CancellationToken ct)
    {
        await updates.CheckAsync(db, ct);
        if (updates.LastError is null) Message = versions.State.Found is { } f ? $"RustDesk {f.Version} ist verfügbar." : "Es gibt keine neuere Version.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDistributeAsync(CancellationToken ct)
    {
        if (await updates.DistributeAsync(db, audit, byUser: true, ct) is { } version) Message = $"RustDesk {version} wird jetzt verteilt. Offline-Geräte folgen beim nächsten Verbinden.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCustomerAsync(Guid id, bool own, bool enabled, string? server, string? host, string? key, string? access, string? serverAccess, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return NotFound();
        var rule = own ? Rule(enabled, server, host, key, access, serverAccess) : null;
        if (rule is not null && Problem(rule) is { } problem) { Error = $"„{customer.Name}“: {problem}"; return RedirectToPage(); }
        if (customer.RustDeskJson != rule?.ToJson())
        {
            customer.RustDeskJson = rule?.ToJson();
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("customer.rustdesk", customer, rule is null ? "erbt global" : $"eigene Regel: {rule.Describe()}", ct);
            await rustDesk.PushAsync(db, db.Agents.Where(a => a.Site != null && a.Site.CustomerId == id), ct);
        }
        Message = rule is null ? $"„{customer.Name}“ erbt den globalen Standard." : $"Eigene Regel für „{customer.Name}“ gespeichert.";
        return RedirectToPage();
    }

    /// <summary>„Übernehmen“ oder „So lassen“ für mehrere Geräte, auf denen RustDesk schon da war.</summary>
    public async Task<IActionResult> OnPostChoiceAsync(string choice, Guid[] ids, CancellationToken ct)
    {
        if (choice is not (RustDeskService.TakeOver or RustDeskService.Leave)) return BadRequest();
        var rows = await db.RustDeskDevices.Where(r => ids.Contains(r.AgentId) && r.Choice != choice && (r.State == RustDeskState.Present || r.Choice != null)).ToListAsync(ct);
        foreach (var row in rows) { row.Choice = choice; row.ExistingSecret = null; row.Removing = row.Purge = false; }
        await db.SaveChangesAsync(ct);
        var changed = rows.Select(r => r.AgentId).ToList();
        foreach (var agent in await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).Where(a => changed.Contains(a.Id)).ToListAsync(ct))
            await audit.WriteAsync("rustdesk." + choice, agent, rows.First(r => r.AgentId == agent.Id).RustDeskId is { } rid ? $"ID {rid}" : "", ct);
        await rustDesk.PushAsync(db, db.Agents.Where(a => changed.Contains(a.Id)), ct);
        Message = rows.Count == 1 ? "Für ein Gerät gespeichert." : $"Für {rows.Count} Geräte gespeichert.";
        return RedirectToPage();
    }

    private static RustDeskRule Rule(bool enabled, string? server, string? host, string? key, string? access, string? serverAccess)
        => new RustDeskRule { Enabled = enabled, Official = server == "official", Host = host ?? "", Key = key ?? "", Access = access ?? "", ServerAccess = serverAccess ?? "" }.Clean();

    /// <summary>Halb ausgefüllt darf nur bleiben, was aus ist. Falsche Werte fallen immer auf.</summary>
    internal static string? Problem(RustDeskRule rule)
    {
        if (rule.Host.Length > 0 && !RustDeskRule.IsHost(rule.Host)) return "Die Adresse des Servers ist ungültig. Gemeint ist nur der Name, zum Beispiel rustdesk.example.com, ohne https://.";
        if (rule.Key.Length > 0 && !RustDeskRule.IsKey(rule.Key)) return "Der Schlüssel ist ungültig. Er hat 44 Zeichen und steht auf dem Server in der Datei id_ed25519.pub.";
        return rule.Enabled && !rule.Complete ? "Für den eigenen Server fehlen Adresse oder Schlüssel." : null;
    }
}
