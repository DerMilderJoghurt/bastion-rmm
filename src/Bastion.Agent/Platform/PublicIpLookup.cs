using System.Net;
using System.Net.Sockets;

namespace Bastion.Agent.Platform;

/// <summary>
/// Öffentliche IPv4-Adresse des Anschlusses (ab 0.50.0). Der Server fragt nur danach, wenn er selbst keine sieht, weil das
/// Gerät im selben Netz steht. Die Dienste antworten mit nichts als der Adresse und erfahren auch nicht mehr als sie.
/// </summary>
public sealed class PublicIpLookup(ILogger<PublicIpLookup> logger)
{
    /// <summary>Der Reihe nach, bis einer antwortet.</summary>
    internal static readonly string[] Services = ["https://ident.me/", "https://api.ipify.org/", "https://icanhazip.com/"];
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(10), PerService = TimeSpan.FromSeconds(6);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private (string Ip, DateTime At)? _last;

    public async Task<string?> FindAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_last is { } last && DateTime.UtcNow - last.At < Keep) return last.Ip;
            using var handler = new SocketsHttpHandler { ConnectCallback = ConnectV4Async, AllowAutoRedirect = false };
            using var http = new HttpClient(handler) { MaxResponseContentBufferSize = 1024 };
            var ip = await FindAsync(http, Services, ct);
            if (ip is null) logger.LogInformation("Öffentliche IP nicht ermittelt, kein Dienst hat geantwortet"); // kein Problem des Agents
            else _last = (ip, DateTime.UtcNow);
            return ip;
        }
        finally { _gate.Release(); }
    }

    internal static async Task<string?> FindAsync(HttpClient http, IEnumerable<string> services, CancellationToken ct)
    {
        foreach (var service in services)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(PerService);
            try
            {
                if (Parse(await http.GetStringAsync(service, limit.Token)) is { } ip) return ip;
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        return null;
    }

    /// <summary>Nur eine vollständige IPv4-Adresse, keine Fehlerseite und keine Kurzform wie „1“.</summary>
    internal static string? Parse(string answer)
        => IPAddress.TryParse(answer.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() == answer.Trim() ? ip.ToString() : null;

    private static async ValueTask<Stream> ConnectV4Async(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }
}
