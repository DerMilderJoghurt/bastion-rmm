using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Customers;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Infrastructure;
using Bastion.Server.Languages;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Api;

/// <summary>
/// Abfragen, die es nur für die API gibt (ab 0.93.0): Geräte, Kunden und Standorte mit festen Feldnamen statt der Zeilen, die eine Seite gerade braucht.
/// Was jemand nicht sehen darf, fehlt oder gilt als nicht vorhanden, so wie auf den Seiten.
/// </summary>
public static class ApiQueries
{
    private static IResult Json(object value) => Results.Json(value, JsonSerializerOptions.Web);
    private static IResult Missing() => Results.Json(new { ok = false, error = Texts.Say(ApiRunner.NotFound) }, statusCode: StatusCodes.Status404NotFound);

    private static object? Maintained(IMaintainable? device, SiteEntity? site, CustomerEntity? customer)
        => Maintenance.For(device, site, customer, DateTimeOffset.UtcNow) is { Count: > 0 } list ? list.Select(m => new { until = m.Until, note = m.Note, by = m.By, checksPaused = m.Paused, window = m.Window, from = m.Origin.Length == 0 ? null : Texts.Say(m.Origin) }) : null;

    private static object? Of(CustomerEntity? c) => c is null ? null : new { id = c.Id, name = c.Name };
    private static object? Of(SiteEntity? s) => s is null ? null : new { id = s.Id, name = s.Name };

    // ---- Geräte ----
    public static async Task<IResult> DevicesAsync(string? q, Guid? customer, Guid? site, string? tag, string? platform, string? state, BastionDbContext db, UserAccess users, AgentConnectionTracker tracker, OfflineSettings offline,
        IOptions<BastionOptions> options, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        var query = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        if (customer is not null) query = query.Where(a => a.Site!.CustomerId == customer);
        if (site is not null) query = query.Where(a => a.SiteId == site);
        if (!string.IsNullOrEmpty(platform)) query = query.Where(a => a.OsPlatform == platform);
        var agents = await query.WithoutInventory().ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Include(s => s.Customer).ToDictionaryAsync(s => s.Id, ct);
        var inherited = await TagInheritance.LoadAsync(db, "device", null, ct);
        var now = DateTimeOffset.UtcNow;
        var setup = await Commissioning.SitesAsync(db, ct);
        var rows = agents.Select(a =>
        {
            var at = a.SiteId is { } id ? sites.GetValueOrDefault(id) : null;
            var online = tracker.IsConnected(a.Id) && a.LastSeenUtc >= now - options.Value.OfflineAfter;
            var maintenance = Maintenance.For(a, at, at?.Customer, now).Count > 0;
            return new
            {
                Agent = a, Site = at, Online = online, Maintenance = maintenance, Tags = TagInheritance.Join(a.Tags, inherited[a.Id].Select(t => t.Name)), Ip = Pages.IndexModel.LanIp(a.NetworkJson),
                State = DeviceState.For(a, online, maintenance || a.SiteId is { } s && setup.Contains(s), now, offline.Current),
            };
        });
        if (!string.IsNullOrWhiteSpace(tag)) rows = rows.Where(r => r.Tags.Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(state)) rows = rows.Where(r => state switch { "online" => r.Online, "offline" => !r.Online, "warning" => r.State.Warning, _ => r.State.Fault });
        if (!string.IsNullOrWhiteSpace(q))
        {
            var text = q.Trim();
            rows = rows.Where(r => new[] { r.Agent.Hostname, r.Agent.SystemHostname, r.Site?.Name, r.Site?.Customer?.Name, r.Agent.LastUser, r.Ip, r.Agent.PublicIp, r.Agent.OsDescription, r.Agent.SerialNumber }
                .Any(v => v?.Contains(text, StringComparison.OrdinalIgnoreCase) == true));
        }
        return Json(rows.OrderBy(r => r.Agent.Hostname, StringComparer.OrdinalIgnoreCase).Select(r => new
        {
            id = r.Agent.Id, name = r.Agent.Hostname, computerName = r.Agent.SystemHostname ?? r.Agent.Hostname, customer = Of(r.Site?.Customer), site = Of(r.Site), online = r.Online, state = r.State.Key, level = Level(r.State.Level),
            maintenance = r.Maintenance, platform = r.Agent.OsPlatform, os = r.Agent.OsDescription, type = r.Agent.EffectiveDeviceType, ip = r.Ip, publicIp = r.Agent.PublicIp ?? r.Agent.LastRemoteIp, lastUser = r.Agent.LastUser,
            agentVersion = r.Agent.AgentVersion, lastSeen = r.Agent.LastSeenUtc, tags = r.Tags, removal = RemovalState.Of(r.Agent)?.Key,
        }).ToList());
    }

