using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Dienste auflisten und starten, stoppen oder neu starten (Windows: Dienststeuerung, Linux: systemd, Mac: launchd).</summary>
public static class ServiceActions
{
    /// <summary>Den eigenen Dienst nicht über die Oberfläche stoppen, sonst ist das Gerät nicht mehr erreichbar.</summary>
    private static readonly string[] Protected = ["BastionAgent", "bastion-agent", "de.bastion-rmm.agent"];

    /// <summary>Für die Inventarisierung: Liste oder null, wenn das System nicht unterstützt wird.</summary>
    public static IReadOnlyList<ServiceDto>? Collect()
        => OperatingSystem.IsWindows() ? WindowsList() : OperatingSystem.IsLinux() ? LinuxList() : OperatingSystem.IsMacOS() ? MacServices.List() : null;

    public static AgentActionResult List()
    {
        if (Collect() is not { } list) return new AgentActionResult(false, "Dienste gibt es auf diesem System nicht.");
        return new AgentActionResult(true, $"{list.Count} Dienste", JsonSerializer.Serialize(list, JsonSerializerOptions.Web));
    }

    public static async Task<AgentActionResult> ControlAsync(IReadOnlyDictionary<string, string> args, string by = "")
    {
        var name = args.TryGetValue("name", out var n) ? n.Trim() : "";
        var op = args.TryGetValue("op", out var o) ? o : "";
        if (op is "deleted" or "restore")
        {
            try { return await ServiceRemoval.RunAsync(op, "", args.GetValueOrDefault("id") ?? "", by); }
            catch (Exception ex) when (Known(ex)) { return new AgentActionResult(false, $"Fehlgeschlagen: {(ex.InnerException ?? ex).Message}"); }
        }
        // Unter Windows gehört „$“ bei benannten Instanzen vom SQL Server zum Namen.
        if (name.Length is 0 or > 256 || name[0] == '-' || name.Any(c => char.IsControl(c) || c is '"' or '\'' or ';' or '&' or '|' or '`' || c == '$' && !OperatingSystem.IsWindows()))
            return new AgentActionResult(false, "Ungültiger Dienstname.");
        if (op == "starttype") return await StartTypeAsync(name, args.GetValueOrDefault("type") ?? "");
        if (op is not ("start" or "stop" or "restart" or "inspect" or "delete")) return new AgentActionResult(false, "Unbekannte Aktion.");
        if (op is "stop" or "restart" && IsProtected(name))
            return new AgentActionResult(false, "Den Bastion-Agent selbst kann man hier nicht stoppen. Neustart geht über „Agent aktualisieren“ bzw. das Gerät.");
        try
        {
            if (op is "inspect" or "delete") return await ServiceRemoval.RunAsync(op, name, "", by);
            if (OperatingSystem.IsWindows()) return await WindowsControlAsync(name, op);
            if (OperatingSystem.IsLinux()) return await LinuxControlAsync(name, op);
            if (OperatingSystem.IsMacOS()) return await MacServices.ControlAsync(name, op);
            return new AgentActionResult(false, "Nicht unterstützt.");
        }
        catch (Exception ex) when (Known(ex)) { return new AgentActionResult(false, $"Fehlgeschlagen: {(ex.InnerException ?? ex).Message}"); }
    }

    private static bool Known(Exception ex) => ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException or ManagementException or IOException or UnauthorizedAccessException or System.Security.SecurityException;

    internal static Task<AgentActionResult> StopAsync(string name)
        => OperatingSystem.IsWindows() ? WindowsControlAsync(name, "stop") : OperatingSystem.IsMacOS() ? MacServices.ControlAsync(name, "stop") : LinuxControlAsync(name, "stop");

    internal static bool IsProtected(string name) => Protected.Any(p => p.Equals(name.Replace(".service", ""), StringComparison.OrdinalIgnoreCase));

    // ---- Starttyp (ab 0.46.0) ----
    /// <summary>Befehl für den neuen Starttyp; null, wenn es ihn auf dem System nicht gibt. Unter Linux nur Autostart an (auto) oder aus (manual).</summary>
    internal static string[]? StartTypeCommand(bool windows, string name, string type) => (windows, type) switch
    {
        (true, "auto") => ["config", name, "start=", "auto"],
        (true, "delayed") => ["config", name, "start=", "delayed-auto"],
        (true, "manual") => ["config", name, "start=", "demand"],
        (true, "disabled") => ["config", name, "start=", "disabled"],
        (false, "auto") => ["enable", name],
        (false, "manual") => ["disable", name],
        _ => null,
    };

