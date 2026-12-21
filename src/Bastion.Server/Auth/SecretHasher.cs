using System.Security.Cryptography;
using System.Text;

namespace Bastion.Server.Auth;

public static class SecretHasher
{
    /// <summary>Erzeugt ein zufälliges Geheimnis mit 256 Bit, URL-sicher kodiert.</summary>
    public static string NewSecret()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// SHA-256 genügt hier, weil das Geheimnis 256 Bit Zufall enthält (kein Passwort).
    /// </summary>
    public static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    public static bool Verify(string secret, byte[] expectedHash)
        => CryptographicOperations.FixedTimeEquals(Hash(secret), expectedHash);

    /// <summary>Vergleich in konstanter Zeit für konfigurierte Werte (Token, Passwort).</summary>
    public static bool FixedTimeEquals(string a, string b)
        => CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
}
