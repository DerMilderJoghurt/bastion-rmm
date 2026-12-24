using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Tls;

namespace Bastion.Server.AdminPasswords;

/// <summary>
/// Verschlüsselt die Admin-Kennwörter mit einem Schlüssel, der als Datei im Datenverzeichnis liegt und nie in der Datenbank. Eine
/// Datenbank-Sicherung allein genügt damit nicht, um sie zu lesen. Die Kennung des Geräts ist mit eingerechnet, ein Eintrag lässt sich
/// also nicht zu einem anderen Gerät verschieben.
/// </summary>
public sealed class PasswordVault(IConfiguration configuration, ILogger<PasswordVault> logger)
{
    private const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ", Small = "abcdefghijkmnpqrstuvwxyz", Digits = "23456789";
    private const int NonceSize = 12, TagSize = 16;
    private readonly Lock _lock = new();
    private byte[]? _key;

    public string KeyFile => Path.Combine((configuration.GetSection(TlsOptions.SectionName).Get<TlsOptions>() ?? new TlsOptions()).DataDirectory, "keys", "admin-passwords.key");
    /// <summary>Warum es keinen Schlüssel gibt; null = alles in Ordnung.</summary>
    public string? Problem { get; private set; }
    public bool Ready => Key() is not null;

    private byte[]? Key()
    {
        lock (_lock)
        {
            if (_key is not null) return _key;
            try
            {
                if (File.Exists(KeyFile))
                {
                    var key = Convert.FromBase64String(File.ReadAllText(KeyFile).Trim());
                    // Nie überschreiben: Vielleicht lässt sich die Datei noch aus einer Sicherung holen.
                    if (key.Length != 32) throw new FormatException("Die Datei enthält keinen gültigen Schlüssel.");
                    _key = key;
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
                    var key = RandomNumberGenerator.GetBytes(32);
                    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                    if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using (var file = new FileStream(KeyFile, options)) { file.Write(Encoding.ASCII.GetBytes(Convert.ToBase64String(key))); file.Flush(flushToDisk: true); }
                    _key = key;
                    logger.LogInformation("Schlüssel für Admin-Kennwörter im Datenverzeichnis unter keys angelegt");
                }
                Problem = null;
                return _key;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                if (Problem is null) logger.LogError(ex, "Schlüssel für Admin-Kennwörter im Datenverzeichnis unter keys nicht verfügbar");
                Problem = $"Der Schlüssel {KeyFile} lässt sich nicht lesen oder anlegen: {ex.Message}";
                return null;
            }
        }
    }

    public string Protect(Guid agent, string password)
    {
        var key = Key() ?? throw new InvalidOperationException(Problem);
        var plain = Encoding.UTF8.GetBytes(password);
        var data = new byte[NonceSize + plain.Length + TagSize];
        RandomNumberGenerator.Fill(data.AsSpan(0, NonceSize));
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(data.AsSpan(0, NonceSize), plain, data.AsSpan(NonceSize, plain.Length), data.AsSpan(NonceSize + plain.Length), agent.ToByteArray());
        return "v1." + Convert.ToBase64String(data);
    }

    /// <returns>null, wenn der Schlüssel fehlt oder nicht mehr derselbe ist.</returns>
    public string? Reveal(Guid agent, string secret)
    {
        if (Key() is not { } key || !secret.StartsWith("v1.", StringComparison.Ordinal)) return null;
        try
        {
            var data = Convert.FromBase64String(secret[3..]);
            var plain = new byte[data.Length - NonceSize - TagSize];
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize, plain.Length), data.AsSpan(NonceSize + plain.Length), plain, agent.ToByteArray());
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException or OverflowException) { return null; }
    }

    /// <summary>
    /// Zufälliges Kennwort in Vierergruppen, ohne leicht verwechselbare Zeichen. Die Striche gehören zum Kennwort, damit jede Kennwortrichtlinie mit
    /// großen, kleinen Buchstaben, Ziffern und Sonderzeichen erfüllt ist.
    /// </summary>
    /// <param name="length">Zeichen ohne die Striche.</param>
    public static string NewPassword(int length)
    {
        const string all = Letters + Small + Digits;
        string chars;
        do chars = RandomNumberGenerator.GetString(all, length);
        while (!chars.Any(Letters.Contains) || !chars.Any(Small.Contains) || !chars.Any(Digits.Contains));
        return string.Join('-', chars.Chunk(4).Select(c => new string(c)));
    }
}
