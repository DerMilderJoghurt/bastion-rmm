using System.Collections.Concurrent;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Checks.Server;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Library;

/// <summary>Was bei Checks mit Skripten gerade unterwegs ist. Nur im Arbeitsspeicher.</summary>
public sealed class ScriptChecks(TimeProvider time)
{
    public const string SensorId = "script", ScriptField = "script", ValuesField = "values";

    private readonly ConcurrentDictionary<(Guid Check, Guid Device), DateTimeOffset> _running = new(), _again = new();

    /// <returns>false = dieser Check läuft auf diesem Gerät noch.</returns>
    public bool Begin(Guid check, Guid device, TimeSpan longest)
    {
        var now = time.GetUtcNow();
        if (_running.TryGetValue((check, device), out var until) && until > now) return false;
        _running[(check, device)] = now + longest;
        _again.TryRemove((check, device), out _);
        return true;
    }
    public void End(Guid check, Guid device) => _running.TryRemove((check, device), out _);

    /// <summary>Nach einer Selbstheilung: früher als sonst neu prüfen.</summary>
    public void Again(Guid check, Guid device, DateTimeOffset at) => _again[(check, device)] = at;
    public bool Wants(Guid check, Guid device) => _again.TryGetValue((check, device), out var at) && at <= time.GetUtcNow();
}

/// <summary>
/// Check „Skript“ (ab 0.111.0): Bastion lässt ein Skript aus der Bibliothek auf dem Gerät laufen und bewertet, was herauskommt. Weil das dauern kann, wartet die Messung nicht darauf:
/// Das Ergebnis kommt in den Verlauf, sobald das Gerät es meldet.
/// </summary>
public sealed class ScriptSensor(ScriptChecks checks, ScriptIndex index, AgentConnectionTracker tracker, TimeProvider time) : IServerSensor
{
    private static readonly TimeSpan WaitByHand = TimeSpan.FromSeconds(90);
    public string Id => ScriptChecks.SensorId;

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        var script = index.Find(measure.Input.Text(ScriptChecks.ScriptField));
        if (ScriptIndex.Unusable(script, check: true) is { } unusable) return Readings.Unclear(unusable);
        if (target.Agent is not { } agent) return Readings.Unclear("Skripte laufen nur auf Geräten mit Agent.");
        if (!tracker.IsConnected(agent.Id)) return measure.Manual ? Readings.Unclear(AgentActionService.Offline) : null;
        var use = ScriptUse.Of(script)!;
        var values = ScriptIndex.Parse(measure.Input.Text(ScriptChecks.ValuesField));
        var launcher = target.Services.GetRequiredService<ScriptLauncher>();
        var longest = TimeSpan.FromSeconds(use.Definition.Seconds + 300);

        if (measure.Test)
        {
            var (test, wrong) = await launcher.StartAsync(use, agent, values, ScriptRunEntity.ByTest, ct);
            if (test is null) return Readings.Unclear(wrong!);
            var done = await launcher.WaitAsync(test.Id, Math.Min(use.Definition.Seconds + 30, 600), ct);
            if (done is not { FinishedUtc: not null }) return Readings.Unclear(ScriptLauncher.LostText);
            return new(done.Message, Numbers(use, ScriptResults.Read(use.Definition, Dto(done)).Data, done), StatusOf(done));
        }

