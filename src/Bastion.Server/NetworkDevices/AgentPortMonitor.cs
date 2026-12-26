using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>Karten „Netzwerkverkehr“ und „Schnittstellen“.</summary>
/// <param name="Uses">Geräte an den Anschlüssen eines Switches, null = das Gerät nennt sie nicht.</param>
/// <param name="Url">Woher der Verlauf kommt, null = von der eigenen Seite des Netzwerkgeräts.</param>
public sealed record PortsView(string? Url, IReadOnlyList<SnmpInterfaceDto> Interfaces, IReadOnlyDictionary<int, TrafficRate> Rates, IEnumerable<int> TrafficDays, IReadOnlyDictionary<int, PortUse>? Uses = null);

/// <summary>Was an einem Anschluss hängt.</summary>
/// <param name="Count">Alle Geräte dahinter, auch die ohne Namen.</param>
public sealed record PortUse(IReadOnlyList<(string Name, string? Url)> Devices, int Count);

/// <summary>
/// Liest bei Netzwerkgeräten mit Agent (Firewall, NAS, Router) regelmäßig die eigenen Schnittstellen (ab 0.83.0). Welche Geräte das sind, entscheidet der Gerätetyp,
/// auch der von Hand gewählte. Server und Workstations sind nicht dabei.
/// </summary>
public sealed class AgentPortMonitor(IServiceScopeFactory scopes, AgentActionService actions, AgentConnectionTracker tracker, TimeProvider time, ILogger<AgentPortMonitor> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private const int Parallel = 8;
    /// <summary>Weitere Geräte, etwa Server, bei denen ein Check diese Werte braucht.</summary>
    public IReadOnlySet<Guid> Wanted { get; set; } = new HashSet<Guid>();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _asked = new();

    /// <summary>Gehören die Karten zu diesem Gerät?</summary>
    public static bool Applies(AgentEntity a) => a.EffectiveDeviceType == NetworkDeviceKinds.AgentClass;
    private bool CanRead(AgentEntity a) => (Applies(a) || Wanted.Contains(a.Id)) && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.PortsMinVersion) && SmallAgents.Can(a, AgentActions.NetPorts);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Schnittstellen der Netzwerkgeräte mit Agent nicht gelesen"); }
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        List<Guid> due;
        var now = time.GetUtcNow();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var agents = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new AgentEntity { Id = a.Id, OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, AgentVersion = a.AgentVersion, SmallJson = a.SmallJson }).ToListAsync(ct);
            // Der Zeitgeber läuft jede Minute, deshalb die halbe Minute Luft.
            due = [.. agents.Where(a => tracker.IsConnected(a.Id) && CanRead(a) && !(_asked.TryGetValue(a.Id, out var last) && now - last < Every - TimeSpan.FromSeconds(30))).Select(a => a.Id)];
        }
        await System.Threading.Tasks.Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (id, token) => await ReadAsync(id, token));
    }

    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> ReadAsync(Guid agent, CancellationToken ct)
    {
        _asked[agent] = time.GetUtcNow();
        var answer = await actions.RunAsync(agent, AgentActions.NetPorts, new Dictionary<string, string>(), "Bastion", ct);
        if (!answer.Ok) return answer.Message;
        AgentPortsDto? ports;
        try { ports = JsonSerializer.Deserialize<AgentPortsDto>(answer.Output ?? ""); }
        catch (JsonException) { ports = null; }
        if (ports?.Interfaces is null) return "Die Antwort des Geräts war nicht lesbar.";
        await using var scope = scopes.CreateAsyncScope();
        await StoreAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), agent, ports, time.GetUtcNow(), ct);
        return null;
    }

    internal static async Task StoreAsync(BastionDbContext db, Guid agent, AgentPortsDto ports, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.AgentPorts.FirstOrDefaultAsync(p => p.AgentId == agent, ct);
        var before = NetworkDeviceData.Parse(row?.DataJson);
        // Die Zeit des Geräts zählt nur für den Abstand zweier Messungen.
        var data = new NetworkDeviceData(new(null, null, ports.UptimeSeconds, null, null, null, ports.MeasuredUtc), NetworkDeviceMonitor.Clean(ports.Interfaces!), null, Clean(ports.Load), Clean(ports.Talkers));
        foreach (var (kind, json) in ports.Areas ?? new Dictionary<string, string>())
            if (Often.Contains(kind)) await SnapshotStore.SaveAsync(db, agent, kind, json, now, ct);
        if (row is null) db.AgentPorts.Add(row = new() { AgentId = agent });
        (row.DataJson, row.DataUtc) = (JsonSerializer.Serialize(data), now);
        if (NetworkTraffic.Between(before, data) is { Count: > 0 } rates) db.AgentTraffic.Add(new() { AgentId = agent, AtUtc = now, RatesJson = NetworkTraffic.Serialize(rates) });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Diese Bereiche des Inventars dürfen mit den Schnittstellen kommen.</summary>
    private static readonly HashSet<string> Often = ["opn.gateways", "opn.vpn"];

    internal static IReadOnlyList<TalkerDto>? Clean(IReadOnlyList<TalkerDto>? list)
        => list is null ? null : [.. list.Where(t => IPAddress.TryParse(t.Ip, out _) && t is { Down: >= 0, Up: >= 0 }).OrderByDescending(t => t.Down + t.Up).Take(100)];

    internal static DeviceLoadDto? Clean(DeviceLoadDto? l)
    {
        static string Text(string? s) => CleanText.Of(s) is { } t ? t.Length > 200 ? t[..200] : t : "";
        return l is null ? null : l with
        {
            Cpu = l.Cpu is >= 0 and <= 100 ? l.Cpu : null, Temperature = l.Temperature is > 0 and < 200 ? l.Temperature : null,
            Volumes = l.Volumes?.Take(100).Select(v => v with { Name = Text(v.Name) }).ToList(),
            Parts = l.Parts?.Take(200).Select(p => new DevicePartDto(Text(p.Kind), Text(p.Name), Text(p.State), p.Level is "bad" or "warn" ? p.Level : "ok")).ToList(),
        };
    }

    /// <summary>Was die Geräteseite zeigt.</summary>
    public static async Task<PortsView> ViewAsync(BastionDbContext db, Guid agent, LogRetention retention, CancellationToken ct)
    {
        var row = await db.AgentPorts.AsNoTracking().FirstOrDefaultAsync(p => p.AgentId == agent, ct);
        var last = row is null ? null : await db.AgentTraffic.AsNoTracking().Where(s => s.AgentId == agent && s.AtUtc == row.DataUtc).Select(s => s.RatesJson).FirstOrDefaultAsync(ct);
        return new($"/devices/{agent}?handler=Traffic", NetworkDeviceData.Parse(row?.DataJson)?.Interfaces ?? [], last is null ? new Dictionary<int, TrafficRate>() : NetworkTraffic.Parse(last).DistinctBy(r => r.Index).ToDictionary(r => r.Index), NetworkTraffic.Days(retention));
    }
}