    private static string Level(OfflineLevel level) => level switch { OfflineLevel.Fault => "fault", OfflineLevel.Warning => "warning", _ => "ok" };

    private static async Task<AgentEntity?> FindAsync(BastionDbContext db, UserAccess users, Guid id, CancellationToken ct)
        => await UserAccess.FilterDevices(db.Agents.AsNoTracking().Include(a => a.Site!.Customer).Include(a => a.ContactUser), await users.GetAsync(ct), Permissions.DevicesView).FirstOrDefaultAsync(a => a.Id == id, ct);

    public static async Task<IResult> DeviceAsync(Guid id, BastionDbContext db, UserAccess users, AgentConnectionTracker tracker, OfflineSettings offline, IOptions<BastionOptions> options, CancellationToken ct)
    {
        if (await FindAsync(db, users, id, ct) is not { } a) return Missing();
        var now = DateTimeOffset.UtcNow;
        var online = tracker.IsConnected(id) && a.LastSeenUtc >= now - options.Value.OfflineAfter;
        var maintenance = Maintained(a, a.Site, a.Site?.Customer);
        var state = DeviceState.For(a, online, maintenance is not null || a.Site is { InSetup: true } or { Customer.InSetup: true }, now, offline.Current);
        var inherited = (await TagInheritance.LoadAsync(db, "device", [id], ct))[id];
        var access = await users.GetAsync(ct);
        bool may(string right) => access.Has(right, a.Site?.CustomerId);
        var hardware = may(Permissions.DevicesViewHardware);
        return Json(new
        {
            id, name = a.Hostname, computerName = a.SystemHostname ?? a.Hostname, customer = Of(a.Site?.Customer), site = Of(a.Site), online, state = state.Key, level = Level(state.Level), stateSince = state.Since, maintenance,
            platform = a.OsPlatform, os = a.OsDescription, osVersion = a.OsVersion, osDisplayVersion = a.OsDisplayVersion, osBuild = a.OsBuild, architecture = a.Architecture, type = a.EffectiveDeviceType, laptop = a.IsLaptop, virtualization = a.Virtualization,
            manufacturer = a.Manufacturer, model = a.Model, serialNumber = a.SerialNumber, cpu = a.CpuModel, cpuCores = a.CpuCores, memoryBytes = a.TotalMemoryBytes, domain = a.Domain, organizationalUnit = a.AdOu, timeZone = a.TimeZone,
            ip = Pages.IndexModel.LanIp(a.NetworkJson), publicIp = a.PublicIp ?? a.LastRemoteIp, lastUser = a.LastUser, lastUserSeen = a.LastUserSeenUtc, bootTime = a.BootTimeUtc,
            tags = a.Tags, inheritedTags = inherited.Select(t => new { name = t.Name, from = t.From, kind = t.Kind }), notes = a.Notes, contact = a.ContactUser is { } u ? new { id = u.Id, name = u.DisplayName.Length > 0 ? u.DisplayName : u.Username } : null,
            dependsOn = a.DependsOnId, offlineMonitoring = a.OfflineMonitoring, scheduledRestart = a.ScheduledRestartUtc, removalRequested = a.RemovalRequestedUtc, removal = Removal(a),
            agentVersion = a.AgentVersion, created = a.CreatedUtc, lastSeen = a.LastSeenUtc, lastInventory = a.LastInventoryUtc,
            drives = hardware ? Operations.Json(a.DrivesJson) : null, network = may(Permissions.DevicesViewNetwork) ? Operations.Json(a.NetworkJson) : null, health = hardware ? Operations.Json(a.HealthJson) : null,
            hardware = hardware ? Operations.Json(a.HardwareJson) : null,
        });
    }

