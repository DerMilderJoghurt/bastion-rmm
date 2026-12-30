using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Api;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Zeile im Verlauf eines Laufs.</summary>
/// <param name="State">ok, failed, wait, skip oder note.</param>
public sealed record WorkflowLog(string Number, string Kind, [property: AsIs] string Title, [property: AsIs] string More, string State, [property: AsIs] string Message, DateTimeOffset At, long Ms = 0)
{
    public static List<WorkflowLog> Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<List<WorkflowLog>>(json ?? "[]", WorkflowDefinition.Options) ?? []; }
        catch (JsonException) { return []; }
    }
}

/// <summary>Ein Ziel, für das ein Lauf beginnen soll.</summary>
/// <param name="Device">null = ohne Gerät.</param>
public sealed record WorkflowTarget(Guid? Device, string Trigger, string Reason, IReadOnlyDictionary<string, string>? Values = null, IReadOnlyList<string>? Alarms = null, string? Group = null, IReadOnlyList<Guid>? Chain = null, Guid? Customer = null);

/// <summary>Not-Aus und Aufbewahrung.</summary>
public sealed class WorkflowSettings
{
    private const string Key = "workflows.stop";
    public sealed record StopInfo(string By, DateTimeOffset At);
    private volatile StopInfo? _stop;
    /// <summary>Gesetzt = kein Workflow läuft.</summary>
    public StopInfo? Stopped => _stop;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { _stop = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<StopInfo>(json); }
        catch (JsonException) { _stop = null; }
    }

    public async Task SetAsync(BastionDbContext db, StopInfo? stop, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new() { Key = Key });
        row.Value = stop is null ? "" : JsonSerializer.Serialize(stop);
        // Was während des Not-Aus passiert ist, holt Bastion danach nicht nach.
        if (stop is null) await db.WorkflowMarks.ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        _stop = stop;
    }
}

/// <summary>Arbeitet Läufe ab: ein Schritt nach dem anderen, wartende später weiter. Alles steht in der Datenbank, deshalb übersteht ein Lauf auch einen Neustart von Bastion.</summary>
public sealed class WorkflowEngine(IServiceScopeFactory scopes, WorkflowSettings settings, TimeProvider time, ILogger<WorkflowEngine> logger) : BackgroundService
{
    /// <summary>So viele Workflows dürfen einander höchstens auslösen.</summary>
    public const int MaxChain = 5;
    public const int KeepDays = 90, KeepNothingDays = 7;
    private const int Workers = 6, MaxStepsPerRun = 1000;
    private static readonly TimeSpan Echo = TimeSpan.FromMinutes(15);

    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly ConcurrentDictionary<(Guid Device, string Kind), (List<Guid> Chain, DateTimeOffset Until)> _touched = [];
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _reported = [];

    public void Signal() { try { _signal.Release(); } catch (SemaphoreFullException) { } }

    // ---- Schutz vor Endlosschleifen ----

    /// <summary>Merkt sich, was ein Lauf an einem Gerät ändert. Löst genau das gleich wieder einen Workflow aus, weiß Bastion, woher es kam.</summary>
    public void Touch(Guid device, string kind, WorkflowRunEntity run)
    {
        var now = time.GetUtcNow();
        if (_touched.Count > 5000) foreach (var old in _touched.Where(t => t.Value.Until < now)) _touched.TryRemove(old.Key, out _);
        _touched[(device, kind)] = ([.. run.Chain, .. run.WorkflowId is { } id ? [id] : Array.Empty<Guid>()], now + Echo);
    }

    public IReadOnlyList<Guid> ChainOf(Guid? device, string trigger)
    {
        if (device is not { } id) return [];
        string[] kinds = trigger switch
        {
            WorkflowCatalog.Tag => ["tag"], WorkflowCatalog.Field or WorkflowCatalog.Date => ["field"], WorkflowCatalog.Maintenance => ["maintenance"], WorkflowCatalog.Job => ["job"],
            WorkflowCatalog.Alarm or WorkflowCatalog.AlarmEnd or WorkflowCatalog.Check => ["check", "alarm", "job"], WorkflowCatalog.Online or WorkflowCatalog.Offline or WorkflowCatalog.Restart => ["online"],
            WorkflowCatalog.Inventory or WorkflowCatalog.Admin or WorkflowCatalog.Role or WorkflowCatalog.UpdateFail or WorkflowCatalog.Vuln => ["inventory", "job"], WorkflowCatalog.Found => ["found"], _ => [],
        };
        var now = time.GetUtcNow();
        return kinds.Select(k => _touched.TryGetValue((id, k), out var t) && t.Until > now ? t.Chain : []).MaxBy(c => c.Count) ?? [];
    }

