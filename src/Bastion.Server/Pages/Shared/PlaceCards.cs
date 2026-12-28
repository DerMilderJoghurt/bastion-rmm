using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Shared;

/// <summary>
/// „Inbetriebnahme“ und „Schwachstellen anzeigen“ (ab 0.80.0), am Kunden und am Standort dieselben zwei Karten (_PlaceCards.cshtml).
/// </summary>
/// <param name="Action">Seite, an die die Formulare gehen.</param>
/// <param name="Site">Es geht um einen Standort.</param>
/// <param name="InSetup">Der Kunde oder Standort selbst.</param>
/// <param name="Above">Der Kunde des Standorts ist in Einrichtung.</param>
/// <param name="Below">So viele Standorte des Kunden sind einzeln in Einrichtung.</param>
/// <param name="Since">null = seit der Anlage.</param>
/// <param name="Own">„Schwachstellen anzeigen“ hier: an, aus oder null = wie beim Kunden.</param>
/// <param name="CustomerShows">Was beim Kunden gilt.</param>
public sealed record PlaceCards(string Action, bool Site, string Name, string CustomerName, bool InSetup, bool Above, int Below, DateTimeOffset? Since, DateTimeOffset Created, string? By, Commissioning.Numbers? Numbers, bool CanArm, bool CanDisarm,
    bool SeesVulnerabilities, bool CanVulnerabilities, bool? Own, bool CustomerShows)
{
    public bool Armed => !InSetup && !Above;
    public bool Shows => Own ?? CustomerShows;

    /// <param name="site">null = der Kunde selbst.</param>
    public static async Task<PlaceCards> LoadAsync(HttpContext http, BastionDbContext db, EffectiveAccess access, CustomerEntity customer, SiteEntity? site, CancellationToken ct)
    {
        var displays = http.RequestServices.GetRequiredService<VulnDisplays>();
        var place = (ICommissioned?)site ?? customer;
        // Gilt etwas nur wegen des Kunden, zählt auch dessen Zeitpunkt.
        var from = site is { InSetup: false } && customer.InSetup ? customer : place;
        // Wer Checks nicht sehen darf, sieht auch ihre Zahl nicht.
        var numbers = access.Has(Permissions.ChecksView, customer.Id) ? await http.RequestServices.GetRequiredService<Commissioning>().CountAsync(db, customer.Id, site?.Id, ct) : null;
        return new(site is null ? $"/customers/{customer.Id}" : $"/sites/{site.Id}", site is not null, site?.Name ?? customer.Name, customer.Name, place.InSetup, site is not null && customer.InSetup,
            site is not null ? 0 : await db.Sites.CountAsync(s => s.CustomerId == customer.Id && s.InSetup, ct), from.SetupUtc, from == customer ? customer.CreatedUtc : site!.CreatedUtc, from.SetupBy, numbers, access.Has(Permissions.CustomersSetupArm, customer.Id), access.Has(Permissions.CustomersSetupDisarm, customer.Id),
            access.Has(Permissions.VulnerabilitiesView, customer.Id), access.Has(Permissions.VulnerabilitiesManageDisplay, customer.Id),
            (site is null ? displays.Own(VulnDisplays.Customer, customer.Id) : displays.Own(VulnDisplays.Site, site.Id))?.Show, displays.ForSite(null, null, customer.Id, customer.Name).Rule.Show);
    }

    /// <summary>Schaltet scharf oder legt still und schreibt es in den Activity Feed.</summary>
    /// <returns>Meldung für die Seite.</returns>
    public static async Task<string> ArmAsync(HttpContext http, BastionDbContext db, AuditLog audit, CustomerEntity customer, SiteEntity? site, bool armed, CancellationToken ct)
    {
        var (place, name) = ((ICommissioned?)site ?? customer, site?.Name ?? customer.Name);
        var by = http.User.FindFirst("bastion:display")?.Value ?? http.User.Identity?.Name ?? "";
        if (await http.RequestServices.GetRequiredService<Commissioning>().SetAsync(db, place, customer.Id, site?.Id, armed, by, ct) is not { } closed) return armed ? $"„{name}“ ist schon scharfgeschaltet." : $"„{name}“ ist schon in Einrichtung.";
        var alarms = closed switch { 0 => "", 1 => "1 offener Alarm geschlossen", _ => $"{closed} offene Alarme geschlossen" };
        AuditTarget target = site is not null ? site : customer;
        await audit.WriteAsync((site is null ? "customer." : "site.") + (armed ? "arm" : "disarm"), target, alarms, ct);
        return armed ? site is not null && customer.InSetup ? $"„{name}“ wird scharf, sobald auch der Kunde scharfgeschaltet ist." : $"„{name}“ ist scharfgeschaltet." : $"„{name}“ ist in Einrichtung." + (alarms.Length > 0 ? $" {alarms}." : "");
    }

    /// <param name="show">on, off oder inherit. Beim Kunden ist „on“ die Vorgabe und braucht keine eigene Regel.</param>
    public static async Task<string> ShowAsync(HttpContext http, BastionDbContext db, AuditLog audit, CustomerEntity customer, SiteEntity? site, string? show, CancellationToken ct)
    {
        var rule = show switch { "on" when site is not null => new VulnDisplay(), "off" => new VulnDisplay { Show = false }, _ => null };
        var displays = http.RequestServices.GetRequiredService<VulnDisplays>();
        if (await displays.SaveAsync(db, site is null ? VulnDisplays.Customer : VulnDisplays.Site, site?.Id ?? customer.Id, rule, ct))
        {
            AuditTarget target = site is not null ? site : customer;
            await audit.WriteAsync("vuln.display", target, rule is null ? site is null ? "An" : "Wie beim Kunden" : rule.Show ? "An" : "Aus", ct);
        }
        return displays.ForSite(site?.Id, site?.Name, customer.Id, customer.Name).Rule.Show ? "Schwachstellen werden angezeigt." : "Schwachstellen werden nicht mehr angezeigt. Gescannt wird weiter.";
    }
}
