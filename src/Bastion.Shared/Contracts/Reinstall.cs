namespace Bastion.Shared.Contracts;

/// <summary>
/// „Neu installieren“ (ab 0.80.0, Agent 0.84.0): über das vorhandene Programm darüber oder erst deinstallieren und dann neu. Was geht, hängt von der Paketverwaltung ab.
/// Dieselbe Liste steht in reinstall.js.
/// </summary>
public static class Reinstall
{
    public const string Op = "appreinstall", Over = "over", Clean = "clean";

    // Snap kann ein vorhandenes Programm nicht noch einmal darüber installieren, „snap install“ tut dann nichts.
    // Bei Paketquellen aus Erweiterungen kennt Bastion keinen Schalter dafür, deinstallieren und installieren können alle.
    public static IReadOnlyList<string> Modes(string manager) => manager switch
    {
        "winget" or "choco" or "apt" or "dnf" or "zypper" or "pacman" or "brew" or "cask" or "flatpak" => [Over, Clean],
        "office" or "mau" or "apk" or "opkg" or "pkg" or "opnsense" or "homeassistant" or "truenas" or "plugin" or "" => [],
        _ => [Clean],
    };

    public static bool Allows(string? package, string? mode) => package?.Split(':', 2) is [var manager, { Length: > 0 }] && mode is not null && Modes(manager).Contains(mode);
}