    /// <summary>Wie weit die Deinstallation ist, bei einem Fehler mit Ursachen und dem Log vom Gerät.</summary>
    private static object? Removal(AgentEntity a) => RemovalState.Of(a) is not { } r ? null : new
    {
        state = r.Key, label = Texts.Say(r.Label), started = a.UninstallStartedUtc, failed = a.UninstallFailedUtc,
        failure = a.UninstallFailedUtc is not null && UninstallFailure.Parse(a.UninstallFailureJson) is { } f ? new { reason = f.Reason, summary = Texts.Say(f.Summary), causes = f.Causes.Select(c => Texts.Say(c)), advice = Texts.Say(f.Advice), code = f.Code, log = f.Log } : null,
    };

    public static async Task<IResult> DeviceFieldsAsync(Guid id, BastionDbContext db, UserAccess users, CustomFieldService fields, CancellationToken ct)
        => await FindAsync(db, users, id, ct) is { } a && (await users.GetAsync(ct)).Has(Permissions.DevicesViewFields, a.Site?.CustomerId) ? Json(Fields(await fields.PanelAsync("device", id, CustomFieldRules.KindOf(a), false, ct))) : Missing();

    /// <summary>Kennwörter stehen nie dabei, nur dass eins hinterlegt ist.</summary>
    private static object Fields(CustomFieldPanel panel) => panel.Rows.Select(r => new
    {
        fieldId = r.Field.Id, techName = r.Field.TechName, name = r.Field.Name, category = r.Category, type = r.Field.Type, required = r.Field.Required, set = r.Own is not null, secret = r.Field.Type == "password",
        value = r.Field.Type == "password" ? null : r.Own?.Value ?? r.Inherited?.Value ?? (r.Field.DefaultValue.Length > 0 ? r.Field.DefaultValue : null),
        source = r.Own is not null ? "own" : r.Inherited is not null ? "inherited" : r.Field.DefaultValue.Length > 0 ? "default" : null,
        updated = r.Own?.UpdatedUtc, by = r.Own?.UpdatedBy,
    });

    private static object Of(ILinkEntity l) => new { id = l.Id, title = l.Title, url = l.Url, description = l.Description };

    public static async Task<IResult> DeviceLinksAsync(Guid id, BastionDbContext db, UserAccess users, CancellationToken ct)
        => await FindAsync(db, users, id, ct) is null ? Missing() : Json((await db.DeviceLinks.AsNoTracking().Where(l => l.AgentId == id).OrderBy(l => l.Title).ToListAsync(ct)).Select(Of));

    /// <summary>Was auf dem Server läuft und sich in Bastion verwalten lässt, mit seinem Zustand. Nur, was der Benutzer dort auch ansehen darf.</summary>
    public static async Task<IResult> ServerRolesAsync(Guid id, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        if (await FindAsync(db, users, id, ct) is not { } a) return Missing();
        var access = await users.GetAsync(ct);
        return Json((await ServerRoles.ServerRoleBook.ForAsync(db, a, p => access.Has(p, a.Site?.CustomerId), ct)).Select(r => new
        {
            key = r.Role.Key, title = Texts.Say(r.Role.Title), group = Texts.Say(r.Role.Group), state = r.Tone.Length > 0 ? r.Tone : r.Stand is null ? "unknown" : "ok", text = Texts.Say(r.Stand?.Text), url = $"/devices/{id}?tab={r.Role.Key}",
        }));
    }

