using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Library;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Was ein Schritt ergab.</summary>
/// <param name="State">ok, failed, wait, end oder abort (beendet den Lauf als Fehler).</param>
/// <param name="Wake">Wann Bastion bei „wait“ wieder nachsieht.</param>
public sealed record StepResult(string State, string Message = "", WorkflowPending? Wait = null, DateTimeOffset? Wake = null)
{
    public const string Fine = "ok", Failed = "failed", Waits = "wait", End = "end", Abort = "abort";
    public static StepResult Ok(string message = "") => new(Fine, message);
    public static StepResult Bad(string message) => new(Failed, message);
}

/// <summary>Führt die einzelnen Schritte aus. Fast alles läuft über dieselben Funktionen wie in der Oberfläche, mit denselben Prüfungen und demselben Protokoll.</summary>
public sealed class WorkflowSteps(WorkflowEngine engine, AgentConnectionTracker tracker, ScriptLauncher launcher, ScriptVault scripts, Notifier notifier, WorkflowAi ai, IHttpClientFactory clients, DemoMode demo, TimeProvider time)
{
    public const string HttpClientName = "workflows";
    private const string NeedsDevice = "Dieser Schritt braucht ein Gerät, dieser Lauf hat keins.", NeedsAgent = "Dieser Schritt geht nur bei Geräten mit Agent.";
    private const int MaxAnswer = 16_000;

    // ---- Ausführen ----

