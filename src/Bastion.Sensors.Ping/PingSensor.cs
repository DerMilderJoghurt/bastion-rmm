using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Bastion.Sensors.Ping;

/// <summary>Schickt ein paar Pings an eine Adresse und misst Antwortzeit und Paketverlust.</summary>
public sealed class PingSensor : ISensor
{
    private static readonly NumberFormatInfo Numbers = new() { NumberDecimalSeparator = "," };
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    public async Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct)
    {
        var (host, count, timeout) = (input.Text("address"), (int)input.Number("count", 4), (int)input.Number("timeout", 1000));
        if (!IPAddress.TryParse(host, out var address))
        {
            // Ein nicht auflösbarer Name ist für den, der die Adresse braucht, dasselbe wie keine Antwort.
            try { address = Choose(await Dns.GetHostAddressesAsync(host, ct)); }
            catch (SocketException) { }
            if (address is null) return Lost($"Der Name {host} ließ sich nicht auflösen");
        }

        var times = new List<double>();
        using var ping = new System.Net.NetworkInformation.Ping();
        for (var i = 0; i < count; i++)
        {
            if (i > 0) await Task.Delay(Pause, ct);
            var clock = Stopwatch.StartNew();
            PingReply reply;
            try { reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(timeout), cancellationToken: ct); }
            // „Netz nicht erreichbar“ und Ähnliches kommt als Ausnahme und heißt auch nur: keine Antwort. Fehlt die Berechtigung, ist es keine Messung.
            catch (PingException ex) when (ex.InnerException is SocketException { SocketErrorCode: not (SocketError.AccessDenied or SocketError.ProtocolNotSupported) }) { continue; }
            catch (PingException ex) { return new($"Ping geht auf diesem Gerät nicht: {(ex.InnerException ?? ex).Message}", new Dictionary<string, double>(), SensorStatus.Unknown); }
            if (reply.Status == IPStatus.Success) times.Add(Precise(reply.RoundtripTime, clock.Elapsed.TotalMilliseconds));
        }

        if (times.Count == 0) return Lost($"Keine Antwort von {host}");
        var loss = 100.0 * (count - times.Count) / count;
        return new($"{times.Count}/{count} Antworten, Ø {times.Average().ToString("0.0", Numbers)} ms",
            new Dictionary<string, double> { ["avg"] = Math.Round(times.Average(), 2), ["max"] = Math.Round(times.Max(), 2), ["min"] = Math.Round(times.Min(), 2), ["loss"] = Math.Round(loss, 1) });
    }

    private static SensorReading Lost(string message) => new(message, new Dictionary<string, double> { ["loss"] = 100 }, SensorStatus.Error);

    /// <summary>IPv4 zuerst, wie es auch das Programm ping meist hält.</summary>
    internal static IPAddress? Choose(IPAddress[] found) => found.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? found.FirstOrDefault();

    /// <summary>.NET meldet nur ganze Millisekunden. Die Nachkommastelle kommt von der eigenen Uhr, die etwas Mehraufwand mitmisst und deshalb nie darüber hinaus darf.</summary>
    internal static double Precise(long whole, double measured) => measured < whole ? whole : Math.Min(measured, whole + 0.9);
}
