using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <param name="Wave">Welle, beginnt bei 1. Die nächste beginnt erst, wenn die vorige fertig ist.</param>
/// <param name="State">waiting, running, done, failed oder skipped.</param>
/// <param name="From">Version vor dem Update.</param>
public sealed record RunItem(Guid Id, string Name, int Wave, string State = "waiting", string? Message = null, string? From = null, string? To = null, DateTimeOffset? AtUtc = null, string? Output = null);

/// <param name="Script">Befehle oder Einträge mit Platzhaltern, bei Updates leer.</param>
/// <param name="Sealed">Werte der eigenen Platzhalter, verschlüsselt, denn darunter sind oft Kennwörter. Am Ende des Auftrags fallen sie weg.</param>
/// <param name="PauseMinutes">So lange beobachtet Bastion eine fertige Welle, bevor die nächste beginnt.</param>
/// <param name="StopOnError">Nach einem Fehler anhalten, statt weiterzumachen.</param>
/// <param name="Firmware">Bei Updates danach auch die Firmware des Routers anheben. Das braucht einen zweiten Neustart.</param>
/// <param name="Major">Bei einer OPNsense die nächste Hauptversion statt der Updates.</param>
public sealed record RunPlan(IReadOnlyList<RunItem> Items, string? Script = null, string? Sealed = null, bool Guard = true, int PauseMinutes = 10, bool StopOnError = true, bool Firmware = false, DateTimeOffset? NextUtc = null, bool Major = false)
{
    public static RunPlan? Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<RunPlan>(json ?? "") is { Items: not null } plan ? plan : null; }
        catch (JsonException) { return null; }
    }
    /// <summary>Für die Übersicht der Aufträge (netkit.js). Geräte, die der Benutzer nicht sehen darf, zählen nur mit.</summary>
    public object Show(RunEntity run, IReadOnlySet<Guid> visible, bool output) => new
    {
        id = run.Id, title = run.Title, kind = run.Kind, state = run.State, at = run.CreatedUtc, by = run.CreatedBy, start = run.StartUtc, ended = run.EndedUtc, next = NextUtc, pause = PauseMinutes, waves = Items.Max(i => i.Wave),
        items = Items.Where(i => visible.Contains(i.Id)).Select(i => new { id = i.Id, name = i.Name, wave = i.Wave, state = i.State, message = i.Message, from = i.From, to = i.To, at = i.AtUtc, output = output ? i.Output : null }), hidden = Items.Count(i => !visible.Contains(i.Id)),
    };
    /// <summary>Welle, in der noch etwas offen ist.</summary>
    public int? Wave => Items.Where(i => i.State is "waiting" or "running").Select(i => (int?)i.Wave).Min();
}

/// <summary>Aufträge an mehrere Geräte in Wellen nacheinander: erst wenige, dann immer mehr. Für MikroTik und OPNsense.</summary>
public abstract class WaveRuns<TRun>(IServiceScopeFactory scopes, IDataProtector protector, TimeProvider time, ILogger logger) : BackgroundService where TRun : RunEntity, new()
{
    protected const int Most = 500;
    private const int Parallelism = 5;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    protected IServiceScopeFactory Scopes => scopes;
    protected TimeProvider Time => time;

    /// <summary>Was an einem Gerät zu tun ist.</summary>
    protected abstract Task<(bool Ok, string? Message, string? To, string? Output)> DoAsync(TRun run, RunItem item, RunPlan plan, CancellationToken ct);

    /// <returns>Ein Gerät aus den Wellen davor, das nicht mehr antwortet.</returns>
    protected abstract Task<Guid?> GoneAsync(BastionDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct);

    protected Dictionary<string, string>? Open(string? sealedValues)
    {
        try { return sealedValues is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(protector.Unprotect(sealedValues)); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException) { return null; }
    }

    /// <summary>Teilt die Geräte auf Wellen auf: erst einer, dann immer mehr.</summary>
    /// <param name="first">So viele in der ersten Welle.</param>
    public static int[] Waves(int count, int first)
    {
        var waves = new int[count];
        for (int i = 0, wave = 1, size = Math.Max(1, first); i < count; wave++, size *= 3)
            for (var n = 0; n < size && i < count; n++) waves[i++] = wave;
        return waves;
    }

    protected async Task<TRun> AddAsync(BastionDbContext db, string kind, string title, IReadOnlyList<(Guid Id, string Name)> devices, RunPlan options, IReadOnlyDictionary<string, string>? values, int first, DateTimeOffset? start, string user, CancellationToken ct)
    {
        var waves = Waves(devices.Count, first);
        var run = new TRun
        {
            Id = Guid.CreateVersion7(), Title = title.Length > 200 ? title[..200] : title, Kind = kind, CreatedUtc = Time.GetUtcNow(), CreatedBy = user, StartUtc = start, State = start is null ? "running" : "waiting",
            PlanJson = JsonSerializer.Serialize(options with { Sealed = values is { Count: > 0 } ? protector.Protect(JsonSerializer.Serialize(values)) : null, Items = [.. devices.Select((d, i) => new RunItem(d.Id, d.Name, waves[i]))] }),
        };
        db.Set<TRun>().Add(run);
        await db.SaveChangesAsync(ct);
        return run;
    }

