using Bastion.Server.Agents;
using Bastion.Server.CustomFields;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Recent;
using Bastion.Server.Remote;
using Bastion.Server.Snmp;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.NetDevices;

/// <summary>Seite eines Netzwerkgeräts (ab 0.66.0).</summary>
public sealed partial class DetailsModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, NetworkDeviceMonitor monitor, NetworkDeviceService service, RouterControl router,
    CustomFieldService customFields, LogRetention retention, AuditLog audit, RemoteGate gate, RemoteRules remoteRules, SnmpWalks walks, MibLibrary mibs, KnownDevices known, Topology.Dependencies dependencies, Bastion.Server.Assignments.ScheduleZones zones, SshRunner ssh, Bastion.Server.NetworkDevices.MikroTik.RosClient routers, MaintenanceService maintenance) : PageModel
{
    public IEnumerable<int> TrafficDays => NetworkTraffic.Days(retention);

    public NetworkDeviceEntity Device { get; private set; } = new();
    public NetworkDeviceLink Link { get; private set; } = null!;
    public DeviceState State { get; private set; } = null!;
    public NetworkDeviceData? Data { get; private set; }
    /// <summary>Verkehr seit der letzten Abfrage je Schnittstelle.</summary>
    public IReadOnlyDictionary<int, TrafficRate> Rates { get; private set; } = new Dictionary<int, TrafficRate>();
    /// <summary>Geräte an den Anschlüssen eines Switches.</summary>
    public IReadOnlyDictionary<int, PortUse>? Uses { get; private set; }
    public CustomFieldPanel Fields { get; private set; } = null!;
    public IReadOnlyList<DeviceLinkEntity> Links { get; private set; } = [];
    public bool CanEdit { get; private set; }
    public bool CanRemove { get; private set; }
    public bool CanSeeCustomer { get; private set; }
    public bool CanControl { get; private set; }
    public bool CanNotes { get; private set; }
    /// <summary>„Bearbeiten“: Angaben oder Adresse und Zugangsdaten.</summary>
    public bool CanData { get; private set; }
    public bool CanTags { get; private set; }
    public bool CanLinks { get; private set; }
    /// <summary>Darf der Benutzer genau das am Router tun?</summary>
    public Func<string, bool> MayRouter { get; private set; } = _ => false;
    /// <summary>Warum sich der Router nicht steuern lässt, obwohl der Benutzer es dürfte.</summary>
    public string? ControlHint { get; private set; }
    /// <summary>Warum eine Regel das Steuern sperrt.</summary>
    public string? RouterLock { get; private set; }
    public Shared.RemoteDialog? RemoteDialog { get; private set; }
    /// <summary>Geräte, an die eine neue Portfreigabe gehen kann.</summary>
    public IReadOnlyList<ForwardTarget> Targets { get; private set; } = [];

    private async Task<IActionResult?> AuthorizeAsync(Guid id, string permission, bool track, CancellationToken ct)
    {
        var query = track ? db.NetworkDevices : db.NetworkDevices.AsNoTracking();
        var device = await NetworkDeviceLink.WithDetails(query).FirstOrDefaultAsync(d => d.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (device is null || !access.Has(Permissions.DevicesViewNetdevices, device.CustomerId)) return NotFound();
        if (!access.Has(permission, device.CustomerId)) return Forbid();
        Device = device;
        return RemoteFunctions.For(permission) == RemoteFunctions.Router && await gate.DenyAsync(device, ct, RemoteFunctions.Router) is { } locked ? new JsonResult(new { state = Tr064Answer.Failed, message = locked }) : null;
    }

    public bool CanAssignments { get; private set; }
    public bool CanMaintenance { get; private set; }
    public bool CanSeeMaintenance { get; private set; }
    public IReadOnlyList<Maintenance.Entry> Maintenances { get; private set; } = [];
    public Bastion.Server.Assignments.ScheduleZone Zone => zones.ForScope(Device.SiteId, Device.Site?.Name, Device.CustomerId, Device.Customer?.Name);
    public Shared.DependsOnBox DependsOn { get; private set; } = null!;
    public bool CanWalk { get; private set; }
    public bool CanMibs { get; private set; }
    /// <summary>Alle SNMP-Werte vom letzten Lesen gibt es, auch wenn SNMP inzwischen aus ist.</summary>
    public bool HasWalk { get; private set; }
    /// <summary>Anderer SSH-Schlüssel, den das Gerät gerade zeigt und den noch niemand angenommen hat.</summary>
    public string? NewSshKey { get; private set; }
    /// <summary>Dasselbe für das Zertifikat der REST-Schnittstelle.</summary>
    public string? NewCertificate { get; private set; }
    /// <summary>Tags vom Standort, vom Kunden und von Zuweisungen (ab 0.70.2).</summary>
    public IReadOnlyList<InheritedTag> InheritedTags { get; private set; } = [];

    /// <summary>Bastion hat den Router über REST oder SSH gelesen, dann gibt es die eigene Seite dazu.</summary>
    public bool IsMikroTik { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewNetdevices, false, ct) is { } denied) return denied;
        var access = await userAccess.GetAsync(ct);
        ViewData[RightsView.Customer] = Device.CustomerId;
        CanEdit = access.Has(Permissions.Any.DevicesEdit, Device.CustomerId);
        CanNotes = access.Has(Permissions.DevicesEditNetdetails, Device.CustomerId);
        (CanData, CanTags, CanLinks) = (CanNotes || access.Has(Permissions.DevicesEditNetlogin, Device.CustomerId), access.Has(Permissions.DevicesEditTags, Device.CustomerId), access.Has(Permissions.DevicesEditLinks, Device.CustomerId));
        CanRemove = access.Has(Permissions.DevicesRemoveNetdevice, Device.CustomerId);
        CanSeeCustomer = access.Has(Permissions.CustomersView, Device.CustomerId);
        CanMaintenance = access.Has(Permissions.DevicesMaintenanceSwitch, Device.CustomerId);
        CanSeeMaintenance = access.Has(Permissions.DevicesViewMaintenance, Device.CustomerId);
        Maintenances = Maintenance.For(Device, Device.Site, Device.Customer, DateTimeOffset.UtcNow);
        DependsOn = await Shared.DependsOnBox.ForAsync(dependencies, db, id, Device.DependsOnId, $"/network-devices/{id}?handler=DependsOn", access.Has(Permissions.DevicesEditNetoffline, Device.CustomerId), ct);
        CanAssignments = access.HasGlobal(Permissions.AssignmentsView);
        CanWalk = Device.Snmp && access.Has(Permissions.DevicesInventorySnmp, Device.CustomerId);
        CanMibs = access.HasGlobal(Permissions.SettingsMibs);
        NewSshKey = Device.Ssh ? ssh.Offered(id) : null;
        NewCertificate = Device.Vmware ? Service<Bastion.Server.NetworkDevices.Vmware.VimClient>().Offered(id) : Device.Rest ? routers.Offered(id) : null;
        IsMikroTik = await db.MikroTiks.AnyAsync(m => m.DeviceId == id && m.DataJson != null, ct);
        HasWalk = await db.SnmpWalks.AnyAsync(w => w.DeviceId == id, ct);
        InheritedTags = [.. (await TagInheritance.LoadAsync(db, "device", [id], ct))[id]];
        Link = NetworkDeviceLink.For(Device, access, tracker, (await gate.NetworkLocksAsync([Device], ct))[id]);
        State = NetworkDeviceState.For(Device, Link);
        await LoadChecksAsync(access, ct);
        Data = NetworkDeviceData.Parse(Device.DataJson);
        MayRouter = action => access.Has(RouterControl.RightOf(action), Device.CustomerId);
        CanControl = Device.Tr064 && access.Has(Permissions.Any.RoutersControl, Device.CustomerId);
        var remote = await gate.SourceAsync(Device, ct);
        if (CanControl && remote.Lock(RemoteFunctions.NetworkDevice, RemoteFunctions.Router) is { } why) (CanControl, RouterLock) = (false, why);
        if (access.HasGlobal(Permissions.SettingsRemote)) RemoteDialog = Shared.RemoteDialog.ForNetworkDevice(Device, (await remoteRules.ResolveAsync(db, [Device], ct, inherited: true))[id]);
        if (CanControl && Data?.Tr064 is { Notice: null, Features: null })
            ControlHint = !AgentFeatures.Supports(Device.Monitor?.AgentVersion, AgentFeatures.NetControlMinVersion) ? $"Zum Steuern braucht das überwachende Gerät mindestens Agent {AgentFeatures.NetControlMinVersion}."
                : Data.Tr064.UptimeSeconds is null ? "Zum Steuern braucht Bastion Benutzer und Kennwort des Routers." : null;
        var last = await db.NetworkDeviceSamples.AsNoTracking().Where(s => s.DeviceId == id).OrderByDescending(s => s.AtUtc).FirstOrDefaultAsync(ct);
        if (CanControl && Data?.Tr064?.Features?.Actions.Contains(Tr064Actions.ForwardAdd) == true) Targets = await PortForwards.TargetsAsync(db, tracker, Device, Data.Tr064, null, ct);
        // Nur, wenn der Wert zur angezeigten Abfrage gehört, sonst steht dort ein alter.
        if (last is not null && last.AtUtc == Device.DataUtc) Rates = NetworkTraffic.Parse(last.RatesJson).DistinctBy(r => r.Index).ToDictionary(r => r.Index);
        Uses = await SwitchPorts.UsesAsync(db, known, Device, ct);
        Fields = await customFields.PanelAsync("device", id, "network", access.Has(Permissions.DevicesEditFields, Device.CustomerId), ct);
        Links = await db.DeviceLinks.AsNoTracking().Where(l => l.NetworkDeviceId == id).OrderBy(l => l.Title).ToListAsync(ct);
        // Das Nachladen der offenen Seite ist kein neuer Besuch.
        if (!Bastion.Server.Web.FreshRequests.IsFresh(Request) && userAccess.UserId is { } user) await RecentDevices.RecordVisitAsync(db, user, id, ct);
        return Page();
    }

    /// <summary>Verkehr einer Schnittstelle als [Zeit in ms, eingehend, ausgehend] in Bit pro Sekunde.</summary>
    public async Task<IActionResult> OnGetTrafficAsync(Guid id, int index, int hours, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewNettraffic, false, ct) is { } denied) return denied;
        return new JsonResult(await NetworkTraffic.ChartAsync(retention, index, hours, Device.RefreshMinutes, async from => [.. (await db.NetworkDeviceSamples.AsNoTracking().Where(s => s.DeviceId == id && s.AtUtc >= from).OrderBy(s => s.AtUtc).Select(s => new { s.AtUtc, s.RatesJson }).ToListAsync(ct)).Select(s => (s.AtUtc, s.RatesJson))]));
    }

    // ---- Alle SNMP-Werte (ab 0.70.4) ----
    /// <summary>Läuft gerade ein Lesen, und was ist vom letzten da?</summary>
    public async Task<IActionResult> OnGetSnmpAsync(Guid id, bool stored, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewSnmp, false, ct) is { } denied) return denied;
        var run = walks.For(id);
        if (run.Running && !stored) return new JsonResult(new { run });
        var saved = await db.SnmpWalks.AsNoTracking().Where(w => w.DeviceId == id).Select(w => new { w.AtUtc, w.By, w.Limited, w.Standard, w.Error }).FirstOrDefaultAsync(ct);
        var reading = saved is null ? null : await walks.ReadingAsync(db, id, mibs.Index, ct);
        return new JsonResult(new { run, saved = saved is null ? null : new { at = saved.AtUtc.ToLocalTime().ToString("dd.MM.yyyy, HH:mm"), today = saved.AtUtc.ToLocalTime().Date == DateTimeOffset.Now.Date, saved.By, saved.Limited, saved.Standard, saved.Error, reading!.Count, reading.Named } });
    }

    /// <summary>Ein Zweig des Baums oder die Treffer einer Suche.</summary>
    public async Task<IActionResult> OnGetSnmpTreeAsync(Guid id, string? oid, string? q, int skip, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewSnmp, false, ct) is { } denied) return denied;
        if (await walks.ReadingAsync(db, id, mibs.Index, ct) is not { } reading) return new JsonResult(new SnmpBranches([], 0));
        skip = Math.Max(0, skip);
        if (!string.IsNullOrWhiteSpace(q)) return new JsonResult(reading.Search(q.Length > 200 ? q[..200] : q, skip));
        return oid is null || oid.Length <= SnmpTypes.MaxOid && SnmpWalks.OidPattern().IsMatch(oid) ? new JsonResult(reading.Children(oid, skip)) : BadRequest();
    }

    /// <summary>Alle Werte für die Liste: Name, Nummer, Wert, Art, Modul.</summary>
    public async Task<IActionResult> OnGetSnmpListAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewSnmp, false, ct) is { } denied) return denied;
        var reading = await walks.ReadingAsync(db, id, mibs.Index, ct);
        return new JsonResult(reading?.List().Select(b => new[] { b.Name, b.Oid, b.Text, b.Type ?? "", b.Module ?? "" }) ?? []);
    }

    private static readonly System.Text.Json.JsonSerializerOptions RawJson = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Alles, was über SNMP gekommen ist, als JSON (ab 0.71.0): die regelmäßig gelesenen Angaben und die Werte aus „Alle Werte lesen“.</summary>
    public async Task<IActionResult> OnGetSnmpRawAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewSnmp, false, ct) is { } denied) return denied;
        var data = NetworkDeviceData.Parse(Device.DataJson);
        var reading = await walks.ReadingAsync(db, id, mibs.Index, ct);
        return Content(System.Text.Json.JsonSerializer.Serialize(new { system = data?.System, interfaces = data?.Interfaces, count = reading?.Count, values = reading?.Raw() }, RawJson), "text/plain; charset=utf-8");
    }

    /// <summary>Hochgeladene MIBs, die mindestens einen Wert dieses Geräts benennen.</summary>
    public async Task<IActionResult> OnGetMibsAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewSnmp, false, ct) is { } denied) return denied;
        var reading = await walks.ReadingAsync(db, id, mibs.Index, ct);
        var used = reading?.PerModule;
        var all = await db.Mibs.AsNoTracking().OrderBy(m => m.FileName).Select(m => new { m.Module, m.FileName, m.UploadedUtc, m.UploadedBy }).ToListAsync(ct);
        var here = all.Where(m => used?.ContainsKey(m.Module) == true).Select(m => new
        {
            m.Module, file = m.FileName, known = used![m.Module], symbols = mibs.Index.Modules.GetValueOrDefault(m.Module)?.Symbols ?? 0, at = m.UploadedUtc.ToUnixTimeMilliseconds(), date = m.UploadedUtc.ToLocalTime().ToString("dd.MM.yyyy, HH:mm"), by = m.UploadedBy,
        }).ToList();
        return new JsonResult(new { items = here, others = all.Count - here.Count, missing = reading?.Missing ?? [] });
    }

    public async Task<IActionResult> OnPostSnmpStartAsync(Guid id, int max, bool vendor, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesInventorySnmp, false, ct) is { } denied) return denied;
        var error = await walks.StartAsync(Device, max, vendor, userAccess.UserId, User.Identity?.Name ?? "", HttpContext.Connection.RemoteIpAddress?.ToString() ?? "", ct);
        if (error is not null) await audit.WriteAsync("netdevice.snmpwalk", Device, Device.Host, CancellationToken.None, error);
        return new JsonResult(new { ok = error is null, message = error });
    }

    public async Task<IActionResult> OnPostSnmpStopAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesInventorySnmp, false, ct) is { } denied) return denied;
        await walks.StopAsync(id, User.Identity?.Name ?? "", ct);
        return new JsonResult(new { ok = true });
    }

    public async Task<IActionResult> OnPostRefreshAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewNetrefresh, false, ct) is { } denied) return denied;
        var error = await monitor.RefreshAsync(Device, ct);
        await audit.WriteAsync("netdevice.refresh", Device, Device.Host, CancellationToken.None, error);
        return new JsonResult(new { ok = error is null, message = error ?? "Aktualisiert." });
    }

    /// <summary>„Neuen Schlüssel annehmen“, etwa nach einem Werksreset. Danach wird gleich gelesen.</summary>
    public async Task<IActionResult> OnPostSshKeyAsync(Guid id, string? key, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditNettrust, false, ct) is { } denied) return denied;
        if (key is null || !await ssh.AcceptAsync(Device, key, ct)) TempData["ActionError"] = "Das Gerät zeigt inzwischen einen anderen Schlüssel. Bitte sieh noch einmal nach.";
        else
        {
            await audit.WriteAsync("netdevice.sshkey", Device, key, CancellationToken.None);
            await Task.WhenAny(monitor.RefreshAsync(Device, CancellationToken.None), Task.Delay(TimeSpan.FromSeconds(8), ct));
            TempData["Message"] = "Neuer SSH-Schlüssel angenommen.";
        }
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostCertificateAsync(Guid id, string? certificate, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditNettrust, false, ct) is { } denied) return denied;
        if (certificate is null || !await (Device.Vmware ? Service<Bastion.Server.NetworkDevices.Vmware.VimClient>().AcceptAsync(Device, certificate, ct) : routers.AcceptAsync(Device, certificate, ct))) TempData["ActionError"] = "Das Gerät zeigt inzwischen ein anderes Zertifikat. Bitte sieh noch einmal nach.";
        else
        {
            await audit.WriteAsync("netdevice.sshkey", Device, certificate, CancellationToken.None);
            await Task.WhenAny(monitor.RefreshAsync(Device, CancellationToken.None), Task.Delay(TimeSpan.FromSeconds(8), ct));
            TempData["Message"] = "Neues Zertifikat angenommen.";
        }
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostLinkAsync(Guid id, Guid? linkId, string? title, string? url, string? description, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditLinks, false, ct) is { } denied) return denied;
        var saved = await WebLinks.SaveAsync(db, db.DeviceLinks.Where(l => l.NetworkDeviceId == id), () => new DeviceLinkEntity { NetworkDeviceId = id }, linkId, title, url, description, ct);
        if (saved.Error is not null) TempData["ActionError"] = saved.Error;
        else if (saved.Link is not { } link) return NotFound();
        else
        {
            await audit.WriteAsync("netdevice.link", Device, $"{link.Title} {(linkId is null ? "angelegt" : "geändert")}", ct);
            TempData["Message"] = $"Verknüpfung „{link.Title}“ gespeichert.";
        }
        return RedirectToPage(null, null, new { id }, "links");
    }

    public async Task<IActionResult> OnPostDeleteLinkAsync(Guid id, Guid linkId, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditLinks, false, ct) is { } denied) return denied;
        if (await WebLinks.DeleteAsync(db, db.DeviceLinks.Where(l => l.NetworkDeviceId == id), linkId, ct) is not { } link) return NotFound();
        await audit.WriteAsync("netdevice.link", Device, $"{link.Title} gelöscht", ct);
        TempData["Message"] = $"Verknüpfung „{link.Title}“ gelöscht.";
        return RedirectToPage(null, null, new { id }, "links");
    }

    /// <summary>Router steuern (ab 0.66.0).</summary>
    public async Task<IActionResult> OnPostControlAsync(Guid id, [FromForm] RouterInput input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, RouterControl.RightOf(input.Action), false, ct) is { } denied) return denied;
        return await AnswerAsync(await router.RunAsync(Device, input, userAccess.UserId, User.Identity?.Name ?? "", ct));
    }

    /// <summary>Die Seite fragt nach, solange jemand am Router bestätigen muss.</summary>
    public async Task<IActionResult> OnPostConfirmAsync(Guid id, Guid pending, bool cancel, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.Any.RoutersControl, false, ct) is { } denied) return denied;
        return await AnswerAsync(await router.ConfirmAsync(Device, pending, cancel, userAccess.UserId, User.Identity?.Name ?? "", ct));
    }

    private async Task<IActionResult> AnswerAsync(RouterResult result)
    {
        if (result is { Finished: true, What: not null })
            await audit.WriteAsync("netdevice.control", Device, result.What, CancellationToken.None, result.State == Tr064Answer.Done ? null : result.Message);
        Response.Headers.CacheControl = "no-store";
        if (result.File is { } file) return File(file, "application/octet-stream", $"{FileName(Device.Name)}_{DateTimeOffset.Now:yyyy-MM-dd_HHmm}.export");
        return new JsonResult(new { state = result.State, message = result.Message, pending = result.Pending, methods = result.Methods });
    }

    private static string FileName(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '_'));

    public Task<IActionResult> OnPostAddTagAsync(Guid id, string? tag, CancellationToken ct) => TagsAsync(id, tags => IndexModel.MergeTags(tags, Devices.DetailsModel.ParseTags(tag).ToList(), []), ct);

    public Task<IActionResult> OnPostRemoveTagAsync(Guid id, string? tag, CancellationToken ct) => TagsAsync(id, tags => IndexModel.MergeTags(tags, [], [tag ?? ""]), ct);

    private async Task<IActionResult> TagsAsync(Guid id, Func<List<string>, List<string>> change, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditTags, true, ct) is { } denied) return denied;
        var before = Device.Tags;
        Device.Tags = change(before);
        await db.SaveChangesAsync(ct);
        var changes = IndexModel.TagChange(Device.Tags.Except(before).ToList(), before.Except(Device.Tags).ToList());
        if (changes.Length > 0) await audit.WriteAsync("device.tags", Device, changes, ct);
        return RedirectToPage(new { id });
    }

    /// <summary>Schalter „Überwachen, ob das Netzwerkgerät offline geht“ (ab 0.76.1). Der automatische Ping-Check misst weiter, meldet aber nichts mehr.</summary>
    public async Task<IActionResult> OnPostOfflineMonitoringAsync(Guid id, bool on, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditNetoffline, true, ct) is { } denied) return denied;
        Device.OfflineMonitoring = on;
        foreach (var check in await db.Checks.Where(c => c.NetworkDeviceId == id && c.Auto).ToListAsync(ct)) (check.Silent, check.UpdatedUtc, check.UpdatedBy) = (!on, DateTimeOffset.UtcNow, CurrentUser);
        await db.SaveChangesAsync(ct);
        await PublishAsync(ct);
        await audit.WriteAsync("device.monitoring", Device, on ? "eingeschaltet" : "ausgeschaltet", ct);
        return RedirectToPage(new { id });
    }

    /// <summary>Wartungsmodus wie bei Geräten mit Agent (ab 0.83.0).</summary>
    public async Task<IActionResult> OnPostMaintenanceAsync(Guid id, int hours, DateTime? until, string? note, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesMaintenanceSwitch, true, ct) is { } denied) return denied;
        var error = await maintenance.QuickAsync(db, audit, new(MaintenanceWindows.Level.Network, id), Device, hours, until, note, User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "", Zone.Zone, ct);
        if (error is not null) { TempData["ActionError"] = error; return RedirectToPage(new { id }); }
        TempData["Message"] = hours == 0 ? "Wartungsmodus beendet." : "Wartungsmodus eingeschaltet.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDependsOnAsync(Guid id, Guid? parent, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditNetoffline, true, ct) is { } denied) return denied;
        if (await dependencies.SetAsync(db, id, parent, p => Device.DependsOnId = p, ct) is not { } text) return BadRequest();
        await audit.WriteAsync("device.depends", Device, text, ct);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostNotesAsync(Guid id, string? notes, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesEditNetdetails, true, ct) is { } denied) return denied;
        var text = (notes ?? "").Trim();
        if (text.Length > 8000) text = text[..8000];
        var changed = text != Device.Notes;
        Device.Notes = text;
        await db.SaveChangesAsync(ct);
        if (changed) await audit.WriteAsync("device.notes", Device, text.Length == 0 ? "geleert" : "", ct);
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid id, string? confirm, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesRemoveNetdevice, false, ct) is { } denied) return denied;
        if (!Devices.DetailsModel.Confirms(confirm)) return RedirectToPage(new { id });
        await service.RemoveAsync([Device], ct);
        TempData["Message"] = $"„{Device.Name}“ wurde entfernt.";
        return RedirectToPage("/Index");
    }
}
