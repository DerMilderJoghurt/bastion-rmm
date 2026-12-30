using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Jobs;

/// <summary>Der Reiter „Neustarts“ und unter „Alarme“ der Reiter „Jobs“.</summary>
public sealed partial class IndexModel
{
    private static bool IsRestart(JobEntity j) => j.Kind == JobKinds.Power && JobRules.Options(j).Op != JobRules.Shutdown;

    /// <summary>Alle Geräte mit ihrer Betriebszeit, ob sie neu starten müssen und wann ein Job das tut.</summary>
    public async Task<IActionResult> OnGetRestartsAsync(CancellationToken ct)
    {
        var (v, now) = (await ViewerAsync(ct), time.GetUtcNow());
        var devices = await VisibleAsync(v.Access, ct);
        var health = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), v.Access, Permissions.JobsView).Where(a => a.HealthJson != null).Select(a => new { a.Id, a.HealthJson }).ToDictionaryAsync(a => a.Id, a => HealthStore.Parse(a.HealthJson), ct);
        var asked = (await db.JobRuns.AsNoTracking().Where(r => r.State == JobRunEntity.Waiting || r.State == JobRunEntity.Running).Select(Line).ToListAsync(ct)).Where(r => v.Book.Jobs.TryGetValue(r.Job, out var j) && IsRestart(j)).GroupBy(r => r.Device).ToDictionary(g => g.Key, g => g.First());
        var tags = await TagsAsync(devices.Keys, ct);
        var restarts = v.Book.Jobs.Values.Where(j => j.Enabled && IsRestart(j)).ToList();
        return new JsonResult(new
        {
            ok = true, rows = devices.Values.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d =>
            {
                var planned = restarts.Where(j => v.Book.Of(j.Id).ContainsKey(d.Id)).Select(j => (Job: j, At: JobPlan.Next(j, d.Zone, now, d.Boot))).Where(x => x.At is not null).OrderBy(x => x.At).ToList();
                var (mine, open) = (health.GetValueOrDefault(d.Id), asked.GetValueOrDefault(d.Id));
                return new
                {
                    id = d.Id, name = new Raw(d.Name), customer = new Raw(d.CustomerName), site = new Raw(d.SiteName), d.Type, d.Platform, online = tracker.IsConnected(d.Id), zone = new Raw(d.Zone.Id), boot = Ms(d.Boot), lastSeen = Ms(d.LastSeen), tags = tags.Of(d), customerTags = tags.OfCustomer(d),
                    needed = reboots.Pending(mine) == true, reasons = reboots.Counting(mine).Select(RebootRules.LabelOf), power = v.Access.Has(Permissions.DevicesPowerSchedule, d.Customer) && v.Access.Has(Permissions.JobsManageRestarts, d.Customer),
                    maintain = v.Access.Has(Permissions.DevicesMaintenanceSwitch, d.Customer), run = v.Access.Has(Permissions.JobsRunStart, d.Customer), fetch = v.Access.Has(Permissions.DevicesInventoryLive, d.Customer),
                    planned = planned.Select(p => new { at = Ms(p.At), job = p.Job.Id, name = new Raw(p.Job.Name), once = p.Job.Schedule == JobPlan.Once && p.Job.Rules.Count == 0 }), open = open is null ? null : new { open.Id, open.Job, state = open.State, message = Words(open, now) },
                };
            }),
        });
    }

    /// <summary>Plant einen Neustart als einmaligen Job, sofort oder zu einem Zeitpunkt.</summary>
    /// <param name="devices">Ein oder mehrere Geräte.</param>
    /// <param name="at">Ortszeit des Geräts, leer = sofort.</param>
    /// <param name="users">Angemeldete Benutzer: ask, warn oder skip.</param>
    /// <param name="warn">Vorwarnzeit in Minuten.</param>
    /// <param name="asks">Nur mit ask: So oft darf der Benutzer verschieben.</param>
    /// <param name="catchUp">Einen verpassten Neustart bis zu so viele Minuten später nachholen, 0 = nicht.</param>
    public async Task<IActionResult> OnPostPlanRestartAsync(string? devices, DateTime? at, string? users, int? warn, int? asks, bool? force, int? catchUp, CancellationToken ct)
    {
        var (access, now, ids) = (await userAccess.GetAsync(ct), time.GetUtcNow(), Ids(devices));
        var found = await JobBook.DevicesAsync(db, zones, UserAccess.FilterDevices(db.Agents, access, Permissions.JobsView).Where(a => ids.Contains(a.Id)), ct);
        if (found.Count == 0) return Answer(false, "Bitte mindestens ein Gerät wählen.");
        if (found.Values.Any(d => !access.Has(Permissions.JobsManageRestarts, d.Customer) || !access.Has(Permissions.DevicesPowerSchedule, d.Customer))) return Denied($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsManageRestarts)}“ oder „{Permissions.LabelOf(Permissions.DevicesPowerSchedule)}“.");
        var when = at is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : (DateTime?)null;
        var name = when is { } w ? $"Neustart am {w:dd.MM.yyyy} um {w:HH:mm} Uhr" : $"Neustart sofort, {TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local):dd.MM.yyyy HH:mm}";
        var j = new JobEntity
        {
            Id = Guid.CreateVersion7(), Kind = JobKinds.Power, Devices = [.. found.Keys], Schedule = when is null ? JobPlan.None : JobPlan.Once, OnceAt = when, CatchUp = when is null ? 0 : catchUp ?? 0, Alarm = settings.Alarm, WarnAlarm = settings.WarnAlarm,
            OptionsJson = JobRules.ToJson(JobRules.Clean(JobKinds.Power, new() { Op = JobRules.Restart, Users = users, Warn = warn, Asks = asks, Force = force })), PlanUtc = now, CreatedUtc = now, CreatedBy = By, UpdatedUtc = now, UpdatedBy = By, UserId = userAccess.UserId,
        };
        // Der Name steht allein in der Liste, deshalb gibt es ihn nur einmal.
        var taken = (await db.Jobs.AsNoTracking().Where(x => x.Name.StartsWith(name)).Select(x => x.Name).ToListAsync(ct)).ToHashSet();
        j.Name = Enumerable.Range(1, taken.Count + 1).Select(n => n == 1 ? name : $"{name} ({n})").First(n => !taken.Contains(n));
        if (JobRules.Problem(j) is { } why) return Answer(false, why);
        if (when is not null && found.Values.All(d => JobPlan.Next(j, d.Zone, now, null) is null)) return Answer(false, "Dieser Zeitpunkt liegt schon in der Vergangenheit.");
        db.Jobs.Add(j);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("job.save", Target(j, found), $"angelegt, {Say(j)}", ct);
        await service.ChangedAsync(db);
        if (when is null) await service.QueueAsync(db, j, [.. found.Keys], By, ct);
        return Answer(true, found.Count == 1 ? when is null ? "Neustart beauftragt." : "Neustart geplant." : when is null ? $"Neustart auf {found.Count} Geräten beauftragt." : $"Neustart auf {found.Count} Geräten geplant.", j.Id);
    }

    /// <summary>Sagt einzelne Neustarts ab, die jemand geplant hat oder die gerade auf eine Antwort warten. Neustarts aus wiederkehrenden Jobs bleiben, die ändert man am Job.</summary>
    /// <param name="devices">Ein oder mehrere Geräte.</param>
    public async Task<IActionResult> OnPostCancelRestartAsync(string? devices, CancellationToken ct)
    {
        var (v, now, ids, n, stay) = (await ViewerAsync(ct), time.GetUtcNow(), Ids(devices), new HashSet<Guid>(), new HashSet<Guid>());
        foreach (var j in (await db.Jobs.ToListAsync(ct)).Where(j => j.Enabled && IsRestart(j)))
        {
            var hits = v.Of(j).Where(d => ids.Contains(d.Id)).ToList();
            if (hits.Count == 0) continue;
            var may = hits.Where(d => v.Access.Has(Permissions.JobsManageRestarts, d.Customer) && v.Access.Has(Permissions.DevicesPowerSchedule, d.Customer)).ToList();
            if (may.Count == 0) return Denied($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsManageRestarts)}“ oder „{Permissions.LabelOf(Permissions.DevicesPowerSchedule)}“.");
            var open = await db.JobRuns.Where(r => r.JobId == j.Id && (r.State == JobRunEntity.Waiting || r.State == JobRunEntity.Running)).ToListAsync(ct);
            foreach (var run in open.Where(r => may.Exists(d => d.Id == r.AgentId))) if (await service.CancelAsync(db, run, By, ct) is null) n.Add(run.AgentId);
            if (j.Rules.Count > 0 || j.Schedule is not JobPlan.Once) { stay.UnionWith(may.Where(d => JobPlan.Next(j, d.Zone, now, d.Boot) is not null).Select(d => d.Id)); continue; }
            var gone = may.Where(d => JobPlan.Next(j, d.Zone, now, null) is not null).Select(d => d.Id).ToList();
            if (gone.Count == 0) continue;
            n.UnionWith(gone);
            // Der letzte bleibt stehen, damit man in der Liste noch sieht, was abgesagt wurde.
            if (j.Devices.All(gone.Contains)) (j.Enabled, j.CancelledUtc, j.CancelledBy) = (false, now, By); else j.Devices = [.. j.Devices.Where(d => !gone.Contains(d))];
            (j.UpdatedUtc, j.UpdatedBy) = (now, By);
        }
        await db.SaveChangesAsync(ct);
        foreach (var id in n) await audit.WriteAsync("job.cancel", AuditTarget.Device(id, v.Book.Devices[id].Name, v.Book.Devices[id].Site), "Geplanter Neustart", ct);
        await service.ChangedAsync(db);
        if (n.Count == 0) return Answer(false, stay.Count > 0 ? "Dieser Neustart kommt aus einem wiederkehrenden Job. Ändere oder schalte den Job aus." : "Hier ist kein Neustart geplant.");
        return Answer(true, (n.Count == 1 ? "Geplanter Neustart abgesagt." : $"{n.Count} geplante Neustarts abgesagt.") + (stay.Count > 0 ? " Neustarts aus wiederkehrenden Jobs bleiben." : ""));
    }

    // ---------- Alarme ----------

    private sealed record DeviceTags(Dictionary<Guid, List<string>> Own, ILookup<Guid, string> Inherited, Dictionary<Guid, string[]> Customers)
    {
        public IEnumerable<Raw> Of(JobDevice d) => TagInheritance.Join(Own.GetValueOrDefault(d.Id), Inherited[d.Id]).Select(t => new Raw(t));
        public IEnumerable<Raw> OfCustomer(JobDevice d) => (d.Customer is { } c ? Customers.GetValueOrDefault(c) : null)?.Select(t => new Raw(t)) ?? [];
    }

    /// <summary>Eigene und geerbte Tags dieser Geräte und die Tags aller Kunden.</summary>
    private async Task<DeviceTags> TagsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var own = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.Tags }).ToDictionaryAsync(a => a.Id, a => a.Tags, ct);
        var inherited = await TagInheritance.LoadAsync(db, "device", ids, ct);
        var customers = await db.Customers.AsNoTracking().Select(c => new { c.Id, c.Tags }).ToDictionaryAsync(c => c.Id, c => c.Tags, ct);
        return new(own, inherited.SelectMany(g => g.Select(t => (g.Key, t.Name))).ToLookup(x => x.Key, x => x.Name), customers);
    }

    /// <summary>Je Job und Gerät der letzte Lauf und, ob dazu ein Alarm offen ist.</summary>
    public async Task<IActionResult> OnGetAlarmsAsync(CancellationToken ct)
    {
        var (v, now) = (await ViewerAsync(ct), time.GetUtcNow());
        var last = (await LastAsync(null, null, ct)).Values.Where(r => v.Sees(r.Device) && v.Book.Jobs.ContainsKey(r.Job) && v.Book.Of(r.Job).ContainsKey(r.Device)).ToList();
        var alarms = await db.JobAlarms.AsNoTracking().Where(a => a.EndedUtc == null).ToDictionaryAsync(a => (a.JobId, a.AgentId), ct);
        var since = now.AddDays(-30);
        var often = await db.JobRuns.AsNoTracking().Where(r => r.State == JobRunEntity.Failed && r.CreatedUtc >= since).GroupBy(r => new { r.JobId, r.AgentId }).Select(g => new { g.Key.JobId, g.Key.AgentId, N = g.Count() }).ToDictionaryAsync(g => (g.JobId, g.AgentId), g => g.N, ct);
        var tags = await TagsAsync([.. last.Select(r => r.Device).Distinct()], ct);
        var solved = await Checks.AlarmSolutions.KnownAsync(db, c => v.Access.Has(Permissions.JobsView, c), ct);
        return new JsonResult(new
        {
            ok = true, rows = last.Select(r =>
            {
                var (j, d, alarm) = (v.Book.Jobs[r.Job], v.Book.Devices[r.Device], alarms.GetValueOrDefault((r.Job, r.Device)));
                return new
                {
                    run = Shown(v, r, now), act = v.Access.Has(Permissions.JobsRunConfirm, d.Customer), d.Type, online = tracker.IsConnected(d.Id), enabled = j.Enabled, repeating = JobPlan.Repeating(j), next = NextOf(j, [d], Ran([r])), times = often.GetValueOrDefault((r.Job, r.Device)),
                    tags = tags.Of(d), customerTags = tags.OfCustomer(d), solved = alarm is not null && solved(new(null, r.Job, Checks.AlarmSolutions.Job, j.Name, r.Device)),
                    alarm = alarm is null ? null : new
                    {
                        alarm.Id, alarm.Level, since = Ms(alarm.StartedUtc), state = !alarm.Handled(now) ? "open" : alarm.SnoozeUntilUtc is null ? "ack" : "snoozed", by = alarm.Handled(now) ? new Raw(alarm.HandledBy ?? "") : null, note = alarm.Handled(now) && alarm.HandledNote is { } note ? new Raw(note) : null,
                        until = alarm.Handled(now) ? Ms(alarm.SnoozeUntilUtc) : null,
                    },
                };
            }),
        });
    }

    private async Task<IActionResult> HandleAsync(string? items, string action, Action<JobAlarmEntity> change, string details, Func<int, string> done, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        var pairs = Pairs(items).ToHashSet();
        var devices = pairs.Select(p => p.Device).ToList();
        var alarms = (await db.JobAlarms.Where(a => a.EndedUtc == null && devices.Contains(a.AgentId)).ToListAsync(ct)).Where(a => pairs.Contains((a.JobId, a.AgentId)) && v.Sees(a.AgentId) && v.Book.Jobs.ContainsKey(a.JobId)).ToList();
        if (alarms.Count == 0) return Answer(false, "Der Alarm ist inzwischen vorbei.");
        if (alarms.Exists(a => !v.Access.Has(Permissions.JobsRunConfirm, v.Book.Devices[a.AgentId].Customer))) return Denied($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsRunConfirm)}“.");
        foreach (var alarm in alarms) change(alarm);
        await db.SaveChangesAsync(ct);
        foreach (var g in alarms.GroupBy(a => a.AgentId)) await audit.WriteAsync(action, AuditTarget.Device(g.Key, v.Book.Devices[g.Key].Name, v.Book.Devices[g.Key].Site), string.Join(", ", g.Select(a => $"„{v.Book.Jobs[a.JobId].Name}“")) + details, ct);
        return Answer(true, done(alarms.Count));
    }

    private static string? Note(string? note) => Validation.Clean(note, 500) is { Length: > 0 } text ? text : null;

    /// <summary>Bestätigt Alarme von Jobs, sie zählen dann nicht mehr mit.</summary>
    /// <param name="items">„Job:Gerät“, mehrere mit Komma getrennt.</param>
    public Task<IActionResult> OnPostConfirmAsync(string? items, string? note, CancellationToken ct)
    {
        var (text, now, by) = (Note(note), time.GetUtcNow(), By);
        return HandleAsync(items, "job.confirmed", a => (a.HandledUtc, a.HandledBy, a.HandledNote, a.SnoozeUntilUtc) = (now, by, text, null), text is null ? "" : $": {text}", n => n == 1 ? "Alarm bestätigt." : $"{n} Alarme bestätigt.", ct);
    }

    /// <summary>Stellt Alarme von Jobs zurück, danach sind sie wieder offen.</summary>
    /// <param name="items">„Job:Gerät“, mehrere mit Komma getrennt.</param>
    /// <param name="until">Zeitpunkt mit Zeitzone.</param>
    public async Task<IActionResult> OnPostSnoozeAsync(string? items, string? note, DateTimeOffset? until, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (until?.ToUniversalTime() is not { } end || end <= now) return Answer(false, "Der Zeitpunkt muss in der Zukunft liegen.");
        if (end > now.AddYears(1)) return Answer(false, "Zurückstellen geht höchstens für ein Jahr.");
        var (text, by) = (Note(note), By);
        var words = TimeZoneInfo.ConvertTime(end, TimeZoneInfo.Local).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        return await HandleAsync(items, "job.snooze", a => (a.HandledUtc, a.HandledBy, a.HandledNote, a.SnoozeUntilUtc) = (now, by, text, end), $", bis {words}{(text is null ? "" : $": {text}")}", n => n == 1 ? "Alarm zurückgestellt." : $"{n} Alarme zurückgestellt.", ct);
    }

    /// <summary>Öffnet bestätigte oder zurückgestellte Alarme wieder.</summary>
    /// <param name="items">„Job:Gerät“, mehrere mit Komma getrennt.</param>
    public Task<IActionResult> OnPostReopenAsync(string? items, CancellationToken ct) => HandleAsync(items, "job.reopen", a => a.Reopen(), "", n => n == 1 ? "Der Alarm ist wieder offen." : $"{n} Alarme sind wieder offen.", ct);
}
