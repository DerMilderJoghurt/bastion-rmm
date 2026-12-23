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
    public DateTimeOffset? LogoUpdated { get; private set; }

    // Zustand (Übersicht)
    public int RebootCount { get; private set; }
    public int UpdateCount { get; private set; }

    private void SetExtraRights(EffectiveAccess access, Guid customer)
    {
        CanMessage = access.Has(Permissions.DevicesMessage, customer);
        CanSeeSoftwareUpdates = access.Has(Permissions.SoftwareView, customer);
        CanSeeWindowsUpdates = access.Has(Permissions.UpdatesView, customer);
        CanScan = access.Has(Permissions.VulnerabilitiesManage, customer);
        CanVulnerabilities = access.Has(Permissions.VulnerabilitiesView, customer);
        CanInstallWindowsUpdates = access.Has(Permissions.UpdatesInstall, customer);
    }

    public bool TabVisible(string key) => key switch
    {
        "devices" => CanSeeDevices,
        "vulnerabilities" => CanVulnerabilities,
        "updates" => CanSeeSoftwareUpdates || CanSeeWindowsUpdates,
        _ => true,
    };

    private async Task LoadExtrasAsync(Guid customer, IReadOnlyList<AgentEntity> agents, IReadOnlyDictionary<Guid, string> siteNames, EffectiveAccess access, CancellationToken ct)
    {
        ContactCount = await db.CustomerContacts.CountAsync(c => c.CustomerId == customer, ct);
        LinkCount = await db.CustomerLinks.CountAsync(l => l.CustomerId == customer, ct);
        switch (Tab)
        {
            case "overview":
                RebootCount = agents.Count(a => reboots.Pending(HealthStore.Parse(a.HealthJson)) == true);
                UpdateCount = agents.Sum(a => Bastion.Server.Pages.IndexModel.UpdateCount(a.HealthJson) ?? 0);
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
                    Software = await SoftwareUpdateList.LoadAsync(db, tracker, access, options.Value.OfflineAfter, customer, ct);
                    break;
                }
                var windows = agents.Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null)
                    .Select(a => (Agent: a, List: HealthStore.Parse(a.HealthJson)?.OsUpdateList)).ToList();
                WindowsWithoutList = windows.Count(x => x.List is null);
                WindowsUpdates = windows.SelectMany(x => (x.List ?? []).Select(u => new WindowsUpdateRow(x.Agent.Id, x.Agent.Hostname, x.Agent.EffectiveDeviceType ?? "–",
                    siteNames.GetValueOrDefault(x.Agent.SiteId!.Value, ""), IsOnline(x.Agent), u.Id, u.Title, u.Kb, u.Severity, u.Category, u.SizeBytes, u.RebootRequired,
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

    public async Task<IActionResult> OnPostContactAsync(Guid id, [FromForm] ContactInput input, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, false, ct);
        if (customer is null) return denied!;
        var name = Validation.Clean(input.Name, 200);
        var email = Validation.Clean(input.Email, 200);
        if (name.Length == 0) return Fail(id, "contacts", "Bitte einen Namen angeben.");
        if (email.Length > 0 && !email.Contains('@')) return Fail(id, "contacts", "Die E-Mail-Adresse ist ungültig.");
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
        return Back(id, "contacts", $"Ansprechpartner „{name}“ gespeichert.");
    }

    public async Task<IActionResult> OnPostDeleteContactAsync(Guid id, Guid contactId, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, false, ct);
        if (customer is null) return denied!;
        var contact = await db.CustomerContacts.FirstOrDefaultAsync(c => c.Id == contactId && c.CustomerId == id, ct);
        if (contact is null) return NotFound();
        db.CustomerContacts.Remove(contact);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.contact", customer, $"{contact.Name} gelöscht", ct);
        return Back(id, "contacts", $"Ansprechpartner „{contact.Name}“ gelöscht.");
    }

    // ---------- Verknüpfungen ----------
    /// <summary>Nur http und https; ohne Schema gilt https. Null = ungültig.</summary>
    internal static string? NormalizeUrl(string? input)
    {
        var text = Validation.Clean(input, 2000);
        if (text.Length == 0) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.Host.Length > 0 && uri.AbsoluteUri.Length <= 2000 ? uri.AbsoluteUri : null;
    }

    public async Task<IActionResult> OnPostLinkAsync(Guid id, Guid? linkId, string? title, string? url, string? description, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, false, ct);
        if (customer is null) return denied!;
        if (NormalizeUrl(url) is not { } target) return Fail(id, "links", "Die Adresse ist ungültig. Erlaubt sind http- und https-Adressen.");
        CustomerLinkEntity? link;
        if (linkId is { } lid)
        {
            link = await db.CustomerLinks.FirstOrDefaultAsync(l => l.Id == lid && l.CustomerId == id, ct);
            if (link is null) return NotFound();
        }
        else
        {
            link = new CustomerLinkEntity { Id = Guid.CreateVersion7(), CustomerId = id, CreatedUtc = DateTimeOffset.UtcNow };
            db.CustomerLinks.Add(link);
        }
        var name = Validation.Clean(title, 200);
        link.Title = name.Length > 0 ? name : new Uri(target).Host;
        link.Url = target;
        link.Description = Validation.Clean(description, 500);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customer.link", customer, $"{link.Title} {(linkId is null ? "angelegt" : "geändert")}", ct);
        return Back(id, "links", $"Verknüpfung „{link.Title}“ gespeichert.");
    }

    public async Task<IActionResult> OnPostDeleteLinkAsync(Guid id, Guid linkId, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, false, ct);
        if (customer is null) return denied!;
        var link = await db.CustomerLinks.FirstOrDefaultAsync(l => l.Id == linkId && l.CustomerId == id, ct);
        if (link is null) return NotFound();
        db.CustomerLinks.Remove(link);
        await db.SaveChangesAsync(ct);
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
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, false, ct);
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
        var (customer, denied) = await AuthorizeAsync(id, Permissions.CustomersEdit, false, ct);
        if (customer is null) return denied!;
        await db.CustomerLogos.Where(l => l.CustomerId == id).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("customer.update", customer, "Logo entfernt", ct);
        return Result(true, "Logo entfernt.");
    }

    // ---------- Nachricht an alle Geräte ----------
    public async Task<IActionResult> OnPostMessageAllAsync(Guid id, string? title, string? text, int timeout, Guid? siteId, string? target, string? tab, CancellationToken ct)
    {
        var (customer, denied) = await AuthorizeAsync(id, Permissions.DevicesMessage, false, ct);
        if (customer is null) return denied!;
        var back = AllTabs.Any(t => t.Key == tab) ? tab! : "devices";
        var message = Validation.Clean(text, 1000);
        if (message.Length == 0) return Fail(id, back, "Die Nachricht ist leer.");
        var agents = (await db.Agents.AsNoTracking().Where(a => a.Site != null && a.Site.CustomerId == id && a.RemovalRequestedUtc == null && (siteId == null || a.SiteId == siteId)).ToListAsync(ct))
            .Where(a => target is not ("Workstation" or "Server") || a.EffectiveDeviceType == target).ToList();
        var online = agents.Where(IsOnline).ToList();
        if (online.Count == 0) return Fail(id, back, "Keines der gewählten Geräte ist online, es wurde nichts gesendet.");
        var args = new Dictionary<string, string>
        {
            ["title"] = Validation.Clean(title, 100), ["message"] = message, ["timeout"] = Math.Clamp(timeout, 0, 86400).ToString(),
        };
        var user = User.Identity?.Name ?? "unbekannt";
        var results = await Task.WhenAll(online.Select(async a => (a.Hostname, Result: await actions.RunAsync(a.Id, AgentActions.Message, args, user, ct))));
        var failed = results.Where(r => !r.Result.Ok).Select(r => r.Hostname).ToList();
        var sent = results.Length - failed.Count;
        var offline = agents.Count - online.Count;
        await audit.WriteAsync("customer.message", customer, $"{sent} von {agents.Count} Geräten: {message[..Math.Min(message.Length, 200)]}", ct,
            sent == 0 ? "Kein Gerät hat die Nachricht angenommen." : null);
        return Back(id, back, $"Nachricht an {sent} von {agents.Count} Geräten gesendet."
            + (offline > 0 ? $" Offline: {offline}." : "")
            + (failed.Count > 0 ? $" Nicht angenommen: {string.Join(", ", failed.Take(10))}{(failed.Count > 10 ? " …" : "")}." : ""));
    }

    // ---------- Windows-Updates ----------
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9.+:_-]{0,127}$")]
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
        var (customer, denied) = await AuthorizeAsync(id, Permissions.UpdatesInstall, false, ct);
        if (customer is null) return denied!;
        if (ParseUpdateSelection(items) is not { } selection) return BadRequest();
        var ids = selection.Keys.ToList();
        var agents = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id) && a.Site != null && a.Site.CustomerId == id && a.OsPlatform == "windows" && a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname }).ToListAsync(ct);
        var user = User.Identity?.Name ?? "unbekannt";
        var results = await Task.WhenAll(agents.Select(async a => (a.Id, a.Hostname, Count: selection[a.Id].Count, Result: await actions.RunAsync(a.Id, AgentActions.UpdateAction,
            new Dictionary<string, string> { ["op"] = "install", ["ids"] = string.Join(',', selection[a.Id]) }, user, ct))));
        foreach (var r in results)
            await audit.WriteAsync("updates.install", AuditTarget.Device(r.Id, r.Hostname), $"{r.Count} ausgewählte, über die Kundenseite", ct, r.Result.Failure(), r.Result.JobId());
        return new JsonResult(new
        {
            started = results.Count(r => r.Result.Ok),
            failed = results.Where(r => !r.Result.Ok).Select(r => new { name = r.Hostname, message = r.Result.Message }),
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
