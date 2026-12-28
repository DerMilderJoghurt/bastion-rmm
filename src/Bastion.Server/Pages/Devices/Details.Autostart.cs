using Bastion.Server.Agents;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Reiter „Änderungen“, der Speedtest (ab 0.68.7) und die Daten für die Fenster „Autostart“ und „Geplante Aufgaben“ (Autostart.cshtml).</summary>
public sealed partial class DetailsModel
{
    public bool CanAutostart { get; private set; }
    public bool CanSpeedTest { get; private set; }

    /// <summary>Autostart und Aufgaben sind zwei Rechte (ab 0.107.0). Was fehlt, kommt gar nicht erst in die Antwort.</summary>
    private (bool Programs, bool Tasks) _autostart = (true, true);

    private string AutostartSeen(string json) => _autostart is (true, true) || AutostartDto.Parse(json) is not { } all ? json : (all with { Items = [.. all.Items.Where(i => i.Task ? _autostart.Tasks : _autostart.Programs)] }).ToJson();

    /// <summary>Rechte für einen Schritt an einem Eintrag. Kennt Bastion den Eintrag nicht, müssen es beide sein.</summary>
    public static string[] AutostartRights(string? op, bool? task) => (op, task) switch
    {
        ("run", _) => [Permissions.AutostartManageRun],
        ("create" or "edit", _) => [Permissions.AutostartEditTasks],
        ("delete", true) => [Permissions.AutostartEditDelete],
        ("delete", false) => [Permissions.AutostartEditPrograms],
        ("delete", _) => [Permissions.AutostartEditDelete, Permissions.AutostartEditPrograms],
        (_, true) => [Permissions.AutostartManageTasks],
        (_, false) => [Permissions.AutostartManagePrograms],
        _ => [Permissions.AutostartManageTasks, Permissions.AutostartManagePrograms],
    };

