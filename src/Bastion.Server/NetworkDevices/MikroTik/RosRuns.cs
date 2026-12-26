using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <param name="Wave">Welle, beginnt bei 1. Die nächste beginnt erst, wenn die vorige fertig ist.</param>
/// <param name="State">waiting, running, done, failed oder skipped.</param>
/// <param name="From">Version vor dem Update.</param>
public sealed record RunItem(Guid Id, string Name, int Wave, string State = "waiting", string? Message = null, string? From = null, string? To = null, DateTimeOffset? AtUtc = null, string? Output = null);

/// <param name="Script">Befehle mit Platzhaltern, bei Updates leer.</param>
/// <param name="Sealed">Werte der eigenen Platzhalter, verschlüsselt, denn darunter sind oft Kennwörter. Am Ende des Auftrags fallen sie weg.</param>
/// <param name="PauseMinutes">So lange beobachtet Bastion eine fertige Welle, bevor die nächste beginnt.</param>
/// <param name="StopOnError">Nach einem Fehler anhalten, statt weiterzumachen.</param>
/// <param name="Firmware">Bei Updates danach auch die Firmware des Geräts anheben. Das braucht einen zweiten Neustart.</param>
public sealed record RunPlan(IReadOnlyList<RunItem> Items, string? Script = null, string? Sealed = null, bool Guard = true, int PauseMinutes = 10, bool StopOnError = true, bool Firmware = false, DateTimeOffset? NextUtc = null)
{
    public static RunPlan? Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<RunPlan>(json ?? "") is { Items: not null } plan ? plan : null; }
        catch (JsonException) { return null; }
    }
    /// <summary>Welle, in der noch etwas offen ist.</summary>
    public int? Wave => Items.Where(i => i.State is "waiting" or "running").Select(i => (int?)i.Wave).Min();
}

