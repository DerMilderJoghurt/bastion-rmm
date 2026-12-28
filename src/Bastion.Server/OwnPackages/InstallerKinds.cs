namespace Bastion.Server.OwnPackages;

/// <summary>Art eines Installationsprogramms mit den Schaltern für eine Installation ohne Fenster.</summary>
/// <param name="Label">So heißt sie in der Auswahl.</param>
/// <param name="Short">So steht sie im Hinweis „Erkannt“.</param>
/// <param name="Install">Vorschlag für die Installation.</param>
/// <param name="Uninstall">Vorschlag für die Deinstallation. Leer: Bastion nimmt die Kennung von Windows Installer oder den Befehl aus der Programmliste.</param>
/// <param name="Hint">Was man dazu wissen muss, sonst null.</param>
/// <param name="Exact">Merkmal, an dem der Agent die Art für die Meldung von Fehlern erkennt: msi, inno, nsis, exe.</param>
public sealed record InstallerKind(string Key, string Label, string Short, string Install, string Uninstall, string? Hint, string Exact)
{
    /// <summary>Installation läuft über Windows Installer, die Datei selbst ist ein MSI-Paket.</summary>
    public bool Msi => Key == InstallerKinds.Msi;
}

public static class InstallerKinds
{
    public const string Msi = "msi", Inno = "inno", Nsis = "nsis", InstallShield = "installshield", Burn = "burn", Squirrel = "squirrel", Wrapped = "msiexe", Unknown = "exe";

    public static readonly IReadOnlyList<InstallerKind> All =
    [
        new(Msi, "MSI", "Windows Installer", "/qn /norestart", "/qn /norestart", null, "msi"),
        new(Inno, "EXE (Inno Setup)", "Inno Setup", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", null, "inno"),
        new(Nsis, "EXE (NSIS)", "NSIS (Nullsoft)", "/S", "/S", null, "nsis"),
        new(InstallShield, "EXE (InstallShield)", "InstallShield", "/s /v\"/qn /norestart\"", "", "Ältere InstallShield-Programme brauchen eine Antwortdatei als Zusatzdatei.", "exe"),
        new(Burn, "EXE (WiX-Bundle)", "WiX-Bundle", "/quiet /norestart", "/uninstall /quiet /norestart", null, "exe"),
        new(Squirrel, "EXE (Squirrel)", "Squirrel", "--silent", "--uninstall -s", "Squirrel installiert nur für den angemeldeten Benutzer. Stell „Ausführen als“ in der Konfiguration auf „Angemeldeter Benutzer“.", "exe"),
        new(Wrapped, "MSI in EXE", "MSI in EXE", "/quiet /norestart", "", "Diese Schalter klappen nicht bei jedem Hersteller. Probier sie zuerst auf einem Testgerät aus.", "exe"),
        new(Unknown, "Unbekannt", "Unbekannt", "", "", "Bastion kennt die Schalter dieses Programms nicht. Sieh beim Hersteller nach, wie es sich ohne Fenster installieren lässt.", "exe"),
    ];

    public static InstallerKind? Find(string? key) => All.FirstOrDefault(k => k.Key == key);
    public static string Label(string? key) => Find(key)?.Label ?? "Unbekannt";
}

/// <summary>Was die Datei über sich verrät.</summary>
/// <param name="Kind">Siehe <see cref="InstallerKinds"/>.</param>
/// <param name="Mark">Merkmal, an dem Bastion die Art erkannt hat.</param>
/// <param name="Signer">Aussteller laut Signatur in der Datei. Ob sie gültig ist, prüft erst Windows.</param>
/// <param name="Arch">32, 64 oder arm64.</param>
/// <param name="ProductCode">Kennung bei Windows Installer, sie wechselt meist mit jeder Version.</param>
/// <param name="UpgradeCode">Kennung bei Windows Installer, sie bleibt über alle Versionen gleich.</param>
public sealed record InstallerFacts(string Kind, string? Mark = null, string? Name = null, string? Version = null, string? Publisher = null, string? Signer = null, string? Arch = null, string? ProductCode = null, string? UpgradeCode = null);