    // ---- Hintergrund ----

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), time, ct);
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                // Was beim Beenden von Bastion mitten in einem Schritt steckte, läuft nicht ein zweites Mal.
                foreach (var run in await db.WorkflowRuns.Where(r => r.State == WorkflowRunEntity.Running).ToListAsync(ct))
                    Close(run, WorkflowRunEntity.Failed, "Bastion wurde mitten in einem Schritt neu gestartet. Prüfe das Gerät und starte den Workflow bei Bedarf neu.");
                await db.SaveChangesAsync(ct);
            }
            var clean = DateTimeOffset.MinValue;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (settings.Stopped is null) while (await PassAsync(ct)) { }
                    if (time.GetUtcNow() - clean > TimeSpan.FromHours(6)) { await CleanAsync(ct); clean = time.GetUtcNow(); }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Workflows: Durchgang fehlgeschlagen"); }
                await _signal.WaitAsync(TimeSpan.FromSeconds(3), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <returns>true = es war etwas zu tun.</returns>
    internal async Task<bool> PassAsync(CancellationToken ct)
    {
        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var (db, now) = (scope.ServiceProvider.GetRequiredService<BastionDbContext>(), time.GetUtcNow());
            due = await db.WorkflowRuns.AsNoTracking().Where(r => (r.State == WorkflowRunEntity.Waiting || r.State == WorkflowRunEntity.Approval) && (r.WakeUtc == null || r.WakeUtc <= now)).OrderBy(r => r.WakeUtc).ThenBy(r => r.StartedUtc).Select(r => r.Id).Take(50).ToListAsync(ct);
        }
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct }, async (id, _) =>
        {
            try { await AdvanceAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Workflow-Lauf {Run} abgebrochen", id);
                await FailAsync(id, "In Bastion ist ein Fehler aufgetreten. Einzelheiten stehen im Protokoll des Servers.", ct);
            }
        });
        return due.Count == 50;
    }

    private async Task FailAsync(Guid id, string message, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await db.WorkflowRuns.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } run || run.FinishedUtc is not null) return;
        Close(run, WorkflowRunEntity.Failed, message);
        await db.SaveChangesAsync(ct);
    }

    private void Close(WorkflowRunEntity run, string state, string message)
    {
        (run.State, run.Message, run.FinishedUtc, run.WakeUtc) = (state, WorkflowText.Clip(message, 1000), time.GetUtcNow(), null);
        // Kennwörter aus dem Formular braucht ab hier niemand mehr.
        var data = WorkflowData.Parse(run.DataJson);
        (data.Secret, data.Wait) = ([], null);
        run.DataJson = data.Json();
    }

    private async Task CleanAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (db, now) = (scope.ServiceProvider.GetRequiredService<BastionDbContext>(), time.GetUtcNow());
        var (old, idle, read) = (now.AddDays(-KeepDays), now.AddDays(-KeepNothingDays), now.AddDays(-30));
        await db.WorkflowRuns.Where(r => r.FinishedUtc < old || r.State == WorkflowRunEntity.Nothing && r.FinishedUtc < idle).ExecuteDeleteAsync(ct);
        await db.WorkflowNotices.Where(n => n.AtUtc < old || n.ReadUtc < read).ExecuteDeleteAsync(ct);
    }

    // ---- Ein Lauf ----

    private async Task AdvanceAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<BastionDbContext>();
        Texts.Current = Texts.Plain;
        var run = await db.WorkflowRuns.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || run.FinishedUtc is not null) return;
        var data = WorkflowData.Parse(run.DataJson);
        var log = WorkflowLog.Parse(run.LogJson);
        var plan = JsonSerializer.Deserialize<List<PlanItem>>(run.PlanJson, WorkflowDefinition.Options) ?? [];
        var entity = run.WorkflowId is { } w ? await db.Workflows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == w, ct) : null;
        var definition = WorkflowDefinition.Parse(entity?.DefinitionJson);
        var words = await WorkflowWords.LoadAsync(db, ct);

        async Task Finish(string state, string message)
        {
            run.LogJson = JsonSerializer.Serialize(log, WorkflowDefinition.Options);
            run.DataJson = data.Json();
            Close(run, state, message);
            if (state == WorkflowRunEntity.Ok && run.ParentId is null) run.Minutes = entity?.Minutes ?? 0;
            await db.SaveChangesAsync(CancellationToken.None);
            if (state == WorkflowRunEntity.Failed && run.ParentId is null && (entity is null || definition.ReportErrors)) await ReportAsync(services, run, ct);
            if (run.ParentId is { } parent) { await db.WorkflowRuns.Where(r => r.Id == parent && r.State == WorkflowRunEntity.Waiting).ExecuteUpdateAsync(s => s.SetProperty(r => r.WakeUtc, time.GetUtcNow()), CancellationToken.None); Signal(); }
        }

        // ---- Darf der, dem der Workflow gehört, das alles noch? ----
        var owner = run.OwnerId is { } o ? await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == o && !u.Disabled, ct) : null;
        if (owner is null) { await Halt("Der Benutzer, mit dessen Rechten der Workflow läuft, ist gelöscht oder gesperrt. Öffne ihn und speichere ihn neu."); return; }
        var access = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, owner.Id, ct));
        var device = run.DeviceId is { } target ? await WorkflowDevice.LoadAsync(db, target, ct) : null;
        if (run.DeviceId is not null && device is null && data.Wait is null && plan.Skip(run.Position).Any(p => p.Step is { } s && WorkflowCatalog.StepOf(s.Kind)?.Device.Length > 0)) { await Finish(WorkflowRunEntity.Failed, "Das Gerät gibt es nicht mehr."); return; }
        if (run.Position == 0 && data.Wait is null)
        {
            var needs = WorkflowRules.Rights(new() { Then = [.. plan.Select(p => p.Step).OfType<WorkflowStep>()] }, _ => null);
            if (WorkflowRules.Lacks(access, needs, device?.CustomerId ?? run.CustomerId, device is null && run.CustomerId is null) is { } lacking) { await Halt($"{owner.Label} fehlt das Recht „{Permissions.Find(lacking)?.Label ?? lacking}“, mit diesen Rechten läuft der Workflow."); return; }
        }
        async Task Halt(string why)
        {
            if (entity is not null) await db.Workflows.Where(x => x.Id == entity.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Problem, why), ct);
            await Finish(WorkflowRunEntity.Failed, why);
        }

        var steps = services.GetRequiredService<WorkflowSteps>();
        var context = new WorkflowContext { Db = db, Run = run, Data = data, Device = device, Owner = owner, Access = access, Api = services.GetRequiredService<ApiRunner>(), Vault = services.GetRequiredService<WorkflowVault>(), Time = time };
        for (var count = 0; ; count++)
        {
            if (settings.Stopped is not null) { run.State = WorkflowRunEntity.Waiting; await Keep(); return; }
            if (run.Position >= plan.Count) { await Finish(data.Hurt ? WorkflowRunEntity.Partly : WorkflowRunEntity.Ok, data.Hurt ? $"Mit Fehlern: {data.Error}" : ""); return; }
            if (count > MaxStepsPerRun) { await Finish(WorkflowRunEntity.Failed, "Der Workflow hat zu viele Schritte."); return; }
            // Zwischen zwei Schritten kann ihn jemand angehalten haben.
            if (count > 0 && await db.WorkflowRuns.AsNoTracking().Where(r => r.Id == id).Select(r => r.State).FirstOrDefaultAsync(ct) is WorkflowRunEntity.Stopped or null) return;
            var item = plan[run.Position];
            if (item.Op == PlanItem.Goto) { run.Position = item.Jump; continue; }
            var step = item.Step!;
            await context.ReadAsync(ct);
            if (item.Op == PlanItem.If)
            {
                var (hit, why) = await DecideAsync(services, context, step, words, ct);
                log.Add(new(item.Number, step.Kind, "Verzweigung", why, "ok", hit ? "Trifft zu" : "Trifft nicht zu", time.GetUtcNow()));
                run.Position = hit ? run.Position + 1 : item.Jump;
                continue;
            }

            var began = time.GetTimestamp();
            StepResult result;
            if (data.Wait is { } wait)
            {
                if (wait.Kind == "approval")
                {
                    // Zustimmen und Ablehnen laufen über die Oberfläche, hier kommt nur der Ablauf der Frist an.
                    result = wait.Until > time.GetUtcNow() ? new(StepResult.Waits, "", wait, wait.Until) : new(StepResult.Abort, "Niemand hat rechtzeitig zugestimmt.");
                }
                else if (wait.Kind is "window" or "retry" or "approved") { data.Wait = null; result = await Begin(wait.Kind == "approved"); }
                else result = await steps.ResumeAsync(context, step, wait, ct);
                if (result.State == StepResult.Fine && step.Kind == WorkflowCatalog.Wait && step.With.GetValueOrDefault("again") != "false" && definition.If is { } again && run.Branch == "then" && device is not null)
                {
                    var (still, why) = await MatchAsync(services, again, device.Id, device.Network, words, ct);
                    if (!still) { data.Wait = null; log.Add(new(item.Number, step.Kind, "Erneut geprüft", why, "note", "Die Bedingungen treffen nicht mehr zu, der Workflow endet hier.", time.GetUtcNow())); await Finish(data.Hurt ? WorkflowRunEntity.Partly : WorkflowRunEntity.Ok, "Danach war nichts mehr zu tun."); return; }
                }
            }
            else result = await Begin(false);

            async Task<StepResult> Begin(bool approved)
            {
                if (step.When != WorkflowStep.Now && device is not null)
                {
                    var (inside, next) = await context.WindowAsync(services.GetRequiredService<MaintenanceService>(), ct);
                    var now = time.GetUtcNow();
                    if (!inside && (step.When == WorkflowStep.Strict || next is not null))
                    {
                        if (run.StartedUtc < now.AddDays(-35)) return new(StepResult.Abort, "Seit 35 Tagen gab es keine Wartung für dieses Gerät.");
                        return new(StepResult.Waits, next is null ? "Wartet auf eine Wartung." : "Wartet auf die nächste Wartung.", new("window"), next is { } at && at < now.AddMinutes(5) ? at.AddSeconds(20) : now.AddMinutes(5));
                    }
                }
                // Ein Gerät entfernt Bastion nie ohne Rückfrage, auch wenn davor schon jemand zugestimmt hat.
                if (step.Kind == WorkflowCatalog.Remove && !approved) return new(StepResult.Waits, $"Darf Bastion „{run.Device}“ jetzt entfernen?", new("approval", null, time.GetUtcNow().AddDays(7), Text: $"Darf Bastion „{run.Device}“ jetzt entfernen?"), time.GetUtcNow().AddDays(7));
                (run.State, run.WakeUtc) = (WorkflowRunEntity.Running, null);
                await Keep();
                return await steps.RunAsync(context, step, ct);
            }

            var (title, more) = words.Step(step);
            var ms = (long)time.GetElapsedTime(began).TotalMilliseconds;
            void Note(string state, string message)
            {
                // Solange der Schritt wartet, gibt es eine Zeile, die sich ändert.
                var line = new WorkflowLog(item.Number, step.Kind, title, context.Fill(more), state, WorkflowText.Clip(message, 2000), time.GetUtcNow(), ms);
                if (log.Count > 0 && log[^1] is { State: "wait" } last && last.Number == item.Number) log[^1] = line with { At = last.At, Ms = (long)(time.GetUtcNow() - last.At).TotalMilliseconds, Message = message.Length > 0 ? line.Message : state == "wait" ? last.Message : "" };
                else log.Add(line);
            }
            switch (result.State)
            {
                case StepResult.Waits:
                    Note("wait", result.Message);
                    data.Wait = result.Wait;
                    var asks = result.Wait!.Kind == "approval";
                    var fresh = asks && run.State != WorkflowRunEntity.Approval;
                    (run.State, run.WakeUtc) = (asks ? WorkflowRunEntity.Approval : WorkflowRunEntity.Waiting, result.Wake);
                    await Keep();
                    if (fresh) await AskAsync(services, run, result.Wait, item.Number, ct);
                    return;
                case StepResult.Fine:
                    Note("ok", result.Message);
                    (data.Wait, data.Tries) = (null, 0);
                    run.Position++;
                    break;
                case StepResult.End or StepResult.Abort:
                    Note(result.State == StepResult.End ? "ok" : "failed", result.Message);
                    data.Wait = null;
                    await Finish(result.State == StepResult.Abort ? WorkflowRunEntity.Failed : data.Hurt ? WorkflowRunEntity.Partly : WorkflowRunEntity.Ok, result.Message);
                    return;
                default:
                    data.Wait = null;
                    if (data.Tries < step.Retries)
                    {
                        data.Tries++;
                        var again = time.GetUtcNow().AddMinutes(step.RetryMinutes);
                        Note("failed", result.Message);
                        data.Wait = new("retry");
                        (run.State, run.WakeUtc) = (WorkflowRunEntity.Waiting, again);
                        await Keep();
                        return;
                    }
                    Note("failed", result.Message);
                    (data.Error, data.Tries) = (WorkflowText.Clip(result.Message, 1000), 0);
                    if (item.Jump >= 0) { data.Hurt = true; run.Position = item.Jump; break; }
                    if ((step.OnError.Length > 0 && step.OnError != WorkflowStep.Other ? step.OnError : definition.OnError) != WorkflowStep.Continue) { await Finish(WorkflowRunEntity.Failed, $"Schritt {item.Number}, {title}: {result.Message}"); return; }
                    data.Hurt = true;
                    run.Position++;
                    break;
            }
            await Keep();
        }

        async Task Keep()
        {
            run.LogJson = JsonSerializer.Serialize(log, WorkflowDefinition.Options);
            run.DataJson = data.Json();
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private static async Task<(bool Hit, string Why)> DecideAsync(IServiceProvider services, WorkflowContext c, WorkflowStep s, WorkflowWords words, CancellationToken ct)
    {
        if (s.With.GetValueOrDefault("by") == "value")
        {
            var (left, right) = (c.Fill(s.With.GetValueOrDefault("left")), c.Fill(s.With.GetValueOrDefault("right")));
            var cmp = WorkflowCatalog.Compare.FirstOrDefault(x => x.Value == s.With.GetValueOrDefault("cmp"));
            return (WorkflowText.Compare(left, cmp.Value, right), $"„{WorkflowText.Clip(left, 200)}“ {cmp.Label} {(cmp.Value is "empty" or "notempty" ? "" : $"„{WorkflowText.Clip(right, 200)}“")}".Trim());
        }
        if (s.If is null) return (true, "Immer");
        return c.Device is not { } d ? (false, "Dieser Lauf hat kein Gerät.") : await MatchAsync(services, s.If, d.Id, d.Network, words, ct);
    }

    private static async Task<(bool Hit, string Why)> MatchAsync(IServiceProvider services, FilterNode filter, Guid id, bool network, WorkflowWords words, CancellationToken ct)
    {
        var matcher = await WorkflowMatcher.LoadAsync(services.GetRequiredService<BastionDbContext>(), [filter], network ? [] : [id], network ? [id] : [], ct);
        var hit = matcher.Matches(filter, id);
        return (hit, words.Filter(filter) + (!hit && matcher.Undecided(filter, id) ? " (es fehlen noch Daten)" : ""));
    }

    // ---- Melden und Fragen ----

    private async Task ReportAsync(IServiceProvider services, WorkflowRunEntity run, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var key = run.WorkflowId ?? Guid.Empty;
        // Scheitert ein Workflow an vielen Geräten auf einmal, reicht eine Meldung.
        if (_reported.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(15)) return;
        _reported[key] = now;
        var steps = services.GetRequiredService<WorkflowSteps>();
        var db = services.GetRequiredService<BastionDbContext>();
        var (title, text) = ($"Workflow „{run.Name}“ ist fehlgeschlagen", $"{(run.Device.Length > 0 ? $"{run.Device}{(run.Place.Length > 0 ? $" ({run.Place})" : "")}: " : "")}{run.Message}");
        if (run.OwnerId is { } owner) await steps.SendAsync(db, "user:" + owner, title, text, $"/workflows?run={run.Id}", null, ct);
        await steps.SendAsync(db, "team", title, text, "", null, ct);
    }

    private static async Task AskAsync(IServiceProvider services, WorkflowRunEntity run, WorkflowPending wait, string step, CancellationToken ct)
    {
        var db = services.GetRequiredService<BastionDbContext>();
        var users = await db.Users.AsNoTracking().Where(u => !u.Disabled && (wait.Role == null || u.RoleId == wait.Role)).Select(u => u.Id).ToListAsync(ct);
        List<WorkflowNoticeEntity> list = [];
        foreach (var user in users)
            if (new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, user, ct)).Has(Permissions.WorkflowsApprove, run.CustomerId))
                list.Add(new() { Id = Guid.NewGuid(), UserId = user, Title = "Freigabe nötig", Text = wait.Text ?? run.Name, Link = $"/workflows?run={run.Id}", AtUtc = DateTimeOffset.UtcNow });
        db.WorkflowNotices.AddRange(list);
        await db.SaveChangesAsync(ct);
        await services.GetRequiredService<WorkflowTelegram>().AskAsync(db, run, step, wait.Text ?? run.Name, [.. list.Select(n => n.UserId)], wait.Until, ct);
        services.GetRequiredService<Notifications.Notifier>().Send(new("workflow.approval", "Freigabe nötig", $"{run.Name}: {wait.Text}"));
    }

    // ---- Starten ----

    /// <summary>Legt Läufe an. Die Bedingungen des Workflows prüft es hier, damit alle Wege hinein gleich zählen.</summary>
    /// <param name="keep">Auch Geräte festhalten, auf die nichts zutrifft.</param>
    /// <param name="input">Antworten aus dem Formular, Kennwörter schon verschlüsselt in <paramref name="secrets"/>.</param>
    /// <returns>Angelegte Läufe, gespeichert wird beim Aufrufer.</returns>
    public async Task<List<WorkflowRunEntity>> AddAsync(BastionDbContext db, WorkflowEntity w, IReadOnlyList<WorkflowTarget> targets, string by, bool keep, CancellationToken ct, IReadOnlyDictionary<string, string>? input = null, IReadOnlyDictionary<string, string>? secrets = null, Guid? parent = null, Guid? owner = null)
    {
        var d = WorkflowDefinition.Parse(w.DefinitionJson);
        var ids = targets.Select(t => t.Device).OfType<Guid>().Distinct().ToList();
        var devices = await WorkflowDevice.LoadAsync(db, ids, ct);
        var blocks = await BlocksAsync(db, ct);
        var matcher = d.If is { } filter ? await WorkflowMatcher.LoadAsync(db, [filter], [.. devices.Values.Where(x => !x.Network).Select(x => x.Id)], [.. devices.Values.Where(x => x.Network).Select(x => x.Id)], ct) : null;
        var (then, other) = (JsonSerializer.Serialize(WorkflowPlan.Of(d.Then, blocks), WorkflowDefinition.Options), JsonSerializer.Serialize(WorkflowPlan.Of(d.Else, blocks), WorkflowDefinition.Options));
        var (now, batch) = (time.GetUtcNow(), Guid.NewGuid());
        List<WorkflowRunEntity> list = [];
        foreach (var t in targets)
        {
            var device = t.Device is { } id ? devices.GetValueOrDefault(id) : null;
            if (t.Device is not null && device is null) continue;
            // Ohne Gerät gibt es nichts zu prüfen.
            var hit = device is null || matcher is null || matcher.Matches(d.If!, device.Id);
            // Fehlen noch Daten, ist auch „Sonst“ nicht sicher.
            var open = !hit && matcher!.Undecided(d.If!, device!.Id);
            var nothing = !hit && (open || d.Else.Count == 0);
            if (nothing && !keep) continue;
            var data = new WorkflowData { Trigger = t.Values?.ToDictionary() ?? [], Alarms = [.. t.Alarms ?? []], Group = t.Group, Input = input?.ToDictionary() ?? [], Secret = secrets?.ToDictionary() ?? [], Variables = d.Variables.ToDictionary(v => v.Name, v => device?.CustomerId is { } c && v.Customers.TryGetValue(c, out var own) ? own : v.Value) };
            var run = new WorkflowRunEntity
            {
                Id = Guid.NewGuid(), WorkflowId = w.Id, Name = w.Name, Number = w.Number, DeviceId = device?.Id, Network = device?.Network == true, Cloud = device?.Cloud == true, Device = device?.Name ?? "", Place = device?.Place ?? "", CustomerId = device?.CustomerId ?? t.Customer, Trigger = t.Trigger, Reason = WorkflowText.Clip(t.Reason, 500), By = by,
                OwnerId = owner ?? w.OwnerId, Branch = hit ? "then" : "else", PlanJson = nothing ? "[]" : hit ? then : other, DataJson = data.Json(), ParentId = parent, BatchId = batch, Chain = [.. t.Chain ?? []], StartedUtc = now,
            };
            if (nothing) (run.State, run.Branch, run.FinishedUtc, run.Message) = (WorkflowRunEntity.Nothing, "", now, open ? "Zu den Bedingungen fehlen noch Daten vom Gerät. Deshalb lief auch „Sonst“ nicht." : "Die Bedingungen treffen nicht zu.");
            list.Add(run);
        }
        db.WorkflowRuns.AddRange(list);
        return list;
    }

    public static async Task<Func<string, WorkflowDefinition?>> BlocksAsync(BastionDbContext db, CancellationToken ct)
    {
        var blocks = (await db.Workflows.AsNoTracking().Where(x => x.Kind == WorkflowEntity.Block).ToListAsync(ct)).ToDictionary(x => x.Id.ToString(), x => WorkflowDefinition.Parse(x.DefinitionJson), StringComparer.OrdinalIgnoreCase);
        return id => blocks.GetValueOrDefault(id);
    }

    /// <summary>Schritt „Anderen Workflow starten“. Er läuft mit den Rechten des ersten Workflows, sonst käme man über einen fremden an mehr heran.</summary>
    public async Task<(WorkflowRunEntity? Run, string? Problem)> CallAsync(WorkflowContext c, string workflow, CancellationToken ct)
    {
        if (!Guid.TryParse(workflow, out var id) || await c.Db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == id && w.Kind == WorkflowEntity.Whole, ct) is not { } w) return (null, "Den Workflow gibt es nicht mehr.");
        if (!w.Enabled) return (null, $"„{w.Name}“ ist ausgeschaltet.");
        List<Guid> chain = [.. c.Run.Chain, .. c.Run.WorkflowId is { } own ? [own] : Array.Empty<Guid>()];
        if (chain.Contains(id) || chain.Count >= MaxChain) return (null, "Nicht gestartet, denn die Workflows würden sich im Kreis starten.");
        var runs = await AddAsync(c.Db, w, [new(c.Device?.Id, WorkflowCatalog.Start, $"Gestartet von „{c.Run.Name}“", c.Data.Trigger, c.Data.Alarms, c.Data.Group, chain, c.Run.CustomerId)], c.Run.By, true, ct, c.Data.Input, c.Data.Secret, c.Run.Id, c.Run.OwnerId);
        await c.Db.SaveChangesAsync(ct);
        Signal();
        return runs.Count == 1 ? (runs[0], null) : (null, "Der Workflow ließ sich nicht starten.");
    }

    // ---- Für jedes Gerät ----

    private static readonly DateTimeOffset Parked = new(9998, 12, 31, 0, 0, 0, TimeSpan.Zero);

    public async Task<(List<Guid> Runs, string? Problem)> SpreadAsync(WorkflowContext c, WorkflowStep s, int max, int wave, CancellationToken ct)
    {
        var db = c.Db;
        // Hat der Lauf selbst ein Gerät, bleibt es bei dessen Kunden.
        var customer = c.Device?.CustomerId ?? c.Run.CustomerId;
        var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), c.Access, Permissions.DevicesView);
        if (customer is { } only) agents = agents.Where(a => a.Site!.CustomerId == only);
        List<Guid> ids;
        if (s.If is { } filter)
        {
            var matcher = await WorkflowMatcher.LoadAsync(db, [filter], agents, null, ct);
            ids = [.. matcher.Devices.Where(d => matcher.Matches(filter, d.Id)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => d.Id)];
        }
        else ids = await agents.Where(a => a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname).Select(a => a.Id).ToListAsync(ct);
        if (ids.Count > max) return ([], $"{ids.Count} Geräte passen, erlaubt sind {max}. Mach die Auswahl enger oder erhöhe die Grenze.");
        var devices = await WorkflowDevice.LoadAsync(db, ids, ct);
        var plan = JsonSerializer.Serialize(WorkflowPlan.Of(s.Then ?? [], await BlocksAsync(db, ct)), WorkflowDefinition.Options);
        var data = new WorkflowData { Trigger = c.Data.Trigger, Input = c.Data.Input, Secret = c.Data.Secret, Variables = c.Data.Variables, Results = c.Data.Results, Group = c.Data.Group }.Json();
        var (now, n) = (time.GetUtcNow(), 0);
        List<Guid> made = [];
        foreach (var id in ids)
        {
            if (devices.GetValueOrDefault(id) is not { } d) continue;
            var run = new WorkflowRunEntity
            {
                Id = Guid.NewGuid(), WorkflowId = c.Run.WorkflowId, Name = c.Run.Name, Number = c.Run.Number, DeviceId = d.Id, Network = d.Network, Device = d.Name, Place = d.Place, CustomerId = d.CustomerId, Trigger = c.Run.Trigger, Reason = c.Run.Reason, By = c.Run.By, OwnerId = c.Run.OwnerId, Branch = c.Run.Branch,
                PlanJson = plan, DataJson = data, ParentId = c.Run.Id, BatchId = c.Run.BatchId, Chain = [.. c.Run.Chain], StartedUtc = now, WakeUtc = n++ < wave ? null : Parked,
            };
            db.WorkflowRuns.Add(run);
            made.Add(run.Id);
        }
        await db.SaveChangesAsync(ct);
        Signal();
        return (made, null);
    }

    /// <summary>Startet die nächste Welle, sobald die vorige fertig ist.</summary>
    /// <returns>null = noch nicht fertig.</returns>
    public async Task<StepResult?> WaveAsync(WorkflowContext c, WorkflowPending w, CancellationToken ct)
    {
        var runs = await c.Db.WorkflowRuns.Where(r => w.Ids!.Contains(r.Id)).ToListAsync(ct);
        var parts = w.Text!.Split('|');
        var (size, stop) = (int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts[1] == "1");
        var parked = runs.Where(r => r.State == WorkflowRunEntity.Waiting && r.WakeUtc == Parked).OrderBy(r => w.Ids!.ToList().IndexOf(r.Id)).ToList();
        if (runs.Exists(r => WorkflowRunEntity.Open.Contains(r.State) && !parked.Contains(r))) return null;
        var bad = runs.Where(r => r.State is WorkflowRunEntity.Failed or WorkflowRunEntity.Stopped).ToList();
        if (parked.Count > 0)
        {
            if (stop && bad.Count > 0) { foreach (var r in parked) Close(r, WorkflowRunEntity.Stopped, "Nicht gestartet, denn vorher gab es einen Fehler."); }
            else foreach (var r in parked.Take(size)) r.WakeUtc = null;
            await c.Db.SaveChangesAsync(ct);
            if (!stop || bad.Count == 0) { Signal(); return null; }
        }
        var done = runs.Count - bad.Count - (stop && bad.Count > 0 ? parked.Count : 0);
        return bad.Count == 0 ? StepResult.Ok(runs.Count == 1 ? "1 Gerät fertig." : $"{runs.Count} Geräte fertig.") : StepResult.Bad($"{bad.Count} von {runs.Count} Geräten fehlgeschlagen{(parked.Count > 0 && stop ? $", {parked.Count} nicht mehr gestartet" : "")}, {done} fertig. Zuerst: {bad[0].Device}, {bad[0].Message}");
    }

    // ---- Eingriffe aus der Oberfläche ----

    /// <summary>Freigabe erteilen oder ablehnen.</summary>
    public async Task<string?> ApproveAsync(BastionDbContext db, Guid run, bool yes, string by, EffectiveAccess access, Guid? role, CancellationToken ct)
    {
        if (await db.WorkflowRuns.FirstOrDefaultAsync(r => r.Id == run, ct) is not { State: WorkflowRunEntity.Approval } r) return "Diese Freigabe ist schon erledigt.";
        if (!access.Has(Permissions.WorkflowsApprove, r.CustomerId)) return ApiRunner.Denied;
        var data = WorkflowData.Parse(r.DataJson);
        if (data.Wait?.Role is { } wanted && wanted != role) return "Zustimmen darf nur jemand mit der Rolle, die im Schritt steht.";
        var log = WorkflowLog.Parse(r.LogJson);
        var said = yes ? $"Zugestimmt von {by}." : $"Abgelehnt von {by}.";
        if (yes && JsonSerializer.Deserialize<List<PlanItem>>(r.PlanJson, WorkflowDefinition.Options) is { } plan && plan[r.Position].Step?.Kind == WorkflowCatalog.Remove)
        {
            log.Add(new(plan[r.Position].Number, WorkflowCatalog.Approve, "Freigabe", "", "ok", said, time.GetUtcNow()));
            (data.Wait, r.State, r.WakeUtc) = (new("approved"), WorkflowRunEntity.Waiting, null);
        }
        else if (yes)
        {
            if (log.Count > 0) log[^1] = log[^1] with { State = "ok", Message = said };
            (data.Wait, r.State, r.WakeUtc) = (null, WorkflowRunEntity.Waiting, null);
            r.Position++;
        }
        else if (log.Count > 0) log[^1] = log[^1] with { State = "failed", Message = said };
        r.LogJson = JsonSerializer.Serialize(log, WorkflowDefinition.Options);
        r.DataJson = data.Json();
        if (!yes) Close(r, WorkflowRunEntity.Stopped, said);
        await db.SaveChangesAsync(ct);
        Signal();
        return null;
    }

    /// <summary>Hält Läufe an, samt allem, was sie gestartet haben. Was am Gerät schon läuft, läuft zu Ende.</summary>
    public async Task<int> StopAsync(BastionDbContext db, IQueryable<WorkflowRunEntity> which, string by, CancellationToken ct)
    {
        var runs = await which.Where(r => WorkflowRunEntity.Open.Contains(r.State)).ToListAsync(ct);
        for (var parents = runs.Select(r => r.Id).ToList(); parents.Count > 0;)
        {
            var known = runs.Select(r => r.Id).ToHashSet();
            var more = (await db.WorkflowRuns.Where(r => r.ParentId != null && parents.Contains(r.ParentId.Value) && WorkflowRunEntity.Open.Contains(r.State)).ToListAsync(ct)).Where(r => !known.Contains(r.Id)).ToList();
            runs.AddRange(more);
            parents = [.. more.Select(r => r.Id)];
        }
        foreach (var r in runs) Close(r, WorkflowRunEntity.Stopped, $"Angehalten von {by}.");
        await db.SaveChangesAsync(ct);
        return runs.Count;
    }
}

