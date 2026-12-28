namespace Bastion.Agent;

public sealed class AgentOptions
{
    public const string SectionName = "Bastion";

    /// <summary>Basis-URL des Bastion-Servers, z. B. https://rmm.example.de</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>Einmaliges Token für die Erstregistrierung. Wird nach erfolgreicher Registrierung nicht mehr benötigt.</summary>
    public string EnrollmentToken { get; set; } = "";

    /// <summary>
    /// Der Installer wurde mit „Das ist mein Computer“ aufgerufen (ab 0.104.0): Nach der Registrierung trägt sich dieses Gerät beim Benutzer ein, der das Token angelegt hat.
    /// </summary>
    public bool OwnComputer { get; set; }

    /// <summary>
    /// Optional: SHA-256-Fingerabdruck des Server-Zertifikats. Gesetzt, wird genau diesem Zertifikat vertraut,
    /// auch wenn es selbstsigniert ist. Leer = normale Zertifikatsprüfung.
    /// </summary>
    public string ServerCertificateThumbprint { get; set; } = "";

    /// <summary>Neuere Versionen vom Server automatisch installieren (Standard: an).</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>Nur für Tests: unverschlüsseltes HTTP erlauben.</summary>
    public bool AllowInsecureHttp { get; set; }

    /// <summary>Optionales Datenverzeichnis. Leer = Standardpfad je Betriebssystem.</summary>
    public string DataDirectory { get; set; } = "";
}
