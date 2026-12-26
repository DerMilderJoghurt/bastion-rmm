using System.Buffers.Binary;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bastion.Server.Users;

/// <summary>
/// Schlanke WebAuthn-Prüfung (Passkeys und Sicherheitsschlüssel) für den zweiten Faktor und für die Anmeldung ohne Kennwort. Attestierung wird
/// nicht ausgewertet („none“): Bastion vertraut dem Schlüssel, den der angemeldete Benutzer selbst hinzufügt.
/// Unterstützt ES256, EdDSA und RS256.
/// </summary>
public sealed class WebAuthn(TimeProvider time, Bastion.Server.Branding.BrandSettings brand, LoginRules? rules = null)
{
    private const int MaxPending = 20_000;
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(3);

    private sealed record Pending(byte[] Challenge, Guid UserId, string Kind, string RpId, DateTimeOffset ExpiresUtc);
    private readonly ConcurrentDictionary<string, Pending> _pending = new();

    public sealed record Registered(byte[] CredentialId, byte[] PublicKey, long SignCount);

    public (string RequestId, object Options) BeginRegistration(Guid userId, string username, string displayName,
        IEnumerable<byte[]> existingCredentials, string rpId)
    {
        var (requestId, challenge) = Start(userId, "register", rpId);
        var options = new
        {
            challenge = B64(challenge),
            // Nur der Name ist frei. An der Id hängen alle vorhandenen Passkeys.
            rp = new { name = brand.Name, id = rpId },
            user = new { id = B64(userId.ToByteArray()), name = username, displayName = displayName.Length > 0 ? displayName : username },
            pubKeyCredParams = new[] { new { type = "public-key", alg = -7 }, new { type = "public-key", alg = -8 }, new { type = "public-key", alg = -257 } },
            timeout = (int)ChallengeLifetime.TotalMilliseconds,
            attestation = "none",
            excludeCredentials = existingCredentials.Select(c => new { type = "public-key", id = B64(c) }).ToArray(),
            authenticatorSelection = new { residentKey = "preferred", userVerification = "preferred" },
        };
        return (requestId, options);
    }

    public (string RequestId, object Options) BeginAssertion(Guid userId, IEnumerable<byte[]> credentials, string rpId)
    {
        var (requestId, challenge) = Start(userId, "assert", rpId);
        var options = new
        {
            challenge = B64(challenge),
            rpId,
            timeout = (int)ChallengeLifetime.TotalMilliseconds,
            userVerification = "preferred",
            allowCredentials = credentials.Select(c => new { type = "public-key", id = B64(c) }).ToArray(),
        };
        return (requestId, options);
    }

    /// <summary>Anmeldung nur mit Passkey (ab 0.68.8): Wer es ist, sagt erst die Antwort. Der Passkey ersetzt Kennwort und zweiten Faktor und muss die Person deshalb selbst prüfen.</summary>
    public (string RequestId, object Options)? BeginLogin(string rpId)
    {
        // Das darf jeder ohne Anmeldung, deshalb wächst die Liste nicht unbegrenzt.
        if (_pending.Count >= MaxPending) return null;
        var (requestId, challenge) = Start(Guid.Empty, "login", rpId);
        return (requestId, new { challenge = B64(challenge), rpId, timeout = (int)ChallengeLifetime.TotalMilliseconds, userVerification = "required", allowCredentials = Array.Empty<object>() });
    }

