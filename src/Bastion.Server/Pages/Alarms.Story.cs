using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages;

/// <summary>„Was war kurz vorher?“ und Lösungen zu Alarmen (ab 0.114.0), für Checks, Geräte ohne Kontakt und Jobs. Aufgerufen aus alarm-story.js.</summary>
public sealed partial class AlarmsModel
{
    public const string JobKind = "job";

    /// <summary>Gerät oder Netzwerkgerät, an dem der Alarm hängt.</summary>
    private sealed record Place(Guid Id, string Name, bool Network, Guid? CustomerId, Guid? SiteId, bool Cloud = false);

    private async Task<(Place Place, SolutionTarget Target)?> TargetAsync(EffectiveAccess access, string? kind, Guid check, Guid device, CancellationToken ct)
    {
        var right = kind == JobKind ? Permissions.JobsView : Permissions.ChecksViewAlarms;
        var place = await UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView), access, right).Where(a => a.Id == device).Select(a => new Place(a.Id, a.Hostname, false, a.Site == null ? null : a.Site.CustomerId, a.SiteId, false)).FirstOrDefaultAsync(ct);
        if (kind == JobKind)
        {
            if (place is null || await db.Jobs.AsNoTracking().Where(j => j.Id == check && db.JobRuns.Any(r => r.JobId == j.Id && r.AgentId == device)).Select(j => j.Name).FirstOrDefaultAsync(ct) is not { } job) return null;
            return (place, new(null, check, AlarmSolutions.Job, job, device));
        }
        place ??= await NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access, right).Where(d => d.Id == device).Select(d => new Place(d.Id, d.Name, true, d.CustomerId, d.SiteId, false)).FirstOrDefaultAsync(ct);
        place ??= await Bastion.Server.Microsoft365.M365Tenants.Filter(db.M365Tenants.AsNoTracking(), access, right).Where(t => t.Id == device).Select(t => new Place(t.Id, t.Name, false, t.CustomerId, null, true)).FirstOrDefaultAsync(ct);
        if (place is null) return null;
        if (check == AlarmBoard.Contact) return (place, new(null, null, AlarmBoard.ContactSensor, "Letzter Kontakt", device));
        return await db.Checks.AsNoTracking().Where(c => c.Id == check).Select(c => new { c.Sensor, c.Name }).FirstOrDefaultAsync(ct) is { } found ? (place, new(check, null, found.Sensor, found.Name, device)) : null;
    }

    /// <summary>Für den Vermerk „Lösung bekannt“ in der Liste.</summary>
    private async Task<Func<AlarmRow, bool>> SolvedAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var known = await AlarmSolutions.KnownAsync(db, c => access.Has(Permissions.ChecksViewAlarms, c), ct);
        return r => r.Bad && known(new(r.Contact ? null : r.Id, null, r.Sensor, r.Name, r.Agent));
    }

    private static object View(AlarmSolutionEntity s, Guid device, bool edit) => new
    {
        s.Id, text = new Raw(s.Text), by = new Raw(s.By), at = s.AtUtc, alarm = s.AlarmUtc, device = new Raw(s.Device), here = s.DeviceId == device, changedBy = s.ChangedBy is null ? null : new Raw(s.ChangedBy), changed = s.ChangedUtc, edit,
    };

    /// <summary>Was in den Stunden vor dem Alarm am Gerät passiert ist, und was beim gleichen Alarm schon geholfen hat. Ohne offenen Alarm geht es um den letzten.</summary>
    /// <param name="check">Check oder Job, bei „Letzter Kontakt“ dessen feste Kennung.</param>
    /// <param name="kind">„job“ für einen Job, sonst ein Check.</param>
    /// <param name="hours">Zeitraum vor dem Alarm.</param>
    public async Task<IActionResult> OnGetStoryAsync(Guid check, Guid device, string? kind, int hours, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await TargetAsync(access, kind, check, device, ct) is not var (place, target)) return Answer(false, "Diesen Check gibt es nicht mehr.");
        if (!AlarmStory.Spans.Contains(hours)) hours = 24;
        var last = kind == JobKind
            ? await db.JobAlarms.AsNoTracking().Where(a => a.JobId == check && a.AgentId == device).OrderBy(a => a.EndedUtc != null).ThenByDescending(a => a.StartedUtc).Select(a => new { a.StartedUtc, a.EndedUtc }).FirstOrDefaultAsync(ct)
            : await db.CheckAlarms.AsNoTracking().Where(a => a.CheckId == target.CheckId && a.DeviceId == device).OrderBy(a => a.EndedUtc != null).ThenByDescending(a => a.StartedUtc).Select(a => new { a.StartedUtc, a.EndedUtc }).FirstOrDefaultAsync(ct);
        var at = last?.StartedUtc;
        // Bei einem Gerät ohne Kontakt zählt, wann es sich zuletzt gemeldet hat, der Alarm kommt erst Minuten später.
        if (kind != JobKind && target.CheckId is null && last is { EndedUtc: null } && !place.Network) at = await db.Agents.AsNoTracking().Where(a => a.Id == device).Select(a => a.LastSeenUtc).FirstOrDefaultAsync(ct) ?? at;
        var right = kind == JobKind ? Permissions.JobsView : Permissions.ChecksViewAlarms;
        var (events, hidden) = at is { } start ? await AlarmStory.LoadAsync(db, device, place.Network, start, hours, p => access.Has(p, place.CustomerId), access.HasGlobal(Permissions.AuditView), target.JobId ?? target.CheckId, ct) : ([], []);
        var solutions = await AlarmSolutions.ForAsync(db, target, c => access.Has(right, c), ct);
        return new JsonResult(new
        {
            ok = true, at, ended = last?.EndedUtc, hours, spans = AlarmStory.Spans, name = new Raw(target.Name), device = new Raw(place.Name), events, hidden, canSolve = access.Has(Permissions.ChecksEditSolutions, place.CustomerId),
            solutions = solutions.Select(s => View(s, device, access.Has(Permissions.ChecksEditSolutions, s.CustomerId))),
        });
    }

    /// <summary>Notiert, was geholfen hat, oder ändert eine Notiz.</summary>
    /// <param name="items">„Check:Gerät“ oder „Job:Gerät“, durch Komma getrennt. Beim Ändern leer.</param>
    /// <param name="id">Diese Lösung ändern.</param>
    public async Task<IActionResult> OnPostSolveAsync(string? items, string? kind, string? text, Guid? id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.ChecksEditSolutions)) return Forbid();
        var words = CleanText.Of(text)?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim() ?? "";
        if (words.Length == 0) return Answer(false, "Bitte schreib kurz auf, was geholfen hat.");
        if (words.Length > AlarmSolutionEntity.MaxText) return Answer(false, $"Die Lösung darf höchstens {AlarmSolutionEntity.MaxText} Zeichen lang sein.");
        if (id is { } old)
        {
            if (await db.AlarmSolutions.FirstOrDefaultAsync(s => s.Id == old, ct) is not { } row || !access.Has(Permissions.ChecksEditSolutions, row.CustomerId)) return Answer(false, "Diese Lösung gibt es nicht mehr.");
            if (row.Text != words)
            {
                (row.Text, row.ChangedBy, row.ChangedUtc) = (words, Actor, time.GetUtcNow());
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("check.solution", Target(row), $"{row.Name}, geändert: {Short(words)}", ct);
            }
            return Answer(true, "Lösung gespeichert.");
        }

        var wanted = (items ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(MaxItems).Select(i => i.Split(':')).Where(i => i.Length == 2).Select(i => (Check: Guid.TryParse(i[0], out var c) ? c : default, Device: Guid.TryParse(i[1], out var d) ? d : default)).Where(i => i.Check != default && i.Device != default).Distinct().ToList();
        if (wanted.Count == 0) return BadRequest();
        List<AlarmSolutionEntity> made = [];
        foreach (var (check, device) in wanted)
        {
            if (await TargetAsync(access, kind, check, device, ct) is not var (place, target) || !access.Has(Permissions.ChecksEditSolutions, place.CustomerId)) continue;
            // Viele Geräte mit demselben Check auf einmal: Der Text steht dann nur einmal da.
            if (target.Sensor != AlarmBoard.ContactSensor && made.Exists(m => m.JobId == target.JobId && m.Sensor == target.Sensor && m.Name == target.Name)) continue;
            var at = kind == JobKind ? await db.JobAlarms.AsNoTracking().Where(a => a.JobId == check && a.AgentId == device).MaxAsync(a => (DateTimeOffset?)a.StartedUtc, ct)
                : await db.CheckAlarms.AsNoTracking().Where(a => a.CheckId == target.CheckId && a.DeviceId == device).MaxAsync(a => (DateTimeOffset?)a.StartedUtc, ct);
            var now = time.GetUtcNow();
            made.Add(new() { Id = Guid.CreateVersion7(), CheckId = target.CheckId, JobId = target.JobId, Sensor = target.Sensor, Name = target.Name, DeviceId = device, Device = place.Name, CustomerId = place.CustomerId, Text = words, By = Actor, AtUtc = now, AlarmUtc = at ?? now });
        }
        if (made.Count == 0) return Answer(false, "Dafür fehlt dir das Recht.");
        db.AlarmSolutions.AddRange(made);
        await db.SaveChangesAsync(ct);
        foreach (var s in made) await audit.WriteAsync("check.solution", Target(s), $"{s.Name}: {Short(words)}", ct);
        return Answer(true, "Lösung gespeichert. Beim nächsten gleichen Alarm steht sie dabei.");
    }

    public async Task<IActionResult> OnPostSolutionDeleteAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.ChecksEditSolutions)) return Forbid();
        if (await db.AlarmSolutions.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } row || !access.Has(Permissions.ChecksEditSolutions, row.CustomerId)) return Answer(false, "Diese Lösung gibt es nicht mehr.");
        db.AlarmSolutions.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("check.solution.delete", Target(row), $"{row.Name}: {Short(row.Text)}", ct);
        return Answer(true, "Lösung gelöscht.");
    }

    private AuditTarget Target(AlarmSolutionEntity s) => db.NetworkDevices.Any(d => d.Id == s.DeviceId) ? new AuditTarget("network", s.Device) { Id = s.DeviceId, CustomerId = s.CustomerId } : db.M365Tenants.Any(t => t.Id == s.DeviceId) ? new AuditTarget("m365", s.Device) { Id = s.DeviceId, CustomerId = s.CustomerId } : AuditTarget.Device(s.DeviceId, s.Device);
    private static string Short(string text) => text.Length <= 200 ? text : text[..199] + "…";
}
