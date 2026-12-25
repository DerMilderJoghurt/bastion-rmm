using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// SSH, RDP und VPN: öffnet im Auftrag des Technikers TCP- und UDP-Verbindungen zum Gerät selbst oder in seine Netze
/// und reicht die Daten durch. Welche Ziele erlaubt sind, legt allein der Server über <see cref="NetScope"/> fest.
/// </summary>
public sealed class NetChannel(ChannelSocket socket, NetScope scope, ILogger<NetChannel> logger)
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10), UdpIdle = TimeSpan.FromMinutes(2);
    private const int MaxPings = 64;

    private readonly ConcurrentDictionary<uint, Flow> _flows = new();
    private int _pings;

    /// <summary>Eine Verbindung. Der Techniker-PC darf höchstens ein Fenster voraus senden, die Warteschlange bleibt dadurch klein.</summary>
    private sealed class Flow(CancellationTokenSource cts)
    {
        public CancellationTokenSource Cts { get; } = cts;
        public Channel<byte[]?> Inbox { get; } = Channel.CreateUnbounded<byte[]?>(new() { SingleReader = true });
        private long _queued;
        public bool Enqueue(byte[] data)
        {
            if (Interlocked.Add(ref _queued, data.Length) > RemoteNetProtocol.Window + 256 * 1024) return false;
            return Inbox.Writer.TryWrite(data);
        }
        public void Dequeued(int bytes) => Interlocked.Add(ref _queued, -bytes);

        private readonly object _gate = new();
        private long _credit = RemoteNetProtocol.Window;
        private TaskCompletionSource? _waiting;
        public void AddCredit(uint bytes)
        {
            lock (_gate) { _credit = Math.Min(_credit + bytes, RemoteNetProtocol.Window); _waiting?.TrySetResult(); _waiting = null; }
        }
        /// <summary>Wartet, bis der PC wieder Daten annimmt, und liefert, wie viel er nimmt.</summary>
        public async ValueTask<int> CreditAsync(CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (_gate)
                {
                    if (_credit > 0) return (int)Math.Min(_credit, RemoteNetProtocol.ChunkSize);
                    wait = (_waiting ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                }
                await wait.WaitAsync(ct);
            }
        }
        public void Spend(int bytes) { lock (_gate) _credit -= bytes; }
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        logger.LogInformation("Netzverbindung geöffnet ({Scope})", scope);
        try
        {
            var hello = JsonSerializer.SerializeToUtf8Bytes(new NetHello(scope.Address?.ToString(), scope.Networks.Select(n => n.ToString()).ToList(),
                scope.Dns?.Select(d => d.ToString()).ToList(), scope.Domains), JsonSerializerOptions.Web);
            await socket.SendAsync(RemoteNetProtocol.Hello, hello, session.Token, 0);
            while (await socket.ReceiveAsync(RemoteNetProtocol.ChunkSize * 4, session.Token) is { } msg)
            {
                if (msg.Length < 5) continue;
                var id = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(1));
                Handle(msg[0], id, msg.AsMemory(5), session.Token);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException or InvalidDataException) { }
        finally
        {
            session.Cancel();
            logger.LogInformation("Netzverbindung geschlossen ({Scope})", scope);
        }
    }

    private void Handle(byte type, uint id, ReadOnlyMemory<byte> body, CancellationToken ct)
    {
        switch (type)
        {
            case RemoteNetProtocol.Open when body.Length == 7:
                if (_flows.Count >= RemoteNetProtocol.MaxFlows) { _ = CloseAsync(id, "Zu viele gleichzeitige Verbindungen.", ct); break; }
                var flow = new Flow(CancellationTokenSource.CreateLinkedTokenSource(ct));
                if (!_flows.TryAdd(id, flow)) { flow.Cts.Dispose(); break; }
                _ = RunFlowAsync(id, flow, body.Span[0], new IPAddress(body.Span.Slice(1, 4)), BinaryPrimitives.ReadUInt16BigEndian(body.Span[5..]), ct);
                break;
            case RemoteNetProtocol.ClientData:
                if (_flows.TryGetValue(id, out var d) && !d.Enqueue(body.ToArray())) Cancel(d);
                break;
            case RemoteNetProtocol.ClientEof:
                if (_flows.TryGetValue(id, out var e)) e.Inbox.Writer.TryWrite(null);
                break;
            case RemoteNetProtocol.ClientClose:
                if (_flows.TryGetValue(id, out var c)) Cancel(c);
                break;
            case RemoteNetProtocol.ClientWindow when body.Length == 4:
                if (_flows.TryGetValue(id, out var w)) w.AddCredit(BinaryPrimitives.ReadUInt32LittleEndian(body.Span));
                break;
            case RemoteNetProtocol.Ping when body.Length == 4:
                _ = PingAsync(id, new IPAddress(body.Span), ct);
                break;
        }
    }

    private static void Cancel(Flow flow)
    {
        try { flow.Cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task CloseAsync(uint id, string? reason, CancellationToken ct)
    {
        try { await socket.SendAsync(RemoteNetProtocol.AgentClose, Encoding.UTF8.GetBytes(reason ?? ""), ct, id); }
        catch (Exception) { }
    }

    private async Task RunFlowAsync(uint id, Flow flow, byte protocol, IPAddress address, int port, CancellationToken session)
    {
        string? reason = null;
        try
        {
            var targets = scope.Targets(address, port, protocol);
            if (targets.Count == 0) { reason = "Dieses Ziel ist über diese Verbindung nicht erlaubt."; return; }
            using var target = await ConnectAsync(protocol, targets, port, flow.Cts.Token);
            await socket.SendAsync(RemoteNetProtocol.Opened, ReadOnlyMemory<byte>.Empty, flow.Cts.Token, id);
            if (protocol == RemoteNetProtocol.Udp) await PumpUdpAsync(id, flow, target);
            else await PumpTcpAsync(id, flow, target);
        }
        catch (SocketException ex) { reason = Explain(ex); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { reason = ex.Message; }
        finally
        {
            _flows.TryRemove(id, out _);
            await CloseAsync(id, reason, session);
            flow.Cts.Cancel();
            flow.Cts.Dispose();
        }
    }

    private static string Explain(SocketException ex) => ex.SocketErrorCode switch
    {
        SocketError.ConnectionRefused => "Der Port ist geschlossen.",
        SocketError.TimedOut => "Das Ziel antwortet nicht.",
        SocketError.HostUnreachable or SocketError.NetworkUnreachable => "Das Ziel ist nicht erreichbar.",
        _ => ex.Message,
    };

    /// <summary>Beim Gerät selbst gibt es zwei Adressen: Manche Dienste lauschen nur auf der LAN-Adresse, andere nur auf 127.0.0.1.</summary>
    private static async Task<Socket> ConnectAsync(byte protocol, IReadOnlyList<IPAddress> targets, int port, CancellationToken ct)
    {
        for (var i = 0; ; i++)
        {
            var s = protocol == RemoteNetProtocol.Udp
                ? new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
                : new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(ConnectTimeout);
            try
            {
                await s.ConnectAsync(targets[i], port, limit.Token);
                return s;
            }
            catch (SocketException) when (i + 1 < targets.Count) { s.Dispose(); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { s.Dispose(); throw new SocketException((int)SocketError.TimedOut); }
            catch { s.Dispose(); throw; }
        }
    }

    private async Task PumpTcpAsync(uint id, Flow flow, Socket target)
    {
        var ct = flow.Cts.Token;
        async Task ToTarget()
        {
            uint unreported = 0;
            await foreach (var data in flow.Inbox.Reader.ReadAllAsync(ct))
            {
                if (data is null) { target.Shutdown(SocketShutdown.Send); return; }
                for (var sent = 0; sent < data.Length;) sent += await target.SendAsync(data.AsMemory(sent), ct);
                flow.Dequeued(data.Length);
                unreported += (uint)data.Length;
                if (unreported < RemoteNetProtocol.Window / 4) continue;
                var grant = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(grant, unreported);
                unreported = 0;
                await socket.SendAsync(RemoteNetProtocol.AgentWindow, grant, ct, id);
            }
        }
        async Task ToClient()
        {
            var buffer = new byte[RemoteNetProtocol.ChunkSize];
            while (true)
            {
                var room = await flow.CreditAsync(ct);
                var n = await target.ReceiveAsync(buffer.AsMemory(0, room), ct);
                if (n == 0) { await socket.SendAsync(RemoteNetProtocol.AgentEof, ReadOnlyMemory<byte>.Empty, ct, id); return; }
                flow.Spend(n);
                await socket.SendAsync(RemoteNetProtocol.AgentData, buffer.AsMemory(0, n), ct, id);
            }
        }
        await BothAsync(flow, ToTarget(), ToClient());
    }

    private async Task PumpUdpAsync(uint id, Flow flow, Socket target)
    {
        var ct = flow.Cts.Token;
        flow.Cts.CancelAfter(UdpIdle);
        async Task ToTarget()
        {
            await foreach (var data in flow.Inbox.Reader.ReadAllAsync(ct))
            {
                if (data is null) return;
                flow.Dequeued(data.Length);
                flow.Cts.CancelAfter(UdpIdle);
                try { await target.SendAsync(data, ct); } catch (SocketException) { /* Port zu: wie bei UDP üblich still */ }
            }
        }
        async Task ToClient()
        {
            var buffer = new byte[64 * 1024];
            while (true)
            {
                int n;
                try { n = await target.ReceiveAsync(buffer, ct); }
                catch (SocketException) { await Task.Delay(50, ct); continue; }
                flow.Cts.CancelAfter(UdpIdle);
                await socket.SendAsync(RemoteNetProtocol.AgentData, buffer.AsMemory(0, n), ct, id);
            }
        }
        await BothAsync(flow, ToTarget(), ToClient());
    }

    /// <summary>Endet eine Richtung mit Fehler, endet die ganze Verbindung; ein normales Ende lässt die andere weiterlaufen.</summary>
    private static async Task BothAsync(Flow flow, Task a, Task b)
    {
        var first = await Task.WhenAny(a, b);
        if (!first.IsCompletedSuccessfully) Cancel(flow);
        try { await Task.WhenAll(a, b); }
        catch (Exception) when (first.IsFaulted) { await first; }
    }

    private async Task PingAsync(uint id, IPAddress address, CancellationToken ct)
    {
        if (Interlocked.Increment(ref _pings) > MaxPings) { Interlocked.Decrement(ref _pings); return; }
        try
        {
            if (scope.Targets(address, 0, 0) is not [var target, ..]) return;
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(target, TimeSpan.FromSeconds(4), cancellationToken: ct);
            if (reply.Status == IPStatus.Success) await socket.SendAsync(RemoteNetProtocol.Pong, ReadOnlyMemory<byte>.Empty, ct, id);
        }
        catch (Exception ex) when (ex is PingException or OperationCanceledException or System.Net.WebSockets.WebSocketException or PlatformNotSupportedException) { }
        finally { Interlocked.Decrement(ref _pings); }
    }
}

/// <summary>Was eine Netzverbindung erreichen darf: einen Port des Geräts, das ganze Gerät, auch seine Netze oder einen Port eines Geräts darin.</summary>
/// <param name="Port">Nur dieser TCP-Port; null = alle.</param>
/// <param name="Host">Statt des Geräts selbst ein anderes in seinem Netz.</param>
/// <param name="Dns">Am Gerät eingetragene DNS-Server. Sie sind auf Port 53 erreichbar, auch wenn sie außerhalb der Netze stehen.</param>
public sealed record NetScope(IPAddress? Address, IReadOnlyList<NetPrefix> Networks, int? Port, IPAddress? Host = null,
    IReadOnlyList<IPAddress>? Dns = null, IReadOnlyList<string>? Domains = null)
{
    private const int DnsPort = 53;

    public static NetScope? Parse(string? option) => Parse(option, LocalNetwork.Read);

    internal static NetScope? Parse(string? option, Func<LocalNetwork> read)
    {
        static int? PortOf(string text) => int.TryParse(text, System.Globalization.NumberStyles.None, null, out var p) && p is > 0 and <= 65535 ? p : null;
        if (option is null) return null;
        if (option.StartsWith(RemoteNetProtocol.ScopePort, StringComparison.Ordinal))
            return PortOf(option[RemoteNetProtocol.ScopePort.Length..]) is { } port ? new(read().Address, [], port) : null;
        if (option.StartsWith(RemoteNetProtocol.ScopeHost, StringComparison.Ordinal))
        {
            if (option[RemoteNetProtocol.ScopeHost.Length..].Split(':') is not [var ip, var number, .. var more] || more.Length > 1 || PortOf(number) is not { } port
                || !IPAddress.TryParse(ip, out var host) || host.AddressFamily != AddressFamily.InterNetwork) return null;
            var extra = more is [var text] ? ExtraNetworks.Read(text) : null;
            if (more.Length > 0 && extra is null) return null;
            return extra?.ContainsHost(host) == true || read().Networks.Any(n => n.ContainsHost(host)) ? new(host, [], port, host) : null;
        }
        if (option.StartsWith(RemoteNetProtocol.ScopeNetworks, StringComparison.Ordinal))
            return read() is var own && Chosen(option[RemoteNetProtocol.ScopeNetworks.Length..], own.Networks) is { Count: > 0 } networks
                ? new(own.Address, networks, null, Dns: own.Dns, Domains: own.Domains) : null;
        return option switch
        {
            RemoteNetProtocol.ScopeDevice => new(read().Address, [], null),
            RemoteNetProtocol.ScopeNetwork => read() is var l ? new(l.Address, l.Networks, null, Dns: l.Dns, Domains: l.Domains) : null,
            _ => null,
        };
    }

    /// <summary>Eigene Netze nur, wenn das Gerät wirklich darin hängt, eingetragene nur, wenn sie privat und nicht zu groß sind.</summary>
    internal static IReadOnlyList<NetPrefix> Chosen(string list, IReadOnlyList<NetPrefix> own)
    {
        var chosen = new List<NetPrefix>();
        foreach (var part in list.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (part[0] == RemoteNetProtocol.Own) chosen.AddRange(own.Where(n => part.Length == 1 || n.ToString() == part[1..]));
            else if (part[0] == RemoteNetProtocol.Extra && ExtraNetworks.Read(part[1..]) is { } extra) chosen.Add(extra);
        return ExtraNetworks.Combine(chosen).Take(LocalNetwork.MaxNetworks + ExtraNetworks.Max).ToList();
    }

    /// <summary>Adressen, die für ein Ziel zu versuchen sind; leer = nicht erlaubt.</summary>
    public IReadOnlyList<IPAddress> Targets(IPAddress address, int port, byte protocol)
    {
        if (Port is { } only && (port != only || protocol != RemoteNetProtocol.Tcp)) return [];
        if (Host is not null) return address.Equals(IPAddress.Any) || address.Equals(Host) ? [Host] : [];
        if (address.Equals(IPAddress.Any) || address.Equals(Address))
            return Address is null ? [IPAddress.Loopback] : [Address, IPAddress.Loopback];
        if (port == DnsPort && (protocol is RemoteNetProtocol.Tcp or RemoteNetProtocol.Udp) && Dns?.Contains(address) == true) return [address];
        return Networks.Any(n => n.ContainsHost(address)) ? [address] : [];
    }

    public override string ToString() => Host is not null ? $"{Host}, Port {Port}" : Port is { } p ? $"Port {p}" : Networks.Count > 0 ? string.Join(", ", Networks) : "nur das Gerät";
}
