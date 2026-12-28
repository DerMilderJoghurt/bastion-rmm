using Bastion.Server.Data;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices.Vmware;

/// <param name="Failed">Zeilen, bei denen es nicht ging: id → Grund.</param>
/// <param name="Running">Aufträge, die beim Host noch laufen.</param>
public sealed record VimOutcome(bool Ok, string Message, Dictionary<string, string>? Failed = null, int Running = 0);

/// <summary>Führt die Aktionen aus <see cref="ServerServices.Vmware"/> an einem Host oder vCenter aus.</summary>
public sealed class VimActions(VimClient client, TimeProvider time, ILogger<VimActions> logger)
{
    /// <summary>So lange wartet die Seite auf das Ergebnis. Danach arbeitet der Host weiter, und „Läufe“ zeigt, wie weit er ist.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(25);
    private const int PerOrder = 60;

    private sealed record Step(string Id, RestCall Call, bool Task = true);

    public async Task<VimOutcome> RunAsync(NetworkDeviceEntity device, ServiceOp op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values, ServiceStateDto? state, string user, CancellationToken ct)
    {
        var rows = (state?.Tables.GetValueOrDefault(op.Table) ?? []).Where(r => r.GetValueOrDefault("id") is string id && ids.Contains(id)).ToDictionary(r => (string)r["id"]!);
        var failed = ids.Where(i => !rows.ContainsKey(i)).ToDictionary(i => i, _ => "Das gibt es nicht mehr. Frag den Stand neu ab.");
        var tasks = new Dictionary<VimRef, string>();
        var done = 0;
        var version = op.Key == "alarm.reset" ? Vim.Action7 : Vim.Action;
        // SSH hängt an einem eigenen Objekt des Hosts, das nur er kennt.
        Dictionary<string, VimRef> services = [];
        if (op.Key.StartsWith("host.ssh.", StringComparison.Ordinal))
        {
            var found = await client.RunAsync(device, a => [Vim.Get(a, Vim.Props("HostSystem", "configManager.serviceSystem"), rows.Keys.Select(i => new VimRef("HostSystem", i)))], ct, user, manual: true);
            if (found.FirstProblem is { } wrong) return new(false, wrong);
            services = Vim.Objects(found.Reply(0)).Where(o => o.Link("configManager.serviceSystem") is not null).ToDictionary(o => o.Id, o => o.Link("configManager.serviceSystem")!.Value);
            foreach (var id in rows.Keys.Where(i => !services.ContainsKey(i)).ToList()) { failed.TryAdd(id, "Der Host verrät seine Dienste nicht. Der Benutzer, mit dem sich Bastion anmeldet, darf sie vermutlich nicht sehen."); rows.Remove(id); }
        }
        // Snapshots derselben VM löscht der Host nur nacheinander.
        var rounds = op.Key == "snap.delete" ? rows.GroupBy(r => InsightBuilder.Text(r.Value, "vmId")).SelectMany(g => g.Select((r, i) => (Row: r, Round: i))).GroupBy(r => r.Round).OrderBy(g => g.Key).Select(g => g.Select(r => r.Row).ToArray()) : rows.Chunk(op.Key == "alarm.reset" ? PerOrder / 2 : PerOrder);
        foreach (var part in rounds)
        {
            if (op.Key == "snap.delete" && tasks.Count > 0)
            {
                done += await WaitAsync(device, tasks, failed, user, ct);
                if (tasks.Count > 0) { foreach (var (id, _) in part) failed.TryAdd(id, "Der Host löscht gerade noch einen anderen Snapshot. Versuch es danach noch einmal."); continue; }
            }
            List<Step> steps = [];
            var answer = await client.RunAsync(device, about =>
            {
                steps = [.. part.SelectMany(r => Steps(about, op, r.Key, r.Value, values, services))];
                return [.. steps.Select(s => s.Call)];
            }, ct, user, manual: true, action: version);
            if (answer.Problem is { } problem && answer.Replies.Count == 0) return new(false, problem, failed.Count > 0 ? failed : null);
            foreach (var (step, i) in steps.Select((s, i) => (s, i)))
            {
                var reply = answer.Reply(i);
                if (!reply.Ok) failed.TryAdd(step.Id, answer.Problem ?? reply.Problem ?? "Das hat nicht geklappt.");
                else if (step.Task && VimRef.Of(reply.Values.FirstOrDefault()) is { Type: "Task" } task) tasks[task] = step.Id;
                else done++;
            }
        }
        if (tasks.Count > 0) done += await WaitAsync(device, tasks, failed, user, ct);
        var running = tasks.Count;
        logger.LogInformation("VMware {Name}: {Op} an {Count} Einträgen, {Done} fertig, {Running} laufen noch, {Failed} fehlgeschlagen", device.Name, op.Key, ids.Count, done, running, failed.Count);
        if (failed.Count >= ids.Count) return new(false, failed.Values.First(), failed);
        var message = running > 0 ? "Der Host arbeitet noch daran. Unter „Läufe“ auf der Übersicht siehst du, wie weit er ist." : op.Key switch { "vm.shutdown" or "vm.reboot" => "Das Betriebssystem in der VM hat den Auftrag bekommen.", "host.restart" => "Der Host startet neu.", "host.shutdown" => "Der Host fährt herunter.", _ => "Erledigt." };
        return new(failed.Count == 0, failed.Count == 0 ? message : $"Bei {failed.Count} von {ids.Count} ging es nicht.", failed.Count > 0 ? failed : null, running);
    }

