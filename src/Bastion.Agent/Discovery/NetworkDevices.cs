using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>Fragt Geräte ohne Agent ab: Ping, SNMP und TR-064 (ab 0.62.0), und steuert Router über TR-064 (ab 0.63.0). Wann und welche, bestimmt der Server.</summary>
public sealed class NetworkDevices(ILogger<NetworkDevices> logger)
{
    public const int MaxTargets = 200;
    private const int Parallel = 24, Pings = 3;
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(1);
    /// <summary>Kürzer als die Wartezeit des Servers, damit der den Grund erfährt.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(38);

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        List<NetDeviceTarget> targets;
        try { targets = JsonSerializer.Deserialize<List<NetDeviceTarget>>(args.GetValueOrDefault("targets") ?? "") ?? []; }
        catch (JsonException) { return new(false, "Ungültiger Auftrag."); }
        if (targets.Count is 0 or > MaxTargets) return new(false, "Ungültiger Auftrag.");
        using var limit = new CancellationTokenSource(Limit);
        using var slots = new SemaphoreSlim(Parallel);
        var results = await Task.WhenAll(targets.Select(async t =>
        {
            try { await slots.WaitAsync(limit.Token); }
            catch (OperationCanceledException) { return Failed(t, "Zu viele Geräte auf einmal."); }
            try { return await CheckAsync(t, limit.Token); }
            finally { slots.Release(); }
        }));
        return new(true, "", JsonSerializer.Serialize(results));
    }

    /// <summary>Router steuern. Der Server prüft Recht und Eingaben, der Agent prüft sie noch einmal.</summary>
    public async Task<AgentActionResult> ControlAsync(IReadOnlyDictionary<string, string> args)
    {
        Tr064Command? command;
        try { command = JsonSerializer.Deserialize<Tr064Command>(args.GetValueOrDefault("command") ?? ""); }
        catch (JsonException) { command = null; }
        if (command is not { Host: not null, Access: not null, Action: not null, Args: not null }) return new(false, "Ungültiger Auftrag.");
        using var limit = new CancellationTokenSource(Limit);
        var ip = await ResolveAsync(command.Host, limit.Token);
        if (ip is null) return new(false, "Der Name lässt sich im Netz des überwachenden Geräts nicht auflösen.");
        var answer = await Tr064Client.ControlAsync(ip, command, logger, limit.Token);
        return new(answer.State != Tr064Answer.Failed, answer.Message, JsonSerializer.Serialize(answer));
    }

    private static NetDeviceResult Failed(NetDeviceTarget target, string error) => new(target.Id, null, null, null, false, null, false, null, Error: error);

    internal static async Task<NetDeviceResult> CheckAsync(NetDeviceTarget target, CancellationToken ct)
    {
        var ip = await ResolveAsync(target.Host, ct);
        if (ip is null) return Failed(target, "Der Name lässt sich im Netz des überwachenden Geräts nicht auflösen.");
        var ping = target.Ping ? PingAsync(ip, ct) : Task.FromResult<double?>(null);
        var snmp = target.Snmp is { } access ? SnmpAsync(ip, access, target.Full, ct) : Task.FromResult<(bool, string?, SnmpSystemDto?, IReadOnlyList<SnmpInterfaceDto>?)>(default);
        var tr064 = target.Tr064 is { } login ? Tr064Client.ReadAsync(ip, login, target.Full, ct) : Task.FromResult<(Tr064Dto?, string?)>(default);
        var ms = await ping;
        var (snmpOk, snmpError, system, interfaces) = await snmp;
        var (router, tr064Error) = await tr064;
        var mac = target.Full ? (await NeighbourTable.ReadAsync()).GetValueOrDefault(ip) : null;
        return new(target.Id, ip.ToString(), mac, ms, snmpOk, snmpError, router is not null, tr064Error, system, interfaces, router);
    }

    internal static async Task<IPAddress?> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var ip)) return ip;
        try { return (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)).FirstOrDefault(); }
        catch (Exception ex) when (ex is SocketException or ArgumentException or OperationCanceledException) { return null; }
    }

    private static async Task<double?> PingAsync(IPAddress ip, CancellationToken ct)
    {
        using var ping = new Ping();
        for (var i = 0; i < Pings && !ct.IsCancellationRequested; i++)
        {
            try
            {
                // RoundtripTime kennt nur ganze Millisekunden, im lokalen Netz stünde da fast immer 0.
                var watch = Stopwatch.StartNew();
                if ((await ping.SendPingAsync(ip, PingTimeout, cancellationToken: ct)).Status == IPStatus.Success) return Math.Round(watch.Elapsed.TotalMilliseconds, 1);
            }
            catch (Exception ex) when (ex is PingException or OperationCanceledException) { }
        }
        return null;
    }

    private static async Task<(bool, string?, SnmpSystemDto?, IReadOnlyList<SnmpInterfaceDto>?)> SnmpAsync(IPAddress ip, SnmpAccess access, bool full, CancellationToken ct)
    {
        try
        {
            var client = new SnmpClient(new(ip, access.Port), access);
            await client.CheckAsync(ct);
            if (!full) return (true, null, null, null);
            var (system, interfaces) = await client.ReadAsync(ct);
            return (true, null, system, interfaces);
        }
        catch (SnmpFailure ex) { return (false, ex.Message, null, null); }
        catch (OperationCanceledException) { return (false, "Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.", null, null); }
    }
}
