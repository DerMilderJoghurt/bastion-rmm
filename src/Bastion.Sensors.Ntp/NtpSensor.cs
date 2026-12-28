using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Bastion.Sensors.Ntp;

/// <summary>
/// Fragt einen Zeitserver über NTP und vergleicht die Uhr des Geräts mit ihm. Er liest nur, die Uhr stellt er nie. Ohne brauchbare Antwort ist es keine
/// Messung („Unbekannt“), denn über die Uhr sagt das nichts. Dasselbe in Go: unix/checks/ntp.go.
/// </summary>
public sealed class NtpSensor : ISensor
{
    private const int Tries = 3; // UDP darf verloren gehen
    private const int Size = 48;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);
    private static readonly NumberFormatInfo Numbers = new() { NumberDecimalSeparator = "," };

    public Task<SensorReading> MeasureAsync(SensorInput input, CancellationToken ct) => MeasureAsync(input, 123, ct);

    internal static async Task<SensorReading> MeasureAsync(SensorInput input, int port, CancellationToken ct)
    {
        var (server, timeout) = (input.Text("address"), (int)input.Number("timeout", 3000));
        var addresses = await ResolveAsync(server, ct);
        if (addresses.Count == 0) return Unclear($"Der Name {server} ließ sich nicht auflösen");
        for (var i = 0; i < Tries; i++)
        {
            if (i > 0) await Task.Delay(Pause, ct);
            // Hinter einem Namen stehen oft mehrere Server, dann ist beim nächsten Versuch der nächste dran.
            if (await AskAsync(server, new IPEndPoint(addresses[i % addresses.Count], port), timeout, ct) is { } reading) return reading;
        }
        return Unclear($"Der Zeitserver {server} antwortet nicht");
    }

    private static async Task<SensorReading?> AskAsync(string server, IPEndPoint to, int timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using var udp = new UdpClient(to.AddressFamily);
            udp.Connect(to);
            var question = new byte[Size];
            question[0] = 0x23; // Version 4, Anfrage eines Clients
            // Statt der eigenen Uhrzeit eine Zufallszahl: Der Server schickt sie zurück, und nur daran ist seine Antwort zu erkennen.
            var number = RandomNumberGenerator.GetBytes(8);
            number.CopyTo(question, 40);
            // Die Dauer kommt von der Stoppuhr, damit ein Stellen der Uhr mitten in der Messung nicht stört.
            var (sent, clock) = (DateTime.UtcNow, Stopwatch.StartNew());
            await udp.SendAsync(question, limit.Token);
            while (true)
            {
                var data = (await udp.ReceiveAsync(limit.Token)).Buffer;
                if (Judge(server, data, number, sent, clock.Elapsed) is { } reading) return reading;
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>null = keine Antwort auf diese Frage.</summary>
    /// <param name="sent">Uhr des Geräts beim Abschicken, in UTC.</param>
    /// <param name="took">So lange kam danach die Antwort.</param>
    internal static SensorReading? Judge(string server, ReadOnlySpan<byte> data, ReadOnlySpan<byte> number, DateTime sent, TimeSpan took)
    {
        if (data.Length < Size || (data[0] & 7) != 4 || !data.Slice(24, 8).SequenceEqual(number)) return null;
        var stratum = data[1];
        if (stratum == 0 && (data.Slice(12, 4).SequenceEqual("DENY"u8) || data.Slice(12, 4).SequenceEqual("RSTR"u8) || data.Slice(12, 4).SequenceEqual("RATE"u8))) return Unclear($"Der Zeitserver {server} lehnt die Anfrage ab");
        if (data[0] >> 6 == 3 || stratum is 0 or > 15 || data.Slice(40, 8).IndexOfAnyExcept((byte)0) < 0) return Unclear($"Der Zeitserver {server} hat selbst keine verlässliche Zeit");

        var (received, answered) = (Time(data[32..]), Time(data[40..]));
        var ahead = -((received - sent) + (answered - sent - took)) / 2; // der Weg hin und zurück gilt als gleich lang
        var delay = Math.Max(0, (took - (answered - received)).TotalMilliseconds);
        var amount = Amount(ahead.Duration());
        return new(amount == "0 ms" ? $"Uhr geht genau, verglichen mit {server}" : $"Uhr geht {amount} {(ahead > TimeSpan.Zero ? "vor" : "nach")}, verglichen mit {server}",
            new Dictionary<string, double> { ["offset"] = Math.Round(ahead.Duration().TotalSeconds, 3), ["delay"] = Math.Round(delay, 2), ["stratum"] = stratum });
    }

    /// <summary>Sekunden seit 1900 mit 32 Bit, danach ebenso viel für den Bruchteil. 2036 fängt die Zählung von vorn an: Kleine Zahlen gehören schon zur nächsten Runde.</summary>
    private static DateTime Time(ReadOnlySpan<byte> data)
    {
        long seconds = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (seconds < 0x80000000) seconds += 1L << 32;
        var part = (long)(((ulong)BinaryPrimitives.ReadUInt32BigEndian(data[4..]) * TimeSpan.TicksPerSecond) >> 32);
        return new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(seconds * TimeSpan.TicksPerSecond + part);
    }

    private static string Amount(TimeSpan t)
    {
        static string One(double value) => Math.Round(value, 1).ToString("0.0", Numbers);
        return t.TotalSeconds < 1 ? $"{Math.Round(t.TotalMilliseconds).ToString("0", Numbers)} ms" : t.TotalSeconds < 120 ? $"{One(t.TotalSeconds)} s" : t.TotalMinutes < 120 ? $"{One(t.TotalMinutes)} min"
            : t.TotalHours < 48 ? $"{One(t.TotalHours)} h" : $"{One(t.TotalDays)} d";
    }

    private static SensorReading Unclear(string message) => new(message, new Dictionary<string, double>(), SensorStatus.Unknown);

    /// <summary>IPv4 zuerst, wie bei den anderen Sensoren.</summary>
    private static async Task<List<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var address)) return [address];
        try { return [.. (await Dns.GetHostAddressesAsync(host, ct)).OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork)]; }
        catch (SocketException) { return []; }
    }
}
