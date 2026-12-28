using System.Net;
using System.Net.Sockets;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>Empfängt NetFlow und IPFIX von Routern (ab 0.87.0).</summary>
public sealed class FlowCollector(ILogger<FlowCollector> logger, IHostApplicationLifetime lifetime) : PacketCollector("NetFlow", port => port >= 1024, logger, lifetime);

/// <summary>Empfängt Meldungen, die Geräte von sich aus schicken (SNMP-Traps, ab 0.105.0).</summary>
public sealed class TrapCollector(ILogger<TrapCollector> logger, IHostApplicationLifetime lifetime) : PacketCollector("SNMP-Meldungen", port => port == FlowLimits.TrapPort || port >= 1024, logger, lifetime)
{
    protected override string Taken(int port) => $"UDP-Port {port} ist an diesem Gerät schon belegt{(OperatingSystem.IsWindows() ? ", oft vom Windows-Dienst „SNMP-Trap“. Beende ihn, wenn ihn dort niemand braucht" : "")}.";
}

/// <summary>
/// Hebt UDP-Pakete auf, bis der Server sie abholt. Er lauscht nur, solange der Server fragt, und nimmt nur Pakete von den Absendern an, die der Server nennt.
/// Unter Windows öffnet er dafür den Port in der Firewall und schließt ihn wieder.
/// </summary>
public abstract class PacketCollector(string what, Func<int, bool> allowed, ILogger logger, IHostApplicationLifetime lifetime)
{
    private string Rule => "Bastion RMM " + what;
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _one = new(1);
    private readonly Lock _lock = new();
    private List<FlowPacket> _packets = [];
    /// <summary>Adresse und die Absender, die der Server dafür genannt hat. Zwei Namen können dieselbe Adresse haben.</summary>
    private Dictionary<IPAddress, List<string>> _sources = [];
    private readonly Dictionary<string, IPAddress[]> _names = new(StringComparer.OrdinalIgnoreCase);
    private long _dropped;
    private int _bytes, _port;
    private UdpClient? _socket;
    private DateTimeOffset _asked;

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!int.TryParse(args.GetValueOrDefault("port"), out var port) || port > 65535 || !allowed(port)) return new(false, "Ungültiger Auftrag.");
        var given = (args.GetValueOrDefault("sources") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        await _one.WaitAsync();
        try
        {
            Dictionary<IPAddress, List<string>> sources = [];
            foreach (var (name, ips) in await Task.WhenAll(given.Select(async s => (s, await FindAsync(s)))))
            {
                if (!IPAddress.TryParse(name, out _)) _names[name] = ips;
                foreach (var ip in ips) if (sources.TryGetValue(ip, out var known)) known.Add(name); else sources[ip] = [name];
            }
            string? error = null;
            _asked = DateTimeOffset.UtcNow;
            lock (_lock) _sources = sources;
            if (_socket is not null && (_port != port || given.Count == 0)) await StopAsync();
            if (_socket is null && given.Count > 0) error = await StartAsync(port);
            List<FlowPacket> packets;
            long dropped;
            lock (_lock) (packets, _packets, dropped, _dropped, _bytes) = (_packets, [], _dropped, 0, 0);
            return new(error is null, error ?? "", Zipped.Pack(new FlowAnswer(packets, dropped, error)));
        }
        finally { _one.Release(); }
    }

    /// <summary>Lässt sich ein Name gerade nicht auflösen, gilt die Adresse vom letzten Mal.</summary>
    private async Task<IPAddress[]> FindAsync(string source)
    {
        if (IPAddress.TryParse(source, out var ip)) return [ip];
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return await Dns.GetHostAddressesAsync(source, AddressFamily.InterNetwork, limit.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            if (_names.TryGetValue(source, out var known)) return known;
            logger.LogWarning("{What}: {Source} lässt sich nicht auflösen", what, source);
            return [];
        }
    }

    protected virtual string Taken(int port) => $"UDP-Port {port} ist an diesem Gerät schon belegt.";

    private async Task<string?> StartAsync(int port)
    {
        try { _socket = new UdpClient(new IPEndPoint(IPAddress.Any, port)); }
        catch (SocketException ex) { return ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? Taken(port) : $"UDP-Port {port} lässt sich nicht öffnen."; }
        _port = port;
        _socket.Client.ReceiveBufferSize = 1 << 20;
        // Ohne das beendet Windows den Empfang, wenn irgendwohin ein Paket nicht zugestellt werden konnte.
        if (OperatingSystem.IsWindows()) _socket.Client.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
        await FirewallAsync(open: true);
        _ = Task.Run(() => ReceiveAsync(_socket));
        _ = Task.Run(() => WatchAsync(_socket));
        logger.LogInformation("{What}: empfange an UDP-Port {Port}", what, port);
        return null;
    }

    private async Task StopAsync()
    {
        if (_socket is not { } socket) return;
        _socket = null;
        socket.Dispose();
        await FirewallAsync(open: false);
        logger.LogInformation("{What}: Empfang beendet", what);
    }

    private async Task ReceiveAsync(UdpClient socket)
    {
        while (true)
        {
            UdpReceiveResult packet;
            try { packet = await socket.ReceiveAsync(); }
            catch (SocketException) { if (_socket != socket) return; await Task.Delay(100); continue; }
            catch (ObjectDisposedException) { return; }
            lock (_lock)
            {
                if (!_sources.TryGetValue(packet.RemoteEndPoint.Address, out var names)) continue;
                if (_bytes + packet.Buffer.Length > FlowLimits.MaxBytes / 2) { _dropped++; continue; }
                _bytes += packet.Buffer.Length * names.Count;
                foreach (var name in names) _packets.Add(new(name, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Convert.ToBase64String(packet.Buffer)));
            }
        }
    }

    private async Task WatchAsync(UdpClient socket)
    {
        try { while (_socket == socket && DateTimeOffset.UtcNow - _asked < Idle) await Task.Delay(TimeSpan.FromSeconds(20), lifetime.ApplicationStopping); }
        catch (OperationCanceledException) { }
        await _one.WaitAsync();
        try { if (_socket == socket) await StopAsync(); }
        finally { _one.Release(); }
    }

    private async Task FirewallAsync(bool open)
    {
        if (!OperatingSystem.IsWindows()) return;
        var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        try
        {
            // Auch vor dem Öffnen: Nach einem Absturz steht die alte Regel noch da. Gibt es keine, meldet netsh einen Fehler.
            try { await FirewallActions.RunAsync(netsh, "advfirewall", "firewall", "delete", "rule", $"name={Rule}"); } catch (Exception ex) when (ex is InvalidOperationException or IOException) { }
            if (open) await FirewallActions.RunAsync(netsh, "advfirewall", "firewall", "add", "rule", $"name={Rule}", "dir=in", "action=allow", "protocol=UDP", $"localport={_port}");
        }
        catch (Exception ex) { logger.LogWarning(ex, "{What}: Regel in der Windows-Firewall nicht geändert", what); }
    }
}
