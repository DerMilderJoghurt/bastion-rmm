using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Customers;

/// <summary>Kundenseite ab 0.44.0: Ansprechpartner, Verknüpfungen, Logo, Updates und „Nachricht an alle Geräte“.</summary>
public sealed partial class DetailsModel
{
    public const int MaxLogoBytes = 2 * 1024 * 1024;
    public const int MaxUpdatesPerRun = 2000;

    [TempData] public bool MessageBad { get; set; }
    public bool CanMessage { get; private set; }
    public bool CanSeeSoftwareUpdates { get; private set; }
    public bool CanSeeWindowsUpdates { get; private set; }
    public bool CanInstallWindowsUpdates { get; private set; }

    /// <summary>Unterreiter von „Updates“: software oder windows.</summary>
    public string UpdatesTab { get; private set; } = "software";
    public SoftwareUpdateList? Software { get; private set; }

    public sealed record WindowsUpdateRow(Guid DeviceId, string Device, string Class, string Site, bool Online, string Id, string Title, string? Kb, string? Severity,
        string? Category, long? Size, bool Reboot, bool Downloaded);
    public IReadOnlyList<WindowsUpdateRow> WindowsUpdates { get; private set; } = [];
    /// <summary>Windows-Geräte ohne Liste (Agent vor 0.44.0 oder noch keine Suche).</summary>
    public int WindowsWithoutList { get; private set; }

    public IReadOnlyList<CustomerContactEntity> Contacts { get; private set; } = [];
    public IReadOnlyList<CustomerLinkEntity> Links { get; private set; } = [];
    public int ContactCount { get; private set; }
    public int LinkCount { get; private set; }
    /// <summary>Reiter „Zuweisungen“ (ab 0.70.2).</summary>
    public bool CanAssignments { get; private set; }
    public int AssignmentCount { get; private set; }
    public DateTimeOffset? LogoUpdated { get; private set; }

    // Zustand (Übersicht)
    public int RebootCount { get; private set; }
    public string? RebootTip { get; private set; }
    public int UpdateCount { get; private set; }

    private void SetExtraRights(EffectiveAccess access, Guid customer)
    {
        CanMessage = access.Has(Permissions.DevicesMessageMany, customer);
        CanSeeSoftwareUpdates = access.Has(Permissions.SoftwareView, customer);
        CanSeeWindowsUpdates = access.Has(Permissions.UpdatesView, customer);
        CanScan = access.Has(Permissions.VulnerabilitiesManageScan, customer);
        CanVulnerabilities = access.Has(Permissions.VulnerabilitiesView, customer);
        CanAssignments = access.HasGlobal(Permissions.AssignmentsView);
        CanInstallWindowsUpdates = access.Has(Permissions.UpdatesInstallNow, customer);
    }

    public bool TabVisible(string key) => key switch
    {
        "devices" => CanSeeDevices,
        "sites" => May(Permissions.CustomersViewSites),
        "contacts" => May(Permissions.CustomersViewContacts),
        "assignments" => CanAssignments,
        "credentials" => May(Permissions.CredentialsView),
        "m365" => May(Permissions.M365View),
        "vulnerabilities" => CanVulnerabilities,
        "updates" => CanSeeSoftwareUpdates || CanSeeWindowsUpdates,
        _ => true,
    };

