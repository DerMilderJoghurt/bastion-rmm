using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Fehlgeschlagene Installationen, Updates und Deinstallationen mit Protokollen, wie sie winget, Windows Installer und apt schreiben.</summary>
internal static class DemoInstallErrors
{
    private const int Failed = unchecked((int)0x8A150006), InUse = unchecked((int)0x8A150101), Hash = unchecked((int)0x8A150011), NoSpace = unchecked((int)0x8A150105);

    public static async Task CreateAsync(BastionDbContext db, DemoData.World w)
    {
        await db.InstallFailures.ExecuteDeleteAsync();
        // Zuerst, was später geklappt hat.
        await WingetAsync("HAN-PC-04", 19 * 24, "Mozilla.Firefox.de", Hash, null, "Die heruntergeladene Datei passt nicht zur Prüfsumme von winget.", "Der Hash-Wert des Installers stimmt nicht überein.", null, fixedAfter: 7);
        await WingetAsync("HH-NB-01", 19 * 24 + 2, "Mozilla.Firefox.de", Hash, null, "Die heruntergeladene Datei passt nicht zur Prüfsumme von winget.", "Der Hash-Wert des Installers stimmt nicht überein.", null, fixedAfter: 6);
        await WingetAsync("DO-PC-02", 12 * 24, "Adobe.Acrobat.Reader.64-bit", InUse, null, "Das Programm läuft gerade. Bitte schließen und noch einmal versuchen.", "Die Anwendung wird zurzeit ausgeführt. Beenden Sie die Anwendung, und versuchen Sie es erneut.", null, fixedAfter: 3);

        const string setup = "Das Installationsprogramm ließ sich nicht starten oder ist mit einem Fehler beendet.";
        foreach (var (name, hours) in new[] { ("HL-KASSE-01", 26), ("KI-KASSE-01", 25), ("HAN-PC-HALLE", 27), ("DO-NB-02", 27 * 24) })
            await WingetAsync(name, hours, "7zip.7zip", Failed, 1618, setup, "Installation fehlgeschlagen mit Exitcode: 1618\nEs wird bereits eine andere Installation ausgeführt. Versuchen Sie es später noch mal.", null);
        foreach (var (name, hours) in new[] { ("HAN-PC-HALLE", 50), ("HL-KASSE-01", 49), ("BS-PC-02", 52) })
            await WingetAsync(name, hours, "Google.Chrome", Failed, 1603, setup, "Installation fehlgeschlagen mit Exitcode: 1603",
                Msi("Google Chrome", "RemoveExistingProducts", "Error 1714. The older version of Google Chrome cannot be removed. Contact your technical support group. System Error 1612."));
        await WingetAsync("HB-PC-LABOR", 6, "Adobe.Acrobat.Reader.64-bit", Failed, 1603, setup, "Installation fehlgeschlagen mit Exitcode: 1603",
            Msi("Adobe Acrobat (64-bit)", "InstallFinalize", "Error 1722. There is a problem with this Windows Installer package. A program run as part of the setup did not finish as expected. Contact your support personnel or package vendor. Action UpdateServiceInstall, location: C:\\Windows\\Installer\\MSI4F2A.tmp, command: /install"));
        await WingetAsync("HH-NB-02", 30, "Zoom.Zoom", InUse, null, "Das Programm läuft gerade. Bitte schließen und noch einmal versuchen.", "Die Anwendung wird zurzeit ausgeführt. Beenden Sie die Anwendung, und versuchen Sie es erneut.", null);
        await WingetAsync("M-NB-01", 71, "Microsoft.VisualStudioCode", InUse, null, "Das Programm läuft gerade. Bitte schließen und noch einmal versuchen.", "Die Anwendung wird zurzeit ausgeführt. Beenden Sie die Anwendung, und versuchen Sie es erneut.", null);
        await WingetAsync("HAN-PC-HALLE", 51, "TheDocumentFoundation.LibreOffice", NoSpace, null, "Auf dem Laufwerk ist zu wenig Platz.", "Auf Ihrem PC ist nicht genügend Speicherplatz vorhanden. Schaffen Sie Platz, und versuchen Sie es erneut.", null, InstallActions.Install);
        await WingetAsync("HB-PC-02", 9, "Greenshot.Greenshot", Failed, 5, setup, "Installation fehlgeschlagen mit Exitcode: 5", null);

        await SaveAsync("HH-NB-02", 54, new(InstallActions.Uninstall, "HKLM64|Beispiel Zeiterfassung", "Beispiel Zeiterfassung", "msi", false, default, "9.2.0", 1612, Message: "Deinstallation von „Beispiel Zeiterfassung“ fehlgeschlagen (Code 1612).",
            Log: InstallLog.Pack(Msi("Beispiel Zeiterfassung", "ResolveSource", "Error 1706. No valid source could be found for product Beispiel Zeiterfassung. The Windows installer cannot continue."))));
        await SaveAsync("KI-PC-BÜRO", 33, new(InstallActions.Uninstall, "HKLM32|AnyDesk", "AnyDesk", "exe", false, default, "9.0.3", 7022, Message: "Deinstallation von „AnyDesk“ fehlgeschlagen (Code 7022)."));
        foreach (var (name, hours, code, text) in new[] { ("HAN-SRV-01", 79, "0x800F081F", "Windows fehlen Dateien für dieses Update (0x800F081F)."), ("HL-SRV-01", 80, "0x80070643", "Das Installationsprogramm des Updates meldet einen Fehler (0x80070643).") })
            if (DemoInventory.Updates(w.Machine(name), w.Now).Available.FirstOrDefault(u => u.Id.StartsWith("kb-", StringComparison.Ordinal)) is { } update)
                await SaveAsync(name, hours, new(InstallActions.Upgrade, update.Id, update.Title, "windows", false, default, null, unchecked((int)Convert.ToUInt32(code, 16)), Message: text,
                    Log: InstallLog.Pack($"{update.Title} wird heruntergeladen (1 von 1) …\n1 Update wird installiert …\nFehlgeschlagen ({code}): {update.Title}")));
        await SaveAsync("DO-WEB-01", 14, new(InstallActions.Upgrade, "nginx", "nginx", "apt", false, default, "1.24.0-2ubuntu7.20", 100, Message: "Installation fehlgeschlagen (Code 100): E: Unable to acquire the dpkg frontend lock (/var/lib/dpkg/lock-frontend), is another process using it?",
            Log: InstallLog.Pack("Waiting for cache lock: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process 41822 (unattended-upgr)\nE: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process 41822 (unattended-upgr)\nE: Unable to acquire the dpkg frontend lock (/var/lib/dpkg/lock-frontend), is another process using it?")));
        db.ChangeTracker.Clear();

        async Task WingetAsync(string machine, int hours, string id, int code, int? inner, string message, string line, string? log, string action = InstallActions.Upgrade, int? fixedAfter = null)
        {
            var app = DemoInventory.Newest(id);
            var output = $"[start] winget {action} --id {id} --exact --silent --accept-package-agreements --accept-source-agreements --scope machine runAs=System\nGefunden {app.Title} [{id}] Version {app.Version}\n"
                + "Diese Anwendung wird von ihrem Besitzer an Sie lizenziert.\nMicrosoft ist nicht verantwortlich und erteilt keine Lizenzen für Pakete von Drittanbietern.\n"
                + (code is Hash or InUse or NoSpace ? "" : "Der Installer-Hash wurde erfolgreich überprüft\nPaketinstallation wird gestartet...\n") + $"{line}\n[ende] Exit-Code {code}\n[fehler] {message}"
                + (log is null ? "" : "\n\n[protokoll] Protokoll des Installationsprogramms\n" + log);
            await SaveAsync(machine, hours, new(action, "winget:" + id, app.Title, "winget", false, default, app.Version, code, inner, message, Log: InstallLog.Pack(output)));
            if (fixedAfter is { } later) await InstallErrors.SaveAsync(db, w.Machine(machine).Id, new(action, "winget:" + id, app.Title, "winget", true, w.Now.AddHours(later - hours)), w.Now);
        }
        Task SaveAsync(string machine, int hours, InstallReportDto report) => InstallErrors.SaveAsync(db, w.Machine(machine).Id, report with { AtUtc = w.Now.AddHours(-hours).AddMinutes(-machine.Length * 3) }, w.Now);
    }

