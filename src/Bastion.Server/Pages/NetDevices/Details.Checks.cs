using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.NetDevices;

/// <summary>„Aktive Checks“ eines Netzwerkgeräts (ab 0.76.0). Gemessen wird vom überwachenden Gerät aus, Ergebnis, Alarm und Protokoll gehören hierher.</summary>
public sealed partial class DetailsModel
{
    public bool CanChecks { get; private set; }
    public bool CanEditChecks { get; private set; }
    public string ChecksJson { get; private set; } = "{}";
    /// <summary>Seitdem ist das überwachende Gerät weg, null = es ist verbunden.</summary>
    public DateTimeOffset? MonitorSince { get; private set; }
    /// <summary>Takt des automatischen Ping-Checks, wenn er statt der Prüfung jede Minute misst.</summary>
    public string? PingEvery { get; private set; }

    private T Service<T>() where T : notnull => HttpContext.RequestServices.GetRequiredService<T>();
    private CheckService Checks => Service<CheckService>();
    private Bastion.Server.Checks.Server.ServerCheckService Server => Service<Bastion.Server.Checks.Server.ServerCheckService>();
    private static JsonResult Answer(bool ok, string message, object? data = null) => new(new { ok, message, extra = data });
    private string CurrentUser => User.Identity?.Name ?? "";

    private string ZoneName => Bastion.Server.Assignments.ScheduleZone.Name(Service<Bastion.Server.Assignments.ScheduleZones>().Of(Device.MonitorId ?? default));