    private static IEnumerable<Step> Steps(VimAbout about, ServiceOp op, string id, Dictionary<string, object?> row, IReadOnlyDictionary<string, string> values, Dictionary<string, VimRef> services)
    {
        string V(string key) => values.GetValueOrDefault(key) ?? "";
        bool On(string key) => V(key) == "1";
        var (vm, host, snapshot) = (new VimRef("VirtualMachine", id), new VimRef("HostSystem", id), new VimRef("VirtualMachineSnapshot", id));
        switch (op.Key)
        {
            case "alarm.ack" or "alarm.reset":
                if (VimRef.Parse(InsightBuilder.Text(row, "alarm")) is not { } alarm || VimRef.Parse(InsightBuilder.Text(row, "entity")) is not { } entity || about.Alarms is not { } manager) yield break;
                var on = Vim.Tag("alarm", alarm) + Vim.Tag("entity", entity);
                if (op.Key == "alarm.ack") { yield return new(id, Vim.Call("AcknowledgeAlarm", manager, on), false); yield break; }
                // Kurz aus und wieder ein: Damit vergisst das vCenter genau diesen Alarm und prüft ihn neu.
                yield return new(id, Vim.Call("DisableAlarm", manager, on), false);
                yield return new(id, Vim.Call("EnableAlarm", manager, on), false);
                break;
            case "vm.start": yield return new(id, Vim.Call("PowerOnVM_Task", vm)); break;
            case "vm.off": yield return new(id, Vim.Call("PowerOffVM_Task", vm)); break;
            case "vm.reset": yield return new(id, Vim.Call("ResetVM_Task", vm)); break;
            case "vm.suspend": yield return new(id, Vim.Call("SuspendVM_Task", vm)); break;
            case "vm.shutdown": yield return new(id, Vim.Call("ShutdownGuest", vm), false); break;
            case "vm.reboot": yield return new(id, Vim.Call("RebootGuest", vm), false); break;
            case "vm.snapshot":
                yield return new(id, Vim.Call("CreateSnapshot_Task", vm, Vim.Tag("name", V("title")) + Vim.Tag("description", V("text")) + Vim.Tag("memory", On("memory")) + Vim.Tag("quiesce", On("quiesce") && !On("memory"))));
                break;
            case "vm.tools": yield return new(id, Vim.Call("UpgradeTools_Task", vm)); break;
            case "vm.consolidate": yield return new(id, Vim.Call("ConsolidateVMDisks_Task", vm)); break;
            case "vm.clear": yield return new(id, Vim.Call("RemoveAllSnapshots_Task", vm)); break;
            case "snap.revert": yield return new(id, Vim.Call("RevertToSnapshot_Task", snapshot, Vim.Tag("suppressPowerOn", !On("start")))); break;
            case "snap.delete": yield return new(id, Vim.Call("RemoveSnapshot_Task", snapshot, Vim.Tag("removeChildren", On("children")))); break;
            case "store.refresh": yield return new(id, Vim.Call("RefreshDatastore", new("Datastore", id)), false); break;
            case "host.enter": yield return new(id, Vim.Call("EnterMaintenanceMode_Task", host, Vim.Tag("timeout", (int.TryParse(V("wait"), out var minutes) ? minutes * 60 : 600).ToString(System.Globalization.CultureInfo.InvariantCulture)) + Vim.Tag("evacuatePoweredOffVms", false))); break;
            case "host.exit": yield return new(id, Vim.Call("ExitMaintenanceMode_Task", host, Vim.Tag("timeout", "0"))); break;
            case "host.restart": yield return new(id, Vim.Call("RebootHost_Task", host, Vim.Tag("force", false), mayDrop: true)); break;
            case "host.shutdown": yield return new(id, Vim.Call("ShutdownHost_Task", host, Vim.Tag("force", false), mayDrop: true)); break;
            case "host.ssh.on" or "host.ssh.off":
                if (services.TryGetValue(id, out var service)) yield return new(id, Vim.Call(op.Key == "host.ssh.on" ? "StartService" : "StopService", service, Vim.Tag("id", "TSM-SSH")), false);
                break;
        }
    }

    /// <summary>Wartet kurz auf die Aufträge. Was fertig ist, verschwindet aus <paramref name="tasks"/>, Fehler kommen nach <paramref name="failed"/>.</summary>
    /// <returns>Wie viele ohne Fehler fertig sind.</returns>
    private async Task<int> WaitAsync(NetworkDeviceEntity device, Dictionary<VimRef, string> tasks, Dictionary<string, string> failed, string user, CancellationToken ct)
    {
        var (until, done, pause) = (time.GetUtcNow() + Patience, 0, TimeSpan.FromMilliseconds(700));
        while (tasks.Count > 0 && time.GetUtcNow() < until)
        {
            await Task.Delay(pause, time, ct);
            pause = TimeSpan.FromSeconds(Math.Min(pause.TotalSeconds * 1.7, 5));
            var answer = await client.RunAsync(device, a => [Vim.Get(a, Vim.Props("Task", "info.state", "info.error", "info.cancelled"), tasks.Keys)], ct, user, manual: true);
            // Startet der Host gerade neu, antwortet er nicht mehr. Der Auftrag ist trotzdem angekommen.
            if (answer.FirstProblem is not null) return done;
            foreach (var t in Vim.Objects(answer.Reply(0)))
            {
                if (t.Text("info.state") is not ("success" or "error") || !tasks.Remove(t.Ref, out var id)) continue;
                if (t.Text("info.state") == "success") done++;
                else failed[id] = t.Yes("info.cancelled") == true ? "Der Auftrag wurde am Host abgebrochen." : Vim.Explain(t["info.error"]);
            }
        }
        return done;
    }
}
