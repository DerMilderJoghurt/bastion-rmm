using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Dienste auflisten und starten, stoppen oder neu starten (Windows: Dienststeuerung, Linux: systemd).</summary>
public static class ServiceActions
{
    /// <summary>Den eigenen Dienst nicht über die Oberfläche stoppen, sonst ist das Gerät nicht mehr erreichbar.</summary>
    private static readonly string[] Protected = ["BastionAgent", "bastion-agent"];

    /// <summary>Für die Inventarisierung: Liste oder null, wenn das System nicht unterstützt wird.</summary>
    public static IReadOnlyList<ServiceDto>? Collect()
        => OperatingSystem.IsWindows() ? WindowsList() : OperatingSystem.IsLinux() ? LinuxList() : null;

    public static AgentActionResult List()
    {
        IReadOnlyList<ServiceDto> list = OperatingSystem.IsWindows() ? WindowsList()
            : OperatingSystem.IsLinux() ? LinuxList()
            : [];
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return new AgentActionResult(false, "Dienste gibt es bisher nur unter Windows und Linux (systemd).");
        return new AgentActionResult(true, $"{list.Count} Dienste", JsonSerializer.Serialize(list, JsonSerializerOptions.Web));
    }

    public static async Task<AgentActionResult> ControlAsync(IReadOnlyDictionary<string, string> args)
    {
        var name = args.TryGetValue("name", out var n) ? n.Trim() : "";
        var op = args.TryGetValue("op", out var o) ? o : "";
        if (name.Length is 0 or > 256 || name.Any(c => char.IsControl(c) || c is '"' or '\'' or ';' or '&' or '|' or '`' or '$'))
            return new AgentActionResult(false, "Ungültiger Dienstname.");
        if (op is not ("start" or "stop" or "restart")) return new AgentActionResult(false, "Unbekannte Aktion.");
        if (op != "start" && Protected.Any(p => p.Equals(name.Replace(".service", ""), StringComparison.OrdinalIgnoreCase)))
            return new AgentActionResult(false, "Den Bastion-Agent selbst kann man hier nicht stoppen. Neustart geht über „Agent aktualisieren“ bzw. das Gerät.");
        try
        {
            if (OperatingSystem.IsWindows()) return await WindowsControlAsync(name, op);
            if (OperatingSystem.IsLinux()) return await LinuxControlAsync(name, op);
            return new AgentActionResult(false, "Nicht unterstützt.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException or ManagementException)
        {
            return new AgentActionResult(false, $"Fehlgeschlagen: {(ex.InnerException ?? ex).Message}");
        }
    }

    // ---- Windows ----
    [SupportedOSPlatform("windows")]
    private static List<ServiceDto> WindowsList()
    {
        using var searcher = new ManagementObjectSearcher("SELECT Name, DisplayName, State, StartMode, DelayedAutoStart, ProcessId, Description FROM Win32_Service");
        var list = new List<ServiceDto>();
        foreach (var s in searcher.Get())
        {
            var start = (s["StartMode"] as string ?? "").ToLowerInvariant() switch
            {
                "auto" => s["DelayedAutoStart"] is true ? "delayed" : "auto",
                "manual" => "manual",
                "disabled" => "disabled",
                "boot" => "boot",
                "system" => "system",
                var other => other,
            };
            var state = (s["State"] as string ?? "").ToLowerInvariant() switch
            {
                "running" => "running",
                "stopped" => "stopped",
                "start pending" => "starting",
                "stop pending" => "stopping",
                "paused" => "paused",
                var other => other.Replace(' ', '-'),
            };
            list.Add(new ServiceDto(s["Name"] as string ?? "", s["DisplayName"] as string ?? "", state, start,
                Convert.ToInt32(s["ProcessId"] ?? 0), Clip(s["Description"] as string)));
        }
        return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> WindowsControlAsync(string name, string op)
    {
        // Steuerung über die WMI-Methoden: kommt ohne weiteres Paket aus und liefert klare Fehlercodes.
        using var service = new ManagementObject($"Win32_Service.Name='{name.Replace("'", "")}'");
        service.Get();
        var display = service["DisplayName"] as string ?? name;
        if (op is "stop" or "restart")
        {
            if ((service["State"] as string) != "Stopped")
            {
                var code = Convert.ToUInt32(service.InvokeMethod("StopService", null));
                if (code is not (0 or 5)) return new AgentActionResult(false, $"Stoppen von „{display}“ fehlgeschlagen: {WmiError(code)}");
                if (!await WaitAsync(service, "Stopped")) return new AgentActionResult(false, $"„{display}“ hat nicht innerhalb von 30 Sekunden gestoppt.");
            }
            if (op == "stop") return new AgentActionResult(true, $"„{display}“ gestoppt.");
        }
        var start = Convert.ToUInt32(service.InvokeMethod("StartService", null));
        if (start is not (0 or 10)) return new AgentActionResult(false, $"Starten von „{display}“ fehlgeschlagen: {WmiError(start)}");
        await WaitAsync(service, "Running");
        return new AgentActionResult(true, op == "restart" ? $"„{display}“ neu gestartet." : $"„{display}“ gestartet.");
    }

    [SupportedOSPlatform("windows")]
    private static async Task<bool> WaitAsync(ManagementObject service, string state)
    {
        for (var i = 0; i < 60; i++)
        {
            service.Get();
            if ((service["State"] as string) == state) return true;
            await Task.Delay(500);
        }
        return false;
    }

    private static string WmiError(uint code) => code switch
    {
        2 => "Zugriff verweigert",
        3 => "abhängige Dienste laufen noch",
        4 => "ungültige Steuerung",
        5 => "Dienst nimmt die Steuerung gerade nicht an",
        7 => "Dienst hat nicht rechtzeitig reagiert",
        8 => "unbekannter Fehler",
        10 => "Dienst läuft bereits",
        14 => "Dienst ist deaktiviert",
        15 => "Anmeldung des Dienstes fehlgeschlagen",
        _ => $"Fehlercode {code}",
    };

    // ---- Linux (systemd) ----
    private static List<ServiceDto> LinuxList()
    {
        var units = Run("systemctl", "list-units --type=service --all --no-legend --no-pager --plain");
        var files = Run("systemctl", "list-unit-files --type=service --no-legend --no-pager --plain")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(f => f.Length >= 2)
            .GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.First()[1]);
        var list = new Dictionary<string, ServiceDto>();
        foreach (var line in units.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 4 || !f[0].EndsWith(".service")) continue;
            var status = f[3] switch { "running" => "running", "exited" or "dead" or "failed" => f[3] == "failed" ? "failed" : "stopped", "start" or "start-pre" or "start-post" => "starting", "stop" or "stop-sigterm" => "stopping", var o => o };
            list[f[0]] = new ServiceDto(f[0], f.Length > 4 ? f[4] : f[0], status, StartType(files.GetValueOrDefault(f[0])), 0, null);
        }
        foreach (var (unit, state) in files)
            if (!list.ContainsKey(unit) && !unit.Contains('@'))
                list[unit] = new ServiceDto(unit, unit, "stopped", StartType(state), 0, null);
        return list.Values.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();

        static string StartType(string? state) => state switch
        {
            "enabled" or "enabled-runtime" => "auto",
            "disabled" => "manual",
            "masked" or "masked-runtime" => "disabled",
            "static" or "indirect" or "generated" or "alias" => "manual",
            _ => "manual",
        };
    }

    private static async Task<AgentActionResult> LinuxControlAsync(string name, string op)
    {
        var psi = new ProcessStartInfo("systemctl") { RedirectStandardError = true, RedirectStandardOutput = true };
        psi.ArgumentList.Add(op);
        psi.ArgumentList.Add(name);
        using var p = Process.Start(psi)!;
        var err = await p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(); return new AgentActionResult(false, "systemctl hat nicht rechtzeitig geantwortet."); }
        return p.ExitCode == 0
            ? new AgentActionResult(true, op switch { "start" => $"„{name}“ gestartet.", "stop" => $"„{name}“ gestoppt.", _ => $"„{name}“ neu gestartet." })
            : new AgentActionResult(false, $"systemctl {op} fehlgeschlagen: {err.Trim()}");
    }

    private static string Run(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(15_000);
            return output;
        }
        catch (System.ComponentModel.Win32Exception) { return ""; }
    }

    private static string? Clip(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Length > 400 ? s[..400] + " …" : s.Trim();
}