    /// <summary>Anhalten, weitermachen oder beenden. Was an einem Gerät gerade läuft, läuft zu Ende.</summary>
    public async Task<bool> SwitchAsync(BastionDbContext db, Guid id, string state, CancellationToken ct)
    {
        await _write.WaitAsync(ct);
        try
        {
            if (await db.Set<TRun>().FirstOrDefaultAsync(r => r.Id == id, ct) is not { } run || run.State is "done" or "stopped") return false;
            run.State = state;
            if (state == "stopped")
            {
                run.EndedUtc = Time.GetUtcNow();
                if (RunPlan.Parse(run.PlanJson) is { } plan) run.PlanJson = JsonSerializer.Serialize(plan with { Sealed = null, Items = [.. plan.Items.Select(i => i.State == "waiting" ? i with { State = "skipped", Message = "Auftrag beendet" } : i)] });
            }
            await db.SaveChangesAsync(ct);
            return true;
        }
        finally { _write.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Was beim letzten Beenden lief: Das Gerät hat den Befehl vielleicht schon, darum nicht noch einmal.
            await using (var scope = Scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                foreach (var run in await db.Set<TRun>().Where(r => r.EndedUtc == null).ToListAsync(stoppingToken))
                    if (RunPlan.Parse(run.PlanJson) is { } plan && plan.Items.Any(i => i.State == "running"))
                        run.PlanJson = JsonSerializer.Serialize(plan with { Items = [.. plan.Items.Select(i => i.State == "running" ? i with { State = "failed", Message = "Bastion wurde währenddessen neu gestartet. Bitte am Gerät nachsehen." } : i)] });
                await db.SaveChangesAsync(stoppingToken);
            }
            using var timer = new PeriodicTimer(Every, Time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await StepAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Aufträge an mehrere Geräte fehlgeschlagen"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    internal async Task StepAsync(CancellationToken ct)
    {
        await using var scope = Scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = Time.GetUtcNow();
        foreach (var run in await db.Set<TRun>().Where(r => r.EndedUtc == null && (r.State == "running" || r.State == "waiting" && r.StartUtc <= now)).ToListAsync(ct))
        {
            if (RunPlan.Parse(run.PlanJson) is not { } plan) { (run.State, run.EndedUtc) = ("failed", now); await db.SaveChangesAsync(ct); continue; }
            if (run.State == "waiting") { run.State = "running"; await db.SaveChangesAsync(ct); }
            if (plan.Wave is not { } wave)
            {
                (run.State, run.EndedUtc) = (plan.Items.Any(i => i.State == "failed") ? "failed" : "done", now);
                run.PlanJson = JsonSerializer.Serialize(plan with { Sealed = null });
                await db.SaveChangesAsync(ct);
                continue;
            }
            var mine = plan.Items.Where(i => i.Wave == wave).ToList();
            if (mine.All(i => i.State == "waiting") && plan.Items.Any(i => i.Wave < wave))
            {
                // Vor der nächsten Welle: Frist abwarten und nachsehen, ob die bisherigen noch da sind.
                if (plan.NextUtc is not { } next) { await SaveAsync(run.Id, p => p with { NextUtc = now.AddMinutes(p.PauseMinutes) }, ct); continue; }
                if (next > now) continue;
                var ids = plan.Items.Where(i => i.Wave < wave && i.State == "done").Select(i => i.Id).ToList();
                if (await GoneAsync(db, ids, ct) is { } gone) { await SaveAsync(run.Id, p => p with { Items = [.. p.Items.Select(i => i.Id == gone ? i with { State = "failed", Message = "Danach nicht mehr erreichbar" } : i)] }, ct, "paused"); continue; }
                await SaveAsync(run.Id, p => p with { NextUtc = null }, ct);
            }
            foreach (var item in mine.Where(i => i.State == "waiting").Take(Parallelism - mine.Count(i => i.State == "running")))
            {
                await SaveAsync(run.Id, p => Set(p, item.Id, i => i with { State = "running", AtUtc = now }), ct);
                _running[item.Id] = Task.Run(async () =>
                {
                    RunItem Result(RunItem i, (bool Ok, string? Message, string? To, string? Output) r) => i with { State = r.Ok ? "done" : "failed", Message = r.Message, To = r.To, Output = r.Output is { Length: > 4000 } o ? o[..4000] : r.Output, AtUtc = Time.GetUtcNow() };
                    (bool Ok, string? Message, string? To, string? Output) result;
                    try { result = await DoAsync(run, item, plan, ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Auftrag an {Name} fehlgeschlagen", item.Name); result = (false, ex.Message, null, null); }
                    await SaveAsync(run.Id, p => Set(p, item.Id, i => Result(i, result)), CancellationToken.None, !result.Ok && plan.StopOnError ? "paused" : null);
                    _running.TryRemove(item.Id, out _);
                }, CancellationToken.None);
            }
        }
    }

    protected static RunPlan Set(RunPlan plan, Guid id, Func<RunItem, RunItem> change) => plan with { Items = [.. plan.Items.Select(i => i.Id == id ? change(i) : i)] };

    /// <summary>Mehrere Geräte melden ihr Ergebnis gleichzeitig, darum immer am frischen Stand ändern.</summary>
    protected async Task SaveAsync(Guid id, Func<RunPlan, RunPlan> change, CancellationToken ct, string? state = null)
    {
        await _write.WaitAsync(ct);
        try
        {
            await using var scope = Scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (await db.Set<TRun>().FirstOrDefaultAsync(r => r.Id == id, ct) is not { } run || RunPlan.Parse(run.PlanJson) is not { } plan) return;
            plan = change(plan);
            run.PlanJson = JsonSerializer.Serialize(plan);
            if (state is not null && run.State == "running" && plan.Items.Any(i => i.State == "waiting")) run.State = state;
            await db.SaveChangesAsync(ct);
        }
        finally { _write.Release(); }
    }
}
