using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Änderung, für die am Router gerade die Frist läuft.</summary>
/// <param name="State">waiting oder undone.</param>
/// <param name="Finish">Was nach der Bestätigung noch zu tun ist. Enthält nur Nummern von Einträgen.</param>
/// <param name="Full">Die Rücknahme lädt die vollständige Sicherung, der Router startet dabei neu.</param>
public sealed record PendingChange(string What, string? By, DateTimeOffset AtUtc, DateTimeOffset UntilUtc, string? Area, string? Finish, bool Full, string State = PendingChange.Waiting)
{
    public const string Waiting = "waiting", Undone = "undone";
    public static PendingChange? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<PendingChange>(json); }
        catch (JsonException) { return null; }
    }
}

/// <param name="State">done, failed oder waiting (der Router ist nach der Änderung nicht mehr erreichbar, die Frist läuft).</param>
/// <param name="What">In Worten für das Protokoll, null = es wurde nichts versucht.</param>
public sealed record ChangeResult(string State, string Message, string? What = null, string? Output = null, string? NewId = null)
{
    public const string Done = "done", Failed = "failed", Waits = "waiting";
    public static ChangeResult No(string message) => new(Failed, message);
    public string? Error => State == Done ? null : Message;
}

/// <summary>
/// Ändert Einstellungen an MikroTik-Routern (ab 0.83.0). Vorher sichert Bastion den Stand und stellt am Router eine Frist: Meldet sich Bastion danach nicht über eine neue
/// Verbindung zurück, nimmt er die Änderung selbst zurück. Damit kostet eine falsche Firewallregel fünf Minuten und keine Anfahrt.
/// </summary>
public sealed class RosChanges(IServiceScopeFactory scopes, RosClient routers, RosBackups backups, AgentConnectionTracker tracker, TimeProvider time, ILogger<RosChanges> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(15), Day = TimeSpan.FromHours(24), Recent = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <summary>Einträge anlegen, ändern, schalten, verschieben oder löschen.</summary>
    public Task<ChangeResult> EditAsync(BastionDbContext db, NetworkDeviceEntity device, RosEdit edit, string user, CancellationToken ct)
    {
        if (RosCatalog.Find(edit.Area) is not { } area) return Task.FromResult(ChangeResult.No("Diesen Bereich kennt Bastion nicht."));
        return RunAsync(db, device, area.Key, user, async () =>
        {
            var read = await routers.RunAsync(device, [area.Query], ct, user);
            if (read.Problem is not null) return (null, read.Problem);
            return read.Results.FirstOrDefault()?.Rows is { } rows ? RosPlans.For(area, edit, rows) : (null, "Diesen Bereich gibt es an diesem Router nicht.");
        }, ct);
    }

    /// <summary>Einstellungen ohne Einträge, etwa DNS.</summary>
    public Task<ChangeResult> FormAsync(BastionDbContext db, NetworkDeviceEntity device, string key, IReadOnlyDictionary<string, string> values, string user, CancellationToken ct)
    {
        if (RosCatalog.Forms.FirstOrDefault(f => f.Key == key) is not { } form) return Task.FromResult(ChangeResult.No("Diesen Bereich kennt Bastion nicht."));
        return RunAsync(db, device, form.Key, user, async () =>
        {
            var read = await routers.RunAsync(device, [RosCatalog.Singles[form.Key]], ct, user);
            if (read.Problem is not null) return (null, read.Problem);
            return read.Results.FirstOrDefault()?.Rows is [var row, ..] ? RosPlans.For(form, values, row) : (null, "Diesen Bereich gibt es an diesem Router nicht.");
        }, ct);
    }

    /// <summary>Eigene Befehle, von Hand oder aus einer Vorlage.</summary>
    /// <param name="guard">Mit Frist. Zurück bringt den Router dann die vollständige Sicherung.</param>
    public Task<ChangeResult> ScriptAsync(BastionDbContext db, NetworkDeviceEntity device, string script, string what, bool guard, string user, CancellationToken ct, int seconds = 50)
        => RunAsync(db, device, null, user, () => Task.FromResult<(RosPlan?, string?)>((new(what, RosPlans.Script(script), Safe: !guard, Seconds: seconds, Lines: true), null)), ct, force: true);

    /// <summary>Etwas auslösen, ohne Einstellungen zu ändern.</summary>
    /// <param name="entry">Nummer des Eintrags, zu dem es gehört.</param>
    public async Task<ChangeResult> ActAsync(BastionDbContext db, NetworkDeviceEntity device, RosAction action, string? entry, IReadOnlyDictionary<string, string> values, string user, CancellationToken ct)
    {
        if (await MikroTikState.LoadAsync(db, device.Id, ct) is not { } state) return ChangeResult.No("Bastion hat diesen Router noch nicht gelesen.");
        IReadOnlyDictionary<string, string>? row = action.Area is null ? new Dictionary<string, string>() : state.Many(action.Area).FirstOrDefault(r => RosPlans.Same(r.Get(".id"), entry));
        if (row is null) return ChangeResult.No("Den Eintrag gibt es am Router nicht mehr. Bitte neu laden.");
        if (action.For?.Invoke(row) == false || action.Command(new(row, values, state.Major)) is not { } command) return ChangeResult.No("Die Angaben sind unvollständig.");
        var what = action.What + (action.Area is null ? "" : $": „{RosPlans.Name(RosCatalog.Find(action.Area)!, row)}“") + string.Concat((action.Fields ?? []).Select(f => values.GetValueOrDefault(f.Key)).Where(v => v is { Length: > 0 }).Select(v => ", " + v));
        var run = await routers.RunAsync(device, [command], CancellationToken.None, user);
        var output = run.Results.FirstOrDefault()?.Output;
        if ((command.MayDrop && run.Problem is null ? run.Results.FirstOrDefault()?.Problem : run.FirstProblem) is { } problem) return new(ChangeResult.Failed, problem, what, output);
        if (action.After is not null) await RereadAsync(db, device, action.After, CancellationToken.None);
        return new(ChangeResult.Done, "Erledigt.", what, action.Shows ? Clean(output) : null);
    }

    /// <param name="Time">Dauer wie in RouterOS, leer = unbegrenzt.</param>
    public sealed record VoucherInput(int Count, string? Time, string? Profile, string? Server, string? Note);
    // Ohne Zeichen, die man verwechselt.
    private const string Letters = "abcdefghjkmnpqrstuvwxyz23456789";

    /// <summary>Gutscheine für das Gäste-Portal. Name und Kennwort sind derselbe Code.</summary>
    public async Task<ChangeResult> VouchersAsync(BastionDbContext db, NetworkDeviceEntity device, VoucherInput input, string user, CancellationToken ct)
    {
        if (input.Count is < 1 or > 100 || (input.Time ?? "").Any(c => !char.IsAsciiLetterOrDigit(c)) || new[] { input.Profile, input.Server, input.Note }.Any(t => t is not null && (t.Length > 100 || t.Any(char.IsControl)))) return ChangeResult.No("Die Angaben sind unvollständig.");
        var codes = Enumerable.Range(0, input.Count).Select(_ => System.Security.Cryptography.RandomNumberGenerator.GetString(Letters, 8)).Distinct().ToList();
        string Line(string code) => RosCommand.Line("ip hotspot user", "add", new[] { ("name", code), ("password", code), ("profile", input.Profile), ("server", input.Server), ("limit-uptime", input.Time), ("comment", "Bastion" + (input.Note is { Length: > 0 } n ? ": " + n : "")) }.Where(v => v.Item2 is { Length: > 0 }).Select(v => KeyValuePair.Create(v.Item1, v.Item2!)));
        var what = $"{codes.Count} Gutscheine erzeugt";
        var error = await routers.DoAsync(device, new(string.Join("; ", codes.Select(Line)), 50), CancellationToken.None, user);
        await RereadAsync(db, device, "hotspot-users", CancellationToken.None);
        return error is null ? new(ChangeResult.Done, $"{codes.Count} Gutscheine erzeugt.", what, string.Join('\n', codes)) : new(ChangeResult.Failed, error, what);
    }

    private async Task<ChangeResult> RunAsync(BastionDbContext db, NetworkDeviceEntity device, string? area, string user, Func<Task<(RosPlan?, string?)>> make, CancellationToken ct, bool force = false)
    {
        var gate = _gates.GetOrAdd(device.Id, _ => new(1, 1));
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(20), ct)) return ChangeResult.No("Gerade läuft eine andere Änderung an diesem Router.");
        try
        {
            if (await db.MikroTiks.FirstOrDefaultAsync(m => m.DeviceId == device.Id, ct) is not { } row) return ChangeResult.No("Bastion hat diesen Router noch nicht gelesen.");
            if (PendingChange.Parse(row.PendingJson) is { State: PendingChange.Waiting } open && open.UntilUtc > time.GetUtcNow()) return ChangeResult.No("Für die letzte Änderung läuft am Router noch die Frist. Warte bitte, bis sie bestätigt oder zurückgenommen ist.");
            var (plan, error) = await make();
            if (plan is null) return ChangeResult.No(error ?? "Das geht an diesem Router nicht.");
            if (!plan.Safe || force || row.BackupCheckedUtc is not { } at || time.GetUtcNow() - at > Recent)
            {
                var (_, _, problem) = await backups.TakeAsync(db, device, "Vor: " + plan.What, user, false, ct);
                if (problem is not null && !plan.Safe) return ChangeResult.No($"Nichts geändert, denn die Sicherung vorher ging nicht: {problem}");
            }
            // Ab hier läuft es zu Ende, auch wenn der Tab zugeht. Sonst bliebe die Frist ohne Bestätigung.
            var run = await routers.RunAsync(device, [RosPlans.Apply(plan)], CancellationToken.None, user);
            var output = run.Results.FirstOrDefault()?.Output;
            var now = time.GetUtcNow();
            if (run.Problem is not null && plan.Safe) return new(ChangeResult.Failed, run.Problem, plan.What, output);
            if (run.Problem is null && run.Results.FirstOrDefault()?.Problem is { } bad)
            {
                if (!plan.Safe) await routers.RunAsync(device, [RosPlans.Cancel(plan)], CancellationToken.None, user);
                await RereadAsync(db, device, area, CancellationToken.None);
                return new(ChangeResult.Failed, plan.Undo is null && !plan.Safe ? $"{bad.TrimEnd('.')}. Die Zeilen davor sind schon ausgeführt. Mit der Sicherung von eben kommst du zurück." : bad, plan.What, Clean(output));
            }
            var id = output?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("id=*", StringComparison.Ordinal))?[3..];
            if (!plan.Safe)
            {
                var pending = new PendingChange(plan.What, user, now, now.AddMinutes(RosPlans.Minutes).AddSeconds(30), area, plan.Finish, plan.Undo is null);
                row.PendingJson = JsonSerializer.Serialize(pending);
                await db.SaveChangesAsync(CancellationToken.None);
                var kept = await ConfirmAsync(device, pending) ?? await AgainAsync(device, pending);
                if (kept is null) return new(ChangeResult.Waits, $"Der Router ist nach der Änderung nicht mehr erreichbar. Meldet er sich bis {pending.UntilUtc.ToLocalTime():HH:mm} Uhr nicht, nimmt er sie selbst zurück.", plan.What, Clean(output), id);
                row.PendingJson = null;
                await db.SaveChangesAsync(CancellationToken.None);
                if (kept == false) return new(ChangeResult.Failed, run.Problem ?? "Der Router hat die Änderung nicht übernommen.", plan.What, output);
            }
            else if (row.PendingJson is not null) { row.PendingJson = null; await db.SaveChangesAsync(CancellationToken.None); }
            // Was eigene Befehle geändert haben, weiß Bastion nicht.
            if (area is null) await RereadAllAsync(db, device, CancellationToken.None); else await RereadAsync(db, device, area, CancellationToken.None);
            return new(ChangeResult.Done, "Übernommen.", plan.What, Clean(output), id);
        }
        finally { gate.Release(); }
    }

    private static string? Clean(string? output) => output is null ? null : string.Join('\n', output.Replace("\r", "").Split('\n').Where(l => !l.StartsWith("id=*", StringComparison.Ordinal) && l.Trim() != "Configuration backup saved")).Trim();

    private async Task<bool?> AgainAsync(NetworkDeviceEntity device, PendingChange pending)
    {
        await Task.Delay(TimeSpan.FromSeconds(4), time);
        return await ConfirmAsync(device, pending);
    }

    /// <returns>true = bestätigt, false = schon zurückgenommen, null = nicht erreichbar.</returns>
    private async Task<bool?> ConfirmAsync(NetworkDeviceEntity device, PendingChange pending)
    {
        var answer = await routers.RunAsync(device, [RosPlans.Confirm(pending.Finish)], CancellationToken.None);
        return answer.Results.FirstOrDefault() is not { Output: { } output } || answer.Problem is not null ? null : output.Contains("gone", StringComparison.Ordinal) ? false : output.Contains("kept", StringComparison.Ordinal) ? true : null;
    }

    /// <summary>Liest einen Bereich neu und merkt ihn sich.</summary>
    public async Task<string?> RereadAsync(BastionDbContext db, NetworkDeviceEntity device, string? area, CancellationToken ct)
    {
        if (area is null) return null;
        var query = RosCatalog.Find(area)?.Query ?? RosCatalog.Singles.GetValueOrDefault(area);
        if (query is null) return null;
        var read = await routers.RunAsync(device, [query], ct);
        if (read.Results.FirstOrDefault()?.Rows is not { } rows) return read.Problem ?? "Diesen Bereich gibt es an diesem Router nicht.";
        await MikroTikState.StoreAsync(db, device.Id, new Dictionary<string, List<Dictionary<string, string>>> { [area] = rows }, read.Via ?? RosClient.SshVia, time.GetUtcNow(), true, ct);
        await db.SaveChangesAsync(ct);
        return null;
    }

    private async Task RereadAllAsync(BastionDbContext db, NetworkDeviceEntity device, CancellationToken ct)
    {
        var read = await routers.RunAsync(device, [.. RosCatalog.Regular.Select(q => q.Query)], ct);
        var areas = RosCatalog.Regular.Zip(read.Results).Where(r => r.Second.Rows is not null).ToDictionary(r => r.First.Key, r => r.Second.Rows!);
        if (areas.Count == 0) return;
        await MikroTikState.StoreAsync(db, device.Id, areas, read.Via ?? RosClient.SshVia, time.GetUtcNow(), true, ct);
        await db.SaveChangesAsync(ct);
    }

    // ---- Im Hintergrund ----
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await PendingAsync(stoppingToken); await DailyAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Prüfung der MikroTik-Router fehlgeschlagen"); }
        }
    }

    /// <summary>Fristen, die noch laufen: weiter versuchen, sich zu melden.</summary>
    internal async Task PendingAsync(CancellationToken ct)
    {
        List<Guid> open;
        await using (var scope = scopes.CreateAsyncScope()) open = await scope.ServiceProvider.GetRequiredService<BastionDbContext>().MikroTiks.Where(m => m.PendingJson != null).Select(m => m.DeviceId).ToListAsync(ct);
        await Parallel.ForEachAsync(open, ct, async (id, token) =>
        {
            var gate = _gates.GetOrAdd(id, _ => new(1, 1));
            if (!await gate.WaitAsync(0, token)) return;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var row = await db.MikroTiks.Include(m => m.Device).FirstOrDefaultAsync(m => m.DeviceId == id, token);
                if (row?.Device is not { } device || PendingChange.Parse(row.PendingJson) is not { State: PendingChange.Waiting } pending) return;
                var kept = await ConfirmAsync(device, pending);
                // Nach dem Laden der Sicherung startet der Router neu, das dauert.
                if (kept is null && time.GetUtcNow() < pending.UntilUtc.AddDays(7)) return;
                row.PendingJson = kept == true ? null : JsonSerializer.Serialize(pending with { State = PendingChange.Undone });
                await db.SaveChangesAsync(token);
                await RereadAsync(db, device, pending.Area, token);
                await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "netdevice.mikrotik.guard", device, pending.What, token, kept == true ? null : "Der Router war danach nicht mehr erreichbar und hat die Änderung selbst zurückgenommen.");
                logger.LogInformation("Änderung an MikroTik {Name} {Result}", device.Name, kept == true ? "bestätigt" : "zurückgenommen");
            }
            finally { gate.Release(); }
        });
    }

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _daily = new();

    /// <summary>Einmal am Tag sichern und nach neuen Versionen sehen.</summary>
    internal async Task DailyAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<(Guid Id, Guid Monitor)> due;
        await using (var scope = scopes.CreateAsyncScope())
            due = [.. (await scope.ServiceProvider.GetRequiredService<BastionDbContext>().MikroTiks.AsNoTracking().Where(m => m.Device!.MonitorId != null && (m.Device.Ssh || m.Device.Rest) && m.AtUtc != null && (m.BackupCheckedUtc == null || m.BackupCheckedUtc < now - Day))
                .Select(m => new { m.DeviceId, m.Device!.MonitorId }).ToListAsync(ct)).Select(m => (m.DeviceId, m.MonitorId!.Value))];
        // Scheitert es, dann nicht alle 15 Sekunden wieder.
        due = [.. due.Where(d => tracker.IsConnected(d.Monitor) && (!_daily.TryGetValue(d.Id, out var last) || now - last > TimeSpan.FromHours(1))).Take(20)];
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (item, token) =>
        {
            _daily[item.Id] = now;
            var gate = _gates.GetOrAdd(item.Id, _ => new(1, 1));
            if (!await gate.WaitAsync(0, token)) return;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var row = await db.MikroTiks.Include(m => m.Device).FirstOrDefaultAsync(m => m.DeviceId == item.Id, token);
                if (row?.Device is not { } device) return;
                await routers.RunAsync(device, [new RosCommand("/system package update check-for-updates once", 30)], token);
                await RereadAsync(db, device, "update", token);
                if (row.BackupOff) { row.BackupCheckedUtc = now; await db.SaveChangesAsync(token); return; }
                var (_, added, error) = await backups.TakeAsync(db, device, "Täglich", null, false, token);
                if (error is not null) logger.LogWarning("MikroTik {Name} nicht gesichert: {Reason}", device.Name, error);
                else if (added) logger.LogInformation("MikroTik {Name} gesichert", device.Name);
            }
            finally { gate.Release(); }
        });
    }
}
