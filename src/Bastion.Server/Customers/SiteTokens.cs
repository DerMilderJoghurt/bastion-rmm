using Bastion.Server.Auth;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Server.Customers;

/// <summary>
/// Enrollment-Token pro Standort. Ein Agent, der sich damit registriert, landet direkt am richtigen
/// Standort. Gespeichert wird ein Hash zum Nachschlagen und eine verschlüsselte Kopie für die Anzeige.
/// </summary>
public sealed class SiteTokens(IDataProtectionProvider dataProtection)
{
    /// <summary>Präfix, damit Standort-Tokens im Log und in Befehlen erkennbar sind.</summary>
    public const string Prefix = "bst_";

    private readonly IDataProtector protector = dataProtection.CreateProtector("Bastion.SiteEnrollmentToken.v1");

    /// <summary>Erzeugt ein neues Token und setzt es am Standort. Das alte Token ist danach ungültig.</summary>
    public string Assign(SiteEntity site)
    {
        var token = Prefix + SecretHasher.NewSecret();
        site.EnrollmentTokenHash = SecretHasher.Hash(token);
        site.EnrollmentTokenProtected = protector.Protect(token);
        return token;
    }

    /// <summary>Klartext-Token für die Anzeige, leer, wenn es sich nicht mehr entschlüsseln lässt.</summary>
    public string Reveal(SiteEntity site)
    {
        try { return protector.Unprotect(site.EnrollmentTokenProtected); }
        catch (System.Security.Cryptography.CryptographicException) { return ""; }
    }

    public static byte[] Hash(string token) => SecretHasher.Hash(token);
}
