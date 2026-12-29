using System.Collections.Concurrent;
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

    private Bastion.Server.Checks.Server.ServerCheckService Server => HttpContext.RequestServices.GetRequiredService<Bastion.Server.Checks.Server.ServerCheckService>();
    private CheckService Checks => HttpContext.RequestServices.GetRequiredService<CheckService>();
    private static JsonResult Answer(bool ok, string message, object? data = null) => new(new { ok, message, extra = data });

    private async Task LoadChecksAsync(AgentEntity agent, EffectiveAccess access, CancellationToken ct)
    {
        (CanChecks, CanEditChecks) = (access.Has(Permissions.ChecksView, agent.Site?.CustomerId), access.Has(Permissions.Any.ChecksEdit, agent.Site?.CustomerId));
        if (!CanChecks) return;
        ChecksDot = CheckService.DotOf(await Checks.ForAsync(db, agent.Id, ct), await CheckService.StatesAsync(db, agent.Id, ct), await Checks.AlarmsAsync(db, agent.Id, ct), DateTimeOffset.UtcNow);
        if (Tab == "checks")
            ChecksJson = Texts.Json(new { plans = Checks.Sensors.Plans, zone = zones.For(agent).Label, sensors = CheckViews.Sensors(Checks, agent.OsPlatform), canEdit = CanEditChecks, canPackages = access.HasGlobal(Permissions.ChecksViewPackages), canEditPackages = access.HasGlobal(Permissions.ChecksEditPackages), supported = CheckService.Supports(agent.AgentVersion), minAgent = AgentFeatures.ChecksMinVersion, device = new { id = agent.Id, name = agent.Hostname, customer = agent.Site?.Customer?.Name } });
    }

    public async Task<IActionResult> OnGetChecksAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksView, track: false, ct);
        if (agent is null) return denied!;
        var all = await Checks.ForAsync(db, id, ct);
        var states = await CheckService.StatesAsync(db, id, ct);
        var alarms = await Checks.AlarmsAsync(db, id, ct);
        var packages = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksViewPackages);
        var assignments = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsView);
        var now = DateTimeOffset.UtcNow;
        return new JsonResult(new
        {
            ok = true, online = tracker.IsConnected(id), zone = zones.For(agent).Label, dot = CheckService.DotOf(all, states, alarms, now),
            checks = all.Where(c => !c.Removed).Select(c => CheckViews.Row(Checks, c, states.GetValueOrDefault(c.Check.Id), alarms, tracker.IsConnected(id), now, by: id,
                package: PackagedChecks.PackageOf(c, packages, assignments), detached: PackagedChecks.DetachedOf(c, all))),
            trash = await CheckTrash.CountAsync(db, id, all, ct),
        });
    }

    private async Task<(AgentEntity? Agent, IReadOnlyList<DeviceCheck> Checks, IActionResult? Denied)> ChecksForAsync(Guid id, string permission, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        return agent is null ? (null, [], denied) : (agent, await Checks.ForAsync(db, id, ct), null);
    }

    private PackagedChecks Packaged => HttpContext.RequestServices.GetRequiredService<PackagedChecks>();
    private PackagedChecks.Place PlaceOf(AgentEntity agent, IReadOnlyList<DeviceCheck> all, CancellationToken ct) => new(agent.Id, false, agent, CurrentUser, all, () => Checks.RefreshAsync(db, db.Agents.Where(a => a.Id == agent.Id), ct));
    private static JsonResult Said(PackagedChecks.Answer a) => Answer(a.Ok, a.Message, a.Extra);

    private async Task<IActionResult> PackagedAsync(Guid id, string right, Func<PackagedChecks.Place, Task<PackagedChecks.Answer>> act, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, right, ct);
        return agent is null ? denied! : Said(await act(PlaceOf(agent, all, ct)));
    }

    private static HashSet<Guid> Picked(string? ids) => [.. Assignments.IndexModel.ParseIds(ids)];
    private static string Names(IEnumerable<DeviceCheck> checks) => PackagedChecks.Short(checks.Select(c => c.Check.Name));

    // ---------- Anlegen und ändern ----------

    /// <summary>Checks mit einem Skript führen etwas auf dem Gerät aus. Das darf nur, wer es auch von Hand dürfte (ab 0.111.0).</summary>
    private async Task<IActionResult?> ScriptLockedAsync(AgentEntity agent, CheckService.Input input, CancellationToken ct)
    {
        if ((await userAccess.GetAsync(ct)).Has(Permissions.LibraryRun, agent.Site?.CustomerId)) return null;
        var before = input.Id is { } id ? await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) : null;
        return Library.ScriptIndex.Changes(input.Sensor, input.Settings, before) ? Answer(false, Library.ScriptIndex.NeedsRun) : null;
    }

    public async Task<IActionResult> OnPostCheckSaveAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksEditChange, track: false, ct);
        if (agent is null) return denied!;
        if (await ScriptLockedAsync(agent, input, ct) is { } locked) return locked;
        if (input is { Detach: true, Id: { } packed }) return Said(await Packaged.DetachAsync(PlaceOf(agent, await Checks.ForAsync(db, id, ct), ct), packed, input, ct));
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
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksEditChange, track: false, ct);
        if (agent is null) return denied!;
        if (await ScriptLockedAsync(agent, input, ct) is { } locked) return locked;
        var check = new CheckEntity { Id = Guid.NewGuid() };
        if (Checks.Fill(check, input with { Name = string.IsNullOrWhiteSpace(input.Name) ? "Test" : input.Name }) is { } problem) return Answer(false, problem);
        if (Server.Has(check.Sensor))
        {
            var own = await Server.TestAsync(id, false, check, ct);
            return Answer(true, "", new { status = CheckViews.Status((short)own.Status), message = own.Message, duration = own.DurationMs });
        }
        if (!CheckService.Supports(agent.AgentVersion)) return Answer(false, $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.ChecksMinVersion}.");
        if (Checks.Sensors.Offer(check.Sensor, id) is not { } offer) return Answer(false, "Diesen Sensor gibt es nicht.");
        var result = await deviceActions.RunAsync(agent, Permissions.ChecksEditChange, AgentActions.Check, new Dictionary<string, string> { ["op"] = "test", ["check"] = JsonSerializer.Serialize(Checks.Describe(new DeviceCheck(check, null, null, null, null) { Certificate = await CheckService.CardAsync(db, input.Id, id, ct) })), ["sensor"] = JsonSerializer.Serialize(offer) },
            "check.test", $"{Checks.Sensors.Find(check.Sensor)!.Name}: {CheckViews.Subject(Checks.Sensors.Find(check.Sensor), check)}", ct);
        if (!result.Ok || CheckViews.Results(result.Output) is not [var measured, ..]) return Answer(false, result.Ok ? "Antwort des Geräts unlesbar." : result.Message);
        return Answer(true, "", new { status = CheckViews.Status((short)measured.Status), message = CleanText.Of(measured.Message), duration = measured.DurationMs });
    }

    /// <param name="ids">Leer = alle, die eingeschaltet sind.</param>
    public async Task<IActionResult> OnPostCheckRunAsync(Guid id, string? ids, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEditRun, ct);
        if (agent is null) return denied!;
        var wanted = Picked(ids);
        var chosen = all.Where(c => (c.Runs || c.Waits) && (wanted.Count == 0 || wanted.Contains(c.Check.Id))).ToList();
        if (chosen.Count == 0 && all.Any(c => c is { Removed: false, Enabled: true, Setup: true })) return Answer(false, "Kunde oder Standort ist in Einrichtung, dort laufen keine Checks.");
        if (chosen.Count == 0)
            return Answer(false, all.FirstOrDefault(c => !c.Removed && c.Enabled && c.Problem is not null && (wanted.Count == 0 || wanted.Contains(c.Check.Id)))?.Problem
                ?? (wanted.Count > 0 ? "Der Check ist ausgeschaltet." : "Auf diesem Gerät ist kein Check eingeschaltet."));
        var words = wanted.Count == 0 ? $"Alle: {Names(chosen)}" : Names(chosen);
        // Was Bastion selbst auswertet, geht auch, wenn das Gerät gerade nicht da ist.
        var results = await Server.RunAsync(id, false, [.. chosen.Select(c => c.Check).Where(c => Server.Has(c.Sensor))], true, ct);
        var there = chosen.Where(c => !Server.Has(c.Check.Sensor)).ToList();
        if (there.Exists(c => c is { Waits: true, Stays: false }))
        {
            var (more, problem) = await MeasureOnceAsync(agent, there, ct);
            await audit.WriteAsync("check.run", agent, words, CancellationToken.None);
            await Checks.StoreAsync(id, more, CancellationToken.None);
            results.AddRange(more);
            if (results.Count == 0) return Answer(false, problem ?? "Antwort des Geräts unlesbar.");
        }
        else if (there.Count > 0)
        {
            var result = await deviceActions.RunAsync(agent, Permissions.ChecksEditRun, AgentActions.Check, new Dictionary<string, string> { ["op"] = "run", ["ids"] = string.Join(',', there.Select(c => c.Check.Id)) }, "check.run", words, ct);
            if (result.Ok && CheckViews.Results(result.Output) is { Count: > 0 } more)
            {
                await Checks.StoreAsync(id, more, ct);
                results.AddRange(more);
            }
            else if (results.Count == 0) return Answer(false, result.Ok ? "Antwort des Geräts unlesbar." : result.Message);
        }
        else await audit.WriteAsync("check.run", agent, words, CancellationToken.None);
        if (results.Count == 0) return Answer(true, "Das Skript läuft noch. Das Ergebnis steht im Verlauf, sobald es fertig ist.", new { status = "" });
        var (text, status) = CheckViews.Summary([.. results.Select(r => r with { Message = CleanText.Of(r.Message) ?? "" })]);
        return Answer(true, results.Count == 1 ? $"{chosen[0].Check.Name}: {Texts.Say(text)}" : text, new { status });
    }

    /// <summary>
    /// Nach dem Start eines Geräts hat es seine Checks noch nicht (siehe <see cref="StartDelay"/>), „run“ kennt sie dann nicht. Deshalb bekommt es jeden einzeln mitgeschickt,
    /// so wie bei „Jetzt testen“. Das Ergebnis zählt trotzdem.
    /// </summary>
    private async Task<(List<CheckResultDto> Results, string? Problem)> MeasureOnceAsync(AgentEntity agent, IReadOnlyList<DeviceCheck> list, CancellationToken ct)
    {
        if (!CheckService.Supports(agent.AgentVersion)) return ([], $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.ChecksMinVersion}.");
        var actions = HttpContext.RequestServices.GetRequiredService<AgentActionService>();
        var (results, problems) = (new ConcurrentBag<CheckResultDto>(), new ConcurrentBag<string>());
        await Parallel.ForEachAsync(list, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (c, token) =>
        {
            if (Checks.Sensors.Offer(c.Check.Sensor, agent.Id) is not { } offer) return;
            var result = await actions.RunAsync(agent.Id, AgentActions.Check, new Dictionary<string, string> { ["op"] = "test", ["check"] = JsonSerializer.Serialize(Checks.Describe(c)), ["sensor"] = JsonSerializer.Serialize(offer) }, CurrentUser, token);
            if (!result.Ok) problems.Add(result.Message);
            else if (CheckViews.Results(result.Output) is [var measured, ..]) results.Add(measured with { CheckId = c.Check.Id });
        });
        return ([.. results], problems.FirstOrDefault());
    }

    // ---------- Ein, aus, löschen ----------

    public Task<IActionResult> OnPostCheckToggleAsync(Guid id, string? ids, bool on, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditSwitch, at => Packaged.ToggleAsync(at, Picked(ids), on, ct), ct);
    public Task<IActionResult> OnPostCheckDeleteAsync(Guid id, string? ids, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditDelete, at => Packaged.DeleteAsync(at, Picked(ids), ct), ct);

    // ---------- Papierkorb ----------

    public async Task<IActionResult> OnGetCheckTrashAsync(Guid id, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksView, ct);
        return agent is null ? denied! : CheckViews.Trash(await CheckTrash.ReadAsync(db, Checks, id, all, ct));
    }

    public Task<IActionResult> OnPostCheckRestoreAsync(Guid id, string? ids, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditDelete, at => Packaged.RestoreAsync(at, Picked(ids), null, ct), ct);

    public async Task<IActionResult> OnPostCheckPurgeAsync(Guid id, string? ids, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksEditDelete, track: false, ct);
        if (agent is null) return denied!;
        var wanted = Picked(ids);
        var names = await CheckTrash.Of(db, id).Where(c => wanted.Contains(c.Id)).OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct);
        if (names.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        await CheckTrash.PurgeAsync(db, id, wanted, ct);
        await audit.WriteAsync("check.purge", agent, Short(string.Join(", ", names)), ct);
        return Answer(true, names.Count == 1 ? $"„{names[0]}“ endgültig gelöscht." : $"{names.Count} Checks endgültig gelöscht.");
    }

    // ---------- Abkoppeln und wieder verknüpfen ----------

    public Task<IActionResult> OnPostCheckDetachAsync(Guid id, Guid check, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditChange, at => Packaged.DetachAsync(at, check, null, ct), ct);
    public Task<IActionResult> OnPostCheckAttachAsync(Guid id, Guid check, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditChange, at => Packaged.AttachAsync(at, check, ct), ct);
    /// <param name="certificate">Der neue Fingerabdruck, leer = das gemerkte vergessen.</param>
    public Task<IActionResult> OnPostCheckCertificateAsync(Guid id, Guid check, string? certificate, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditChange, at => Packaged.CertificateAsync(at, check, certificate, ct), ct);

    /// <summary>Vorschau: Was sich ändert, wenn der Check wieder dem Paket folgt.</summary>
    public async Task<IActionResult> OnGetCheckAttachAsync(Guid id, Guid check, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEditChange, ct);
        return agent is null ? denied! : new JsonResult(await Packaged.PreviewAsync(PlaceOf(agent, all, ct), check, ct));
    }

    // ---------- Im Paket bearbeiten ----------

    private async Task<IActionResult?> NoPackagesAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksEditPackages) ? null : Answer(false, $"Dafür brauchst du das Recht „{Permissions.LabelOf(Permissions.ChecksEditPackages)}“ für alle Kunden.");

    public async Task<IActionResult> OnGetCheckInPackageAsync(Guid id, Guid check, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEditPackages, ct);
        return agent is null ? denied! : await NoPackagesAsync(ct) ?? new JsonResult(await Packaged.InPackageAsync(PlaceOf(agent, all, ct), check, ct));
    }

    public async Task<IActionResult> OnPostCheckInPackageAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        var (agent, all, denied) = await ChecksForAsync(id, Permissions.ChecksEditPackages, ct);
        return agent is null ? denied! : await NoPackagesAsync(ct) ?? Said(await Packaged.SaveInPackageAsync(PlaceOf(agent, all, ct), input, ct));
    }

    // ---------- Einzelansicht ----------

    /// <param name="hours">Zeitraum bis jetzt. Ohne ihn zählen from und to.</param>
    /// <param name="at">Nur die Einzelheiten dieser Messung.</param>
    public async Task<IActionResult> OnGetCheckResultsAsync(Guid id, Guid check, int hours, DateTimeOffset? from, DateTimeOffset? to, long? at, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ChecksView, track: false, ct);
        if (agent is null) return denied!;
        if (await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == check && (c.AgentId == id || c.PackageId != null), ct) is not { } entity) return Answer(false, "Diesen Check gibt es nicht mehr.");
        return await CheckHistory.ReadAsync(db, Checks, entity, id, id, hours, from, to, at, ct);
    }
}
