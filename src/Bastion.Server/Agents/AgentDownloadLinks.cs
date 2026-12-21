using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Bastion.Server.Agents;

/// <summary>
/// Zeitlich begrenzte Download-Links für Agent-Pakete. Damit funktioniert der Installationsbefehl
/// auf dem Zielgerät ohne Anmeldung, der Link gilt aber nur für eine Plattform und nur kurze Zeit.
/// </summary>
public sealed class AgentDownloadLinks(IDataProtectionProvider provider, TimeProvider time)
{
    public const string DownloadPathPrefix = "/download/agent/";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private readonly ITimeLimitedDataProtector _protector =
        provider.CreateProtector("Bastion.AgentDownload.v1").ToTimeLimitedDataProtector();

    public DateTimeOffset ExpiresUtc => time.GetUtcNow() + Lifetime;

    public string CreateToken(string rid)
        => WebEncoders.Base64UrlEncode(_protector.Protect(System.Text.Encoding.UTF8.GetBytes(rid), ExpiresUtc));

    public bool IsValid(string? token, string rid)
    {
        if (string.IsNullOrEmpty(token)) return false;
        try
        {
            var payload = _protector.Unprotect(WebEncoders.Base64UrlDecode(token), out var expiration);
            return expiration > time.GetUtcNow()
                   && string.Equals(System.Text.Encoding.UTF8.GetString(payload), rid, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return false;
        }
    }

    public static string DownloadPath(string rid) => DownloadPathPrefix + rid;
}
