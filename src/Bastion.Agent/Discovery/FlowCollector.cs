using System.Net;
using System.Net.Sockets;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Discovery;

/// <summary>
/// Empfängt NetFlow und IPFIX von Routern (ab 0.87.0) und hebt die Pakete auf, bis der Server sie abholt. Er lauscht nur, solange der Server fragt,
/// und nimmt nur Pakete von den Routern an, die der Server nennt. Unter Windows öffnet er dafür den Port in der Firewall und schließt ihn wieder.
/// </summary>
public sealed class FlowCollector(ILogger<FlowCollector> logger, IHostApplicationLifetime lifetime)
{
    private const string Rule = "Bastion RMM NetFlow";
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _one = new(1);
    private readonly Lock _lock = new();
    private List<FlowPacket> _packets = [];
    private HashSet<IPAddress> _sources = [];
    private long _dropped;
    private int _bytes, _port;
    private UdpClient? _socket;
    private DateTimeOffset _asked;

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!int.TryParse(args.GetValueOrDefault("port"), out var port) || port is < 1024 or > 65535) return new(false, "Ungültiger Auftrag.");
        var sources = (args.GetValueOrDefault("sources") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => IPAddress.TryParse(s, out var ip) ? ip : null).OfType<IPAddress>().ToHashSet();
        await _one.WaitAsync();
        try
        {
            string? error = null;
            _asked = DateTimeOffset.UtcNow;
            lock (_lock) _sources = sources;
            if (_socket is not null && (_port != port || sources.Count == 0)) await StopAsync();
            if (_socket is null && sources.Count > 0) error = await StartAsync(port);
            List<FlowPacket> packets;
            long dropped;
            lock (_lock) (packets, _packets, dropped, _dropped, _bytes) = (_packets, [], _dropped, 0, 0);
            return new(error is null, error ?? "", Zipped.Pack(new FlowAnswer(packets, dropped, error)));
        }
        finally { _one.Release(); }
    }

    private async Task<string?> StartAsync(int port)
    {
        try { _socket = new UdpClient(new IPEndPoint(IPAddress.Any, port)); }
        catch (SocketException ex) { return ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? $"UDP-Port {port} ist an diesem Gerät schon belegt." : $"UDP-Port {port} lässt sich nicht öffnen."; }
        _port = port;
        _socket.Client.ReceiveBufferSize = 1 << 20;
        // Ohne das beendet Windows den Empfang, wenn irgendwohin ein Paket nicht zugestellt werden konnte.
        if (OperatingSystem.IsWindows()) _socket.Client.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
        await FirewallAsync(open: true);
        _ = Task.Run(() => ReceiveAsync(_socket));
        _ = Task.Run(() => WatchAsync(_socket));
        logger.LogInformation("NetFlow: empfange an UDP-Port {Port}", port);
        return null;
    }

    private async Task StopAsync()
    {
        if (_socket is not { } socket) return;
        _socket = null;
        socket.Dispose();
        await FirewallAsync(open: false);
        logger.LogInformation("NetFlow: Empfang beendet");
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
                if (!_sources.Contains(packet.RemoteEndPoint.Address)) continue;
                if (_bytes + packet.Buffer.Length > FlowLimits.MaxBytes / 2) { _dropped++; continue; }
                _bytes += packet.Buffer.Length;
                _packets.Add(new(packet.RemoteEndPoint.Address.ToString(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Convert.ToBase64String(packet.Buffer)));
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
        catch (Exception ex) { logger.LogWarning(ex, "NetFlow: Regel in der Windows-Firewall nicht geändert"); }
    }
}
