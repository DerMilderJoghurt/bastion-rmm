using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Bastion.Sensors.Network;

/// <summary>Leitungsqualität: Antwortzeit, Schwankung und Verlust über viele Pings. Ist die Leitung schlecht, verfolgt er gleich den Weg zum Ziel.</summary>
public sealed class LineSensor : ISensor
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);
    private const int MostHops = 30, Silent = 5;

    public async Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct)
    {
        var (host, count, timeout) = (input.Text("address"), (int)input.Number("count", 20), (int)input.Number("timeout", 1000));
        if (await Net.ResolveAsync(host, ct) is not { } address) return new($"Der Name {host} ließ sich nicht auflösen", new Dictionary<string, double> { ["loss"] = 100 }, SensorStatus.Error);
        List<double> times = [];
        using var ping = new Ping();
        for (var i = 0; i < count; i++)
        {
            if (i > 0) await Task.Delay(Pause, ct);
            var clock = Stopwatch.StartNew();
            try
            {
                var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(timeout), cancellationToken: ct);
                if (reply.Status == IPStatus.Success) times.Add(clock.Elapsed.TotalMilliseconds is var measured && measured < reply.RoundtripTime ? reply.RoundtripTime : Math.Min(measured, reply.RoundtripTime + 0.9));
            }
            catch (PingException ex) when (ex.InnerException is SocketException { SocketErrorCode: not (SocketError.AccessDenied or SocketError.ProtocolNotSupported) }) { }
            catch (PingException ex) { return new($"Ping geht auf diesem Gerät nicht: {(ex.InnerException ?? ex).Message}", new Dictionary<string, double>(), SensorStatus.Unknown); }
        }
        var reading = Reading(host, times, count);
        return input.On("trace") && (reading.Values["loss"] >= input.Number("traceLoss", 10) || reading.Values.GetValueOrDefault("avg") >= input.Number("traceMs", 150)) ? reading with { Detail = await TraceAsync(address, ct) } : reading;
    }

    /// <summary>Schwankung ist der mittlere Abstand zweier Antworten nacheinander.</summary>
    internal static SensorReading Reading(string host, IReadOnlyList<double> times, int sent)
    {
        if (times.Count == 0) return new($"Keine Antwort von {host}", new Dictionary<string, double> { ["loss"] = 100 }, SensorStatus.Error);
        var loss = Math.Round(100.0 * (sent - times.Count) / sent, 1);
        var jitter = times.Count < 2 ? 0 : times.Zip(times.Skip(1), (a, b) => Math.Abs(a - b)).Average();
        return new($"Ø {Net.N(times.Average())} ms, Schwankung {Net.N(jitter)} ms, Verlust {Net.N(loss)} %",
            new Dictionary<string, double> { ["avg"] = Math.Round(times.Average(), 2), ["jitter"] = Math.Round(jitter, 2), ["loss"] = loss, ["max"] = Math.Round(times.Max(), 2) });
    }

    private static async Task<string?> TraceAsync(IPAddress address, CancellationToken ct)
    {
        var text = new StringBuilder();
        using var ping = new Ping();
        for (int hop = 1, silent = 0; hop <= MostHops && silent < Silent; hop++)
        {
            var clock = Stopwatch.StartNew();
            PingReply reply;
            try { reply = await ping.SendPingAsync(address, TimeSpan.FromSeconds(1), new byte[32], new PingOptions(hop, true), ct); }
            catch (PingException) { break; }
            if (reply.Status is not (IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded or IPStatus.DestinationHostUnreachable or IPStatus.DestinationNetworkUnreachable)) { silent++; text.Append(hop).Append("  *\n"); continue; }
            silent = 0;
            text.Append(hop).Append("  ").Append(reply.Address).Append("  ").Append(Net.N(clock.Elapsed.TotalMilliseconds)).Append(" ms\n");
            if (reply.Status == IPStatus.Success) break;
        }
        return text.ToString().Trim() is { Length: > 0 } way ? way : null;
    }
}

/// <summary>Kleinigkeiten, die alle Sensoren hier brauchen.</summary>
internal static class Net
{
    private static readonly NumberFormatInfo Numbers = new() { NumberDecimalSeparator = "," };
    public static string N(double value) => value.ToString("0.0", Numbers);
    public static string Place(string host, int port) => host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
    public static SensorReading Bad(string message, IReadOnlyDictionary<string, double>? values = null) => new(message, values ?? new Dictionary<string, double>(), SensorStatus.Error);

    /// <summary>IPv4 zuerst, wie es auch das Programm ping meist hält.</summary>
    public static async Task<IPAddress?> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var address)) return address;
        try { return await Dns.GetHostAddressesAsync(host, ct) is var found ? found.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? found.FirstOrDefault() : null; }
        catch (SocketException) { return null; }
    }

    /// <summary>Häufige Fehler auf Deutsch, sonst wäre der Text je System ein anderer.</summary>
    public static string Problem(Exception ex) => ex switch
    {
        OperationCanceledException => "Zeit abgelaufen",
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => "Verbindung abgelehnt",
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => "der Name ließ sich nicht auflösen",
        SocketException { SocketErrorCode: SocketError.HostUnreachable or SocketError.NetworkUnreachable } => "nicht erreichbar",
        SocketException { SocketErrorCode: SocketError.TimedOut } => "Zeit abgelaufen",
        SocketException { SocketErrorCode: SocketError.ConnectionReset } => "Verbindung abgebrochen",
        { InnerException: { } inner } => Problem(inner),
        _ => ex.Message,
    };
}
