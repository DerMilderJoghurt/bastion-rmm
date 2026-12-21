namespace Bastion.Server.Tls;

public sealed class TlsOptions
{
    public const string SectionName = "Bastion:Tls";

    /// <summary>
    /// Auto: eigenes Zertifikat aus CertificatePath/KeyPath verwenden, sonst ein selbstsigniertes erzeugen.
    /// Off: nur HTTP, z. B. hinter einem Reverse Proxy, der TLS übernimmt.
    /// </summary>
    public string Mode { get; set; } = "Auto";

    public int HttpPort { get; set; } = 8080;
    public int HttpsPort { get; set; } = 8443;

    /// <summary>Eigenes Zertifikat im PEM-Format (z. B. von certbot). Wird bei Änderung automatisch neu geladen.</summary>
    public string CertificatePath { get; set; } = "/certs/fullchain.pem";
    public string KeyPath { get; set; } = "/certs/privkey.pem";

    /// <summary>Hier wird das selbstsignierte Zertifikat abgelegt, damit es Neustarts überlebt.</summary>
    public string DataDirectory { get; set; } = "/data";

    /// <summary>Zusätzliche DNS-Namen oder IP-Adressen für das selbstsignierte Zertifikat, durch Komma getrennt.</summary>
    public string SelfSignedNames { get; set; } = "";

    public bool Enabled => !string.Equals(Mode, "Off", StringComparison.OrdinalIgnoreCase);
}
