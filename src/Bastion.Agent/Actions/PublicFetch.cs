using System.Net;
using System.Net.Sockets;

namespace Bastion.Agent.Actions;

/// <summary>
/// Abruf von Adressen aus dem Internet, auch solchen, die eine fremde App vorgibt (ab 0.67.0): nur https, nur öffentliche
/// Adressen, feste Grenze für Größe und Zeit, Weiterleitungen nur auf https.
/// </summary>
internal sealed class PublicFetch : IDisposable
{
    private const int MaxRedirects = 4;
    private readonly HttpClient _http;

    public PublicFetch()
        => _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10), ConnectCallback = ConnectAsync,
        })
        { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Nur https auf dem üblichen Port, ohne Zugangsdaten in der Adresse und nicht direkt auf eine IP-Adresse.</summary>
    internal static bool Allowed(Uri? uri)
        => uri is { IsAbsoluteUri: true, Scheme: "https", Port: 443, UserInfo: "" } && uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.');

    /// <summary>Lädt den Inhalt; wirft HttpRequestException, wenn er zu groß ist, nicht erlaubt ist oder der Server ablehnt.</summary>
    public async Task<byte[]> GetAsync(string url, int maxBytes, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var uri = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!Allowed(uri)) throw new HttpRequestException("Die Adresse ist nicht erlaubt.");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Bastion-Agent");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next) { uri = new Uri(uri!, next); continue; }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > maxBytes) throw new HttpRequestException("Die Antwort ist zu groß.");
            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var data = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buffer, cts.Token)) > 0)
            {
                if (data.Length + n > maxBytes) throw new HttpRequestException("Die Antwort ist zu groß.");
                data.Write(buffer, 0, n);
            }
            return data.ToArray();
        }
        throw new HttpRequestException("Zu viele Weiterleitungen.");
    }

    /// <summary>Löst den Namen selbst auf und verbindet nur zu öffentlichen Adressen, damit eine App nicht ins eigene Netz zeigen kann.</summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = (await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct)).Where(IsPublic).ToArray();
        if (addresses.Length == 0) throw new HttpRequestException("Die Adresse zeigt nicht ins Internet.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return (address.GetAddressBytes()[0] & 0xE0) == 0x20; // 2000::/3
        var b = address.GetAddressBytes();
        return b[0] switch
        {
            0 or 10 or 127 or >= 224 => false,
            100 => b[1] is < 64 or > 127,
            169 => b[1] != 254,
            172 => b[1] is < 16 or > 31,
            192 => b[1] != 168,
            _ => true,
        };
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Versionsnummern vergleichen, wie Programme sie schreiben: „1.2.3“, „24.08“, „1.2 (345)“.</summary>
internal static class LooseVersion
{
    /// <summary>true, wenn candidate sicher neuer ist. Lässt sich eine der beiden nicht lesen, gilt sie nicht als neuer.</summary>
    public static bool IsNewer(string? candidate, string? installed) => Parts(candidate) is { } a && Parts(installed) is { } b && Compare(a, b) > 0;

    /// <summary>Lassen sich beide Versionen lesen, also auch „aktuell“ sicher sagen?</summary>
    public static bool Comparable(string? a, string? b) => Parts(a) is not null && Parts(b) is not null;

    private static int Compare(long[] a, long[] b)
    {
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var c = (i < a.Length ? a[i] : 0).CompareTo(i < b.Length ? b[i] : 0);
            if (c != 0) return c;
        }
        return 0;
    }

    /// <summary>Nur reine Zahlenversionen, ein „v“ davor ist erlaubt. „1.2b3“ ergibt null, ein falscher Treffer wäre schlimmer als keiner.</summary>
    private static long[]? Parts(string? version)
    {
        var text = version?.Trim().TrimStart('v', 'V').Split(' ')[0];
        if (string.IsNullOrEmpty(text)) return null;
        var parts = text.Split('.', '-', '_');
        var numbers = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!long.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out numbers[i])) return null;
        return numbers;
    }
}
