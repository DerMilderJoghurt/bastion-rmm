using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Bastion.Shared.Crypto;

/// <summary>Schmale Hülle um Ed25519 (BouncyCastle). Schlüssel und Signaturen als Rohbytes.</summary>
public static class Ed25519
{
    public const int PrivateKeySize = 32;
    public const int PublicKeySize = 32;
    public const int SignatureSize = 64;

    public static byte[] NewPrivateKey() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(PrivateKeySize);

    public static byte[] PublicKeyOf(byte[] privateKey)
        => new Ed25519PrivateKeyParameters(privateKey, 0).GeneratePublicKey().GetEncoded();

    public static byte[] Sign(byte[] privateKey, byte[] message)
    {
        var signer = new Ed25519Signer();
        signer.Init(true, new Ed25519PrivateKeyParameters(privateKey, 0));
        signer.BlockUpdate(message, 0, message.Length);
        return signer.GenerateSignature();
    }

    public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
    {
        if (publicKey.Length != PublicKeySize || signature.Length != SignatureSize)
            return false;
        var verifier = new Ed25519Signer();
        verifier.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
        verifier.BlockUpdate(message, 0, message.Length);
        return verifier.VerifySignature(signature);
    }
}
