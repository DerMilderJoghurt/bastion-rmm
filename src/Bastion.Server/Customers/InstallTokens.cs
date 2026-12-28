using Bastion.Server.Auth;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Zeitlich begrenzte Installations-Tokens pro Standort (Dialog „Agent installieren“ oder Seite „Installations-Tokens“).</summary>
public sealed class InstallTokens(BastionDbContext db, TimeProvider time)
{
    /// <summary>Präfix, damit sich die Tokens von den dauerhaften Standort-Tokens (bst_) unterscheiden.</summary>
    public const string Prefix = "bit_";
    public const int MaxDays = 365;
    /// <summary>Der kleine Agent in Go für Firewalls, NAS, Router und Linux ohne systemd (ab 0.81.0).</summary>
    public const string Small = "small";
    /// <summary>Home Assistant OS (ab 0.83.0): Der Agent läuft dort als App, die sich ihr Paket selbst holt. Ein Skript gibt es nicht.</summary>
    public const string HomeAssistant = "homeassistant";
    public static readonly string[] OsKeys = ["windows", "linux", "macos", Small, HomeAssistant];

    /// <summary>Token ohne festes System (ab 0.70.1). Seine Skript-Adressen nennen das System: /install/{token}.linux.sh</summary>
    public const string AnyOs = "any";
    public const int MaxNote = 500;

    public static string OsName(string os) => os switch { "windows" => "Windows", "macos" => "macOS", Small => "OPNsense, NAS und andere", HomeAssistant => "Home Assistant", AnyOs => "Alle", _ => "Linux" };

    /// <summary>Text für den Activity Feed.</summary>
    public static string Describe(string os, int days, int uses)
        => OsName(os) + (days == 0 ? ", unbegrenzt gültig" : $", gültig {days} {(days == 1 ? "Tag" : "Tage")}") + (uses > 0 ? $", höchstens {uses} {(uses == 1 ? "Gerät" : "Geräte")}" : "");

    /// <summary>System, für das eine Skript-Adresse gilt, oder null. asked = Angabe in der Adresse, fehlt sie, zählt das System des Tokens.</summary>
    public static string? SystemFor(string tokenOs, string? asked)
        => tokenOs == AnyOs ? OsKeys.Contains(asked) ? asked : null : asked is null || asked == HomeAssistant && tokenOs == HomeAssistant ? tokenOs : null;

    /// <summary>Ablauf für „0 Tage“ = unbegrenzt gültig (bis zum Widerruf).</summary>
    public static readonly DateTimeOffset Unlimited = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static bool IsUnlimited(DateTimeOffset expires) => expires.Year >= 9999;

    /// <summary>Legt ein Token an und gibt den Klartext zurück (wird nicht gespeichert).</summary>
    public const int MaxUses = 100_000;

    /// <summary>So lange gilt ein Token mit „Das ist mein Computer“, und nur für ein Gerät (ab 0.108.0).</summary>
    public static readonly TimeSpan OwnLifetime = TimeSpan.FromHours(1);
    /// <summary>Eigene Computer gibt es nur dort, wo ein Mensch am Bildschirm sitzt.</summary>
    public static bool CanBeOwn(string os) => os is "windows" or "macos" or "linux";

    /// <param name="owner">„Das ist mein Computer“: Das Gerät kommt zu den Computern dieses Benutzers.</param>
    public async Task<(string Token, InstallTokenEntity Entity)> CreateAsync(Guid siteId, string os, int days, string user, CancellationToken ct, int? maxUses = null, string? note = null, Guid? owner = null)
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
            OwnerUserId = owner,
            ExpiresUtc = owner is not null ? now + OwnLifetime : days <= 0 ? Unlimited : now.AddDays(Math.Min(days, MaxDays)),
            CreatedBy = user.Length > 64 ? user[..64] : user,
            TokenPrefix = token[..(Prefix.Length + 8)],
            MaxEnrollments = owner is not null ? 1 : maxUses is > 0 ? Math.Min(maxUses.Value, MaxUses) : null,
            Note = note?.Trim() is { } n ? n.Length > MaxNote ? n[..MaxNote] : n : "",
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
        return await db.InstallTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.RevokedUtc == null && t.ExpiresUtc > now
            && (t.MaxEnrollments == null || t.Enrollments < t.MaxEnrollments), ct);
    }

    /// <summary>Auch abgelaufene, widerrufene und aufgebrauchte Tokens, siehe <see cref="Status"/>.</summary>
    public async Task<InstallTokenEntity?> FindAsync(string? token, CancellationToken ct)
    {
        if (!IsWellFormed(token)) return null;
        var hash = SecretHasher.Hash(token!);
        return await db.InstallTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
    }

    /// <summary>Status für die Anzeige: active, expired, exhausted, revoked.</summary>
    public static string Status(InstallTokenEntity t, DateTimeOffset now)
        => t.RevokedUtc is not null ? "revoked" : t.ExpiresUtc <= now ? "expired"
            : t.MaxEnrollments is { } max && t.Enrollments >= max ? "exhausted" : "active";

    /// <summary>Nur Präfix plus Base64url-Zeichen, damit nichts Fremdes in Abfragen oder Pfade gelangt.</summary>
    public static bool IsWellFormed(string? token)
        => token is { Length: > 10 and < 100 } && token.StartsWith(Prefix, StringComparison.Ordinal)
           && token.Skip(Prefix.Length).All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
