using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Mac;

/// <summary>macOS verlangt je eine Freigabe für das Bild und für Maus und Tastatur. Erteilen kann sie nur jemand am Mac selbst.</summary>
[SupportedOSPlatform("macos")]
internal static class MacPermissions
{
    private const string Where = "Am Mac unter Systemeinstellungen, „Datenschutz & Sicherheit“,";

    public const string ScreenText = "Auf dem Mac fehlt noch die Freigabe für das Bild. " + Where + " „Bildschirmaufnahme“ (auf neueren Systemen „Bildschirm- & Systemaudioaufnahme“) den Eintrag „Bastion Fernwartung“ einschalten. "
        + "Das geht nur am Mac selbst, einmalig und mit einem Administrator-Kennwort. Danach erscheint das Bild hier von allein.";

    /// <summary>Apple hat diese Freigabe zweimal verschoben. Seit 27.3 stehen unter „Bedienungshilfen“ nur noch Hilfsprogramme.</summary>
    public static string InputText(Version system) => "Maus und Tastatur gehen noch nicht. " + (system >= new Version(27, 3)
        ? Where + " „System- und App-Schutz außer Kraft setzen“ auf + klicken und „Bastion Fernwartung“ wählen. Fehlt es in der Liste: im Auswahlfenster ⌘⇧G drücken und /usr/local/bastion-agent eingeben. "
            + "Danach nicht einzelne Apps auswählen, sondern den ganzen Schutz außer Kraft setzen und mit einem Administrator-Kennwort bestätigen."
        : $"{Where} „{(system.Major >= 27 ? "Gerätesteuerung und Datenzugriff" : "Bedienungshilfen")}“ den Eintrag „Bastion Fernwartung“ einschalten.");

    /// <summary>Lädt, was Zeiger und Zwischenablage brauchen, und fragt beim ersten Mal nach der Freigabe.</summary>
    /// <returns>null = alles da, sonst der Text für den Techniker.</returns>
    public static string? Missing(bool ask)
    {
        NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _);
        if (MacNative.CGPreflightScreenCaptureAccess()) return null;
        if (ask) MacNative.CGRequestScreenCaptureAccess();
        return ScreenText;
    }

    public const string CheckArgument = "--check";

    /// <summary>Ein laufendes Programm erfährt nichts von einer neuen Freigabe, ein frisch gestartetes schon.</summary>
    public static bool GrantedMeanwhile()
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [DesktopHelper.Command, CheckArgument]))!;
        if (p.WaitForExit(20_000)) return p.ExitCode == 0;
        p.Kill();
        return false;
    }
}
