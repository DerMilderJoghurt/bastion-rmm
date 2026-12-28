using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Customers;

/// <summary>
/// Kundenseite (ab 0.40.0 mit Reitern): Geräte, Übersicht (Stammdaten, Kontakt, Anschrift, Zustand, Tags, Notiz),
/// Firmendaten, Standorte und Eigene Felder; ab 0.44.0 Ansprechpartner, Verknüpfungen und Updates (Details.Extras.cs).
/// </summary>
public sealed partial class DetailsModel(BastionDbContext db, SiteTokens tokens, UserAccess userAccess, AuditLog audit, AgentConnectionTracker tracker,
    AgentActionService actions, IOptions<BastionOptions> options, OfflineSettings offline, RebootRules reboots, RustDesk.RustDeskService rustDesk, InterfaceSettings interfaces, Bastion.Server.Remote.RemoteRules remoteRules, AdminPasswords.PasswordRules passwordRules, Bastion.Server.Assignments.ScheduleZones zones, Queue.ActionQueue queue, MaintenanceService maintenance, Bastion.Server.Patching.PatchGuard patches, PlaceDeletion places) : PageModel
{
    public static readonly (string Key, string Title, string Icon)[] AllTabs =
    [
        ("devices", "Geräte", "M3 4h18v12H3zM8 20h8M12 16v4"),
        ("overview", "Übersicht", "M4 4h16v16H4zM8 8h8M8 12h8M8 16h5"),
        ("company", "Firmendaten", "M4 20V8l6-4 6 4v12M16 11h4v9M4 20h16M8 10h4M8 14h4"),
        ("sites", "Standorte", "M12 21s-7-6.2-7-12a7 7 0 0 1 14 0c0 5.8-7 12-7 12zM12 11a2 2 0 1 0 0-4 2 2 0 0 0 0 4z"),
        ("contacts", "Ansprechpartner", "M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM2.5 20a6.5 6.5 0 0 1 13 0M18 8v6M15 11h6"),
        ("fields", "Eigene Felder", "M4 6h16M4 12h16M4 18h10"),
        ("assignments", "Zuweisungen", "M4 6h10M4 12h16M4 18h7M17 4l3 2-3 2"),
        ("links", "Verknüpfungen", "M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"),
        ("updates", "Updates", "M7 18a5 5 0 0 1-.6-10A7 7 0 0 1 19.5 9 4.5 4.5 0 0 1 18 18M12 12v7M9 16l3 3 3-3"),
        ("vulnerabilities", "Schwachstellen", "M12 3l8 4v5c0 5-3.5 8-8 9-4.5-1-8-4-8-9V7zM12 8v5M12 16.5h.01"),
    ];
    public VulnerabilityPage? Vulnerabilities { get; private set; }
    public bool CanVulnerabilities { get; private set; }
    public bool CanScan { get; private set; }

    private EffectiveAccess Access { get; set; } = EffectiveAccess.None;
    /// <summary>Ob der Benutzer dieses Recht bei diesem Kunden hat (ab 0.107.0).</summary>
    public bool May(string right) => Access.Has(right, Customer.Id);
    /// <summary>Weitere Netze im VPN eintragen (ab 0.80.0).</summary>
    public bool CanNetworks { get; private set; }
    public bool CanDelete { get; private set; }
    public bool CanInstall { get; private set; }
    public bool CanSeeDevices { get; private set; }
    public string Tab { get; private set; } = "devices";
    /// <summary>Eigene Wahl unter „Mein Konto“ (ab 0.98.0): alle Reiter, notfalls in zwei Zeilen, oder der Rest unter „Mehr“, siehe tab-row.js.</summary>
    public bool OneRowTabs { get; private set; }

    private async Task<(CustomerEntity? Customer, IActionResult? Denied)> AuthorizeAsync(Guid id, string permission, bool track, CancellationToken ct)
    {
        var customer = await (track ? db.Customers : db.Customers.AsNoTracking()).FirstOrDefaultAsync(c => c.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (customer is null || !access.Has(Permissions.CustomersView, id)) return (null, NotFound());
        if (!access.Has(permission, id)) return (null, Forbid());
        return (customer, null);
    }

    public sealed record DeviceRow(Guid Id, string Hostname, Guid? SiteId, string Site, string? LastUser, string Class, bool Online, bool Maintenance,
        string Os, string? Ip, string AgentVersion, DateTimeOffset? LastSeenUtc, string Platform, string Acts, DeviceState State, NetworkDevices.DeviceIcon Look, NetworkDevices.NetworkDeviceLink? Net = null, string? Computer = null, SessionView? Session = null);

    /// <summary>Zeile für die Gerätetabelle (_CustomerDevices), auch auf der Standortseite. IP ist die LAN-Adresse, sonst die öffentliche.</summary>
    internal static DeviceRow ToRow(AgentEntity a, string site, bool online, DateTimeOffset now, IReadOnlyList<string> acts, bool inherited, OfflineRules rules, bool setup = false)
        => new(a.Id, a.Hostname, a.SiteId, site, DeviceSessions.Last(a), a.EffectiveDeviceType ?? "–", online, inherited || Maintenance.Active(a, now),
            a.OsDescription, Bastion.Server.Pages.IndexModel.LanIp(a.NetworkJson) ?? a.LastRemoteIp, a.AgentVersion, a.LastSeenUtc, a.OsPlatform, string.Join('\n', acts),
            DeviceState.For(a, online, setup || inherited || Maintenance.Active(a, now), now, rules), NetworkDevices.NetworkDeviceKinds.ForAgent(a).View, Computer: a.SystemHostname, Session: DeviceSessions.View(a, online));

    internal static DeviceRow ToRow(NetworkDeviceEntity d, NetworkDevices.NetworkDeviceLink link)
    {
        var state = NetworkDevices.NetworkDeviceState.For(d, link);
        return new(d.Id, d.Name, d.SiteId, d.Site?.Name ?? "", null, NetworkDevices.NetworkDeviceKinds.Class, state.Key == "online", false, "–", d.Ip ?? d.Host, "", d.LastSeenUtc,
            NetworkDevices.NetworkDeviceKinds.Platform, string.Join('\n', link.Acts), state, NetworkDevices.NetworkDeviceKinds.Find(d.Kind).View, link);
    }

    private bool IsOnline(AgentEntity a) => tracker.IsConnected(a.Id) && a.LastSeenUtc >= DateTimeOffset.UtcNow - options.Value.OfflineAfter;

    public sealed record SiteRow(Guid Id, string Name, string Address, string Phone, bool Headquarters, IReadOnlyList<DeviceRow> Devices, bool Maintenance, string? MaintenanceNote, IReadOnlyList<(string Name, string? From)> Tags, bool InSetup, bool Deleting);

    public CustomerEntity Customer { get; private set; } = new();
    public CompanyData Company { get; private set; } = new();
    public IReadOnlyList<SiteRow> Sites { get; private set; } = [];
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public IReadOnlyList<string> KnownTags { get; private set; } = [];
    public Bastion.Server.CustomFields.CustomFieldPanel? Fields { get; private set; }
    [TempData] public string? Message { get; set; }
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, string? tab, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersView, false, ct);
        if (customer is null) return denied!;
        await LoadAsync(customer, tab, ct);
        return Page();
    }

    public IReadOnlyList<Maintenance.Entry> Maintenances { get; private set; } = [];
    /// <summary>Eigene Regel für das Agent-Fenster, nur mit dem Recht für die Einstellungen (ab 0.64.0).</summary>
    public Shared.InterfaceDialog? InterfaceDialog { get; private set; }
    /// <summary>Eigene Regel für Admin-Kennwörter (ab 0.70.0).</summary>
    public Shared.PasswordRuleDialog? PasswordRuleDialog { get; private set; }
    public Shared.RemoteDialog? RemoteDialog { get; private set; }
    public bool CanMaintenance { get; private set; }

    /// <summary>Wartungsmodus für den ganzen Kunden, gilt für alle Geräte darunter (ab 0.46.0).</summary>
    public async Task<IActionResult> OnPostMaintenanceAsync(Guid id, int hours, DateTime? until, string? note, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.DevicesMaintenanceSwitch, false, ct);
        if (customer is null) return denied!;
        var error = await maintenance.QuickAsync(db, audit, new(MaintenanceWindows.Level.Customer, id), customer, hours, until, note, User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "", zones.ForScope(null, null, id, null).Zone, ct);
        MessageBad = error is not null;
        Message = error ?? (hours == 0 ? "Wartungsmodus beendet." : "Wartungsmodus für alle Geräte des Kunden eingeschaltet.");
        return RedirectToPage(new { id });
    }

    /// <summary>Scharfschalten oder stilllegen (ab 0.80.0).</summary>
    public async Task<IActionResult> OnPostArmAsync(Guid id, bool armed, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.Any.CustomersSetup, true, ct);
        if (customer is null) return denied!;
        if (!(await userAccess.GetAsync(ct)).Has(armed ? Permissions.CustomersSetupArm : Permissions.CustomersSetupDisarm, id)) return Forbid();
        Message = await Shared.PlaceCards.ArmAsync(HttpContext, db, audit, customer, null, armed, ct);
        return RedirectToPage(new { id, tab = "overview" });
    }

    /// <param name="show">Ein ausgeschalteter Schalter kommt gar nicht erst mit.</param>
    public async Task<IActionResult> OnPostShowVulnerabilitiesAsync(Guid id, string? show, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.VulnerabilitiesManageDisplay, false, ct);
        if (customer is null) return denied!;
        Message = await Shared.PlaceCards.ShowAsync(HttpContext, db, audit, customer, null, show ?? "off", ct);
        return RedirectToPage(new { id, tab = "overview" });
    }

    public Shared.PlaceCards? Place { get; private set; }

    public sealed class MasterInput
    {
        public string? Name { get; set; }
        public string? Number { get; set; }
        public string? Matchcode { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Website { get; set; }
        public string? Street { get; set; }
        public string? Zip { get; set; }
        public string? City { get; set; }
        public string? Country { get; set; }
    }

    /// <summary>Stammdaten, Kontakt und Anschrift.</summary>
    public async Task<IActionResult> OnPostSaveAsync(Guid id, [FromForm] MasterInput input, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditDetails, true, ct);
        if (customer is null) return denied!;
        var name = Validation.Clean(input.Name, 200);
        if (name.Length == 0) { Message = "Bitte einen Namen angeben."; return RedirectToPage(new { id, tab = "overview" }); }
        var email = Validation.Clean(input.Email, 200);
        if (email.Length > 0 && !email.Contains('@')) { Message = "Die E-Mail-Adresse ist ungültig."; return RedirectToPage(new { id, tab = "overview" }); }
        customer.Name = name;
        customer.Number = Validation.Clean(input.Number, 32);
        customer.Matchcode = Validation.Clean(input.Matchcode, 64);
        customer.Email = email;
        customer.Phone = Validation.Clean(input.Phone, 64);
        customer.Website = Validation.Clean(input.Website, 300);
        customer.Street = Validation.Clean(input.Street, 200);
        customer.Zip = Validation.Clean(input.Zip, 16);
        customer.City = Validation.Clean(input.City, 100);
        customer.Country = Geo.GeoCountries.Clean(input.Country);
        customer.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.update", customer, ct: ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id, tab = "overview" });
    }

    public async Task<IActionResult> OnPostCompanyAsync(Guid id, [FromForm] CompanyData input, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditCompany, true, ct);
        if (customer is null) return denied!;
        customer.CompanyJson = input.Clean().ToJson();
        customer.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.update", customer, "Firmendaten", ct);
        Message = "Firmendaten gespeichert.";
        return RedirectToPage(new { id, tab = "company" });
    }

    /// <summary>Kunden-Tags (Komma-getrennt), höchstens 30, je 40 Zeichen.</summary>
    public async Task<IActionResult> OnPostTagsAsync(Guid id, string? tags, string? inherited, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditNotes, true, ct);
        if (customer is null) return denied!;
        (customer.Tags, customer.InheritedTags) = TagBox.Parse(tags, inherited);
        customer.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.update", customer, TagBox.Describe(customer.Tags, customer.InheritedTags), ct);
        return new JsonResult(new { tags = customer.Tags, inherited = customer.InheritedTags });
    }

    public static string[] ParseTags(string? text) => (text ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(t => t.Length > 40 ? t[..40] : t).Where(t => t.Length > 0 && !t.Any(char.IsControl))
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();

    public async Task<IActionResult> OnPostNotesAsync(Guid id, string? notes, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditNotes, true, ct);
        if (customer is null) return denied!;
        customer.Notes = Validation.Clean(notes, 4000);
        customer.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.update", customer, "Notiz", ct);
        Message = "Notiz gespeichert.";
        return RedirectToPage(new { id, tab = "overview" });
    }

    public async Task<IActionResult> OnPostAddSiteAsync(Guid id, string? siteName, bool headquarters, [FromForm] SiteInput input, string?[]? contactName, string?[]? contactPosition, string?[]? contactPhone, string?[]? contactEmail, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditSitecreate, true, ct);
        if (customer is null) return denied!;
        var name = Validation.Clean(siteName, 200);
        if (name.Length == 0) return Fail(id, "sites", "Bitte einen Namen für den Standort angeben.");
        if (customer.DeletionRequestedUtc is not null) return Fail(id, "sites", "Der Kunde wird gerade gelöscht. Brich das zuerst ab.");
        string At(string?[]? list, int n, int max) => Validation.Clean(list?.ElementAtOrDefault(n), max);
        var contacts = Enumerable.Range(0, Math.Min(contactName?.Length ?? 0, 50)).Select(n => new CustomerContactEntity
        {
            Id = Guid.CreateVersion7(), CustomerId = id, Name = At(contactName, n, 200), Position = At(contactPosition, n, 200), Phone = At(contactPhone, n, 64), Email = At(contactEmail, n, 200), CreatedUtc = DateTimeOffset.UtcNow,
        }).Where(k => k.Name.Length > 0).ToList();
        if (contacts.Any(k => k.Email.Length > 0 && !k.Email.Contains('@'))) return Fail(id, "sites", "Die E-Mail-Adresse ist ungültig.");
        var first = !await db.Sites.AnyAsync(s => s.CustomerId == id, ct);
        var site = new SiteEntity
        {
            Id = Guid.CreateVersion7(),
            CustomerId = customer.Id,
            Name = name,
            IsHeadquarters = headquarters || first,
            CreatedUtc = DateTimeOffset.UtcNow,
        };
        if (input.Apply(site) is { } problem) return Fail(id, "sites", problem);
        if (headquarters) await db.Sites.Where(s => s.CustomerId == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.IsHeadquarters, false), ct);
        tokens.Assign(site);
        db.Sites.Add(site);
        foreach (var contact in contacts) { contact.SiteId = site.Id; db.CustomerContacts.Add(contact); }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("site.create", site, ct: ct);
        Message = $"Standort „{site.Name}“ angelegt.";
        return RedirectToPage(new { id, tab = "sites" });
    }

    public async Task<IActionResult> OnPostHeadquartersAsync(Guid id, Guid siteId, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditSites, true, ct);
        if (customer is null) return denied!;
        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId && s.CustomerId == id, ct);
        if (site is null) return NotFound();
        await db.Sites.Where(s => s.CustomerId == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.IsHeadquarters, s => s.Id == siteId), ct);
        await audit.WriteAsync("site.headquarters", site, ct: ct);
        Message = "Hauptsitz geändert.";
        return RedirectToPage(new { id, tab = "sites" });
    }

    /// <summary>Steht nur während des Löschens (ab 0.98.0).</summary>
    public DeletionPreview? Deletion { get; private set; }

    /// <summary>Was beim Löschen verschwindet, für die Rückfrage (js/place-delete.js).</summary>
    public async Task<IActionResult> OnGetDeletePreviewAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersDeleteCustomer, false, ct);
        return customer is null || await places.FindAsync(id, null, ct) is not { } place ? denied ?? NotFound() : new JsonResult((await places.PreviewAsync(place, await userAccess.GetAsync(ct), ct)).ForPage());
    }

    /// <summary>Löscht den Kunden mit Standorten und Geräten, siehe <see cref="PlaceDeletion"/>.</summary>
    /// <param name="withDevices">Auch dann, wenn noch Geräte zum Kunden gehören. Ihre Agents werden deinstalliert.</param>
    /// <param name="now">Alles sofort löschen. Sonst bleibt der Kunde stehen, bis alle Agents weg sind.</param>
    public async Task<IActionResult> OnPostDeleteAsync(Guid id, string? confirm, bool withDevices = false, bool now = false, CancellationToken ct = default)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersDeleteCustomer, false, ct);
        if (customer is null || await places.FindAsync(id, null, ct) is not { } place) return denied ?? NotFound();
        // Mit Geräten darin wird es so ernst wie beim Entfernen eines Geräts.
        if (withDevices && !Bastion.Server.Pages.Devices.DetailsModel.Confirms(confirm))
        {
            (Message, MessageBad) = ($"Nicht gelöscht: Zum Bestätigen „{Bastion.Server.Pages.Devices.DetailsModel.ShownWord}“ eintippen.", true);
            return RedirectToPage(new { id });
        }
        var result = await places.DeleteAsync(place, withDevices, now, await userAccess.GetAsync(ct), ct);
        (Message, MessageBad) = (result.Message, !result.Ok);
        return result.Gone ? RedirectToPage("/Customers/Index") : RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostCancelDeleteAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersDeleteCustomer, false, ct);
        if (customer is null || await places.FindAsync(id, null, ct) is not { } place) return denied ?? NotFound();
        var result = await places.CancelAsync(place, ct);
        (Message, MessageBad) = (result.Message, !result.Ok);
        return RedirectToPage(new { id });
    }

    private async Task LoadAsync(CustomerEntity customer, string? tab, CancellationToken ct)
    {
        OneRowTabs = await userAccess.GetOneRowTabsAsync(ct);
        Customer = customer;
        Company = CompanyData.Parse(customer.CompanyJson);
        var access = await userAccess.GetAsync(ct);
        ViewData[RightsView.Customer] = (Guid?)customer.Id;
        if (customer.DeletionRequestedUtc is not null && await places.FindAsync(customer.Id, null, ct) is { } place) Deletion = await places.PreviewAsync(place, access, ct);
        Access = access;
        CanNetworks = access.Has(Permissions.Any.CustomersEdit, customer.Id) && access.Has(Permissions.NetworksEdit, customer.Id);
        CanDelete = access.Has(Permissions.CustomersDeleteCustomer, customer.Id);
        CanInstall = access.Has(Permissions.TokensView, customer.Id);
        CanSeeDevices = access.Has(Permissions.DevicesView, customer.Id);
        CanAddNetwork = CanSeeDevices && access.Has(Permissions.DevicesEditNetcreate, customer.Id);
        Tab = AllTabs.Any(t => t.Key == tab) ? tab! : CanSeeDevices ? "devices" : "overview";
        SetExtraRights(access, customer.Id);
        if (!TabVisible(Tab)) Tab = "overview";
        if (Tab == "vulnerabilities") Vulnerabilities = await SecurityModel.PageAsync(db, access, customer.Id, ct);

        var sites = await db.Sites.AsNoTracking().Where(s => s.CustomerId == customer.Id)
            .OrderByDescending(s => s.IsHeadquarters).ThenBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.Address, s.Phone, s.IsHeadquarters, s.MaintenanceUntilUtc, s.MaintenanceNote, s.Tags, s.InSetup, Deleting = s.DeletionRequestedUtc != null }).ToListAsync(ct);
        var siteIds = sites.Select(s => s.Id).ToList();
        var now = DateTimeOffset.UtcNow;
        var agents = await db.Agents.AsNoTracking().Where(a => a.SiteId != null && siteIds.Contains(a.SiteId.Value)).OrderBy(a => a.Hostname).WithoutInventory().ToListAsync(ct);
        var siteNames = sites.ToDictionary(s => s.Id, s => s.Name);
        var inherited = await Maintenance.SitesAsync(db, now, ct);
        var setup = await Commissioning.SitesAsync(db, ct);
        Maintenances = Maintenance.For(null, null, customer, now);
        CanMaintenance = access.Has(Permissions.Any.DevicesMaintenance, customer.Id);
        if (access.HasGlobal(Permissions.SettingsRemote))
            RemoteDialog = new("customer", customer.Id, customer.Name, Bastion.Server.Remote.RemoteRule.Parse(customer.RemoteRuleJson), remoteRules.ForGlobal, $"/customers/{customer.Id}");
        if (access.HasGlobal(Permissions.SettingsAgentui))
            InterfaceDialog = new("customer", customer.Id, customer.Name, InterfaceRule.Parse(customer.AgentInterfaceJson), new(interfaces.Global, "globaler Standard"), $"/customers/{customer.Id}");
        if (access.HasGlobal(Permissions.SettingsPasswords))
            PasswordRuleDialog = new(AdminPasswords.PasswordRules.Customer, customer.Id, customer.Name, passwordRules.Own(AdminPasswords.PasswordRules.Customer, customer.Id), new(passwordRules.Global, "globaler Standard"), $"/customers/{customer.Id}");
        var usable = await rustDesk.UsableAsync(db, ct);
        var locks = await remoteRules.ResolveAsync(db, agents, ct);
        Devices = CanSeeDevices
            ? agents.Select(a => ToRow(a, siteNames.GetValueOrDefault(a.SiteId!.Value, ""), IsOnline(a), now, Bastion.Server.Pages.IndexModel.ActsFor(access, customer.Id, a, locks[a.Id], usable.Contains(a.Id)), inherited.Contains(a.SiteId!.Value), offline.Current, setup.Contains(a.SiteId.Value))).ToList()
            : [];
        var networkDevices = await NetworkDevices.NetworkDeviceLink.WithDetails(db.NetworkDevices.AsNoTracking()).Where(d => d.CustomerId == customer.Id).OrderBy(d => d.Name).ToListAsync(ct);
        var networkLocks = await remoteRules.NetworkLocksAsync(db, networkDevices, ct);
        var network = networkDevices
            .Select(d => ToRow(d, NetworkDevices.NetworkDeviceLink.For(d, access, tracker, networkLocks[d.Id]))).ToList();
        if (CanSeeDevices) Devices = [.. Devices, .. network];
        // Zähler (Übersicht) auch ohne Geräterecht, nur Anzahlen.
        (AgentCount, DeviceCount) = (agents.Count, agents.Count + network.Count);
        var networkAgents = agents.Count(a => a.EffectiveDeviceType == NetworkDevices.NetworkDeviceKinds.AgentClass);
        (NetworkCount, NetworkAgentCount) = (network.Count, networkAgents);
        ServerCount = agents.Count(a => a.EffectiveDeviceType == "Server");
        WorkstationCount = agents.Count - ServerCount - networkAgents;
        AgentsOffline = agents.Count(a => !IsOnline(a));
        OfflineCount = AgentsOffline + network.Count(d => d.State.Key == "offline");
        var states = agents.Select(a => DeviceState.For(a, IsOnline(a), Maintenance.Active(a, now) || inherited.Contains(a.SiteId!.Value) || setup.Contains(a.SiteId.Value), now, offline.Current)).ToList();
        FaultCount = states.Count(x => x.Fault);
        WarningCount = states.Count(x => x.Warning);
        var siteTags = Tab == "sites" ? await TagInheritance.LoadAsync(db, "site", [.. sites.Select(s => s.Id)], ct) : null;
        Sites = sites.Select(s => new SiteRow(s.Id, s.Name, s.Address, s.Phone, s.IsHeadquarters, Devices.Where(d => d.SiteId == s.Id).ToList(), s.MaintenanceUntilUtc > now, s.MaintenanceNote, [.. s.Tags.Select(t => (t, (string?)null)), .. siteTags?[s.Id].Select(t => (t.Name, (string?)t.Text)) ?? []], setup.Contains(s.Id), s.Deleting)).ToList();
        SiteDeviceCounts = agents.Select(a => a.SiteId!.Value).Concat(network.Select(d => d.SiteId).OfType<Guid>()).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        await LoadExtrasAsync(customer.Id, agents, siteNames, access, ct);
        if (Tab == "fields")
            Fields = await HttpContext.RequestServices.GetRequiredService<Bastion.Server.CustomFields.CustomFieldService>()
                .PanelAsync("customer", customer.Id, "customer", access.Has(Permissions.CustomersEditFields, customer.Id), ct);
        if (Tab == "overview") Place = await Shared.PlaceCards.LoadAsync(HttpContext, db, access, customer, null, ct);
        if (Tab == "overview")
            KnownTags = (await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).Select(c => new { c.Tags, c.InheritedTags }).ToListAsync(ct))
                .SelectMany(c => c.Tags.Concat(c.InheritedTags)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public int DeviceCount { get; private set; }
    public int ServerCount { get; private set; }
    public int WorkstationCount { get; private set; }
    public bool CanAddNetwork { get; private set; }
    public int NetworkCount { get; private set; }
    /// <summary>OPNsense, NAS und Router mit Agent.</summary>
    public int NetworkAgentCount { get; private set; }
    /// <summary>Geräte mit Agent, nur sie können Nachrichten zeigen.</summary>
    public int AgentCount { get; private set; }
    public int AgentsOffline { get; private set; }
    public int OfflineCount { get; private set; }
    /// <summary>Server, die ohne Ankündigung nicht erreichbar sind (ab 0.47.0).</summary>
    public int FaultCount { get; private set; }
    public int WarningCount { get; private set; }
    public IReadOnlyDictionary<Guid, int> SiteDeviceCounts { get; private set; } = new Dictionary<Guid, int>();
}
