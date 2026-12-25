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
    private static JsonResult Answer(bool ok, string message, object? data = null) => new(new { ok, message, extra = data });
    private string CurrentUser => User.Identity?.Name ?? "";

    private string ZoneName => Bastion.Server.Assignments.ScheduleZone.Name(Service<Bastion.Server.Assignments.ScheduleZones>().Of(Device.MonitorId ?? default));

    private async Task LoadChecksAsync(EffectiveAccess access, CancellationToken ct)
    {
        MonitorSince = Link.Monitor is not null && !Link.MonitorOnline ? Device.Monitor!.LastSeenUtc : null;
        (CanChecks, CanEditChecks) = (access.Has(Permissions.ChecksView, Device.CustomerId), access.Has(Permissions.ChecksEdit, Device.CustomerId));
        if (Device.Ping && CheckService.Supports(Device.Monitor?.AgentVersion) && await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.NetworkDeviceId == Device.Id && c.Auto && c.Enabled, ct) is { } ping) PingEvery = CheckService.Every(ping);
        if (CanChecks)
            ChecksJson = Texts.Json(new { plans = Checks.Sensors.Plans, zone = ZoneName, sensors = CheckViews.Sensors(Checks, Device.Monitor?.OsPlatform), canEdit = CanEditChecks, canPackages = false, canEditPackages = false, supported = Link.Monitor is null || CheckService.Supports(Device.Monitor?.AgentVersion), minAgent = AgentFeatures.ChecksMinVersion,
                monitor = Link.Monitor is null ? null : new { name = Link.MonitorName }, device = new { id = Device.Id, name = Device.Name, customer = Device.Customer?.Name, address = Device.Host } });
    }

    private async Task<CheckService.NetworkChecks> CurrentAsync(CancellationToken ct) => (await Checks.ForNetworkAsync(db, db.NetworkDevices.Where(d => d.Id == Device.Id), ct))[Device.Id];

    public async Task<IActionResult> OnGetChecksAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksView, false, ct) is { } denied) return denied;
        var all = await CurrentAsync(ct);
        var states = await CheckService.StatesAsync(db, id, ct);
        var alarms = await Checks.AlarmsAsync(db, id, ct);
        var (online, now) = (all.Monitor is { } m && tracker.IsConnected(m), DateTimeOffset.UtcNow);
        var away = all.Monitor is null || online ? null : CheckViews.Away(all.MonitorName!, all.MonitorSeen, TimeZoneInfo.Local);
        return new JsonResult(new { ok = true, online, zone = ZoneName, dot = online ? CheckService.DotOf(all.Checks, states, alarms, now) : null, checks = all.Checks.Select(c => CheckViews.Row(Checks, c, states.GetValueOrDefault(c.Check.Id), alarms, online, now, away, by: all.Monitor)), trash = await CheckTrash.CountAsync(db, id, [], ct) });
    }

    private static HashSet<Guid> Picked(string? ids) => [.. Assignments.IndexModel.ParseIds(ids)];
    private static string Names(IEnumerable<DeviceCheck> checks) => Short(checks.Select(c => c.Check.Name));
    private static string Short(IEnumerable<string> names) => string.Join(", ", names) is var text && text.Length > 300 ? text[..299] + "…" : text;
    private Task PublishAsync(CancellationToken ct) => Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == Device.MonitorId), ct);

    public async Task<IActionResult> OnPostCheckSaveAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEdit, false, ct) is { } denied) return denied;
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
        if (await AuthorizeAsync(id, Permissions.ChecksEdit, false, ct) is { } denied) return denied;
        await LinkAsync(ct);
        var check = new CheckEntity { Id = Guid.NewGuid() };
        if (input.Id is { } known && await db.Checks.AnyAsync(c => c.Id == known && c.NetworkDeviceId == id && c.Auto, ct)) input = input with { Settings = new(input.Settings ?? []) { ["address"] = Device.Host } };
        if (Checks.Fill(check, input with { Name = string.IsNullOrWhiteSpace(input.Name) ? "Test" : input.Name }) is { } problem) return Answer(false, problem);
        if (Link.Monitor is { } agent && !CheckService.Supports(Device.Monitor?.AgentVersion)) return Answer(false, $"Dafür braucht „{Link.MonitorName}“ mindestens Agent {AgentFeatures.ChecksMinVersion}.");
        if (Checks.Sensors.Offer(check.Sensor, Link.Monitor ?? default) is not { } offer) return Answer(false, "Diesen Sensor gibt es nicht.");
        var sensor = Checks.Sensors.Find(check.Sensor)!;
        var (results, error) = await MeasureAsync(new() { ["op"] = "test", ["check"] = JsonSerializer.Serialize(Checks.Describe(check)), ["sensor"] = JsonSerializer.Serialize(offer) }, "check.test", $"{sensor.Name}: {CheckViews.Subject(sensor, check)}", ct);
        return results is null ? Answer(false, error!) : Answer(true, "", new { status = CheckViews.Status((short)results[0].Status), message = CleanText.Of(results[0].Message), duration = results[0].DurationMs });
    }

    /// <param name="ids">Leer = alle, die eingeschaltet sind.</param>
    public async Task<IActionResult> OnPostCheckRunAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEdit, false, ct) is { } denied) return denied;
        await LinkAsync(ct);
        var (all, wanted) = ((await CurrentAsync(ct)).Checks, Picked(ids));
        var asked = all.Where(c => wanted.Count == 0 || wanted.Contains(c.Check.Id)).ToList();
        var chosen = asked.Where(c => c.Runs).ToList();
        if (chosen.Count == 0 && asked.Any(c => c is { Enabled: true, Setup: true })) return Answer(false, "Kunde oder Standort ist in Einrichtung, dort laufen keine Checks.");
        if (chosen.Count == 0) return Answer(false, asked.FirstOrDefault(c => c.Enabled && c.Problem is not null)?.Problem ?? (wanted.Count > 0 ? "Der Check ist ausgeschaltet." : "Auf diesem Gerät ist kein Check eingeschaltet."));
        var (results, error) = await MeasureAsync(new() { ["op"] = "run", ["ids"] = string.Join(',', chosen.Select(c => c.Check.Id)) }, "check.run", wanted.Count == 0 ? $"Alle: {Names(chosen)}" : Names(chosen), ct);
        if (results is null) return Answer(false, error!);
        await Checks.StoreAsync(Link.Monitor!.Value, results, ct);
        var (text, status) = CheckViews.Summary([.. results.Select(r => r with { Message = CleanText.Of(r.Message) ?? "" })]);
        return Answer(true, results.Count == 1 ? $"{chosen[0].Check.Name}: {Texts.Say(text)}" : text, new { status });
    }

    public async Task<IActionResult> OnPostCheckToggleAsync(Guid id, string? ids, bool on, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEdit, false, ct) is { } denied) return denied;
        var wanted = Picked(ids);
        var chosen = await db.Checks.Where(c => c.NetworkDeviceId == id && wanted.Contains(c.Id) && c.Enabled != on).ToListAsync(ct);
        foreach (var c in chosen) (c.Enabled, c.UpdatedUtc, c.UpdatedBy) = (on, DateTimeOffset.UtcNow, CurrentUser);
        await db.SaveChangesAsync(ct);
        if (chosen.Count > 0)
        {
            await PublishAsync(ct);
            await audit.WriteAsync(on ? "check.on" : "check.off", Device, string.Join(", ", chosen.Select(c => c.Name)), ct);
        }
        return Answer(true, on ? "Eingeschaltet." : "Ausgeschaltet.");
    }

    /// <summary>Geht der automatische Ping-Check, geht der Haken „Ping“ mit. Sonst käme er beim nächsten Speichern wieder.</summary>
    public async Task<IActionResult> OnPostCheckDeleteAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEdit, true, ct) is { } denied) return denied;
        var wanted = Picked(ids);
        var chosen = await db.Checks.AsNoTracking().Where(c => c.NetworkDeviceId == id && wanted.Contains(c.Id)).ToListAsync(ct);
        if (chosen.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        // Gespeichert wird der Haken zusammen mit dem Rest.
        if (chosen.Any(c => c.Auto)) (Device.Ping, Device.PingMs) = (false, null);
        await CheckTrash.PutAsync(db, Checks, id, [.. chosen.Select(c => c.Id)], [], CurrentUser, DateTimeOffset.UtcNow, ct);
        await PublishAsync(ct);
        await audit.WriteAsync("check.delete", Device, Short(chosen.Select(c => c.Name)), ct);
        return Answer(true, chosen.Count == 1 ? $"„{chosen[0].Name}“ liegt jetzt im Papierkorb." : $"{chosen.Count} Checks liegen jetzt im Papierkorb.");
    }

    // ---------- Papierkorb ----------

    public async Task<IActionResult> OnGetCheckTrashAsync(Guid id, CancellationToken ct)
        => await AuthorizeAsync(id, Permissions.ChecksView, false, ct) is { } denied ? denied : CheckViews.Trash(await CheckTrash.ReadAsync(db, Checks, id, [], ct));

    /// <summary>Kommt der automatische Ping-Check zurück, ist auch der Haken „Ping“ wieder da.</summary>
    public async Task<IActionResult> OnPostCheckRestoreAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEdit, true, ct) is { } denied) return denied;
        var wanted = Picked(ids);
        var chosen = await CheckTrash.Of(db, id).Where(c => wanted.Contains(c.Id)).ToListAsync(ct);
        if (chosen.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        if (chosen.Any(c => c.Auto)) Device.Ping = true;
        if (await CheckTrash.RestoreAsync(db, id, chosen, ct) is { } problem) return Answer(false, problem);
        // Die Adresse kann sich inzwischen geändert haben.
        await Checks.SyncPingAsync(db, db.NetworkDevices.Where(d => d.Id == id), CurrentUser, ct);
        await PublishAsync(ct);
        await audit.WriteAsync("check.restore", Device, Short(chosen.Select(c => c.Name)), ct);
        return Answer(true, chosen.Count == 1 ? $"„{chosen[0].Name}“ ist wiederhergestellt." : $"{chosen.Count} Checks sind wiederhergestellt.");
    }

    public async Task<IActionResult> OnPostCheckPurgeAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEdit, false, ct) is { } denied) return denied;
        var wanted = Picked(ids);
        var names = await CheckTrash.Of(db, id).Where(c => wanted.Contains(c.Id)).OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct);
        if (names.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        await CheckTrash.PurgeAsync(db, id, wanted, ct);
        await audit.WriteAsync("check.purge", Device, Short(names), ct);
        return Answer(true, names.Count == 1 ? $"„{names[0]}“ endgültig gelöscht." : $"{names.Count} Checks endgültig gelöscht.");
    }

    public async Task<IActionResult> OnGetCheckResultsAsync(Guid id, Guid check, int hours, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksView, false, ct) is { } denied) return denied;
        return await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == check && c.NetworkDeviceId == id, ct) is { } entity ? await CheckHistory.ReadAsync(db, Checks, entity, id, Device.MonitorId, hours, from, to, ct) : Answer(false, "Diesen Check gibt es nicht mehr.");
    }
}
