using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Reiter „Checks“ (ab 0.76.0).</summary>
public sealed partial class DetailsModel
{
    public bool CanChecks { get; private set; }
    public bool CanEditChecks { get; private set; }
    /// <summary>Punkt am Reiter: bad, warn oder null.</summary>
    public string? ChecksDot { get; private set; }
    /// <summary>Alles, was sich auf der Seite nicht ändert.</summary>
    public string ChecksJson { get; private set; } = "{}";

    private CheckService Checks => HttpContext.RequestServices.GetRequiredService<CheckService>();
    private static JsonResult Answer(bool ok, string message, object? data = null) => new(new { ok, message, extra = data });

    private async Task LoadChecksAsync(AgentEntity agent, EffectiveAccess access, CancellationToken ct)
    {
        (CanChecks, CanEditChecks) = (access.Has(Permissions.ChecksView, agent.Site?.CustomerId), access.Has(Permissions.ChecksEdit, agent.Site?.CustomerId));
        if (!CanChecks) return;
        ChecksDot = CheckService.DotOf(await Checks.ForAsync(db, agent.Id, ct), await CheckService.StatesAsync(db, agent.Id, ct), await Checks.AlarmsAsync(db, agent.Id, ct), DateTimeOffset.UtcNow);
        if (Tab == "checks")
            ChecksJson = Texts.Json(new { plans = Checks.Sensors.Plans, zone = zones.For(agent).Label, sensors = CheckViews.Sensors(Checks, agent.OsPlatform), canEdit = CanEditChecks, canPackages = access.HasGlobal(Permissions.ChecksView), canEditPackages = access.HasGlobal(Permissions.ChecksEdit), supported = CheckService.Supports(agent.AgentVersion), minAgent = AgentFeatures.ChecksMinVersion, device = new { id = agent.Id, name = agent.Hostname, customer = agent.Site?.Customer?.Name } });
    }