    private async Task LoadChecksAsync(EffectiveAccess access, CancellationToken ct)
    {
        MonitorSince = Link.Monitor is not null && !Link.MonitorOnline ? Device.Monitor!.LastSeenUtc : null;
        (CanChecks, CanEditChecks) = (access.Has(Permissions.ChecksView, Device.CustomerId), access.Has(Permissions.Any.ChecksEdit, Device.CustomerId));
        if (Device.Ping && CheckService.Supports(Device.Monitor?.AgentVersion) && await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.NetworkDeviceId == Device.Id && c.Auto && c.Enabled, ct) is { } ping) PingEvery = CheckService.Every(ping);
        if (CanChecks)
            ChecksJson = Texts.Json(new { plans = Checks.Sensors.Plans, zone = ZoneName, sensors = CheckViews.Sensors(Checks, Device.Monitor?.OsPlatform), canEdit = CanEditChecks, canPackages = access.HasGlobal(Permissions.ChecksViewPackages), canEditPackages = access.HasGlobal(Permissions.ChecksEditPackages), supported = Link.Monitor is null || CheckService.Supports(Device.Monitor?.AgentVersion), minAgent = AgentFeatures.ChecksMinVersion,
                monitor = Link.Monitor is null ? null : new { name = Link.MonitorName }, device = new { id = Device.Id, name = Device.Name, customer = Device.Customer?.Name, address = Device.Host } });
    }

    private async Task<CheckService.NetworkChecks> CurrentAsync(CancellationToken ct) => (await Checks.ForNetworkAsync(db, db.NetworkDevices.Where(d => d.Id == Device.Id), ct))[Device.Id];

    public async Task<IActionResult> OnGetChecksAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksView, false, ct) is { } denied) return denied;
        var all = await CurrentAsync(ct);
        var access = await userAccess.GetAsync(ct);
        var (packages, assignments) = (access.HasGlobal(Permissions.ChecksViewPackages), access.HasGlobal(Permissions.AssignmentsView));
        var states = await CheckService.StatesAsync(db, id, ct);
        var alarms = await Checks.AlarmsAsync(db, id, ct);
        var (online, now) = (all.Monitor is { } m && tracker.IsConnected(m), DateTimeOffset.UtcNow);
        var away = all.Monitor is null || online ? null : CheckViews.Away(all.MonitorName!, all.MonitorSeen, TimeZoneInfo.Local);
        return new JsonResult(new { ok = true, online, zone = ZoneName, dot = online ? CheckService.DotOf(all.Checks, states, alarms, now) : null, checks = all.Checks.Where(c => !c.Removed).Select(c => CheckViews.Row(Checks, c, states.GetValueOrDefault(c.Check.Id), alarms, online, now, away, by: all.Monitor, package: PackagedChecks.PackageOf(c, packages, assignments), detached: PackagedChecks.DetachedOf(c, all.Checks))), trash = await CheckTrash.CountAsync(db, id, all.Checks, ct) });
    }

    private PackagedChecks Packaged => Service<PackagedChecks>();
    private async Task<PackagedChecks.Place> PlaceAsync(CancellationToken ct) => new(Device.Id, true, Device, CurrentUser, (await CurrentAsync(ct)).Checks, () => PublishAsync(ct));
    private static JsonResult Said(PackagedChecks.Answer a) => Answer(a.Ok, a.Message, a.Extra);
    private async Task<IActionResult> PackagedAsync(Guid id, string right, Func<PackagedChecks.Place, Task<PackagedChecks.Answer>> act, CancellationToken ct, bool track = false)
        => await AuthorizeAsync(id, right, track, ct) is { } denied ? denied : Said(await act(await PlaceAsync(ct)));

    private static HashSet<Guid> Picked(string? ids) => [.. Assignments.IndexModel.ParseIds(ids)];
    private static string Names(IEnumerable<DeviceCheck> checks) => Short(checks.Select(c => c.Check.Name));
    private static string Short(IEnumerable<string> names) => string.Join(", ", names) is var text && text.Length > 300 ? text[..299] + "…" : text;
    private Task PublishAsync(CancellationToken ct) => Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == Device.MonitorId), ct);

    public async Task<IActionResult> OnPostCheckSaveAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditChange, false, ct) is { } denied) return denied;
        if (input is { Detach: true, Id: { } packed }) return Said(await Packaged.DetachAsync(await PlaceAsync(ct), packed, input, ct));
        var now = DateTimeOffset.UtcNow;
        CheckEntity? check, before = null;
        if (input.Id is { } old)
        {
            if ((check = await db.Checks.FirstOrDefaultAsync(c => c.Id == old && c.NetworkDeviceId == id, ct)) is null) return Answer(false, "Diesen Check gibt es nicht mehr.");
            if (input.Sensor is not null && input.Sensor != check.Sensor) return BadRequest();
            before = await db.Checks.AsNoTracking().FirstAsync(c => c.Id == old, ct);
            // Der automatische prüft immer die Adresse des Netzwerkgeräts.
            if (check.Auto) input = input with { Settings = new(input.Settings ?? []) { ["address"] = Device.Host } };
        }
        else
        {
            if (await db.Checks.CountAsync(c => c.NetworkDeviceId == id, ct) >= CheckDto.MaxPerDevice) return Answer(false, $"Mehr als {CheckDto.MaxPerDevice} Checks gehen an einem Gerät nicht.");
            check = new() { Id = Guid.CreateVersion7(), NetworkDeviceId = id, CreatedUtc = now, CreatedBy = CurrentUser };
        }
        if (Checks.Fill(check, input) is { } problem) return Answer(false, problem);
        (check.UpdatedUtc, check.UpdatedBy) = (now, CurrentUser);
        if (before is null) db.Checks.Add(check);
        await db.SaveChangesAsync(ct);
        await PublishAsync(ct);
        if (before is null) await audit.WriteAsync("check.create", Device, $"{check.Name}: {Checks.Sensors.Find(check.Sensor)!.Name}, {CheckService.Every(check)}", ct);
        else
        {
            if (Checks.Compare(before, check) is { Count: > 0 } changes) await audit.WriteAsync("check.update", Device, $"{check.Name}: {CheckViews.Words(changes)}", ct);
            if (before.Enabled != check.Enabled) await audit.WriteAsync(check.Enabled ? "check.on" : "check.off", Device, check.Name, ct);
        }
        return Answer(true, before is null ? "Check angelegt." : "Gespeichert.", new { id = check.Id });
    }

    /// <summary>Lässt das überwachende Gerät messen.</summary>
    private async Task<(List<CheckResultDto>? Results, string? Error)> MeasureAsync(Dictionary<string, string> args, string action, string details, CancellationToken ct)
    {
        if (Link.Monitor is not { } agent) return (null, "Es ist kein Gerät ausgewählt, das dieses hier überwacht.");
        if (!Link.MonitorOnline) return (null, CheckViews.Away(Link.MonitorName!, Device.Monitor!.LastSeenUtc, TimeZoneInfo.Local) + ".");
        var answer = await Service<AgentActionService>().RunAsync(agent, AgentActions.Check, args, CurrentUser, ct);
        await audit.WriteAsync(action, Device, details, CancellationToken.None, answer.Failure());
        if (!answer.Ok) return (null, answer.Message);
        return CheckViews.Results(answer.Output) is { Count: > 0 } results ? (results, null) : (null, "Antwort des Geräts unlesbar.");
    }

    private async Task LinkAsync(CancellationToken ct) => Link = NetworkDevices.NetworkDeviceLink.For(Device, await userAccess.GetAsync(ct), tracker, (await gate.NetworkLocksAsync([Device], ct))[Device.Id]);

    public async Task<IActionResult> OnPostCheckTestAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditChange, false, ct) is { } denied) return denied;
        await LinkAsync(ct);
        var check = new CheckEntity { Id = Guid.NewGuid() };
        if (input.Id is { } known && await db.Checks.AnyAsync(c => c.Id == known && c.NetworkDeviceId == id && c.Auto, ct)) input = input with { Settings = new(input.Settings ?? []) { ["address"] = Device.Host } };
        if (Checks.Fill(check, input with { Name = string.IsNullOrWhiteSpace(input.Name) ? "Test" : input.Name }) is { } problem) return Answer(false, problem);
        if (Server.Has(check.Sensor))
        {
            var measured = await Server.TestAsync(id, true, check, ct);
            return Answer(true, "", new { status = CheckViews.Status((short)measured.Status), message = measured.Message, duration = measured.DurationMs });
        }
        if (Link.Monitor is { } agent && !CheckService.Supports(Device.Monitor?.AgentVersion)) return Answer(false, $"Dafür braucht „{Link.MonitorName}“ mindestens Agent {AgentFeatures.ChecksMinVersion}.");
        if (Checks.Sensors.Offer(check.Sensor, Link.Monitor ?? default) is not { } offer) return Answer(false, "Diesen Sensor gibt es nicht.");
        var sensor = Checks.Sensors.Find(check.Sensor)!;
        var (results, error) = await MeasureAsync(new() { ["op"] = "test", ["check"] = JsonSerializer.Serialize(Checks.Describe(new DeviceCheck(check, null, null, null, null) { Host = Device.Host, Certificate = await CheckService.CardAsync(db, input.Id, id, ct) })), ["sensor"] = JsonSerializer.Serialize(offer) }, "check.test", $"{sensor.Name}: {CheckViews.Subject(sensor, check)}", ct);
        return results is null ? Answer(false, error!) : Answer(true, "", new { status = CheckViews.Status((short)results[0].Status), message = CleanText.Of(results[0].Message), duration = results[0].DurationMs });
    }

    /// <param name="ids">Leer = alle, die eingeschaltet sind.</param>
    public async Task<IActionResult> OnPostCheckRunAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditRun, false, ct) is { } denied) return denied;
        await LinkAsync(ct);
        var (all, wanted) = ((await CurrentAsync(ct)).Checks, Picked(ids));
        var asked = all.Where(c => wanted.Count == 0 || wanted.Contains(c.Check.Id)).ToList();
        var chosen = asked.Where(c => c.Runs).ToList();
        if (chosen.Count == 0 && asked.Any(c => c is { Enabled: true, Setup: true })) return Answer(false, "Kunde oder Standort ist in Einrichtung, dort laufen keine Checks.");
        if (chosen.Count == 0) return Answer(false, asked.FirstOrDefault(c => c.Enabled && c.Problem is not null)?.Problem ?? (wanted.Count > 0 ? "Der Check ist ausgeschaltet." : "Auf diesem Gerät ist kein Check eingeschaltet."));
        // Was Bastion selbst auswertet, braucht das überwachende Gerät nicht.
        var results = await Server.RunAsync(id, true, [.. chosen.Select(c => c.Check).Where(c => Server.Has(c.Sensor))], true, ct);
        if (chosen.Where(c => !Server.Has(c.Check.Sensor)).ToList() is { Count: > 0 } there)
        {
            var (more, error) = await MeasureAsync(new() { ["op"] = "run", ["ids"] = string.Join(',', there.Select(c => c.Slot)) }, "check.run", wanted.Count == 0 ? $"Alle: {Names(chosen)}" : Names(chosen), ct);
            if (more is null && results.Count == 0) return Answer(false, error!);
            await Checks.StoreAsync(Link.Monitor ?? default, more ?? [], ct);
            results.AddRange(more ?? []);
        }
        else await audit.WriteAsync("check.run", Device, wanted.Count == 0 ? $"Alle: {Names(chosen)}" : Names(chosen), CancellationToken.None);
        var (text, status) = CheckViews.Summary([.. results.Select(r => r with { Message = CleanText.Of(r.Message) ?? "" })]);
        return Answer(true, results.Count == 1 ? $"{chosen[0].Check.Name}: {Texts.Say(text)}" : text, new { status });
    }

    public Task<IActionResult> OnPostCheckToggleAsync(Guid id, string? ids, bool on, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditSwitch, at => Packaged.ToggleAsync(at, Picked(ids), on, ct), ct);

    /// <summary>Geht der automatische Ping-Check, geht der Haken „Ping“ mit. Sonst käme er beim nächsten Speichern wieder.</summary>
    public Task<IActionResult> OnPostCheckDeleteAsync(Guid id, string? ids, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditDelete, at =>
    {
        // Gespeichert wird der Haken zusammen mit dem Rest.
        if (at.All.Any(c => c.Check.Auto && Picked(ids).Contains(c.Check.Id))) (Device.Ping, Device.PingMs) = (false, null);
        return Packaged.DeleteAsync(at, Picked(ids), ct);
    }, ct, track: true);

    public Task<IActionResult> OnPostCheckDetachAsync(Guid id, Guid check, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditChange, at => Packaged.DetachAsync(at, check, null, ct), ct);
    public Task<IActionResult> OnPostCheckAttachAsync(Guid id, Guid check, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditChange, at => Packaged.AttachAsync(at, check, ct), ct);
    /// <param name="certificate">Der neue Fingerabdruck, leer = das gemerkte vergessen.</param>
    public Task<IActionResult> OnPostCheckCertificateAsync(Guid id, Guid check, string? certificate, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditChange, at => Packaged.CertificateAsync(at, check, certificate, ct), ct);
    public async Task<IActionResult> OnGetCheckAttachAsync(Guid id, Guid check, CancellationToken ct)
        => await AuthorizeAsync(id, Permissions.ChecksEditChange, false, ct) is { } denied ? denied : new JsonResult(await Packaged.PreviewAsync(await PlaceAsync(ct), check, ct));

    private async Task<IActionResult?> NoPackagesAsync(Guid id, CancellationToken ct) => await AuthorizeAsync(id, Permissions.ChecksEditPackages, false, ct)
        ?? ((await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksEditPackages) ? null : Answer(false, $"Dafür brauchst du das Recht „{Permissions.LabelOf(Permissions.ChecksEditPackages)}“ für alle Kunden."));
    public async Task<IActionResult> OnGetCheckInPackageAsync(Guid id, Guid check, CancellationToken ct) => await NoPackagesAsync(id, ct) ?? new JsonResult(await Packaged.InPackageAsync(await PlaceAsync(ct), check, ct));
    public async Task<IActionResult> OnPostCheckInPackageAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct) => await NoPackagesAsync(id, ct) ?? Said(await Packaged.SaveInPackageAsync(await PlaceAsync(ct), input, ct));

    // ---------- Papierkorb ----------

    public async Task<IActionResult> OnGetCheckTrashAsync(Guid id, CancellationToken ct)
        => await AuthorizeAsync(id, Permissions.ChecksView, false, ct) is { } denied ? denied : CheckViews.Trash(await CheckTrash.ReadAsync(db, Checks, id, (await CurrentAsync(ct)).Checks, ct));

    /// <summary>Kommt der automatische Ping-Check zurück, ist auch der Haken „Ping“ wieder da.</summary>
    public Task<IActionResult> OnPostCheckRestoreAsync(Guid id, string? ids, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditDelete, at => Packaged.RestoreAsync(at, Picked(ids), async own =>
    {
        if (own.Any(c => c.Auto)) { Device.Ping = true; await db.SaveChangesAsync(ct); }
        // Die Adresse kann sich inzwischen geändert haben.
        await Checks.SyncPingAsync(db, db.NetworkDevices.Where(d => d.Id == id), CurrentUser, ct);
    }, ct), ct, track: true);

    public async Task<IActionResult> OnPostCheckPurgeAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditDelete, false, ct) is { } denied) return denied;
        var wanted = Picked(ids);
        var names = await CheckTrash.Of(db, id).Where(c => wanted.Contains(c.Id)).OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct);
        if (names.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        await CheckTrash.PurgeAsync(db, id, wanted, ct);
        await audit.WriteAsync("check.purge", Device, Short(names), ct);
        return Answer(true, names.Count == 1 ? $"„{names[0]}“ endgültig gelöscht." : $"{names.Count} Checks endgültig gelöscht.");
    }

    public async Task<IActionResult> OnGetCheckResultsAsync(Guid id, Guid check, int hours, DateTimeOffset? from, DateTimeOffset? to, long? at, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksView, false, ct) is { } denied) return denied;
        return await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == check && (c.NetworkDeviceId == id || c.PackageId != null), ct) is { } entity ? await CheckHistory.ReadAsync(db, Checks, entity, id, Device.MonitorId, hours, from, to, at, ct) : Answer(false, "Diesen Check gibt es nicht mehr.");
    }
}
