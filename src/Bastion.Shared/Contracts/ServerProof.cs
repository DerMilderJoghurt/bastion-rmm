using System.Security.Cryptography;
using System.Text;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Nachweis, dass hinter einer Adresse derselbe Server steht (ab Agent 0.107.0). Der Agent schickt eine Zufallszahl, der Server antwortet mit einer Prüfsumme, für die
/// man das Geheimnis des Agents braucht. Das Geheimnis selbst geht dabei nicht über die Leitung.
/// </summary>
public static class ServerProof
{
    /// <param name="key">Beim Agent <see cref="KeyOf"/>, am Server der gespeicherte Hash des Geheimnisses.</param>
    public static string Of(byte[] key, string nonce, string address)
        => Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"bastion-server\n{nonce.ToLowerInvariant()}\n{address}")));

    public static byte[] KeyOf(string agentSecret) => SHA256.HashData(Encoding.UTF8.GetBytes(agentSecret));

    public static bool IsNonce(string? text) => text is { Length: 64 } && text.All(char.IsAsciiHexDigit);
}
