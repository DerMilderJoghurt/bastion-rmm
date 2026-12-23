using System.Runtime.Versioning;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>„Updates für andere Microsoft-Produkte“ und Apps aus dem Microsoft Store (ab 0.67.0).</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProducts
{
    public const string EnableId = "msproducts:enable", StoreId = "store:apps";
    /// <summary>Kennung des Dienstes „Microsoft Update“ laut Dokumentation von Windows Update.</summary>
    private const string MicrosoftUpdate = "7971f918-a847-4430-9279-4a52d1efe18d";

    private static object? Machine(string path, string name) { using var k = Registry.LocalMachine.OpenSubKey(path); return k?.GetValue(name); }

    /// <summary>Eine Richtlinie oder ein WSUS-Server bestimmt, woher die Updates kommen; null = nein.</summary>
    internal static string? Managed(string? wsus, bool useWsus, object? noInternet)
        => useWsus && !string.IsNullOrWhiteSpace(wsus) ? "Die Updates kommen vom WSUS-Server der Firma. Welche Produkte er verteilt, wird dort eingestellt."
            : noInternet is 1 ? "Eine Gruppenrichtlinie verbietet die Verbindung zu Microsoft Update." : null;

    public static async Task<ExtraUpdateDto?> OtherProductsAsync()
    {
        const string name = "Updates für andere Microsoft-Produkte", policy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        if (Managed(Machine(policy, "WUServer") as string, Machine(policy + @"\AU", "UseWUServer") is 1, Machine(policy, "DoNotConnectToWindowsUpdateInternetLocations")) is { } managed)
            return new ExtraUpdateDto(EnableId, name, "msproducts", null, null, null, managed);
        return await RegisteredAsync() ? null
            : new ExtraUpdateDto(EnableId, name, "msproducts", "Aus", null, "enable", "Ohne diese Einstellung kommen über Windows Update keine Updates etwa für SQL Server oder ältere Office-Versionen.");
    }

    private static async Task<bool> RegisteredAsync()
    {
        var r = await PowerShellRunner.RunAsync($$"""
            $m = New-Object -ComObject Microsoft.Update.ServiceManager
            [int][bool]@($m.Services | Where-Object { $_.ServiceID -eq '{{MicrosoftUpdate}}' -and $_.IsRegisteredWithAU }).Count
            """);
        return r.ExitCode == 0 && r.Output.Trim() == "1";
    }

    public static async Task<string?> EnableAsync()
    {
        if (await OtherProductsAsync() is not { } state) return null;
        if (state.Action is null) return state.Note;
        // 7 = auch offline vormerken, online anmelden und für automatische Updates verwenden.
        var r = await PowerShellRunner.RunAsync($$"""
            $m = New-Object -ComObject Microsoft.Update.ServiceManager
            $m.ClientApplicationID = 'Bastion RMM'
            [void]$m.AddService2('{{MicrosoftUpdate}}', 7, '')
            """, timeout: TimeSpan.FromMinutes(5));
        if (r.ExitCode != 0) return "Windows Update lehnt die Einstellung ab: " + (r.Error.Length > 0 ? r.Error : r.Output);
        return await RegisteredAsync() ? null : "Windows hat die Einstellung nicht übernommen.";
    }

    // ---------- Store ----------

    private const string StorePolicy = @"SOFTWARE\Policies\Microsoft\WindowsStore";

    /// <summary>Warum der Store keine Updates lädt; null = er darf.</summary>
    internal static string? StoreBlocked(object? remove, object? autoDownload)
        => remove is 1 ? "Eine Gruppenrichtlinie schaltet den Microsoft Store ab."
            : autoDownload is 2 ? "Eine Gruppenrichtlinie schaltet Updates aus dem Microsoft Store ab." : null;

    private static string? StoreBlocked() => StoreBlocked(Machine(StorePolicy, "RemoveWindowsStore"), Machine(StorePolicy, "AutoDownload"));

    public static ExtraUpdateDto? Store()
    {
        // Auf Windows Server und in LTSC-Ausgaben gibt es den Store nicht.
        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        try { if (!Directory.EnumerateDirectories(apps, "Microsoft.WindowsStore_*").Any()) return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        var blocked = StoreBlocked();
        return new ExtraUpdateDto(StoreId, "Apps aus dem Microsoft Store", "store", null, null, blocked is null ? "trigger" : null,
            blocked ?? "Windows verrät nicht, welche dieser Apps veraltet sind. Bastion kann den Store nur suchen und laden lassen, dafür muss jemand angemeldet sein.");
    }

    public static async Task<string?> UpdateStoreAsync()
    {
        if (StoreBlocked() is { } blocked) return blocked;
        // Store-Apps gehören zu Benutzern: Ohne Anmeldung startet Windows die Suche, lädt aber nichts.
        var r = await PowerShellRunner.RunAsync("""
            if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { 'nobody'; return }
            $app = Get-CimInstance -Namespace 'root\cimv2\mdm\dmmap' -ClassName 'MDM_EnterpriseModernAppManagement_AppManagement01'
            "result $((Invoke-CimMethod -InputObject $app -MethodName UpdateScanMethod).ReturnValue)"
            """, timeout: TimeSpan.FromMinutes(3));
        if (r.ExitCode != 0) return "Der Store ließ sich nicht anstoßen: " + r.Error;
        return r.Output.Trim() switch
        {
            "nobody" => "Es ist niemand angemeldet. Store-Apps gehören zu einem Benutzer und lassen sich nur aktualisieren, während jemand angemeldet ist.",
            "result 0" => null,
            var other => $"Der Store meldet einen Fehler ({other}).",
        };
    }
}
