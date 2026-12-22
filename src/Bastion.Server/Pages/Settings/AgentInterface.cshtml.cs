using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Was das Agent-Fenster auf den Geräten zeigt, global und je Kunde (ab 0.54.0).</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class AgentInterfaceModel(BastionDbContext db, InterfaceSettings interfaces, AuditLog audit) : PageModel
{
    public sealed record CustomerRow(Guid Id, string Name, string Number, string[] Tags, InterfaceRule? Own);

    public static readonly IReadOnlyList<(string Key, string Label, string Hint)> Areas =
    [
        (InterfaceSections.Device, "Ihr Gerät", "System, Netzwerk und Agent, mit „Jetzt inventarisieren“"),
        (InterfaceSections.Hardware, "Hardware", "Prozessor, Arbeitsspeicher, Grafik und Laufwerke"),
        (InterfaceSections.Software, "Software", "Installierte Programme mit Suche"),
        (InterfaceSections.Tools, "Tools", "Öffnet Werkzeuge von Windows mit den Rechten des Benutzers"),
        (InterfaceSections.Updates, "Windows Updates", "Ausstehende Updates und Verlauf"),
        (InterfaceSections.Remote, "Fernwartung", "Zeigt, wer den Bildschirm sieht, und kann das beenden"),
        (InterfaceSections.Vpn, "VPN", "Nur auf PCs, von denen aus schon eine Verbindung aufgebaut wurde, nie auf Terminalservern"),
    ];

    /// <summary>Die Schalter einer Regel, für das globale Formular und den Dialog.</summary>
    public sealed record Switches(InterfaceRule Rule);

    public InterfaceRule Global => interfaces.Global;
    public IReadOnlyList<CustomerRow> Customers { get; private set; } = [];
    public IReadOnlyList<string> AllTags { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var rows = await db.Customers.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, c.Number, c.Tags, c.AgentInterfaceJson }).ToListAsync(ct);
        Customers = rows.Select(c => new CustomerRow(c.Id, c.Name, c.Number, c.Tags, InterfaceRule.Parse(c.AgentInterfaceJson))).ToList();
        AllTags = rows.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<IActionResult> OnPostAsync(bool enabled, bool servers, bool terminals, bool userUpdates, string[]? sections, CancellationToken ct)
    {
        var rule = Rule(enabled, servers, terminals, userUpdates, sections);
        if (rule.ToJson() != Global.ToJson())
        {
            await interfaces.SaveAsync(db, rule, ct);
            await audit.WriteAsync("settings.interface", null, Describe(rule), ct);
            // Kunden mit eigener Regel betrifft das nicht.
            await interfaces.PushAsync(db, db.Agents.Where(a => a.Site == null || a.Site.Customer!.AgentInterfaceJson == null), ct);
        }
        Message = "Globaler Standard gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCustomerAsync(Guid id, bool own, bool enabled, bool servers, bool terminals, bool userUpdates, string[]? sections, CancellationToken ct)
    {
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return NotFound();
        var rule = own ? Rule(enabled, servers, terminals, userUpdates, sections) : null;
        if (customer.AgentInterfaceJson != rule?.ToJson())
        {
            customer.AgentInterfaceJson = rule?.ToJson();
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("customer.interface", customer, rule is null ? "erbt global" : $"eigene Regel: {Describe(rule)}", ct);
            await interfaces.PushAsync(db, db.Agents.Where(a => a.Site != null && a.Site.CustomerId == id), ct);
        }
        Message = rule is null ? $"„{customer.Name}“ erbt den globalen Standard." : $"Eigene Regel für „{customer.Name}“ gespeichert.";
        return RedirectToPage();
    }

    private static InterfaceRule Rule(bool enabled, bool servers, bool terminals, bool userUpdates, string[]? sections)
        => new InterfaceRule { Enabled = enabled, Servers = servers, Terminals = terminals, UserUpdates = userUpdates, Sections = sections ?? [] }.Clean();

    internal static string Describe(InterfaceRule r)
        => $"{(r.Enabled ? "ein" : "aus")}, Server: {(r.Servers ? "ja" : "nein")}, Terminalserver: {(r.Terminals ? "ja" : "nein")}, Updates installieren: {(r.UserUpdates ? "ja" : "nein")}, Bereiche: "
           + (r.Sections.Count == 0 ? "keine" : string.Join(", ", Areas.Where(a => r.Sections.Contains(a.Key)).Select(a => a.Label)));
}
