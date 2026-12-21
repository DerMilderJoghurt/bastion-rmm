namespace Bastion.Agent;

public sealed class AgentOptions
{
    public const string SectionName = "Bastion";

    /// <summary>Basis-URL des Bastion-Servers, z. B. https://rmm.example.de</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>Einmaliges Token für die Erstregistrierung. Wird nach erfolgreicher Registrierung nicht mehr benötigt.</summary>
    public string EnrollmentToken { get; set; } = "";

    /// <summary>Nur für Tests: unverschlüsseltes HTTP erlauben.</summary>
    public bool AllowInsecureHttp { get; set; }

    /// <summary>Optionales Datenverzeichnis. Leer = Standardpfad je Betriebssystem.</summary>
    public string DataDirectory { get; set; } = "";
}
