using System.Text;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Sharing;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Jobs.IndexModel.Raw;

namespace Bastion.Server.Pages.Workflows;

/// <summary>Workflows (ab 0.111.0): Liste, Läufe, Bausteine und Auswertung. Gezeichnet wird alles in workflows.js. Freigaben und das Einschalten ungeprüfter Workflows gehen nur hier, nie über API oder MCP.</summary>
[RequirePermission(Permissions.WorkflowsView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, WorkflowStore store, WorkflowEngine engine, WorkflowSettings settings, AgentConnectionTracker tracker, AuditLog audit, TimeProvider time) : PageModel
{
    public static readonly IReadOnlyList<(string Key, string Label, string Icon)> Tabs =
    [
        ("workflows", "Workflows", "M4 4h6v6H4zM14 14h6v6h-6zM7 10v4a3 3 0 0 0 3 3h4"),
        ("runs", "Läufe", "M12 21a9 9 0 1 0-8.500-6M3 20v-5h5M12 8v5l3 2"),
        ("blocks", "Bausteine", "M12 3l8 4.500v9L12 21l-8-4.500v-9zM4 7.500l8 4.500 8-4.500M12 12v9"),
        ("stats", "Auswertung", "M4 20V10M10 20V4M16 20v-7M22 20H2"),
    ];
    private const int MostRuns = 500;

    public string Tab { get; private set; } = "workflows";
    public WorkflowSettings.StopInfo? Stopped => settings.Stopped;
    public int Waiting { get; private set; }

    public async Task OnGetAsync(string? tab, CancellationToken ct)
    {
        if (Tabs.Any(t => t.Key == tab)) Tab = tab!;
        Waiting = await Seen(await userAccess.GetAsync(ct)).CountAsync(r => r.State == WorkflowRunEntity.Approval, ct);
    }

    internal static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    internal static JsonResult Denied(string right) => new(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };
    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasAny(right);
    internal static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
    internal static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();
    internal static List<Guid> Ids(string? list) => [.. (list ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var id) ? id : default).Where(id => id != default).Distinct()];
    private static Raw Say(string text) => new(text);
    internal static AuditTarget Target(Guid? id, string name) => new("Workflow", name) { Id = id };
    private string By => userAccess.UserName;

    /// <summary>Läufe an Geräten, die der Benutzer sehen darf. Läufe ohne Gerät sieht jeder mit dem Recht auf Workflows.</summary>
    private IQueryable<WorkflowRunEntity> Seen(EffectiveAccess access) => Seen(db, access);
    internal static IQueryable<WorkflowRunEntity> Seen(BastionDbContext db, EffectiveAccess access)
    {
        var customers = access.CustomerIds(Permissions.DevicesView);
        var runs = customers is null ? db.WorkflowRuns.AsNoTracking() : db.WorkflowRuns.AsNoTracking().Where(r => r.DeviceId == null && r.CustomerId == null || r.CustomerId != null && (r.Cloud || customers.Contains(r.CustomerId.Value)));
        // Läufe zu einem Microsoft 365 zeigen dessen Alarme, dafür zählt dessen Recht.
        return access.CustomerIds(Permissions.M365View) is { } clouds ? runs.Where(r => !r.Cloud || r.CustomerId != null && clouds.Contains(r.CustomerId.Value)) : runs;
    }

    // ---------- Liste ----------

    public async Task<IActionResult> OnGetListAsync(string? kind, CancellationToken ct)
    {
        var want = kind == WorkflowEntity.Block ? WorkflowEntity.Block : WorkflowEntity.Whole;
        var words = await WorkflowWords.LoadAsync(db, ct);
        var all = await db.Workflows.AsNoTracking().OrderBy(w => w.Name).ToListAsync(ct);
        var parsed = all.ToDictionary(w => w.Id, w => WorkflowDefinition.Parse(w.DefinitionJson));
        var seen = Seen(await userAccess.GetAsync(ct)).Where(r => r.ParentId == null);
        var last = (await seen.Where(r => r.WorkflowId != null && r.State != WorkflowRunEntity.Nothing).GroupBy(r => r.WorkflowId!.Value).Select(g => new { g.Key, At = g.Max(r => r.StartedUtc) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => x.At);
        // Ein Auslöser kann viele Geräte treffen: Die ganze Gruppe zählt als letzter Lauf.
        var batches = last.Count == 0 ? [] : await seen.Where(r => last.Keys.Contains(r.WorkflowId!.Value) && last.Values.Contains(r.StartedUtc) && r.State != WorkflowRunEntity.Nothing).Select(r => new { Id = r.WorkflowId!.Value, r.StartedUtc, r.State, Run = r.Id }).ToListAsync(ct);
        var groups = batches.Where(b => last[b.Id] == b.StartedUtc).GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.ToList());
        var used = parsed.SelectMany(p => p.Value.Steps.Where(s => s.Kind == WorkflowCatalog.Block).Select(s => (Block: s.With.GetValueOrDefault("block"), p.Key))).Where(x => Guid.TryParse(x.Block, out _)).GroupBy(x => Guid.Parse(x.Block!)).ToDictionary(g => g.Key, g => g.Select(x => all.Find(w => w.Id == x.Key)!.Name).Distinct().ToList());
        return new JsonResult(new
        {
            ok = true, stopped = settings.Stopped is { } s ? new { by = Say(s.By), at = Ms(s.At) } : null, counts = new { workflows = all.Count(w => w.Kind == WorkflowEntity.Whole), blocks = all.Count(w => w.Kind == WorkflowEntity.Block) }, waiting = await seen.CountAsync(r => r.State == WorkflowRunEntity.Approval, ct),
            workflows = all.Where(w => w.Kind == want).Select(w =>
            {
                var (d, runs) = (parsed[w.Id], groups.GetValueOrDefault(w.Id));
                int Count(params string[] states) => runs?.Count(r => states.Contains(r.State)) ?? 0;
                var state = runs is null ? "" : Count(WorkflowRunEntity.Approval) > 0 ? WorkflowRunEntity.Approval : Count(WorkflowRunEntity.Waiting, WorkflowRunEntity.Running) > 0 ? WorkflowRunEntity.Running
                    : Count(WorkflowRunEntity.Failed) == runs.Count ? WorkflowRunEntity.Failed : Count(WorkflowRunEntity.Failed, WorkflowRunEntity.Partly) > 0 ? WorkflowRunEntity.Partly : Count(WorkflowRunEntity.Ok) > 0 ? WorkflowRunEntity.Ok : WorkflowRunEntity.Stopped;
                return new
                {
                    w.Id, w.Name, description = Say(w.Description), w.Kind, w.Enabled, tags = w.Tags.Select(Say), @unchecked = w.Unchecked, w.Origin, problem = w.Problem, w.Minutes, w.Number, updated = Ms(w.UpdatedUtc), by = Say(w.UpdatedBy), steps = d.Steps.Count(),
                    triggers = d.Triggers.Select(t => words.Trigger(t) is var (title, more) ? new { t.Kind, title, more, icon = WorkflowCatalog.TriggerOf(t.Kind)?.Icon } : null),
                    next = w.Enabled && settings.Stopped is null ? Ms(w.NextUtc) : null, last = runs is null ? null : Ms((DateTimeOffset?)last[w.Id]), state, devices = runs?.Count ?? 0, failed = Count(WorkflowRunEntity.Failed, WorkflowRunEntity.Partly), run = runs is [var one] ? one.Run : (Guid?)null,
                    hand = d.Triggers.Exists(t => t.Kind == WorkflowCatalog.Hand), used = used.GetValueOrDefault(w.Id)?.Select(Say) ?? [],
                };
            }),
        });
    }

    public async Task<IActionResult> OnPostSwitchAsync(Guid id, bool on, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.WorkflowsSwitch)) return Denied(Permissions.WorkflowsSwitch);
        if (on && userAccess.ApiKeyId is not null && await db.Workflows.AnyAsync(w => w.Id == id && w.Unchecked, ct)) return Answer(false, "Diesen Workflow hat noch niemand geprüft. Einschalten geht deshalb nur in der Oberfläche.");
        try
        {
            var w = await store.SwitchAsync(id, on, access, userAccess.UserId, By, ct);
            await audit.WriteAsync(on ? "workflow.on" : "workflow.off", Target(w.Id, w.Name), ct: ct);
            return Answer(true, on ? $"„{w.Name}“ ist an und läuft mit deinen Rechten." : $"„{w.Name}“ ist aus. Laufende Läufe enden noch.");
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    public async Task<IActionResult> OnPostCopyAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.WorkflowsEdit)) return Denied(Permissions.WorkflowsEdit);
        try
        {
            var w = await store.CopyAsync(id, access, userAccess.UserId, By, ct);
            await audit.WriteAsync("workflow.created", Target(w.Id, w.Name), "Kopie", ct);
            return Answer(true, $"„{w.Name}“ ist angelegt und noch aus.", new { w.Id });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.WorkflowsDelete)) return Denied(Permissions.WorkflowsDelete);
        var done = 0;
        foreach (var id in Ids(ids))
            try { var name = await store.DeleteAsync(id, By, ct); done++; await audit.WriteAsync("workflow.deleted", Target(id, name), ct: ct); }
            catch (ArgumentException e) { return Answer(false, e.Message); }
        return Answer(true, done == 1 ? "Gelöscht." : $"{done} gelöscht.");
    }

    /// <summary>Not-Aus: Kein Workflow läuft, alles Offene hält an. Beim Aufheben geht es mit dem weiter, was ab dann passiert.</summary>
    public async Task<IActionResult> OnPostStopAsync(bool on, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.WorkflowsStop)) return Denied(Permissions.WorkflowsStop);
        await settings.SetAsync(db, on ? new(By, time.GetUtcNow()) : null, ct);
        var stopped = on ? await engine.StopAsync(db, db.WorkflowRuns, By, ct) : 0;
        await audit.WriteAsync(on ? "workflow.stop" : "workflow.resume", details: on ? $"{stopped} Läufe angehalten" : "", ct: ct);
        return Answer(true, on ? stopped == 0 ? "Not-Aus: Kein Workflow läuft mehr." : $"Not-Aus: Kein Workflow läuft mehr, {stopped} Läufe sind angehalten." : "Die Workflows laufen wieder. Was in der Zwischenzeit passiert ist, holen sie nicht nach.");
    }

    // ---------- Von Hand starten ----------

    public sealed record StartInput(Guid Id, List<Guid>? Devices, Dictionary<string, string>? Input);

    /// <summary>Formular und Geräte für den Start von Hand.</summary>
    /// <param name="device">Nur Workflows, die von Hand starten, für das Menü am Gerät.</param>
    public async Task<IActionResult> OnGetStartAsync(Guid? id, bool device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.WorkflowsRun)) return Denied(Permissions.WorkflowsRun);
        var list = await db.Workflows.AsNoTracking().Where(w => w.Kind == WorkflowEntity.Whole && !w.Unchecked && (id == null || w.Id == id)).OrderBy(w => w.Name).ToListAsync(ct);
        var shown = list.Select(w => (w, d: WorkflowDefinition.Parse(w.DefinitionJson))).Where(x => id is not null || x.d.Triggers.Exists(t => t.Kind == WorkflowCatalog.Hand)).ToList();
        if (id is not null && shown.Count == 0) return Answer(false, list.Count == 0 && await db.Workflows.AnyAsync(w => w.Id == id && w.Unchecked, ct) ? "Diesen Workflow hat noch niemand geprüft. Schalte ihn zuerst ein." : WorkflowStore.Missing);
        return new JsonResult(new
        {
            ok = true, stopped = settings.Stopped is not null,
            workflows = shown.Select(x => new { x.w.Id, x.w.Name, description = Say(x.w.Description), x.w.Enabled, x.d.Questions, max = x.d.MaxDevices, needsDevice = x.d.Steps.Any(s => WorkflowCatalog.StepOf(s.Kind)?.Device.Length > 0 && s.Kind != WorkflowCatalog.Each) }),
        });
    }

    public async Task<IActionResult> OnGetDevicesAsync(string? q, CancellationToken ct)
    {
        const int most = 200;
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.WorkflowsRun)) return Denied(Permissions.WorkflowsRun);
        var list = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.WorkflowsRun).Where(a => a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, Site = a.Site == null ? null : a.Site.Name, Customer = a.Site == null ? null : a.Site.Customer!.Name }).ToListAsync(ct);
        var words = (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = list.Where(a => words.All(w => $"{a.Hostname} {a.Site} {a.Customer}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
        return new JsonResult(new { ok = true, total = hits.Count, devices = hits.Take(most).Select(a => new { a.Id, name = Say(a.Hostname), place = Say(string.Join(", ", new[] { a.Customer, a.Site }.Where(x => !string.IsNullOrEmpty(x)))), online = tracker.IsConnected(a.Id) }) });
    }

    public async Task<IActionResult> OnPostRunAsync([FromBody] StartInput? input, CancellationToken ct)
    {
        if (input is null) return Answer(false, "Die Angaben fehlen.");
        if (settings.Stopped is not null) return Answer(false, "Der Not-Aus ist an, gerade läuft kein Workflow.");
        try
        {
            var runs = await store.StartAsync(input.Id, input.Devices ?? [], input.Input, await userAccess.GetAsync(ct), By, WorkflowCatalog.Hand, ct);
            var name = runs.FirstOrDefault()?.Name ?? "";
            await audit.WriteAsync("workflow.run", Target(input.Id, name), runs.Count == 1 ? runs[0].Device : $"{runs.Count} Geräte", ct);
            var nothing = runs.Count(r => r.State == WorkflowRunEntity.Nothing);
            return Answer(true, nothing == runs.Count ? runs.Count == 1 ? "Die Bedingungen treffen auf das Gerät nicht zu, es passiert nichts." : "Die Bedingungen treffen auf kein Gerät zu, es passiert nichts." : runs.Count - nothing == 1 ? "Gestartet." : $"Für {runs.Count - nothing} Geräte gestartet.",
                new { runs = runs.Select(r => r.Id) });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    // ---------- Läufe ----------

    private static object RunOf(WorkflowRunEntity r) => new
    {
        r.Id, r.WorkflowId, r.Name, r.Number, r.DeviceId, r.Network, r.Cloud, device = Say(r.Device), place = Say(r.Place), r.Trigger, r.Reason, by = Say(r.By), r.State, r.Branch, message = r.Message, started = Ms(r.StartedUtc), finished = Ms(r.FinishedUtc), wake = Ms(r.WakeUtc), parent = r.ParentId,
    };

    /// <param name="workflow">Nur dieser Workflow.</param>
    /// <param name="device">Nur dieses Gerät.</param>
    /// <param name="nothing">Auch Läufe, bei denen nichts zu tun war.</param>
    public async Task<IActionResult> OnGetRunsAsync(Guid? workflow, Guid? device, string? state, bool nothing, CancellationToken ct)
    {
        var runs = Seen(await userAccess.GetAsync(ct)).Where(r => r.ParentId == null);
        if (workflow is not null) runs = runs.Where(r => r.WorkflowId == workflow);
        if (device is not null) runs = runs.Where(r => r.DeviceId == device);
        if (state == "open") runs = runs.Where(r => WorkflowRunEntity.Open.Contains(r.State)); else if (!string.IsNullOrEmpty(state)) runs = runs.Where(r => r.State == state);
        else if (!nothing) runs = runs.Where(r => r.State != WorkflowRunEntity.Nothing);
        var list = await runs.OrderByDescending(r => r.StartedUtc).ThenBy(r => r.Device).Take(MostRuns).ToListAsync(ct);
        return new JsonResult(new { ok = true, runs = list.Select(RunOf), cut = list.Count == MostRuns });
    }

    public async Task<IActionResult> OnGetRunAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await Seen(access).FirstOrDefaultAsync(r => r.Id == id, ct) is not { } r) return Answer(false, "Diesen Lauf gibt es nicht mehr.");
        var data = WorkflowData.Parse(r.DataJson);
        var children = await Seen(access).Where(c => c.ParentId == id).OrderBy(c => c.StartedUtc).ThenBy(c => c.Device).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true, run = RunOf(r), log = WorkflowLog.Parse(r.LogJson), children = children.Select(RunOf), asks = r.State == WorkflowRunEntity.Approval ? data.Wait?.Text : null, mayApprove = access.Has(Permissions.WorkflowsApprove, r.CustomerId) && (data.Wait?.Role is not { } role || role == await RoleAsync(ct)),
            input = data.Input.Select(i => new { i.Key, value = Say(i.Value) }), results = data.Results.Select(i => new { i.Key, value = Say(WorkflowText.Clip(i.Value, 500)) }),
            record = await db.WorkflowRecords.AsNoTracking().Where(x => x.RunId == id).OrderByDescending(x => x.AtUtc).Select(x => new { x.Id }).FirstOrDefaultAsync(ct),
        });
    }

    private async Task<Guid?> RoleAsync(CancellationToken ct) => userAccess.UserId is { } me ? await db.Users.Where(u => u.Id == me).Select(u => (Guid?)u.RoleId).FirstOrDefaultAsync(ct) : null;

    /// <summary>Festgehaltener Stand eines Geräts als Textdatei.</summary>
    public async Task<IActionResult> OnGetRecordAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await db.WorkflowRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) is not { } r || !access.Has(Permissions.DevicesView, r.CustomerId)) return NotFound();
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(r.Text)).ToArray(), "text/plain; charset=utf-8", $"{string.Concat(r.Device.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-'))}-{r.AtUtc:yyyy-MM-dd}.txt");
    }

    public async Task<IActionResult> OnPostApproveAsync(Guid id, bool yes, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (await Seen(access).FirstOrDefaultAsync(r => r.Id == id, ct) is not { } run) return Answer(false, "Diesen Lauf gibt es nicht mehr.");
        if (!access.Has(Permissions.WorkflowsApprove, run.CustomerId)) return Denied(Permissions.WorkflowsApprove);
        if (await engine.ApproveAsync(db, id, yes, By, access, await RoleAsync(ct), ct) is { } problem) return Answer(false, problem);
        await audit.WriteAsync(yes ? "workflow.approved" : "workflow.refused", Target(run.WorkflowId, run.Name), run.Device, ct);
        return Answer(true, yes ? "Zugestimmt, der Lauf geht weiter." : "Abgelehnt, der Lauf ist beendet.");
    }

    /// <summary>Hält einzelne Läufe an.</summary>
    public async Task<IActionResult> OnPostHaltAsync(string? ids, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.WorkflowsRun)) return Denied(Permissions.WorkflowsRun);
        var wanted = Ids(ids);
        var mine = (await Seen(access).Where(r => wanted.Contains(r.Id)).Select(r => new { r.Id, r.CustomerId, r.Name }).ToListAsync(ct)).Where(r => access.Has(Permissions.WorkflowsRun, r.CustomerId) || r.CustomerId is null).ToList();
        var chosen = mine.Select(r => r.Id).ToList();
        var count = await engine.StopAsync(db, db.WorkflowRuns.Where(r => chosen.Contains(r.Id)), By, ct);
        if (count == 0) return Answer(false, "Hier läuft nichts mehr.");
        await audit.WriteAsync("workflow.halted", details: string.Join(", ", mine.Select(r => r.Name).Distinct().Take(10)), ct: ct);
        return Answer(true, count == 1 ? "Angehalten." : $"{count} Läufe angehalten.");
    }

    // ---------- Am Gerät ----------

    /// <summary>Welche Workflows für dieses Gerät gelten, mit dem letzten Lauf.</summary>
    public async Task<IActionResult> OnGetDeviceAsync(Guid device, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if ((await WorkflowDevice.LoadAsync(db, device, ct)) is not { Cloud: false } known || !access.Has(Permissions.DevicesView, known.CustomerId)) return Answer(false, "Dieses Gerät gibt es nicht mehr.");
        var all = (await db.Workflows.AsNoTracking().Where(w => w.Kind == WorkflowEntity.Whole).OrderBy(w => w.Name).ToListAsync(ct)).Select(w => (w, d: WorkflowDefinition.Parse(w.DefinitionJson))).ToList();
        var words = await WorkflowWords.LoadAsync(db, ct);
        var filters = all.ToDictionary(x => x.w.Id, x => x.d.If ?? FilterNode.EmptyGroup());
        var matcher = await WorkflowMatcher.LoadAsync(db, [.. filters.Values], known.Network ? [] : [device], known.Network ? [device] : [], ct);
        var runs = (await db.WorkflowRuns.AsNoTracking().Where(r => r.DeviceId == device && r.ParentId == null && r.WorkflowId != null && r.State != WorkflowRunEntity.Nothing).GroupBy(r => r.WorkflowId!.Value).Select(g => g.OrderByDescending(r => r.StartedUtc).First()).ToListAsync(ct)).ToDictionary(r => r.WorkflowId!.Value);
        return new JsonResult(new
        {
            ok = true, stopped = settings.Stopped is not null, mayRun = access.Has(Permissions.WorkflowsRun, known.CustomerId),
            workflows = all.Where(x => x.w.Enabled || runs.ContainsKey(x.w.Id)).Select(x =>
            {
                var hit = matcher.Matches(filters[x.w.Id], device);
                return new
                {
                    x.w.Id, x.w.Name, description = Say(x.w.Description), x.w.Enabled, applies = hit ? "then" : x.d.Else.Count > 0 ? "else" : "", hand = x.d.Triggers.Exists(t => t.Kind == WorkflowCatalog.Hand),
                    triggers = x.d.Triggers.Select(t => words.Trigger(t).Title).Distinct(), last = runs.GetValueOrDefault(x.w.Id) is { } r ? RunOf(r) : null,
                };
            }),
        });
    }

    // ---------- Auswertung ----------

    public async Task<IActionResult> OnGetStatsAsync(int days, CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-Math.Clamp(days, 1, WorkflowEngine.KeepDays));
        var stats = await store.StatsAsync(since, ct);
        var known = await db.Workflows.AsNoTracking().Where(w => w.Kind == WorkflowEntity.Whole).OrderBy(w => w.Name).Select(w => new { w.Id, w.Name, w.Minutes, w.Enabled }).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true, keep = WorkflowEngine.KeepDays, total = new { ok = stats.Values.Sum(s => s.Ok), partly = stats.Values.Sum(s => s.Partly), failed = stats.Values.Sum(s => s.Failed), minutes = stats.Values.Sum(s => s.Minutes) },
            rows = known.Select(w => stats.GetValueOrDefault(w.Id) is var s ? new { w.Id, w.Name, w.Enabled, per = w.Minutes, ok = s?.Ok ?? 0, partly = s?.Partly ?? 0, failed = s?.Failed ?? 0, minutes = s?.Minutes ?? 0 } : null),
        });
    }

    // ---------- Austausch und Vorlagen ----------

    public IActionResult OnGetTemplates() => new JsonResult(new { ok = true, templates = WorkflowTemplates.List().Select(t => new { t.Key, t.Icon, t.Name, t.Text, t.Todo }) });

    /// <param name="ids">Leer = alle.</param>
    public async Task<IActionResult> OnGetExportAsync(string? ids, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.WorkflowsView, ct)) return Denied(Permissions.WorkflowsView);
        var wanted = Ids(ids);
        var list = await db.Workflows.AsNoTracking().Where(w => wanted.Count == 0 || wanted.Contains(w.Id)).OrderBy(w => w.Name).ToListAsync(ct);
        if (list.Count == 0) return NotFound();
        // Bausteine, die ein Workflow braucht, kommen mit.
        var others = (await db.Workflows.AsNoTracking().Where(w => w.Kind == WorkflowEntity.Block).ToListAsync(ct)).ToDictionary(w => w.Id.ToString(), StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < list.Count; i++)
            foreach (var b in WorkflowDefinition.Parse(list[i].DefinitionJson).Steps.Where(s => s.Kind == WorkflowCatalog.Block))
                if (others.GetValueOrDefault(b.With.GetValueOrDefault("block") ?? "") is { } block && list.TrueForAll(w => w.Id != block.Id)) list.Add(block);
        var names = await PortableNames.LoadAsync(db, ct);
        await audit.WriteAsync("workflow.exported", details: list.Count == 1 ? list[0].Name : $"{list.Count} Workflows", ct: ct);
        return File(Encoding.UTF8.GetBytes(WorkflowTransfer.Write([.. list.Select(w => WorkflowTransfer.Out(w, names, false).Item)])), "application/json", list.Count == 1 ? $"workflow-{string.Concat(list[0].Name.Select(c => char.IsLetterOrDigit(c) ? c : '-'))}.json" : "workflows.json");
    }

    public sealed record ImportInput(string? Text, bool Check);

    /// <summary>Prüft eine Datei oder übernimmt sie. Alles darin ist danach ausgeschaltet.</summary>
    public async Task<IActionResult> OnPostImportAsync([FromBody] ImportInput? input, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.WorkflowsEdit)) return Denied(Permissions.WorkflowsEdit);
        try
        {
            var (file, problem) = WorkflowTransfer.Parse(input?.Text ?? "");
            if (file is null) return Answer(false, problem!);
            if (input!.Check)
            {
                var names = await PortableNames.LoadAsync(db, ct);
                var inside = file.Workflows!.GroupBy(w => w.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, _ => Guid.NewGuid(), StringComparer.OrdinalIgnoreCase);
                var known = (await db.Workflows.AsNoTracking().Select(w => w.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var list = file.Workflows!.Select(w => new { w.Name, description = Say(w.Description ?? ""), w.Kind, steps = w.Definition.Steps.Count(), missing = WorkflowTransfer.In(w.Definition, names, inside), exists = known.Contains(w.Name.Trim()) }).ToList();
                return Answer(true, "", new { workflows = list });
            }
            var added = await store.ImportAsync(file, "file", By, ct);
            await audit.WriteAsync("workflow.imported", details: string.Join(", ", added.Take(10).Select(a => a.Name)), ct: ct);
            return Answer(true, added.Count == 1 ? $"„{added[0].Name}“ ist übernommen und noch aus." : $"{added.Count} Workflows sind übernommen und noch aus.", new { added = added.Select(a => new { a.Id, a.Name, a.Missing }) });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
        catch (JsonException) { return Answer(false, "Die Datei ist beschädigt."); }
    }
}
