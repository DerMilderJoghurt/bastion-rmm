using Bastion.Server.Agents;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Aufträge an mehrere Router (ab 0.83.0): Befehle aus einer Vorlage oder Updates von RouterOS, in Wellen nacheinander.</summary>
public sealed class RosRuns(IServiceScopeFactory scopeFactory, RosClient routers, RosChanges changes, RosBackups backups, AgentConnectionTracker tracker, IDataProtectionProvider protection, TimeProvider clock, ILogger<RosRuns> logger)
    : WaveRuns<MikroTikRunEntity>(scopeFactory, protection.CreateProtector("Bastion.MikroTik.Run.v1"), clock, logger)
{
    public const string Update = "update", Script = "script";
    private static readonly TimeSpan Restart = TimeSpan.FromMinutes(12);

    public async Task<(MikroTikRunEntity? Run, string? Problem)> CreateAsync(BastionDbContext db, string kind, string title, IReadOnlyList<NetworkDeviceEntity> devices, RunPlan options, IReadOnlyDictionary<string, string>? values, int first, DateTimeOffset? start, string user, CancellationToken ct)
    {
        if (devices.Count == 0) return (null, "Bitte mindestens einen Router wählen.");
        if (devices.Count > Most) return (null, $"Höchstens {Most} Router auf einmal.");
        if (kind == Script && string.IsNullOrWhiteSpace(options.Script)) return (null, "Die Vorlage enthält keine Befehle.");
        if (kind == Script && Placeholders.Missing(options.Script!, Known.Keys, values) is { } missing) return (null, $"Für „{missing}“ fehlt der Wert.");
        return (await AddAsync(db, kind, title, [.. devices.Select(d => (d.Id, d.Name))], options, values, first, start, user, ct), null);
    }

    protected override Task<(bool Ok, string? Message, string? To, string? Output)> DoAsync(MikroTikRunEntity run, RunItem item, RunPlan plan, CancellationToken ct)
        => run.Kind == Update ? UpdateAsync(run.Id, item.Id, plan, run.CreatedBy ?? "Bastion", ct) : ScriptAsync(item.Id, plan, run.Title, run.CreatedBy ?? "Bastion", ct);

    private static readonly Dictionary<string, Func<NetworkDeviceEntity, MikroTikState?, string>> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = (d, _) => d.Name, ["adresse"] = (d, _) => d.Host, ["kunde"] = (d, _) => d.Customer?.Name ?? "", ["standort"] = (d, _) => d.Site?.Name ?? "",
        ["modell"] = (_, s) => s?.Board ?? "", ["version"] = (_, s) => s?.Version ?? "", ["seriennummer"] = (_, s) => s?.One("routerboard").Get("serial-number") ?? "",
    };
    public static IReadOnlyCollection<string> KnownHolders => Known.Keys;
    public static IReadOnlyList<string> Asked(string script) => Placeholders.Asked(script, Known.Keys);

    /// <summary>Setzt die Werte ein. Sie werden so maskiert, dass sie in Anführungszeichen nichts anrichten.</summary>
    public static string Fill(string script, NetworkDeviceEntity device, MikroTikState? state, IReadOnlyDictionary<string, string>? values)
        => Placeholders.Fill(script, n => Ros.Quote(Known.TryGetValue(n, out var own) ? own(device, state) : Placeholders.Get(values, n) ?? "")[1..^1]);

    /// <returns>Ein Router aus den Wellen davor, der nicht mehr antwortet.</returns>
    protected override async Task<Guid?> GoneAsync(BastionDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        foreach (var device in await db.NetworkDevices.AsNoTracking().Where(d => ids.Contains(d.Id)).ToListAsync(ct))
            if (device.MonitorId is { } agent && tracker.IsConnected(agent) && (await routers.RunAsync(device, [RosCatalog.Singles["identity"]], ct)).Problem is not null) return device.Id;
        return null;
    }

    private static Task<NetworkDeviceEntity?> FindAsync(BastionDbContext db, Guid id, CancellationToken ct) => db.NetworkDevices.Include(d => d.Customer).Include(d => d.Site).FirstOrDefaultAsync(d => d.Id == id, ct);

    private async Task<(bool, string?, string?, string?)> ScriptAsync(Guid id, RunPlan plan, string title, string user, CancellationToken ct)
    {
        await using var scope = Scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await FindAsync(db, id, ct) is not { } device) return (false, "Das Gerät gibt es nicht mehr.", null, null);
        var r = await changes.ScriptAsync(db, device, Fill(plan.Script!, device, await MikroTikState.LoadAsync(db, id, ct), Open(plan.Sealed)), title, plan.Guard, user, ct);
        await scope.ServiceProvider.GetRequiredService<Users.AuditLog>().WriteAsAsync(null, user, "netdevice.mikrotik.script", device, title, ct, r.State == ChangeResult.Done ? null : r.Message);
        return (r.State == ChangeResult.Done, r.Message, null, r.Output);
    }

    private async Task<(bool, string?, string?, string?)> UpdateAsync(Guid run, Guid id, RunPlan plan, string user, CancellationToken ct)
    {
        await using var scope = Scopes.CreateAsyncScope();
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
        await Task.Delay(TimeSpan.FromSeconds(45), Time, ct);
        for (var end = Time.GetUtcNow() + Restart; Time.GetUtcNow() < end; await Task.Delay(TimeSpan.FromSeconds(15), Time, ct))
            if ((await routers.ReadAsync(device, RosCatalog.Singles["resource"], ct))?.FirstOrDefault()?.Get("version") is { } version && good(version.Split(' ')[0])) return version.Split(' ')[0];
        return null;
    }
}