        if (!checks.Begin(measure.Check, agent.Id, longest)) return measure.Manual ? Readings.Unclear("Das Skript läuft auf diesem Gerät gerade noch.") : null;
        TaskCompletionSource<CheckResultDto?> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var manual = measure.Manual;
        var (run, problem) = await launcher.StartAsync(use, agent, values, ScriptRunEntity.ByCheck, ct, actor: "Check", check: measure.Check, done: async (services, r, outcome) =>
        {
            checks.End(measure.Check, agent.Id);
            try { finished.TrySetResult(await StoreAsync(services, use, agent, r, outcome, manual)); }
            finally { finished.TrySetResult(null); }
        });
        if (run is null)
        {
            checks.End(measure.Check, agent.Id);
            return problem == AgentActionService.Offline && !manual ? null : Readings.Unclear(problem!);
        }
        if (manual) measure.Stored = await Task.WhenAny(finished.Task, Task.Delay(WaitByHand, ct)) == finished.Task ? await finished.Task : null;
        return null;
    }

    /// <summary>Zahlen aus den Rückgaben und die Laufzeit, für den Verlauf.</summary>
    private static Dictionary<string, double> Numbers(ScriptUse use, System.Text.Json.JsonElement? data, ScriptRunEntity r) => new(ScriptResults.Numbers(use.Definition, data)) { ["runtime"] = Math.Round(r.Milliseconds / 1000d, 1) };

    private static ScriptResultDto Dto(ScriptRunEntity r) => new(r.Id, r.ExitCode, r.Output, r.Errors, r.Problem, r.Milliseconds, r.TimedOut, r.Truncated);

    /// <summary>Lief das Skript gar nicht oder nicht zu Ende, sagt das nichts über das, was es prüft.</summary>
    internal static SensorStatus StatusOf(ScriptRunEntity r) => r.Problem is { Length: > 0 } || r.TimedOut ? SensorStatus.Unknown : r.State switch { ScriptOutcome.Ok => SensorStatus.Ok, ScriptOutcome.Warn => SensorStatus.Warning, _ => SensorStatus.Error };

    private async Task<CheckResultDto> StoreAsync(IServiceProvider services, ScriptUse use, AgentEntity agent, ScriptRunEntity run, ScriptOutcome outcome, bool manual)
    {
        var (check, status) = (run.CheckId!.Value, StatusOf(run));
        var message = run.TimedOut ? "Das Skript wurde nicht rechtzeitig fertig, Bastion hat es abgebrochen." : run.Message;
        var healing = status is SensorStatus.Error or SensorStatus.Warning && await HealAsync(services, use, agent, check, status);
        CheckResultDto result = new(check, run.ResultUtc ?? run.FinishedUtc ?? time.GetUtcNow(), (int)status, message, Numbers(use, outcome.Data, run), (int)Math.Min(run.Milliseconds, int.MaxValue), manual);
        await services.GetRequiredService<CheckService>().StoreAsync(agent.Id, [result], CancellationToken.None, server: true, hold: healing && !use.Definition.Heal.AlarmNow);
        return result;
    }

    /// <summary>Selbstheilung: startet das zweite Skript, höchstens so oft wie eingestellt.</summary>
    /// <returns>true = sie läuft zum ersten Mal seit dem letzten guten Ergebnis. So lange wartet der Alarm.</returns>
    private async Task<bool> HealAsync(IServiceProvider services, ScriptUse use, AgentEntity agent, Guid check, SensorStatus status)
    {
        var heal = use.Definition.Heal;
        // Der Lauf der Selbstheilung löst selbst nie eine aus, und sich selbst heilt kein Skript, auch nicht nach einem Import.
        if (heal.Script is { } self && self == use.Script) return false;
        if (!heal.Enabled || status == SensorStatus.Warning && heal.On != "warn") return false;
        var db = services.GetRequiredService<BastionDbContext>();
        var now = time.GetUtcNow();
        var tries = await db.ScriptRuns.AsNoTracking().Where(r => r.CheckId == check && r.AgentId == agent.Id && r.Occasion == ScriptRunEntity.ByHeal && r.StartedUtc > now.AddHours(-heal.Hours)).Select(r => r.StartedUtc).ToListAsync();
        if (tries.Count >= heal.Max) return false;
        var name = heal.Script is { } id ? index.Find(id)?.Name : $"Selbstheilung von „{use.Name}“";
        ScriptUse? second = heal.Script is null
            ? new(null, use.Vault, name!, 0, new() { Shell = heal.Shell, Script = heal.Code, Seconds = use.Definition.Seconds, Platforms = use.Definition.Platforms, Edition = use.Definition.Edition, Bits = use.Definition.Bits })
            : ScriptIndex.UnusableForHealing(index.Find(heal.Script)) is null ? ScriptUse.Of(index.Find(heal.Script)) : null;
        if (second is null) return false;
        var good = await db.CheckResults.AsNoTracking().Where(r => r.CheckId == check && r.DeviceId == agent.Id && r.Status == (short)SensorStatus.Ok).OrderByDescending(r => r.AtUtc).Select(r => (DateTimeOffset?)r.AtUtc).FirstOrDefaultAsync();
        var (run, _) = await services.GetRequiredService<ScriptLauncher>().StartAsync(second, agent, null, ScriptRunEntity.ByHeal, CancellationToken.None, actor: "Selbstheilung", check: check, done: (_, _, _) =>
        {
            checks.Again(check, agent.Id, time.GetUtcNow().AddMinutes(heal.Recheck));
            return Task.CompletedTask;
        });
        if (run is null) return false;
        // Meldet sich das Gerät nicht mehr, wird trotzdem neu geprüft.
        checks.Again(check, agent.Id, now.AddSeconds(second.Definition.Seconds).AddMinutes(heal.Recheck));
        return !tries.Exists(t => good is null || t > good);
    }
}
