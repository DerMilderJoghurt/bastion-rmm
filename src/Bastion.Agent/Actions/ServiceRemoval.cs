using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Dienste löschen und zurückholen (ab 0.79.0). Gelöscht wird nur der Eintrag, das Programm bleibt liegen. Vorher sichert der Agent den
/// Registrierungsschlüssel bzw. die Datei des Dienstes. Was zu Windows, zur Distribution, zu macOS oder zu Bastion gehört, ist gesperrt:
/// Ohne solche Dienste startet das Gerät im Zweifel nicht mehr.
/// </summary>
public static class ServiceRemoval
{
    private const string Kind = "services", UnitFolder = "/etc/systemd/system", DaemonFolder = "/Library/LaunchDaemons";

    /// <summary>Sicherung eines Dienstes. Unter Windows Tree, sonst Files (Pfad und Inhalt).</summary>
    internal sealed record Saved(string Name, string Display, string? Program, string StartType, bool Running, RegistryTree? Tree = null, Dictionary<string, string>? Files = null, bool Enabled = false);

    public static async Task<AgentActionResult> RunAsync(string op, string name, string id, string by)
    {
        switch (op)
        {
            case "inspect":
                return new(true, "", JsonSerializer.Serialize(await InspectAsync(name), JsonSerializerOptions.Web));
            case "deleted":
                var list = Backups.List<Saved>(Kind).Select(b => new DeletedServiceDto(b.Id, b.Data.Name, b.Data.Display, b.Data.Program, b.Utc, b.By)).ToList();
                return new(true, $"{list.Count}", JsonSerializer.Serialize(list, JsonSerializerOptions.Web));
            case "restore":
                if (Backups.Find<Saved>(Kind, id) is not { } saved) return new(false, "Diese Sicherung gibt es nicht mehr.");
                var error = OperatingSystem.IsWindows() ? await RestoreWindowsAsync(saved.Data) : await RestoreFilesAsync(saved.Data);
                if (error is { Length: > 0 }) return new(false, $"„{saved.Data.Display}“ ließ sich nicht wiederherstellen: {error}");
                Backups.Remove(Kind, id);
                return new(true, $"„{saved.Data.Display}“ ist wieder da." + Password(saved.Data));
            case "delete":
                var info = await InspectAsync(name);
                if (info.Locked is { } locked) return new(false, locked);
                foreach (var need in info.Needed.Where(n => n.Running)) await StopAsync(need.Name);
                await StopAsync(info.Name);
                var backup = Save(info);
                Backups.Save(Kind, by, backup);
                await RemoveAsync(info.Name);
                return new(true, $"Dienst „{info.Display}“ gelöscht. Das Programm liegt noch auf dem Gerät, zurückholen lässt er sich unter „Gelöschte Dienste“.");
            default:
                return new(false, "Unbekannte Aktion.");
        }
    }

    /// <summary>Das Kennwort eines eigenen Kontos kennt nur Windows, es lässt sich nicht mitsichern.</summary>
    private static string Password(Saved s)
        => OwnAccount(s.Tree?.Values.FirstOrDefault(v => v.Name.Equals("ObjectName", StringComparison.OrdinalIgnoreCase))?.Text) is { } account
            ? $" Er läuft unter dem Konto „{account}“, dessen Kennwort ist am Gerät neu einzutragen." : "";

