using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Library;
using Bastion.Server.Packages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Jobs;

/// <summary>Anlegen, ändern, starten und abbrechen.</summary>
public sealed partial class IndexModel
{
    private const int MaxHits = 60;
    /// <summary>Zuweisungen für Jobs, dazu die für alles.</summary>
    private static bool Fits(AssignmentTarget t) => t.Type is "job" or "all";
    private static JobInput Input(JobEntity j) => JobInput.Of(j);

    private async Task<Dictionary<Guid, JobDevice>> VisibleAsync(EffectiveAccess access, CancellationToken ct) => await JobBook.DevicesAsync(db, zones, UserAccess.FilterDevices(db.Agents, access, Permissions.JobsView), ct);

    // ---------- Formular ----------

    /// <summary>Was im Formular zur Auswahl steht.</summary>
    public async Task<IActionResult> OnGetChoicesAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var (targets, devices) = (access.HasGlobal(Permissions.JobsManageEdit) ? await TargetsAsync(access, ct) : null, await VisibleAsync(access, ct));
        return new JsonResult(new
        {
            ok = true, all = access.HasGlobal(Permissions.JobsManageEdit),
            kinds = JobKinds.All.Select(k => new { k.Key, k.Label, allowed = access.HasAny(k.Permission), needs = Permissions.LabelOf(k.Permission) }),
            blocks = Blocks.BlockCatalog.All.Select(b => new { b.Key, b.Label, b.Text, b.Group, b.Icon, b.Platforms, b.Disturbs, allowed = access.HasAny(b.Right), needs = Permissions.LabelOf(b.Right), ask = Blocks.BlockCatalog.Asking(b) }),
            targets = (targets?.Values ?? Enumerable.Empty<AssignmentTarget>()).Where(Fits).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => new { t.Id, name = new Raw(t.Name), t.Href, t.Active }),
            devices = devices.Values.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new { id = d.Id, name = new Raw(d.Name), customer = new Raw(d.CustomerName), site = new Raw(d.SiteName), d.Type, d.Platform, manage = access.Has(Permissions.JobsManageEdit, d.Customer) }),
            templates = JobRules.Templates.Select(t => new { t.Label, script = new Raw(t.Script), t.Seconds }), sources = JobRules.Sources.Select(s => new { s.Key, s.Label }),
            packageSources = PackageRules.Shown(extensions), holidays = JobHolidays.Modes.Select(m => new { m.Key, m.Label }), hasHolidays = settings.Holidays, secures = JobRules.Secures.Select(s => new { s.Key, s.Label }),
            defaults = new { bootDelay = settings.BootDelay, bootText = JobSettings.DelayText(settings.BootDelay), catchUp = settings.CatchUp, alarm = settings.Alarm, warnAlarm = settings.WarnAlarm },
        });
    }

    /// <summary>Dienste oder Programme aus dem Inventar, mit der Zahl der Geräte.</summary>
    /// <param name="what">services oder programs.</param>
    /// <param name="source">Nur bei Programmen: windows, winget, brew, apt, dnf, flatpak oder snap.</param>
    public async Task<IActionResult> OnGetFindAsync(string? what, string? source, string? q, [FromServices] PackageService packages, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.JobsView).Where(a => a.RemovalRequestedUtc == null);
        Dictionary<string, (string Label, string Under, int N)> found = new(StringComparer.OrdinalIgnoreCase);
        void Add(string key, string label, string under) => found[key] = found.TryGetValue(key, out var f) ? f with { N = f.N + 1 } : (label, under, 1);
        bool Hit(params string?[] texts) => (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => texts.Any(t => t?.Contains(w, StringComparison.CurrentCultureIgnoreCase) == true));
        if (what == "services")
        {
            foreach (var json in await agents.Where(a => a.ServicesJson != null).Select(a => a.ServicesJson!).ToListAsync(ct))
                foreach (var s in Read<List<ServiceDto>>(json)?.Where(s => s.Name.Length > 0 && Hit(s.Name, s.DisplayName)).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase) ?? [])
                    Add(s.Name, s.DisplayName.Length > 0 ? s.DisplayName : s.Name, s.Name);
        }
        else if (source is null or JobRules.Windows)
        {
            foreach (var json in await agents.Where(a => a.OsPlatform == JobRules.Windows && a.SoftwareJson != null).Select(a => a.SoftwareJson!).ToListAsync(ct))
                foreach (var s in Read<List<SoftwareDto>>(json)?.Where(s => s.CanUninstall && s.Name.Length > 0 && Hit(s.Name, s.Publisher)).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase) ?? [])
                    Add(s.Name, s.Name, s.Publisher ?? "");
        }
        else if (JobRules.Sources.Any(s => s.Key == source))
        {
            foreach (var stand in (await packages.StandsAsync(db, await agents.Select(a => a.Id).ToListAsync(ct), ct)).Values)
                foreach (var p in stand.Packages.Values.Where(p => p.Id.StartsWith(source + ":", StringComparison.OrdinalIgnoreCase) && Hit(p.Id, p.Name)).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
                    Add(p.Id, p.Name, PackageRules.Bare(p.Id));
        }
        else return Answer(false, "Diese Quelle gibt es nicht.");
        return new JsonResult(new { ok = true, total = found.Count, rows = found.OrderByDescending(f => f.Value.N).ThenBy(f => f.Value.Label, StringComparer.CurrentCultureIgnoreCase).Take(MaxHits).Select(f => new { key = new Raw(f.Key), label = new Raw(f.Value.Label), under = new Raw(f.Value.Under), devices = f.Value.N }) });
    }

    private static T? Read<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    /// <summary>Welche Geräte ein Job treffen würde und wann er liefe. Gespeichert wird nichts.</summary>
    public async Task<IActionResult> OnPostPreviewAsync([FromBody] JobInput input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.JobsManageEdit)) return Denied();
        var j = input.Job is { } id && service.Book.Jobs.TryGetValue(id, out var before) ? JsonSerializer.Deserialize<JobEntity>(JsonSerializer.Serialize(before))! : new JobEntity { Kind = input.Kind ?? "" };
        var problem = input.Apply(j, settings) ?? (JobKinds.IsScript(j.Kind) ? scripts.FillJob(j, null, false) : null);
        var known = (await AssignmentTargets.LoadAsync(db, ct)).Where(Fits).Select(t => t.Id).ToHashSet();
        j.Rules = access.HasGlobal(Permissions.JobsManageEdit) ? [.. j.Rules.Where(known.Contains)] : [];
        var v = new Viewer(access, await JobBook.BuildAsync(db, zones, [j], ct));
        var (hits, now) = (v.Of(j), time.GetUtcNow());
        List<long> next = [];
        var zone = hits.CountBy(d => d.Zone.Id).OrderByDescending(z => z.Value).Select(z => hits.First(d => d.Zone.Id == z.Key).Zone).FirstOrDefault() ?? TimeZoneInfo.Local;
        if (problem is null && JobPlan.Problem(j) is null && !j.FromBoot)
            for (var cursor = now; next.Count < 3 && JobPlan.Next(j, zone, cursor, null) is { } at; cursor = at) next.Add(Ms(at));
        return new JsonResult(new
        {
            ok = true, problem = problem ?? JobPlan.Problem(j), text = problem is null && JobPlan.Problem(j) is null ? JobPlan.Text(j) : null, next, zone = new Raw(zone.Id), zones = hits.Select(d => d.Zone.Id).Distinct().Count(), total = v.Book.Devices.Values.Count(v.Sees), unfit = v.Book.Unfit.GetValueOrDefault(j.Id),
            unfitText = v.Book.Unfit.GetValueOrDefault(j.Id) > 0 ? new[] { "windows", "macos", "linux" }.Select(p => JobRules.Unfit(j, JobRules.Options(j), p)).FirstOrDefault(x => x is not null) : null,
            devices = hits.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => new { id = d.Id, name = new Raw(d.Name), customer = new Raw(d.CustomerName), site = new Raw(d.SiteName), d.Type, online = tracker.IsConnected(d.Id) }),
            servers = hits.Count(d => AgentEntity.IsServerLike(d.Type)), disturbs = JobRules.Disturbs(j),
        });
    }

    // ---------- Speichern ----------

    /// <summary>Legt einen Job an oder ändert ihn. Was fehlt, bleibt beim Ändern, wie es ist.</summary>
    public async Task<IActionResult> OnPostSaveAsync([FromBody] JobInput input, CancellationToken ct)
    {
        var (v, now) = (await ViewerAsync(ct), time.GetUtcNow());
        var before = input.Job is { } id ? await db.Jobs.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        if (input.Job is not null && (before is null || !v.Sees(before))) return Answer(false, NoJob);
        if (before is not null && !v.Manages(before, Permissions.JobsManageEdit)) return Denied(Missing(before, Permissions.JobsManageEdit));
        var j = before ?? new JobEntity { Id = Guid.CreateVersion7(), CreatedUtc = now, CreatedBy = By, Alarm = settings.Alarm, WarnAlarm = settings.WarnAlarm, Repeat = JobPlan.Weekly, CatchUp = input.Kind == JobKinds.Power ? 0 : settings.CatchUp };
        var (old, plan, was) = (before is null ? null : Say(j), JsonSerializer.Serialize(JobTime.Of(j)), j.Enabled);
        var options = j.OptionsJson;
        if (input.Apply(j, settings) is { } wrong) return Answer(false, wrong);
        if (JobKinds.IsScript(j.Kind) && input.Options is not null && scripts.FillJob(j, options, true) is { } script) return Answer(false, script);
        if (JobRules.Problem(j) is { } why) return Answer(false, why);
        var targets = (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id);
        // Was es nicht mehr gibt, fällt beim nächsten Speichern heraus.
        if (before is not null) j.Rules.RemoveAll(r => !targets.ContainsKey(r) && db.Entry(j).Property(x => x.Rules).OriginalValue.Contains(r));
        if (j.Rules.Exists(r => !targets.TryGetValue(r, out var t) || !Fits(t))) return Answer(false, "Diese Zuweisung gibt es nicht, oder sie gehört nicht zu den Jobs.");
        var devices = await JobBook.DevicesAsync(db, zones, db.Agents.Where(a => j.Devices.Contains(a.Id)), ct);
        j.Devices.RemoveAll(d => !devices.ContainsKey(d));
        if (j.Enabled && j.Rules.Count == 0 && j.Devices.Count == 0) return Answer(false, JobRules.NoTarget);
        var wider = new Viewer(v.Access, new() { Devices = devices });
        if (devices.Values.Any(d => !wider.Sees(d)) || !wider.Manages(j, Permissions.JobsManageEdit)) return Denied(Missing(j, Permissions.JobsManageEdit));
        if (JobRules.OnlyOne(j) && JobRules.Unfit(j, JobRules.Options(j), devices[j.Devices[0]].Platform) is { } unfit) return Answer(false, unfit);
        var single = JobRules.OnlyOne(j);
        if ((await db.Jobs.AsNoTracking().Where(x => x.Id != j.Id && x.Name.ToLower() == j.Name.ToLower()).ToListAsync(ct)).Exists(x => JobRules.OnlyOne(x) == single && (!single || x.Devices[0] == j.Devices[0]))) return Answer(false, "Einen Job mit diesem Namen gibt es schon.");
        var moved = before is null || plan != JsonSerializer.Serialize(JobTime.Of(j));
        if (j is { Schedule: JobPlan.Once, Enabled: true } && (moved || !was) && (devices.Count > 0 ? devices.Values.Select(d => d.Zone) : [TimeZoneInfo.Local]).All(z => JobPlan.Next(j, z, now, null) is null)) return Answer(false, "Dieser Zeitpunkt liegt schon in der Vergangenheit.");
        if (moved || j.Enabled && !was) j.PlanUtc = now;
        if (j.Enabled) (j.CancelledUtc, j.CancelledBy) = (null, null);
        (j.UpdatedUtc, j.UpdatedBy, j.UserId) = (now, By, userAccess.UserId);
        if (before is null) db.Jobs.Add(j);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("job.save", Target(j, devices), old is null ? $"angelegt, {Say(j)}" : old == Say(j) ? "Einzelheiten geändert" : $"vorher {old}, jetzt {Say(j)}", ct);
        await service.ChangedAsync(db);
        return Answer(true, before is null ? "Job angelegt." : "Job gespeichert.", j.Id);
    }

    private static string Say(JobEntity j) => $"„{j.Name}“: {JobRules.What(j)}, {JobPlan.Text(j)}, {(j.Enabled ? "aktiv" : "ausgeschaltet")}, {(j.Rules.Count == 1 ? "1 Zuweisung" : $"{j.Rules.Count} Zuweisungen")}, {(j.Devices.Count == 1 ? "1 einzelnes Gerät" : $"{j.Devices.Count} einzelne Geräte")}";

    /// <summary>Ein Job nur für ein Gerät steht im Activity Feed bei diesem Gerät.</summary>
    private static AuditTarget Target(JobEntity j, IReadOnlyDictionary<Guid, JobDevice> devices) => JobRules.OnlyOne(j) && devices.TryGetValue(j.Devices[0], out var d) ? AuditTarget.Device(d.Id, d.Name, d.Site) : new("job", j.Name) { Id = j.Id };

    private async Task<(List<JobEntity> Jobs, JsonResult? Denied)> PickAsync(Viewer v, string? list, string right, CancellationToken ct)
    {
        var ids = Ids(list);
        var found = (await db.Jobs.Where(j => ids.Contains(j.Id)).ToListAsync(ct)).Where(v.Sees).OrderBy(j => ids.IndexOf(j.Id)).ToList();
        if (found.Count == 0) return ([], Answer(false, NoJob));
        return (found, found.Find(j => !v.Manages(j, right)) is { } no ? Denied(Missing(no, right)) : null);
    }

    /// <summary>Schaltet Jobs ein oder aus, immer für alle ihre Geräte. Ausgeschaltet laufen sie nicht nach Plan, von Hand geht es weiter.</summary>
    /// <param name="jobs">Ein oder mehrere Jobs.</param>
    public async Task<IActionResult> OnPostToggleAsync(string? jobs, bool on, CancellationToken ct)
    {
        var (v, now) = (await ViewerAsync(ct), time.GetUtcNow());
        var (list, denied) = await PickAsync(v, jobs, Permissions.JobsManageSwitch, ct);
        if (denied is not null) return denied;
        list.RemoveAll(j => j.Enabled == on);
        // Ein übernommener Job hat noch kein Ziel, und sein Skript ist vielleicht noch nicht freigegeben.
        if (on)
            foreach (var j in list)
                if ((j.Rules.Count == 0 && j.Devices.Count == 0 ? JobRules.NoTarget : JobKinds.IsScript(j.Kind) ? Library.ScriptIndex.Unusable(scripts.Find(JobRules.Options(j).Runs), check: false) : null) is { } why) return Answer(false, list.Count > 1 ? $"„{j.Name}“: {why}" : why);
        foreach (var j in list)
        {
            (j.Enabled, j.UpdatedUtc, j.UpdatedBy) = (on, now, By);
            // Termine aus der Zeit, in der er aus war, zählen nicht.
            if (on) (j.PlanUtc, j.CancelledUtc, j.CancelledBy) = (now, null, null);
        }
        await db.SaveChangesAsync(ct);
        foreach (var j in list) await audit.WriteAsync("job.toggle", Target(j, v.Book.Devices), $"„{j.Name}“ {(on ? "eingeschaltet" : "ausgeschaltet")}", ct);
        await service.ChangedAsync(db);
        return Answer(true, list.Count > 1 ? $"{list.Count} Jobs {(on ? "eingeschaltet" : "ausgeschaltet")}." : on ? "Job eingeschaltet." : "Job ausgeschaltet.");
    }

    /// <summary>Löscht Jobs samt ihrem Verlauf auf allen Geräten.</summary>
    /// <param name="jobs">Ein oder mehrere Jobs.</param>
    public async Task<IActionResult> OnPostDeleteAsync(string? jobs, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        var (list, denied) = await PickAsync(v, jobs, Permissions.JobsManageDelete, ct);
        if (denied is not null) return denied;
        foreach (var j in list) await StopAsync(j, ct);
        db.Jobs.RemoveRange(list);
        await db.SaveChangesAsync(ct);
        foreach (var j in list) await audit.WriteAsync("job.delete", Target(j, v.Book.Devices), Say(j), ct);
        await service.ChangedAsync(db);
        return Answer(true, list.Count == 1 ? "Job gelöscht." : $"{list.Count} Jobs gelöscht.");
    }

    /// <summary>Bricht ab, was noch wartet. Was schon läuft, läuft zu Ende.</summary>
    /// <returns>Läufe, die sich nicht mehr abbrechen ließen.</returns>
    private async Task<int> StopAsync(JobEntity j, CancellationToken ct, IReadOnlyCollection<Guid>? only = null)
    {
        var left = 0;
        foreach (var run in await db.JobRuns.Where(r => r.JobId == j.Id && (r.State == JobRunEntity.Waiting || r.State == JobRunEntity.Running)).ToListAsync(ct))
            if ((only is null || only.Contains(run.AgentId)) && await service.CancelAsync(db, run, By, ct) is not null) left++;
        return left;
    }

    // ---------- Ausführen ----------

    /// <summary>Startet Jobs sofort. Der Zeitplan bleibt, wie er ist.</summary>
    /// <param name="jobs">Ein oder mehrere Jobs.</param>
    /// <param name="devices">Nur auf diesen Geräten, leer = auf allen.</param>
    /// <param name="outside">Auch auf den genannten Geräten, die nicht zum Job gehören, ein einziges Mal (ab 0.111.0, für Workflows).</param>
    public async Task<IActionResult> OnPostRunAsync(string? jobs, string? devices, CancellationToken ct, bool outside = false)
    {
        var (v, only) = (await ViewerAsync(ct), Ids(devices));
        var (ids, started, running, offline) = (Ids(jobs), 0, 0, 0);
        var list = v.Book.Jobs.Values.Where(j => ids.Contains(j.Id) && v.Sees(j)).ToList();
        if (list.Count == 0) return Answer(false, NoJob);
        foreach (var j in list)
        {
            var hits = outside && only.Count > 0 ? [.. only.Select(id => v.Book.Devices.GetValueOrDefault(id)).OfType<JobDevice>().Where(v.Sees)] : v.Of(j).Where(d => only.Count == 0 || only.Contains(d.Id)).ToList();
            var may = hits.Where(d => v.Runs(j, d)).ToList();
            if (may.Count == 0 && hits.Count > 0) return Denied($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsRunStart)}“ oder „{Permissions.LabelOf(JobKinds.RightOf(j) ?? Permissions.JobsRunStart)}“.");
            if (may.Count == 0) { if (list.Count == 1) return Answer(false, only.Count > 0 ? "Zu diesem Job gehört keins der gewählten Geräte." : "Der Job trifft gerade kein Gerät."); continue; }
            var (n, busy) = await service.QueueAsync(db, j, [.. may.Select(d => d.Id)], By, ct);
            (started, running, offline) = (started + n, running + busy, offline + may.Count(d => !tracker.IsConnected(d.Id)));
            if (n > 0) await audit.WriteAsync("job.run", may.Count == 1 ? AuditTarget.Device(may[0].Id, may[0].Name, may[0].Site) : Target(j, v.Book.Devices), $"„{j.Name}“ von Hand gestartet, {(n == 1 ? "1 Gerät" : $"{n} Geräte")}", ct);
        }
        if (started > 0) await service.RunAsync(CancellationToken.None);
        if (started == 0) return Answer(false, running > 0 ? list.Count > 1 ? "Die Jobs laufen dort gerade schon." : "Der Job läuft dort gerade schon." : "Die Jobs treffen gerade kein Gerät.");
        var said = list.Count > 1 ? started == 1 ? "1 Lauf gestartet." : $"{started} Läufe gestartet." : started == 1 ? "Auf 1 Gerät gestartet." : $"Auf {started} Geräten gestartet.";
        return Answer(true, said + (running > 0 ? $" {running} laufen schon." : "") + (offline > 0 ? $" Offline sind {offline}, dort geht es los, sobald sie wieder da sind." : ""));
    }

    /// <summary>Bricht einen Lauf ab, der noch nicht begonnen hat oder auf eine Antwort wartet.</summary>
    public async Task<IActionResult> OnPostCancelRunAsync(Guid run, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        if (await FindAsync(v, run, true, ct) is not { } f) return Answer(false, NoRun);
        if (!v.Access.Has(Permissions.JobsRunCancel, f.Device.Customer)) return Denied($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsRunCancel)}“.");
        if (await service.CancelAsync(db, f.Run, By, ct) is { } why) return Answer(false, why);
        await audit.WriteAsync("job.cancel", AuditTarget.Device(f.Device.Id, f.Device.Name, f.Device.Site), $"Lauf von „{f.Job.Name}“", ct);
        return Answer(true, "Lauf abgebrochen.");
    }

    /// <summary>Löscht Läufe eines Geräts aus dem Verlauf (ab 0.113.0), auf Wunsch auch die Läufe von Skripten ohne Job. Der Zeitplan und das Protokoll bleiben, wie sie sind.</summary>
    /// <param name="runs">Läufe von Jobs, leer = keine.</param>
    /// <param name="scripts">Läufe von Skripten ohne Job, leer = keine.</param>
    /// <param name="all">jobs, scripts oder both: alles davon auf diesem Gerät.</param>
    public async Task<IActionResult> OnPostForgetAsync(Guid device, string? runs, string? scripts, string? all, CancellationToken ct)
    {
        var v = await ViewerAsync(ct);
        if (all is not (null or "" or "jobs" or "scripts" or "both")) return Answer(false, "Diese Angabe gibt es nicht.");
        var d = await db.Agents.AsNoTracking().Where(a => a.Id == device).Select(a => new { a.Id, a.Hostname, Site = a.Site!.Name, Customer = (Guid?)a.Site!.CustomerId, CustomerName = a.Site!.Customer!.Name }).FirstOrDefaultAsync(ct);
        if (d is null || !v.Access.Has(Permissions.JobsView, d.Customer)) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        if (!v.Access.Has(Permissions.JobsManageHistory, d.Customer)) return Denied($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsManageHistory)}“.");
        var (jobs, own) = (Ids(runs), Ids(scripts));
        var count = all is "jobs" or "both" ? await service.ForgetRunsAsync(db, device, null, By, ct) : jobs.Count > 0 ? await service.ForgetRunsAsync(db, device, jobs, By, ct) : 0;
        if ((all is "scripts" or "both" || own.Count > 0) && v.Access.Has(Permissions.LibraryView, d.Customer))
        {
            var whole = all is "scripts" or "both";
            var lost = time.GetUtcNow().AddDays(-1);
            // Läufe von Checks und Vorgaben gehören dorthin. Was noch läuft, bleibt.
            count += await db.ScriptRuns.Where(r => r.AgentId == device && (whole || own.Contains(r.Id)) && r.Occasion != ScriptRunEntity.ByCheck && r.Occasion != ScriptRunEntity.ByBaseline && (r.FinishedUtc != null || r.StartedUtc < lost)).ExecuteDeleteAsync(ct);
        }
        if (count == 0) return Answer(false, "Hier gibt es nichts zu löschen. Was noch läuft, bleibt stehen.");
        await audit.WriteAsync("job.history", AuditTarget.Device(d.Id, d.Hostname), count == 1 ? "1 Lauf" : $"{count} Läufe", ct);
        return Answer(true, count == 1 ? "1 Lauf gelöscht." : $"{count} Läufe gelöscht.");
    }

    /// <summary>„Abbrechen“ am Gerät: Ein Job nur für dieses Gerät läuft nicht mehr, auch kein weiterer Termin. Er bleibt mit seinem Verlauf stehen.</summary>
    public async Task<IActionResult> OnPostCancelAsync(Guid job, CancellationToken ct)
    {
        var (v, now) = (await ViewerAsync(ct), time.GetUtcNow());
        if (await db.Jobs.FirstOrDefaultAsync(x => x.Id == job, ct) is not { } j || !v.Sees(j)) return Answer(false, NoJob);
        if (!v.Manages(j, Permissions.JobsManageSwitch)) return Denied(Missing(j, Permissions.JobsManageSwitch));
        if (!JobRules.OnlyOne(j)) return Answer(false, "Dieser Job läuft auf mehreren Geräten. Schalte ihn auf der Seite „Jobs“ aus.");
        if (!j.Enabled && j.CancelledUtc is not null) return Answer(false, "Der Job ist schon abgebrochen.");
        var left = await StopAsync(j, ct);
        (j.Enabled, j.CancelledUtc, j.CancelledBy, j.UpdatedUtc, j.UpdatedBy) = (false, now, By, now, By);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("job.cancel", Target(j, v.Book.Devices), $"„{j.Name}“, {JobPlan.Text(j)}", ct);
        await service.ChangedAsync(db);
        return Answer(true, left > 0 ? "Job abgebrochen. Der laufende Durchgang geht noch zu Ende." : "Job abgebrochen.");
    }

    /// <summary>„Erledigt“: Jemand hat sich um den Fehler gekümmert. Der Lauf bleibt fehlgeschlagen, der Alarm wird geschlossen.</summary>
    /// <param name="items">„Job:Gerät“, mehrere mit Komma getrennt.</param>
    /// <param name="run">Dieser Lauf, leer = der letzte Fehler. Nur mit einem einzelnen Eintrag.</param>
    /// <param name="older">Auch die älteren Fehler dieses Jobs auf diesem Gerät.</param>
    public async Task<IActionResult> OnPostAcknowledgeAsync(string? items, Guid? run, bool older, string? note, CancellationToken ct)
    {
        var (v, pairs, n) = (await ViewerAsync(ct), Pairs(items), 0);
        if (pairs.Count == 0) return Answer(false, NoRun);
        foreach (var (job, device) in pairs)
        {
            if (!v.Book.Jobs.TryGetValue(job, out var j) || !v.Book.Devices.TryGetValue(device, out var d) || !v.Sees(d)) continue;
            if (!v.Access.Has(Permissions.JobsRunConfirm, d.Customer)) return Denied($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.JobsRunConfirm)}“.");
            var done = await service.AcknowledgeAsync(db, job, device, pairs.Count == 1 ? run : null, older, note, By, ct);
            if (done > 0) await audit.WriteAsync("job.ack", AuditTarget.Device(d.Id, d.Name, d.Site), $"„{j.Name}“, {(done == 1 ? "1 Fehler" : $"{done} Fehler")}{(string.IsNullOrWhiteSpace(note) ? "" : $": {note.Trim()}")}", ct);
            n += done;
        }
        return n == 0 ? Answer(false, "Hier gibt es keinen offenen Fehler mehr.") : Answer(true, n == 1 ? "Als erledigt markiert." : $"{n} Fehler als erledigt markiert.");
    }

    private static List<(Guid Job, Guid Device)> Pairs(string? items)
        => [.. (items ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(i => i.Split(':')).Where(i => i.Length == 2 && Guid.TryParse(i[0], out _) && Guid.TryParse(i[1], out _)).Select(i => (Guid.Parse(i[0]), Guid.Parse(i[1]))).Distinct().Take(1000)];
}
