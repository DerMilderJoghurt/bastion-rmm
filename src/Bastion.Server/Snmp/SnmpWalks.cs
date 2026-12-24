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

/// <summary>„Alle SNMP-Werte lesen“ (ab 0.70.4): startet den Lauf am überwachenden Gerät, sammelt die Teile und speichert das Ergebnis.</summary>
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
        public required AuditTarget Target;
        public required Guid? UserId;
        public required string User, Ip;
        public required DateTimeOffset Started;
        public DateTimeOffset Last;
        public bool Stopped;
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
    public async Task<string?> StartAsync(NetworkDeviceEntity device, int max, bool vendor, Guid? userId, string user, string ip, CancellationToken ct)
    {
        if (!device.Snmp) return "SNMP ist bei diesem Gerät ausgeschaltet.";
        if (max is < SnmpTypes.MinCount or > SnmpTypes.MaxCount) return $"Möglich sind {Numbers.De(SnmpTypes.MinCount)} bis {Numbers.De(SnmpTypes.MaxCount)} Werte.";
        if (device.Monitor is not { } monitor || monitor.Site?.CustomerId != device.CustomerId) return "Es ist kein Gerät dieses Kunden ausgewählt, das dieses hier überwacht.";
        if (!AgentFeatures.Supports(monitor.AgentVersion, AgentFeatures.SnmpWalkMinVersion)) return $"Das überwachende Gerät braucht mindestens Agent {AgentFeatures.SnmpWalkMinVersion}, installiert ist {monitor.AgentVersion}.";
        For(device.Id);
        var now = time.GetUtcNow();
        var run = new Run { Id = Guid.NewGuid(), Agent = monitor.Id, Max = max, Vendor = vendor, Target = device, UserId = userId, User = user, Ip = ip, Started = now, Last = now };
        if (!_runs.TryAdd(device.Id, run)) return "Die Werte werden gerade schon gelesen.";
        _done.TryRemove(device.Id, out _);
        var order = new SnmpWalkOrder(run.Id, device.Id, device.Host, secrets.Target(device, true).Snmp!, max, vendor);
        var answer = await actions.RunAsync(monitor.Id, AgentActions.SnmpWalk, new Dictionary<string, string> { ["op"] = "start", ["order"] = JsonSerializer.Serialize(order) }, user, ct);
        if (answer.Ok) return null;
        _runs.TryRemove(new(device.Id, run));
        return answer.Message;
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
        var count = run.Values.Count;
        // Gar nichts gelesen: Der vorige Stand ist mehr wert.
        if (count > 0)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (!await db.NetworkDevices.AnyAsync(d => d.Id == part.Device, ct)) return false;
            var row = await db.SnmpWalks.FirstOrDefaultAsync(w => w.DeviceId == part.Device, ct);
            if (row is null) db.SnmpWalks.Add(row = new() { DeviceId = part.Device });
            (row.AtUtc, row.By, row.Count, row.Limited, row.Standard, row.Error, row.Data) = (time.GetUtcNow(), run.User, count, part.Limited, !run.Vendor, error, SnmpReading.Pack(run.Values));
            await db.SaveChangesAsync(ct);
        }
        _done[part.Device] = (run.Id, error is null, error is null ? $"{Numbers.De(count)} Werte gelesen." : count == 0 ? error : $"{Numbers.De(count)} Werte gelesen, dann war Schluss: {error}");
        await AuditAsync(run, $"{Numbers.De(count)} Werte{(part.Limited ? ", Höchstzahl erreicht" : "")}{(run.Vendor ? "" : ", ohne die des Herstellers")}", error);
        return true;
    }

    private async Task AuditAsync(Run run, string details, string? error)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(run.UserId, run.User, "netdevice.snmpwalk", run.Target, details, CancellationToken.None, error, ip: run.Ip);
    }
}