    /// <summary>Gekürztes Protokoll von Windows Installer, so aufgebaut wie ein echtes.</summary>
    private static string Msi(string product, string step, string error) => $"""
        === Verbose logging started: Build type: SHIP UNICODE 5.00.10011.00  Calling process: C:\Windows\System32\msiexec.exe ===
        MSI (c) (3C:A4): Resetting cached policy values
        MSI (c) (3C:A4): Machine policy value 'Debug' is 0
        MSI (c) (3C:A4): Client-side and UI is none or basic: Running entire install on the server.
        MSI (s) (F8:1C): Running installation inside multi-package transaction
        MSI (s) (F8:1C): MSCOREE not loaded loading copy from system32
        MSI (s) (F8:1C): Product: {product}
        Property(S): INSTALLLEVEL = 1
        Property(S): REBOOT = ReallySuppress
        Property(S): PIDKEY = {LogSecrets.Hidden}
        Action start: INSTALL.
        Action start: AppSearch.
        Action ended: AppSearch. Return value 1.
        Action start: LaunchConditions.
        Action ended: LaunchConditions. Return value 1.
        Action start: CostInitialize.
        Action ended: CostInitialize. Return value 1.
        Action start: CostFinalize.
        Action ended: CostFinalize. Return value 1.
        Action start: InstallValidate.
        Action ended: InstallValidate. Return value 1.
        Action start: {step}.
        MSI (s) (F8:1C): Product: {product} -- {error}

        {error}
        Action ended: {step}. Return value 3.
        Action ended: INSTALL. Return value 3.
        MSI (s) (F8:1C): Product: {product} -- Installation operation failed.
        MSI (s) (F8:1C): Windows Installer installed the product. Product Name: {product}. Installation success or error status: 1603.
        MSI (s) (F8:1C): MainEngineThread is returning 1603
        === Verbose logging stopped ===
        """;
}
