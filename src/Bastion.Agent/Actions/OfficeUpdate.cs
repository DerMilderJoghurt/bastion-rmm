using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Microsoft 365 bzw. Office als Klick-und-Los-Installation (ab 0.67.0). Welche Version die neueste im Kanal ist, weiß der Server.
/// Eine MSI-Installation bekommt ihre Updates weiter über Windows Update und taucht hier nicht auf.
/// </summary>
internal static partial class OfficeUpdate
{
    private const string Root = @"SOFTWARE\Microsoft\Office\ClickToRun";
    private const string Policy = @"SOFTWARE\Policies\Microsoft\office\16.0\common\officeupdate";

    /// <summary>Programme, die offen sein können und ein geladenes Update aufhalten.</summary>
    private static readonly Dictionary<string, string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WINWORD"] = "Word", ["EXCEL"] = "Excel", ["POWERPNT"] = "PowerPoint", ["OUTLOOK"] = "Outlook", ["ONENOTE"] = "OneNote", ["MSACCESS"] = "Access",
        ["MSPUB"] = "Publisher", ["VISIO"] = "Visio", ["WINPROJ"] = "Project", ["lync"] = "Skype for Business",
    };

    [GeneratedRegex(@"([0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})/?$")] private static partial Regex ChannelGuid();

    /// <summary>Kanal aus der Adresse, z. B. http://officecdn.microsoft.com/pr/492350f6-…; eine eigene Quelle im Firmennetz ergibt null.</summary>
    internal static string? Channel(string? address)
        => address is not null && ChannelGuid().Match(address.Trim()) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    public static OfficeDto? Read() => OperatingSystem.IsWindows() ? ReadWindows() : null;

    [SupportedOSPlatform("windows")]
    private static OfficeDto? ReadWindows()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var config = machine.OpenSubKey(Root + @"\Configuration");
        string? Text(string name) => config?.Text(name)?.Trim() is { Length: > 0 } t ? t : null;
        if (Text("VersionToReport") is not { } version || Text("ProductReleaseIds") is not { } products) return null;
        using var policy = machine.OpenSubKey(Policy);
        var blocked = policy?.GetValue("enableautomaticupdates") is 0 ? "policy" : Text("UpdatesEnabled")?.Equals("False", StringComparison.OrdinalIgnoreCase) == true ? "off" : null;
        return new OfficeDto(products, version, Channel(Text("UpdateChannel") ?? Text("CDNBaseUrl")), Text("Platform"), blocked);
    }

    /// <summary>Stößt das Update an, wartet auf die neue Version und schließt dabei keine Programme.</summary>
    public static async Task<string?> RunAsync(Action<string> log)
    {
        if (!OperatingSystem.IsWindows() || ReadWindows() is not { } before) return "Microsoft 365 bzw. Office ist auf diesem Gerät nicht als Klick-und-Los-Version installiert.";
        if (before.Blocked == "policy") return "Eine Gruppenrichtlinie schaltet Office-Updates ab. Bastion ändert daran nichts.";
        if (before.Blocked == "off") return "Updates sind in Office abgeschaltet (Datei, Konto, Updateoptionen). Bastion ändert daran nichts.";
        var tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "microsoft shared", "ClickToRun", "OfficeC2RClient.exe");
        if (!File.Exists(tool)) return "Das Update-Programm von Office (OfficeC2RClient.exe) fehlt.";
        log($"Installiert: {before.Version}. Office sucht und lädt das Update im Hintergrund …");
        using (var p = VerboseLog.Start(new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "/update", "user", "updatepromptuser=false", "forceappshutdown=false", "displaylevel=false" } }))
        {
            using var start = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            // Das Programm gibt den Auftrag nur an den Office-Dienst weiter; ob es noch läuft, sagt nichts über das Update.
            try { await p!.WaitForExitAsync(start.Token); } catch (OperationCanceledException) { }
        }
        var end = DateTime.UtcNow.AddMinutes(45);
        while (DateTime.UtcNow < end)
        {
            await Task.Delay(TimeSpan.FromSeconds(15));
            if (ReadWindows() is { } now && LooseVersion.IsNewer(now.Version, before.Version)) { log($"Aktualisiert auf {now.Version}."); return null; }
            if (Ready() && Open() is { Count: > 0 } open)
                return $"Das Update ist geladen, aber noch nicht eingespielt: {string.Join(", ", open)} {(open.Count == 1 ? "ist" : "sind")} geöffnet. Office spielt es ein, sobald alles geschlossen ist.";
        }
        return Open() is { Count: > 0 } still
            ? $"Noch nicht aktualisiert, {string.Join(", ", still)} {(still.Count == 1 ? "ist" : "sind")} geöffnet. Office macht im Hintergrund weiter."
            : "Office hat in 45 Minuten keine neuere Version eingespielt. Das Update läuft vielleicht noch im Hintergrund, oder Microsoft hat es für dieses Gerät noch nicht freigegeben.";
    }

    /// <summary>Office merkt sich hier ein geladenes Update, das auf geschlossene Programme wartet.</summary>
    [SupportedOSPlatform("windows")]
    private static bool Ready()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var updates = machine.OpenSubKey(Root + @"\Updates");
        return updates?.Text("UpdatesReadyToApply") is string { Length: > 0 };
    }

    private static List<string> Open()
        => Process.GetProcesses().Select(p => { using (p) return Apps.GetValueOrDefault(p.ProcessName); }).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
}
