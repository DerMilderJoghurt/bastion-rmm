using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Bastion.Server.Tls;

/// <summary>Liest ein hochgeladenes Zertifikat (PFX oder PEM/DER mit eigenem Schlüssel) und sagt verständlich, was daran nicht stimmt.</summary>
public static class CertificateReader
{
    public const int MaxBytes = 256 * 1024;

    /// <param name="Pfx">Zertifikat, Schlüssel und Zwischenzertifikate ohne Kennwort. Darf nur verschlüsselt gespeichert werden.</param>
    public sealed record Result(byte[]? Pfx, string? Error);

    public static Result Read(byte[] file, byte[]? keyFile, string? password)
    {
        try
        {
            var all = new X509Certificate2Collection();
            X509Certificate2? leaf = null;
            // Aneinandergehängte Dateien haben zwischen Zertifikat und Schlüssel oft keinen Umbruch.
            var text = Text(file)?.Replace("----------BEGIN", "-----\n-----BEGIN", StringComparison.Ordinal);
            if (text is null && X509Certificate2.GetCertContentType(file) == X509ContentType.Pkcs12)
            {
                try { all = X509CertificateLoader.LoadPkcs12Collection(file, password, X509KeyStorageFlags.Exportable); }
                catch (CryptographicException) { return No(string.IsNullOrEmpty(password) ? "Diese Datei braucht ein Kennwort." : "Das Kennwort passt nicht zu dieser Datei."); }
                leaf = all.FirstOrDefault(c => c.HasPrivateKey);
                if (leaf is null) return No("In dieser Datei steckt kein privater Schlüssel. Exportiere das Zertifikat mit Schlüssel.");
            }
            else
            {
                if (text is not null) all.ImportFromPem(text);
                else all.Add(X509CertificateLoader.LoadCertificate(file));
                if (all.Count == 0) return No("In dieser Datei steckt kein Zertifikat.");
                var keyText = keyFile is null ? text : Text(keyFile);
                AsymmetricAlgorithm? key;
                try { key = keyText is not null ? Pem(keyText, password) : keyFile is null ? null : Der(keyFile); }
                catch (Exception ex) when (ex is CryptographicException or ArgumentException)
                {
                    return No(keyText?.Contains("ENCRYPTED", StringComparison.Ordinal) == true ? string.IsNullOrEmpty(password) ? "Der private Schlüssel ist verschlüsselt. Gib das Kennwort dazu an." : "Das Kennwort passt nicht zum privaten Schlüssel." : "Den privaten Schlüssel kann Bastion nicht lesen.");
                }
                if (key is null) return No("Der private Schlüssel fehlt. Wähle ihn als zweite Datei aus.");
                using (key)
                    foreach (var c in all)
                    {
                        try { leaf = key switch { RSA r => c.CopyWithPrivateKey(r), ECDsa e => c.CopyWithPrivateKey(e), _ => null }; }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or CryptographicException) { continue; }
                        if (leaf is not null) break;
                    }
                if (leaf is null) return No("Der private Schlüssel gehört nicht zu diesem Zertifikat.");
            }
            if (leaf.Extensions.OfType<X509BasicConstraintsExtension>().Any(b => b.CertificateAuthority)) return No("Das ist das Zertifikat einer Zertifizierungsstelle und nicht das eines Servers.");
            if (leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is { } usage && !usage.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value is "1.3.6.1.5.5.7.3.1" or "2.5.29.37.0")) return No("Dieses Zertifikat ist nicht für Server gedacht (Serverauthentifizierung fehlt).");
            if (leaf.GetRSAPublicKey() is { KeySize: < 2048 }) return No("Der Schlüssel ist zu kurz. Browser verlangen mindestens 2048 Bit.");
            if (leaf.GetRSAPrivateKey() is null && leaf.GetECDsaPrivateKey() is null) return No("Diese Art von Schlüssel kann Bastion nicht verwenden. Es muss RSA oder ECDSA sein.");
            if (leaf.NotAfter.ToUniversalTime() <= DateTime.UtcNow) return No($"Dieses Zertifikat ist seit dem {leaf.NotAfter:dd.MM.yyyy} abgelaufen.");
            if (leaf.NotBefore.ToUniversalTime() > DateTime.UtcNow) return No($"Dieses Zertifikat gilt erst ab dem {leaf.NotBefore:dd.MM.yyyy HH:mm}.");
            return new(Pack(leaf, all), null);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException) { return No("Diese Datei kann Bastion nicht lesen. Möglich sind PFX, P12, PEM, CRT und CER."); }

        static Result No(string why) => new(null, why);
    }

    internal static byte[] Pack(X509Certificate2 leaf, X509Certificate2Collection all)
    {
        var pack = new X509Certificate2Collection(leaf);
        // Die Wurzel kennt der Browser selbst.
        foreach (var c in all) if (c.Thumbprint != leaf.Thumbprint && !c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData)) pack.Add(X509CertificateLoader.LoadCertificate(c.RawData));
        return pack.Export(X509ContentType.Pkcs12, (string?)null)!;
    }

    public static (X509Certificate2 Leaf, X509Certificate2Collection Chain) Unpack(byte[] pfx)
    {
        var all = X509CertificateLoader.LoadPkcs12Collection(pfx, null, X509KeyStorageFlags.Exportable);
        var leaf = all.First(c => c.HasPrivateKey);
        return (leaf, [.. all.Where(c => c.Thumbprint != leaf.Thumbprint)]);
    }

    public static List<string> NamesOf(X509Certificate2 leaf)
    {
        List<string> names = [];
        foreach (var x in leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>())
        {
            names.AddRange(x.EnumerateDnsNames());
            names.AddRange(x.EnumerateIPAddresses().Select(a => a.ToString()));
        }
        return [.. names.Select(n => n.Replace("\0", "").ToLowerInvariant()).Distinct().Take(100)];
    }

    /// <summary>Gilt das Zertifikat für diesen Namen? Ein Platzhalter deckt genau eine Ebene ab.</summary>
    public static bool Covers(IEnumerable<string> names, string host)
    {
        host = host.Trim('[', ']').ToLowerInvariant();
        return names.Any(n => n == host || n.StartsWith("*.", StringComparison.Ordinal) && host.IndexOf('.') is > 0 and var dot && host[dot..] == n[1..]);
    }

    /// <summary>Vertraut ein gewöhnliches System diesem Zertifikat? Gefragt wird ohne Netz, mit den Zwischenzertifikaten, die der Server mitschickt.</summary>
    public static (bool Trusted, bool Gap) Trust(X509Certificate2 leaf, X509Certificate2Collection chain)
    {
        using var x = new X509Chain();
        x.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        x.ChainPolicy.DisableCertificateDownloads = true;
        x.ChainPolicy.ExtraStore.AddRange(chain);
        var good = x.Build(leaf);
        return (good, !good && x.ChainStatus.Any(s => s.Status.HasFlag(X509ChainStatusFlags.PartialChain)));
    }

    private static string? Text(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data);
        return text.Contains("-----BEGIN ", StringComparison.Ordinal) ? text : null;
    }

    private static AsymmetricAlgorithm? Pem(string text, string? password)
    {
        // Eine Datei darf Zertifikate und Schlüssel enthalten, gesucht ist nur der Schlüssel.
        for (var rest = text.AsSpan(); PemEncoding.TryFind(rest, out var f); rest = rest[f.Location.End..])
        {
            var label = rest[f.Label].ToString();
            if (!label.EndsWith("PRIVATE KEY", StringComparison.Ordinal)) continue;
            var pem = rest[f.Location];
            var locked = label.StartsWith("ENCRYPTED", StringComparison.Ordinal);
            // Altes Format von OpenSSL: Die Verschlüsselung steht in Kopfzeilen, das liest .NET nicht.
            if (label == "RSA PRIVATE KEY" || !label.StartsWith("EC ", StringComparison.Ordinal))
            {
                var rsa = RSA.Create();
                try { if (locked) rsa.ImportFromEncryptedPem(pem, password ?? ""); else rsa.ImportFromPem(pem); return rsa; }
                catch (CryptographicException) when (label != "RSA PRIVATE KEY") { rsa.Dispose(); }
            }
            var ec = ECDsa.Create();
            if (locked) ec.ImportFromEncryptedPem(pem, password ?? ""); else ec.ImportFromPem(pem);
            return ec;
        }
        return null;
    }

    private static AsymmetricAlgorithm Der(byte[] data)
    {
        var rsa = RSA.Create();
        try { rsa.ImportPkcs8PrivateKey(data, out _); return rsa; } catch (CryptographicException) { }
        try { rsa.ImportRSAPrivateKey(data, out _); return rsa; } catch (CryptographicException) { rsa.Dispose(); }
        var ec = ECDsa.Create();
        try { ec.ImportPkcs8PrivateKey(data, out _); return ec; } catch (CryptographicException) { }
        ec.ImportECPrivateKey(data, out _);
        return ec;
    }
}
