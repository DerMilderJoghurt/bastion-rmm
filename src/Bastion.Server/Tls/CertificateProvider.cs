using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bastion.Server.Tls;

/// <summary>
/// Liefert das Server-Zertifikat. Zuerst zählt, was jemand unter Einstellungen gewählt hat (<see cref="ServerCertificates"/>), dann ein eigenes PEM-Zertifikat aus dem
/// Ordner, das neu geladen wird, wenn sich die Datei ändert (z. B. nach certbot renew). Fehlt beides, wird einmalig ein selbstsigniertes erzeugt und im
/// Datenverzeichnis gespeichert.
/// </summary>
public sealed class CertificateProvider(TlsOptions options, ILogger logger)
{
    /// <param name="Leaf">Zertifikat mit Schlüssel.</param>
    /// <param name="Chain">Zwischenzertifikate, die der Server mitschickt.</param>
    /// <param name="Pinned">true = Geräte vertrauen ihm nicht von allein und brauchen seinen Fingerabdruck.</param>
    public sealed record Shown(X509Certificate2 Leaf, X509Certificate2Collection Chain, bool Pinned)
    {
        internal SslStreamCertificateContext Context { get; } = SslStreamCertificateContext.Create(Leaf, Chain, offline: true);
    }

    private readonly Lock _lock = new();
    private Shown? _standard, _chosen;
    private bool _fromFile;
    private DateTime _loadedFileStamp;
    private DateTime _lastCheckUtc;

    /// <summary>true, wenn Geräte dem Zertifikat nur mit seinem Fingerabdruck vertrauen, vor allem bei einem selbstsignierten.</summary>
    public bool IsSelfSigned => Now()?.Pinned ?? false;

    /// <summary>SHA-256-Fingerabdruck des aktuellen Zertifikats (Hex, Großbuchstaben).</summary>
    public string Thumbprint => Now() is { } now ? now.Leaf.GetCertHashString(HashAlgorithmName.SHA256) : "";

    /// <summary>Liegt ein eigenes Zertifikat im Ordner?</summary>
    public bool FromFile => _fromFile;
    public bool Enabled => options.Enabled;
    /// <summary>Was ohne eine Wahl in den Einstellungen gilt.</summary>
    public Shown Standard { get { lock (_lock) return LoadStandard(); } }

    private Shown? Now() => _chosen ?? _standard;

    public X509Certificate2 GetCertificate() => Get().Leaf;
    public SslStreamCertificateContext GetContext() => Get().Context;

    /// <summary>Stellt ohne Neustart um. Bestehende Verbindungen laufen weiter. null = zurück zu Ordner oder selbstsigniertem.</summary>
    public void Use(Shown? chosen)
    {
        lock (_lock) _chosen = chosen;
        if (chosen is not null) logger.LogInformation("TLS-Zertifikat aus den Einstellungen: {Subject}, gültig bis {NotAfter:d}, SHA-256 {Thumbprint}", chosen.Leaf.Subject, chosen.Leaf.NotAfter, Thumbprint);
    }

    private Shown Get() => _chosen ?? Standard;

    private Shown LoadStandard()
    {
        // Höchstens alle 30 Sekunden auf eine neue Zertifikatsdatei prüfen.
        if (_standard is not null && DateTime.UtcNow - _lastCheckUtc < TimeSpan.FromSeconds(30)) return _standard;
        _lastCheckUtc = DateTime.UtcNow;

        if (File.Exists(options.CertificatePath) && File.Exists(options.KeyPath))
        {
            var stamp = File.GetLastWriteTimeUtc(options.CertificatePath);
            if (_standard is null || !_fromFile || stamp != _loadedFileStamp)
            {
                try
                {
                    _standard = LoadPem(options.CertificatePath, options.KeyPath);
                    (_loadedFileStamp, _fromFile) = (stamp, true);
                    logger.LogInformation("TLS-Zertifikat geladen: {Subject}, gültig bis {NotAfter:d}", _standard.Leaf.Subject, _standard.Leaf.NotAfter);
                }
                catch (Exception ex) when (_standard is not null)
                {
                    logger.LogError(ex, "Neues Zertifikat konnte nicht geladen werden, behalte das bisherige");
                }
            }
            return _standard;
        }
        return _standard ??= new(LoadOrCreateSelfSigned(), [], Pinned: true);
    }

    private static Shown LoadPem(string certPath, string keyPath)
    {
        using var pem = X509Certificate2.CreateFromPemFile(certPath, keyPath);
        // Unter Linux muss der Schlüssel für SslStream exportierbar importiert werden.
        var leaf = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
        var all = new X509Certificate2Collection();
        all.ImportFromPemFile(certPath);
        return new(leaf, [.. all.Where(c => c.Thumbprint != leaf.Thumbprint)], Pinned: false);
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