/// <summary>Aufträge an mehrere Router (ab 0.83.0): Befehle aus einer Vorlage oder Updates von RouterOS, in Wellen nacheinander.</summary>
public sealed partial class RosRuns(IServiceScopeFactory scopes, RosClient routers, RosChanges changes, RosBackups backups, AgentConnectionTracker tracker, IDataProtectionProvider protection, TimeProvider time, ILogger<RosRuns> logger) : BackgroundService
{
    public const string Update = "update", Script = "script";
    private const int Parallelism = 5, Most = 500;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10), Restart = TimeSpan.FromMinutes(12);
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly IDataProtector _protector = protection.CreateProtector("Bastion.MikroTik.Run.v1");

    private Dictionary<string, string>? Open(string? sealedValues)
    {
        try { return sealedValues is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(_protector.Unprotect(sealedValues)); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException) { return null; }
    }

    /// <summary>Platzhalter wie {{name}}. Was Bastion nicht selbst weiß, fragt es beim Ausführen.</summary>
    [GeneratedRegex(@"\{\{\s*([\p{L}\p{N}_ .-]{1,60}?)\s*\}\}")]
    private static partial Regex Holder();

    private static readonly Dictionary<string, Func<NetworkDeviceEntity, MikroTikState?, string>> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = (d, _) => d.Name, ["adresse"] = (d, _) => d.Host, ["kunde"] = (d, _) => d.Customer?.Name ?? "", ["standort"] = (d, _) => d.Site?.Name ?? "",
        ["modell"] = (_, s) => s?.Board ?? "", ["version"] = (_, s) => s?.Version ?? "", ["seriennummer"] = (_, s) => s?.One("routerboard").Get("serial-number") ?? "",
    };
    public static IReadOnlyCollection<string> KnownHolders => Known.Keys;
    /// <summary>Platzhalter, deren Wert der Benutzer angeben muss.</summary>
    public static IReadOnlyList<string> Asked(string script) => [.. Holder().Matches(script).Select(m => m.Groups[1].Value).Where(n => !Known.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Setzt die Werte ein. Sie werden so maskiert, dass sie in Anführungszeichen nichts anrichten.</summary>
    public static string Fill(string script, NetworkDeviceEntity device, MikroTikState? state, IReadOnlyDictionary<string, string>? values)
        => Holder().Replace(script, m => Ros.Quote(Known.TryGetValue(m.Groups[1].Value, out var own) ? own(device, state) : values?.FirstOrDefault(v => v.Key.Equals(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase)).Value ?? "")[1..^1]);

    /// <summary>Teilt die Router auf Wellen auf: erst einer, dann immer mehr.</summary>
    /// <param name="first">So viele in der ersten Welle.</param>
    public static int[] Waves(int count, int first)
    {
        var waves = new int[count];
        for (int i = 0, wave = 1, size = Math.Max(1, first); i < count; wave++, size *= 3)
            for (var n = 0; n < size && i < count; n++) waves[i++] = wave;
        return waves;
    }

    public async Task<(MikroTikRunEntity? Run, string? Problem)> CreateAsync(BastionDbContext db, string kind, string title, IReadOnlyList<NetworkDeviceEntity> devices, RunPlan options, IReadOnlyDictionary<string, string>? values, int first, DateTimeOffset? start, string user, CancellationToken ct)
    {
        if (devices.Count == 0) return (null, "Bitte mindestens einen Router wählen.");
        if (devices.Count > Most) return (null, $"Höchstens {Most} Router auf einmal.");
        if (kind == Script && string.IsNullOrWhiteSpace(options.Script)) return (null, "Die Vorlage enthält keine Befehle.");
        if (kind == Script && Asked(options.Script!).FirstOrDefault(n => string.IsNullOrWhiteSpace(values?.FirstOrDefault(v => v.Key.Equals(n, StringComparison.OrdinalIgnoreCase)).Value)) is { } missing) return (null, $"Für „{missing}“ fehlt der Wert.");
        var waves = Waves(devices.Count, first);
        var run = new MikroTikRunEntity
        {
            Id = Guid.CreateVersion7(), Title = title.Length > 200 ? title[..200] : title, Kind = kind, CreatedUtc = time.GetUtcNow(), CreatedBy = user, StartUtc = start, State = start is null ? "running" : "waiting",
            PlanJson = JsonSerializer.Serialize(options with { Sealed = values is { Count: > 0 } ? _protector.Protect(JsonSerializer.Serialize(values)) : null, Items = [.. devices.Select((d, i) => new RunItem(d.Id, d.Name, waves[i]))] }),
        };
        db.MikroTikRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return (run, null);
    }

    /// <summary>Anhalten, weitermachen oder beenden. Was an einem Router gerade läuft, läuft zu Ende.</summary>
    public async Task<bool> SwitchAsync(BastionDbContext db, Guid id, string state, CancellationToken ct)
    {
        await _write.WaitAsync(ct);
        try
        {
            if (await db.MikroTikRuns.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } run || run.State is "done" or "stopped") return false;
            run.State = state;
            if (state == "stopped")
            {
                run.EndedUtc = time.GetUtcNow();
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
            // Was beim letzten Beenden lief: Der Router hat den Befehl vielleicht schon, darum nicht noch einmal.
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                foreach (var run in await db.MikroTikRuns.Where(r => r.EndedUtc == null).ToListAsync(stoppingToken))
                    if (RunPlan.Parse(run.PlanJson) is { } plan && plan.Items.Any(i => i.State == "running"))
                        run.PlanJson = JsonSerializer.Serialize(plan with { Items = [.. plan.Items.Select(i => i.State == "running" ? i with { State = "failed", Message = "Bastion wurde währenddessen neu gestartet. Bitte am Router nachsehen." } : i)] });
                await db.SaveChangesAsync(stoppingToken);
            }
            using var timer = new PeriodicTimer(Every, time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await StepAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Aufträge an MikroTik-Router fehlgeschlagen"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    internal async Task StepAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = time.GetUtcNow();
        foreach (var run in await db.MikroTikRuns.Where(r => r.EndedUtc == null && (r.State == "running" || r.State == "waiting" && r.StartUtc <= now)).ToListAsync(ct))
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
                    RunItem Result(RunItem i, (bool Ok, string? Message, string? To, string? Output) r) => i with { State = r.Ok ? "done" : "failed", Message = r.Message, To = r.To, Output = r.Output is { Length: > 4000 } o ? o[..4000] : r.Output, AtUtc = time.GetUtcNow() };
                    (bool Ok, string? Message, string? To, string? Output) result;
                    try { result = run.Kind == Update ? await UpdateAsync(run.Id, item.Id, plan, run.CreatedBy ?? "Bastion", ct) : await ScriptAsync(item.Id, plan, run.Title, run.CreatedBy ?? "Bastion", ct); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Auftrag an MikroTik {Name} fehlgeschlagen", item.Name); result = (false, ex.Message, null, null); }
                    await SaveAsync(run.Id, p => Set(p, item.Id, i => Result(i, result)), CancellationToken.None, !result.Ok && plan.StopOnError ? "paused" : null);
                    _running.TryRemove(item.Id, out _);
                }, CancellationToken.None);
            }
        }
    }

    private static RunPlan Set(RunPlan plan, Guid id, Func<RunItem, RunItem> change) => plan with { Items = [.. plan.Items.Select(i => i.Id == id ? change(i) : i)] };

    /// <summary>Mehrere Router melden ihr Ergebnis gleichzeitig, darum immer am frischen Stand ändern.</summary>
    private async Task SaveAsync(Guid id, Func<RunPlan, RunPlan> change, CancellationToken ct, string? state = null)
    {
        await _write.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (await db.MikroTikRuns.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } run || RunPlan.Parse(run.PlanJson) is not { } plan) return;
            plan = change(plan);
            run.PlanJson = JsonSerializer.Serialize(plan);
            if (state is not null && run.State == "running" && plan.Items.Any(i => i.State == "waiting")) run.State = state;
            await db.SaveChangesAsync(ct);
        }
        finally { _write.Release(); }
    }

    /// <returns>Ein Router aus den Wellen davor, der nicht mehr antwortet.</returns>
    private async Task<Guid?> GoneAsync(BastionDbContext db, List<Guid> ids, CancellationToken ct)
    {
        foreach (var device in await db.NetworkDevices.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct))
            if (device.MonitorId is { } agent && tracker.IsConnected(agent) && (await routers.RunAsync(device, [RosCatalog.Singles["identity"]], ct)).Problem is not null) return device.Id;
        return null;
    }

    private static Task<NetworkDeviceEntity?> FindAsync(BastionDbContext db, Guid id, CancellationToken ct) => db.NetworkDevices.Include(d => d.Customer).Include(d => d.Site).FirstOrDefaultAsync(d => d.Id == id, ct);

    private async Task<(bool, string?, string?, string?)> ScriptAsync(Guid id, RunPlan plan, string title, string user, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await FindAsync(db, id, ct) is not { } device) return (false, "Das Gerät gibt es nicht mehr.", null, null);
        var r = await changes.ScriptAsync(db, device, Fill(plan.Script!, device, await MikroTikState.LoadAsync(db, id, ct), Open(plan.Sealed)), title, plan.Guard, user, ct);
        await scope.ServiceProvider.GetRequiredService<Users.AuditLog>().WriteAsAsync(null, user, "netdevice.mikrotik.script", device, title, ct, r.State == ChangeResult.Done ? null : r.Message);
        return (r.State == ChangeResult.Done, r.Message, null, r.Output);
    }

    private async Task<(bool, string?, string?, string?)> UpdateAsync(Guid run, Guid id, RunPlan plan, string user, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await FindAsync(db, id, ct) is not { } device) return (false, "Das Gerät gibt es nicht mehr.", null, null);
        await routers.DoAsync(device, RosActions.Look, ct, user);
        if (await routers.ReadAsync(device, RosCatalog.Singles["update"], ct) is not [var found, ..]) return (false, "Der Router antwortet nicht.", null, null);
        var (from, latest) = (found.Get("installed-version"), found.Get("latest-version"));
        await SaveAsync(run, p => Set(p, id, i => i with { From = from }), ct);
        if (Ros.Version(latest) is not { } target) return (false, found.Get("status") ?? "Der Router hat keine Version gefunden.", null, null);
        if (Ros.Version(from) is { } now && now >= target) { await ReadAllAsync(scope, device, ct); return (true, "War schon aktuell.", from, null); }
        // Die vollständige Sicherung muss vor dem Update da sein.
        var (_, _, problem) = await backups.TakeAsync(db, device, $"Vor: Update auf {latest}", user, true, ct);
        if (problem is not null) return (false, $"Nicht aktualisiert, denn die Sicherung vorher ging nicht: {problem}", null, null);
        if ((await routers.RunAsync(device, [RosActions.Install], ct, user)).Results.FirstOrDefault()?.Problem is { } refused) return (false, refused, null, null);
        if (await BackAsync(device, v => Ros.Version(v) >= target, ct) is not { } version)
        {
            // Läuft er noch, sagt er meist selbst, woran es lag: kein Platz, keine Verbindung zu MikroTik.
            var why = (await routers.ReadAsync(device, RosCatalog.Singles["update"], ct))?.FirstOrDefault()?.Get("status");
            return (false, why is null ? $"Nach {Restart.TotalMinutes:0} Minuten noch nicht wieder da." : $"Nach {Restart.TotalMinutes:0} Minuten noch die alte Version. Der Router meldet: {why}", null, null);
        }
        if (plan.Firmware)
        {
            await routers.DoAsync(device, RosActions.Firmware, ct, user);
            await BackAsync(device, _ => true, ct);
        }
        await ReadAllAsync(scope, device, ct);
        await scope.ServiceProvider.GetRequiredService<Users.AuditLog>().WriteAsAsync(null, user, "netdevice.mikrotik.action", device, $"RouterOS von {from} auf {version} aktualisiert", ct);
        return (true, null, version, null);
    }

    private static Task<string?> ReadAllAsync(IServiceScope scope, NetworkDeviceEntity device, CancellationToken ct) => scope.ServiceProvider.GetRequiredService<NetworkDeviceMonitor>().RefreshAsync(device, ct);

    /// <summary>Wartet, bis der Router nach dem Neustart wieder antwortet.</summary>
    private async Task<string?> BackAsync(NetworkDeviceEntity device, Func<string?, bool> good, CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(45), time, ct);
        for (var end = time.GetUtcNow() + Restart; time.GetUtcNow() < end; await Task.Delay(TimeSpan.FromSeconds(15), time, ct))
            if ((await routers.ReadAsync(device, RosCatalog.Singles["resource"], ct))?.FirstOrDefault()?.Get("version") is { } version && good(version.Split(' ')[0])) return version.Split(' ')[0];
        return null;
    }
}
