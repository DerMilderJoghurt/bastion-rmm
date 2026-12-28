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
/// Systeminformationen, Schnittstellen und alle SNMP-Werte (<see cref="Snmp.SnmpWalks"/>). Ob ein Gerät auf Ping antwortet,
/// misst seit 0.76.0 der automatische Ping-Check, siehe <see cref="Pinged"/>. Nur wenn das nicht geht, pingt es hier wie früher.
/// </summary>
public sealed partial class NetworkDeviceMonitor(IServiceScopeFactory scopes, AgentActionService actions, AgentConnectionTracker tracker, NetworkDeviceSecrets secrets, Checks.CheckService checks, Snmp.SnmpWalks walks, SshReader ssh, MikroTik.RosClient routers, MikroTik.RosFlows flows, Vmware.VmwareService vmware,
    TimeProvider time, ILogger<NetworkDeviceMonitor> logger) : BackgroundService
{
    /// <summary>So viele Prüfungen in Folge müssen ausbleiben, bis ein Gerät als offline gilt.</summary>
    public const int OfflineAfter = 2;
    private const int PerRequest = 50, MaxInterfaces = 1024, MaxHosts = 1024, ParallelAgents = 8, ParallelPerAgent = 4;
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    /// <summary>TR-064 ohne SNMP hat keine eigene Einstellung für den Abstand.</summary>
    private static readonly TimeSpan AddressEvery = TimeSpan.FromDays(1);
    private static readonly TimeSpan Tr064Every = TimeSpan.FromMinutes(15);
    /// <summary>So lange wartet die Prüfung auf SSH, sonst hielte ein hängendes Gerät die anderen auf.</summary>
    private static readonly TimeSpan SshLimit = TimeSpan.FromSeconds(90);
    /// <summary>Ein großes vCenter braucht für seine Antworten länger.</summary>
    private static readonly TimeSpan VmwareLimit = TimeSpan.FromMinutes(5);

    private const string RestMark = "REST: ";
    private static readonly string[] Marks = [RestMark, SshOutcome.SshMark, Vmware.VmwareService.Mark];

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
        HashSet<Guid> byCheck;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            // Wurde das überwachende Gerät zu einem anderen Kunden verschoben, fragt es dieses hier nicht mehr ab.
            devices = await db.NetworkDevices.AsNoTracking().Where(d => d.MonitorId != null && (d.Ping || d.Snmp || d.Tr064 || d.Ssh || d.Rest || d.Vmware)
                && d.Monitor!.Site != null && d.Monitor.Site.CustomerId == d.CustomerId).ToListAsync(ct);
            byCheck = await checks.PingedAsync(db, ct);
        }
        var now = time.GetUtcNow();
        var agents = devices.Where(d => tracker.IsConnected(d.MonitorId!.Value)).GroupBy(d => d.MonitorId!.Value).ToList();
        await Parallel.ForEachAsync(agents, new ParallelOptions { MaxDegreeOfParallelism = ParallelAgents, CancellationToken = ct }, async (agent, token) =>
        {
            var full = agent.Where(d => IsDue(d, now, byCheck.Contains(d.Id))).ToList();
            var quick = agent.Except(full).Where(d => d.Snmp || d.Tr064 || d.Ping && !byCheck.Contains(d.Id)).Chunk(PerRequest);
            foreach (var chunk in quick) await RunAsync(agent.Key, chunk, false, token, byCheck);
            await Parallel.ForEachAsync(full, new ParallelOptions { MaxDegreeOfParallelism = ParallelPerAgent, CancellationToken = token }, async (d, t) => await RunAsync(agent.Key, [d], true, t, d.Snmp || d.Tr064 || d.Ssh || d.Rest || d.Vmware ? byCheck : null));
        });
        await walks.RunDueAsync([.. agents.SelectMany(a => a).Where(d => d.Snmp).Select(d => d.Id)], ct);
    }

    /// <param name="byCheck">Der Ping-Check misst, ob es antwortet.</param>
    internal static bool IsDue(NetworkDeviceEntity d, DateTimeOffset now, bool byCheck = false)
    {
        // IP- und MAC-Adresse liefert der Check nicht, dafür reicht einmal am Tag.
        if (byCheck && d is { Snmp: false, Tr064: false, Ssh: false, Rest: false, Vmware: false }) return d.Online != false && (d.RefreshedUtc is not { } read || now - read >= AddressEvery);
        // Nur über SSH überwacht: Ob es noch da ist, zeigt allein das Lesen.
        var onlySsh = d is { Ping: false, Snmp: false, Tr064: false } && (d.Ssh || d.Rest || d.Vmware);
        // Ein Gerät, das gar nicht antwortet, wird nur kurz gefragt. Kommt es zurück, wird es wieder gelesen.
        if (!onlySsh && (d.Online == false || !((d.Snmp || d.Ssh || d.Rest || d.Vmware) && d.AutoRefresh) && !(d.Tr064 && !d.Snmp))) return false;
        var interval = (d.Snmp || d.Ssh || d.Rest || d.Vmware) && d.AutoRefresh ? TimeSpan.FromMinutes(d.RefreshMinutes) : Tr064Every;
        // Der Zeitgeber läuft jede Minute. Ohne die halbe Minute Abzug würden aus 15 Minuten oft 16.
        return d.RefreshedUtc is not { } last || now - last >= interval - Every / 2;
    }

    /// <summary>„Jetzt aktualisieren“ und die erste Abfrage nach dem Anlegen.</summary>
    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> RefreshAsync(NetworkDeviceEntity device, CancellationToken ct)
    {
        if (!device.Ping && !device.Snmp && !device.Tr064 && !device.Ssh && !device.Rest && !device.Vmware) return "Alle Wege, das Gerät abzufragen, sind ausgeschaltet.";
        return await ProblemAsync(device, ct) ?? await RunAsync(device.MonitorId!.Value, [device], true, ct, manual: true);
    }

    /// <summary>Nach dem Anlegen oder Einschalten von SNMP: erst die Übersicht, danach gleich alle Werte.</summary>
    public async Task FirstReadAsync(NetworkDeviceEntity device, CancellationToken ct)
    {
        walks.Want(device.Id);
        await RefreshAsync(device, ct);
        await walks.RunDueAsync([device.Id], ct);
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

    private async Task<string?> RunAsync(Guid agent, IReadOnlyList<NetworkDeviceEntity> devices, bool full, CancellationToken ct, IReadOnlySet<Guid>? byCheck = null, bool manual = false)
    {
        // Nicht zweimal gleichzeitig: Der Verkehr wird aus zwei aufeinanderfolgenden Ständen berechnet.
        var mine = devices.Where(d => _reading.TryAdd(d.Id, 0)).ToList();
        if (mine.Count == 0) return "Das Gerät wird gerade abgefragt.";
        try
        {
            var overSsh = (full ? mine.Where(d => d.Ssh || d.Rest || d.Vmware) : []).ToDictionary(d => d.Id, d => ReadSshAsync(d, manual, ct));
            var (results, error) = await AskAsync(agent, mine.Select(d => secrets.Target(d, full) is var target && byCheck?.Contains(d.Id) == true ? target with { Ping = false } : target).ToList(), ct);
            await Task.WhenAll(overSsh.Values);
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
                else if (results.FirstOrDefault(r => r.Id == row.Id) is { } result && Store(row, result, full, now, byCheck?.Contains(row.Id) == true, overSsh.TryGetValue(row.Id, out var read) ? await read : null) is { Count: > 0 } rates)
                    db.NetworkDeviceSamples.Add(new() { DeviceId = row.Id, AtUtc = now, RatesJson = NetworkTraffic.Serialize(rates) });
                if (results is not null && overSsh.TryGetValue(row.Id, out var asked) && await asked is { Reading.Router: { } areas } seen)
                    await MikroTik.MikroTikState.StoreAsync(db, row.Id, areas, seen.Mark == RestMark ? MikroTik.RosClient.RestVia : MikroTik.RosClient.SshVia, now, false, ct);
                if (overSsh.TryGetValue(row.Id, out var host) && await host is { Reading.Vmware: { } state }) await Vmware.VmwareService.StoreAsync(db, row.Id, state, now, ct);
                if (full && flows.Talkers(row.Id, now) is { } talkers && NetworkDeviceData.Parse(row.DataJson) is { } data) row.DataJson = JsonSerializer.Serialize(data with { Talkers = talkers });
            }
            await db.SaveChangesAsync(ct);
            return error;
        }
        catch (DbUpdateConcurrencyException) { return "Das Gerät wurde inzwischen entfernt."; }
        finally { foreach (var d in mine) _reading.TryRemove(d.Id, out _); }
    }

    private async Task<SshOutcome> ReadSshAsync(NetworkDeviceEntity device, bool manual, CancellationToken ct)
    {
        try
        {
            // Über ihre eigene Schnittstelle verraten ESXi und vCenter alles, was SSH könnte, und mehr.
            if (device.Vmware) return await vmware.ReadAsync(device, manual, ct).WaitAsync(VmwareLimit, time, ct);
            if (!device.Rest) return await ssh.ReadAsync(device, ct).WaitAsync(SshLimit, time, ct);
            // Beides eingeschaltet: REST belastet den Router weniger, SSH springt ein.
            var rest = await routers.ReadAllAsync(device, ct).WaitAsync(SshLimit, time, ct) with { Mark = RestMark };
            if (rest.Reading is not null || !device.Ssh) return rest;
            var over = await ssh.ReadAsync(device, ct).WaitAsync(SshLimit, time, ct);
            return over.Reading is not null ? over : over with { Also = RestMark + rest.Problem };
        }
        catch (TimeoutException) { return new(new(SshStates.Failed, "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.", null, null, null, [])); }
    }

    /// <summary>Übernimmt ein Ergebnis. Alles darin stammt von fremden Geräten, darum begrenzt.</summary>
    /// <returns>Verkehr seit der letzten vollständigen Abfrage.</returns>
    internal static IReadOnlyList<TrafficRate> Store(NetworkDeviceEntity d, NetDeviceResult r, bool full, DateTimeOffset now, bool byCheck = false, SshOutcome? ssh = null)
    {
        var answered = r.PingMs is not null || r.SnmpOk || r.Tr064Ok || ssh is { Present: true };
        d.CheckedUtc = now;
        if (!byCheck) d.PingMs = r.PingMs;
        // Hat der Ping-Check gerade noch eine Antwort bekommen, ist das Gerät da, auch wenn SNMP nicht geht.
        // Konnte schon das überwachende Gerät kein SSH, sagt das nichts über dieses hier.
        var asked = d.Ping || d.Snmp || d.Tr064 || ssh is not { Answer.State: SshStates.Monitor };
        d.Failures = answered || !asked || byCheck && d.PingMs is not null ? 0 : d.Failures + 1;
        if (answered) (d.Online, d.LastSeenUtc) = (true, now);
        else if (d.Failures >= OfflineAfter || asked && d.Online is null && full && !byCheck) d.Online = false;
        // Antwortet das Gerät gar nicht, ist das der Status und kein eigenes Problem.
        // Was SSH zuletzt sagte, gilt weiter, bis es wieder gelesen wird.
        var sshProblem = ssh is not null ? ssh.Problem is { } why ? $"{ssh.Also} {ssh.Mark}{why}".Trim() : null : (d.Ssh || d.Rest || d.Vmware) && !full && d.Problem is { } old && Marks.Select(m => old.IndexOf(m, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min() is >= 0 and var from ? old[from..] : null;
        d.Problem = Clip(r.Error ?? (answered || !d.Ping ? string.Join(" ", new[] { r.SnmpError is { } s ? "SNMP: " + s : null, r.Tr064Error is { } t ? "TR-064: " + t : null, sshProblem }.Where(x => x is not null)) : null), 500);
        if (IPAddress.TryParse(r.Ip, out var ip)) d.Ip = ip.ToString();
        if (r.Mac is not null && MacPattern().IsMatch(r.Mac)) d.Mac = r.Mac;
        if (!full) return [];
        d.RefreshedUtc = now;
        if (r.System is null && r.Tr064 is null && ssh?.Reading is null) return [];
        var before = NetworkDeviceData.Parse(d.DataJson);
        var data = new NetworkDeviceData(
            // Sind beide an, kommen Angaben und Schnittstellen aus SNMP. Gemischt würden die Zähler nicht zueinander passen.
            (d.Snmp ? r.System : ssh?.Reading?.System) is { } system ? system with { Name = Clip(system.Name, 255), Description = Clip(system.Description, 500), Contact = Clip(system.Contact, 255), Location = Clip(system.Location, 255), ObjectId = Clip(system.ObjectId, 255) } : d.Snmp || d.Ssh || d.Vmware ? before?.System : null,
            d.Snmp && r.Interfaces is { } list ? LinkSpeed.WithoutGuesses(Clean(list)) : !d.Snmp && ssh?.Reading?.Interfaces is { } ports ? Clean(ports) : d.Snmp || d.Ssh || d.Rest || d.Vmware ? before?.Interfaces ?? [] : [],
            r.Tr064 is { } router ? router with { Hosts = router.Hosts?.Take(MaxHosts).ToList() } : d.Tr064 ? before?.Tr064 : null,
            ssh?.Reading is { } fresh ? AgentPortMonitor.Clean(fresh.Load) : d.Ssh || d.Rest || d.Vmware ? before?.Load : null,
            Ssh: ssh?.Reading is { Facts: var facts } ? new(facts.System, Clip(CleanText.Of(facts.Model), 128), Clip(CleanText.Of(facts.Version), 128), Clip(CleanText.Of(facts.Serial), 128)) : d.Ssh || d.Rest || d.Vmware ? before?.Ssh : null);
        (d.DataJson, d.DataUtc) = (JsonSerializer.Serialize(data), now);
        return (d.Snmp ? r.System is null : ssh?.Reading is null) ? [] : NetworkTraffic.Between(before, data);
    }

    /// <summary>Auch das stammt vom Gerät, darum begrenzt und ohne Nullzeichen.</summary>
    internal static List<SnmpInterfaceDto> Clean(IReadOnlyList<SnmpInterfaceDto> list) => [.. list.DistinctBy(i => i.Index).Take(MaxInterfaces).Select(i => i with
    {
        Name = Clip(CleanText.Of(i.Name), 255) ?? $"Schnittstelle {i.Index}", Alias = Clip(CleanText.Of(i.Alias), 255), Status = Clip(CleanText.Of(i.Status), 16) ?? "unknown", Mac = i.Mac is not null && MacPattern().IsMatch(i.Mac) ? i.Mac : null,
    })];

    /// <summary>Übernimmt eine Messung des automatischen Ping-Checks, damit Status und Check dasselbe sagen.</summary>
    internal static void Pinged(NetworkDeviceEntity d, CheckStateEntity state, CheckResultEntity result)
    {
        if (result.AtUtc < state.AtUtc) return;
        var ms = CheckEntity.Read<double>(result.ValuesJson).TryGetValue("avg", out var avg) ? avg : (double?)null;
        (d.PingMs, d.CheckedUtc) = (ms, result.AtUtc);
        if (ms is not null) (d.Online, d.LastSeenUtc, d.Failures) = (true, d.LastSeenUtc > result.AtUtc ? d.LastSeenUtc : result.AtUtc, 0);
        // Offline erst, wenn auch der Check es meldet. Antwortet das Gerät noch über SNMP oder TR-064, ist es nicht weg.
        else if (CheckStateEntity.Problem(state.Status) && !(d.LastSeenUtc > result.AtUtc - Every * 1.5)) d.Online = false;
    }

    private static string? Clip(string? text, int max) => string.IsNullOrWhiteSpace(text) ? null : text.Length > max ? text[..max] : text;
}
