using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Chat;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Notices;
using Bastion.Server.Packages;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Jobs;

/// <summary>Was je Art auf dem Gerät passiert und woran Bastion erkennt, dass es geklappt hat.</summary>
public sealed partial class JobService
{
    private static readonly TimeSpan WakeLimit = TimeSpan.FromMinutes(10), RestartLimit = TimeSpan.FromMinutes(15), BackLimit = TimeSpan.FromMinutes(30), RemoveLimit = TimeSpan.FromHours(2), ScanLimit = TimeSpan.FromHours(6), WorkLimit = TimeSpan.FromMinutes(20);

    /// <summary>So meldet der Agent, dass eine neue Rückfrage die alte abgelöst hat (UpdateRestarts.Replaced).</summary>
    private const string UpdateRestartReplaced = "Eine neue Rückfrage hat diese ersetzt.";
    private static readonly TimeSpan ReplacedLimit = TimeSpan.FromDays(1);

    /// <summary>Hält dieser Lauf andere Jobs auf demselben Gerät auf?</summary>
    private static bool Blocks(JobRunEntity run, JobBook book) => Step(run).Phase is not (JobStep.Asked or JobStep.Telling or JobStep.Scanning);

    private static string User(JobRunEntity run) => run.By.Length > 0 ? run.By : AuditLog.SystemActor;
    private static string Count(int n, string one, string many) => n == 1 ? one : $"{n} {many}";

    // ---------- Starten ----------