    /// <summary>Prüft die Antwort von <c>navigator.credentials.create</c>.</summary>
    public Registered? FinishRegistration(string? requestId, Guid userId, string? clientDataJson, string? attestationObject, Func<string, bool> originAllowed)
    {
        var pending = Take(requestId, userId, "register");
        if (pending is null) return null;
        try
        {
            var clientData = FromB64(clientDataJson);
            if (!VerifyClientData(clientData, "webauthn.create", pending.Challenge, originAllowed)) return null;
            var authData = ReadAuthDataFromAttestation(FromB64(attestationObject));
            var parsed = ParseAuthData(authData, expectCredential: true);
            if (parsed is null || !parsed.RpIdHash.AsSpan().SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(pending.RpId)))) return null;
            if (!parsed.UserPresent || parsed.CredentialId is null || parsed.PublicKey is null) return null;
            // Nur unterstützte Schlüssel annehmen, sonst scheitert später jede Anmeldung.
            if (!IsSupportedKey(parsed.PublicKey)) return null;
            return new Registered(parsed.CredentialId, parsed.PublicKey, parsed.SignCount);
        }
        catch (Exception ex) when (ex is FormatException or CborContentException or InvalidOperationException or JsonException or ArgumentException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Prüft die Antwort von <c>navigator.credentials.get</c>. Gibt den neuen Zählerstand zurück.</summary>
    public long? FinishAssertion(string? requestId, Guid userId, byte[] publicKey, long storedSignCount,
        string? clientDataJson, string? authenticatorData, string? signature, Func<string, bool> originAllowed)
        => Take(requestId, userId, "assert") is { } pending ? Verify(pending, publicKey, storedSignCount, clientDataJson, authenticatorData, signature, originAllowed)?.SignCount : null;

    /// <summary>Prüft eine Anmeldung nur mit Passkey. <c>Verified</c> = der Passkey hat die Person selbst geprüft (PIN, Fingerabdruck, Gesicht); ohne das darf niemand hinein.</summary>
    public (long SignCount, bool Verified)? FinishLogin(string? requestId, byte[] publicKey, long storedSignCount,
        string? clientDataJson, string? authenticatorData, string? signature, Func<string, bool> originAllowed)
        => Take(requestId, Guid.Empty, "login") is { } pending ? Verify(pending, publicKey, storedSignCount, clientDataJson, authenticatorData, signature, originAllowed) : null;

    private static (long SignCount, bool Verified)? Verify(Pending pending, byte[] publicKey, long storedSignCount,
        string? clientDataJson, string? authenticatorData, string? signature, Func<string, bool> originAllowed)
    {
        try
        {
            var clientData = FromB64(clientDataJson);
            if (!VerifyClientData(clientData, "webauthn.get", pending.Challenge, originAllowed)) return null;
            var authData = FromB64(authenticatorData);
            var parsed = ParseAuthData(authData, expectCredential: false);
            if (parsed is null || !parsed.UserPresent) return null;
            if (!parsed.RpIdHash.AsSpan().SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(pending.RpId)))) return null;

            var signed = authData.Concat(SHA256.HashData(clientData)).ToArray();
            if (!VerifySignature(publicKey, signed, FromB64(signature))) return null;

            // Zähler, der nicht steigt, deutet auf einen geklonten Schlüssel hin (0 = Gerät zählt nicht).
            if (parsed.SignCount != 0 || storedSignCount != 0)
                if (parsed.SignCount <= storedSignCount) return null;
            return (parsed.SignCount, parsed.UserVerified);
        }
        catch (Exception ex) when (ex is FormatException or CborContentException or InvalidOperationException or JsonException or ArgumentException or CryptographicException)
        {
            return null;
        }
    }

    private (string, byte[]) Start(Guid userId, string kind, string rpId)
    {
        var now = time.GetUtcNow();
        foreach (var (key, p) in _pending)
            if (p.ExpiresUtc < now) _pending.TryRemove(key, out _);
        var challenge = RandomNumberGenerator.GetBytes(32);
        var requestId = B64(RandomNumberGenerator.GetBytes(16));
        _pending[requestId] = new Pending(challenge, userId, kind, rpId, now + ChallengeLifetime);
        return (requestId, challenge);
    }

    private Pending? Take(string? requestId, Guid userId, string kind)
    {
        if (requestId is null || !_pending.TryRemove(requestId, out var p)) return null;
        return p.UserId == userId && p.Kind == kind && p.ExpiresUtc >= time.GetUtcNow() ? p : null;
    }

    // ---------------------------------------------------------------- Prüfungen (statisch, testbar)

    internal static bool VerifyClientData(byte[] clientDataJson, string expectedType, byte[] challenge, Func<string, bool> originAllowed)
    {
        using var doc = JsonDocument.Parse(clientDataJson);
        var root = doc.RootElement;
        if (root.GetProperty("type").GetString() != expectedType) return false;
        var received = FromB64(root.GetProperty("challenge").GetString());
        if (!CryptographicOperations.FixedTimeEquals(received, challenge)) return false;
        var origin = root.GetProperty("origin").GetString() ?? "";
        if (!originAllowed(origin)) return false;
        // Eingebettet in fremde Seiten (iframe) nicht erlaubt.
        if (root.TryGetProperty("crossOrigin", out var cross) && cross.ValueKind == JsonValueKind.True) return false;
        return true;
    }

    internal static byte[] ReadAuthDataFromAttestation(byte[] attestationObject)
    {
        var reader = new CborReader(attestationObject, CborConformanceMode.Lax);
        var count = reader.ReadStartMap();
        byte[]? authData = null;
        for (var i = 0; count is null || i < count; i++)
        {
            if (count is null && reader.PeekState() == CborReaderState.EndMap) break;
            var key = reader.ReadTextString();
            if (key == "authData") authData = reader.ReadByteString();
            else reader.SkipValue();
        }
        return authData ?? throw new FormatException("authData fehlt");
    }

    internal sealed record AuthData(byte[] RpIdHash, bool UserPresent, bool UserVerified, long SignCount, byte[]? CredentialId, byte[]? PublicKey);

    internal static AuthData? ParseAuthData(byte[] data, bool expectCredential)
    {
        if (data.Length < 37) return null;
        var flags = data[32];
        var signCount = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(33, 4));
        byte[]? credentialId = null, publicKey = null;
        if ((flags & 0x40) != 0)
        {
            var pos = 37 + 16; // AAGUID überspringen
            if (data.Length < pos + 2) return null;
            var len = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos, 2));
            pos += 2;
            if (len is 0 or > 1023 || data.Length < pos + len) return null;
            credentialId = data.AsSpan(pos, len).ToArray();
            pos += len;
            var reader = new CborReader(data.AsMemory(pos), CborConformanceMode.Lax, allowMultipleRootLevelValues: true);
            publicKey = reader.ReadEncodedValue().ToArray();
        }
        else if (expectCredential) return null;
        return new AuthData(data[..32], (flags & 0x01) != 0, (flags & 0x04) != 0, signCount, credentialId, publicKey);
    }

    private static Dictionary<int, object> ReadCoseKey(byte[] cose)
    {
        var reader = new CborReader(cose, CborConformanceMode.Lax);
        var count = reader.ReadStartMap() ?? throw new FormatException("COSE-Schlüssel ohne Länge");
        var map = new Dictionary<int, object>();
        for (var i = 0; i < count; i++)
        {
            var key = reader.ReadInt32();
            map[key] = reader.PeekState() switch
            {
                CborReaderState.UnsignedInteger or CborReaderState.NegativeInteger => reader.ReadInt64(),
                CborReaderState.ByteString => reader.ReadByteString(),
                _ => SkipAndNull(reader),
            };
        }
        return map;

        static object SkipAndNull(CborReader r) { r.SkipValue(); return 0L; }
    }

    internal static bool IsSupportedKey(byte[] cose)
    {
        var key = ReadCoseKey(cose);
        return (Get<long>(key, 3), Get<long>(key, 1)) switch
        {
            (-7, 2) => Get<long>(key, -1) == 1 && key.ContainsKey(-2) && key.ContainsKey(-3),
            (-8, 1) => Get<long>(key, -1) == 6 && key.ContainsKey(-2),
            (-257, 3) => key.ContainsKey(-1) && key.ContainsKey(-2),
            _ => false,
        };
    }

    internal static bool VerifySignature(byte[] cose, byte[] data, byte[] signature)
    {
        var key = ReadCoseKey(cose);
        switch (Get<long>(key, 3))
        {
            case -7:
                using (var ec = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = Get<byte[]>(key, -2), Y = Get<byte[]>(key, -3) },
                }))
                    return ec.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            case -8:
                return Bastion.Shared.Crypto.Ed25519.Verify(Get<byte[]>(key, -2), data, signature);
            case -257:
                using (var rsa = RSA.Create(new RSAParameters { Modulus = Get<byte[]>(key, -1), Exponent = Get<byte[]>(key, -2) }))
                    return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            default:
                return false;
        }
    }

    private static T Get<T>(Dictionary<int, object> map, int key)
        => map.TryGetValue(key, out var v) && v is T t ? t : throw new FormatException($"COSE-Feld {key} fehlt");

    public static string B64(byte[] data) => Base64Url.EncodeToString(data);

    public static byte[] FromB64(string? value)
        => string.IsNullOrEmpty(value) ? throw new FormatException("leer") : Base64Url.DecodeFromChars(value);

    /// <summary>
    /// Erlaubte Herkunft: gleicher Host wie die Anfrage, HTTPS (Browser verlangen das ohnehin) oder HTTP für localhost.
    /// </summary>
    public static Func<string, bool> OriginCheck(HttpRequest request)
    {
        var host = request.Host.Value ?? "";
        return origin => System.Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                         && string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase)
                         && (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback);
    }

    public string RpIdOf(HttpRequest request) => rules?.PasskeyDomain(request.Host.Host) ?? request.Host.Host;
}
