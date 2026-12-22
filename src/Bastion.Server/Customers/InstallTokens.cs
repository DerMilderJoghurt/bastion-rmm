using Bastion.Server.Auth;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Zeitlich begrenzte Installations-Tokens pro Standort (Dialog „Agent installieren“).</summary>
public sealed class InstallTokens(BastionDbContext db, TimeProvider time)
{
    /// <summary>Präfix, damit sich die Tokens von den dauerhaften Standort-Tokens (bst_) unterscheiden.</summary>
    public const string Prefix = "bit_";
    public const int MaxDays = 365;
    public static readonly string[] OsKeys = ["windows", "linux", "macos"];

    /// <summary>Legt ein Token an und gibt den Klartext zurück (wird nicht gespeichert).</summary>
    public async Task<(string Token, InstallTokenEntity Entity)> CreateAsync(Guid siteId, string os, int days, string user, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        // Aufräumen: seit 30 Tagen abgelaufene Tokens braucht niemand mehr.
        await db.InstallTokens.Where(t => t.ExpiresUtc < now.AddDays(-30)).ExecuteDeleteAsync(ct);
        var token = Prefix + SecretHasher.NewSecret();
        var entity = new InstallTokenEntity
        {
            Id = Guid.CreateVersion7(),
            SiteId = siteId,
            TokenHash = SecretHasher.Hash(token),
            Os = os,
            CreatedUtc = now,
            ExpiresUtc = now.AddDays(Math.Clamp(days, 1, MaxDays)),
            CreatedBy = user.Length > 64 ? user[..64] : user,
        };
        db.InstallTokens.Add(entity);
        await db.SaveChangesAsync(ct);
        return (token, entity);
    }

    /// <summary>Gültiges (nicht abgelaufenes, nicht widerrufenes) Token oder null.</summary>
    public async Task<InstallTokenEntity?> FindValidAsync(string? token, CancellationToken ct)
    {
        if (!IsWellFormed(token)) return null;
        var hash = SecretHasher.Hash(token!);
        var now = time.GetUtcNow();
        return await db.InstallTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.RevokedUtc == null && t.ExpiresUtc > now, ct);
    }

    /// <summary>Nur Präfix plus Base64url-Zeichen, damit nichts Fremdes in Abfragen oder Pfade gelangt.</summary>
    public static bool IsWellFormed(string? token)
        => token is { Length: > 10 and < 100 } && token.StartsWith(Prefix, StringComparison.Ordinal)
           && token.Skip(Prefix.Length).All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
