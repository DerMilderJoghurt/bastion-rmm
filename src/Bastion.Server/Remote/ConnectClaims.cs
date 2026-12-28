using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace Bastion.Server.Remote;

/// <summary>
/// Steckt im Download aus dem eigenen Profil (ab 0.108.0) und sagt Bastion nach der Installation, wessen Computer das ist. Gilt eine Stunde und für einen Computer,
/// die Kennung darin lässt sich nur einmal eintragen. Er erlaubt sonst nichts.
/// </summary>
public sealed class ConnectClaims(IDataProtectionProvider provider, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("Bastion.ConnectClaim.v1").ToTimeLimitedDataProtector();

    public string Create(Guid userId) => WebEncoders.Base64UrlEncode(_protector.Protect([.. userId.ToByteArray(), .. Guid.CreateVersion7().ToByteArray()], time.GetUtcNow() + Lifetime));

    /// <returns>Benutzer und Kennung des Downloads; null, wenn er abgelaufen oder nicht von hier ist.</returns>
    public (Guid UserId, Guid SetupId)? Read(string? claim)
    {
        if (claim is not { Length: > 0 and < 1024 }) return null;
        try
        {
            var data = _protector.Unprotect(WebEncoders.Base64UrlDecode(claim), out var expires);
            return expires > time.GetUtcNow() && data.Length == 32 ? (new Guid(data.AsSpan(0, 16)), new Guid(data.AsSpan(16))) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }
}
