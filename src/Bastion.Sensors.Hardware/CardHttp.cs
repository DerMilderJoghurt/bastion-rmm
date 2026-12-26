using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace Bastion.Sensors.Hardware;

/// <summary>Verschlüsselte Verbindung zu einer Fernwartungskarte.</summary>
internal sealed class CardHttp : IDisposable
{
    private readonly int _port;
    private readonly string _wanted;
    public HttpClient Client { get; }
    /// <summary>Fingerabdruck (SHA-256), den die Karte gezeigt hat.</summary>
    public string? Seen { get; private set; }

    /// <summary>Die Karte hat ein anderes Zertifikat gezeigt als bisher. Dann geht nichts mehr an sie, auch kein Kennwort.</summary>
    public bool Changed => _wanted.Length > 0 && Seen is not null && Seen != _wanted;

    public CardHttp(IPAddress address, int port, string certificate)
    {
        (_port, _wanted) = (port, new([.. certificate.Where(char.IsAsciiHexDigit).Select(char.ToUpperInvariant)]));
        // Fernwartungskarten weisen sich fast immer mit einem selbst ausgestellten Zertifikat aus. Deshalb merkt sich Bastion seinen Fingerabdruck, siehe CardCertificate im Server.
        Client = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15), MaxConnectionsPerServer = 1, AutomaticDecompression = DecompressionMethods.All,
            SslOptions = new SslClientAuthenticationOptions
            {
#pragma warning disable CA5397, SYSLIB0039 // iLO 3 und iDRAC 6 können oft nur TLS 1.0. Genommen wird immer das Neueste, das beide Seiten kennen.
                EnabledSslProtocols = SslProtocols.Tls | SslProtocols.Tls11 | SslProtocols.Tls12 | SslProtocols.Tls13,
#pragma warning restore CA5397, SYSLIB0039
                RemoteCertificateValidationCallback = (_, shown, _, _) => shown is not null && (Seen = Convert.ToHexString(SHA256.HashData(shown.GetRawCertData()))) is var seen && (_wanted.Length == 0 || _wanted == seen),
            },
        })
        { BaseAddress = new UriBuilder("https", address.ToString(), port).Uri, Timeout = Timeout.InfiniteTimeSpan };
        Client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        Client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Bastion");
    }

    /// <summary>Warum schon die erste Seite nicht kam.</summary>
    public CardException Explain(Exception ex)
    {
        if (Changed) return new("Die Karte zeigt ein anderes Zertifikat als bisher. Bastion meldet sich erst wieder an, wenn es im Check bestätigt ist.", certificate: Seen);
        return new(ex switch
        {
            { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } } => $"Die Karte nimmt an Port {_port} keine Verbindung an",
            { InnerException: AuthenticationException or IOException } => $"Die verschlüsselte Verbindung zu Port {_port} kam nicht zustande",
            _ => $"Die Karte antwortet an Port {_port} nicht",
        }, other: true);
    }

    public static bool Broken(Exception ex, CancellationToken ct) => ex is HttpRequestException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested;

    public void Dispose() => Client.Dispose();
}
