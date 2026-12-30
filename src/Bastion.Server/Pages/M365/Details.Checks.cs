using Bastion.Server.Checks;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.M365;

/// <summary>Checks eines Microsoft 365. Bastion wertet sie selbst aus, immer wenn es neu gelesen hat. Pakete gibt es dafür nicht.</summary>
public sealed partial class DetailsModel
{
    public bool CanChecks { get; private set; }
    public bool CanEditChecks { get; private set; }
    public string ChecksJson { get; private set; } = "{}";

    private T Service<T>() where T : notnull => HttpContext.RequestServices.GetRequiredService<T>();
    private CheckService Checks => Service<CheckService>();
    private ServerCheckService Server => Service<ServerCheckService>();
    private PackagedChecks Packaged => Service<PackagedChecks>();
    private string CurrentUser => User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, object? data = null) => new(new { ok, message, extra = data });
    private static HashSet<Guid> Picked(string? ids) => [.. Assignments.IndexModel.ParseIds(ids)];
    private static string Names(IEnumerable<string> names) => string.Join(", ", names) is var text && text.Length > 300 ? text[..299] + "…" : text;

    private void LoadChecks(EffectiveAccess access)
    {
        (CanChecks, CanEditChecks) = (access.Has(Permissions.ChecksView, Tenant.CustomerId), access.Has(Permissions.Any.ChecksEdit, Tenant.CustomerId));
        if (CanChecks)
            ChecksJson = Texts.Json(new { plans = Checks.Sensors.Plans, zone = TimeZoneInfo.Local.Id, sensors = CheckViews.Sensors(Checks, null, true), canEdit = CanEditChecks, canPackages = false, canEditPackages = false, supported = true, cloud = true,
                device = new { id = Tenant.Id, name = new Patching.IndexModel.Raw(Tenant.Name), customer = new Patching.IndexModel.Raw(Tenant.Customer?.Name ?? "") } });
    }

    private async Task<List<DeviceCheck>> CurrentAsync(CancellationToken ct) => (await Checks.ForTenantsAsync(db, db.M365Tenants.Where(t => t.Id == Tenant.Id), ct)).GetValueOrDefault(Tenant.Id) ?? [];

    public async Task<IActionResult> OnGetChecksAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksView, ct) is { } denied) return denied;
        var (all, states, alarms, now) = (await CurrentAsync(ct), await CheckService.StatesAsync(db, id, ct), await Checks.AlarmsAsync(db, id, ct), DateTimeOffset.UtcNow);
        // Neue Werte gibt es erst nach dem nächsten Lesen. Alt ist ein Ergebnis hier deshalb nie.
        return new JsonResult(new { ok = true, online = true, zone = TimeZoneInfo.Local.Id, dot = CheckService.DotOf(all, states, alarms, now), checks = all.Select(c => CheckViews.Row(Checks, c, states.GetValueOrDefault(c.Check.Id), alarms, false, now)), trash = await CheckTrash.CountAsync(db, id, all, ct) });
    }

    public async Task<IActionResult> OnPostCheckSaveAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditChange, ct) is { } denied) return denied;
        var now = DateTimeOffset.UtcNow;
        CheckEntity? check, before = null;
        if (input.Id is { } old)
        {
            if ((check = await db.Checks.FirstOrDefaultAsync(c => c.Id == old && c.M365TenantId == id, ct)) is null) return Answer(false, "Diesen Check gibt es nicht mehr.");
            if (input.Sensor is not null && input.Sensor != check.Sensor) return BadRequest();
            before = await db.Checks.AsNoTracking().FirstAsync(c => c.Id == old, ct);
        }
        else
        {
            if (await db.Checks.CountAsync(c => c.M365TenantId == id, ct) >= CheckDto.MaxPerDevice) return Answer(false, $"Mehr als {CheckDto.MaxPerDevice} Checks gehen hier nicht.");
            check = new() { Id = Guid.CreateVersion7(), M365TenantId = id, CreatedUtc = now, CreatedBy = CurrentUser };
        }
        if (Checks.Fill(check, input) is { } problem) return Answer(false, problem);
        (check.UpdatedUtc, check.UpdatedBy) = (now, CurrentUser);
        if (before is null) db.Checks.Add(check);
        await db.SaveChangesAsync(ct);
        await PublishAsync(ct);
        if (before is null) await audit.WriteAsync("check.create", Tenant, $"{check.Name}: {Checks.Sensors.Find(check.Sensor)!.Name}, {CheckService.Every(check)}", ct);
        else
        {
            if (Checks.Compare(before, check) is { Count: > 0 } changes) await audit.WriteAsync("check.update", Tenant, $"{check.Name}: {CheckViews.Words(changes)}", ct);
            if (before.Enabled != check.Enabled) await audit.WriteAsync(check.Enabled ? "check.on" : "check.off", Tenant, check.Name, ct);
        }
        // Gelesen ist schon alles, also gleich messen.
        if (check.Enabled && Tenant.Customer?.InSetup != true) await Server.RunAsync(id, false, [check], true, CancellationToken.None);
        return Answer(true, before is null ? "Check angelegt." : "Gespeichert.", new { id = check.Id });
    }

    private async Task PublishAsync(CancellationToken ct)
    {
        Checks.Touch();
        await Checks.SettleAsync(db, ct);
    }

    public async Task<IActionResult> OnPostCheckTestAsync(Guid id, [FromBody] CheckService.Input input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditChange, ct) is { } denied) return denied;
        var check = new CheckEntity { Id = Guid.NewGuid(), M365TenantId = id };
        if (Checks.Fill(check, input with { Name = string.IsNullOrWhiteSpace(input.Name) ? "Test" : input.Name }) is { } problem) return Answer(false, problem);
        var measured = await Server.TestAsync(id, false, check, ct);
        return Answer(true, "", new { status = CheckViews.Status((short)measured.Status), message = measured.Message, duration = measured.DurationMs });
    }

    /// <summary>Wertet aus, was zuletzt gelesen wurde. Neu lesen ist ein eigener Knopf.</summary>
    /// <param name="ids">Leer = alle, die eingeschaltet sind.</param>
    public async Task<IActionResult> OnPostCheckRunAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditRun, ct) is { } denied) return denied;
        var (all, wanted) = (await CurrentAsync(ct), Picked(ids));
        var asked = all.Where(c => wanted.Count == 0 || wanted.Contains(c.Check.Id)).ToList();
        var chosen = asked.Where(c => c.Runs).ToList();
        if (chosen.Count == 0) return Answer(false, asked.Any(c => c is { Enabled: true, Setup: true }) ? "Der Kunde ist in Einrichtung, dort laufen keine Checks." : wanted.Count > 0 ? "Der Check ist ausgeschaltet." : "Hier ist kein Check eingeschaltet.");
        var results = await Server.RunAsync(id, false, [.. chosen.Select(c => c.Check)], true, ct);
        await audit.WriteAsync("check.run", Tenant, wanted.Count == 0 ? $"Alle: {Names(chosen.Select(c => c.Check.Name))}" : Names(chosen.Select(c => c.Check.Name)), CancellationToken.None);
        var (text, status) = CheckViews.Summary(results);
        return Answer(true, results.Count == 1 ? $"{chosen[0].Check.Name}: {Texts.Say(text)}" : text, new { status });
    }

    private async Task<IActionResult> PackagedAsync(Guid id, string right, Func<PackagedChecks.Place, Task<PackagedChecks.Answer>> act, CancellationToken ct)
        => await AuthorizeAsync(id, right, ct) is { } denied ? denied : await act(new(id, false, Tenant, CurrentUser, await CurrentAsync(ct), () => PublishAsync(ct))) is var a ? Answer(a.Ok, a.Message, a.Extra) : NotFound();

    public Task<IActionResult> OnPostCheckToggleAsync(Guid id, string? ids, bool on, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditSwitch, at => Packaged.ToggleAsync(at, Picked(ids), on, ct), ct);
    public Task<IActionResult> OnPostCheckDeleteAsync(Guid id, string? ids, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditDelete, at => Packaged.DeleteAsync(at, Picked(ids), ct), ct);

    public async Task<IActionResult> OnGetCheckTrashAsync(Guid id, CancellationToken ct)
        => await AuthorizeAsync(id, Permissions.ChecksView, ct) is { } denied ? denied : CheckViews.Trash(await CheckTrash.ReadAsync(db, Checks, id, await CurrentAsync(ct), ct));
    public Task<IActionResult> OnPostCheckRestoreAsync(Guid id, string? ids, CancellationToken ct) => PackagedAsync(id, Permissions.ChecksEditDelete, at => Packaged.RestoreAsync(at, Picked(ids), _ => Task.CompletedTask, ct), ct);

    public async Task<IActionResult> OnPostCheckPurgeAsync(Guid id, string? ids, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditDelete, ct) is { } denied) return denied;
        var wanted = Picked(ids);
        var names = await CheckTrash.Of(db, id).Where(c => wanted.Contains(c.Id)).OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct);
        if (names.Count == 0) return Answer(false, "Diesen Check gibt es nicht mehr.");
        await CheckTrash.PurgeAsync(db, id, wanted, ct);
        await audit.WriteAsync("check.purge", Tenant, Names(names), ct);
        return Answer(true, names.Count == 1 ? $"„{names[0]}“ endgültig gelöscht." : $"{names.Count} Checks endgültig gelöscht.");
    }

    public async Task<IActionResult> OnGetCheckResultsAsync(Guid id, Guid check, int hours, DateTimeOffset? from, DateTimeOffset? to, long? at, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksView, ct) is { } denied) return denied;
        return await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == check && c.M365TenantId == id, ct) is { } entity ? await CheckHistory.ReadAsync(db, Checks, entity, id, null, hours, from, to, at, ct) : Answer(false, "Diesen Check gibt es nicht mehr.");
    }
}
