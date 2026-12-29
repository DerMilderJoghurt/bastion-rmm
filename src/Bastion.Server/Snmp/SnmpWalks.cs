using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Snmp;

/// <summary>
/// „Alle SNMP-Werte lesen“ (ab 0.70.4): startet den Lauf am überwachenden Gerät, sammelt die Teile und speichert das Ergebnis. Seit 0.76.1 auch von selbst, nach dem
/// Anlegen und dann im Abstand von „Automatisch aktualisieren“.
/// </summary>
public sealed partial class SnmpWalks(IServiceScopeFactory scopes, AgentActionService actions, NetworkDeviceSecrets secrets, TimeProvider time)
{
    /// <summary>Kommt so lange nichts, ist das überwachende Gerät weg.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(90);

    [GeneratedRegex(@"^\d+(\.\d+)+$")] internal static partial Regex OidPattern();

    private sealed class Run
    {
        public required Guid Id, Agent;
        public required int Max;
        public required bool Vendor;
        public AuditTarget? Target;
        /// <summary>Wartet jemand auf die Werte selbst, landen sie nur dort (ab 0.109.0).</summary>
        public TaskCompletionSource<(IReadOnlyList<SnmpValueDto> Values, string? Error)>? Waiting;
        public required Guid? UserId;
        public required string User, Ip;
        public required DateTimeOffset Started;
        public DateTimeOffset Last;
        public bool Stopped;
        /// <summary>Von selbst gestartet. Steht nicht im Activity Feed, sonst wäre der voll davon.</summary>
        public bool Automatic;
        public List<SnmpValueDto> Values { get; } = [];
    }

    private readonly ConcurrentDictionary<Guid, Run> _runs = new();
    /// <summary>Wie der letzte Lauf je Gerät ausging, für die Seite, die gerade zusieht.</summary>
    private readonly ConcurrentDictionary<Guid, (Guid Id, bool Ok, string Message)> _done = new();

    private (Guid Device, DateTimeOffset At, MibIndex Index, SnmpReading Reading)? _last;

    /// <summary>Die gespeicherten Werte mit den Namen von jetzt. Wer im Baum blättert, liest dasselbe Gerät mehrmals, deshalb bleibt das letzte liegen.</summary>
    public async Task<SnmpReading?> ReadingAsync(BastionDbContext db, Guid device, MibIndex index, CancellationToken ct)
    {
        if (await db.SnmpWalks.Where(w => w.DeviceId == device).Select(w => (DateTimeOffset?)w.AtUtc).FirstOrDefaultAsync(ct) is not { } at) return null;
        lock (_done) if (_last is { } last && last.Device == device && last.At == at && ReferenceEquals(last.Index, index)) return last.Reading;
        var data = await db.SnmpWalks.Where(w => w.DeviceId == device).Select(w => w.Data).FirstOrDefaultAsync(ct);
        var reading = new SnmpReading(SnmpReading.Unpack(data ?? []), index);
        lock (_done) _last = (device, at, index, reading);
        return reading;
    }

    /// <param name="Count">Bisher gelesene Werte.</param>
    public sealed record State(bool Running, int Count, int Max, int Seconds, string? Message, bool Ok);

    public State For(Guid device)
    {
        if (_runs.TryGetValue(device, out var run))
        {
            if (time.GetUtcNow() - run.Last <= Silence) return new(true, run.Values.Count, run.Max, (int)(time.GetUtcNow() - run.Started).TotalSeconds, null, true);
            if (_runs.TryRemove(new(device, run))) _done[device] = (run.Id, false, "Das überwachende Gerät hat sich nicht mehr gemeldet.");
        }
        return _done.TryGetValue(device, out var done) ? new(false, 0, 0, 0, done.Message, done.Ok) : new(false, 0, 0, 0, null, true);
    }

    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> StartAsync(NetworkDeviceEntity device, int max, bool vendor, Guid? userId, string user, string ip, CancellationToken ct, bool automatic = false)
    {
        if (!device.Snmp) return "SNMP ist bei diesem Gerät ausgeschaltet.";
        if (max is < SnmpTypes.MinCount or > SnmpTypes.MaxCount) return $"Möglich sind {Numbers.De(SnmpTypes.MinCount)} bis {Numbers.De(SnmpTypes.MaxCount)} Werte.";
        if (device.Monitor is not { } monitor || monitor.Site?.CustomerId != device.CustomerId) return "Es ist kein Gerät dieses Kunden ausgewählt, das dieses hier überwacht.";
        if (!AgentFeatures.Supports(monitor.AgentVersion, AgentFeatures.SnmpWalkMinVersion)) return $"Das überwachende Gerät braucht mindestens Agent {AgentFeatures.SnmpWalkMinVersion}, installiert ist {monitor.AgentVersion}.";
        // Ein älterer Agent hört früher auf, dann soll das auch so dastehen.
        if (!AgentFeatures.Supports(monitor.AgentVersion, AgentFeatures.SnmpWalkMoreMinVersion)) max = Math.Min(max, SnmpTypes.FormerMaxCount);
        For(device.Id);
        var now = time.GetUtcNow();
        var run = new Run { Id = Guid.NewGuid(), Agent = monitor.Id, Max = max, Vendor = vendor, Target = device, UserId = userId, User = user, Ip = ip, Started = now, Last = now, Automatic = automatic };
        if (!_runs.TryAdd(device.Id, run)) return "Die Werte werden gerade schon gelesen.";
        _done.TryRemove(device.Id, out _);
        _started[device.Id] = now;
        var order = new SnmpWalkOrder(run.Id, device.Id, device.Host, secrets.Target(device, true).Snmp!, max, vendor);
        var answer = await actions.RunAsync(monitor.Id, AgentActions.SnmpWalk, new Dictionary<string, string> { ["op"] = "start", ["order"] = JsonSerializer.Serialize(order) }, user, ct);
        if (answer.Ok) return null;
        _runs.TryRemove(new(device.Id, run));
        return answer.Message;
    }

