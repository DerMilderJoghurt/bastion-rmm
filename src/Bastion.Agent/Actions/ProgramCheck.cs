using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Zweite Prüfung zum Versionsvergleich des Servers (ab 0.73.0): sieht am Gerät nach, ob ein betroffenes Programm wirklich da ist. Es wird nur
/// gelesen: Registrierung, Dateien und deren Version, Zustand der Pakete.
/// </summary>
internal static partial class ProgramCheck
{
    public static List<VulnCheckDto> Run(IReadOnlyList<VulnCheckRequestDto> items)
    {
        var packages = items.Any(i => i.Kind == "package") ? Packages(items.Where(i => i.Kind == "package").SelectMany(i => (i.Packages ?? i.Name).Split(' ')).Distinct().ToList()) : [];
        return items.Select(i =>
        {
            try
            {
                return i.Kind switch
                {
                    "package" => Package(i, packages),
                    "os" => System(i),
                    "portable" or "setup" => Found(i),
                    _ => Installed(i),
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or global::System.Security.SecurityException) { return new VulnCheckDto(i.Key, VulnCheckDto.Unknown, ["Nicht lesbar: " + ex.Message]); }
        }).ToList();
    }

    // ---- Windows und Mac: installierte Programme ----
    private static VulnCheckDto Installed(VulnCheckRequestDto item)
    {
        var steps = new List<string>();
        bool? entry = null, there = null, same = null;
        var parts = item.Key.Split('|');
        if (OperatingSystem.IsWindows() && parts.Length > 1)
        {
            entry = Registered(parts[0], parts[1], steps);
            if (Runtime(item.Name) is { } folder)
            {
                there = Directory.Exists(folder);
                steps.Add(there == true ? $"Ordner {folder} ist da" : $"Ordner {folder} gibt es nicht");
            }
            else if (item.Path is { Length: > 3 } path && File.Exists(path)) (there, same) = (true, FileVersion(path, item.Version, steps));
            else if (item.Path is { Length: > 3 } folderPath && Directory.Exists(folderPath))
            {
                there = Directory.EnumerateFileSystemEntries(folderPath).Any();
                steps.Add(there == true ? $"Ordner {folderPath} ist da" : $"Ordner {folderPath} ist leer");
            }
            else if (item.Path is { Length: > 3 }) { there = false; steps.Add($"{item.Path} gibt es nicht"); }
            if (there is null && parts[1].Length == 38 && parts[1][0] == '{')
            {
                var state = MsiQueryProductStateW(parts[1]);
                // 5: installiert, 1: nur angekündigt, sonst kennt der Windows Installer das Paket nicht (dann ist es ein anderes Setup).
                if (state == 5) { there = true; steps.Add("Windows Installer führt das Paket als installiert"); }
            }
        }
        else if (OperatingSystem.IsMacOS() && item.Path is { Length: > 1 } bundle)
        {
            there = Directory.Exists(bundle) || File.Exists(bundle);
            steps.Add(there == true ? $"{bundle} ist da" : $"{bundle} gibt es nicht");
            if (there == true && bundle.EndsWith(".app", StringComparison.Ordinal) && SoftwareActions.Run("defaults", $"read \"{bundle}/Contents/Info\" CFBundleShortVersionString").Trim() is { Length: > 0 } version)
            {
                same = Same(version, item.Version);
                steps.Add($"Version im Programm: {version}");
            }
        }
        return new(item.Key, State(entry, there, same), steps);
    }

    /// <param name="entry">Eintrag in der Registrierung.</param>
    /// <param name="there">Programm selbst (Datei, Ordner).</param>
    /// <param name="same">Version der Datei passt.</param>
    internal static string State(bool? entry, bool? there, bool? same)
        => entry == false || there == false ? VulnCheckDto.Missing : there == true ? same == false ? VulnCheckDto.Differs : VulnCheckDto.Confirmed : VulnCheckDto.Unknown;

    [SupportedOSPlatform("windows")]
    private static bool Registered(string root, string sub, List<string> steps)
    {
        const string uninstall = @"Microsoft\Windows\CurrentVersion\Uninstall\";
        var user = root.StartsWith("HKU:", StringComparison.Ordinal);
        using var hive = RegistryKey.OpenBaseKey(user ? RegistryHive.Users : RegistryHive.LocalMachine, RegistryView.Registry64);
        // Der Zweig eines abgemeldeten Benutzers ist nicht geladen, das sagt nichts über das Programm.
        if (user) { using var loaded = hive.OpenSubKey(root[4..]); if (loaded is null) { steps.Add("Benutzer ist abgemeldet, sein Eintrag ist gerade nicht lesbar"); return true; } }
        var path = (user ? root[4..] + @"\" : "") + @"SOFTWARE\" + (root == "HKLM32" ? @"WOW6432Node\" : "") + uninstall + sub;
        using var key = hive.OpenSubKey(path);
        path = (user ? @"HKU\" : @"HKLM\") + path;
        if (SoftwareActions.TrimText(key?.Text("DisplayName")) is not { } name) { steps.Add($"Eintrag in der Registrierung gibt es nicht mehr: {path}"); return false; }
        steps.Add($"Eintrag in der Registrierung ist da: {path}");
        steps.Add($"DisplayName = „{name}“");
        if (SoftwareActions.TrimText(key!.Text("DisplayVersion")) is { } v) steps.Add($"DisplayVersion = „{v}“");
        return true;
    }

    [GeneratedRegex(@"^Microsoft (?:(ASP\.NET Core)|(\.NET)|(Windows Desktop)) (?:Runtime\D*)?(\d+\.\d+\.\d+).*\((x64|x86|arm64)\)", RegexOptions.IgnoreCase)] private static partial Regex RuntimeName();

    /// <summary>.NET-Laufzeiten liegen je Version in einem eigenen Ordner, mehrere Versionen nebeneinander sind normal.</summary>
    internal static string? Runtime(string name, string? programs = null, string? programs86 = null)
    {
        if (RuntimeName().Match(name) is not { Success: true } m) return null;
        var root = m.Groups[5].Value.Equals("x86", StringComparison.OrdinalIgnoreCase) && Environment.Is64BitOperatingSystem ? programs86 ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) : programs ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return $@"{root}\dotnet\shared\{(m.Groups[1].Success ? "Microsoft.AspNetCore.App" : m.Groups[2].Success ? "Microsoft.NETCore.App" : "Microsoft.WindowsDesktop.App")}\{m.Groups[4].Value}";
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern int MsiQueryProductStateW(string product);

    private static bool? FileVersion(string path, string expected, List<string> steps)
    {
        var version = ProgramFinder.VersionOf(global::System.Diagnostics.FileVersionInfo.GetVersionInfo(path));
        steps.Add($"Datei {path} ist da" + (version is null ? "" : $", Version {version}"));
        return version is null ? null : Same(version, expected);
    }

    /// <summary>24.08 und 24.8.0.0 sind dasselbe. null: anderes Schema, z. B. zählt die Datei 3.0 und der Eintrag 2024, dann sagt die Zahl nichts.</summary>
    internal static bool? Same(string file, string expected)
    {
        static List<long> Parts(string v) => Digits().Matches(v).Select(m => long.TryParse(m.Value, out var n) ? n : 0).ToList();
        var (a, b) = (Parts(file), Parts(expected));
        if (a.Count == 0 || b.Count == 0 || a[0] != b[0]) return null;
        return a.Zip(b).All(x => x.First == x.Second) && a.Skip(b.Count).Concat(b.Skip(a.Count)).All(n => n == 0) || Math.Min(a.Count, b.Count) > 1 && a.Zip(b).All(x => x.First == x.Second);
    }

    [GeneratedRegex(@"\d+")] private static partial Regex Digits();

    // ---- Programme ohne Installation und Setup-Dateien ----
    private static VulnCheckDto Found(VulnCheckRequestDto item)
    {
        if (item.Path is not { } path || !File.Exists(path)) return new(item.Key, VulnCheckDto.Missing, [$"Datei {item.Path} gibt es nicht mehr"]);
        var now = ProgramFinder.Describe(new FileInfo(path));
        var steps = new List<string> { $"Datei {path} ist da" + (now is null ? "" : $", Version {now.Version}"), $"Zuletzt geändert am {File.GetLastWriteTime(path):dd.MM.yyyy}" };
        return new(item.Key, now is not null && Same(now.Version, item.Version) == false ? VulnCheckDto.Differs : VulnCheckDto.Confirmed, steps);
    }

    // ---- Betriebssystem ----
    private static VulnCheckDto System(VulnCheckRequestDto item)
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var build = $"{key?.GetValue("CurrentBuild")}.{key?.GetValue("UBR")}";
            var steps = new List<string> { @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", $"CurrentBuild = „{key?.GetValue("CurrentBuild")}“, UBR = „{key?.GetValue("UBR")}“, also Stand {build}" };
            var kernel = Path.Combine(Environment.SystemDirectory, "ntoskrnl.exe");
            if (File.Exists(kernel) && ProgramFinder.VersionOf(global::System.Diagnostics.FileVersionInfo.GetVersionInfo(kernel)) is { } version) steps.Add($"{kernel} hat Version {version}");
            return new(item.Key, build.Length < 4 ? VulnCheckDto.Unknown : item.Version.EndsWith("." + build, StringComparison.Ordinal) ? VulnCheckDto.Confirmed : VulnCheckDto.Differs, steps);
        }
        if (OperatingSystem.IsMacOS() && SoftwareActions.Run("sw_vers", "-productVersion").Trim() is { Length: > 0 } mac)
            return new(item.Key, mac == item.Version ? VulnCheckDto.Confirmed : VulnCheckDto.Differs, [$"macOS meldet Version {mac}"]);
        return new(item.Key, VulnCheckDto.Unknown, []);
    }

    // ---- Linux-Pakete ----
    /// <summary>Name → Zustand und Version, direkt aus der Paketdatenbank.</summary>
    private static Dictionary<string, (bool Installed, string Version)> Packages(IReadOnlyList<string> names)
    {
        var result = new Dictionary<string, (bool, string)>(StringComparer.Ordinal);
        var safe = string.Join(' ', names.Where(n => PackageName().IsMatch(n)));
        if (safe.Length == 0) return result;
        var dpkg = Dpkg;
        var text = dpkg ? SoftwareActions.Run("dpkg-query", "-W -f=${Package}\\t${db:Status-Status}\\t${source:Version}\\n -- " + safe) : SoftwareActions.Run("rpm", "-q --qf \"%{NAME}\\t installed\\t%{EPOCHNUM}:%{VERSION}-%{RELEASE}\\n\" -- " + safe);
        foreach (var f in text.Split('\n').Select(l => l.Split('\t')).Where(f => f.Length == 3))
            if (!result.TryGetValue(f[0], out var old) || !old.Item1) result[f[0]] = (f[1].Trim() == "installed", f[2]);
        return result;
    }

    private static bool Dpkg => Directory.Exists("/var/lib/dpkg/info");
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_~-]*$")] private static partial Regex PackageName();

    private static VulnCheckDto Package(VulnCheckRequestDto item, Dictionary<string, (bool Installed, string Version)> packages)
    {
        var steps = new List<string>();
        var (present, same, file) = (0, true, (string?)null);
        foreach (var name in (item.Packages ?? item.Name).Split(' '))
        {
            if (!packages.TryGetValue(name, out var p) || !p.Installed) continue;
            present++;
            // rpm nennt immer eine Epoche, der Server nur eine, die es wirklich gibt.
            var equal = p.Version == item.Version || p.Version == "0:" + item.Version;
            same &= equal;
            if (steps.Count < 4 || !equal) steps.Add($"Paket {name} ist installiert, Version {(p.Version.StartsWith("0:", StringComparison.Ordinal) ? p.Version[2..] : p.Version)}");
            file ??= FileOf(name);
        }
        if (present == 0) return new(item.Key, VulnCheckDto.Missing, ["Das Paket ist nicht mehr installiert"]);
        if (present > 4) steps.Add($"{present} Pakete insgesamt");
        if (file is not null) steps.Add($"Datei {file} ist da");
        return new(item.Key, same ? VulnCheckDto.Confirmed : VulnCheckDto.Differs, steps);
    }

    /// <summary>Eine Datei des Pakets, die es wirklich gibt: am liebsten ein Programm oder eine Bibliothek.</summary>
    private static string? FileOf(string package)
    {
        IEnumerable<string> files;
        if (Dpkg)
        {
            var list = new[] { package, package + ":" + (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64") }.Select(n => $"/var/lib/dpkg/info/{n}.list").FirstOrDefault(File.Exists);
            if (list is null) return null;
            files = File.ReadLines(list);
        }
        else files = SoftwareActions.Run("rpm", "-ql -- " + package).Split('\n');
        return files.Where(f => f.Contains("/bin/", StringComparison.Ordinal) || f.Contains("/sbin/", StringComparison.Ordinal) || f.Contains(".so", StringComparison.Ordinal) || f.StartsWith("/boot/vmlinuz", StringComparison.Ordinal)).Take(20).FirstOrDefault(File.Exists);
    }
}
