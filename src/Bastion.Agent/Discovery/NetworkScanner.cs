using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Bastion.Agent.Channels;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>
/// Netzwerkscan (ab 0.61.2): Welche Geräte antworten in den Netzen dieses Rechners? Läuft nur auf Anforderung und immer nur einmal.
/// Wer weder Ping noch einen Port beantwortet, fällt noch über die Tabelle der Nachbarn (ARP) auf.
/// </summary>
public sealed class NetworkScanner(ILogger<NetworkScanner> logger)
{
    /// <summary>Ein /22 sind 1022 Adressen. Größere Netze würden zu lange dauern.</summary>
    internal const int MinBits = 22;
    internal const int MaxAddresses = ScanRanges.MaxAddresses, MaxPorts = 128;
    /// <summary>
    /// Hinter einem Router hilft die Tabelle der Nachbarn nicht, und Windows beantwortet dort oft keinen Ping. Wer in einem eigenen Bereich
    /// schweigt, wird deshalb noch auf diesen Ports angesprochen.
    /// </summary>
    private static readonly int[] Knock = [445, 443, 80, 22, 3389];
    private const int Pings = 128, Connects = 256, Names = 32;
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(1), ConnectTimeout = TimeSpan.FromSeconds(1), NameTimeout = TimeSpan.FromSeconds(3);
    /// <summary>So lange braucht das System höchstens, bis es einen verschwundenen Nachbarn als solchen erkennt.</summary>
    private static readonly TimeSpan NeighbourCheck = TimeSpan.FromSeconds(9);

    private sealed class Host(IPAddress ip)
    {
        public IPAddress Ip { get; } = ip;
        public string? Mac, Name;
        /// <summary>Hat selbst geantwortet, nicht nur in der Tabelle der Nachbarn gestanden.</summary>
        public volatile bool Answered;
        public bool Self, Gateway;
        public ConcurrentBag<int> Ports { get; } = [];
        public NetScanHostDto ToDto() => new(Ip.ToString(), Mac, Name, Ports.Order().ToList(), Self, Gateway);
    }

    private readonly object _gate = new();
    private NetScanDto? _last;

