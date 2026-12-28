using Bastion.Server.Data;
using Bastion.Server.Geo;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Woher die Weltkarte den Ort eines Geräts kennt (ab 0.70.4).</summary>
[RequirePermission(Permissions.SettingsMapView, global: true, Change = Permissions.SettingsMap)]
[HandlerPermission(Permissions.SettingsMapRefresh, "Refresh")]
public sealed class MapModel(BastionDbContext db, GeoData geo, AuditLog audit) : PageModel
{
    public GeoRules Rules => geo.Rules;
    public IReadOnlyList<GeoSource> Sources => geo.Sources;
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnPostAsync(bool address, bool ip, bool roaming, bool streets, bool provider, CancellationToken ct)
    {
        var next = new GeoRules(address, ip, roaming, streets, provider);
        if (next != geo.Rules)
        {
            static string On(bool on) => on ? "an" : "aus";
            await geo.SaveAsync(db, next, ct);
            await audit.WriteAsync("settings.map", "Weltkarte", $"Adresse {On(address)}, öffentliche IP {On(ip)}, Notebooks unterwegs {On(roaming)}, Straßenkarte {On(streets)}, Internetanbieter {On(provider)}", ct);
        }
        Message = "Gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRefreshAsync(CancellationToken ct)
    {
        geo.Refresh();
        await audit.WriteAsync("settings.mapdata", "Weltkarte", "", ct);
        Message = "Bastion sieht nach neuen Ortsdaten. Das kann ein paar Minuten dauern.";
        return RedirectToPage();
    }
}
