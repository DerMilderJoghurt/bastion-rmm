using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Services;

/// <summary>
/// Prüft das Server-Zertifikat. Ist ein Fingerabdruck konfiguriert, zählt nur dieser (Pinning), sonst die normale Prüfung über die Zertifizierungsstellen des Systems.
/// Dazu gilt das Zertifikat, das der eigene Server zuletzt nachgewiesen hat (ab 0.108.0): So darf es wechseln, ohne dass ein Gerät die Verbindung verliert.
/// </summary>
public sealed class ServerCertificateValidator(IOptions<AgentOptions> options, AgentStateStore? store = null, ILogger<ServerCertificateValidator>? logger = null)
{
    private volatile string? _proven;
    private volatile bool _refused;

    /// <summary>Hat der Server zuletzt ein Zertifikat gezeigt, das hier nicht gilt?</summary>
    public bool Refused => _refused;

    /// <summary>Was der Server in dieser Laufzeit nachgewiesen hat, auch wenn der gemerkte Stand inzwischen gelöscht ist.</summary>
    public string? Proven => _proven is { Length: > 0 } proven ? proven : null;

    /// <summary>Fingerabdruck für Programme, die der Agent startet. Leer = die Prüfung des Systems genügt.</summary>
    public string Pinned => Normalize(store?.Load()?.ServerCertificate) is { Length: > 0 } proven ? proven : Normalize(options.Value.ServerCertificateThumbprint);

    public bool Validate(X509Certificate? certificate, SslPolicyErrors errors)
    {
        var good = Accepts(certificate, errors);
        if (!good) _refused = true;
        return good;
    }

    private bool Accepts(X509Certificate? certificate, SslPolicyErrors errors)
    {
        var pinned = Normalize(options.Value.ServerCertificateThumbprint);
        if (pinned.Length == 0 && errors == SslPolicyErrors.None) return true;
        if (certificate is null) return false;

        var actual = ThumbprintOf(certificate);
        if (Same(actual, pinned) || Same(actual, _proven)) return true;
        // Ein anderer Teil des Agents kann das neue Zertifikat inzwischen geprüft haben.
        return Same(actual, _proven = Normalize(store?.Load()?.ServerCertificate));
    }

    /// <summary>Lässt sich zeigen, dass ein unbekanntes Zertifikat vom eigenen Server stammt, und merkt es sich dann. Geheimes schickt der Agent dabei nicht.</summary>
    public async Task<bool> ProveAsync(string address, CancellationToken ct)
    {
        _refused = false;
        if (store?.Load() is not { UpdatePublicKey: { Length: > 0 } key } || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return false;
        var (seen, nonce) = ("", Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
        try
        {
            using var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                SslOptions = new() { RemoteCertificateValidationCallback = (_, certificate, _, _) => { seen = certificate is null ? "" : ThumbprintOf(certificate); return seen.Length > 0; } },
            };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 64 * 1024 };
            using var answer = await http.GetAsync($"{address.TrimEnd('/')}{AgentProtocol.CertificatePath}?nonce={nonce}", ct);
            if (answer.StatusCode != System.Net.HttpStatusCode.OK || !ServerCertificateProof.Verify(key, nonce, seen, (await answer.Content.ReadAsStringAsync(ct)).Trim()))
            {
                logger?.LogWarning("Unter {Address} steht ein unbekanntes Zertifikat, und der Server kann nicht zeigen, dass es seines ist", address);
                return false;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            logger?.LogDebug("Zertifikat unter {Address} nicht geprüft: {Message}", address, ex.Message);
            return false;
        }
        _proven = seen;
        logger?.LogInformation("Der Server hat ein neues Zertifikat und hat gezeigt, dass es seines ist: {Thumbprint}", seen);
        try { if (store.Load() is { } state && state.ServerCertificate != seen) store.Save(state with { ServerCertificate = seen }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger?.LogWarning("Zertifikat des Servers nicht gespeichert: {Message}", ex.Message); }
        return true;
    }

    public RemoteCertificateValidationCallback Callback => (_, cert, _, errors) => Validate(cert, errors);

    public HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = Callback },
    };

    private static string ThumbprintOf(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    private static bool Same(string actual, string? known)
        => known is { Length: > 0 } && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(actual), System.Text.Encoding.ASCII.GetBytes(known));

    internal static string Normalize(string? value)
        => new string((value ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
}
