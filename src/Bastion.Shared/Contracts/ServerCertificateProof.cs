using System.Text;
using Bastion.Shared.Crypto;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Nachweis, dass ein neues Zertifikat zum eigenen Server gehört (ab Agent 0.108.0). Der Agent sieht beim Verbinden ein Zertifikat, das er nicht kennt, und schickt eine
/// Zufallszahl. Der Server unterschreibt sie zusammen mit dem Fingerabdruck seines Zertifikats, mit dem Schlüssel, den der Agent beim ersten Verbinden gemerkt hat.
/// Wer nur dazwischen sitzt, hat ein anderes Zertifikat, und die Unterschrift passt nicht dazu.
/// </summary>
/// <remarks>Dasselbe in Go steht in certificate.go beim Agent und in link.go bei Bastion Connect.</remarks>
public static class ServerCertificateProof
{
    /// <param name="thumbprint">SHA-256 des Zertifikats als Hex.</param>
    public static byte[] Payload(string nonce, string thumbprint) => Encoding.UTF8.GetBytes($"bastion-server-certificate:v1\n{nonce.ToLowerInvariant()}\n{thumbprint.ToLowerInvariant()}");

    /// <param name="publicKey">Öffentlicher Schlüssel des Servers (Base64), derselbe wie für die Updates.</param>
    public static bool Verify(string? publicKey, string nonce, string thumbprint, string signature)
    {
        try { return publicKey is { Length: > 0 } && Ed25519.Verify(Convert.FromBase64String(publicKey), Payload(nonce, thumbprint), Convert.FromBase64String(signature)); }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { return false; }
    }
}