    private async Task LoadExtrasAsync(Guid customer, IReadOnlyList<AgentEntity> agents, IReadOnlyDictionary<Guid, string> siteNames, EffectiveAccess access, CancellationToken ct)
    {
        ContactCount = await db.CustomerContacts.CountAsync(c => c.CustomerId == customer, ct);
        if (May(Permissions.M365View)) M365Count = await db.M365Tenants.CountAsync(t => t.CustomerId == customer, ct);
        LinkCount = await db.CustomerLinks.CountAsync(l => l.CustomerId == customer, ct);
        if (CanAssignments) AssignmentCount = (await HttpContext.RequestServices.GetRequiredService<Bastion.Server.Assignments.AssignmentReview>().ForCustomerAsync(customer, [.. siteNames.Keys], null, ct)).Count;
        switch (Tab)
        {
            case "overview":
                var waiting = agents.Select(a => (a.Hostname, Health: HealthStore.Parse(a.HealthJson))).Where(a => reboots.Pending(a.Health) == true).ToList();
                RebootCount = waiting.Count;
                // Welche Geräte und warum, damit man dafür nicht jedes öffnen muss.
                if (waiting.Count > 0) RebootTip = string.Join('\n', waiting.OrderBy(a => a.Hostname, StringComparer.CurrentCultureIgnoreCase).Take(15).Select(a => $"{a.Hostname}: {(reboots.Counting(a.Health) is { Count: > 0 } why ? string.Join(", ", why.Select(r => Languages.Texts.Say(RebootRules.LabelOf(r)))) : Languages.Texts.Say("ohne Grund"))}")
                    .Prepend("Neustart ausstehend").Concat(waiting.Count > 15 ? [$"und {waiting.Count - 15} weitere"] : []));
                UpdateCount = agents.Sum(a => Bastion.Server.Pages.IndexModel.UpdateCounts(patches.Open(a.Id, HealthStore.Parse(a.HealthJson))).Total ?? 0);
                break;
            case "contacts":
                Contacts = await db.CustomerContacts.AsNoTracking().Where(c => c.CustomerId == customer)
                    .OrderByDescending(c => c.IsPrimary).ThenBy(c => c.Name).ToListAsync(ct);
                break;
            case "links":
                Links = await db.CustomerLinks.AsNoTracking().Where(l => l.CustomerId == customer).OrderBy(l => l.Title).ToListAsync(ct);
                break;
            case "company":
                LogoUpdated = await db.CustomerLogos.Where(l => l.CustomerId == customer).Select(l => (DateTimeOffset?)l.UpdatedUtc).FirstOrDefaultAsync(ct);
                break;
            case "updates":
                UpdatesTab = CanSeeWindowsUpdates && (Request.Query["utab"] == "windows" || !CanSeeSoftwareUpdates) ? "windows" : "software";
                if (UpdatesTab == "software")
                {
                    Software = await SoftwareUpdateList.LoadAsync(db, tracker, access, options.Value.OfflineAfter, customer, HttpContext.RequestServices.GetRequiredService<Bastion.Server.Packages.PackageGuard>(), ct);
                    break;
                }
                var windows = agents.Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null)
                    .Select(a => (Agent: a, List: patches.Open(a.Id, HealthStore.Parse(a.HealthJson))?.OsUpdateList)).ToList();
                WindowsWithoutList = windows.Count(x => x.List is null);
                WindowsUpdates = windows.SelectMany(x => (x.List ?? []).Select(u => new WindowsUpdateRow(x.Agent.Id, x.Agent.Hostname, x.Agent.EffectiveDeviceType ?? "–",
                    siteNames.GetValueOrDefault(x.Agent.SiteId!.Value, ""), IsOnline(x.Agent), u.Id, u.Title, u.Kb, u.Severity, u.Category, Updates.UpdateSizes.Known(u).SizeBytes, u.RebootRequired,
                    u.Status == "downloaded"))).ToList();
                break;
        }
    }

    // ---------- Ansprechpartner ----------
    public sealed class ContactInput
    {
        public Guid? ContactId { get; set; }
        public string? Name { get; set; }
        public string? Position { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Mobile { get; set; }
        public string? Notes { get; set; }
        public Guid? SiteId { get; set; }
        public bool Primary { get; set; }
    }

    public async Task<IActionResult> OnPostContactAsync(Guid id, [FromForm] ContactInput input, Guid? back, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditContacts, false, ct);
        if (customer is null) return denied!;
        var name = Validation.Clean(input.Name, 200);
        var email = Validation.Clean(input.Email, 200);
        if (name.Length == 0) return ToContacts(id, back, "Bitte einen Namen angeben.", bad: true);
        if (email.Length > 0 && !email.Contains('@')) return ToContacts(id, back, "Die E-Mail-Adresse ist ungültig.", bad: true);
        if (input.SiteId is { } site && !await db.Sites.AnyAsync(s => s.Id == site && s.CustomerId == id, ct)) return BadRequest();
        CustomerContactEntity? contact;
        if (input.ContactId is { } cid)
        {
            contact = await db.CustomerContacts.FirstOrDefaultAsync(c => c.Id == cid && c.CustomerId == id, ct);
            if (contact is null) return NotFound();
        }
        else
        {
            contact = new CustomerContactEntity { Id = Guid.CreateVersion7(), CustomerId = id, CreatedUtc = DateTimeOffset.UtcNow };
            db.CustomerContacts.Add(contact);
        }
        contact.Name = name;
        contact.Position = Validation.Clean(input.Position, 200);
        contact.Email = email;
        contact.Phone = Validation.Clean(input.Phone, 64);
        contact.Mobile = Validation.Clean(input.Mobile, 64);
        contact.Notes = Validation.Clean(input.Notes, 1000);
        contact.SiteId = input.SiteId;
        contact.IsPrimary = input.Primary;
        await db.SaveChangesAsync(ct);
        if (input.Primary)
            await db.CustomerContacts.Where(c => c.CustomerId == id && c.Id != contact.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.IsPrimary, false), ct);
        await audit.WriteAsync("customer.contact", customer, $"{name} {(input.ContactId is null ? "angelegt" : "geändert")}", ct);
        return ToContacts(id, back, $"Ansprechpartner „{name}“ gespeichert.");
    }

    public async Task<IActionResult> OnPostDeleteContactAsync(Guid id, Guid contactId, Guid? back, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditContacts, false, ct);
        if (customer is null) return denied!;
        var contact = await db.CustomerContacts.FirstOrDefaultAsync(c => c.Id == contactId && c.CustomerId == id, ct);
        if (contact is null) return NotFound();
        db.CustomerContacts.Remove(contact);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.contact", customer, $"{contact.Name} gelöscht", ct);
        return ToContacts(id, back, $"Ansprechpartner „{contact.Name}“ gelöscht.");
    }

    /// <summary>Zurück dorthin, wo der Ansprechpartner bearbeitet wurde: zum Standort oder zum Kunden.</summary>
    private RedirectToPageResult ToContacts(Guid id, Guid? site, string message, bool bad = false)
    {
        var back = bad ? Fail(id, "contacts", message) : Back(id, "contacts", message);
        return site is { } to ? RedirectToPage("/Sites/Details", new { id = to }) : back;
    }

    // ---------- Verknüpfungen ----------
    public async Task<IActionResult> OnPostLinkAsync(Guid id, Guid? linkId, string? title, string? url, string? description, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditNotes, false, ct);
        if (customer is null) return denied!;
        var saved = await WebLinks.SaveAsync(db, db.CustomerLinks.Where(l => l.CustomerId == id), () => new CustomerLinkEntity { CustomerId = id }, linkId, title, url, description, ct);
        if (saved.Error is not null) return Fail(id, "links", saved.Error);
        if (saved.Link is not { } link) return NotFound();
        await audit.WriteAsync("customer.link", customer, $"{link.Title} {(linkId is null ? "angelegt" : "geändert")}", ct);
        return Back(id, "links", $"Verknüpfung „{link.Title}“ gespeichert.");
    }

    public async Task<IActionResult> OnPostDeleteLinkAsync(Guid id, Guid linkId, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditNotes, false, ct);
        if (customer is null) return denied!;
        if (await WebLinks.DeleteAsync(db, db.CustomerLinks.Where(l => l.CustomerId == id), linkId, ct) is not { } link) return NotFound();
        await audit.WriteAsync("customer.link", customer, $"{link.Title} gelöscht", ct);
        return Back(id, "links", $"Verknüpfung „{link.Title}“ gelöscht.");
    }

    // ---------- Logo ----------
    /// <summary>Bildtyp anhand der ersten Bytes; der Dateiname und der gemeldete Typ zählen nicht. Null = nicht erlaubt.</summary>
    internal static string? ImageType(ReadOnlySpan<byte> data)
        => data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
            : data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
            : data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8) ? "image/gif"
            : data.Length > 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8) ? "image/webp" : null;

    public async Task<IActionResult> OnGetLogoAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersView, false, ct);
        if (customer is null) return denied!;
        var logo = await db.CustomerLogos.AsNoTracking().FirstOrDefaultAsync(l => l.CustomerId == id, ct);
        if (logo is null) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, no-cache";
        return File(logo.Data, logo.ContentType);
    }

    public async Task<IActionResult> OnPostLogoAsync(Guid id, IFormFile? logo, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditCompany, false, ct);
        if (customer is null) return denied!;
        if (logo is null || logo.Length == 0) return Result(false, "Bitte eine Datei auswählen.");
        if (logo.Length > MaxLogoBytes) return Result(false, "Das Logo ist zu groß (höchstens 2 MB).");
        using var buffer = new MemoryStream((int)logo.Length);
        await logo.CopyToAsync(buffer, ct);
        var data = buffer.ToArray();
        if (ImageType(data) is not { } type) return Result(false, "Erlaubt sind PNG, JPEG, GIF und WEBP.");
        var row = await db.CustomerLogos.FirstOrDefaultAsync(l => l.CustomerId == id, ct);
        if (row is null) db.CustomerLogos.Add(row = new CustomerLogoEntity { CustomerId = id });
        row.ContentType = type;
        row.Data = data;
        row.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.update", customer, "Logo", ct);
        return Result(true, "Logo gespeichert.");
    }

    public async Task<IActionResult> OnPostDeleteLogoAsync(Guid id, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEditCompany, false, ct);
        if (customer is null) return denied!;
        await db.CustomerLogos.Where(l => l.CustomerId == id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("customer.update", customer, "Logo entfernt", ct);
        return Result(true, "Logo entfernt.");
    }

    // ---------- Windows-Updates ----------
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9.+:_@-]{0,127}$")]
    private static partial Regex UpdateIdPattern();

    /// <summary>Zeilen „Gerät|Update“ nach Gerät gruppiert. Null, wenn etwas nicht stimmt (dann wird nichts installiert).</summary>
    internal static Dictionary<Guid, List<string>>? ParseUpdateSelection(string? items)
    {
        var lines = (items ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        if (lines.Count is 0 or > MaxUpdatesPerRun) return null;
        var map = new Dictionary<Guid, List<string>>();
        foreach (var line in lines)
        {
            var i = line.IndexOf('|');
            if (i <= 0 || !Guid.TryParse(line[..i], out var device) || !UpdateIdPattern().IsMatch(line[(i + 1)..])) return null;
            if (!map.TryGetValue(device, out var list)) map[device] = list = [];
            list.Add(line[(i + 1)..]);
        }
        return map;
    }

    /// <summary>Installiert die gewählten Windows-Updates sofort. Der Agent startet das Gerät danach nicht selbst neu.</summary>
    public async Task<IActionResult> OnPostInstallUpdatesAsync(Guid id, string? items, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.UpdatesInstallNow, false, ct);
        if (customer is null) return denied!;
        if (ParseUpdateSelection(items) is not { } selection) return BadRequest();
        var ids = selection.Keys.ToList();
        var agents = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id) && a.Site != null && a.Site.CustomerId == id && a.OsPlatform == "windows" && a.RemovalRequestedUtc == null)
            .ToListAsync(ct);
        var user = User.Identity?.Name ?? "unbekannt";
        // Was offline ist, holt es nach (ab 0.70.4).
        var away = agents.Where(a => !tracker.IsConnected(a.Id)).ToList();
        var queued = new List<(string Name, AgentActionResult Result)>();
        foreach (var a in away)
            queued.Add((a.Hostname, await queue.AddAsync(db, audit, a, Permissions.UpdatesInstallNow, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "install", ["ids"] = string.Join(',', selection[a.Id]), ["quit"] = "" },
                "updates.install", $"{selection[a.Id].Count} ausgewählte, über die Kundenseite", userAccess, ct)));
        var results = await Task.WhenAll(agents.Except(away).Select(async a => (a.Id, a.Hostname, Count: selection[a.Id].Count, Result: await actions.RunAsync(a.Id, AgentActions.UpdateAction,
            new Dictionary<string, string> { ["op"] = "install", ["ids"] = string.Join(',', selection[a.Id]) }, user, ct))));
        foreach (var r in results)
            await audit.WriteAsync("updates.install", AuditTarget.Device(r.Id, r.Hostname), $"{r.Count} ausgewählte, über die Kundenseite", ct, r.Result.Failure(), r.Result.JobId());
        return new JsonResult(new
        {
            started = results.Count(r => r.Result.Ok), waiting = queued.Count(q => q.Result.Ok),
            failed = results.Select(r => (Name: r.Hostname, r.Result)).Concat(queued).Where(r => !r.Result.Ok).Select(r => new { name = r.Name, message = r.Result.Message }),
        });
    }

    private RedirectToPageResult Back(Guid id, string tab, string message)
    {
        Message = message;
        return RedirectToPage(new { id, tab });
    }

    private RedirectToPageResult Fail(Guid id, string tab, string message)
    {
        MessageBad = true;
        return Back(id, tab, message);
    }

    private static JsonResult Result(bool ok, string message) => new(new { ok, message });
}