    public async Task<IActionResult> OnGetAutostartAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.Any.AutostartView, track: false, ct);
        if (agent is null) return denied!;
        var access = await userAccess.GetAsync(ct);
        _autostart = (access.Has(Permissions.AutostartView, agent.Site?.CustomerId), access.Has(Permissions.AutostartViewTasks, agent.Site?.CustomerId));
        return await TabAsync(agent, AgentActions.Autostart, ct);
    }

    /// <summary>Eine geplante Aufgabe zum Bearbeiten, immer frisch vom Gerät (ab 0.68.8).</summary>
    public async Task<IActionResult> OnGetTaskPlanAsync(Guid id, string? entry, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.AutostartEditTasks, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrEmpty(entry) || entry.Length > MaxEntry) return BadRequest();
        var result = await actions.RunAsync(agent.Id, AgentActions.AutostartAction, new Dictionary<string, string> { ["op"] = "plan", ["id"] = entry }, CurrentUser, ct);
        var plan = TaskPlanDto.Parse(result.Output);
        return new JsonResult(new { ok = result.Ok && plan is not null, message = result.Ok && plan is null ? "Antwort des Geräts unlesbar." : result.Message, plan });
    }

    private const int MaxEntry = 5000;

    public async Task<IActionResult> OnPostAutostartAsync(Guid id, string? op, string? entry, bool on, string? plan, CancellationToken ct)
    {
        var edits = op is "delete" or "create" or "edit";
        var (agent, denied) = await AuthorizeAsync(id, edits ? Permissions.Any.AutostartEdit : Permissions.Any.AutostartManage, track: false, ct);
        if (agent is null) return denied!;
        if (!edits && op is not ("toggle" or "run") || op != "create" && string.IsNullOrEmpty(entry) || entry?.Length > MaxEntry) return BadRequest();
        if (edits && !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.TaskEditMinVersion))
            return Json(new AgentActionResult(false, $"Dafür braucht das Gerät den Agent {AgentFeatures.TaskEditMinVersion} oder neuer."), null);
        var args = new Dictionary<string, string> { ["op"] = op!, ["id"] = entry ?? "" };
        if (op == "toggle") args["on"] = on ? "1" : "0";
        TaskPlanDto? task = null;
        if (op is "create" or "edit")
        {
            if ((task = TaskPlanDto.Parse(plan)?.Clean()) is null) return BadRequest();
            if (task.Problem(agent.OsPlatform, existing: op == "edit") is { } problem) return Json(new AgentActionResult(false, problem), null);
            args["plan"] = task.ToJson();
        }
        // Der Name im Protokoll kommt aus dem gespeicherten Stand, nicht vom Browser.
        var before = entry is null ? null : AutostartDto.Parse((await SnapshotStore.LoadAsync(db, agent, AgentActions.Autostart, ct)).Json)?.Items.FirstOrDefault(i => i.Id == entry);
        var access = await userAccess.GetAsync(ct);
        var rights = AutostartRights(op, before?.Task);
        if (rights.Any(r => !access.Has(r, agent.Site?.CustomerId))) return Forbid();
        var name = op == "create" ? Short(task!.Name) : Short(before?.Name ?? entry) + (before?.User is { } user ? $" ({Short(user)})" : "");
        var result = await deviceActions.RunAsync(agent, rights[0], AgentActions.AutostartAction, args, "autostart." + op, op switch
        {
            "toggle" => $"{name}: {(on ? "ein" : "aus")}",
            "delete" => before?.Command is { } gone ? $"{name}: {Short(gone)}" : name,
            "create" or "edit" => $"{name}: {Short($"{task!.Command} {task.Arguments}".Trim() is { Length: > 0 } command ? command : "nur Zeitplan")}",
            _ => name,
        }, ct);
        // Die Antwort enthält den neuen Stand, das Fenster zeigt ihn danach ohne neue Abfrage.
        if (result.Ok && !result.Queued()) await StoreAsync(agent, AgentActions.Autostart, result.Output, ct);
        return Json(result with { Output = null }, null);
    }

    // ---- Activity Feed des Geräts (bis 0.70.2 „Änderungen“) ----
    private const int MaxChanges = 5000;

    /// <summary>Was jemand am Gerät getan hat (aus dem Activity Feed) und was sich am Gerät geändert hat (aus dem Vergleich der Inventare).</summary>
    public async Task<IActionResult> OnGetChangesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesView, track: false, ct);
        if (agent is null) return denied!;
        // Der Verlauf zeigt nicht mehr als die Reiter, aus denen er stammt.
        var access = await userAccess.GetAsync(ct);
        var hidden = new List<string>();
        if (!access.Has(Permissions.SoftwareView, agent.Site?.CustomerId)) hidden.Add(DeviceChanges.Software);
        if (!access.Has(Permissions.LocalUsersView, agent.Site?.CustomerId)) hidden.Add(DeviceChanges.Users);
        if (!access.Has(Permissions.BitLockerViewList, agent.Site?.CustomerId) && !access.Has(Permissions.Any.BitLockerManage, agent.Site?.CustomerId)) hidden.Add(DeviceChanges.BitLocker);
        var changes = await db.DeviceChanges.AsNoTracking().Where(c => c.AgentId == id && !hidden.Contains(c.Area)).OrderByDescending(c => c.Id).Take(MaxChanges + 1).ToListAsync(ct);
        // Wer was getan hat, sieht nur, wer auch den Activity Feed sehen darf.
        var all = access.HasGlobal(Permissions.AuditView);
        var actions = all ? await db.AuditLog.AsNoTracking().Where(a => a.AgentId == id).OrderByDescending(a => a.Id).Take(MaxChanges + 1).ToListAsync(ct) : [];
        var items = changes.Take(MaxChanges).Select(c => new
        {
            at = c.AtUtc, change = true, who = "Inventar", actor = "Automatisch", action = DeviceChanges.Title(c.Area, c.Kind), color = c.Kind switch { DeviceChanges.Added => "g", DeviceChanges.Removed => "r", _ => "b" },
            severity = (string?)null, result = "", css = "", area = DeviceChanges.Areas.FirstOrDefault(a => a.Key == c.Area).Label ?? c.Area, details = DeviceChanges.Text(c), error = "", ip = "", length = (string?)null, name = c.Name, run = (string?)null, changes = (IReadOnlyList<AuditChange>)(c.Before is null && c.After is null ? [] : [new(c.Name, c.Before, c.After)]),
        }).Concat(actions.Take(MaxChanges).Select(a => new
        {
            at = a.TimeUtc, change = false, who = a.UserName, actor = Audit.IndexModel.ActorKind(a), action = AuditActions.Describe(a.Action), color = AuditActions.Color(a.Action),
            severity = (string?)AuditActions.Severity(a.Action, a.Success), result = Audit.IndexModel.ResultOf(a).Label, css = Audit.IndexModel.ResultOf(a).Css, area = AuditActions.Area(a.Action) is { } area ? AuditActions.AreaLabel(area) : "Gerät",
            details = a.Details, error = a.Error, ip = a.Ip, length = Audit.IndexModel.LengthOf(a), name = "", run = Audit.IndexModel.RunOf(a), changes = AuditChanges.Parse(a.ChangesJson),
        })).OrderByDescending(i => i.at).ToList();
        return new JsonResult(new { more = changes.Count > MaxChanges || actions.Count > MaxChanges, all, items });
    }

    // ---- Speedtest ----
    public async Task<IActionResult> OnGetSpeedTestAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesSpeedTestView, track: false, ct);
        if (agent is null) return denied!;
        var online = tracker.IsConnected(id);
        SpeedTestDto? test = null;
        if (online && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.SpeedTestMinVersion))
        {
            var state = await actions.RunAsync(id, AgentActions.SpeedTest, new Dictionary<string, string> { ["op"] = "state" }, CurrentUser, ct);
            test = state.Ok ? SpeedTests.Read(state.Output) : null;
            // Kam das Ergebnis nicht von selbst an, etwa weil die Verbindung kurz weg war, wird es hier nachgeholt.
            if (test is { FinishedUtc: not null }) await speedTests.SaveAsync(db, id, test, ct);
        }
        var history = await db.SpeedTests.AsNoTracking().Where(t => t.AgentId == id).OrderByDescending(t => t.AtUtc).Take(100)
            .Select(t => new { id = t.Id, at = t.AtUtc, target = t.Target, streams = t.Streams, down = t.Down, up = t.Up, latency = t.LatencyMs, bytesDown = t.BytesDown, bytesUp = t.BytesUp, place = t.Place, error = t.Error, cancelled = t.Cancelled, by = t.RequestedBy }).ToListAsync(ct);
        return new JsonResult(new
        {
            online,
            canStop = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.SpeedTestStopMinVersion),
            running = test is { FinishedUtc: null } ? new { id = test.Id, target = test.Target, streams = test.Streams, phase = test.Phase, percent = test.Percent, stopping = test.Cancelled, down = test.Down, up = test.Up, latency = test.LatencyMs } : null,
            history,
        });
    }

    public async Task<IActionResult> OnPostSpeedTestStopAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesSpeedTestRun, track: false, ct);
        if (agent is null) return denied!;
        if (!tracker.IsConnected(id)) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.SpeedTestStopMinVersion))
            return Json(new AgentActionResult(false, $"Abbrechen geht ab Agent {AgentFeatures.SpeedTestStopMinVersion}."), null);
        var result = await actions.RunAsync(id, AgentActions.SpeedTest, new Dictionary<string, string> { ["op"] = "stop" }, CurrentUser, ct);
        if (result.Ok && SpeedTests.Read(result.Output) is { } test) await speedTests.SaveAsync(db, id, test, ct);
        await audit.WriteAsync("device.speedtest.stop", agent, "", ct, result.Failure());
        return Json(result with { Output = null }, null);
    }

    public async Task<IActionResult> OnPostSpeedTestAsync(Guid id, string? target, bool single, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesSpeedTestRun, track: false, ct);
        if (agent is null) return denied!;
        if (!SpeedTestTargets.IsKnown(target)) return BadRequest();
        if (!tracker.IsConnected(id)) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        if (target == SpeedTestTargets.MLab && await db.SpeedTests.CountAsync(t => t.AgentId == id && t.Target == target && t.AtUtc > since, ct) >= SpeedTests.MaxMLabPerDay)
            return Json(new AgentActionResult(false, $"Mit M-Lab sind je Gerät {SpeedTests.MaxMLabPerDay} Messungen in 24 Stunden möglich, damit die freien Messserver für alle reichen. Zum eigenen Server geht es weiter."), null);
        var reserved = speedTests.IsReserved(id);
        if (target == SpeedTestTargets.Server && !speedTests.TryReserve(id))
            return Json(new AgentActionResult(false, "Gerade misst ein anderes Gerät mit dem Bastion-Server. Bitte in einer Minute noch einmal versuchen."), null);
        var result = await actions.RunAsync(id, AgentActions.SpeedTest, new Dictionary<string, string> { ["op"] = "start", ["target"] = target!, ["single"] = single ? "1" : "0" }, CurrentUser, ct);
        if (result.Ok && SpeedTests.Read(result.Output) is { } started) speedTests.Started(started.Id, CurrentUser);
        else if (!result.Ok && !reserved) speedTests.Release(id);
        await audit.WriteAsync("device.speedtest", agent, (target == SpeedTestTargets.MLab ? "Internet (M-Lab)" : "Bastion-Server") + (single ? ", einzeln" : ", mehrfach"), ct, result.Failure());
        return Json(result with { Output = null }, null);
    }
}