/// <summary>Prüft Bedingungen gegen einen festen Stand der Geräte.</summary>
public sealed class WorkflowMatcher
{
    private AssignmentEvaluator _evaluator = null!;
    private Dictionary<FilterNode, RuleDefinition> _rules = null!;
    private Dictionary<Guid, DeviceFacts> _facts = null!;
    public IEnumerable<DeviceFacts> Devices => _facts.Values;

    public static Task<WorkflowMatcher> LoadAsync(BastionDbContext db, IReadOnlyList<FilterNode> filters, IReadOnlyCollection<Guid> agents, IReadOnlyCollection<Guid> networks, CancellationToken ct)
        => LoadAsync(db, filters, db.Agents.Where(a => agents.Contains(a.Id)), networks.Count > 0 ? db.NetworkDevices.Where(d => networks.Contains(d.Id)) : null, ct, agents);

    public static async Task<WorkflowMatcher> LoadAsync(BastionDbContext db, IReadOnlyList<FilterNode> filters, IQueryable<AgentEntity> agents, IQueryable<NetworkDeviceEntity>? networks, CancellationToken ct, IReadOnlyCollection<Guid>? clouds = null)
    {
        var rows = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        var fields = AssignmentLoader.UsedFields(rows);
        fields.UnionWith(filters.SelectMany(f => f.Descendants()).Select(n => n.Field).OfType<string>());
        var facts = await AssignmentLoader.DevicesAsync(db, agents, fields, ct);
        if (networks is not null) facts.AddRange(await AssignmentLoader.NetworkAsync(db, networks, fields, ct));
        // Von einem Microsoft 365 kennen Bedingungen den Namen und den Kunden, alles andere trifft nicht zu.
        if (clouds is { Count: > 0 })
            facts.AddRange((await db.M365Tenants.AsNoTracking().Include(t => t.Customer).Where(t => clouds.Contains(t.Id)).ToListAsync(ct)).Select(t =>
                new DeviceFacts(t.Id, t.Name, [], "", null, null, null, [], t.CustomerId, t.Customer?.Name, null, null, [], [], CustomerNumber: t.Customer?.Number, CustomerTags: t.Customer?.Tags)));
        var rules = rows.ToDictionary(r => r.Id, RuleDefinition.From);
        var own = filters.Distinct().ToDictionary(f => f, f => new RuleDefinition(Guid.NewGuid(), "", true, new HashSet<Guid>(), new HashSet<Guid>(), f, SkipGlobals: true));
        foreach (var rule in own.Values) rules[rule.Id] = rule;
        return new() { _evaluator = new(rules, await AssignmentLoader.CustomTypesAsync(db, ct), null, null, await AssignmentLoader.LimitsAsync(db, ct)), _rules = own, _facts = facts.ToDictionary(f => f.Id) };
    }

    public bool Matches(FilterNode filter, Guid device) => _facts.TryGetValue(device, out var facts) && _evaluator.Matches(_rules[filter], facts);
    /// <summary>Trifft nicht zu, es fehlen aber Daten, mit denen es anders sein könnte.</summary>
    public bool Undecided(FilterNode filter, Guid device) => _facts.TryGetValue(device, out var facts) && _evaluator.Undecided(_rules[filter], facts);
    public FilterStep? Explain(FilterNode filter, Guid device, AssignmentWords words) => _facts.TryGetValue(device, out var facts) ? _evaluator.Explain(filter, facts, words, _rules[filter].Id) : null;
}