    // ---- Netzwerkgeräte ----
    private static IQueryable<NetworkDeviceEntity> Network(BastionDbContext db, EffectiveAccess access) => NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking().Include(d => d.Customer).Include(d => d.Site), access);

    public static async Task<IResult> NetworkDevicesAsync(string? q, Guid? customer, Guid? site, bool? online, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        var query = Network(db, await users.GetAsync(ct));
        if (customer is not null) query = query.Where(d => d.CustomerId == customer);
        if (site is not null) query = query.Where(d => d.SiteId == site);
        if (online is not null) query = query.Where(d => d.Online == online);
        var list = (IEnumerable<NetworkDeviceEntity>)await query.OrderBy(d => d.Name).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(q)) list = list.Where(d => new[] { d.Name, d.Host, d.Ip, d.Mac, d.Customer?.Name, d.Site?.Name }.Any(v => v?.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) == true));
        return Json(list.Select(d => new
        {
            id = d.Id, name = d.Name, host = d.Host, kind = d.Kind, customer = Of(d.Customer), site = Of(d.Site), online = d.Online, ip = d.Ip, mac = d.Mac, pingMs = d.PingMs, problem = d.Problem, lastSeen = d.LastSeenUtc, tags = d.Tags,
        }).ToList());
    }

    public static async Task<IResult> NetworkDeviceAsync(Guid id, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        if (await Network(db, await users.GetAsync(ct)).Include(d => d.Monitor).FirstOrDefaultAsync(d => d.Id == id, ct) is not { } d) return Missing();
        var inherited = (await TagInheritance.LoadAsync(db, "device", [id], ct))[id];
        return Json(new
        {
            id, name = d.Name, host = d.Host, kind = d.Kind, customer = Of(d.Customer), site = Of(d.Site), monitor = d.Monitor is { } m ? new { id = m.Id, name = m.Hostname } : null, online = d.Online, ip = d.Ip, mac = d.Mac, pingMs = d.PingMs,
            problem = d.Problem, lastSeen = d.LastSeenUtc, @checked = d.CheckedUtc, maintenance = Maintained(d, d.Site, d.Customer), offlineMonitoring = d.OfflineMonitoring, dependsOn = d.DependsOnId, notes = d.Notes, tags = d.Tags,
            inheritedTags = inherited.Select(t => new { name = t.Name, from = t.From, kind = t.Kind }), web = new { port = d.WebPort, scheme = d.WebScheme }, ping = d.Ping, tr064 = d.Tr064,
            // Benutzer ja, Kennwörter nie.
            snmp = d.Snmp ? new { version = d.SnmpVersion, port = d.SnmpPort, user = d.SnmpUser } : null, ssh = d.Ssh ? new { port = d.SshPort, user = d.SshUser } : null, rest = d.Rest ? new { port = d.RestPort, tls = d.RestTls, user = d.RestUser } : null, vmware = d.Vmware ? new { port = d.VmwarePort, user = d.VmwareUser } : null,
            refreshed = d.RefreshedUtc, data = (await users.GetAsync(ct)).Has(Permissions.DevicesViewSnmp, d.CustomerId) ? Operations.Json(d.DataJson) : null,
        });
    }

    public static async Task<IResult> NetworkFieldsAsync(Guid id, BastionDbContext db, UserAccess users, CustomFieldService fields, CancellationToken ct)
        => await Network(db, await users.GetAsync(ct)).Where(d => d.Id == id).Select(d => new { d.CustomerId }).FirstOrDefaultAsync(ct) is { } d && (await users.GetAsync(ct)).Has(Permissions.DevicesViewFields, d.CustomerId) ? Json(Fields(await fields.PanelAsync("device", id, "network", false, ct))) : Missing();

    public static async Task<IResult> NetworkLinksAsync(Guid id, BastionDbContext db, UserAccess users, CancellationToken ct)
        => await Network(db, await users.GetAsync(ct)).AnyAsync(d => d.Id == id, ct) ? Json((await db.DeviceLinks.AsNoTracking().Where(l => l.NetworkDeviceId == id).OrderBy(l => l.Title).ToListAsync(ct)).Select(Of)) : Missing();

    // ---- Kunden und Standorte ----
    public static async Task<IResult> CustomersAsync(string? q, string? tag, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        var list = (IEnumerable<CustomerEntity>)await UserAccess.FilterCustomers(db.Customers.AsNoTracking().Include(c => c.Sites), access, Permissions.CustomersView).OrderBy(c => c.Name).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(tag)) list = list.Where(c => c.Tags.Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(q)) list = list.Where(c => new[] { c.Name, c.Number, c.Matchcode, c.Email, c.Phone, c.City }.Any(v => v?.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) == true));
        var devices = await db.Agents.Where(a => a.SiteId != null).GroupBy(a => a.Site!.CustomerId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return Json(list.Select(c => new
        {
            id = c.Id, name = c.Name, number = c.Number, matchcode = c.Matchcode, email = c.Email, phone = c.Phone, city = c.City, country = c.Country, tags = c.Tags, inSetup = c.InSetup, deletionRequested = c.DeletionRequestedUtc,
            maintenance = Maintenance.Active(c, DateTimeOffset.UtcNow), devices = devices.GetValueOrDefault(c.Id), sites = c.Sites.Where(_ => access.Has(Permissions.CustomersViewSites, c.Id)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(Of),
        }).ToList());
    }

    private static async Task<bool> SeesAsync(BastionDbContext db, UserAccess users, Guid customer, CancellationToken ct, string right = Permissions.CustomersView)
        => (await users.GetAsync(ct)).Has(right, customer) && await db.Customers.AnyAsync(c => c.Id == customer, ct);

    public static async Task<IResult> M365Async(Guid? customer, BastionDbContext db, UserAccess users, Microsoft365.M365Tenants clouds, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        var query = Microsoft365.M365Tenants.Filter(db.M365Tenants.AsNoTracking().Include(t => t.Customer), access, Permissions.CustomersView);
        if (customer is not null) query = query.Where(t => t.CustomerId == customer);
        var rows = await query.OrderBy(t => t.Customer!.Name).ThenBy(t => t.Name).ToListAsync(ct);
        var numbers = await Microsoft365.M365Views.NumbersAsync(db, [.. rows.Select(t => t.Id)], DateTimeOffset.UtcNow, ct);
        return Json(rows.Select(t => new
        {
            id = t.Id, name = t.Name, manage = t.Manage, numbers = numbers.GetValueOrDefault(t.Id), customer = Of(t.Customer), organization = t.Organization, domain = t.Domain, directory = t.Directory, intervalHours = t.IntervalHours, read = t.ReadUtc, reading = clouds.Reading(t.Id) is not null, error = t.Error is { } e ? Texts.Say(e) : null, errorSince = t.ErrorSinceUtc, secretUntil = t.SecretUntil,
        }).ToList());
    }

    public static async Task<IResult> CustomerAsync(Guid id, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        if (!await SeesAsync(db, users, id, ct)) return Missing();
        var c = await db.Customers.AsNoTracking().Include(x => x.Sites).FirstAsync(x => x.Id == id, ct);
        var access = await users.GetAsync(ct);
        var contacts = !access.Has(Permissions.CustomersViewContacts, id) ? [] : await db.CustomerContacts.AsNoTracking().Where(x => x.CustomerId == id).OrderBy(x => x.Name).ToListAsync(ct);
        var links = await db.CustomerLinks.AsNoTracking().Where(x => x.CustomerId == id).OrderBy(x => x.Title).ToListAsync(ct);
        return Json(new
        {
            id, name = c.Name, number = c.Number, matchcode = c.Matchcode, email = c.Email, phone = c.Phone, website = c.Website, street = c.Street, zip = c.Zip, city = c.City, country = c.Country, notes = c.Notes, aiNotes = c.AiNotes, tags = c.Tags,
            inheritedTags = c.InheritedTags, inSetup = c.InSetup, deletionRequested = c.DeletionRequestedUtc, maintenance = Maintained(c, null, null), created = c.CreatedUtc, updated = c.UpdatedUtc, company = Operations.Json(c.CompanyJson), sites = c.Sites.Where(_ => access.Has(Permissions.CustomersViewSites, id)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(Site),
            contacts = contacts.Select(Contact), links = links.Select(Of),
        });
    }

    private static JsonObject Site(SiteEntity s) => JsonSerializer.SerializeToNode(new
    {
        id = s.Id, name = s.Name, customer = Of(s.Customer), headquarters = s.IsHeadquarters, street = s.Street, addressExtra = s.AddressExtra, zip = s.Zip, city = s.City, country = s.Country, phone = s.Phone, email = s.Email, tags = s.Tags, inheritedTags = s.InheritedTags, inSetup = s.InSetup, deletionRequested = s.DeletionRequestedUtc,
    }, JsonSerializerOptions.Web)!.AsObject();

    private static object Contact(CustomerContactEntity c) => new { id = c.Id, siteId = c.SiteId, name = c.Name, position = c.Position, email = c.Email, phone = c.Phone, mobile = c.Mobile, notes = c.Notes, primary = c.IsPrimary };

    public static async Task<IResult> SitesAsync(Guid? customer, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        var allowed = (await users.GetAsync(ct)).CustomerIds(Permissions.CustomersViewSites);
        var query = db.Sites.AsNoTracking().Include(s => s.Customer).AsQueryable();
        if (allowed is not null) { var ids = allowed.ToList(); query = query.Where(s => ids.Contains(s.CustomerId)); }
        if (customer is not null) query = query.Where(s => s.CustomerId == customer);
        return Json((await query.OrderBy(s => s.Customer!.Name).ThenBy(s => s.Name).ToListAsync(ct)).Select(s => Site(s)));
    }

    public static async Task<IResult> SiteAsync(Guid id, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        if (await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct) is not { } s || !await SeesAsync(db, users, s.CustomerId, ct, Permissions.CustomersViewSites)) return Missing();
        var contacts = !(await users.GetAsync(ct)).Has(Permissions.CustomersViewContacts, s.CustomerId) ? [] : await db.CustomerContacts.AsNoTracking().Where(x => x.SiteId == id).OrderBy(x => x.Name).ToListAsync(ct);
        var site = Site(s);
        foreach (var (name, value) in JsonSerializer.SerializeToNode(new { notes = s.Notes, maintenance = Maintained(s, null, s.Customer), contacts = contacts.Select(Contact), created = s.CreatedUtc }, JsonSerializerOptions.Web)!.AsObject()) site[name] = value?.DeepClone();
        return Json(site);
    }

    public static async Task<IResult> CustomerFieldsAsync(Guid id, BastionDbContext db, UserAccess users, CustomFieldService fields, CancellationToken ct)
        => await SeesAsync(db, users, id, ct) ? Json(Fields(await fields.PanelAsync("customer", id, "customer", false, ct))) : Missing();

    public static async Task<IResult> SiteFieldsAsync(Guid id, BastionDbContext db, UserAccess users, CustomFieldService fields, CancellationToken ct)
        => await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is { } site && await SeesAsync(db, users, site.CustomerId, ct, Permissions.CustomersViewSites) ? Json(Fields(await fields.PanelAsync("site", id, "site", false, ct))) : Missing();

    // ---- Zugang ----
    public static async Task<IResult> MeAsync(HttpContext http, BastionDbContext db, UserAccess users, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        var names = await db.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return Json(new
        {
            name = http.User.Identity?.Name, kind = users.ApiKeyId is null ? "user" : http.User.HasClaim(c => c.Type == UserAccess.GrantorClaim) ? "program" : "apikey", fullAccess = access.IsFullAccess,
            permissions = access.List().Select(p => new { key = p.Permission, label = Texts.Say(Permissions.LabelOf(p.Permission)), customers = p.Customers?.Select(c => new { id = c, name = names.GetValueOrDefault(c) }) }),
        });
    }

    public static IResult PermissionList() => Json(Permissions.All.Select(p => new
    {
        key = p.Key, label = Texts.Say(p.Label), area = Texts.Say(p.Area), topic = Texts.Say(p.Topic), level = p.Level switch { PermissionLevel.View => "view", PermissionLevel.Use => "use", _ => "change" },
        dangerous = p.Danger, perCustomer = p.CustomerScoped, implies = p.Implies, formerly = p.Old,
    }));

    // ---- API-Keys ----
    private static async Task<bool> MayAsync(UserAccess users, string right, CancellationToken ct) => (await users.GetAsync(ct)).HasGlobal(right);
    private static IResult Denied() => Results.Json(new { ok = false, error = Texts.Say(ApiRunner.Denied) }, statusCode: StatusCodes.Status403Forbidden);
    private static IResult Result(string? error, object? done = null) => error is null ? Json(done ?? new { ok = true }) : Results.Json(new { ok = false, error = Texts.Say(error) }, statusCode: StatusCodes.Status400BadRequest);

    public static async Task<IResult> KeysAsync(ApiKeys keys, UserAccess users, CancellationToken ct) => await MayAsync(users, Permissions.ApiManageKeysView, ct) ? Json(await keys.ListAsync(ct)) : Denied();

    public static async Task<IResult> CreateKeyAsync([FromBody] ApiKeyInput input, ApiKeys keys, UserAccess users, CancellationToken ct)
    {
        if (!await MayAsync(users, Permissions.ApiManageKeys, ct)) return Denied();
        var (key, secret, error) = await keys.CreateAsync(input, ct);
        return Result(error, new { ok = true, id = key?.Id, key = secret });
    }

    /// <summary>Was der Aufruf nicht nennt, bleibt. Sonst hübe ein neuer Name still die erlaubten Adressen und das Ablaufdatum auf.</summary>
    public static async Task<IResult> UpdateKeyAsync(Guid id, [FromBody] ApiKeyInput input, HttpContext http, ApiKeys keys, UserAccess users, CancellationToken ct)
    {
        if (!await MayAsync(users, Permissions.ApiManageKeys, ct)) return Denied();
        if (await keys.FindAsync(id, ct) is not { } key) return Missing();
        http.Request.Body.Position = 0;
        var sent = (await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) as JsonObject)?.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var old = ApiKeys.InputOf(key);
        return Result(await keys.UpdateAsync(key, new(sent.Contains("name") ? input.Name : old.Name, sent.Contains("role") ? input.Role : old.Role, sent.Contains("expires") ? input.Expires : old.Expires, sent.Contains("ips") ? input.Ips : old.Ips,
            sent.Contains("language") ? input.Language : old.Language, sent.Contains("disabled") ? input.Disabled : old.Disabled, sent.Contains("pauseFrom") ? input.PauseFrom : old.PauseFrom, sent.Contains("pauseUntil") ? input.PauseUntil : old.PauseUntil,
            sent.Contains("windows") ? input.Windows : old.Windows), ct));
    }

    public static async Task<IResult> RevokeKeyAsync(Guid id, ApiKeys keys, UserAccess users, CancellationToken ct)
        => !await MayAsync(users, Permissions.ApiManageKeysRevoke, ct) ? Denied() : await keys.FindAsync(id, ct) is { } key ? Result(await keys.RevokeAsync(key, ct)) : Missing();

    public static async Task<IResult> DeleteKeyAsync(Guid id, ApiKeys keys, UserAccess users, CancellationToken ct)
        => !await MayAsync(users, Permissions.ApiManageKeysRevoke, ct) ? Denied() : await keys.FindAsync(id, ct) is { } key ? Result(await keys.DeleteAsync(key, ct)) : Missing();

    public static async Task<IResult> ProgramsAsync(McpConnections connections, UserAccess users, CancellationToken ct) => await MayAsync(users, Permissions.ApiManageMcpView, ct) ? Json(await connections.ListAsync(ct)) : Denied();

    public sealed record ProgramNameInput(string? Name);

    public static async Task<IResult> RenameProgramAsync(Guid id, [FromBody] ProgramNameInput input, McpConnections connections, UserAccess users, CancellationToken ct)
        => !await MayAsync(users, Permissions.ApiManageMcpManage, ct) ? Denied() : await connections.FindAsync(id, ct) is { } connection ? Result(await connections.RenameAsync(connection, input.Name, ct)) : Missing();

    public static async Task<IResult> DisconnectProgramAsync(Guid id, McpConnections connections, UserAccess users, CancellationToken ct)
    {
        if (!await MayAsync(users, Permissions.ApiManageMcpManage, ct)) return Denied();
        if (await connections.FindAsync(id, ct) is not { } connection) return Missing();
        await connections.DisconnectAsync(connection, ct);
        return Result(null);
    }

    // ---- Verzeichnisse ----
    public static async Task<IResult> SensorsAsync(string? platform, CheckService checks, UserAccess users, CancellationToken ct)
        => (await users.GetAsync(ct)).HasAny(Permissions.ChecksView) ? Results.Json(CheckViews.Sensors(checks, platform, null), Texts.Web) : Denied();

    public static async Task<IResult> SectionsAsync(UserAccess users, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        return Json(InfraSection.All.Where(s => s.Allowed(access)).Select(s => new { key = s.Key, title = Texts.Say(s.Title), text = Texts.Say(s.Text), grouped = s.Grouped }));
    }
}