    /// <summary>Liest ein Gerät, das nicht als Netzwerkgerät angelegt ist, für einen Check (ab 0.109.0). Gespeichert wird davon hier nichts.</summary>
    /// <returns>null = der Agent liest gerade schon zu viel, dann später noch einmal. Mit Fehler sind die Werte unvollständig oder leer.</returns>
    public async Task<(IReadOnlyList<SnmpValueDto> Values, string? Error)?> ReadAsync(AgentEntity agent, string host, SnmpAccess access, CancellationToken ct, SnmpWish? wish = null)
    {
        if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.SnmpWalkMinVersion)) return ([], $"Das Gerät, das misst, braucht mindestens Agent {AgentFeatures.SnmpWalkMinVersion}, installiert ist {agent.AgentVersion}.");
        if (_runs.Values.Count(r => r.Agent == agent.Id) >= PerAgent || _runs.Count >= Together) return null;
        var (id, now) = (Guid.NewGuid(), time.GetUtcNow());
        var waiting = new TaskCompletionSource<(IReadOnlyList<SnmpValueDto>, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var max = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.SnmpWalkMoreMinVersion) ? SnmpTypes.MaxCount : SnmpTypes.FormerMaxCount;
        var run = new Run { Id = id, Agent = agent.Id, Max = max, Vendor = true, UserId = null, User = "Bastion", Ip = "", Started = now, Last = now, Automatic = true, Waiting = waiting };
        _runs[id] = run;
        try
        {
            var order = new SnmpWalkOrder(id, id, host, access, max, true, wish?.Roots, wish?.TimeoutMs ?? 0, wish?.Retries ?? 1);
            var answer = await actions.RunAsync(agent.Id, AgentActions.SnmpWalk, new Dictionary<string, string> { ["op"] = "start", ["order"] = JsonSerializer.Serialize(order) }, "Bastion", ct);
            if (!answer.Ok) return ([], answer.Message);
            while (await Task.WhenAny(waiting.Task, Task.Delay(TimeSpan.FromSeconds(5), time, ct)) != waiting.Task)
            {
                ct.ThrowIfCancellationRequested();
                if (time.GetUtcNow() - run.Last > Silence) return ([], "Das Gerät, das misst, hat sich nicht mehr gemeldet.");
            }
            return await waiting.Task;
        }
        // Kennt der Server den Lauf nicht mehr, hört der Agent beim nächsten Teil auf.
        finally { run.Stopped = true; _runs.TryRemove(id, out _); }
    }

    // ---- Von selbst (ab 0.76.1) ----
    /// <summary>So viele Läufe startet Bastion von selbst höchstens zugleich, je überwachendem Gerät und zusammen.</summary>
    private const int PerAgent = 2, Together = 8;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _started = new();
    /// <summary>Gerade angelegt oder SNMP eingeschaltet: einmal lesen, auch ohne „Automatisch aktualisieren“.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _wanted = new();

    public void Want(Guid device) => _wanted[device] = 0;

    /// <param name="read">Wann zuletzt Werte gespeichert wurden.</param>
    internal static bool IsDue(NetworkDeviceEntity d, bool wanted, DateTimeOffset? started, DateTimeOffset? read, DateTimeOffset now)
    {
        if (!d.Snmp || d.Online == false) return false;
        if (wanted) return true;
        // Gezählt wird ab dem Beginn. Der steht nur im Speicher, nach einem Neustart zählt das letzte Ergebnis. Der Zeitgeber läuft jede Minute, daher die halbe Minute Abzug.
        return d.AutoRefresh && (started is null || read > started ? read ?? started : started) is var last && (last is null || now - last >= TimeSpan.FromMinutes(d.RefreshMinutes - 0.5));
    }

    /// <summary>Startet, was fällig ist. Was nicht mehr dazu passt, kommt eine Minute später dran.</summary>
    /// <param name="devices">Mit verbundenem Überwachungsgerät.</param>
    public async Task RunDueAsync(IReadOnlyList<Guid> devices, CancellationToken ct)
    {
        if (devices.Count == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var list = await db.NetworkDevices.AsNoTracking().Include(d => d.Monitor!.Site).Where(d => devices.Contains(d.Id) && d.Snmp && d.Online != false).ToListAsync(ct);
        var read = await db.SnmpWalks.Where(w => devices.Contains(w.DeviceId)).ToDictionaryAsync(w => w.DeviceId, w => (DateTimeOffset?)w.AtUtc, ct);
        var now = time.GetUtcNow();
        DateTimeOffset? StartOf(Guid id) => _started.TryGetValue(id, out var at) ? at : null;
        foreach (var d in list.Where(d => IsDue(d, _wanted.ContainsKey(d.Id), StartOf(d.Id), read.GetValueOrDefault(d.Id), now)).OrderByDescending(d => _wanted.ContainsKey(d.Id)).ThenBy(d => StartOf(d.Id) ?? read.GetValueOrDefault(d.Id) ?? default))
        {
            if (d.Monitor is null || !AgentFeatures.Supports(d.Monitor.AgentVersion, AgentFeatures.SnmpWalkMinVersion) || For(d.Id).Running) continue;
            if (_runs.Count >= Together) return;
            if (_runs.Values.Count(r => r.Agent == d.MonitorId) >= PerAgent) continue;
            _wanted.TryRemove(d.Id, out _);
            // Klappt der Start nicht, ist es im nächsten Abstand wieder so weit.
            _started[d.Id] = now;
            await StartAsync(d, d.SnmpWalkMax, d.SnmpWalkVendor, null, "Bastion", "", ct, automatic: true);
        }
    }

    /// <summary>Bricht ab. Der vorige Stand bleibt.</summary>
    public async Task StopAsync(Guid device, string user, CancellationToken ct)
    {
        if (!_runs.TryRemove(device, out var run)) return;
        run.Stopped = true;
        _done[device] = (run.Id, false, "Abgebrochen. Es bleibt bei den Werten von vorher.");
        // Geht der Auftrag verloren, hört der Agent beim nächsten Teil von selbst auf.
        await actions.RunAsync(run.Agent, AgentActions.SnmpWalk, new Dictionary<string, string> { ["op"] = "stop", ["id"] = run.Id.ToString() }, user, ct);
        await AuditAsync(run, "", "Abgebrochen");
    }

    /// <summary>Ein Teil vom Agent. Er stammt aus einem fremden Netz, deshalb geprüft und begrenzt.</summary>
    /// <returns>false = nicht weitermachen.</returns>
    public async Task<bool> ReceiveAsync(Guid agent, SnmpWalkPart part, CancellationToken ct)
    {
        if (!_runs.TryGetValue(part.Device, out var run) || run.Id != part.Id || run.Agent != agent || run.Stopped) return false;
        run.Last = time.GetUtcNow();
        foreach (var v in part.Values ?? [])
        {
            if (run.Values.Count >= run.Max) break;
            if (v is not { Oid.Length: > 0 and <= SnmpTypes.MaxOid, Type: not null, Value: not null } || !OidPattern().IsMatch(v.Oid)) continue;
            run.Values.Add(new(v.Oid, v.Type.Length > 16 ? "" : v.Type, CleanText.Of(v.Value.Length > SnmpTypes.MaxValue ? v.Value[..SnmpTypes.MaxValue] : v.Value) ?? ""));
        }
        if (!part.Finished) return true;
        if (!_runs.TryRemove(new(part.Device, run))) return false;
        var error = string.IsNullOrWhiteSpace(part.Error) ? null : AgentHub.Clip(part.Error.Trim(), 500);
        if (run.Waiting is { } waiting) { waiting.TrySetResult((run.Values, error)); return true; }
        var count = run.Values.Count;
        // Gar nichts gelesen: Der vorige Stand ist mehr wert.
        if (count > 0)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (!await db.NetworkDevices.AnyAsync(d => d.Id == part.Device, ct)) return false;
            var row = await db.SnmpWalks.FirstOrDefaultAsync(w => w.DeviceId == part.Device, ct);
            if (row is null) db.SnmpWalks.Add(row = new() { DeviceId = part.Device });
            (row.AtUtc, row.By, row.Count, row.Limited, row.Standard, row.Error, row.Data, row.MacsJson) = (time.GetUtcNow(), run.User, count, part.Limited, !run.Vendor, error, SnmpReading.Pack(run.Values), SwitchPorts.Json(run.Values));
            await db.SaveChangesAsync(ct);
        }
        _done[part.Device] = (run.Id, error is null, error is null ? $"{Numbers.De(count)} Werte gelesen." : count == 0 ? error : $"{Numbers.De(count)} Werte gelesen, dann war Schluss: {error}");
        await AuditAsync(run, $"{Numbers.De(count)} Werte{(part.Limited ? ", Höchstzahl erreicht" : "")}{(run.Vendor ? "" : ", ohne die des Herstellers")}", error);
        return true;
    }

    private async Task AuditAsync(Run run, string details, string? error)
    {
        if (run.Automatic || run.Target is null) return;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(run.UserId, run.User, "netdevice.snmpwalk", run.Target, details, CancellationToken.None, error, ip: run.Ip);
    }
}