    public async Task<IActionResult> OnGetChecksAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksView, track: false, ct);
        if (agent is null) return denied!;
        var all = await Checks.ForAsync(db, id, ct);
        var states = await CheckService.StatesAsync(db, id, ct);
        var alarms = await Checks.AlarmsAsync(db, id, ct);
        var packages = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksView);
        var assignments = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsView);
        var now = DateTimeOffset.UtcNow;
        return new JsonResult(new
        {
            ok = true, online = tracker.IsConnected(id), zone = zones.For(agent).Label, dot = CheckService.DotOf(all, states, alarms, now),
            checks = all.Where(c => !c.Removed).Select(c => CheckViews.Row(Checks, c, states.GetValueOrDefault(c.Check.Id), alarms, tracker.IsConnected(id), now, by: id,
                package: c.Package is null ? null : new { id = c.Package.Id, name = c.Package.Name, everywhere = c.Package.Everywhere, href = packages ? $"/check-packages/{c.Package.Id}#check-{c.Check.Id}" : null, assignment = c.Assignment is null ? null : new { name = c.Assignment.Name, href = assignments ? c.Assignment.Href : null } },
                detached: c.Check.DetachedFrom is null ? null : new { name = c.Check.DetachedFrom, problem = AttachProblem(c.Check, all) })),
            trash = await CheckTrash.CountAsync(db, id, all, ct),
        });
    }

    /// <summary>Warum sich ein abgekoppelter Check nicht wieder verknüpfen lässt, null = geht.</summary>
    private static string? AttachProblem(CheckEntity check, IReadOnlyList<DeviceCheck> all)
        => all.Any(c => c.Removed && c.Check.Id == check.DetachedCheckId) ? null : "Das Paket gilt für dieses Gerät nicht mehr oder enthält diesen Check nicht mehr.";

    private async Task<(AgentEntity? Agent, IReadOnlyList<DeviceCheck> Checks, IActionResult? Denied)> ChecksForAsync(Guid id, string permission, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        return agent is null ? (null, [], denied) : (agent, await Checks.ForAsync(db, id, ct), null);
    }

    private static HashSet<Guid> Picked(string? ids) => [.. Assignments.IndexModel.ParseIds(ids)];
    private static string Names(IEnumerable<DeviceCheck> checks) => Short(string.Join(", ", checks.Select(c => c.Check.Name)));

    // ---------- Anlegen und ändern ----------

    public async Task<IActionResult> OnPostCheckSaveAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksEdit, track: false, ct);
        if (agent is null) return denied!;
        if (input is { Detach: true, Id: { } packed }) return await DetachAsync(agent, await Checks.ForAsync(db, id, ct), packed, input, ct);
        var now = DateTimeOffset.UtcNow;
        CheckEntity? check, before = null;
        if (input.Id is { } old)
        {
            if ((check = await db.Checks.FirstOrDefaultAsync(c => c.Id == old && c.AgentId == id, ct)) is null) return Answer(false, "Diesen Check gibt es nicht mehr.");
            if (input.Sensor is not null && input.Sensor != check.Sensor) return BadRequest();
            before = await db.Checks.AsNoTracking().FirstAsync(c => c.Id == old, ct);
        }
        else
        {
            if (await db.Checks.CountAsync(c => c.AgentId == id, ct) >= CheckDto.MaxPerDevice) return Answer(false, $"Mehr als {CheckDto.MaxPerDevice} Checks gehen an einem Gerät nicht.");
            if (Checks.Sensors.Find(input.Sensor) is { } sensor && !sensor.Runs(agent.OsPlatform)) return Answer(false, $"Der Sensor „{sensor.Name}“ läuft auf diesem Betriebssystem nicht.");
            check = new() { Id = Guid.CreateVersion7(), AgentId = id, CreatedUtc = now, CreatedBy = CurrentUser };
        }
        if (Checks.Fill(check, input) is { } problem) return Answer(false, problem);
        (check.UpdatedUtc, check.UpdatedBy) = (now, CurrentUser);
        if (before is null) db.Checks.Add(check);
        await db.SaveChangesAsync(ct);
        await Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == id), ct);
        if (before is null) await audit.WriteAsync("check.create", agent, $"{check.Name}: {Checks.Sensors.Find(check.Sensor)!.Name}, {CheckService.Every(check)}", ct);
        else
        {
            if (Checks.Compare(before, check) is { Count: > 0 } changes) await audit.WriteAsync("check.update", agent, $"{check.Name}: {CheckViews.Words(changes)}", ct);
            if (before.Enabled != check.Enabled) await audit.WriteAsync(check.Enabled ? "check.on" : "check.off", agent, check.Name, ct);
        }
        return Answer(true, before is null ? "Check angelegt." : "Gespeichert.", new { id = check.Id });
    }

    /// <summary>Misst einmal mit den Angaben im Dialog, ohne etwas zu speichern.</summary>
    public async Task<IActionResult> OnPostCheckTestAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksEdit, track: false, ct);
        if (agent is null) return denied!;
        var check = new CheckEntity { Id = Guid.NewGuid() };
        if (Checks.Fill(check, input with { Name = string.IsNullOrWhiteSpace(input.Name) ? "Test" : input.Name }) is { } problem) return Answer(false, problem);
        if (!CheckService.Supports(agent.AgentVersion)) return Answer(false, $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.ChecksMinVersion}.");
        if (Checks.Sensors.Offer(check.Sensor, id) is not { } offer) return Answer(false, "Diesen Sensor gibt es nicht.");
        var result = await deviceActions.RunAsync(agent, Permissions.ChecksEdit, AgentActions.Check, new Dictionary<string, string> { ["op"] = "test", ["check"] = JsonSerializer.Serialize(Checks.Describe(check)), ["sensor"] = JsonSerializer.Serialize(offer) },
            "check.test", $"{Checks.Sensors.Find(check.Sensor)!.Name}: {CheckViews.Subject(Checks.Sensors.Find(check.Sensor), check)}", ct);
        if (!result.Ok || CheckViews.Results(result.Output) is not [var measured, ..]) return Answer(false, result.Ok ? "Antwort des Geräts unlesbar." : result.Message);
        return Answer(true, "", new { status = CheckViews.Status((short)measured.Status), message = CleanText.Of(measured.Message), duration = measured.DurationMs });
    }

    /// <param name="ids">Leer = alle, die eingeschaltet sind.</param>
    public async Task<IActionResult> OnPostCheckRunAsync(Guid id, string? ids, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        if (agent is null) return denied!;
        var wanted = Picked(ids);
        var chosen = all.Where(c => c.Runs && (wanted.Count == 0 || wanted.Contains(c.Check.Id))).ToList();
        if (chosen.Count == 0 && all.Any(c => c is { Removed: false, Enabled: true, Setup: true })) return Answer(false, "Kunde oder Standort ist in Einrichtung, dort laufen keine Checks.");
        if (chosen.Count == 0)
            return Answer(false, all.FirstOrDefault(c => !c.Removed && c.Enabled && c.Problem is not null && (wanted.Count == 0 || wanted.Contains(c.Check.Id)))?.Problem
                ?? (wanted.Count > 0 ? "Der Check ist ausgeschaltet." : "Auf diesem Gerät ist kein Check eingeschaltet."));
        var result = await deviceActions.RunAsync(agent, Permissions.ChecksEdit, AgentActions.Check, new Dictionary<string, string> { ["op"] = "run", ["ids"] = string.Join(',', chosen.Select(c => c.Check.Id)) }, "check.run", wanted.Count == 0 ? $"Alle: {Names(chosen)}" : Names(chosen), ct);
        if (!result.Ok) return Answer(false, result.Message);
        if (CheckViews.Results(result.Output) is not { Count: > 0 } results) return Answer(false, "Antwort des Geräts unlesbar.");
        await Checks.StoreAsync(id, results, ct);
        var (text, status) = CheckViews.Summary([.. results.Select(r => r with { Message = CleanText.Of(r.Message) ?? "" })]);
        return Answer(true, results.Count == 1 ? $"{chosen[0].Check.Name}: {Texts.Say(text)}" : text, new { status });
    }

    // ---------- Ein, aus, löschen ----------

    public async Task<IActionResult> OnPostCheckToggleAsync(Guid id, string? ids, bool on, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        if (agent is null) return denied!;
        var wanted = Picked(ids);
        // Im Paket ausgeschaltete gehen nur dort wieder an.
        var chosen = all.Where(c => !c.Removed && wanted.Contains(c.Check.Id) && c.Enabled != on && (c.Package is null || c.Check.Enabled)).ToList();
        if (chosen.Count == 0) return all.Any(c => wanted.Contains(c.Check.Id) && c is { Package: not null, Check.Enabled: false }) && on ? Answer(false, "Der Check ist im Paket nicht freigegeben.") : Answer(true, on ? "Eingeschaltet." : "Ausgeschaltet.");
        foreach (var c in chosen)
            if (c.Package is not null) (await Checks.OverrideAsync(db, c.Check.Id, id, CurrentUser, ct)).Paused = !on;
            else if (await db.Checks.FirstOrDefaultAsync(x => x.Id == c.Check.Id, ct) is { } own) (own.Enabled, own.UpdatedUtc, own.UpdatedBy) = (on, DateTimeOffset.UtcNow, CurrentUser);
        await db.SaveChangesAsync(ct);
        await Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await audit.WriteAsync(on ? "check.on" : "check.off", agent, Names(chosen), ct);
        return Answer(true, on ? "Eingeschaltet." : "Ausgeschaltet.");
    }

    /// <summary>Eigene landen im Papierkorb. Checks aus einem Paket bleiben dort und werden nur an diesem Gerät ausgelassen.</summary>
    public async Task<IActionResult> OnPostCheckDeleteAsync(Guid id, string? ids, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        if (agent is null) return denied!;
        var wanted = Picked(ids);
        var chosen = all.Where(c => !c.Removed && wanted.Contains(c.Check.Id)).ToList();
        if (chosen.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        await CheckTrash.PutAsync(db, Checks, id, [.. chosen.Select(c => c.Check.Id)], [.. chosen.Where(c => c.Package is not null).Select(c => c.Check.Id)], CurrentUser, DateTimeOffset.UtcNow, ct);
        await Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == id), ct);
        await audit.WriteAsync("check.delete", agent, Names(chosen), ct);
        return Answer(true, chosen.Count == 1 ? $"„{chosen[0].Check.Name}“ liegt jetzt im Papierkorb." : $"{chosen.Count} Checks liegen jetzt im Papierkorb.");
    }

    // ---------- Papierkorb ----------

    public async Task<IActionResult> OnGetCheckTrashAsync(Guid id, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksView, ct);
        return agent is null ? denied! : CheckViews.Trash(await CheckTrash.ReadAsync(db, Checks, id, all, ct));
    }

    public async Task<IActionResult> OnPostCheckRestoreAsync(Guid id, string? ids, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        if (agent is null) return denied!;
        var wanted = Picked(ids);
        var own = await CheckTrash.Of(db, id).Where(c => wanted.Contains(c.Id)).ToListAsync(ct);
        var packed = (await CheckTrash.LeftOutAsync(db, id, all, ct)).Where(c => wanted.Contains(c.Check.Id)).ToList();
        if (own.Count + packed.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        if (await CheckTrash.RestoreAsync(db, id, own, ct) is { } problem) return Answer(false, problem);
        var back = packed.Select(c => c.Check.Id).ToList();
        await db.CheckOverrides.Where(o => o.AgentId == id && back.Contains(o.CheckId)).ExecuteDeleteAsync(ct);
        await Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == id), ct);
        List<string> names = [.. own.Select(c => c.Name), .. packed.Select(c => c.Check.Name)];
        await audit.WriteAsync("check.restore", agent, Short(string.Join(", ", names)), ct);
        return Answer(true, names.Count == 1 ? $"„{names[0]}“ ist wiederhergestellt." : $"{names.Count} Checks sind wiederhergestellt.");
    }

    public async Task<IActionResult> OnPostCheckPurgeAsync(Guid id, string? ids, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksEdit, track: false, ct);
        if (agent is null) return denied!;
        var wanted = Picked(ids);
        var names = await CheckTrash.Of(db, id).Where(c => wanted.Contains(c.Id)).OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct);
        if (names.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        await CheckTrash.PurgeAsync(db, id, wanted, ct);
        await audit.WriteAsync("check.purge", agent, Short(string.Join(", ", names)), ct);
        return Answer(true, names.Count == 1 ? $"„{names[0]}“ endgültig gelöscht." : $"{names.Count} Checks endgültig gelöscht.");
    }

    // ---------- Abkoppeln und wieder verknüpfen ----------

    public async Task<IActionResult> OnPostCheckDetachAsync(Guid id, Guid check, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        return agent is null ? denied! : await DetachAsync(agent, all, check, null, ct);
    }

    /// <param name="input">Beim Bearbeiten: Abgekoppelt wird erst mit dem Speichern, in einem Schritt mit den neuen Angaben.</param>
    private async Task<IActionResult> DetachAsync(AgentEntity agent, IReadOnlyList<DeviceCheck> all, Guid check, CheckService.Input? input, CancellationToken ct)
    {
        if (all.FirstOrDefault(c => c.Check.Id == check && c is { Removed: false, Package: not null }) is not { } source) return Answer(false, "Diesen Check gibt es hier nicht mehr. Bitte die Seite neu laden.");
        if (input?.Sensor is { } sensor && sensor != source.Check.Sensor) return BadRequest();
        var (own, problem) = await Checks.DetachAsync(db, source, agent.Id, CurrentUser, ct, input);
        if (own is null) return Answer(false, problem!);
        await Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == agent.Id), ct);
        await audit.WriteAsync("check.detach", agent, $"{source.Check.Name}, bisher aus „{own.DetachedFrom}“", ct);
        if (input is not null && Checks.Compare(source.Check, own) is { Count: > 0 } changes) await audit.WriteAsync("check.update", agent, $"{own.Name}: {CheckViews.Words(changes)}", ct);
        if (input is not null && source.Enabled != own.Enabled) await audit.WriteAsync(own.Enabled ? "check.on" : "check.off", agent, own.Name, ct);
        return Answer(true, input is null ? "Vom Paket abgekoppelt. Änderungen am Paket gelten hier nicht mehr." : "Gespeichert und vom Paket abgekoppelt. Änderungen am Paket gelten hier nicht mehr.", new { id = own.Id });
    }

    private async Task<(CheckEntity? Own, DeviceCheck? Source, IActionResult? Problem)> AttachTargetAsync(Guid id, Guid check, IReadOnlyList<DeviceCheck> all, CancellationToken ct)
    {
        if (await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == check && c.AgentId == id && c.DetachedFrom != null, ct) is not { } own) return (null, null, Answer(false, "Diesen Check gibt es nicht mehr."));
        return all.FirstOrDefault(c => c.Removed && c.Check.Id == own.DetachedCheckId) is { } source ? (own, source, null) : (null, null, Answer(false, AttachProblem(own, all)!));
    }

    /// <summary>Vorschau: Was sich ändert, wenn der Check wieder dem Paket folgt.</summary>
    public async Task<IActionResult> OnGetCheckAttachAsync(Guid id, Guid check, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        if (agent is null) return denied!;
        var (own, source, problem) = await AttachTargetAsync(id, check, all, ct);
        return own is null ? problem! : new JsonResult(new { ok = true, package = new { name = source!.Package!.Name }, off = own.Enabled && !source.Check.Enabled, differences = CheckViews.Differences(Checks, own, source.Check) });
    }

    public async Task<IActionResult> OnPostCheckAttachAsync(Guid id, Guid check, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        if (agent is null) return denied!;
        var (own, source, problem) = await AttachTargetAsync(id, check, all, ct);
        if (own is null) return problem!;
        await CheckService.AttachAsync(db, own.Id, source!.Check.Id, id, ct);
        await Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == id), ct);
        var changes = Checks.Compare(own, source.Check);
        await audit.WriteAsync("check.attach", agent, $"{source.Check.Name}, wieder aus „{source.Package!.Name}“{(changes.Count > 0 ? $" ({CheckViews.Words(changes)})" : "")}", ct);
        return Answer(true, $"Wieder mit „{source.Package.Name}“ verknüpft.", new { id = source.Check.Id });
    }

    // ---------- Im Paket bearbeiten ----------

    private async Task<(DeviceCheck? Check, IActionResult? Denied)> PackageCheckAsync(Guid id, Guid check, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEdit, ct);
        if (agent is null) return (null, denied);
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksEdit)) return (null, Answer(false, "Dafür brauchst du das Recht „Checks ändern und ausführen“ für alle Kunden."));
        return all.FirstOrDefault(c => c.Check.Id == check && c is { Removed: false, Package: not null }) is { } found ? (found, null) : (null, Answer(false, "Diesen Check gibt es hier nicht mehr. Bitte die Seite neu laden."));
    }

    public async Task<IActionResult> OnGetCheckInPackageAsync(Guid id, Guid check, CancellationToken ct)
    {
        var (found, denied) = await PackageCheckAsync(id, check, ct);
        if (found is null) return denied!;
        return new JsonResult(new { ok = true, package = new { id = found.Package!.Id, name = found.Package.Name }, devices = await Checks.DevicesOfAsync(db, found.Check, found.Package, ct), edit = CheckViews.Edit(found.Check) });
    }

    public async Task<IActionResult> OnPostCheckInPackageAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        var (found, denied) = await PackageCheckAsync(id, input.Id ?? default, ct);
        if (found is null) return denied!;
        if (await db.Checks.FirstOrDefaultAsync(c => c.Id == found.Check.Id, ct) is not { } check) return Answer(false, "Diesen Check gibt es nicht mehr.");
        if (Checks.Fill(check, input with { Sensor = check.Sensor }) is { } problem) return Answer(false, problem);
        (check.UpdatedUtc, check.UpdatedBy) = (DateTimeOffset.UtcNow, CurrentUser);
        await db.SaveChangesAsync(ct);
        await Checks.RefreshAsync(db, ct);
        var changes = Checks.Compare(found.Check, check).ToList();
        if (found.Check.Enabled != check.Enabled) changes.Add(("Aktiv", found.Check.Enabled ? "an" : "aus", check.Enabled ? "an" : "aus"));
        if (changes.Count > 0) await audit.WriteAsync("checkpackage.update", found.Package!, $"{check.Name}: {CheckViews.Words(changes)}", ct);
        return Answer(true, "Für alle Geräte gespeichert.");
    }

    // ---------- Einzelansicht ----------

    /// <param name="hours">Zeitraum bis jetzt. Ohne ihn zählen from und to.</param>
    public async Task<IActionResult> OnGetCheckResultsAsync(Guid id, Guid check, int hours, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksView, track: false, ct);
        if (agent is null) return denied!;
        if (await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == check && (c.AgentId == id || c.PackageId != null), ct) is not { } entity) return Answer(false, "Diesen Check gibt es nicht mehr.");
        return await CheckHistory.ReadAsync(db, Checks, entity, id, id, hours, from, to, ct);
    }
}
