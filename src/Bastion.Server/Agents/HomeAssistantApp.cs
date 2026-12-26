using Bastion.Server.Tls;

namespace Bastion.Server.Agents;

/// <summary>Die App „Bastion Agent“ für Home Assistant OS (ab 0.83.0), siehe Ordner homeassistant im Repository.</summary>
public static class HomeAssistantApp
{
    /// <summary>Diese Adresse trägt man in Home Assistant bei den App-Quellen ein.</summary>
    public const string Repository = "https://github.com/DerMilderJoghurt/bastion-rmm";
    /// <summary>Öffnet das eigene Home Assistant mit der Frage, ob die Quelle dazukommen soll.</summary>
    public static readonly string AddLink = "https://my.home-assistant.io/redirect/supervisor_add_addon_repository/?repository_url=" + Uri.EscapeDataString(Repository);
    /// <summary>Darauf läuft Home Assistant OS.</summary>
    public static readonly string[] Rids = ["go-linux-x64", "go-linux-arm64"];

    /// <summary>Was die App braucht. Der Fingerabdruck ist null, wenn das Zertifikat auch ohne ihn gilt.</summary>
    public static object Setup(CertificateProvider certificates) => new { repository = Repository, addLink = AddLink, fingerprint = certificates.IsSelfSigned ? certificates.Thumbprint : null };
}