    internal static string? OwnAccount(string? account)
        => string.IsNullOrWhiteSpace(account) || account.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase) || account.EndsWith('$')
            || account.StartsWith("NT ", StringComparison.OrdinalIgnoreCase) ? null : account;

    /// <summary>Alles für die Rückfrage: Programm, abhängige Dienste und warum es nicht geht.</summary>
    internal static async Task<ServiceInfoDto> InspectAsync(string name)
    {
        if (OperatingSystem.IsWindows()) return InspectWindows(name);
        if (OperatingSystem.IsMacOS())
        {
            var job = MacServices.Find(name);
            var service = MacServices.List().FirstOrDefault(s => s.Name == name);
            return new(name, name, job?.Program, job?.Program is { } p ? File.Exists(p) : null, null, service?.Status == "running", [], job is null ? "Diesen Dienst gibt es nicht mehr." : LockedFile(job.Path));
        }
        var unit = name.EndsWith(".service", StringComparison.Ordinal) ? name : name + ".service";
        var shown = (await ServiceActions.ExecuteAsync("systemctl", ["show", unit, "-p", "LoadState,ActiveState,Description,FragmentPath,ExecStart,User"])).Output.Split('\n')
            .Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1].Trim());
        if (shown.GetValueOrDefault("LoadState") == "not-found") return new(unit, unit, null, null, null, false, [], "Diesen Dienst gibt es nicht mehr.");
        var program = ExecPath(shown.GetValueOrDefault("ExecStart") ?? "");
        var needs = (await ServiceActions.ExecuteAsync("systemctl", ["show", unit, "-p", "RequiredBy,RequisiteOf,BoundBy"])).Output.Split('\n')
            .SelectMany(l => l[(l.IndexOf('=') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(u => u.EndsWith(".service", StringComparison.Ordinal)).Distinct().Take(50).ToList();
        var needed = new List<ServiceNeedDto>();
        foreach (var n in needs) needed.Add(new(n, n, (await ServiceActions.ExecuteAsync("systemctl", ["is-active", n])).Code == 0));
        return new(unit, shown.GetValueOrDefault("Description") is { Length: > 0 } d ? d : unit, program, program is null ? null : File.Exists(program),
            shown.GetValueOrDefault("User") is { Length: > 0 } user ? user : null, shown.GetValueOrDefault("ActiveState") is "active" or "activating", needed, LockedFile(shown.GetValueOrDefault("FragmentPath") ?? ""));
    }

    /// <summary>„{ path=/usr/bin/x ; argv[]=… }“ aus systemctl show.</summary>
    internal static string? ExecPath(string exec)
    {
        var at = exec.IndexOf("path=", StringComparison.Ordinal);
        if (at < 0) return null;
        var end = exec.IndexOf(" ;", at, StringComparison.Ordinal);
        return end < 0 ? null : exec[(at + 5)..end].Trim();
    }

    /// <summary>Unter Linux und auf dem Mac entscheidet der Ort der Datei: Nur was jemand selbst dort abgelegt hat, lässt sich löschen.</summary>
    internal static string? LockedFile(string path)
    {
        var mac = OperatingSystem.IsMacOS();
        var file = Path.GetFileName(path);
        if (Path.GetDirectoryName(path) != (mac ? DaemonFolder : UnitFolder))
            return mac ? "Dieser Dienst gehört zu macOS und lässt sich nicht löschen." : "Dieser Dienst gehört zur Distribution oder zu einem installierten Paket. Lösche dafür das Paket.";
        if (ServiceActions.IsProtected(Path.GetFileNameWithoutExtension(file))) return "Der Bastion-Agent lässt sich hier nicht löschen.";
        if (mac && file.StartsWith("com.apple.", StringComparison.Ordinal)) return "Dieser Dienst gehört zu macOS und lässt sich nicht löschen.";
        if (file.StartsWith("snap.", StringComparison.Ordinal) || file.StartsWith("snap-", StringComparison.Ordinal)) return "Diesen Dienst verwaltet Snap. Lösche dafür das Snap.";
        try { return new FileInfo(path) is { Exists: true, LinkTarget: null } ? null : "Dieser Dienst ist nur eine Verknüpfung auf einen anderen."; }
        catch (IOException) { return "Die Datei des Dienstes ist nicht lesbar."; }
    }

    private static async Task StopAsync(string name)
    {
        var result = await ServiceActions.StopAsync(name);
        if (!result.Ok) throw new InvalidOperationException(result.Message);
    }

    private static Saved Save(ServiceInfoDto info)
    {
        if (OperatingSystem.IsWindows()) return SaveWindows(info);
        var files = new Dictionary<string, string>();
        var path = OperatingSystem.IsMacOS() ? MacServices.Find(info.Name)!.Path : Path.Combine(UnitFolder, info.Name);
        // Eine .plist kann binär sein.
        files[path] = Convert.ToBase64String(File.ReadAllBytes(path));
        if (Directory.Exists(path + ".d")) foreach (var f in Directory.GetFiles(path + ".d")) files[f] = Convert.ToBase64String(File.ReadAllBytes(f));
        var enabled = OperatingSystem.IsMacOS() || ServiceActions.Run("systemctl", $"is-enabled {info.Name}").Trim() == "enabled";
        return new(info.Name, info.Display, info.Program, enabled ? "auto" : "manual", info.Running, Files: files, Enabled: enabled);
    }

    private static async Task RemoveAsync(string name)
    {
        if (OperatingSystem.IsWindows()) { RemoveWindows(name); return; }
        if (OperatingSystem.IsMacOS()) { File.Delete(MacServices.Find(name)!.Path); return; }
        await ServiceActions.ExecuteAsync("systemctl", ["disable", name]);
        var path = Path.Combine(UnitFolder, name);
        File.Delete(path);
        if (Directory.Exists(path + ".d")) Directory.Delete(path + ".d", recursive: true);
        await ServiceActions.ExecuteAsync("systemctl", ["daemon-reload"]);
        await ServiceActions.ExecuteAsync("systemctl", ["reset-failed", name]);
    }

    private static async Task<string?> RestoreFilesAsync(Saved s)
    {
        var mac = OperatingSystem.IsMacOS();
        var root = mac ? DaemonFolder : UnitFolder;
        var main = s.Files?.Keys.FirstOrDefault(f => Path.GetDirectoryName(f) == root);
        if (main is null) return "Die Sicherung ist unvollständig.";
        if (File.Exists(main)) return "Einen Dienst mit diesem Namen gibt es inzwischen wieder.";
        foreach (var (path, content) in s.Files!.Where(f => f.Key.StartsWith(root + "/", StringComparison.Ordinal)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, Convert.FromBase64String(content));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        if (mac)
        {
            var (code, output) = await ServiceActions.ExecuteAsync("/bin/launchctl", ["bootstrap", "system", main]);
            return code == 0 ? null : MacServices.Explain(code, output);
        }
        await ServiceActions.ExecuteAsync("systemctl", ["daemon-reload"]);
        if (s.Enabled) await ServiceActions.ExecuteAsync("systemctl", ["enable", s.Name]);
        if (s.Running) await ServiceActions.ExecuteAsync("systemctl", ["start", "--no-block", s.Name]);
        return null;
    }

    // ---- Windows ----
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services\";

    /// <summary>Programm aus „PathName“: in Anführungszeichen oder bis zur ersten Endung .exe. null = nicht zu erkennen.</summary>
    internal static string? ProgramOf(string? command)
    {
        var c = command?.Trim() ?? "";
        if (c.StartsWith('"')) return c.IndexOf('"', 1) is > 1 and var end ? c[1..end] : null;
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 && (exe + 4 == c.Length || c[exe + 4] == ' ') ? c[..(exe + 4)] : null;
    }

    /// <summary>
    /// Warum ein Dienst von Windows gesperrt ist, sonst null. Programme im Windows-Ordner sind nur frei, wenn sie nachweislich von einem
    /// anderen Hersteller stammen, etwa ein Treiber oder ein liegen gebliebenes Werkzeug.
    /// </summary>
    internal static string? LockedWindows(string name, string? program, string windows, bool guarded, bool perUser, Func<string, string?> company)
    {
        const string System = "Dieser Dienst gehört zu Windows und lässt sich nicht löschen.";
        if (ServiceActions.IsProtected(name)) return "Der Bastion-Agent lässt sich hier nicht löschen.";
        if (guarded) return "Windows schützt diesen Dienst, zum Beispiel als Virenschutz. Deinstalliere dafür das Programm.";
        if (perUser) return "Windows legt diesen Dienst bei jeder Anmeldung neu an.";
        if (program is null) return "Das Programm des Dienstes ist nicht zu erkennen, zur Sicherheit bleibt er gesperrt.";
        var path = program.Replace('/', '\\');
        if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path[4..];
        if (path.Contains(@"\Windows Defender", StringComparison.OrdinalIgnoreCase)) return System;
        if (!path.StartsWith(windows.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase)) return null;
        if (path.EndsWith(@"\svchost.exe", StringComparison.OrdinalIgnoreCase)) return System;
        return company(path) is { Length: > 0 } c && !c.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) ? null : System;
    }

    [SupportedOSPlatform("windows")]
    internal static string? CompanyOf(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path).CompanyName?.Replace("\0", "").Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <param name="service">Name, PathName und ServiceType aus Win32_Service.</param>
    [SupportedOSPlatform("windows")]
    internal static string? LockedWindows(ManagementBaseObject service)
    {
        var name = service.Text("Name") ?? "";
        using var key = Registry.LocalMachine.OpenSubKey(ServicesKey + name);
        var type = key?.GetValue("Type") is int t ? t : 0;
        return LockedWindows(name, ProgramOf(Environment.ExpandEnvironmentVariables(service.Text("PathName") ?? "")), Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            key?.GetValue("LaunchProtected") is > 0, (type & 0xC0) != 0, CompanyOf);
    }

    [SupportedOSPlatform("windows")]
    private static ServiceInfoDto InspectWindows(string name)
    {
        var services = new Dictionary<string, (string Display, bool Running)>(StringComparer.OrdinalIgnoreCase);
        ServiceInfoDto? found = null;
        using (var searcher = new ManagementObjectSearcher("SELECT Name, DisplayName, State, StartName, PathName FROM Win32_Service"))
            foreach (var s in searcher.Get())
            {
                var (n, display, running) = (s.Text("Name") ?? "", s.Text("DisplayName") ?? "", s.Text("State") is not "Stopped");
                services[n] = (display, running);
                if (!n.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                var program = ProgramOf(Environment.ExpandEnvironmentVariables(s.Text("PathName") ?? ""));
                found = new(n, display.Length > 0 ? display : n, program, program is null ? null : File.Exists(program), s.Text("StartName"), running, [], LockedWindows(s));
            }
        if (found is null) return new(name, name, null, null, null, false, [], "Diesen Dienst gibt es nicht mehr.");
        // Wer ihn braucht, auch über Umwege. Das Äußerste zuerst, damit sich alles der Reihe nach beenden lässt.
        var needs = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        using (var all = Registry.LocalMachine.OpenSubKey(ServicesKey.TrimEnd('\\')))
            foreach (var n in services.Keys)
            {
                using var key = all?.OpenSubKey(n);
                if (key?.GetValue("DependOnService") is string[] { Length: > 0 } on) needs[n] = on;
            }
        return found with { Needed = Dependents(found.Name, needs).Select(n => new ServiceNeedDto(n, services[n].Display, services[n].Running)).ToList() };
    }

    internal static List<string> Dependents(string name, IReadOnlyDictionary<string, string[]> needs)
    {
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        Visit(name);
        return order;
        void Visit(string on)
        {
            foreach (var n in needs.Where(p => p.Value.Contains(on, StringComparer.OrdinalIgnoreCase)).Select(p => p.Key).Order(StringComparer.OrdinalIgnoreCase))
                if (seen.Add(n)) { Visit(n); order.Add(n); }
        }
    }

    [SupportedOSPlatform("windows")]
    private static Saved SaveWindows(ServiceInfoDto info)
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServicesKey + info.Name) ?? throw new InvalidOperationException("Der Eintrag des Dienstes ist nicht lesbar.");
        return new(info.Name, info.Display, info.Program, "", info.Running, RegistryTree.Read(key, info.Name));
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveWindows(string name)
    {
        using var manager = new Handle(OpenSCManager(null, null, 0x1));
        using var service = new Handle(OpenService(manager.Value, name, 0x10000));
        if (!DeleteService(service.Value))
        {
            var code = Marshal.GetLastWin32Error();
            throw new InvalidOperationException(code == 1072 ? "Windows hat ihn schon zum Löschen vorgemerkt. Er verschwindet, sobald niemand mehr die Diensteverwaltung offen hat, spätestens nach einem Neustart." : new Win32Exception(code).Message);
        }
    }

    [SupportedOSPlatform("windows")]
    private static Task<string?> RestoreWindowsAsync(Saved s) => Task.Run(() =>
    {
        if (s.Tree is not { } tree) return "Die Sicherung ist unvollständig.";
        var text = (string n) => tree.Values.FirstOrDefault(v => v.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Text;
        var number = (string n, long or) => tree.Values.FirstOrDefault(v => v.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Number ?? or;
        using (var there = Registry.LocalMachine.OpenSubKey(ServicesKey + s.Name))
            if (there is not null) return "Einen Dienst mit diesem Namen gibt es schon oder er ist erst nach einem Neustart ganz gelöscht.";
        using (var manager = new Handle(OpenSCManager(null, null, 0x2)))
        {
            // Erst anlegen, damit Windows ihn ohne Neustart kennt, dann den Rest unverändert zurückschreiben.
            var account = text("ObjectName");
            using var service = new Handle(CreateService(manager.Value, s.Name, s.Display, 0xF01FF, (uint)number("Type", 0x10) & 0x1FF, (uint)number("Start", 3), (uint)number("ErrorControl", 1),
                text("ImagePath") ?? "", null, 0, null, string.IsNullOrEmpty(account) ? null : account, null));
        }
        using var key = Registry.LocalMachine.OpenSubKey(ServicesKey + s.Name, writable: true);
        if (key is null) return "Windows hat den Eintrag nicht angelegt.";
        tree.Write(key);
        return (string?)null;
    });

    private sealed class Handle : IDisposable
    {
        public nint Value { get; }
        public Handle(nint value) => Value = value != 0 ? value : throw new Win32Exception(Marshal.GetLastWin32Error());
        public void Dispose() { if (OperatingSystem.IsWindows()) CloseServiceHandle(Value); }
    }

    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenService(nint manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteService(nint service);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseServiceHandle(nint handle);
    [DllImport("advapi32.dll", EntryPoint = "CreateServiceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateService(nint manager, string name, string display, uint access, uint type, uint start, uint error, string path, string? group, nint tag, string? depends, string? account, string? password);
}