    public async Task<StepResult> RunAsync(WorkflowContext c, WorkflowStep s, CancellationToken ct)
    {
        var kind = WorkflowCatalog.StepOf(s.Kind);
        if (kind is null) return StepResult.Bad($"Den Schritt „{s.Kind}“ gibt es nicht mehr.");
        if (kind.Device.Length > 0 && c.Device is null) return StepResult.Bad(NeedsDevice);
        if (kind.Device.Length > 0 && c.Device!.Cloud && s.Kind != "alarm") return StepResult.Bad("Dieser Schritt braucht ein Gerät. Dieser Lauf kam von einem Microsoft 365.");
        if (kind.Device == "agent" && c.Device!.Network) return StepResult.Bad(NeedsAgent);
        var now = time.GetUtcNow();
        string W(string key) => s.With.GetValueOrDefault(key) ?? "";
        string F(string key) => c.Fill(W(key));
        int N(string key, int usual) => int.TryParse(W(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : usual;
        bool On(string key) => W(key) == "true";
        var id = c.Device?.Id.ToString() ?? "";
        var net = c.Device?.Network == true;

        async Task<StepResult> Call(string op, string done, params (string, JsonNode?)[] args)
        {
            var (ok, message, _) = await c.CallAsync(op, ct, args);
            return ok ? StepResult.Ok(message.Length > 0 ? message : done) : StepResult.Bad(message);
        }
        // Aufträge an ein Gerät stehen offen im Protokoll, bis es fertig ist.
        async Task<StepResult> Order(string op, string done, int minutes, params (string, JsonNode?)[] args)
        {
            var last = await c.Db.AuditLog.MaxAsync(a => (long?)a.Id, ct) ?? 0;
            var (ok, message, _) = await c.CallAsync(op, ct, args);
            if (!ok) return StepResult.Bad(message);
            var (owner, actor, device) = (c.Owner.Id, c.Actor, c.Device!.Id);
            var jobs = await c.Db.AuditLog.AsNoTracking().Where(a => a.Id > last && a.AgentId == device && a.UserId == owner && a.UserName == actor && a.JobId != null && a.Success == null).Select(a => a.Id).ToListAsync(ct);
            return jobs.Count == 0 ? StepResult.Ok(message.Length > 0 ? message : done)
                : new(StepResult.Waits, message.Length > 0 ? message : "Läuft am Gerät.", new("audit", null, now.AddMinutes(minutes), now, Text: string.Join(',', jobs)), now.AddSeconds(5));
        }

        if (kind.Ready is { } ready) return await ScriptAsync(c, ready.Id.ToString(), W("values"), ready.Right, ct);
        switch (s.Kind)
        {
            // ---- Am Gerät ----
            case "job":
            {
                if (!Guid.TryParse(W("job"), out var job)) return StepResult.Bad("Der Job fehlt.");
                var (ok, message, _) = await c.CallAsync("run_jobs", ct, ("jobs", new JsonArray(job.ToString())), ("devices", id), ("outside", true));
                if (!ok) return StepResult.Bad(message);
                engine.Touch(c.Device!.Id, "job", c.Run);
                if (!On("wait")) return StepResult.Ok(message);
                var run = await c.Db.JobRuns.AsNoTracking().Where(r => r.JobId == job && r.AgentId == c.Device!.Id).OrderByDescending(r => r.CreatedUtc).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
                return run is { } r ? new(StepResult.Waits, "Job läuft.", new("job", [r], now.AddMinutes(Math.Max(1, N("minutes", 60)))), now.AddSeconds(5)) : StepResult.Bad("Der Job wurde für dieses Gerät nicht gestartet.");
            }
            case WorkflowCatalog.Script: return await ScriptAsync(c, W("script"), W("values"), Permissions.LibraryRun, ct);
            case "maintenance":
                engine.Touch(c.Device!.Id, "maintenance", c.Run);
                return await Call(net ? "set_network_device_maintenance" : "set_device_maintenance", W("op") == "end" ? "Wartung beendet." : "Wartung gestartet.", ("id", id), ("hours", W("op") == "end" ? 0 : Math.Clamp(N("hours", 1), 1, Maintenance.MaxHours)), ("note", F("note")));
            case "message": return await Call("send_device_message", "Nachricht geschickt.", ("id", id), ("title", F("title")), ("text", F("text")), ("later", On("later")));
            case "power": return await PowerAsync(c, W("op"), N("delay", 60), F("message"), W("back") != "false", ct);
            case "service":
                engine.Touch(c.Device!.Id, "check", c.Run);
                return await Order((W("op") switch { "start" => "start", "stop" => "stop", _ => "restart" }) + "_service", "Erledigt.", 5, ("id", id), ("name", F("name")));
            case "install":
                engine.Touch(c.Device!.Id, "inventory", c.Run);
                return await Order("install_package", "Installiert.", 120, ("package", W("package")), ("devices", id), ("version", F("version") is { Length: > 0 } v ? v : null), ("parameters", F("parameters") is { Length: > 0 } p ? p : null));
            case "uninstall": return await UninstallAsync(c, F("name"), ct);
            case "updates": return await UpdatesAsync(c, W("what"), Order, ct);
            case "scan":
                switch (W("what"))
                {
                    case "vuln": return await Call("start_vulnerability_scan", "Der Scan läuft.", ("level", "device"), ("target", id));
                    case "updates": return await Call("scan_updates", "Bastion sucht nach Updates.", ("id", id));
                    case "checks":
                        var checks = await c.Db.CheckStates.AsNoTracking().Where(x => x.DeviceId == c.Device!.Id).Select(x => x.CheckId).ToListAsync(ct);
                        engine.Touch(c.Device!.Id, "check", c.Run);
                        return checks.Count == 0 ? StepResult.Ok("Dieses Gerät hat keine Checks.") : await Call("run_checks", "Die Checks laufen.", ("id", id), ("ids", new JsonArray([.. checks.Select(x => (JsonNode)x.ToString())])));
                    default:
                        var before = await c.Db.Agents.AsNoTracking().Where(a => a.Id == c.Device!.Id).Select(a => a.LastInventoryUtc).FirstOrDefaultAsync(ct);
                        var asked = await Call("refresh_inventory", "Das Inventar wird gelesen.", ("id", id));
                        return asked.State == StepResult.Fine ? new(StepResult.Waits, asked.Message, new("inventory", null, now.AddMinutes(10), before), now.AddSeconds(10)) : asked;
                }

            // ---- In Bastion ----
            case "tag":
            {
                var tag = F("tag");
                engine.Touch(c.Device!.Id, "tag", c.Run);
                return W("op") == "remove" ? await Call(net ? "remove_network_device_tag" : "remove_device_tag", $"Tag „{tag}“ entfernt.", ("id", id), ("tag", tag)) : await Call(net ? "add_network_device_tag" : "add_device_tag", $"Tag „{tag}“ gesetzt.", ("id", id), ("tag", tag));
            }
            case "field": return await FieldAsync(c, s, F("value"), ct);
            case "move": return await Call("assign_device", "Gerät verschoben.", ("id", id), ("siteId", W("site")));
            case "alarm": return await AlarmAsync(c, W("which"), W("op"), N("hours", 4), F("note"), ct);
            case "assignment":
                engine.Touch(c.Device!.Id, "tag", c.Run);
                return await Call("exempt_from_assignment", W("op") == "remove" ? "Ausgenommen." : "Wieder aufgenommen.", ("rule", W("rule")), ("kind", "device"), ("id", id), ("note", $"{WorkflowContext.ActorPrefix}{c.Run.Name}"), ("remove", W("op") != "remove"));
            case WorkflowCatalog.Note: return await RecordAsync(c, F("title"), ct);
            case WorkflowCatalog.Remove:
                // Die Freigabe davor holt immer der Ablauf ein.
                return await Call("remove_device", "Gerät entfernt.", ("id", id), ("uninstall", W("uninstall") != "false"));

            // ---- Melden ----
            case WorkflowCatalog.Notify: return await NotifyAsync(c, s, F("title"), F("text"), ct);
            case WorkflowCatalog.Web: return await WebAsync(c, s, ct);
            case WorkflowCatalog.Ai: return ai.Start(c, W("model"), F("ask"), F("facts"));

            // ---- Ablauf ----
            case WorkflowCatalog.Wait: return new(StepResult.Waits, "", new("time", null, now.AddMinutes(N("minutes", 10))), now.AddMinutes(N("minutes", 10)));
            case WorkflowCatalog.Approve: return new(StepResult.Waits, F("text"), new("approval", null, now.AddHours(Math.Max(1, N("hours", 24))), Role: Guid.TryParse(W("role"), out var role) ? role : null, Text: F("text")), now.AddHours(Math.Max(1, N("hours", 24))));
            case WorkflowCatalog.End: return new(W("as") == "failed" ? StepResult.Abort : StepResult.End, F("message"));
            case WorkflowCatalog.Start:
            {
                var (child, problem) = await engine.CallAsync(c, W("workflow"), ct);
                if (child is null) return StepResult.Bad(problem ?? "Der Workflow ließ sich nicht starten.");
                return On("wait") ? new(StepResult.Waits, $"„{child.Name}“ läuft.", new("runs", [child.Id], now.AddDays(7)), now.AddSeconds(5)) : StepResult.Ok($"„{child.Name}“ gestartet.");
            }
            case WorkflowCatalog.Each:
            {
                var (ids, problem) = await engine.SpreadAsync(c, s, Math.Clamp(N("max", 25), 1, WorkflowRules.MaxDevices), Math.Max(1, N("wave", 5)), ct);
                return problem is not null ? StepResult.Bad(problem) : ids.Count == 0 ? StepResult.Ok("Kein Gerät passt.") : new(StepResult.Waits, ids.Count == 1 ? "1 Gerät" : $"{ids.Count} Geräte", new("each", ids, now.AddDays(30), Text: $"{Math.Max(1, N("wave", 5))}|{(W("stop") == "false" ? 0 : 1)}"), now.AddSeconds(5));
            }

            // ---- Active Directory ----
            case "adNew": case "adLeave": case "adGroups": case "adPassword": return await DirectoryAsync(c, s, ct);

            // ---- Netzwerk ----
            case "netBackup": return await BackupAsync(c, ct);
            case "netRestart":
            {
                if (W("backup") != "false" && await BackupAsync(c, ct) is { State: StepResult.Failed } bad) return StepResult.Bad($"Nicht neu gestartet, denn die Sicherung vorher ging nicht: {bad.Message}");
                if (!net) return await PowerAsync(c, "restart", 5, "", false, ct);
                return await IsMikroTikAsync(c, ct) ? await Call("mikrotik_act", "Der Router startet neu.", ("id", id), ("key", "reboot")) : await Call("control_router", "Der Router startet neu.", ("id", id), ("action", "reboot"));
            }
            case "netScan":
                engine.Touch(c.Device!.Id, "found", c.Run);
                return await Call("start_network_scan", "Das Gerät sucht im Netz.", ("id", id), ("local", true));

            case WorkflowCatalog.Any:
            {
                if (WorkflowRules.OperationOf(W("operation")) is not { } op) return StepResult.Bad($"Die Funktion „{W("operation")}“ gibt es nicht oder nicht für Workflows.");
                JsonObject? args;
                try { args = JsonNode.Parse(c.Fill(W("args") is { Length: > 0 } a ? a : "{}", WorkflowText.Target.Json)) as JsonObject; }
                catch (JsonException) { args = null; }
                if (args is null) return StepResult.Bad("Die Angaben der Funktion sind kein gültiges JSON-Objekt.");
                var (ok, message, json) = await c.CallAsync(op.Id, args, ct);
                if (ok && s.Save.Length > 0) Store(c, s.Save, message, json?.ToJsonString() ?? "");
                return ok ? StepResult.Ok(message.Length > 0 ? message : "Erledigt.") : StepResult.Bad(message);
            }
            default: return StepResult.Bad($"Den Schritt „{s.Kind}“ kennt Bastion nicht.");
        }
    }

    private static void Store(WorkflowContext c, string name, string message, string body)
    {
        c.Data.Results[name] = WorkflowText.Clip(body.Length > 0 ? body : message, MaxAnswer);
        c.Data.Results[name + ".meldung"] = WorkflowText.Clip(message, 1000);
    }

    // ---- Nach dem Warten ----

    public async Task<StepResult> ResumeAsync(WorkflowContext c, WorkflowStep s, WorkflowPending w, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var late = w.Until is { } until && now >= until;
        StepResult Again(int seconds, string message = "") => new(StepResult.Waits, message, w, now.AddSeconds(seconds) is var at && w.Until is { } u && at > u ? u : at);
        var age = now - c.Run.StartedUtc;
        var poll = age < TimeSpan.FromMinutes(5) ? 5 : age < TimeSpan.FromHours(1) ? 20 : 60;
        switch (w.Kind)
        {
            case "time": return late ? StepResult.Ok("Weiter.") : Again(poll);
            case "job":
            {
                var run = await c.Db.JobRuns.AsNoTracking().Where(r => r.Id == w.Ids![0]).Select(r => new { r.State, r.FinishedUtc, r.Message, r.Output, r.Errors }).FirstOrDefaultAsync(ct);
                if (run is null) return StepResult.Bad("Den Lauf des Jobs gibt es nicht mehr.");
                if (run.FinishedUtc is null && run.State is JobRunEntity.Waiting or JobRunEntity.Running) return late ? StepResult.Bad("Der Job wurde nicht rechtzeitig fertig.") : Again(poll);
                if (s.Save.Length > 0) { Store(c, s.Save, run.Message, run.Output); c.Data.Results[s.Save + ".status"] = run.State; }
                return run.State is JobRunEntity.Ok or JobRunEntity.Warning ? StepResult.Ok(run.Message.Length > 0 ? run.Message : "Fertig.") : StepResult.Bad(run.Message.Length > 0 ? run.Message : run.State == JobRunEntity.Expired ? "Das Gerät war nicht rechtzeitig da." : "Der Job ist fehlgeschlagen.");
            }
            case "script":
            {
                var run = await c.Db.ScriptRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == w.Ids![0], ct);
                if (run is null) return StepResult.Bad("Den Lauf des Skripts gibt es nicht mehr.");
                if (run.FinishedUtc is null) return ScriptLauncher.Lost(run, now) ? StepResult.Bad(ScriptLauncher.LostText) : Again(age < TimeSpan.FromMinutes(1) ? 2 : poll);
                Results(c, s.Save, run);
                return run.State == ScriptOutcome.Bad ? StepResult.Bad(run.Problem ?? run.Message) : StepResult.Ok(run.Message);
            }
            case "ai":
            {
                if (ai.Take(c.Run.Id) is not { } answer) return Again(2);
                if (answer.Problem is { } wrong) return StepResult.Bad(wrong);
                if (s.Save.Length > 0) c.Data.Results[s.Save] = WorkflowText.Clip(answer.Text, 4000);
                return StepResult.Ok(answer.Text);
            }
            case "audit":
            {
                var ids = w.Text!.Split(',').Select(long.Parse).ToList();
                var rows = await c.Db.AuditLog.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Success, a.Error, a.Details }).ToListAsync(ct);
                if (rows.Any(r => r.Success is null)) return late ? StepResult.Bad("Das Gerät wurde nicht rechtzeitig fertig.") : Again(poll);
                return rows.Find(r => r.Success == false) is { } bad ? StepResult.Bad(bad.Error.Length > 0 ? bad.Error : AuditResults.UnknownError) : StepResult.Ok(rows.Count == 1 && rows[0].Details.Length is > 0 and < 200 ? rows[0].Details : "Fertig.");
            }
            case "inventory":
            {
                var at = await c.Db.Agents.AsNoTracking().Where(a => a.Id == c.Run.DeviceId).Select(a => a.LastInventoryUtc).FirstOrDefaultAsync(ct);
                return at is not null && at > (w.Since ?? DateTimeOffset.MinValue) ? StepResult.Ok("Das Inventar ist neu.") : late ? StepResult.Bad("Das Inventar kam nicht rechtzeitig an.") : Again(10);
            }
            case "online":
            {
                // Erst muss es weg gewesen sein, sonst zählt die Verbindung von vor dem Neustart.
                var since = tracker.ConnectedSince(c.Run.DeviceId!.Value);
                return since is { } at && at > (w.Since ?? DateTimeOffset.MinValue) ? StepResult.Ok("Das Gerät ist wieder da.") : late ? StepResult.Bad("Das Gerät kam nicht rechtzeitig zurück.") : Again(10);
            }
            case "runs":
            {
                var runs = await c.Db.WorkflowRuns.AsNoTracking().Where(r => w.Ids!.Contains(r.Id)).Select(r => new { r.State, r.Message }).ToListAsync(ct);
                if (runs.Any(r => WorkflowRunEntity.Open.Contains(r.State))) return late ? StepResult.Bad("Der andere Workflow wurde nicht rechtzeitig fertig.") : Again(poll);
                return runs.Find(r => r.State is WorkflowRunEntity.Failed or WorkflowRunEntity.Stopped) is { } bad ? StepResult.Bad(bad.Message) : StepResult.Ok("Fertig.");
            }
            case "each": return await engine.WaveAsync(c, w, ct) ?? Again(poll);
            default: return StepResult.Bad("Bastion weiß nicht mehr, worauf der Schritt gewartet hat.");
        }
    }

    // ---- Einzelne Schritte ----

    private async Task<StepResult> ScriptAsync(WorkflowContext c, string script, string valuesJson, string right, CancellationToken ct)
    {
        var known = launcher.Index.Find(script);
        if (ScriptIndex.UnusableInWorkflow(known) is { } unusable) return StepResult.Bad(unusable);
        if (!c.Access.Has(right, c.Device!.CustomerId)) return StepResult.Bad(Api.ApiRunner.Denied);
        var agent = await c.Db.Agents.AsNoTracking().FirstAsync(a => a.Id == c.Device!.Id, ct);
        Dictionary<string, ScriptValue> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in ScriptIndex.Parse(valuesJson))
        {
            if (value.Mode != ScriptValue.Fixed) { values[key] = value; continue; }
            var input = known!.Definition!.Inputs.FirstOrDefault(i => i.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (input is null) continue;
            // Der Befehl nach dem Verteilen von Dateien läuft in einer Shell. Text aus Mails, Webadressen oder Meldungen hat dort nichts verloren.
            if (known.Block?.Key == "files" && input.Name == "danach") { values[key] = value; continue; }
            if (input.Type != ScriptTypes.Password) { values[key] = new(ScriptValue.Fixed, c.Fill(value.Value)); continue; }
            var plain = ScriptVault.Sealed(value.Value) ? value.Value : c.Secret(value.Value);
            if (plain is null) return StepResult.Bad($"Für „{input.Label}“ fehlt das Kennwort aus dem Formular.");
            values[key] = new(ScriptValue.Fixed, ScriptVault.Sealed(plain) ? plain : scripts.Seal(known.Id, input.Name, plain));
        }
        // Eingesetzte Werte prüft Bastion wie von Hand eingetippte: Typ, Länge und Auswahl.
        var (clean, problem) = launcher.Index.Clean(known!, values);
        if (problem is not null) return StepResult.Bad(problem);
        engine.Touch(agent.Id, "field", c.Run);
        var (run, wrong) = await launcher.StartAsync(ScriptUse.Of(known)!, agent, clean, ScriptRunEntity.ByHand, ct, c.Actor);
        return run is null ? StepResult.Bad(wrong ?? "Das Skript ließ sich nicht starten.") : new(StepResult.Waits, "Skript läuft.", new("script", [run.Id]), time.GetUtcNow().AddSeconds(2));
    }

    private static void Results(WorkflowContext c, string save, ScriptRunEntity run)
    {
        if (save.Length == 0) return;
        foreach (var key in c.Data.Results.Keys.Where(k => k == save || k.StartsWith(save + ".", StringComparison.Ordinal)).ToList()) c.Data.Results.Remove(key);
        var (text, root) = ScriptResults.Split(run.Output);
        c.Data.Results[save] = WorkflowText.Clip(run.Message, 1000);
        c.Data.Results[save + ".status"] = run.State;
        c.Data.Results[save + ".meldung"] = WorkflowText.Clip(run.Message, 1000);
        c.Data.Results[save + ".ausgabe"] = WorkflowText.Clip(text, MaxAnswer);
        if (ScriptResults.DataOf(root) is not { ValueKind: JsonValueKind.Object } data) return;
        foreach (var p in data.EnumerateObject().Take(100)) c.Data.Results.TryAdd($"{save}.{p.Name}", WorkflowText.Clip(p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText(), 4000));
    }

    private async Task<StepResult> PowerAsync(WorkflowContext c, string op, int delay, string message, bool back, CancellationToken ct)
    {
        var (now, id) = (time.GetUtcNow(), c.Device!.Id);
        engine.Touch(id, "online", c.Run);
        var online = tracker.IsConnected(id);
        if (op == "wake" && online) return StepResult.Ok("Das Gerät ist schon an.");
        var (ok, said, _) = op == "wake" ? await c.CallAsync("wake_device", ct, ("id", id.ToString())) : await c.CallAsync("power_device", ct, ("id", id.ToString()), ("mode", op == "shutdown" ? "shutdown" : "restart"), ("delay", Math.Clamp(delay, 0, 86400)), ("message", message.Length > 0 ? message : null));
        if (!ok) return StepResult.Bad(said);
        return back && op != "shutdown" ? new(StepResult.Waits, "Wartet auf das Gerät.", new("online", null, now.AddSeconds(delay).AddMinutes(30), now), now.AddSeconds(20)) : StepResult.Ok(said.Length > 0 ? said : "Erledigt.");
    }

    private async Task<StepResult> UninstallAsync(WorkflowContext c, string name, CancellationToken ct)
    {
        name = name.Trim();
        var open = name.EndsWith('*');
        var plain = name.TrimEnd('*').Trim();
        if (plain.Length < 3) return StepResult.Bad("Der Name des Programms ist zu kurz, mindestens drei Zeichen.");
        var id = c.Device!.Id.ToString();
        var (ok, message, json) = await c.CallAsync("device_software", ct, ("id", id));
        if (!ok) return StepResult.Bad(message);
        var hits = WorkflowContext.Rows(json, "software", "rows").Where(r => WorkflowContext.Text(r, "name") is var n && (open ? n.StartsWith(plain, StringComparison.OrdinalIgnoreCase) : n.Equals(plain, StringComparison.OrdinalIgnoreCase))).ToList();
        if (hits.Count == 0) return StepResult.Ok($"„{name}“ ist nicht installiert.");
        if (hits.Count > 10) return StepResult.Bad($"„{name}“ passt auf {hits.Count} Programme. Schreibe den Namen genauer.");
        engine.Touch(c.Device.Id, "inventory", c.Run);
        List<string> done = [];
        foreach (var hit in hits)
        {
            var title = WorkflowContext.Text(hit, "name");
            var (fine, said, _) = await c.CallAsync("uninstall_program", ct, ("id", id), ("app", WorkflowContext.Text(hit, "id")), ("name", title));
            if (!fine) return StepResult.Bad($"{title}: {said}");
            done.Add(title);
        }
        return StepResult.Ok($"Deinstallation gestartet: {string.Join(", ", done)}");
    }

    private async Task<StepResult> UpdatesAsync(WorkflowContext c, string what, Func<string, string, int, (string, JsonNode?)[], Task<StepResult>> order, CancellationToken ct)
    {
        var id = c.Device!.Id;
        engine.Touch(id, "inventory", c.Run);
        if (what == "system")
        {
            var (ok, message, json) = await c.CallAsync("device_updates", ct, ("id", id.ToString()));
            if (!ok) return StepResult.Bad(message);
            var updates = WorkflowContext.Rows(json, "available").Select(r => WorkflowContext.Text(r, "id")).Where(x => x.Length > 0).ToList();
            return updates.Count == 0 ? StepResult.Ok("Es stehen keine Updates aus.") : await order("install_updates", "Updates installiert.", 240, [("id", id.ToString()), ("ids", new JsonArray([.. updates.Select(u => (JsonNode)u)])), ("count", updates.Count)]);
        }
        List<string> groups;
        if (what == "trigger")
        {
            if (c.Data.Group is not { Length: > 0 } group) return StepResult.Bad("Dieser Lauf kam nicht von einer Schwachstelle.");
            groups = [group];
        }
        else groups = await c.Db.VulnFindings.AsNoTracking().Join(c.Db.VulnPrograms.Where(p => p.AgentId == id && p.IgnoredBy == null), f => f.ProgramId, p => p.Id, (f, p) => new { f.Cve, p.Group }).Join(c.Db.VulnCves.Where(v => v.Severity >= 4), x => x.Cve, v => v.Id, (x, _) => x.Group).Distinct().Take(50).ToListAsync(ct);
        if (groups.Count == 0) return StepResult.Ok("Es gibt keine kritischen Schwachstellen.");
        List<string> wrong = [];
        foreach (var group in groups)
        {
            var result = await order("fix_vulnerabilities", "", 0, [("group", group), ("ids", new JsonArray(id.ToString()))]);
            if (result.State == StepResult.Failed) wrong.Add(result.Message);
        }
        return wrong.Count == groups.Count ? StepResult.Bad(wrong[0]) : StepResult.Ok(wrong.Count == 0 ? $"{groups.Count} Programme werden aktualisiert." : $"{groups.Count - wrong.Count} von {groups.Count} Programmen werden aktualisiert. {wrong[0]}");
    }

    private async Task<StepResult> FieldAsync(WorkflowContext c, WorkflowStep s, string value, CancellationToken ct)
    {
        if (!Guid.TryParse(s.With.GetValueOrDefault("field"), out var id) || await c.Db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct) is not { } field) return StepResult.Bad("Das eigene Feld gibt es nicht mehr.");
        if (field.Type == "password") return StepResult.Bad("Felder für Kennwörter füllt ein Workflow nicht.");
        // Das Feld kann am Gerät stehen, sonst am Standort oder am Kunden.
        var (scope, target) = field.Targets.Contains("customer") && field.Targets.Count == 1 ? ("customer", c.Device!.CustomerId) : field.Targets.Contains("site") && !CustomFields.CustomFieldRules.ForDevices(field) ? ("site", c.Device!.SiteId) : ("device", c.Device!.Id);
        if (target is not { } at) return StepResult.Bad("Das Gerät hat keinen Kunden oder Standort, an dem das Feld steht.");
        if (s.With.GetValueOrDefault("empty") == "true" && await c.Db.CustomFieldValues.AnyAsync(v => v.FieldId == id && v.TargetId == at, ct)) return StepResult.Ok("Das Feld ist schon gefüllt.");
        engine.Touch(c.Device!.Id, "field", c.Run);
        var (ok, message, _) = await c.CallAsync("set_field_value", ct, ("scope", scope), ("targetId", at.ToString()), ("fieldId", id.ToString()), ("value", value));
        return ok ? StepResult.Ok(value.Length == 0 ? $"„{field.Name}“ geleert." : $"„{field.Name}“ = „{WorkflowText.Clip(value, 200)}“") : StepResult.Bad(message);
    }

    private async Task<StepResult> AlarmAsync(WorkflowContext c, string which, string op, int hours, string note, CancellationToken ct)
    {
        var id = c.Device!.Id;
        var open = await c.Db.CheckAlarms.AsNoTracking().Where(a => a.DeviceId == id && a.EndedUtc == null && a.CheckId != null).Select(a => a.CheckId!.Value).Distinct().ToListAsync(ct);
        var items = open.Select(x => $"{x}:{id}").ToList();
        if (which == "trigger")
        {
            if (c.Data.Alarms.Count == 0) return StepResult.Bad("Dieser Lauf kam nicht von einem Alarm.");
            items = [.. items.Intersect(c.Data.Alarms, StringComparer.OrdinalIgnoreCase)];
        }
        engine.Touch(id, "alarm", c.Run);
        JsonArray List(IEnumerable<string> of) => new([.. of.Select(x => (JsonNode)x)]);
        List<string> said = [];
        if (items.Count > 0)
        {
            var (ok, message, _) = op == "snooze" ? await c.CallAsync("snooze_alarms", ct, ("items", List(items)), ("until", time.GetUtcNow().AddHours(Math.Clamp(hours, 1, 8760)).ToString("O", CultureInfo.InvariantCulture)), ("note", note)) : await c.CallAsync("acknowledge_alarms", ct, ("items", List(items)), ("note", note));
            if (!ok) return StepResult.Bad(message);
            said.Add(message);
        }
        if (op == "close" && await c.Db.JobAlarms.AsNoTracking().Where(a => a.AgentId == id).Select(a => a.JobId).Distinct().ToListAsync(ct) is { Count: > 0 } jobs)
        {
            var (ok, message, _) = await c.CallAsync("acknowledge_job_failures", ct, ("items", List(jobs.Select(j => $"{j}:{id}"))), ("older", true), ("note", note));
            if (!ok) return StepResult.Bad(message);
            said.Add(message);
        }
        return StepResult.Ok(said.Count == 0 ? "Es gibt keinen offenen Alarm mehr." : string.Join(" ", said.Where(x => x.Length > 0)));
    }

    /// <summary>Stand des Geräts als Text, damit er das Gerät überlebt.</summary>
    private async Task<StepResult> RecordAsync(WorkflowContext c, string title, CancellationToken ct)
    {
        var a = await c.Db.Agents.AsNoTracking().FirstAsync(x => x.Id == c.Device!.Id, ct);
        var de = CultureInfo.GetCultureInfo("de-DE");
        string When(DateTimeOffset? at) => at is { } t ? TimeZoneInfo.ConvertTime(t, TimeZoneInfo.Local).ToString("dd.MM.yyyy HH:mm", de) : "unbekannt";
        var text = new StringBuilder();
        void Line(string label, string? value) { if (!string.IsNullOrWhiteSpace(value)) text.Append(label).Append(": ").AppendLine(value); }
        void Head(string label) => text.AppendLine().AppendLine(label).AppendLine(new string('-', label.Length));
        text.AppendLine(title);
        text.AppendLine();
        Line("Gerät", a.Hostname); Line("Computername", a.SystemHostname); Line("Kunde", c.Device!.Customer); Line("Standort", c.Device.Site); Line("Betriebssystem", $"{a.OsDescription} {a.OsDisplayVersion} {a.OsBuild}".Trim()); Line("Hersteller und Modell", $"{a.Manufacturer} {a.Model}".Trim());
        Line("Seriennummer", a.SerialNumber); Line("Prozessor", a.CpuModel); Line("Arbeitsspeicher", a.TotalMemoryBytes > 0 ? $"{Math.Round(a.TotalMemoryBytes / 1073741824d)} GB" : null); Line("Domäne", a.Domain); Line("IP", Pages.IndexModel.LanIp(a.NetworkJson)); Line("Letzter Benutzer", a.LastUser);
        Line("In Bastion seit", When(a.CreatedUtc)); Line("Zuletzt gesehen", When(a.LastSeenUtc)); Line("Letztes Inventar", When(a.LastInventoryUtc)); Line("Agent", a.AgentVersion); Line("Tags", string.Join(", ", a.Tags)); Line("Notizen", a.Notes);
        var fields = await c.Db.CustomFields.AsNoTracking().Where(f => f.Type != "password").ToDictionaryAsync(f => f.Id, ct);
        var values = await c.Db.CustomFieldValues.AsNoTracking().Where(v => v.TargetId == a.Id).ToListAsync(ct);
        if (values.Exists(v => fields.ContainsKey(v.FieldId)))
        {
            Head("Eigene Felder");
            foreach (var v in values) if (fields.TryGetValue(v.FieldId, out var f)) Line(f.Name, CustomFields.CustomFieldRules.Display(f, v.Value));
        }
        var software = Assignments.AssignmentLoader.ParseSoftware(a.SoftwareJson);
        if (software.Count > 0)
        {
            Head($"Programme ({software.Count})");
            foreach (var (name, version) in software.OrderBy(x => x.Item1, StringComparer.CurrentCultureIgnoreCase)) text.AppendLine($"{name} {version}".Trim());
        }
        var record = new WorkflowRecordEntity { Id = Guid.NewGuid(), RunId = c.Run.Id, DeviceId = a.Id, CustomerId = c.Device.CustomerId, Device = a.Hostname, Place = c.Device.Place, By = c.Actor, Text = WorkflowText.Clip(text.ToString(), 500_000), AtUtc = time.GetUtcNow() };
        c.Db.WorkflowRecords.Add(record);
        await c.Db.SaveChangesAsync(ct);
        return StepResult.Ok($"Festgehalten mit {software.Count} Programmen.");
    }

    // ---- Melden ----

    private async Task<StepResult> NotifyAsync(WorkflowContext c, WorkflowStep s, string title, string text, CancellationToken ct)
    {
        string W(string key) => s.With.GetValueOrDefault(key) ?? "";
        var (to, now) = (W("to"), time.GetUtcNow());
        var target = to switch { "role" => "role:" + W("role"), "user" => "user:" + W("user"), "owner" => "user:" + c.Owner.Id, _ => "team" };
        if (W("collect") is "hour" or "day")
        {
            var collect = W("collect");
            var local = time.GetLocalNow();
            var due = collect == "hour" ? new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset).AddHours(1) : new WorkflowSchedule("times", Times: ["08:00"]).Next(now, TimeZoneInfo.Local)!.Value;
            c.Db.WorkflowDigests.Add(new() { Id = Guid.NewGuid(), WorkflowId = c.Run.WorkflowId, Name = c.Run.Name, To = target, Text = WorkflowText.Clip(text, 1000), AtUtc = now, DueUtc = due.ToUniversalTime() });
            await c.Db.SaveChangesAsync(ct);
            return StepResult.Ok(collect == "hour" ? "Kommt mit der nächsten Sammelmeldung." : "Kommt mit der Sammelmeldung um 8 Uhr.");
        }
        return await SendAsync(c.Db, target, title, text, c.Device?.Link ?? "/workflows", c.Device?.CustomerId, ct) is { } problem ? StepResult.Bad(problem) : StepResult.Ok("Geschickt.");
    }

    /// <summary>Schickt eine Meldung an einen Benutzer, eine Rolle oder alle eingerichteten Wege.</summary>
    /// <param name="customer">Nur wer diesen Kunden sehen darf, bekommt sie in Bastion.</param>
    /// <returns>null = geschickt, sonst der Grund.</returns>
    public async Task<string?> SendAsync(BastionDbContext db, string target, string title, string text, string link, Guid? customer, CancellationToken ct)
    {
        title = WorkflowText.Clip(title, 200);
        text = WorkflowText.Clip(text, 3000);
        if (target == "team")
        {
            if (demo.Enabled) return null; // dort geht nichts hinaus
            if (!notifier.Settings.Any) return "Es ist kein Weg eingerichtet. Trage unter Einstellungen → Benachrichtigungen einen ein.";
            notifier.Send(new("workflow", title, text));
            return null;
        }
        var (kind, id) = (target.Split(':')[0], Guid.TryParse(target.Split(':')[^1], out var g) ? g : Guid.Empty);
        var users = await db.Users.AsNoTracking().Where(u => !u.Disabled && (kind == "role" ? u.RoleId == id : u.Id == id)).Select(u => u.Id).ToListAsync(ct);
        List<WorkflowNoticeEntity> list = [];
        foreach (var user in users)
        {
            if (customer is not null && !new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, user, ct)).Has(Permissions.DevicesView, customer)) continue;
            list.Add(new() { Id = Guid.NewGuid(), UserId = user, Title = title, Text = text, Link = link, AtUtc = time.GetUtcNow() });
        }
        if (list.Count == 0) return "Es gibt niemanden, der diese Meldung bekommen darf.";
        db.WorkflowNotices.AddRange(list);
        await db.SaveChangesAsync(ct);
        return null;
    }

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-RMM");
        client.MaxResponseContentBufferSize = 1024 * 1024;
    }

    /// <summary>Ruft nichts auf, was nur der Server selbst erreicht: eigene Adresse und link-lokale Dienste wie die Metadaten eines Mietservers. Geprüft wird die Adresse, zu der wirklich verbunden wird.</summary>
    public static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5), UseProxy = false,
        ConnectCallback = async (context, ct) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
            if (addresses.FirstOrDefault(a => !Closed(a)) is not { } address) throw new HttpRequestException("Diese Adresse ist gesperrt.");
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct); return new NetworkStream(socket, true); }
            catch { socket.Dispose(); throw; }
        },
    };

    internal static bool Closed(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        return IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) || a.IsIPv6LinkLocal || a.IsIPv6Multicast || a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is [169, 254, ..] or [>= 224, ..];
    }

    private static readonly JsonSerializerOptions Loose = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private async Task<StepResult> WebAsync(WorkflowContext c, WorkflowStep s, CancellationToken ct)
    {
        if (demo.Enabled) return StepResult.Bad("In der Demo ruft Bastion keine Webadressen auf.");
        string W(string key) => s.With.GetValueOrDefault(key) ?? "";
        if (!Uri.TryCreate(c.Fill(W("url"), WorkflowText.Target.Url), UriKind.Absolute, out var uri)) return StepResult.Bad("Die Webadresse ist ungültig.");
        using var request = new HttpRequestMessage(new(W("method") is { Length: > 0 } m ? m : "POST"), uri);
        if (W("method") != "GET")
        {
            var body = W("body") is { Length: > 0 } own ? c.Fill(own, WorkflowText.Target.Json) : JsonSerializer.Serialize(Told(c), Loose);
            request.Content = new StringContent(body, Encoding.UTF8, body.TrimStart() is ['{' or '[', ..] ? "application/json" : "text/plain");
        }
        if (W("secret") is { Length: > 0 } secret)
        {
            if (c.Vault.Open(secret) is not { } plain) return StepResult.Bad("Die Kopfzeile ist nicht mehr lesbar. Trage sie neu ein.");
            request.Headers.TryAddWithoutValidation("Authorization", plain);
        }
        try
        {
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct);
            var text = Bastion.Shared.Contracts.CleanText.Of(await response.Content.ReadAsStringAsync(ct));
            var status = (int)response.StatusCode;
            if (s.Save.Length > 0) { Store(c, s.Save, $"HTTP {status}", text ?? ""); c.Data.Results[s.Save + ".status"] = status.ToString(CultureInfo.InvariantCulture); }
            return response.IsSuccessStatusCode ? StepResult.Ok($"Antwort: HTTP {status}") : StepResult.Bad($"{uri.Host} antwortete mit HTTP {status}.");
        }
        catch (HttpRequestException ex) when (ex.Message == "Diese Adresse ist gesperrt." || ex.InnerException?.Message == "Diese Adresse ist gesperrt.") { return StepResult.Bad("Diese Adresse ist gesperrt, denn sie zeigt auf den Bastion-Server selbst."); }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException && !ct.IsCancellationRequested) { return StepResult.Bad($"{uri.Host} ist nicht erreichbar."); }
    }

    /// <summary>Was eine Webadresse ohne eigenen Inhalt bekommt.</summary>
    private static Dictionary<string, object?> Told(WorkflowContext c) => new()
    {
        ["workflow"] = c.Run.Name, ["trigger"] = c.Run.Trigger, ["reason"] = c.Run.Reason, ["run"] = c.Run.Id,
        ["device"] = c.Device is { } d ? new { id = d.Id, name = d.Name, customer = d.Customer, site = d.Site, network = d.Network, microsoft365 = d.Cloud } : null, ["data"] = c.Data.Trigger, ["input"] = c.Data.Input, ["results"] = c.Data.Results,
    };

    // ---- Netzwerkgeräte ----

    private static Task<bool> IsMikroTikAsync(WorkflowContext c, CancellationToken ct) => c.Db.NetworkDevices.AnyAsync(d => d.Id == c.Device!.Id && d.Rest, ct);

    private static async Task<StepResult> BackupAsync(WorkflowContext c, CancellationToken ct)
    {
        if (c.Device!.Network && !await IsMikroTikAsync(c, ct)) return StepResult.Bad("Bastion kann die Konfiguration dieses Geräts nicht sichern. Schalte „Vorher die Konfiguration sichern“ aus, wenn es trotzdem neu starten soll.");
        if (!c.Device.Network && await c.Db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == c.Device.Id, ct) is { } agent && !SmallAgents.IsFirewall(agent)) return StepResult.Bad("Eine Konfiguration sichert Bastion nur bei OPNsense, pfSense und MikroTik.");
        var (ok, message, _) = await c.CallAsync(c.Device.Network ? "mikrotik_create_backup" : "create_config_backup", ct, ("id", c.Device.Id.ToString()));
        return ok ? StepResult.Ok(message.Length > 0 ? message : "Konfiguration gesichert.") : StepResult.Bad(message);
    }

    // ---- Active Directory ----

    private static async Task<StepResult> DirectoryAsync(WorkflowContext c, WorkflowStep s, CancellationToken ct)
    {
        string W(string key) => s.With.GetValueOrDefault(key) ?? "";
        string F(string key) => c.Fill(W(key)).Trim();
        var dc = W("dc") is { Length: > 0 } chosen ? chosen : c.Device is { Network: false } own ? own.Id.ToString() : "";
        if (dc.Length == 0) return StepResult.Bad("Wähle im Schritt einen Domänencontroller.");

        var domain = "";
        async Task<(string? Id, string? Problem)> Find(string kind, string name)
        {
            var (ok, message, json) = await c.CallAsync("list_directory_objects", ct, ("id", dc), ("scope", "all"), ("q", name));
            if (!ok) return (null, message);
            var hits = WorkflowContext.Rows(json, "rows").Where(r => WorkflowContext.Text(r, "kind") == kind && (kind == "user" ? [WorkflowContext.Text(r, "sam")] : new[] { WorkflowContext.Text(r, "name"), WorkflowContext.Text(r, "sam"), $"{WorkflowContext.Text(r, "place")}/{WorkflowContext.Text(r, "name")}" }).Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
            // Der Pfad beginnt mit der Domäne.
            if (hits.Count > 0) domain = WorkflowContext.Text(hits[0], "place").Split('/')[0];
            return hits.Count switch
            {
                1 => (WorkflowContext.Text(hits[0], "id"), null),
                0 => (null, kind switch { "user" => $"Das Konto „{name}“ gibt es in der Domäne nicht.", "group" => $"Die Gruppe „{name}“ gibt es in der Domäne nicht.", _ => $"Den Ordner „{name}“ gibt es in der Domäne nicht." }),
                _ => (null, $"„{name}“ gibt es in der Domäne mehrmals. Schreibe den ganzen Pfad."),
            };
        }
        async Task<(JsonArray Ids, string? Problem)> Groups(string names)
        {
            JsonArray ids = [];
            foreach (var name in names.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(100))
            {
                var (id, problem) = await Find("group", name);
                if (id is null) return (ids, problem);
                ids.Add((JsonNode)id);
            }
            return (ids, null);
        }

        var user = F("user");
        if (user.Length == 0) return StepResult.Bad("Der Anmeldename fehlt.");
        if (s.Kind == "adNew")
        {
            if (c.Secret(W("password")) is not { Length: > 0 } password) return StepResult.Bad("Das Startkennwort fehlt. Nimm eine Eingabe vom Typ „Kennwort“ im Formular.");
            var (folder, noFolder) = await Find("ou", F("folder"));
            if (folder is null) return StepResult.Bad(noFolder!);
            string first = F("first"), last = F("last"), full = $"{first} {last}".Trim();
            if (full.Length == 0) return StepResult.Bad("Vorname und Nachname fehlen.");
            var fields = new JsonObject { ["displayName"] = new JsonArray(full) };
            if (first.Length > 0) fields["givenName"] = new JsonArray(first);
            if (last.Length > 0) fields["sn"] = new JsonArray(last);
            var (groups, noGroup) = await Groups(F("groups"));
            if (noGroup is not null) return StepResult.Bad(noGroup);
            var (ok, message, _) = await c.CallAsync("create_directory_object", ct, ("id", dc), ("password", password), ("data", new JsonObject
            {
                ["kind"] = "user", ["name"] = full, ["target"] = folder, ["sam"] = user, ["upn"] = domain.Length > 0 ? $"{user}@{domain}" : null, ["fields"] = fields, ["enabled"] = true, ["mustChange"] = true, ["groups"] = groups,
            }));
            return ok ? StepResult.Ok($"Konto „{user}“ angelegt.") : StepResult.Bad(message);
        }
        var (person, unknown) = await Find("user", user);
        if (person is null) return StepResult.Bad(unknown!);
        JsonArray ids = [(JsonNode)person];
        switch (s.Kind)
        {
            case "adPassword":
            {
                if (c.Secret(W("password")) is not { Length: > 0 } password) return StepResult.Bad("Das neue Kennwort fehlt. Nimm eine Eingabe vom Typ „Kennwort“ im Formular.");
                var (ok, message, _) = await c.CallAsync("reset_directory_password", ct, ("id", dc), ("ids", ids), ("password", password), ("data", new JsonObject { ["mustChange"] = W("change") != "false", ["unlock"] = W("unlock") != "false" }));
                return ok ? StepResult.Ok($"Kennwort von „{user}“ zurückgesetzt.") : StepResult.Bad(message);
            }
            case "adGroups":
            {
                var (groups, problem) = await Groups(F("groups"));
                if (problem is not null) return StepResult.Bad(problem);
                if (groups.Count == 0) return StepResult.Bad("Die Gruppen fehlen.");
                var (ok, message, _) = await c.CallAsync(W("op") == "remove" ? "remove_from_directory_groups" : "add_to_directory_groups", ct, ("id", dc), ("ids", ids), ("data", new JsonObject { ["groups"] = groups }));
                return ok ? StepResult.Ok(message.Length > 0 ? message : "Gruppen geändert.") : StepResult.Bad(message);
            }
            default:
            {
                var (ok, message, _) = await c.CallAsync("offboard_directory_user", ct, ("id", dc), ("ids", ids), ("logoff", W("logoff") != "false"), ("data", new JsonObject { ["enabled"] = false, ["scramble"] = true, ["quitAll"] = W("groups") != "false", ["note"] = F("note") }));
                return ok ? StepResult.Ok(message.Length > 0 ? message : $"„{user}“ ist ausgeschieden.") : StepResult.Bad(message);
            }
        }
    }
}