    /// <summary>Bekommt jedes fertige Ergebnis. Ist der Server gerade nicht da, holt er es beim nächsten Nachfragen ab.</summary>
    public Func<NetScanDto, Task>? Finished { get; set; }

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        switch (args.GetValueOrDefault("op"))
        {
            case "state":
                lock (_gate) return new(true, "", _last is null ? null : JsonSerializer.Serialize(_last));
            case "start":
                var ports = ParsePorts(args.GetValueOrDefault("ports"));
                var (ranges, problem) = ScanRanges.Parse(args.GetValueOrDefault("ranges"));
                if (problem is not null) return new(false, problem);
                var local = ranges.Count == 0 || args.GetValueOrDefault("local") == "1";
                NetScanDto started;
                lock (_gate)
                {
                    if (_last is { FinishedUtc: null }) return new(true, "Der Scan läuft schon.", JsonSerializer.Serialize(_last));
                    _last = started = new(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, null, 0, [], false, []);
                }
                _ = Task.Run(() => RunAsync(started, ports, ranges, local));
                return new(true, "Scan gestartet.", JsonSerializer.Serialize(started));
            default:
                return new(false, "Unbekannter Auftrag.");
        }
    }

    internal static IReadOnlyList<int> ParsePorts(string? text)
        => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => int.TryParse(p, out var n) ? n : 0).Where(n => n is > 0 and <= 65535).Distinct().Take(MaxPorts).ToList();

    /// <summary>Netze auf das durchsuchbare Maß bringen. Bei großen bleibt der Teil um die eigene Adresse.</summary>
    internal static (IReadOnlyList<NetPrefix> Networks, bool Limited) Plan(IEnumerable<LocalNetwork.Found> found)
    {
        var networks = new List<NetPrefix>();
        var limited = false;
        var addresses = 0;
        foreach (var f in found.OrderByDescending(f => f.Gateway).Where(f => f.Bits is > 0 and <= 30))
        {
            var net = NetPrefix.Of(f.Ip, Math.Max(f.Bits, MinBits));
            limited |= f.Bits < MinBits;
            if (networks.Contains(net)) continue;
            addresses += 1 << (32 - net.Bits);
            if (addresses > MaxAddresses) { limited = true; break; }
            networks.Add(net);
        }
        return (networks, limited);
    }

    private async Task RunAsync(NetScanDto scan, IReadOnlyList<int> ports, IReadOnlyList<ScanRanges.Range> ranges, bool local)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            scan = await ScanAsync(scan, ports, ranges, local);
            logger.LogInformation("Netzwerkscan fertig: {Count} Geräte in {Networks}, {Seconds:0} s", scan.Hosts.Count, string.Join(", ", scan.Networks), watch.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Netzwerkscan fehlgeschlagen");
            scan = scan with { Error = ex.Message };
        }
        scan = scan with { FinishedUtc = DateTimeOffset.UtcNow, Percent = 100 };
        lock (_gate) _last = scan;
        try { if (Finished is { } report) await report(scan); }
        catch (Exception ex) { logger.LogDebug("Netzwerkscan nicht gemeldet: {Message}", ex.Message); }
    }

    private async Task<NetScanDto> ScanAsync(NetScanDto scan, IReadOnlyList<int> ports, IReadOnlyList<ScanRanges.Range> ranges, bool local)
    {
        var found = LocalNetwork.Addresses();
        var (networks, limited) = local ? Plan(found) : ([], false);
        if (networks.Count == 0 && ranges.Count == 0) throw new InvalidOperationException("Das Gerät hängt in keinem Netz, das sich durchsuchen lässt.");
        scan = scan with { Networks = networks.Select(n => n.ToString()).Concat(ranges.Select(r => r.Text)).Distinct().ToList(), Limited = limited };
        var own = Self();
        var gateways = NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().GatewayAddresses).Select(g => g.Address).ToHashSet();
        var hosts = networks.SelectMany(n => n.Hosts(MaxAddresses)).Concat(ranges.SelectMany(r => r.Hosts())).Distinct().Select(ip => new Host(ip) { Gateway = gateways.Contains(ip) }).ToList();
        foreach (var h in hosts.Where(h => own.ContainsKey(h.Ip))) (h.Self, h.Answered, h.Mac, h.Name) = (true, true, own[h.Ip], Environment.MachineName);

        // 1. Wer ist da? Der Ping sorgt nebenbei dafür, dass das System jede Adresse einmal per ARP sucht.
        IReadOnlyDictionary<IPAddress, string> neighbours = new Dictionary<IPAddress, string>();
        var done = 0;
        for (var round = 0; round < 2; round++)
        {
            await EachAsync(hosts.Where(h => !h.Answered && !neighbours.ContainsKey(h.Ip)), Pings, async h =>
            {
                h.Answered = await PingAsync(h.Ip);
                Progress(Interlocked.Increment(ref done) * 50 / (hosts.Count * 2));
            });
            neighbours = await NeighbourTable.ReadAsync();
        }
        var attached = found.Where(f => f.Bits is > 0 and <= 30).Select(f => NetPrefix.Of(f.Ip, f.Bits)).ToList();
        await EachAsync(hosts.Where(h => !h.Answered && !attached.Any(n => n.ContainsHost(h.Ip))), Pings, async h =>
            h.Answered = (await Task.WhenAll(Knock.Select(port => ProbeAsync(h.Ip, port)))).Any(state => state is not null));
        var pinged = Stopwatch.StartNew();
        var present = Present(neighbours);

        // 2. Ports und Namen der gefundenen Geräte.
        done = 0;
        var steps = present.Count * (ports.Count + 1);
        using var connects = new SemaphoreSlim(Connects);
        using var names = new SemaphoreSlim(Names);
        void Step() => Progress(50 + Interlocked.Increment(ref done) * 45 / Math.Max(steps, 1));
        await Task.WhenAll(present.SelectMany(h => ports.Select(async port =>
        {
            await connects.WaitAsync();
            try
            {
                var state = await ProbeAsync(h.Ip, port);
                if (state is not null) h.Answered = true;
                if (state == true) h.Ports.Add(port);
            }
            finally { connects.Release(); Step(); }
        }).Append(NameAsync(h))));
        async Task NameAsync(Host h)
        {
            await names.WaitAsync();
            try
            {
                if (h.Self) return;
                var netbios = NetBios.NameAsync(h.Ip, ConnectTimeout);
                h.Name = await ReverseAsync(h.Ip) ?? await netbios;
                if (await netbios is not null) h.Answered = true;
            }
            finally { names.Release(); Step(); }
        }

        // 3. Wer nur in der Tabelle stand, kann auch gerade erst verschwunden sein.
        if (present.Any(h => !h.Answered))
        {
            if (NeighbourCheck - pinged.Elapsed is { Ticks: > 0 } rest) await Task.Delay(rest);
            neighbours = await NeighbourTable.ReadAsync();
            present = Present(neighbours);
        }
        return scan with { Hosts = present.Select(h => h.ToDto()).ToList() };

        List<Host> Present(IReadOnlyDictionary<IPAddress, string> table)
        {
            foreach (var h in hosts) if (table.TryGetValue(h.Ip, out var mac)) h.Mac = mac;
            // Manche Router antworten per ARP für jede Adresse. Solche Doppelgänger sind keine Geräte.
            var known = hosts.Where(h => h.Answered).Select(h => h.Mac).OfType<string>().ToHashSet();
            var many = table.Values.GroupBy(m => m).Where(g => g.Count() > 4).Select(g => g.Key).ToHashSet();
            return hosts.Where(h => h.Answered || table.TryGetValue(h.Ip, out var mac) && !known.Contains(mac) && !many.Contains(mac)).ToList();
        }

        void Progress(int percent)
        {
            lock (_gate) if (_last?.Id == scan.Id && percent > _last.Percent) _last = _last with { Percent = percent, Networks = scan.Networks, Limited = scan.Limited };
        }
    }

    private static Dictionary<IPAddress, string?> Self()
    {
        var own = new Dictionary<IPAddress, string?>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) own[a.Address] = NetworkCollector.FormatMac(nic.GetPhysicalAddress());
        return own;
    }

    private static Task EachAsync(IEnumerable<Host> hosts, int parallel, Func<Host, Task> work)
        => Parallel.ForEachAsync(hosts, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (h, _) => await work(h));

    private static async Task<bool> PingAsync(IPAddress ip)
    {
        try
        {
            using var ping = new Ping();
            return (await ping.SendPingAsync(ip, PingTimeout)).Status == IPStatus.Success;
        }
        catch (Exception ex) when (ex is PingException or PlatformNotSupportedException) { return false; }
    }

    /// <summary>true = offen, false = abgelehnt (es ist also jemand da), null = keine Antwort.</summary>
    private static async Task<bool?> ProbeAsync(IPAddress ip, int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var limit = new CancellationTokenSource(ConnectTimeout);
        try
        {
            await socket.ConnectAsync(ip, port, limit.Token);
            return true;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { return false; }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return null; }
    }

    private static async Task<string?> ReverseAsync(IPAddress ip)
    {
        try
        {
            var name = (await Dns.GetHostEntryAsync(ip).WaitAsync(NameTimeout)).HostName.TrimEnd('.');
            return name.Length is > 0 and <= 253 && !IPAddress.TryParse(name, out _) ? name : null;
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or ArgumentException) { return null; }
    }
}
