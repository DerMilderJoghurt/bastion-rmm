using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Allgemeine Einstellungen (ab 0.64.0): Zeitzone und Ports für den Netzwerkscan.</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class GeneralModel(BastionDbContext db, AuditLog audit) : PageModel
{
    [TempData] public string? Message { get; set; }
    public string? Error { get; private set; }
    public string Ports { get; private set; } = "";

    public async Task OnGetAsync(CancellationToken ct) => Ports = Text(await ScanPorts.LoadAsync(db, ct));

    private static string Text(IEnumerable<int> ports) => string.Join(", ", ports);

    public async Task<IActionResult> OnPostPortsAsync(string? ports, bool standard, CancellationToken ct)
    {
        if ((standard ? ScanPorts.Default : ScanPorts.Parse(ports)) is not { } list)
        {
            (Ports, Error) = (ports ?? "", $"Bitte nur Portnummern von 1 bis 65535 angeben, mindestens eine und höchstens {ScanPorts.Max}.");
            return Page();
        }
        await ScanPorts.SaveAsync(db, list, ct);
        await audit.WriteAsync("settings.general", null, $"Ports für den Netzwerkscan: {Text(list)}", ct);
        Message = "Ports gespeichert. Sie gelten ab dem nächsten Scan.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAsync(string? timezone, CancellationToken ct)
    {
        if (!ServerTimeZone.IsValid(timezone)) return BadRequest();
        var old = ServerTimeZone.Current;
        await ServerTimeZone.SaveAsync(db, timezone!, ct);
        if (old != timezone) await audit.WriteAsync("settings.general", null, $"Zeitzone: {old} → {timezone}", ct);
        Message = "Zeitzone gespeichert.";
        return RedirectToPage();
    }
}