    private static async Task<AgentActionResult> StartTypeAsync(string name, string type)
    {
        var windows = OperatingSystem.IsWindows();
        if (!windows && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return new AgentActionResult(false, "Nicht unterstützt.");
        if (IsProtected(name)) return new AgentActionResult(false, "Der Starttyp des Bastion-Agents lässt sich hier nicht ändern, sonst wäre das Gerät nach einem Neustart nicht mehr erreichbar.");
        if (OperatingSystem.IsMacOS()) return await MacServices.StartTypeAsync(name, type);
        if (StartTypeCommand(windows, name, type) is not { } command) return new AgentActionResult(false, "Diesen Starttyp gibt es hier nicht.");
        var (code, output) = await ExecuteAsync(windows ? Path.Combine(Environment.SystemDirectory, "sc.exe") : "systemctl", command);
        if (code != 0) return new AgentActionResult(false, $"Starttyp von „{name}“ nicht geändert: {(output.Length > 300 ? output[..300] : output)}");
        // systemctl meldet auch dann Erfolg, wenn die Unit gar keinen Autostart kennt (static).
        if (!windows)
        {
            var state = (await ExecuteAsync("systemctl", ["is-enabled", name])).Output.Split('\n')[0].Trim();
            if ((state == "enabled") != (type == "auto")) return new AgentActionResult(false, $"Der Autostart von „{name}“ lässt sich nicht ändern (systemd meldet „{state}“).");
            return new AgentActionResult(true, type == "auto" ? $"Autostart von „{name}“ eingeschaltet." : $"Autostart von „{name}“ ausgeschaltet.");
        }
        var label = type switch { "auto" => "Automatisch", "delayed" => "Automatisch (verzögert)", "manual" => "Manuell", _ => "Deaktiviert" };
        return new AgentActionResult(true, $"Starttyp von „{name}“ ist jetzt „{label}“.");
    }

    internal static async Task<(int Code, string Output)> ExecuteAsync(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException($"{file} ließ sich nicht starten.");
        var stderr = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) { p.Kill(); throw new TimeoutException($"{Path.GetFileName(file)} hat nicht rechtzeitig geantwortet."); }
        var error = (await stderr).Trim();
        return (p.ExitCode, p.ExitCode != 0 && error.Length > 0 ? error : (await stdout).Trim());
    }

    // ---- Windows ----
    [SupportedOSPlatform("windows")]
    private static List<ServiceDto> WindowsList()
    {
        using var searcher = new ManagementObjectSearcher("SELECT Name, DisplayName, State, StartMode, DelayedAutoStart, ProcessId, Description, PathName FROM Win32_Service");
        var list = new List<ServiceDto>();
        foreach (var s in searcher.Get())
        {
            var start = (s.Text("StartMode") ?? "").ToLowerInvariant() switch
            {
                "auto" => s["DelayedAutoStart"] is true ? "delayed" : "auto",
                "manual" => "manual",
                "disabled" => "disabled",
                "boot" => "boot",
                "system" => "system",
                var other => other,
            };
            var state = (s.Text("State") ?? "").ToLowerInvariant() switch
            {
                "running" => "running",
                "stopped" => "stopped",
                "start pending" => "starting",
                "stop pending" => "stopping",
                "paused" => "paused",
                var other => other.Replace(' ', '-'),
            };
            list.Add(new ServiceDto(s.Text("Name") ?? "", s.Text("DisplayName") ?? "", state, start,
                Convert.ToInt32(s["ProcessId"] ?? 0), Clip(s.Text("Description")), ServiceRemoval.LockedWindows(s) is null ? true : null));
        }
        return list.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> WindowsControlAsync(string name, string op)
    {
        // Steuerung über die WMI-Methoden: kommt ohne weiteres Paket aus und liefert klare Fehlercodes.
        using var service = new ManagementObject($"Win32_Service.Name='{name.Replace("'", "")}'");
        service.Get();
        var display = service.Text("DisplayName") ?? name;
        if (op is "stop" or "restart")
        {
            if (service.Text("State") != "Stopped")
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
            if (service.Text("State") == state) return true;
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
        return list.Values.Select(s => ServiceRemoval.LockedFile("/etc/systemd/system/" + s.Name) is null ? s with { Own = true } : s).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();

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
        using var p = VerboseLog.Start(psi)!;
        var err = await p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000)) { p.Kill(); return new AgentActionResult(false, "systemctl hat nicht rechtzeitig geantwortet."); }
        return p.ExitCode == 0
            ? new AgentActionResult(true, op switch { "start" => $"„{name}“ gestartet.", "stop" => $"„{name}“ gestoppt.", _ => $"„{name}“ neu gestartet." })
            : new AgentActionResult(false, $"systemctl {op} fehlgeschlagen: {err.Trim()}");
    }

    internal static string Run(string file, string args)
    {
        try
        {
            using var p = VerboseLog.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEnd();
            // Die Ausgabe kann halb sein. Nur wenn es das Programm nicht gibt, fehlt auch nichts.
            if (!p.WaitForExit(15_000) || p.ExitCode != 0) Platform.Gaps.Note();
            return output;
        }
        catch (System.ComponentModel.Win32Exception) { return ""; }
    }

    private static string? Clip(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Length > 400 ? s[..400] + " …" : s.Trim();
}
