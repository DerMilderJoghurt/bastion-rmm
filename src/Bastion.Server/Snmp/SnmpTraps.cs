using System.Collections.Concurrent;
using System.Globalization;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Snmp;

/// <summary>
/// Holt jede Minute ab, was überwachte Geräte von sich aus gemeldet haben (SNMP-Traps, ab 0.110.0). Empfangen werden sie von dem Gerät, das auch misst, und nur von Adressen aus Checks, in
/// denen das eingeschaltet ist. Hier bleiben sie, bis der Check sie ausgewertet hat, danach merkt der sie sich selbst.
/// </summary>
public sealed class SnmpTraps(IServiceScopeFactory scopes, CheckService checks, AgentActionService actions, AgentConnectionTracker tracker, TimeProvider time, ILogger<SnmpTraps> logger) : BackgroundService
{
    /// <summary>So viele bleiben je Gerät liegen. Bei einem Angriff kommen sonst Tausende.</summary>
    private const int Most = 1000;
    private static readonly TimeSpan Keeps = TimeSpan.FromHours(2);

    private sealed record Source(Guid Agent, string Host);
    private sealed class Box
    {
        public List<SnmpTrap> Traps { get; } = [];
        public string? Problem { get; set; } = "Der Empfang startet gerade.";
    }