    private async Task StartAsync(AsyncServiceScope scope, Guid id)
    {
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = time.GetUtcNow();
        if (await db.JobRuns.FirstOrDefaultAsync(r => r.Id == id && r.State == JobRunEntity.Waiting) is not { } run || _book.Jobs.GetValueOrDefault(run.JobId) is not { } job
            || await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == run.AgentId) is not { } agent) return;
        (run.State, run.StartedUtc) = (JobRunEntity.Running, now);
        run.Late = run.Occasion == JobRunEntity.BySlot && now - run.SlotUtc > LateAfter;
        Set(run, new() { Since = now });
        Note(run, job, $"Der Job beginnt ({JobRules.KindText(job)}{(run.Late ? ", nachgeholt" : "")})");
        await db.SaveChangesAsync();
        try
        {
            if (job.Secure.Length > 0) await SecureAsync(scope, db, run, job, agent);
            else await WorkAsync(scope, db, run, job, agent);
        }
        catch (Exception ex) when (ex is not DbUpdateException)
        {
            logger.LogWarning(ex, "Jobs: „{Job}“ auf {AgentId} mit Fehler beendet", job.Name, run.AgentId);
            await FinishAsync(db, run, JobRunEntity.Failed, "In Bastion ist ein Fehler aufgetreten. Einzelheiten stehen im Log des Servers.", CancellationToken.None);
        }
    }

    private Task WorkAsync(AsyncServiceScope scope, BastionDbContext db, JobRunEntity run, JobEntity job, AgentEntity agent)
    {
        var options = JobRules.Options(job);
            return job.Kind switch
            {
                JobKinds.Install => InstallAsync(db, run, job, options, agent),
                JobKinds.Cmd => CommandAsync(db, run, job, options, agent),
                JobKinds.Script or JobKinds.Block => ScriptAsync(scope, db, run, job, options, agent),
                JobKinds.Power => PowerAsync(scope, db, run, job, options, agent),
                JobKinds.Service => ServicesAsync(db, run, job, options),
                JobKinds.Uninstall => UninstallAsync(scope, db, run, job, options, agent),
                JobKinds.Wol => WakeAsync(db, run, job, options, agent),
                JobKinds.Scan => ScanAsync(db, run, job, options),
                _ => FinishAsync(db, run, JobRunEntity.Failed, "Diese Art kennt Bastion nicht.", CancellationToken.None),
            };
    }

    // ---------- Vorher absichern ----------

    /// <summary>Legt erst einen Wiederherstellungspunkt oder einen Snapshot an. Geht das nicht, läuft der Job nicht.</summary>
    private async Task SecureAsync(AsyncServiceScope scope, BastionDbContext db, JobRunEntity run, JobEntity job, AgentEntity agent)
    {
        Set(run, new() { Phase = JobStep.Securing, Since = time.GetUtcNow(), Until = time.GetUtcNow() + WorkLimit });
        Note(run, job, job.Secure == JobRules.SecurePoint ? "Erst kommt ein Wiederherstellungspunkt" : "Erst kommt ein Snapshot der virtuellen Maschine");
        await db.SaveChangesAsync();
        if (job.Secure == JobRules.SecurePoint)
        {
            if (agent.OsPlatform != JobRules.Windows || agent.ServerLike) { await FinishAsync(db, run, JobRunEntity.Failed, "Wiederherstellungspunkte gibt es nur unter Windows 10 und 11. Der Job lief nicht.", CancellationToken.None); return; }
            var block = Bastion.Server.Blocks.BlockCatalog.Find("restorepoint")!;
            var id = run.Id;
            var (_, problem) = await scope.ServiceProvider.GetRequiredService<ScriptLauncher>().StartAsync(ScriptUse.Of(block.Script)!, agent, new Dictionary<string, ScriptValue> { ["text"] = new(ScriptValue.Fixed, job.Name) }, ScriptRunEntity.ByBaseline, CancellationToken.None, User(run),
                done: (_, made, outcome) => SecuredAsync(id, outcome.State == ScriptOutcome.Ok, made.Problem ?? outcome.Message));
            if (problem is not null) await SecuredAsync(run.Id, false, problem);
            return;
        }
        var (ok, message) = await SnapshotAsync(scope, db, job, agent, User(run));
        await SecuredAsync(run.Id, ok, message);
    }

    private async Task<(bool Ok, string Message)> SnapshotAsync(AsyncServiceScope scope, BastionDbContext db, JobEntity job, AgentEntity agent, string by)
    {
        var guests = await scope.ServiceProvider.GetRequiredService<Virtual.VmLinks>().ForAsync(agent.Site?.CustomerId, CancellationToken.None);
        if (guests.ByDevice.GetValueOrDefault(agent.Id)?.Best is not { } vm) return (false, "Bastion kennt zu diesem Gerät keine virtuelle Maschine auf einem Hyper-V- oder Proxmox-Host.");
        var name = $"Bastion {time.GetUtcNow().ToLocalTime():yyyy-MM-dd HH-mm}";
        var result = vm.Kind == Virtual.VmGuests.HyperV
            ? await actions.RunAsync(vm.HostId, AgentActions.HyperVAction, new Dictionary<string, string> { ["id"] = vm.Id, ["op"] = "checkpoint", ["name"] = name }, by, CancellationToken.None)
            : await actions.RunAsync(vm.HostId, AgentActions.ProxmoxAction, new Dictionary<string, string> { ["id"] = vm.Id, ["node"] = vm.Node ?? "", ["op"] = "snapshot", ["name"] = name.Replace(' ', '-').Replace('.', '-'), ["description"] = $"Vor dem Job „{job.Name}“" }, by, CancellationToken.None);
        return (result.Ok, result.Ok ? $"Snapshot „{name}“ auf {vm.Host} angelegt" : result.Message);
    }

    /// <summary>Ist gesichert, geht es mit dem Job weiter.</summary>
    private async Task SecuredAsync(Guid id, bool ok, string message)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await db.JobRuns.FirstOrDefaultAsync(r => r.Id == id && r.State == JobRunEntity.Running) is not { } run || Step(run).Phase != JobStep.Securing || _book.Jobs.GetValueOrDefault(run.JobId) is not { } job
            || await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == run.AgentId) is not { } agent) return;
        if (!ok) { await FinishAsync(db, run, JobRunEntity.Failed, $"Das Absichern ging nicht, der Job lief nicht. {message}", CancellationToken.None); return; }
        Note(run, job, message.Length > 0 ? message : "Abgesichert");
        Set(run, new() { Since = time.GetUtcNow() });
        await db.SaveChangesAsync();
        await WorkAsync(scope, db, run, job, agent);
    }

    // ---------- Software installieren ----------

    /// <summary>Reiht die Pakete im Patchmanagement ein und wartet auf das Ergebnis. Ausnahmen und Freigaben gelten wie dort.</summary>
    private async Task InstallAsync(BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o, AgentEntity agent)
    {
        var device = (await packages.DevicesAsync(db, db.Agents.Where(a => a.Id == agent.Id), CancellationToken.None)).FirstOrDefault();
        var stand = (await packages.StandsAsync(db, [agent.Id], CancellationToken.None))[agent.Id];
        if (device is null) { await FinishAsync(db, run, JobRunEntity.Failed, "Das Gerät gibt es nicht mehr.", CancellationToken.None); return; }
        List<JobStepItem> items = [];
        List<(ConfigPackage Package, PackageSource Source)> programs = [];
        foreach (var chosen in o.Programs ?? [])
            if (packages.Unfold(new(chosen.Id, chosen.Name), device.Platform, stand) is not { } some) items.Add(new(chosen.Name, null, false, "Das Softwarepaket gibt es nicht mehr."));
            else if (some.Count == 0 && SoftwareSets.Is(chosen.Id)) Note(run, job, $"Im Softwarepaket „{chosen.Name}“ ist nichts für dieses Gerät");
            else if (some.Count == 0) items.Add(new(chosen.Name, null, false, "Die Paketquelle dazu ist nicht mehr eingerichtet."));
            else programs.AddRange(some);
        foreach (var (program, source) in programs.DistinctBy(p => p.Package.Id, StringComparer.OrdinalIgnoreCase))
        {
            var package = program;
            var there = stand.Find(program.Id);
            if (packages.Book.Excepted(device).Contains(program.Id)) { Note(run, job, $"„{program.Name}“ bleibt wegen einer Ausnahme außen vor"); continue; }
            if (source.Own && stand.Own.Problem(package) is { } unfit) { items.Add(new(program.Name, null, false, PackageRules.Label(PackageRules.Skips, unfit))); continue; }
            if (there is not null && o.Upgrade != true) { Note(run, job, $"„{program.Name}“ {there.Version} ist schon installiert"); continue; }
            var (queued, already) = await packages.QueueAsync(db, [agent.Id], package, there is null ? PackageRules.Install : PackageRules.Upgrade, source.Key, source.AsUser ? o.RunAs ?? PackageRules.System : PackageRules.System, $"Job „{job.Name}“", CancellationToken.None);
            if (queued.Count > 0) items.Add(new(program.Name, queued[0].Id.ToString()));
            else if (already > 0) Note(run, job, $"„{program.Name}“ steht auf diesem Gerät schon an");
        }
        if (items.Count == 0) { await FinishAsync(db, run, JobRunEntity.Skipped, "Schon installiert, nichts zu tun.", CancellationToken.None); return; }
        Set(run, new() { Phase = JobStep.Installing, Since = time.GetUtcNow(), Until = time.GetUtcNow() + RemoveLimit * Math.Max(1, items.Count), Items = items });
        Note(run, job, $"Installation eingereiht: {string.Join(", ", items.Where(i => i.Job is not null).Select(i => i.Name))}");
        await db.SaveChangesAsync();
        _ = Task.Run(() => packages.RunAsync(CancellationToken.None), CancellationToken.None);
    }

    private async Task WatchInstallAsync(BastionDbContext db, JobRunEntity run, JobStep step, DateTimeOffset now, CancellationToken ct)
    {
        var ids = step.Items!.Where(i => i.Ok is null).Select(i => Guid.Parse(i.Job!)).ToList();
        var ended = await db.PackageJobs.AsNoTracking().Where(j => ids.Contains(j.Id) && j.State != PackageJobEntity.Waiting && j.State != PackageJobEntity.Running).ToDictionaryAsync(j => j.Id.ToString(), ct);
        var items = step.Items!.Select(i => i.Ok is null && ended.GetValueOrDefault(i.Job!) is { } e ? i with { Ok = e.State is PackageJobEntity.Ok or PackageJobEntity.Reboot or PackageJobEntity.Skipped, Message = e.Message, Cause = e.Cause, Code = e.Code } : i.Ok is null && now > step.Until ? i with { Ok = false, Message = "Keine Rückmeldung vom Gerät." } : i).ToList();
        if (items.Any(i => i.Ok is null)) { if (ended.Count > 0) { Set(run, step with { Items = items }); await db.SaveChangesAsync(ct); } return; }
        var (good, bad) = (items.Where(i => i.Ok == true).Select(i => i.Name).ToList(), items.Where(i => i.Ok == false).ToList());
        run.Code = bad.Select(i => i.Code).FirstOrDefault(c => c is not null);
        run.Errors = string.Join('\n', bad.Select(i => $"{i.Name}: {i.Message}"));
        await FinishAsync(db, run, bad.Count > 0 ? JobRunEntity.Failed : JobRunEntity.Ok, bad.Count > 0 ? $"{Names([.. bad.Select(b => b.Name)])} nicht installiert" + (good.Count > 0 ? $", {Names(good)} schon" : "") : $"{Names(good)} installiert", ct);
    }

    /// <summary>Nahm das Gerät den Auftrag nicht an, weil es gerade wegging, wartet der Lauf weiter, solange er darf.</summary>
    private async Task RefusedAsync(BastionDbContext db, JobRunEntity run, JobEntity job, string message)
    {
        var now = time.GetUtcNow();
        if (message == AgentActionService.Offline && now < run.UntilUtc)
        {
            (run.State, run.StartedUtc, run.StepJson) = (JobRunEntity.Waiting, null, null);
            _tried[run.AgentId] = now;
            Note(run, job, "Das Gerät ist gerade offline gegangen, der Lauf wartet");
            await db.SaveChangesAsync();
        }
        else await FinishAsync(db, run, JobRunEntity.Failed, message, CancellationToken.None);
    }

    // ---------- CMD-Befehl ----------

    /// <summary>Wer an einem Gerät das Terminal sperrt, will dort auch keine Befehle.</summary>
    private async Task<bool> LockedAsync(BastionDbContext db, JobRunEntity run, AgentEntity agent)
    {
        if ((await remote.ResolveAsync(db, agent, CancellationToken.None)).Lock(RemoteFunctions.GroupOf(agent), RemoteFunctions.Shell) is not { } locked) return false;
        await FinishAsync(db, run, JobRunEntity.Failed, $"Das Terminal ist für dieses Gerät gesperrt, deshalb laufen dort auch keine Befehle. {locked}", CancellationToken.None);
        return true;
    }

    private async Task CommandAsync(BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o, AgentEntity agent)
    {
        if (Commands.AiCommandService.Unable(agent) is { } unable) { await FinishAsync(db, run, JobRunEntity.Failed, unable, CancellationToken.None); return; }
        if (await LockedAsync(db, run, agent)) return;
        var seconds = o.Seconds ?? 300;
        Set(run, new() { Phase = JobStep.Script, Since = time.GetUtcNow(), Until = time.GetUtcNow().AddSeconds(seconds).AddMinutes(5) });
        Note(run, job, $"Befehl an das Gerät geschickt, Höchstdauer {JobSettings.DelayText(seconds)}");
        // Vor dem Auftrag: Ein kurzer Befehl ist fertig, bevor die Antwort hier ankommt. Danach fasst nur noch FinishScriptAsync den Lauf an.
        await db.SaveChangesAsync();
        var answer = await actions.RunAsync(agent.Id, AgentActions.ScriptRun, new Dictionary<string, string>
        {
            ["id"] = run.Id.ToString(), ["shell"] = ScriptShells.Cmd, ["script"] = o.Script ?? "", ["limit"] = seconds.ToString(CultureInfo.InvariantCulture),
        }, User(run), CancellationToken.None);
        if (!answer.Ok) await RefusedAsync(db, run, job, answer.Message);
    }

    /// <summary>Skript aus der Bibliothek, immer in der freigegebenen Fassung.</summary>
    private async Task ScriptAsync(AsyncServiceScope scope, BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o, AgentEntity agent)
    {
        var script = scriptIndex.Find(o.Runs);
        if (ScriptIndex.Unusable(script, check: false) is { } unusable) { await FinishAsync(db, run, JobRunEntity.Failed, unusable, CancellationToken.None); return; }
        if (await LockedAsync(db, run, agent)) return;
        var (prepared, problem) = await scope.ServiceProvider.GetRequiredService<ScriptLauncher>().PrepareAsync(ScriptUse.Of(script)!, agent, o.Values, CancellationToken.None);
        if (prepared is null) { await FinishAsync(db, run, JobRunEntity.Failed, problem!, CancellationToken.None); return; }
        var (now, seconds) = (time.GetUtcNow(), prepared.Use.Definition.Seconds);
        Set(run, new() { Phase = JobStep.Script, Since = now, Until = now.AddSeconds(seconds).AddMinutes(5) });
        Note(run, job, (prepared.Use.Block is null ? $"Skript „{prepared.Use.Name}“, Fassung {prepared.Use.Number}," : $"„{prepared.Use.Name}“") + $" an das Gerät geschickt, Höchstdauer {JobSettings.DelayText(seconds)}");
        if (prepared.Shown.Count > 0) Note(run, job, "Eingaben: " + string.Join(", ", prepared.Shown.Select(v => $"{v.Key} = {ScriptResults.OneLine(v.Value)}")));
        await db.SaveChangesAsync();
        if (o.Block == "files" && prepared.Shown.GetValueOrDefault("weiterreichen") == "true" && agent is { SiteId: { } site, OsPlatform: JobRules.Windows } && !prepared.Args.GetValueOrDefault(ScriptSetupDto.Key, "").Contains("\"nachbarn\"", StringComparison.Ordinal))
            _sharing.TryAdd((job.Id, site), (agent.Id, now.AddSeconds(seconds)));
        flights.Add(run.Id, new(prepared.Use, prepared.Secrets, now.AddSeconds(seconds).AddMinutes(30)), now);
        prepared.Args["id"] = run.Id.ToString();
        var answer = await actions.RunAsync(agent.Id, AgentActions.ScriptRun, prepared.Args, User(run), CancellationToken.None);
        if (!answer.Ok) await RefusedAsync(db, run, job, answer.Message);
    }

    private async Task ScriptDoneAsync(BastionDbContext db, JobRunEntity run, JobEntity? job, Guid agent, ScriptResultDto result, CancellationToken ct)
    {
        var flight = flights.Take(run.Id);
        // Nach einem Neustart des Servers ist nicht mehr bekannt, welche Fassung lief.
        var definition = flight?.Use.Definition ?? (job is null ? null : scriptIndex.Find(JobRules.Options(job).Runs)?.Definition) ?? new();
        result = ScriptResults.WithVariables(definition, ScriptLauncher.Clean(result, flight?.Secrets ?? []));
        var outcome = ScriptResults.Read(definition, result);
        if (flight?.Use.Block?.Key == "files" && _book.Devices.GetValueOrDefault(agent) is { Site: { } site }) neighbours.Take(agent, site, outcome.Data);
        (run.Output, run.Errors, run.Code) = (result.Output, result.Errors, result.ExitCode);
        if (result.Program is { Length: > 0 } program) Note(run, job, $"Gelaufen mit {program}, {Seconds(result.Milliseconds)}, Rückgabewert {result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "keiner"}");
        if (string.IsNullOrWhiteSpace(result.Problem))
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<ScriptLauncher>().FillAsync(definition, outcome.Data, agent, flight?.Use.Name ?? job?.Name ?? "", ct) is { } trouble) Note(run, job, $"Rückgaben: {trouble}");
        }
        await FinishAsync(db, run, outcome.State switch { ScriptOutcome.Ok => JobRunEntity.Ok, ScriptOutcome.Warn => JobRunEntity.Warning, _ => JobRunEntity.Failed }, outcome.Message, ct);
    }

    /// <summary>Der Agent meldet, was herauskam.</summary>
    /// <returns>false = das Skript gehört nicht zu einem Job.</returns>
    public async Task<bool> FinishScriptAsync(BastionDbContext db, Guid agent, ScriptResultDto result, CancellationToken ct)
    {
        if (await db.JobRuns.FirstOrDefaultAsync(r => r.Id == result.Id && r.AgentId == agent, ct) is not { } run) return false;
        if (run.State != JobRunEntity.Running) return true;
        if (_book.Jobs.GetValueOrDefault(run.JobId) is var job && (JobKinds.IsScript(job?.Kind) || flights.Has(run.Id))) { await ScriptDoneAsync(db, run, job, agent, result, ct); return true; }
        (run.Output, run.Errors, run.Code) = (result.Output ?? "", result.Errors ?? "", result.ExitCode);
        var state = CommandState(result);
        await FinishAsync(db, run, state,
            result.TimedOut ? "Der Befehl wurde nicht rechtzeitig fertig, Bastion hat ihn abgebrochen." : !string.IsNullOrWhiteSpace(result.Problem) ? result.Problem
                : state == JobRunEntity.Ok ? $"Fertig nach {Seconds(result.Milliseconds)}" : state == JobRunEntity.Warning ? "Der Befehl endete mit einer Warnung (Exit-Code 2)." : $"Der Befehl endete mit Exit-Code {result.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "unbekannt"}.", ct);
        return true;
    }

    /// <summary>Wie bei Skripten ab Werk: 0 = in Ordnung, 2 = Warnung, alles andere = Fehler (ab 0.113.0).</summary>
    internal static string CommandState(ScriptResultDto r) => r.TimedOut || !string.IsNullOrWhiteSpace(r.Problem) ? JobRunEntity.Failed : r.ExitCode switch { 0 => JobRunEntity.Ok, 2 => JobRunEntity.Warning, _ => JobRunEntity.Failed };

    private static string Seconds(long milliseconds) => milliseconds < 1000 ? "unter einer Sekunde" : milliseconds < 120_000 ? Count((int)(milliseconds / 1000), "1 Sekunde", "Sekunden") : $"{milliseconds / 60_000} Minuten";

    // ---------- Neustarten und Herunterfahren ----------

    private async Task PowerAsync(AsyncServiceScope scope, BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o, AgentEntity agent)
    {
        var (now, off, boot) = (time.GetUtcNow(), o.Op == JobRules.Shutdown, agent.StartedUtc ?? agent.BootTimeUtc);
        if (o.When == JobRules.Needed && reboots.Pending(HealthStore.Parse(agent.HealthJson)) != true) { await FinishAsync(db, run, JobRunEntity.Skipped, "Kein Neustart nötig.", CancellationToken.None); return; }
        if (o.When == JobRules.Uptime && boot is { } since && now - since < TimeSpan.FromDays(o.Days ?? 7))
        {
            await FinishAsync(db, run, JobRunEntity.Skipped, $"Das Gerät ist zuletzt am {since.ToLocalTime():dd.MM.yyyy} um {since.ToLocalTime():HH:mm} Uhr gestartet.", CancellationToken.None);
            return;
        }
        if (o.Users == JobRules.Skip && DeviceSessions.View(agent, true) is var people && people.Kind != "empty")
        {
            await FinishAsync(db, run, JobRunEntity.Skipped, people.Users.Count > 0 ? "Es ist jemand angemeldet." : "Das Gerät sagt nicht, ob jemand angemeldet ist.", CancellationToken.None);
            return;
        }
        var (windows, ask, force, warn) = (agent.OsPlatform == "windows", o.Users == JobRules.Ask, o.Force == true, o.Users == JobRules.Skip ? 0 : o.Warn ?? 5);
        // Ohne „zwangsweise schließen“ fragt nur der Agent die Programme nach dem Speichern, auch wenn es keine Vorwarnung geben soll.
        var own = windows && (ask || warn > 0 || !force && o.Users != JobRules.Skip) && (ask || !force && warn > 0 || AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.JobRestartMinVersion));
        var what = off ? "Herunterfahren" : "Neustart";
        AgentActionResult result;
        if (own)
        {
            Dictionary<string, string> args = new()
            {
                ["purpose"] = "job", ["off"] = off ? "1" : "0", ["force"] = force ? "1" : "0", ["postpone"] = ask && o.Asks > 0 ? "1" : "0", ["asks"] = Math.Max(1, o.Asks ?? 0).ToString(CultureInfo.InvariantCulture),
                ["every"] = (o.AskEvery ?? 60).ToString(CultureInfo.InvariantCulture), ["warnings"] = string.Join(',', new[] { 30, 15, 5, 1 }.Where(m => m < warn).Prepend(Math.Max(1, warn))), ["why"] = $"Job „{job.Name}“",
            };
            (args["company"], args["color"], var logo) = await scope.ServiceProvider.GetRequiredService<ChatService>().LookAsync(db, agent.Site?.Customer, CancellationToken.None);
            if (logo is not null) args["logo"] = logo;
            // Das Fenster gehört zu Bastion Connect. Fehlt es, holt der Agent es gleich, und ohne fragt Windows selbst.
            if (AgentPackageCatalog.RidOf(agent) is { } rid && scope.ServiceProvider.GetRequiredService<AgentToolCatalog>().Offer(AgentToolCatalog.Connect, rid) is { } offer)
                await scope.ServiceProvider.GetRequiredService<IHubContext<AgentHub, IAgentHubClient>>().Clients.Group(AgentHub.GroupFor(agent.Id)).OfferTools([offer]);
            result = await actions.RunAsync(agent.Id, AgentActions.PatchRestart, args, User(run), CancellationToken.None);
            if (!result.Ok) { await RefusedAsync(db, run, job, result.Message); return; }
            var longest = TimeSpan.FromMinutes((ask ? (o.Asks ?? 0) * (o.AskEvery ?? 60) : 0) + Math.Max(1, warn) + 60);
            Set(run, new() { Phase = JobStep.Asked, Since = now, Job = result.JobId(), Boot = boot, Until = now + longest });
            // Dann gibt es weder Frage noch Vorwarnung.
            if (result.Message?.StartsWith("Niemand ist angemeldet", StringComparison.Ordinal) == true) Note(run, job, $"{what} beauftragt, sofort, weil niemand angemeldet ist");
            else Note(run, job, ask ? $"{what} mit Rückfrage beim Benutzer beauftragt" : $"{what} beauftragt, Vorwarnung {JobPlan.Span(warn)} vorher");
            await db.SaveChangesAsync();
            if (result.JobId() is { } number && _early.TryRemove(number, out var early)) await CompleteAsync(db, agent.Id, early.Result, CancellationToken.None);
            return;
        }
        // Windows schließt Programme schon zwangsweise, sobald überhaupt eine Wartezeit angegeben ist.
        var delay = warn > 0 ? warn * 60 : windows && force ? 1 : 0;
        result = await actions.RunAsync(agent.Id, off ? AgentActions.Shutdown : AgentActions.Restart, new Dictionary<string, string>
        {
            ["delay"] = delay.ToString(CultureInfo.InvariantCulture), ["why"] = $"Job „{job.Name}“",
            ["message"] = warn == 0 ? "" : off ? $"Das Gerät fährt in {JobPlan.Span(warn)} herunter. Bitte speichern Sie Ihre Arbeit." : $"Das Gerät startet in {JobPlan.Span(warn)} neu. Bitte speichern Sie Ihre Arbeit.",
        }, User(run), CancellationToken.None);
        if (!result.Ok) { await RefusedAsync(db, run, job, result.Message); return; }
        Set(run, new() { Phase = JobStep.Restarting, Since = now, Boot = boot, Until = now.AddMinutes(warn) + RestartLimit });
        Note(run, job, warn > 0 ? $"{what} beauftragt, in {JobPlan.Span(warn)}" : $"{what} beauftragt, sofort");
        await db.SaveChangesAsync();
    }

    private async Task WatchPowerAsync(BastionDbContext db, JobRunEntity run, JobEntity job, JobStep step, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Agents.AsNoTracking().Where(a => a.Id == run.AgentId).Select(a => new { a.AgentVersion, Boot = a.StartedUtc ?? a.BootTimeUtc, a.ShutdownKind, a.ShutdownUtc }).FirstOrDefaultAsync(ct) is not { } agent) return;
        DateTimeOffset? connected = tracker.IsConnected(run.AgentId) ? tracker.ConnectedSince(run.AgentId) ?? now : null;
        var down = agent.ShutdownKind == ShutdownKind.Shutdown && agent.ShutdownUtc > step.Since;
        if (PowerEnd(step, JobRules.Options(job).Op == JobRules.Shutdown, connected, agent.Boot, down, AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.RestartConfirmedMinVersion), now) is { } end)
            await FinishAsync(db, run, end.State, end.Message, ct);
    }

    /// <summary>So lange hat der Agent nach dem Start Zeit, den Neustart zu bestätigen. Er schickt Ergebnisse mit dem Lebenszeichen, also alle 30 Sekunden.</summary>
    internal static readonly TimeSpan ConfirmLimit = TimeSpan.FromMinutes(3);
    internal const string OtherRestart = "Das Gerät wurde neu gestartet, aber nicht durch diesen Job. Vermutlich hat ihn vorher ein Programm aufgehalten, der Grund steht im Log des Agents.";

    /// <summary>Wie Neustart oder Herunterfahren ausging.</summary>
    /// <param name="connected">Seit wann das Gerät verbunden ist, null = offline.</param>
    /// <param name="down">Das Gerät hat gemeldet, dass es herunterfährt.</param>
    /// <param name="confirms">
    /// Der Agent bestätigt den Neustart nach dem Hochfahren, auch wenn er aus einem anderen Grund kam. Bleibt das aus, hatte er schon aufgegeben, und das Gerät ging aus, bevor die Meldung hinausging.
    /// </param>
    /// <returns>null = noch offen.</returns>
    internal static (string State, string Message)? PowerEnd(JobStep step, bool off, DateTimeOffset? connected, DateTimeOffset? boot, bool down, bool confirms, DateTimeOffset now)
    {
        var asked = step.Phase == JobStep.Asked;
        if (off)
            return connected is null && (!asked || down) ? (JobRunEntity.Ok, "Heruntergefahren.")
                : now > step.Until ? (JobRunEntity.Failed, asked ? "Keine Rückmeldung vom Gerät." : "Ein Programm hat das Herunterfahren verhindert.") : null;
        if (connected is { } back && Rebooted(step, boot))
            return !asked || step.Job is null || !confirms ? (JobRunEntity.Ok, Restarted(step, boot!.Value, back)) : now - back > ConfirmLimit ? (JobRunEntity.Warning, OtherRestart) : null;
        return now > step.Until && (connected is not null || now > step.Until + BackLimit)
            ? (JobRunEntity.Failed, asked ? "Keine Rückmeldung vom Gerät." : connected is not null ? "Ein Programm hat den Neustart verhindert." : "Das Gerät ist nach dem Neustart nicht wieder da.") : null;
    }

    /// <summary>Auch ein Neustart aus einem anderen Grund erledigt die Sache, solange der Agent noch gefragt oder vorgewarnt hat.</summary>
    private static bool Rebooted(JobStep step, DateTimeOffset? boot) => boot > step.Since.AddMinutes(-1) && (step.Boot is null || boot - step.Boot > TimeSpan.FromMinutes(1));

    private static string Restarted(JobStep step, DateTimeOffset boot, DateTimeOffset back)
    {
        var minutes = (int)Math.Round((back - (step.Phase == JobStep.Restarting ? step.Since : boot)).TotalMinutes);
        return minutes < 1 ? "Neu gestartet, nach weniger als einer Minute wieder da" : $"Neu gestartet, nach {Count(minutes, "1 Minute", "Minuten")} wieder da";
    }

    // ---------- Dienste ----------

    private async Task ServicesAsync(BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o)
    {
        var list = await actions.RunAsync(run.AgentId, AgentActions.Services, new Dictionary<string, string>(), User(run), CancellationToken.None);
        if (!list.Ok || Read<List<ServiceDto>>(list.Output) is not { } known) { await RefusedAsync(db, run, job, list.Ok ? "Das Gerät hat seine Dienste nicht genannt." : list.Message); return; }
        List<string> done = [], missing = [], failed = [], idle = [];
        foreach (var wanted in o.Services ?? [])
        {
            var name = wanted.Label ?? wanted.Name;
            if (known.Find(s => s.Name.Equals(wanted.Name, StringComparison.OrdinalIgnoreCase)) is not { } service) { missing.Add(name); Note(run, job, $"Den Dienst „{name}“ gibt es hier nicht"); continue; }
            var runs = service.Status.Equals("running", StringComparison.OrdinalIgnoreCase);
            if (o.Op == JobRules.Restart && !runs && o.OnlyRunning == true || o.Op == JobRules.Stop && !runs || o.Op == JobRules.Start && runs)
            {
                idle.Add(name);
                Note(run, job, $"Dienst „{name}“ übersprungen, er läuft {(runs ? "schon" : "gerade nicht")}");
                continue;
            }
            var result = await actions.RunAsync(run.AgentId, AgentActions.ServiceControl, new Dictionary<string, string> { ["name"] = service.Name, ["op"] = o.Op!, ["why"] = $"Job „{job.Name}“" }, User(run), CancellationToken.None);
            if (result.Ok) done.Add(name); else { failed.Add(name); run.Errors += $"{name}: {result.Message}\n"; run.Code ??= InstallCauses.InnerCode(result.Message); }
            Note(run, job, $"Dienst „{name}“ {(result.Ok ? Verb(o.Op) : $"nicht {Verb(o.Op)}: {result.Message}")}");
        }
        var state = failed.Count > 0 ? JobRunEntity.Failed : missing.Count > 0 ? done.Count + idle.Count == 0 ? JobRunEntity.Failed : JobRunEntity.Warning : done.Count > 0 ? JobRunEntity.Ok : JobRunEntity.Skipped;
        var message = failed.Count > 0 ? $"{Names(failed)} nicht {Verb(o.Op)}" : missing.Count > 0 ? $"{Names(missing)} gibt es auf diesem Gerät nicht" : done.Count > 0 ? $"{Names(done)} {Verb(o.Op)}" : o.Op == JobRules.Start ? $"{Names(idle)} lief schon" : $"{Names(idle)} lief nicht";
        await FinishAsync(db, run, state, message, CancellationToken.None);
    }

    private static string Verb(string? op) => op switch { JobRules.Start => "gestartet", JobRules.Stop => "beendet", _ => "neu gestartet" };
    private static string Names(IReadOnlyList<string> names) => string.Join(", ", names.Take(5).Select(n => $"„{n}“")) + (names.Count > 5 ? $" und {names.Count - 5} weitere" : "");

    private static T? Read<T>(string? json) where T : class
    {
        try { return json is null ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    // ---------- Deinstallieren ----------

    private async Task UninstallAsync(AsyncServiceScope scope, BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o, AgentEntity agent)
    {
        List<(string Id, string Name, string? Version)> found = [];
        if (o.Source == JobRules.Windows)
        {
            var list = await actions.RunAsync(agent.Id, AgentActions.Software, new Dictionary<string, string>(), User(run), CancellationToken.None);
            if (!list.Ok || Read<List<SoftwareDto>>(list.Output) is not { } software) { await RefusedAsync(db, run, job, list.Ok ? "Das Gerät hat seine Programme nicht genannt." : list.Message); return; }
            found = [.. software.Where(s => (o.Programs ?? []).Any(p => PackageRules.NameMatches(p.Id, s.Name))).DistinctBy(s => s.Id).Select(s => (s.Id, s.Name, s.Version))];
        }
        else
        {
            var stand = (await scope.ServiceProvider.GetRequiredService<PackageService>().StandsAsync(db, [agent.Id], CancellationToken.None))[agent.Id];
            found = [.. (o.Programs ?? []).Select(p => stand.Find(p.Id)).OfType<InstalledPackage>().Select(p => (p.Id, p.Name, (string?)p.Version))];
        }
        if (o.Below is { } below)
            foreach (var p in found.Where(p => string.IsNullOrEmpty(p.Version) || PackageRules.Compare(p.Version, below) >= 0).ToList())
            {
                found.Remove(p);
                Note(run, job, string.IsNullOrEmpty(p.Version) ? $"„{p.Name}“ bleibt, die Version ist unbekannt" : $"„{p.Name}“ {p.Version} bleibt, es ist nicht älter als {below}");
            }
        if (found.Count == 0) { await FinishAsync(db, run, JobRunEntity.Skipped, o.Below is null ? "Nicht installiert, nichts zu tun." : "Keine ältere Version installiert, nichts zu tun.", CancellationToken.None); return; }
        List<JobStepItem> items = [];
        foreach (var (id, name, version) in found)
        {
            var result = o.Source == OwnPackaging.Manager
                ? await scope.ServiceProvider.GetRequiredService<PackageService>().UninstallOwnAsync(db, scope.ServiceProvider.GetRequiredService<AuditLog>(), agent, new(id, name, version ?? "", null), $"Job „{job.Name}“", CancellationToken.None)
                : o.Source == JobRules.Windows
                ? await actions.RunAsync(agent.Id, AgentActions.SoftwareUninstall, new Dictionary<string, string> { ["id"] = id, ["why"] = $"Job „{job.Name}“" }, User(run), CancellationToken.None)
                : await actions.RunAsync(agent.Id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "appuninstall", ["id"] = id, ["name"] = name, ["why"] = $"Job „{job.Name}“" }, User(run), CancellationToken.None);
            if (o.Source != OwnPackaging.Manager && o.Source != JobRules.Windows)
                await scope.ServiceProvider.GetRequiredService<PackageService>().RecordAsync(db, scope.ServiceProvider.GetRequiredService<AuditLog>(), agent.Id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "appuninstall", ["id"] = id, ["name"] = name }, $"Job „{job.Name}“", result.JobId(), CancellationToken.None);
            items.Add(new(name, result.JobId() ?? result.ReportId(), result.JobId() is null ? result.Ok : null, result.JobId() is null ? result.Message : null, result.Ok ? null : InstallCauses.Find(o.Source!, null, null, result.Message, null)));
            Note(run, job, $"Deinstallation von „{name}“{(string.IsNullOrEmpty(version) ? "" : " " + version)} {(!result.Ok ? $"nicht möglich: {result.Message}" : result.JobId() is null ? "fertig" : "beauftragt")}");
        }
        Set(run, new() { Phase = JobStep.Removing, Since = time.GetUtcNow(), Until = time.GetUtcNow() + RemoveLimit, Items = items });
        await db.SaveChangesAsync();
        foreach (var early in items.Select(i => i.Job is { } n && _early.TryRemove(n, out var e) ? e.Result : null).OfType<JobResultDto>().ToList()) await CompleteAsync(db, agent.Id, early, CancellationToken.None);
        await RemovedAsync(db, run, CancellationToken.None);
    }

    /// <summary>Sind alle Programme durch, steht das Ergebnis fest.</summary>
    private async Task RemovedAsync(BastionDbContext db, JobRunEntity run, CancellationToken ct)
    {
        if (run.State != JobRunEntity.Running || Step(run) is not { Phase: JobStep.Removing, Items: { } items } || items.Any(i => i.Ok is null)) return;
        var (good, bad) = (items.Where(i => i.Ok == true).Select(i => i.Name).ToList(), items.Where(i => i.Ok == false).ToList());
        run.Code = bad.Select(i => i.Code).FirstOrDefault(c => c is not null);
        run.Errors = string.Join('\n', bad.Select(i => $"{i.Name}: {i.Message}"));
        await FinishAsync(db, run, bad.Count > 0 ? JobRunEntity.Failed : JobRunEntity.Ok, bad.Count > 0 ? $"{Names([.. bad.Select(b => b.Name)])} nicht deinstalliert" + (good.Count > 0 ? $", {Names(good)} schon" : "") : $"{Names(good)} deinstalliert", ct);
    }

    // ---------- Meldungen der Agents ----------

    /// <summary>Ein Auftrag ist zu Ende: eine Deinstallation oder die Rückfrage vor dem Neustart.</summary>
    public async Task CompleteAsync(BastionDbContext db, Guid agent, JobResultDto result, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var run in await db.JobRuns.Where(r => r.AgentId == agent && r.State == JobRunEntity.Running && r.StepJson != null).ToListAsync(ct))
        {
            var step = Step(run);
            if (_book.Jobs.GetValueOrDefault(run.JobId) is not { } job) continue;
            if (step.Phase == JobStep.Asked && step.Job == result.JobId)
            {
                if (!result.Ok) { await FinishAsync(db, run, JobRunEntity.Failed, result.Message, ct); return; }
                // Eine Rückfrage nach Updates hat diese abgelöst. Der Neustart kommt trotzdem, nur später.
                if (result.Message == UpdateRestartReplaced) { Set(run, step with { Job = null, Until = now + ReplacedLimit }); Note(run, job, "Eine Rückfrage nach Updates hat diese abgelöst, Bastion wartet auf den Neustart"); await db.SaveChangesAsync(ct); return; }
                // Beim Neustart kommt die Bestätigung oft erst danach, dann ist schon alles erledigt.
                if (await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.StartedUtc ?? a.BootTimeUtc).FirstOrDefaultAsync(ct) is { } boot && Rebooted(step, boot))
                {
                    await FinishAsync(db, run, JobRunEntity.Ok, JobRules.Options(job).Op == JobRules.Shutdown ? "Heruntergefahren." : Restarted(step, boot, tracker.ConnectedSince(agent) ?? now), ct);
                    return;
                }
                Set(run, step with { Phase = JobStep.Restarting, Since = now, Until = now + RestartLimit });
                Note(run, job, result.Message);
                await db.SaveChangesAsync(ct);
                return;
            }
            if (step.Items is { } items && items.Any(i => i.Job == result.JobId && i.Ok is null))
            {
                Set(run, step with { Items = [.. items.Select(i => i.Job != result.JobId ? i : i with { Ok = result.Ok, Message = result.Message, Cause = result.Ok ? null : i.Cause ?? InstallCauses.Find(JobRules.Options(job).Source!, i.Code, null, result.Message, null) })] });
                Note(run, job, $"„{items.First(i => i.Job == result.JobId).Name}“ {(result.Ok ? "deinstalliert" : $"nicht deinstalliert: {result.Message}")}");
                await db.SaveChangesAsync(ct);
                await RemovedAsync(db, run, ct);
                return;
            }
        }
        _early[result.JobId] = (result, now);
    }

    /// <summary>Einzelheiten zu einer Deinstallation: Fehlercode und Ursache. Sie kommen kurz vor oder nach dem Ende des Auftrags.</summary>
    public async Task ReportAsync(BastionDbContext db, Guid agent, InstallReportDto report, CancellationToken ct)
    {
        if (report.Ok || string.IsNullOrEmpty(report.JobId)) return;
        var since = time.GetUtcNow().AddMinutes(-30);
        foreach (var run in await db.JobRuns.Where(r => r.AgentId == agent && r.StepJson != null && (r.State == JobRunEntity.Running || r.FinishedUtc > since)).ToListAsync(ct))
        {
            if (Step(run) is not { Items: { } items } step || !items.Any(i => i.Job == report.JobId)) continue;
            var cause = InstallCauses.Find(report.Source, report.Code, report.Inner, report.Message, report.Log is { } log ? InstallLog.Unpack(log) : null);
            Set(run, step with { Items = [.. items.Select(i => i.Job != report.JobId ? i : i with { Cause = cause, Code = report.Code })] });
            run.Code ??= report.Code;
            Note(run, _book.Jobs.GetValueOrDefault(run.JobId), $"Ursache: {InstallCauses.All.GetValueOrDefault(cause)?.Text ?? cause}{(report.Code is { } code ? $" ({InstallCauses.Show(code)})" : "")}");
            await db.SaveChangesAsync(ct);
            return;
        }
    }

    // ---------- Wake-on-LAN ----------

    private async Task WakeAsync(BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o, AgentEntity agent)
    {
        if (o.Macs is { Count: > 0 } others)
        {
            var sent = await actions.RunAsync(agent.Id, AgentActions.WakeOnLan, new Dictionary<string, string> { ["macs"] = string.Join(',', others) }, User(run), CancellationToken.None);
            if (!sent.Ok) await RefusedAsync(db, run, job, sent.Message);
            else await FinishAsync(db, run, JobRunEntity.Ok, others.Count == 1 ? $"Weckpaket an {others[0]} gesendet" : $"Weckpakete an {others.Count} Adressen gesendet", CancellationToken.None);
            return;
        }
        if (tracker.IsConnected(agent.Id)) { await FinishAsync(db, run, JobRunEntity.Skipped, "Das Gerät läuft schon.", CancellationToken.None); return; }
        List<NetworkAdapterDto> adapters;
        try { adapters = string.IsNullOrEmpty(agent.NetworkJson) ? [] : JsonSerializer.Deserialize<List<NetworkAdapterDto>>(agent.NetworkJson) ?? []; }
        catch (JsonException) { adapters = []; }
        var macs = string.Join(',', adapters.Select(n => n.Mac).Where(m => !string.IsNullOrEmpty(m)).Distinct());
        if (macs.Length == 0) { await FinishAsync(db, run, JobRunEntity.Failed, "Bastion kennt keine MAC-Adresse dieses Geräts.", CancellationToken.None); return; }
        var near = await db.Agents.AsNoTracking().Where(a => a.Id != agent.Id && (agent.SiteId != null && a.SiteId == agent.SiteId || agent.LastRemoteIp != null && a.LastRemoteIp == agent.LastRemoteIp))
            .OrderByDescending(a => a.SiteId == agent.SiteId).Select(a => new { a.Id, a.Hostname }).ToListAsync();
        List<string> by = [];
        foreach (var helper in near.Where(a => tracker.IsConnected(a.Id)).Take(3))
            if ((await actions.RunAsync(helper.Id, AgentActions.WakeOnLan, new Dictionary<string, string> { ["macs"] = macs }, User(run), CancellationToken.None)).Ok) by.Add(helper.Hostname);
        if (by.Count == 0) { await FinishAsync(db, run, JobRunEntity.Failed, "Kein anderes Gerät am selben Standort oder im selben Netz ist online, das wecken könnte.", CancellationToken.None); return; }
        Note(run, job, $"Weckpaket gesendet über {string.Join(", ", by)}");
        if (o.Verify != true) { await FinishAsync(db, run, JobRunEntity.Ok, $"Weckpaket gesendet über {string.Join(", ", by)}", CancellationToken.None); return; }
        Set(run, new() { Phase = JobStep.Waking, Since = time.GetUtcNow(), Until = time.GetUtcNow() + WakeLimit });
        await db.SaveChangesAsync();
    }

    // ---------- Schwachstellen-Scan ----------

    private async Task ScanAsync(BastionDbContext db, JobRunEntity run, JobEntity job, JobOptions o)
    {
        var now = time.GetUtcNow();
        Set(run, new() { Phase = JobStep.Scanning, Since = now, Until = now + ScanLimit });
        Note(run, job, o.Files == true ? "Scan angefordert, auch nach Programmen ohne Installation und alten Setup-Dateien" : "Scan angefordert");
        await db.SaveChangesAsync();
        await scans.RequestAsync(db, [run.AgentId], User(run), CancellationToken.None, o.Files ?? false);
        // Für manche Geräte gibt es keine Quelle, dann merkt sich der Scan auch nichts vor.
        if (!await db.VulnScans.AnyAsync(s => s.AgentId == run.AgentId && s.RequestedUtc != null)) await FinishAsync(db, run, JobRunEntity.Skipped, "Für dieses Gerät gibt es keine Daten zu Schwachstellen.", CancellationToken.None);
    }

    // ---------- Beobachten ----------

    private async Task WatchAsync(BastionDbContext db, JobBook book, List<JobRunEntity> open, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var run in open.Where(r => r.State == JobRunEntity.Running && !_busy.ContainsKey(r.AgentId)).ToList())
        {
            var step = Step(run);
            if (book.Jobs.GetValueOrDefault(run.JobId) is not { } job) continue;
            switch (step.Phase)
            {
                case JobStep.Asked or JobStep.Restarting: await WatchPowerAsync(db, run, job, step, now, ct); break;
                case JobStep.Waking:
                    if (tracker.ConnectedSince(run.AgentId) is { } back) await FinishAsync(db, run, JobRunEntity.Ok, (int)Math.Round((back - step.Since).TotalMinutes) is > 0 and var n ? $"Nach {Count(n, "1 Minute", "Minuten")} wach" : "Gleich wach geworden", ct);
                    else if (now > step.Until) await FinishAsync(db, run, JobRunEntity.Failed, "Das Gerät hat sich nach dem Wecken nicht gemeldet.", ct);
                    break;
                case JobStep.Removing when now > step.Until && step.Items is { } items && !items.Any(i => i.Ok is null && installs.Pending(run.AgentId, i.Job)):
                    Set(run, step with { Items = [.. items.Select(i => i.Ok is null ? i with { Ok = false, Message = "Keine Rückmeldung vom Gerät." } : i)] });
                    await RemovedAsync(db, run, ct);
                    break;
                case JobStep.Script when now > step.Until: await FinishAsync(db, run, JobRunEntity.Failed, "Keine Rückmeldung vom Gerät. Vielleicht ist es während des Befehls ausgegangen.", ct); break;
                case JobStep.Scanning:
                    var scan = await db.VulnScans.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == run.AgentId, ct);
                    if (scan?.CancelledUtc > step.Since) await FinishAsync(db, run, JobRunEntity.Cancelled, "Jemand hat den Scan abgebrochen.", ct);
                    else if (scan is { RequestedUtc: null, Error: { } error }) await FinishAsync(db, run, JobRunEntity.Failed, error, ct);
                    else if (scan is { RequestedUtc: null } && scan.ScannedUtc > step.Since)
                    {
                        var programs = await db.VulnPrograms.CountAsync(p => p.AgentId == run.AgentId, ct);
                        await FinishAsync(db, run, JobRunEntity.Ok, programs == 0 ? "Fertig, keine Schwachstellen gefunden" : $"Fertig, {Count(programs, "1 Programm", "Programme")} mit Schwachstellen", ct);
                    }
                    else if (now > step.Until) await FinishAsync(db, run, JobRunEntity.Failed, "Der Scan wurde nicht fertig.", ct);
                    break;
                case JobStep.Telling when step.Notice is { } notice: await WatchNoticeAsync(db, run, notice, step, now, ct); break;
                case JobStep.Installing when step.Items is not null: await WatchInstallAsync(db, run, step, now, ct); break;
                case JobStep.Securing when now > step.Until: await FinishAsync(db, run, JobRunEntity.Failed, "Das Absichern wurde nicht fertig, der Job lief nicht.", ct); break;
                case JobStep.Working when now - step.Since > WorkLimit: await FinishAsync(db, run, JobRunEntity.Failed, "Bastion wurde während des Laufs neu gestartet. Ob er fertig wurde, ist nicht bekannt.", ct); break;
            }
        }
    }

    // ---------- Nachrichten und Wartungen: ein Vorgang für viele Geräte ----------

    private async Task GroupsAsync(BastionDbContext db, JobBook book, List<JobRunEntity> open, DateTimeOffset now, CancellationToken ct)
    {
        var due = open.Where(r => r.State == JobRunEntity.Waiting && r.DueUtc <= now && r.UntilUtc > now).ToLookup(r => r.JobId);
        foreach (var group in due)
        {
            if (book.Jobs.GetValueOrDefault(group.Key) is not { } job) continue;
            if (job.Kind == JobKinds.Notice)
                foreach (var part in group.Where(r => tracker.ConnectedSince(r.AgentId) is { } since && now - since >= Settle).GroupBy(r => (r.SlotUtc, r.By, book.Devices.GetValueOrDefault(r.AgentId)?.Customer))) await TellAsync(db, job, [.. part], now, ct);
            // Eine Wartung hilft auch einem Gerät, das gerade aus ist: Es fehlt ohne Alarm.
            else if (job.Kind == JobKinds.Maintenance)
                foreach (var part in group.GroupBy(r => (r.SlotUtc, r.By))) await MaintainAsync(db, job, [.. part], now, ct);
        }
    }

    private async Task TellAsync(BastionDbContext db, JobEntity job, List<JobRunEntity> runs, DateTimeOffset now, CancellationToken ct)
    {
        var (o, ids) = (JobRules.Options(job), runs.Select(r => r.AgentId).ToList());
        var agents = await db.Agents.Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var user = job.UserId is { } id && await db.Users.AnyAsync(u => u.Id == id, ct) ? id : Guid.Empty;
        // Ohne Benutzer gibt es niemanden, bei dem eine Antwort ankäme. Der Chat landet dann bei allen, die ihn sehen dürfen.
        var author = string.IsNullOrWhiteSpace(job.UpdatedBy) ? job.CreatedBy : job.UpdatedBy;
        var notice = await notices.SendAsync(db, agents, null, user, author, o.Title is { Length: > 0 } title ? title : job.Name, o.Text ?? "", o.Close ?? 0, o.Reply == true, [], false, ct);
        foreach (var run in runs)
        {
            (run.State, run.StartedUtc, run.Late) = (JobRunEntity.Running, now, run.Occasion == JobRunEntity.BySlot && now - run.SlotUtc > LateAfter);
            Set(run, new() { Phase = JobStep.Telling, Since = now, Notice = notice.Id, Until = now.AddHours(o.Hours ?? 24) });
            Note(run, job, "Nachricht an das Gerät geschickt");
        }
        await db.SaveChangesAsync(ct);
        _ = Task.Run(() => notices.DeliverAsync(notice, ids, [], author), CancellationToken.None);
    }

    /// <summary>Angezeigt genügt. Bestätigt jemand sie erst danach, trägt <see cref="NoticedAsync"/> das nach.</summary>
    private async Task WatchNoticeAsync(BastionDbContext db, JobRunEntity run, Guid notice, JobStep step, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.NoticeRecipients.AsNoTracking().Where(r => r.NoticeId == notice && r.AgentId == run.AgentId).Select(r => new { r.State, r.Info, Replied = r.ChatId != null }).ToListAsync(ct);
        if (rows.Count == 0) { await FinishAsync(db, run, JobRunEntity.Failed, "Die Nachricht gibt es nicht mehr.", ct); return; }
        var seen = rows.Count(r => r.State is NoticeStates.Shown or NoticeStates.Confirmed or NoticeStates.Closed or NoticeStates.Sent);
        if (seen > 0) await FinishAsync(db, run, JobRunEntity.Ok, NoticeWords(seen, rows.Count(r => r.State == NoticeStates.Confirmed), rows.Count(r => r.Replied)), ct);
        else if (rows.TrueForAll(r => r.State == NoticeStates.Failed)) await FinishAsync(db, run, JobRunEntity.Failed, rows[0].Info is { Length: > 0 } info ? info : "Die Nachricht kam nicht an.", ct);
        else if (rows.TrueForAll(r => r.State is NoticeStates.Missed or NoticeStates.Failed)) await FinishAsync(db, run, JobRunEntity.Skipped, "Niemand hat die Nachricht gesehen, der Benutzer hat sich vorher abgemeldet.", ct);
        else if (now > step.Until) await FinishAsync(db, run, JobRunEntity.Expired, "Niemand war angemeldet, solange die Nachricht gültig war.", ct);
    }

    /// <summary>Was aus der Nachricht wurde, in einem Satz.</summary>
    /// <param name="confirmed">Mit OK oder mit einer Antwort.</param>
    internal static string NoticeWords(int seen, int confirmed, int replied)
        => seen <= 1 ? "Nachricht angezeigt" + (replied > 0 ? " und beantwortet" : confirmed > 0 ? " und bestätigt" : "")
            : $"Nachricht {seen} Benutzern angezeigt" + (confirmed > 0 ? $", bestätigt: {confirmed}" : "") + (replied > 0 ? $", beantwortet: {replied}" : "");

    /// <summary>Ein Benutzer hat eine Nachricht bestätigt oder beantwortet. Der Lauf ist dann meist schon fertig, seine Meldung und sein Ablauf bekommen es trotzdem mit (ab 0.106.0).</summary>
    public async Task NoticedAsync(BastionDbContext db, Guid agent, Guid notice)
    {
        var since = time.GetUtcNow().AddDays(-30);
        var runs = await db.JobRuns.Where(r => r.AgentId == agent && r.State == JobRunEntity.Ok && r.StepJson != null && r.FinishedUtc > since).OrderByDescending(r => r.FinishedUtc).Take(200).ToListAsync();
        if (runs.Find(r => Step(r) is { Phase: JobStep.Telling } step && step.Notice == notice) is not { } run) return;
        var rows = await db.NoticeRecipients.AsNoTracking().Where(r => r.NoticeId == notice && r.AgentId == agent).Select(r => new { r.State, Replied = r.ChatId != null }).ToListAsync();
        var text = NoticeWords(rows.Count(r => r.State is NoticeStates.Shown or NoticeStates.Confirmed or NoticeStates.Closed or NoticeStates.Sent), rows.Count(r => r.State == NoticeStates.Confirmed), rows.Count(r => r.Replied));
        if (text == run.Message) return;
        run.Message = text;
        Note(run, _book.Jobs.GetValueOrDefault(run.JobId), text);
        await db.SaveChangesAsync();
    }

    private async Task MaintainAsync(BastionDbContext db, JobEntity job, List<JobRunEntity> runs, DateTimeOffset now, CancellationToken ct)
    {
        var o = JobRules.Options(job);
        var by = User(runs[0]);
        var end = now.AddMinutes(o.Minutes ?? 240);
        db.MaintenanceWindows.Add(new()
        {
            Id = Guid.CreateVersion7(), Kind = MaintenanceWindows.Once, Origin = MaintenanceWindows.Job, Name = o.Title is { Length: > 0 } title ? title : job.Name, Description = $"Aus dem Job „{job.Name}“", StartUtc = now, EndUtc = end,
            PauseChecks = o.Quiet == false, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by, Devices = [.. runs.Select(r => new MaintenanceWindowDeviceEntity { AgentId = r.AgentId })],
        });
        foreach (var run in runs) (run.State, run.StartedUtc) = (JobRunEntity.Running, now);
        await db.SaveChangesAsync(ct);
        await maintenance.RunAsync(false, ct);
        foreach (var run in runs) await FinishAsync(db, run, JobRunEntity.Ok, $"In Wartung bis {end.ToLocalTime():dd.MM.yyyy, HH:mm} Uhr", ct);
    }
}
