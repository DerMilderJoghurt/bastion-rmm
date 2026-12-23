using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>
/// Lässt Netzwerkgeräte von ihrem überwachenden Gerät abfragen (ab 0.66.0): jede Minute, ob sie antworten, und im eingestellten Abstand
/// Systeminformationen und Schnittstellen. Mehr als den Stand festzuhalten tut es nicht, Alarme kommen erst mit den Checks.
/// </summary>
public sealed partial class NetworkDeviceMonitor(IServiceScopeFactory scopes, AgentActionService actions, AgentConnectionTracker tracker, NetworkDeviceSecrets secrets,
    TimeProvider time, ILogger<NetworkDeviceMonitor> logger) : BackgroundService
{
    /// <summary>So viele Prüfungen in Folge müssen ausbleiben, bis ein Gerät als offline gilt.</summary>
    public const int OfflineAfter = 2;
    private const int PerRequest = 50, MaxInterfaces = 1024, MaxHosts = 1024, ParallelAgents = 8, ParallelPerAgent = 4;
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    /// <summary>TR-064 ohne SNMP hat keine eigene Einstellung für den Abstand.</summary>
    private static readonly TimeSpan Tr064Every = TimeSpan.FromMinutes(15);

    [GeneratedRegex("^([0-9A-F]{2}:){5}[0-9A-F]{2}$")] private static partial Regex MacPattern();

    private readonly ConcurrentDictionary<Guid, byte> _reading = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Prüfung der Netzwerkgeräte fehlgeschlagen"); }
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        List<NetworkDeviceEntity> devices;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            // Wurde das überwachende Gerät zu einem anderen Kunden verschoben, fragt es dieses hier nicht mehr ab.
            devices = await db.NetworkDevices.AsNoTracking().Where(d => d.MonitorId != null && (d.Ping || d.Snmp || d.Tr064)
                && d.Monitor!.Site != null && d.Monitor.Site.CustomerId == d.CustomerId).ToListAsync(ct);
            var limit = time.GetUtcNow() - NetworkTraffic.Retention;
            await db.NetworkDeviceSamples.Where(s => s.AtUtc < limit).ExecuteDeleteAsync(ct);
        }
        var now = time.GetUtcNow();
        var agents = devices.Where(d => tracker.IsConnected(d.MonitorId!.Value)).GroupBy(d => d.MonitorId!.Value).ToList();
        await Parallel.ForEachAsync(agents, new ParallelOptions { MaxDegreeOfParallelism = ParallelAgents, CancellationToken = ct }, async (agent, token) =>
        {
            var full = agent.Where(d => IsDue(d, now)).ToList();
            var quick = agent.Except(full).Chunk(PerRequest);
            foreach (var chunk in quick) await RunAsync(agent.Key, chunk, false, token);
            await Parallel.ForEachAsync(full, new ParallelOptions { MaxDegreeOfParallelism = ParallelPerAgent, CancellationToken = token }, async (d, t) => await RunAsync(agent.Key, [d], true, t));
        });
    }

    internal static bool IsDue(NetworkDeviceEntity d, DateTimeOffset now)
    {
        // Ein Gerät, das gar nicht antwortet, wird nur kurz gefragt. Kommt es zurück, wird es wieder gelesen.
        if (d.Online == false || !(d.Snmp && d.AutoRefresh) && !(d.Tr064 && !d.Snmp)) return false;
        var interval = d.Snmp ? TimeSpan.FromMinutes(d.RefreshMinutes) : Tr064Every;
        // Der Zeitgeber läuft jede Minute. Ohne die halbe Minute Abzug würden aus 15 Minuten oft 16.
        return d.RefreshedUtc is not { } last || now - last >= interval - Every / 2;
    }

    /// <summary>„Jetzt aktualisieren“ und die erste Abfrage nach dem Anlegen.</summary>
    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> RefreshAsync(NetworkDeviceEntity device, CancellationToken ct)
    {
        if (!device.Ping && !device.Snmp && !device.Tr064) return "Ping, SNMP und TR-064 sind ausgeschaltet.";
        return await ProblemAsync(device, ct) ?? await RunAsync(device.MonitorId!.Value, [device], true, ct);
    }

    /// <summary>Warum niemand an das Gerät herankommt. null = das überwachende Gerät gehört zum selben Kunden und darf es fragen.</summary>
    internal async Task<string?> ProblemAsync(NetworkDeviceEntity device, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.AnyAsync(a => a.Id == device.MonitorId && a.Site != null && a.Site.CustomerId == device.CustomerId, ct)
            ? null : "Es ist kein Gerät dieses Kunden ausgewählt, das dieses hier überwacht.";
    }

    /// <summary>„Verbindung testen“ im Dialog, ohne etwas zu speichern.</summary>
    public async Task<(NetDeviceResult? Result, string? Error)> TestAsync(Guid agent, NetDeviceTarget target, CancellationToken ct)
    {
        var (results, error) = await AskAsync(agent, [target], ct);
        return (results?.FirstOrDefault(), error);
    }

    private async Task<(IReadOnlyList<NetDeviceResult>? Results, string? Error)> AskAsync(Guid agent, IReadOnlyList<NetDeviceTarget> targets, CancellationToken ct)
    {
        var answer = await actions.RunAsync(agent, AgentActions.NetDevice, new Dictionary<string, string> { ["targets"] = JsonSerializer.Serialize(targets) }, "Bastion", ct);
        if (!answer.Ok) return (null, answer.Message);
        try { return (JsonSerializer.Deserialize<List<NetDeviceResult>>(answer.Output ?? "") ?? [], null); }
        catch (JsonException) { return (null, "Die Antwort des überwachenden Geräts war nicht lesbar."); }
    }

    private async Task<string?> RunAsync(Guid agent, IReadOnlyList<NetworkDeviceEntity> devices, bool full, CancellationToken ct)
    {
        // Nicht zweimal gleichzeitig: Der Verkehr wird aus zwei aufeinanderfolgenden Ständen berechnet.
        var mine = devices.Where(d => _reading.TryAdd(d.Id, 0)).ToList();
        if (mine.Count == 0) return "Das Gerät wird gerade abgefragt.";
        try
        {
            var (results, error) = await AskAsync(agent, mine.Select(d => secrets.Target(d, full)).ToList(), ct);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var ids = mine.Select(d => d.Id).ToList();
            var rows = await db.NetworkDevices.Where(d => ids.Contains(d.Id)).ToListAsync(ct);
            var now = time.GetUtcNow();
            foreach (var row in rows)
            {
                // Inzwischen geändert: Das Ergebnis gehört zu den alten Angaben.
                if (row.Host != mine.First(d => d.Id == row.Id).Host) continue;
                if (results is null) row.Problem = Clip(error, 500);
                else if (results.FirstOrDefault(r => r.Id == row.Id) is { } result && Store(row, result, full, now) is { Count: > 0 } rates)
                    db.NetworkDeviceSamples.Add(new() { DeviceId = row.Id, AtUtc = now, RatesJson = NetworkTraffic.Serialize(rates) });
            }
            await db.SaveChangesAsync(ct);
            return error;
        }
        catch (DbUpdateConcurrencyException) { return "Das Gerät wurde inzwischen entfernt."; }
        finally { foreach (var d in mine) _reading.TryRemove(d.Id, out _); }
    }

    /// <summary>Übernimmt ein Ergebnis. Alles darin stammt von fremden Geräten, darum begrenzt.</summary>
    /// <returns>Verkehr seit der letzten vollständigen Abfrage.</returns>
    internal static IReadOnlyList<TrafficRate> Store(NetworkDeviceEntity d, NetDeviceResult r, bool full, DateTimeOffset now)
    {
        var answered = r.PingMs is not null || r.SnmpOk || r.Tr064Ok;
        d.CheckedUtc = now;
        d.PingMs = r.PingMs;
        d.Failures = answered ? 0 : d.Failures + 1;
        if (answered) (d.Online, d.LastSeenUtc) = (true, now);
        else if (d.Failures >= OfflineAfter || d.Online is null && full) d.Online = false;
        // Antwortet das Gerät gar nicht, ist das der Status und kein eigenes Problem.
        d.Problem = Clip(r.Error ?? (answered || !d.Ping ? string.Join(" ", new[] { r.SnmpError is { } s ? "SNMP: " + s : null, r.Tr064Error is { } t ? "TR-064: " + t : null }.Where(x => x is not null)) : null), 500);
        if (IPAddress.TryParse(r.Ip, out var ip)) d.Ip = ip.ToString();
        if (r.Mac is not null && MacPattern().IsMatch(r.Mac)) d.Mac = r.Mac;
        if (!full) return [];
        d.RefreshedUtc = now;
        if (r.System is null && r.Tr064 is null) return [];
        var before = NetworkDeviceData.Parse(d.DataJson);
        var data = new NetworkDeviceData(
            r.System is { } system ? system with { Name = Clip(system.Name, 255), Description = Clip(system.Description, 500), Contact = Clip(system.Contact, 255), Location = Clip(system.Location, 255), ObjectId = Clip(system.ObjectId, 255) } : d.Snmp ? before?.System : null,
            r.Interfaces is { } list ? list.DistinctBy(i => i.Index).Take(MaxInterfaces).Select(i => i with { Name = Clip(i.Name, 255) ?? $"Schnittstelle {i.Index}", Alias = Clip(i.Alias, 255), Status = Clip(i.Status, 16) ?? "unknown", Mac = i.Mac is not null && MacPattern().IsMatch(i.Mac) ? i.Mac : null }).ToList() : d.Snmp ? before?.Interfaces ?? [] : [],
            r.Tr064 is { } router ? router with { Hosts = router.Hosts?.Take(MaxHosts).ToList() } : d.Tr064 ? before?.Tr064 : null);
        (d.DataJson, d.DataUtc) = (JsonSerializer.Serialize(data), now);
        return r.System is null ? [] : NetworkTraffic.Between(before, data);
    }

    private static string? Clip(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Length > max ? text[..max] : text;
}
