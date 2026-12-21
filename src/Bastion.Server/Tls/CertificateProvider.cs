using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bastion.Server.Tls;

/// <summary>
/// Liefert das Server-Zertifikat. Bevorzugt ein eigenes PEM-Zertifikat und lädt es neu, wenn sich
/// die Datei ändert (z. B. nach certbot renew). Fehlt es, wird einmalig ein selbstsigniertes
/// Zertifikat erzeugt und im Datenverzeichnis gespeichert.
/// </summary>
public sealed class CertificateProvider(TlsOptions options, ILogger logger)
{
    private readonly Lock _lock = new();
    private X509Certificate2? _current;
    private DateTime _loadedFileStamp;
    private DateTime _lastCheckUtc;

    /// <summary>true, wenn gerade ein selbstsigniertes Zertifikat verwendet wird.</summary>
    public bool IsSelfSigned { get; private set; }

    /// <summary>SHA-256-Fingerabdruck des aktuellen Zertifikats (Hex, Großbuchstaben).</summary>
    public string Thumbprint => _current is null ? "" : _current.GetCertHashString(HashAlgorithmName.SHA256);

    public X509Certificate2 GetCertificate()
    {
        lock (_lock)
        {
            // Höchstens alle 30 Sekunden auf eine neue Zertifikatsdatei prüfen.
            if (_current is not null && DateTime.UtcNow - _lastCheckUtc < TimeSpan.FromSeconds(30))
                return _current;
            _lastCheckUtc = DateTime.UtcNow;

            if (File.Exists(options.CertificatePath) && File.Exists(options.KeyPath))
            {
                var stamp = File.GetLastWriteTimeUtc(options.CertificatePath);
                if (_current is null || IsSelfSigned || stamp != _loadedFileStamp)
                {
                    try
                    {
                        _current = LoadPem(options.CertificatePath, options.KeyPath);
                        _loadedFileStamp = stamp;
                        IsSelfSigned = false;
                        logger.LogInformation("TLS-Zertifikat geladen: {Subject}, gültig bis {NotAfter:d}",
                            _current.Subject, _current.NotAfter);
                    }
                    catch (Exception ex) when (_current is not null)
                    {
                        logger.LogError(ex, "Neues Zertifikat konnte nicht geladen werden, behalte das bisherige");
                    }
                }
                return _current;
            }

            if (_current is null)
            {
                _current = LoadOrCreateSelfSigned();
                IsSelfSigned = true;
            }
            return _current;
        }
    }

    private static X509Certificate2 LoadPem(string certPath, string keyPath)
    {
        using var pem = X509Certificate2.CreateFromPemFile(certPath, keyPath);
        // Unter Linux muss der Schlüssel für SslStream exportierbar importiert werden.
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }

    private X509Certificate2 LoadOrCreateSelfSigned()
    {
        var path = Path.Combine(options.DataDirectory, "tls", "selfsigned.pfx");
        if (File.Exists(path))
        {
            var existing = X509CertificateLoader.LoadPkcs12FromFile(path, null);
            if (existing.NotAfter > DateTime.UtcNow.AddDays(30))
            {
                LogSelfSigned(existing, path, created: false);
                return existing;
            }
        }

        var cert = CreateSelfSigned();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, cert.Export(X509ContentType.Pkcs12));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Selbstsigniertes Zertifikat konnte nicht gespeichert werden ({Message}). " +
                              "Nach jedem Neustart entsteht ein neues, Agents mit festem Fingerabdruck verbinden sich dann nicht mehr.", ex.Message);
        }
        LogSelfSigned(cert, path, created: true);
        return cert;
    }

    private X509Certificate2 CreateSelfSigned()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Bastion RMM", key, HashAlgorithmName.SHA256);

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName(Environment.MachineName);
        foreach (var name in options.SelfSignedNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(name, out var ip)) san.AddIpAddress(ip);
            else san.AddDnsName(name);
        }
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null);
    }

    private void LogSelfSigned(X509Certificate2 cert, string path, bool created)
    {
        logger.LogWarning(
            "Kein eigenes Zertifikat unter {CertPath} gefunden. {Action} selbstsigniertes Zertifikat ({Path}). " +
            "SHA-256-Fingerabdruck für die Agents: {Thumbprint}",
            options.CertificatePath, created ? "Neues" : "Verwende", path, cert.GetCertHashString(HashAlgorithmName.SHA256));
    }
}