    private readonly ConcurrentDictionary<Source, Box> _boxes = new();
    /// <summary>Woher ein Check seine Meldungen bekommt.</summary>
    private volatile IReadOnlyDictionary<(Guid Check, Guid Device), Source> _wanted = new Dictionary<(Guid, Guid), Source>();
    private readonly ConcurrentDictionary<(Guid Check, Guid Device), long> _seen = new();
    private HashSet<Guid> _listening = [];
    private long _last;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "SNMP-Meldungen nicht abgeholt"); }
        }
    }

    /// <summary>Gibt es Meldungen, die dieser Check noch nicht kennt?</summary>
    public bool Waits(Guid check, Guid device)
    {
        if (!_wanted.TryGetValue((check, device), out var source) || !_boxes.TryGetValue(source, out var box)) return false;
        lock (box) return box.Traps.Count > 0 && box.Traps[^1].Id > _seen.GetValueOrDefault((check, device));
    }

    /// <summary>Was gerade da ist, und warum vielleicht nichts ankommt.</summary>
    public (IReadOnlyList<SnmpTrap> Traps, string? Problem) For(Guid check, Guid device)
    {
        if (!_wanted.TryGetValue((check, device), out var source) || !_boxes.TryGetValue(source, out var box)) return ([], "Der Empfang startet gerade.");
        lock (box)
        {
            if (box.Traps.Count > 0) _seen[(check, device)] = box.Traps[^1].Id;
            return ([.. box.Traps], box.Problem);
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        Dictionary<(Guid Check, Guid Device), Source> wanted = [];
        Dictionary<Guid, (string? Version, string? Small)> agents;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var sensors = checks.Sensors.Active.Where(v => v.Package.Manifest.Traps is not null).Select(v => v.Package.Manifest.Id).ToList();
            var on = sensors.Count == 0 ? [] : (await db.Checks.AsNoTracking().Where(c => sensors.Contains(c.Sensor)).ToListAsync(ct)).Where(Wants).Select(c => c.Id).ToHashSet();
            // Meistens will es niemand, dann ist hier schon Schluss.
            if (on.Count == 0 && _listening.Count == 0) { _wanted = wanted; _boxes.Clear(); return; }
            if (on.Count > 0)
            {
                foreach (var (id, list) in await checks.ForAsync(db, db.Agents, ct))
                    foreach (var c in list.Where(c => c.Runs && Wants(c.Check))) if (Host(c.Check) is { Length: > 0 } host) wanted[(c.Check.Id, id)] = new(id, host);
                foreach (var n in (await checks.ForNetworkAsync(db, db.NetworkDevices, ct)).Values)
                    foreach (var c in n.Checks.Where(c => c.Runs && Wants(c.Check))) if (n.Monitor is { } monitor) wanted[(c.Check.Id, n.Device)] = new(monitor, Host(c.Check) is { Length: > 0 } host ? host : n.Host.ToLowerInvariant());
            }
            var ids = wanted.Values.Select(s => s.Agent).ToHashSet();
            agents = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => ((string?)a.AgentVersion, a.SmallJson), ct);
        }
        foreach (var source in wanted.Values) _boxes.TryAdd(source, new());
        _wanted = wanted;
        var used = wanted.Values.ToHashSet();
        foreach (var old in _boxes.Keys.Where(k => !used.Contains(k)).ToList()) _boxes.TryRemove(old, out _);
        foreach (var old in _seen.Keys.Where(k => !wanted.ContainsKey(k)).ToList()) _seen.TryRemove(old, out _);

        var groups = used.GroupBy(s => s.Agent).ToList();
        await Task.WhenAll(groups.Select(g => FetchAsync(g.Key, [.. g], agents.GetValueOrDefault(g.Key), ct)));
        // Wo es niemand mehr will, hört das Gerät sofort auf.
        foreach (var agent in _listening.Except(groups.Select(g => g.Key)).Where(tracker.IsConnected)) await AskAsync(agent, "", ct);
        _listening = [.. groups.Select(g => g.Key)];
    }

    private bool Wants(CheckEntity check) => checks.Sensors.Find(check.Sensor)?.Traps is { } field && new SensorInput(checks.Describe(check).Settings).Text(field) is not ("" or "off");
    private string Host(CheckEntity check) => new SensorInput(checks.Describe(check).Settings).Text("address").Trim().ToLowerInvariant();

    private async Task FetchAsync(Guid agent, IReadOnlyList<Source> sources, (string? Version, string? Small) device, CancellationToken ct)
    {
        void Problem(string? text)
        {
            foreach (var s in sources)
                if (_boxes.TryGetValue(s, out var box) && box.Problem != text)
                {
                    lock (box) box.Problem = text;
                    if (text is null) logger.LogInformation("SNMP-Meldungen von {Host}: {Agent} empfängt", s.Host, agent); else logger.LogWarning("SNMP-Meldungen von {Host} über {Agent}: {Problem}", s.Host, agent, text);
                }
        }
        if (!tracker.IsConnected(agent)) { Problem("Das Gerät, das misst, ist nicht verbunden."); return; }
        if (!AgentFeatures.Supports(device.Version, AgentFeatures.SnmpTrapsMinVersion)) { Problem($"Das Gerät, das misst, braucht mindestens Agent {AgentFeatures.SnmpTrapsMinVersion}, installiert ist {device.Version}."); return; }
        if (!SmallAgents.Can(device.Small, AgentActions.SnmpTraps)) { Problem("Das Gerät, das misst, kann keine Meldungen empfangen."); return; }
        var result = await AskAsync(agent, string.Join(',', sources.Select(s => s.Host)), ct);
        var answer = Zipped.Unpack<FlowAnswer>(result.Output, FlowLimits.MaxBytes * 2);
        Problem(answer is null ? CleanText.Of(result.Message) : answer.Error);
        if (answer is null) return;
        if (answer.Dropped > 0) logger.LogWarning("SNMP-Meldungen über {Agent}: {Dropped} verworfen, es waren zu viele", agent, answer.Dropped);
        var now = time.GetUtcNow();
        foreach (var packet in answer.Packets)
        {
            if (sources.FirstOrDefault(s => s.Host == packet.From.ToLowerInvariant()) is not { } source || !_boxes.TryGetValue(source, out var box)) continue;
            if (Parse(packet.Data) is not { } trap) { logger.LogInformation("SNMP-Meldung von {Host} über {Agent} ist nicht lesbar. Bastion versteht v1 und v2c.", source.Host, agent); continue; }
            logger.LogInformation("SNMP-Meldung von {Host} über {Agent}: {Oid}, {Count} Werte", source.Host, agent, trap.Oid, trap.Values.Count);
            var at = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(packet.AtUnix, 0, now.ToUnixTimeSeconds()));
            lock (box) box.Traps.Add(new(Next(now), at, trap.Oid, trap.Values.ToDictionary(v => v.Key, v => CleanText.Of(v.Value) ?? "")));
        }
        foreach (var s in sources)
            if (_boxes.TryGetValue(s, out var box))
                lock (box)
                {
                    box.Traps.RemoveAll(t => now - new DateTimeOffset(t.Id, TimeSpan.Zero) > Keeps);
                    if (box.Traps.Count > Most) box.Traps.RemoveRange(0, box.Traps.Count - Most);
                }
    }

    /// <summary>Steigt immer, auch über einen Neustart hinweg.</summary>
    private long Next(DateTimeOffset now) { lock (_seen) return _last = Math.Max(_last + 1, now.UtcTicks); }

    private static SnmpTrapPacket? Parse(string data)
    {
        try { return SnmpTrapPacket.Parse(Convert.FromBase64String(data)); }
        catch (FormatException) { return null; }
    }

    private Task<AgentActionResult> AskAsync(Guid agent, string sources, CancellationToken ct)
        => actions.RunAsync(agent, AgentActions.SnmpTraps, new Dictionary<string, string> { ["port"] = FlowLimits.TrapPort.ToString(CultureInfo.InvariantCulture), ["sources"] = sources }, "Bastion", ct);
}
