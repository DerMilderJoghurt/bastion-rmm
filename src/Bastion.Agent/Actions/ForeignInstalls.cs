using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;

namespace Bastion.Agent.Actions;

/// <summary>Ein laufendes Programm am Gerät.</summary>
internal sealed record RunningProgram(int Id, int Parent, string Name, string Command);

/// <summary>
/// Installiert am Gerät gerade jemand anderes (ab 0.84.0)? Windows Installer, winget, die Paketverwaltungen aus Erweiterungen, apt, dnf, zypper, pacman,
/// Homebrew und das Installationsprogramm des Mac lassen immer nur einen Vorgang zu, ein zweiter scheitert sofort.
/// </summary>
internal static partial class ForeignInstalls
{
    /// <summary>Name dessen, was gerade installiert, oder null.</summary>
    public static async Task<string?> FindAsync()
    {
        try
        {
            return await Task.Run(() => OperatingSystem.IsWindows() ? Windows() : OperatingSystem.IsMacOS() ? Find(MacPrograms(), Environment.ProcessId) : Linux());
        }
        // Lässt es sich nicht feststellen, zeigt es der Versuch selbst.
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    // ---------- Windows ----------

    [SupportedOSPlatform("windows")]
    private static string? Windows()
    {
        var installer = InstallerBusy();
        var programs = new List<RunningProgram>();
        using (var searcher = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, Name, CommandLine FROM Win32_Process"))
        using (var found = searcher.Get())
            foreach (var p in found.Cast<ManagementObject>())
                programs.Add(new RunningProgram(Convert.ToInt32(p["ProcessId"]), Convert.ToInt32(p["ParentProcessId"]), p.Text("Name") ?? "", p.Text("CommandLine") ?? ""));
        // Ein offener Einrichtungsassistent stört noch nicht, erst wenn er wirklich installiert.
        return Find(programs.Where(p => installer || !p.Name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)).ToList(), Environment.ProcessId, ProductName) ?? (installer ? "Windows Installer" : null);
    }

    /// <summary>Der Windows Installer hält diesen Mutex, solange er etwas einspielt oder entfernt.</summary>
    [SupportedOSPlatform("windows")]
    private static bool InstallerBusy()
    {
        try
        {
            if (!Mutex.TryOpenExisting(@"Global\_MSIExecute", out var mutex)) return false;
            using (mutex)
            {
                try { if (!mutex.WaitOne(0)) return true; }
                catch (AbandonedMutexException) { }
                mutex.ReleaseMutex();
                return false;
            }
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    [SupportedOSPlatform("windows")]
    private static string? ProductName(string code)
    {
        foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\" })
        {
            using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
            using var key = root.OpenSubKey(path + code);
            if (SoftwareActions.TrimText(key?.Text("DisplayName")) is { } name) return name;
        }
        return null;
    }

    // ---------- Linux und Mac ----------

    /// <summary>Wer eine dieser Dateien sperrt, ändert gerade Pakete. „apt update“ sperrt nur die Paketlisten und stört nicht.</summary>
    private static readonly string[] Locks = ["/var/lib/dpkg/lock-frontend", "/var/lib/dpkg/lock", "/var/cache/apt/archives/lock", "/var/lib/rpm/.rpm.lock", "/usr/lib/sysimage/rpm/.rpm.lock"];

    private static string? Linux()
    {
        var programs = LinuxPrograms();
        if (Find(programs, Environment.ProcessId) is { } found) return found;
        if (!File.Exists("/proc/locks")) return null;
        foreach (var id in Lockers(File.ReadLines("/proc/locks")))
        {
            if (Own(programs, id, Environment.ProcessId)) continue;
            try
            {
                foreach (var link in Directory.EnumerateFiles($"/proc/{id}/fd"))
                    if (new FileInfo(link).LinkTarget is { } target && Locks.Contains(target)) return programs.FirstOrDefault(p => p.Id == id)?.Name ?? "Paketverwaltung";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>„1: POSIX  ADVISORY  WRITE 1234 fd:01:131 0 EOF“ → 1234</summary>
    internal static IEnumerable<int> Lockers(IEnumerable<string> lines)
        => lines.Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(f => f.Length > 5 && f[3] == "WRITE" && f[1] != "->").Select(f => int.TryParse(f[4], out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();

    private static List<RunningProgram> LinuxPrograms()
    {
        var list = new List<RunningProgram>();
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), out var id)) continue;
            try
            {
                // „1234 (apt-get) S 1200 …“: Der Name darf selbst Klammern und Leerzeichen enthalten.
                var stat = File.ReadAllText(folder + "/stat");
                var end = stat.LastIndexOf(')');
                var name = stat[(stat.IndexOf('(') + 1)..end];
                list.Add(new RunningProgram(id, int.Parse(stat[(end + 2)..].Split(' ')[1]), name, File.ReadAllText(folder + "/cmdline").Replace('\0', ' ').Trim()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentOutOfRangeException) { }
        }
        return list;
    }

    private static List<RunningProgram> MacPrograms()
        => ParsePs(Platform.Inventory.SystemTool.Run("/bin/ps", "-axww", "-o", "pid=,ppid=,command="));

    internal static List<RunningProgram> ParsePs(string output)
        => output.Split('\n').Select(l => PsLine().Match(l)).Where(m => m.Success)
            .Select(m => new RunningProgram(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Value.Split(' ')[0].Split('/')[^1], m.Groups[3].Value.Trim())).ToList();

    // ---------- Auswertung ----------

    /// <summary>Was Bastion selbst gestartet hat, zählt nicht.</summary>
    internal static bool Own(IReadOnlyCollection<RunningProgram> programs, int id, int self)
    {
        for (var depth = 0; depth < 32 && id > 0; depth++)
        {
            if (id == self) return true;
            if (programs.FirstOrDefault(p => p.Id == id) is not { } program || program.Parent == id) return false;
            id = program.Parent;
        }
        return false;
    }

    /// <param name="product">Name eines Programms zu seinem MSI-Produktcode.</param>
    internal static string? Find(IReadOnlyCollection<RunningProgram> programs, int self, Func<string, string?>? product = null)
    {
        foreach (var p in programs)
            if (Installing(p, product) is { } name && !Own(programs, p.Id, self)) return name;
        return null;
    }

    private static string? Installing(RunningProgram p, Func<string, string?>? product)
    {
        var name = p.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p.Name[..^4].ToLowerInvariant() : p.Name.ToLowerInvariant();
        // Der Dienst selbst läuft als „msiexec /V“ noch lange nach der letzten Installation.
        if (name == "msiexec") return MsiTarget().Match(p.Command) is not { Success: true } m ? null
            : m.Groups["code"].Value is { Length: > 0 } code ? product?.Invoke(code) ?? "Windows Installer" : Label(m.Groups["file"].Value);
        if (name is "winget" or "choco") return PackageOf(p.Command) is not { } package ? null : (name == "winget" ? "Winget" : "Chocolatey") + (package.Length > 0 ? $" ({package})" : "");
        if (name is "apt" or "apt-get" or "aptitude") return AptVerb().IsMatch(p.Command) ? name : null;
        if (name is "dnf" or "dnf5" or "yum" or "zypper" or "microdnf" || name.StartsWith("python", StringComparison.Ordinal) && DnfScript().IsMatch(p.Command))
            return LinuxVerb().IsMatch(p.Command) ? name.StartsWith("python", StringComparison.Ordinal) ? "dnf" : name : null;
        return name switch
        {
            "dpkg" => p.Command.Contains(" -l", StringComparison.Ordinal) || p.Command.Contains("--print", StringComparison.Ordinal) || p.Command.Contains("--compare", StringComparison.Ordinal) ? null : "dpkg",
            "pacman" => PacmanVerb().IsMatch(p.Command) ? "pacman" : null,
            "installer" => p.Command.Contains("-pkg", StringComparison.Ordinal) ? Label(PkgFile().Match(p.Command).Groups[1].Value) : null,
            "softwareupdate" => SoftwareUpdateInstall().IsMatch(p.Command) ? "Softwareupdate von macOS" : null,
            "ruby" or "bash" or "brew" => BrewVerb().IsMatch(p.Command) ? "Homebrew" : null,
            _ => null,
        };
    }

    /// <summary>Paket aus „winget upgrade --id X“ oder „choco install X -y“, leer bei allen auf einmal. null, wenn der Befehl nur etwas auflistet.</summary>
    internal static string? PackageOf(string command)
    {
        var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.FindIndex(words, w => w.ToLowerInvariant() is "install" or "uninstall" or "upgrade" or "update");
        if (at < 0 || words.Any(w => w is "--noop" or "--what-if" or "--whatif")) return null;
        string? free = null;
        for (var i = at + 1; i < words.Length; i++)
        {
            if (words[i] is "--id" && i + 1 < words.Length) return words[i + 1].Trim('"');
            if (words[i] is "--all" or "-r" or "--recurse") return "";
            // „winget upgrade“ ohne Paket zeigt nur, was es gibt. Alles nach dem ersten Schalter kann dessen Wert sein.
            if (!words[i].StartsWith('-') && free is null && (i == at + 1 || words[i - 1] is "-y" or "-e" or "--exact" or "--silent" or "-h")) free = words[i].Trim('"');
        }
        return free;
    }

    /// <summary>Dateiname ohne Pfad und Endung, sonst das Installationsprogramm allgemein.</summary>
    private static string Label(string file)
    {
        var name = file.Trim('"', ' ').Split('\\', '/')[^1];
        return name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : name.Length > 0 ? name : "Installationsprogramm";
    }

    [GeneratedRegex(@"^\s*(\d+)\s+(\d+)\s+(.+)$")] private static partial Regex PsLine();
    [GeneratedRegex(@"\s[/-](?:i|x|p|package|uninstall|update|f[pecmsuaov]*)(?:\s+|(?=[""{]))(?:(?<code>\{[0-9A-F-]{36}\})|(?<file>""[^""]+""|\S+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex MsiTarget();
    [GeneratedRegex(@"\s/\S*/(?:dnf|dnf-3|yum)\s")] private static partial Regex DnfScript();
    // „apt update“ lädt nur die Listen.
    [GeneratedRegex(@"\s(?:install|reinstall|remove|purge|autoremove|upgrade|dist-upgrade|full-upgrade|safe-upgrade)(?:\s|$)")] private static partial Regex AptVerb();
    [GeneratedRegex(@"\s(?:install|reinstall|remove|autoremove|upgrade|update|up|dup|dist-upgrade|patch|in|rm)(?:\s|$)")] private static partial Regex LinuxVerb();
    [GeneratedRegex(@"\s-(?:S(?!s|i|l|g|w)|R|U)\w*")] private static partial Regex PacmanVerb();
    [GeneratedRegex(@"-pkg\s+(.+?)(?:\s+-\w|$)")] private static partial Regex PkgFile();
    [GeneratedRegex(@"\s(?:-i|--install|-ia|-iaR)\b")] private static partial Regex SoftwareUpdateInstall();
    [GeneratedRegex(@"brew(?:\.rb|\.sh)?\s+(?:install|reinstall|upgrade|uninstall|remove)\b")] private static partial Regex BrewVerb();
}
