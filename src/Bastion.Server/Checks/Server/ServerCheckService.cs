using System.Collections.Concurrent;
using System.Diagnostics;
using Bastion.Sensors;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks.Server;

/// <summary>Führt die Checks aus, die Bastion selbst auswertet (ab 0.83.0). Danach geht jedes Ergebnis denselben Weg wie das eines Geräts, mit Verlauf, Alarm und Wartung.</summary>
public sealed class ServerCheckService(IServiceScopeFactory scopes, CheckService checks, IEnumerable<IServerSensor> sensors, Sensors.ServerSensors packages, Snmp.SnmpTraps traps, Library.ScriptChecks scripts, NetworkDevices.AgentPortMonitor ports, ScheduleZones zones, TimeProvider time, ILogger<ServerCheckService> logger) : BackgroundService
{
    private const int Parallel = 4;
    private readonly IReadOnlyDictionary<string, IServerSensor> _sensors = sensors.ToDictionary(s => s.Id);
    private readonly ConcurrentDictionary<string, IServerSensor> _packages = new();
    /// <summary>Gibt es den Sensor als Paket, gilt das (ab 0.110.0), sonst der eigene Code.</summary>
    private IServerSensor Of(string id) => packages.Has(id) ? _packages.GetOrAdd(id, x => new PackageSensor(x, packages, logger)) : _sensors[id];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunDueAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Checks am Server nicht ausgeführt"); }
        }
    }

    public bool Has(string? sensor) => sensor is not null && (_sensors.ContainsKey(sensor) || packages.Has(sensor));

    internal async Task RunDueAsync(CancellationToken ct)
    {
        List<(Guid Device, bool Network, List<CheckEntity> Checks)> due = [];
        var now = time.GetUtcNow();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var mine = _sensors.Keys.Union(packages.Ids).ToList();
            // Meistens gibt es gar keine, dann ist hier schon Schluss.
            if (!await db.Checks.AnyAsync(c => mine.Contains(c.Sensor), ct)) { ports.Wanted = new HashSet<Guid>(); return; }
            var states = (await db.CheckStates.AsNoTracking().Where(s => db.Checks.Any(c => c.Id == s.CheckId && mine.Contains(c.Sensor))).Select(s => new { s.CheckId, s.DeviceId, s.AtUtc }).ToListAsync(ct)).ToDictionary(s => (s.CheckId, s.DeviceId), s => s.AtUtc);
            void Add(Guid device, bool network, IEnumerable<DeviceCheck> list)
            {
                List<CheckEntity> ready = [.. list.Where(c => c.Runs && Has(c.Check.Sensor) && (traps.Waits(c.Check.Id, device) || scripts.Wants(c.Check.Id, device) || IsDue(c.Check, states.TryGetValue((c.Check.Id, device), out var at) ? at : null, now, zones.Of(device)))).Select(c => c.Check)];
                if (ready.Count > 0) due.Add((device, network, ready));
            }
            var agents = await checks.ForAsync(db, db.Agents, ct);
            ports.Wanted = agents.Where(a => a.Value.Any(c => (c.Runs || c.Waits) && Has(c.Check.Sensor))).Select(a => a.Key).ToHashSet();
            foreach (var (id, list) in agents) Add(id, false, list);
            foreach (var n in (await checks.ForNetworkAsync(db, db.NetworkDevices, ct)).Values) Add(n.Device, true, n.Checks);
            foreach (var (id, list) in await checks.ForTenantsAsync(db, db.M365Tenants, ct)) Add(id, false, list);
        }
        await System.Threading.Tasks.Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (d, token) =>
        {
            try { await RunAsync(d.Device, d.Network, d.Checks, false, token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Checks am Server für {Device} nicht ausgeführt", d.Device); }
        });
    }

    /// <summary>Im Live-Betrieb jede Minute, öfter gibt es nichts Neues.</summary>
    internal static bool IsDue(CheckEntity c, DateTimeOffset? last, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (last is not { } at) return true;
        if (c.DailyAt is { Length: > 0 } daily) return at < DailyClock.Last(now.UtcDateTime, daily, DailyClock.Offsets(zone, now));
        // Der Zeitgeber läuft jede Minute, deshalb die halbe Minute Luft.
        return now - at >= TimeSpan.FromSeconds(c.Live ? 60 : c.IntervalSeconds) - TimeSpan.FromSeconds(30);
    }

    /// <summary>Misst und speichert.</summary>
    public async Task<List<CheckResultDto>> RunAsync(Guid device, bool network, IReadOnlyList<CheckEntity> list, bool manual, CancellationToken ct)
    {
        List<CheckResultDto> results = [], stored = [];
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var target = new ServerTarget(db, scope.ServiceProvider, device, network);
            var ids = list.Select(c => c.Id).ToList();
            var memories = await db.CheckMemories.Where(m => m.DeviceId == device && ids.Contains(m.CheckId)).ToDictionaryAsync(m => m.CheckId, ct);
            var last = await db.CheckStates.AsNoTracking().Where(s => s.DeviceId == device && ids.Contains(s.CheckId)).ToDictionaryAsync(s => s.CheckId, s => s.AtUtc, ct);
            foreach (var check in list)
            {
                var row = memories.GetValueOrDefault(check.Id);
                var measure = new ServerMeasure(new(checks.Describe(check).Settings), time.GetUtcNow(), manual, last.TryGetValue(check.Id, out var at) ? at : null, row?.Json, checks.Sensors.Find(check.Sensor), check.Limits, zones.Of(device), check.Id) { Urgent = traps.Waits(check.Id, device) };
                if (await MeasureAsync(target, check, measure, ct) is not { } result) { if (measure.Stored is { } known) stored.Add(known); continue; }
                results.Add(result);
                if (measure.Memory is null || measure.Memory == row?.Json) continue;
                if (row is null) db.CheckMemories.Add(row = new() { CheckId = check.Id, DeviceId = device });
                row.Json = CleanText.Of(measure.Memory) ?? "{}";
            }
            await db.SaveChangesAsync(ct);
        }
        if (results.Count > 0) await checks.StoreAsync(device, results, ct, server: true);
        return [.. results, .. stored];
    }

    /// <summary>„Jetzt testen“ im Dialog, ohne etwas zu speichern.</summary>
    public async Task<CheckResultDto> TestAsync(Guid device, bool network, CheckEntity check, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var target = new ServerTarget(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), scope.ServiceProvider, device, network);
        return await MeasureAsync(target, check, new(new(checks.Describe(check).Settings), time.GetUtcNow(), true, null, null, checks.Sensors.Find(check.Sensor), check.Limits, zones.Of(device), check.Id) { Test = true }, ct) ?? new(check.Id, time.GetUtcNow(), (int)SensorStatus.Unknown, "Dazu liegt noch nichts vor.", new Dictionary<string, double>(), 0, true);
    }

    private async Task<CheckResultDto?> MeasureAsync(ServerTarget target, CheckEntity check, ServerMeasure measure, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        SensorReading? reading;
        try
        {
            await target.LoadAsync(ct);
            reading = await Of(check.Sensor).MeasureAsync(target, measure, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Sensor {Sensor} für {Device}", check.Sensor, target.Id);
            reading = Readings.Unclear("Die gespeicherten Werte ließen sich nicht auswerten.");
        }
        if (reading is null) return null;
        var status = checks.Sensors.Find(check.Sensor) is { } sensor ? SensorRules.Rate(sensor, check.Limits, reading) : reading.Status;
        return new(check.Id, measure.Now, (int)status, reading.Message, reading.Values, (int)clock.ElapsedMilliseconds, measure.Manual, CheckDto.CutDetail(reading.Detail));
    }
}
