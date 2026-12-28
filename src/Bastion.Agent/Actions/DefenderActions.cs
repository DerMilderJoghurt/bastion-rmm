using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Ausnahmen in Microsoft Defender Antivirus anlegen und entfernen (ab 0.80.0), mit den Befehlen von Windows. Was eine Richtlinie oder Intune festlegt, bleibt
/// unangetastet, und den Manipulationsschutz umgeht der Agent nicht: Verhindert er die Änderung, sagt die Antwort das.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class DefenderActions
{
    private const string Local = @"SOFTWARE\Microsoft\Windows Defender", Policy = @"SOFTWARE\Policies\Microsoft\Windows Defender";

    private const string Script = """
        if (-not (Get-Command Add-MpPreference -ErrorAction SilentlyContinue)) { 'missing'; exit 0 }
        $status = $null; try { $status = Get-MpComputerStatus } catch { }
        if (-not $status -or -not $status.AMServiceEnabled) { 'off'; exit 0 }
        $name = @{ path = 'ExclusionPath'; extension = 'ExclusionExtension'; process = 'ExclusionProcess' }[$env:BASTION_ARG_KIND]
        $value = $env:BASTION_ARG_VALUE; $save = $env:BASTION_ARG_OP -eq 'save'
        $given = $value
        if (-not $save) { foreach ($x in @((Get-MpPreference).$name)) { if ($x -and $x.TrimStart('.') -eq $value.TrimStart('.')) { $given = $x } } }
        $args = @{ $name = $given }
        if ($save) { Add-MpPreference @args } else { Remove-MpPreference @args }
        $done = $false
        for ($i = 0; $i -lt 8 -and -not $done; $i++) {
            Start-Sleep -Milliseconds 400
            $there = @(@((Get-MpPreference).$name) | Where-Object { $_ -and $_.TrimStart('.') -eq $value.TrimStart('.') }).Count -gt 0
            $done = $there -eq $save
        }
        $(if ($done) { 'done' } else { 'ignored' }) + '|' + $status.AMRunningMode + '|' + $status.IsTamperProtected
        """;

    public static async Task<AgentActionResult> RunAsync(string op, string data)
    {
        if (op is not ("save" or "delete")) return new(false, "Diese Aktion kennt der Agent nicht.");
        var order = JsonSerializer.Deserialize<DefenderOrder>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        // Entfernen lässt sich auch, was heute nicht mehr durchginge.
        var value = op == "save" ? DefenderExclusions.Clean(order.Kind, order.Value) : (order.Value ?? "").Trim();
        if (op == "save" && DefenderExclusions.Error(order.Kind, value) is { } error) return new(false, error);
        if (DefenderExclusions.Label(order.Kind) is null || value.Length is 0 or > DefenderExclusions.MaxLength) throw new JsonException();

        var central = CentralOnly();
        if (op == "save" && central is not null) return new(false, central);
        if (op == "delete" && InPolicy(order.Kind, value) && !InKey(Local, order.Kind, value)) return new(false, "Diese Ausnahme legt eine Richtlinie fest. Entfernen lässt sie sich nur dort.");

        var r = await PowerShellRunner.RunAsync(Script, new Dictionary<string, string> { ["op"] = op, ["kind"] = order.Kind, ["value"] = value }, TimeSpan.FromSeconds(60));
        if (r.ExitCode != 0) return new(false, $"Defender hat die Änderung abgelehnt: {(r.Error.Length > 0 ? r.Error : $"Code {r.ExitCode}")}{(Protected() ? " Auf diesem Gerät ist der Manipulationsschutz an." : "")}");
        return Answer(op == "save", r.Output, central);
    }

    /// <param name="output">Letzte Zeile des Skripts: „done|Normal|True“.</param>
    internal static AgentActionResult Answer(bool save, string output, string? central)
    {
        var parts = output.Split('\n')[^1].Trim().Split('|');
        var (state, mode, tamper) = (parts[0], parts.ElementAtOrDefault(1) ?? "", parts.ElementAtOrDefault(2) == "True");
        if (state == "missing") return new(false, "Microsoft Defender ist auf diesem Gerät nicht installiert.");
        if (state == "off") return new(false, "Microsoft Defender läuft auf diesem Gerät nicht. Meist schützt dann ein anderer Virenschutz, der seine eigenen Ausnahmen hat.");
        if (state != "done")
            return new(false, (save ? "Defender hat die Ausnahme nicht übernommen." : "Defender führt die Ausnahme weiter auf.") + (central is not null ? " " + central : tamper ? " Vermutlich verhindert das der Manipulationsschutz oder eine Richtlinie deiner Organisation." : " Vermutlich legt eine Richtlinie die Ausnahmen fest."));
        var passive = mode.Contains("Passive", StringComparison.OrdinalIgnoreCase) || mode.Contains("SxS", StringComparison.OrdinalIgnoreCase) || mode.Contains("EDR", StringComparison.OrdinalIgnoreCase);
        return new(true, (save ? "Ausnahme eingetragen." : "Ausnahme entfernt.") + (passive ? " Defender läuft hier nur neben einem anderen Virenschutz. Der hat seine eigenen Ausnahmen." : ""));
    }

    /// <summary>
    /// Mit diesen Vorgaben gelten nur zentral festgelegte Ausnahmen. Windows nimmt eine eigene trotzdem erst einmal an und verwirft sie später wieder, deshalb sagt es
    /// der Agent gleich.
    /// </summary>
    internal static string? CentralOnly()
    {
        if (On(Policy, "DisableLocalAdminMerge") || On(Policy + @"\Policy Manager", "DisableLocalAdminMerge")) return "Eine Richtlinie lässt auf diesem Gerät nur zentral festgelegte Ausnahmen zu. Trag sie dort ein, wo die Richtlinie verwaltet wird.";
        return On(Local + @"\Features", "TPExclusions") ? "Der Manipulationsschutz schützt auf diesem Gerät auch die Ausnahmen. Sie lassen sich nur über Intune oder Configuration Manager ändern." : null;
    }

    private static bool Protected() => Value(Local + @"\Features", "TamperProtection") is 5;
    private static bool On(string path, string name) => Value(path, name) is 1;
    private static int? Value(string path, string name) { using var key = Open(path); return key?.GetValue(name) as int?; }

    private static RegistryKey? Open(string path)
    {
        try { return Registry.LocalMachine.OpenSubKey(path); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    private static bool InKey(string root, string kind, string value)
    {
        using var key = Open($@"{root}\Exclusions\{(kind switch { DefenderExclusions.Path => "Paths", DefenderExclusions.Extension => "Extensions", _ => "Processes" })}");
        return key?.GetValueNames().Any(n => Same(n, value)) == true;
    }

    private static bool InPolicy(string kind, string value)
    {
        if (InKey(Policy, kind, value)) return true;
        using var intune = Open(Policy + @"\Policy Manager");
        return (intune?.Text(kind switch { DefenderExclusions.Path => "ExcludedPaths", DefenderExclusions.Extension => "ExcludedExtensions", _ => "ExcludedProcesses" }) ?? "").Split('|').Any(n => Same(DefenderExclusions.WithoutValue(n.Trim()), value));
    }

    private static bool Same(string a, string b) => string.Equals(a.TrimStart('.'), b.TrimStart('.'), StringComparison.OrdinalIgnoreCase);
}
