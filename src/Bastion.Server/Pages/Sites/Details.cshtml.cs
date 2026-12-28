using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Pages.Shared;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Sites;

public sealed class DetailsModel(
    BastionDbContext db,
    SiteTokens tokens,
    AgentConnectionTracker tracker,
    UserAccess userAccess,
    AuditLog audit,
    IOptions<BastionOptions> options,
    OfflineSettings offline,
    RustDesk.RustDeskService rustDesk,
    Agents.InterfaceSettings interfaces, Bastion.Server.Remote.RemoteRules remoteRules, Bastion.Server.Assignments.ScheduleZones zones, MaintenanceService maintenance, PlaceDeletion places) : PageModel
{
    private EffectiveAccess Access { get; set; } = EffectiveAccess.None;
    /// <summary>Ob der Benutzer dieses Recht beim Kunden des Standorts hat (ab 0.107.0).</summary>
    public bool May(string right) => Access.Has(right, CurrentCustomerId);
    public bool CanEdit { get; private set; }
    /// <summary>Weitere Netze im VPN eintragen (ab 0.80.0).</summary>
    public bool CanNetworks { get; private set; }
    public bool CanAssignments { get; private set; }
    /// <summary>Danach richtet sich das Ende einer Wartung (ab 0.70.2).</summary>
    public Bastion.Server.Assignments.ScheduleZone Zone { get; private set; } = new(TimeZoneInfo.Local, "");
    public bool CanDelete { get; private set; }
    public bool CanSeeToken { get; private set; }
    public bool CanRenew { get; private set; }
    public bool CanSeeDevices { get; private set; }

    private async Task<(SiteEntity? Site, IActionResult? Denied)> AuthorizeAsync(Guid id, string permission, bool track, CancellationToken ct)
    {
        var site = await (track ? db.Sites : db.Sites.AsNoTracking()).Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (site is null || !access.Has(Permissions.CustomersView, site.CustomerId)) return (null, NotFound());
        if (!access.Has(permission, site.CustomerId)) return (null, Forbid());
        return (site, null);
    }

    public sealed record CustomerOption(Guid Id, string Name);

    public Guid Id { get; private set; }
    public Guid CurrentCustomerId { get; private set; }
    public string CustomerName { get; private set; } = "";
    public string CurrentName { get; private set; } = "";
    public string Token { get; private set; } = "";
    public IReadOnlyList<Customers.DetailsModel.DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<CustomerOption> CustomerOptions { get; private set; } = [];
    public int DeviceCount { get; private set; }

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty(Name = "")] public SiteInput Input { get; set; } = new();
    [BindProperty] public string Notes { get; set; } = "";
    [BindProperty] public Guid CustomerId { get; set; }

    public string? CustomerCountry { get; private set; }
    /// <summary>Die für diesen Standort und die für alle Standorte des Kunden.</summary>
    public ContactsView? Contacts { get; private set; }
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersViewSites, false, ct);
        if (site is null) return denied!;
        Name = site.Name;
        Input = SiteInput.Of(site);
        Notes = site.Notes;
        CustomerId = site.CustomerId;
        await LoadAsync(site, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersEditSites, true, ct);
        if (site is null) return denied!;
        // Umziehen zu einem anderen Kunden nur, wenn der Benutzer es dort auch darf.
        if (CustomerId != site.CustomerId && await userAccess.GetAsync(ct) is var access && !(access.Has(Permissions.CustomersEditSitemove, site.CustomerId) && access.Has(Permissions.CustomersEditSitemove, CustomerId))) return Forbid();

        var name = Validation.Clean(Name, 200);
        if (name.Length == 0 || !await db.Customers.AnyAsync(c => c.Id == CustomerId, ct))
        {
            Error = name.Length == 0 ? "Bitte einen Namen angeben." : "Kunde nicht gefunden.";
            await LoadAsync(site, ct);
            return Page();
        }
        if (site.CustomerId != CustomerId && await PlaceDeletion.BlockedAsync(db, CustomerId, id, ct) is { } blocked)
        {
            Error = blocked;
            await LoadAsync(site, ct);
            return Page();
        }
        if (Input.Apply(site) is { } problem)
        {
            Error = problem;
            await LoadAsync(site, ct);
            return Page();
        }
        site.Name = name;
        site.Notes = Validation.Clean(Notes, 4000);
        if (site.CustomerId != CustomerId)
        {
            await NetworkDevices.NetworkDeviceService.MoveSiteAsync(db, id, CustomerId, ct);
            // Die Ansprechpartner des Standorts ziehen mit um. Den Hauptansprechpartner bestimmt der neue Kunde.
            await db.CustomerContacts.Where(c => c.SiteId == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.CustomerId, CustomerId).SetProperty(c => c.IsPrimary, false), ct);
        }
        site.CustomerId = CustomerId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.update", site, ct: ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public IReadOnlyList<Maintenance.Entry> Maintenances { get; private set; } = [];
    /// <summary>Eigene Regel für das Agent-Fenster, nur mit dem Recht für die Einstellungen (ab 0.64.0).</summary>
    public Shared.InterfaceDialog? InterfaceDialog { get; private set; }
    public Shared.RemoteDialog? RemoteDialog { get; private set; }
    public bool CanMaintenance { get; private set; }
    [TempData] public bool MessageBad { get; set; }

    /// <summary>Wartungsmodus für den Standort, gilt für alle Geräte darunter (ab 0.46.0).</summary>
    public async Task<IActionResult> OnPostMaintenanceAsync(Guid id, int hours, DateTime? until, string? note, string? back, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.DevicesMaintenanceSwitch, false, ct);
        if (site is null) return denied!;
        var error = await maintenance.QuickAsync(db, audit, new(MaintenanceWindows.Level.Site, id), site, hours, until, note, User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "", zones.ForScope(id, null, site.CustomerId, null).Zone, ct);
        MessageBad = error is not null;
        Message = error ?? (hours == 0 ? "Wartungsmodus beendet." : $"Wartungsmodus für {site.Name} eingeschaltet.");
        return back == "customer" ? RedirectToPage("/Customers/Details", new { id = site.CustomerId, tab = "sites" }) : RedirectToPage(new { id });
    }

    /// <summary>Eigene Tags des Standorts, mit „Vererben“ stehen sie auch an seinen Geräten (ab 0.70.2).</summary>
    public async Task<IActionResult> OnPostTagsAsync(Guid id, string? tags, string? inherited, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersEditSites, true, ct);
        if (site is null) return denied!;
        (site.Tags, site.InheritedTags) = TagBox.Parse(tags, inherited);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.update", site, TagBox.Describe(site.Tags, site.InheritedTags), ct);
        return new JsonResult(new { tags = site.Tags, inherited = site.InheritedTags });
    }

    /// <summary>Scharfschalten oder stilllegen (ab 0.80.0).</summary>
    public async Task<IActionResult> OnPostArmAsync(Guid id, bool armed, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.Any.CustomersSetup, true, ct);
        if (site is null) return denied!;
        if (!(await userAccess.GetAsync(ct)).Has(armed ? Permissions.CustomersSetupArm : Permissions.CustomersSetupDisarm, site.CustomerId)) return Forbid();
        Message = await PlaceCards.ArmAsync(HttpContext, db, audit, site.Customer!, site, armed, ct);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostShowVulnerabilitiesAsync(Guid id, string? show, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.VulnerabilitiesManageDisplay, false, ct);
        if (site is null) return denied!;
        Message = await PlaceCards.ShowAsync(HttpContext, db, audit, site.Customer!, site, show, ct);
        return RedirectToPage(new { id });
    }

    public PlaceCards? Place { get; private set; }

    public async Task<IActionResult> OnPostRenewTokenAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.TokensRenewRenew, true, ct);
        if (site is null) return denied!;
        tokens.Assign(site);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.token", site, ct: ct);
        Message = "Neues Token erzeugt. Das alte Token gilt nicht mehr, bereits installierte Geräte bleiben verbunden.";
        return RedirectToPage(new { id });
    }

    /// <summary>Steht nur während des Löschens (ab 0.98.0).</summary>
    public DeletionPreview? Deletion { get; private set; }

    /// <summary>Was beim Löschen verschwindet, für die Rückfrage (js/place-delete.js).</summary>
    public async Task<IActionResult> OnGetDeletePreviewAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersDeleteSite, false, ct);
        return site is null || await places.FindAsync(null, id, ct) is not { } place ? denied ?? NotFound() : new JsonResult((await places.PreviewAsync(place, await userAccess.GetAsync(ct), ct)).ForPage());
    }

    /// <summary>Löscht den Standort mit seinen Geräten, siehe <see cref="PlaceDeletion"/>.</summary>
    /// <param name="withDevices">Auch dann, wenn dort noch Geräte sind. Ihre Agents werden deinstalliert.</param>
    /// <param name="now">Alles sofort löschen. Sonst bleibt der Standort stehen, bis alle Agents weg sind.</param>
    public async Task<IActionResult> OnPostDeleteAsync(Guid id, string? confirm, string? back, bool withDevices = false, bool now = false, CancellationToken ct = default)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersDeleteSite, false, ct);
        if (site is null || await places.FindAsync(null, id, ct) is not { } place) return denied ?? NotFound();
        // Mit Geräten darin wird es so ernst wie beim Entfernen eines Geräts.
        if (withDevices && !Bastion.Server.Pages.Devices.DetailsModel.Confirms(confirm))
        {
            (Message, MessageBad) = ($"Nicht gelöscht: Zum Bestätigen „{Bastion.Server.Pages.Devices.DetailsModel.ShownWord}“ eintippen.", true);
            return Back(false);
        }
        var result = await places.DeleteAsync(place, withDevices, now, await userAccess.GetAsync(ct), ct);
        (Message, MessageBad) = (result.Message, !result.Ok);
        return Back(result.Gone);

        IActionResult Back(bool gone) => gone || back == "customer" ? RedirectToPage("/Customers/Details", new { id = site.CustomerId, tab = "sites" }) : RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostCancelDeleteAsync(Guid id, CancellationToken ct)
    {
        var (site, denied) = await AuthorizeAsync(id, Permissions.CustomersDeleteSite, false, ct);
        if (site is null || await places.FindAsync(null, id, ct) is not { } place) return denied ?? NotFound();
        var result = await places.CancelAsync(place, ct);
        (Message, MessageBad) = (result.Message, !result.Ok);
        return RedirectToPage(new { id });
    }

    public Bastion.Server.CustomFields.CustomFieldPanel? Fields { get; private set; }
    public TagBox? Tags { get; private set; }

    private async Task LoadAsync(SiteEntity site, CancellationToken ct)
    {
        // Seite zeigt das Enrollment-Token: nicht zwischenspeichern.
        Response.Headers.CacheControl = "no-store";

        Id = site.Id;
        CurrentName = site.Name;
        CurrentCustomerId = site.CustomerId;
        CustomerName = site.Customer?.Name ?? "";
        var access = await userAccess.GetAsync(ct);
        ViewData[RightsView.Customer] = (Guid?)site.CustomerId;
        Access = access;
        CanEdit = May(Permissions.CustomersEditSites);
        if (await places.FindAsync(null, site.Id, ct) is { RequestedUtc: not null } place) Deletion = await places.PreviewAsync(place, access, ct);
        Place = await PlaceCards.LoadAsync(HttpContext, db, access, site.Customer!, site, ct);
        CanNetworks = access.Has(Permissions.Any.CustomersEdit, site.CustomerId) && access.Has(Permissions.NetworksEdit, site.CustomerId);
        CanAssignments = access.HasGlobal(Permissions.AssignmentsView);
        Zone = zones.ForScope(site.Id, site.Name, site.CustomerId, site.Customer?.Name);
        CanDelete = access.Has(Permissions.CustomersDeleteSite, site.CustomerId);
        CanSeeToken = access.Has(Permissions.TokensView, site.CustomerId);
        CanRenew = access.Has(Permissions.TokensRenewRenew, site.CustomerId);
        CanSeeDevices = access.Has(Permissions.DevicesView, site.CustomerId);
        Token = CanSeeToken ? tokens.Reveal(site) : "";
        Fields = await HttpContext.RequestServices.GetRequiredService<Bastion.Server.CustomFields.CustomFieldService>()
            .PanelAsync("site", site.Id, "site", access.Has(Permissions.CustomersEditFields, site.CustomerId), ct);

        var known = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).Select(c => new { c.Tags, c.InheritedTags, Sites = c.Sites.Select(s => s.Tags).ToList(), Passing = c.Sites.Select(s => s.InheritedTags).ToList() }).ToListAsync(ct);
        Tags = new($"/sites/{site.Id}?handler=Tags", site.Tags, site.InheritedTags, [.. (await TagInheritance.LoadAsync(db, "site", [site.Id], ct))[site.Id]],
            [.. known.SelectMany(c => c.Tags.Concat(c.InheritedTags).Concat(c.Sites.Concat(c.Passing).SelectMany(t => t))).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)], CanEdit,
            "Vererbte Tags stehen auch an allen Geräten dieses Standorts.", "der Standort", "alle seine Geräte und Netzwerkgeräte", true);

        Maintenances = Maintenance.For(null, site, site.Customer, DateTimeOffset.UtcNow);
        CanMaintenance = access.Has(Permissions.Any.DevicesMaintenance, site.CustomerId);
        if (access.HasGlobal(Permissions.SettingsRemote))
            RemoteDialog = new("site", site.Id, site.Name, Bastion.Server.Remote.RemoteRule.Parse(site.RemoteRuleJson), remoteRules.ForSite(site, inherited: true), $"/sites/{site.Id}");
        if (access.HasGlobal(Permissions.SettingsAgentui))
            InterfaceDialog = new("site", site.Id, site.Name, Agents.InterfaceRule.Parse(site.AgentInterfaceJson), interfaces.ForSite(site, inherited: true), $"/sites/{site.Id}");
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        var agents = CanSeeDevices ? await db.Agents.AsNoTracking().Where(a => a.SiteId == site.Id).WithoutInventory().ToListAsync(ct) : [];
        List<NetworkDeviceEntity> network = CanSeeDevices ? await NetworkDevices.NetworkDeviceLink.WithDetails(db.NetworkDevices.AsNoTracking()).Where(d => d.SiteId == site.Id).ToListAsync(ct) : [];
        var usable = await rustDesk.UsableAsync(db, ct);
        var locks = await remoteRules.ResolveAsync(db, agents, ct);
        var networkLocks = await remoteRules.NetworkLocksAsync(db, network, ct);
        Devices = agents
            .Select(a => Customers.DetailsModel.ToRow(a, "", tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff, DateTimeOffset.UtcNow, Bastion.Server.Pages.IndexModel.ActsFor(access, site.CustomerId, a, locks[a.Id], usable.Contains(a.Id)), Maintenances.Count > 0, offline.Current, site.InSetup || site.Customer?.InSetup == true))
            .Concat(network.Select(d => Customers.DetailsModel.ToRow(d, NetworkDevices.NetworkDeviceLink.For(d, access, tracker, networkLocks[d.Id]))))
            .OrderByDescending(d => d.Online).ThenBy(d => d.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();
        CustomerCountry = site.Customer?.Country;
        if (access.Has(Permissions.CustomersViewContacts, site.CustomerId)) Contacts = new(site.CustomerId, await db.CustomerContacts.AsNoTracking().Where(c => c.CustomerId == site.CustomerId && (c.SiteId == site.Id || c.SiteId == null)).OrderBy(c => c.SiteId == null).ThenByDescending(c => c.IsPrimary).ThenBy(c => c.Name).ToListAsync(ct),
            access.Has(Permissions.CustomersEditContacts, site.CustomerId), [.. (await db.Sites.AsNoTracking().Where(s => s.CustomerId == site.CustomerId).OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToListAsync(ct)).Select(s => (s.Id, s.Name))], site.Id);
        CustomerOptions = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersEditSitemove).OrderBy(c => c.Name)
            .Select(c => new CustomerOption(c.Id, c.Name)).ToListAsync(ct);
        if (CustomerOptions.All(c => c.Id != site.CustomerId))
            CustomerOptions = [new CustomerOption(site.CustomerId, CustomerName), .. CustomerOptions];
        DeviceCount = await db.Agents.CountAsync(a => a.SiteId == site.Id, ct) + await db.NetworkDevices.CountAsync(d => d.SiteId == site.Id, ct);
    }
}
