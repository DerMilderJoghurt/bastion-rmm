using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Services;

/// <summary>
/// Prüft das Server-Zertifikat. Ist ein Fingerabdruck konfiguriert, zählt nur dieser (Pinning),
/// sonst die normale Prüfung über die Zertifizierungsstellen des Systems.
/// </summary>
public sealed class ServerCertificateValidator(IOptions<AgentOptions> options)
{
    public bool Validate(X509Certificate? certificate, SslPolicyErrors errors)
    {
        var pinned = Normalize(options.Value.ServerCertificateThumbprint);
        if (pinned.Length == 0)
            return errors == SslPolicyErrors.None;
        if (certificate is null)
            return false;

        var actual = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(actual), System.Text.Encoding.ASCII.GetBytes(pinned));
    }

    public RemoteCertificateValidationCallback Callback => (_, cert, _, errors) => Validate(cert, errors);

    public HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = Callback },
    };

    internal static string Normalize(string? value)
        => new string((value ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
}
