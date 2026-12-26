using System.Security.Cryptography;
using System.Text;

namespace Bastion.Server.Users;

/// <summary>Einmalcodes nach RFC 6238 (30 s, 6 Stellen, HMAC-SHA1), wie sie jede Authenticator-App kann.</summary>
public static class Totp
{
    public const int StepSeconds = 30;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    public static long StepAt(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(secret, counter, hash);
        var offset = hash[^1] & 0x0F;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    /// <summary>
    /// Prüft einen Code mit ±1 Schritt Toleranz für Uhrabweichung. Gibt den Schritt zurück, damit derselbe
    /// Code nicht zweimal gilt (Schritt muss größer als <paramref name="lastUsedStep"/> sein).
    /// </summary>
    public static long? Verify(byte[] secret, string? code, DateTimeOffset now, long lastUsedStep)
    {
        code = new string((code ?? "").Where(char.IsDigit).ToArray());
        if (code.Length != 6) return null;
        var current = StepAt(now);
        for (var step = current - 1; step <= current + 1; step++)
        {
            if (step <= lastUsedStep) continue;
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(code)))
                return step;
        }
        return null;
    }

    public static string ToBase32(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    /// <summary>Link für die Authenticator-App (als QR-Code).</summary>
    public static string Uri(string issuer, string account, byte[] secret)
        => $"otpauth://totp/{System.Uri.EscapeDataString(issuer)}:{System.Uri.EscapeDataString(account)}" +
           $"?secret={ToBase32(secret)}&issuer={System.Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period={StepSeconds}";

    /// <summary>Geheimnis in Vierergruppen für die Eingabe von Hand.</summary>
    public static string Grouped(byte[] secret)
        => string.Join(' ', ToBase32(secret).Chunk(4).Select(c => new string(c)));
}

/// <summary>Wiederherstellungscodes, falls Handy und Passkey weg sind. Jeder Code gilt einmal.</summary>
public static class RecoveryCodes
{
    private const string Alphabet = "abcdefghjkmnpqrstuvwxyz23456789"; // ohne leicht verwechselbare Zeichen
    public const int Count = 10;

    public static List<string> Generate()
        => Enumerable.Range(0, Count).Select(_ =>
        {
            var chars = RandomNumberGenerator.GetItems<char>(Alphabet, 10);
            return $"{new string(chars, 0, 5)}-{new string(chars, 5, 5)}";
        }).ToList();

    public static string Normalize(string? code) => new string((code ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(code))));

    /// <summary>Löst einen Code ein. Gibt die restlichen Hashes zurück oder <c>null</c>, wenn der Code nicht passt.</summary>
    public static string[]? Redeem(string[] hashes, string? code)
    {
        if (Normalize(code).Length != 10) return null;
        var hash = Hash(code!);
        var match = hashes.FirstOrDefault(h => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(h), Convert.FromHexString(hash)));
        return match is null ? null : hashes.Where(h => h != match).ToArray();
    }
}

public static class PasswordPolicy
{
    /// <summary>Gilt ohne eigene Vorgabe und immer für das Kennwort einer Sicherung.</summary>
    public const int MinLength = 10;
    private static volatile PasswordDemand _current = new();
    /// <summary>Vorgabe aus den Einstellungen (ab 0.89.0), gesetzt von <see cref="LoginRules"/>.</summary>
    public static PasswordDemand Current { get => _current; internal set => _current = value; }

    public static string? Check(string? password, string? username = null, PasswordDemand? demand = null)
    {
        password ??= "";
        if ((demand ?? Current).Check(password) is { } missing)
            return missing;
        if (password.Length > 256)
            return "Das Passwort ist zu lang (höchstens 256 Zeichen).";
        if (username is { Length: > 0 } && password.Contains(username, StringComparison.OrdinalIgnoreCase))
            return "Das Passwort darf den Benutzernamen nicht enthalten.";
        if (password.Distinct().Count() < 4)
            return "Das Passwort ist zu einfach.";
        return null;
    }
}
