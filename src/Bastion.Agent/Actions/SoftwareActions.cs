using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>Installierte Anwendungen (Windows: Uninstall-Schlüssel für Maschine und angemeldete Benutzer; Linux: dpkg bzw. rpm; Mac: Apps und Homebrew).</summary>
public static class SoftwareActions
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Für die Inventarisierung: Liste oder null, wenn das System nicht unterstützt wird.</summary>
    public static IReadOnlyList<SoftwareDto>? Collect()
        => OperatingSystem.IsWindows() ? WindowsList() : OperatingSystem.IsLinux() ? WithAgent(LinuxList()) : OperatingSystem.IsMacOS() ? WithAgent(MacSoftware.List()) : null;

    /// <summary>Der Agent selbst steht in keiner Paketdatenbank (ab 0.56.0). Unter Windows hat er einen Eintrag in der Registrierung.</summary>
    private static List<SoftwareDto> WithAgent(List<SoftwareDto> list) => [.. list, Platform.InstalledProgram.Entry()];

    public static AgentActionResult List()
    {
        var list = Collect();
        if (list is null) return new AgentActionResult(false, "Die Software-Liste gibt es auf diesem System nicht.");
        return new AgentActionResult(true, $"{list.Count} Anwendungen", JsonSerializer.Serialize(list, JsonSerializerOptions.Web));
    }

    // ---- Windows ----
    [SupportedOSPlatform("windows")]
    private static List<SoftwareDto> WindowsList()
    {
        var list = new List<SoftwareDto>();
        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        {
            Read(hklm, UninstallKey, "HKLM64", false, "machine", null, list);
            Read(hklm, UninstallKey32, "HKLM32", true, "machine", null, list);
        }
        // Benutzerinstallationen: alle geladenen Profile (angemeldete Benutzer).
        using (var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64))
        {
            foreach (var sid in users.GetSubKeyNames().Where(s => s.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !s.EndsWith("_Classes", StringComparison.Ordinal)))
            {
                using var hive = users.OpenSubKey(sid);
                if (hive is null) continue;
                var user = UserName(sid);
                Read(hive, UninstallKey, "HKU:" + sid, false, "user", user, list);
            }
            // Nicht angemeldete Benutzer: ihr Zweig ist nicht geladen. NTUSER.DAT kurz einhängen, lesen, wieder aushängen.
            var loaded = users.GetSubKeyNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (sid, file) in OfflineProfiles(loaded))
                UserHives.Mounted(sid, file, users, hive =>
                {
                    using var root = hive(false);
                    Read(root, UninstallKey, "HKU:" + sid, false, "user", UserName(sid), list);
                    return true;
                });
        }
        // Gleiche Anwendung aus 32- und 64-Bit-Zweig nur einmal.
        return list.GroupBy(s => (s.Name, s.Version, s.Scope, s.User)).Select(g => g.First())
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static void Read(RegistryKey root, string path, string prefix, bool wow32, string scope, string? user, List<SoftwareDto> list)
    {
        using var key = root.OpenSubKey(path);
        if (key is null) return;
        foreach (var sub in key.GetSubKeyNames())
        {
            try
            {
                using var app = key.OpenSubKey(sub);
                if (app is null || Text(app, "DisplayName") is not { } name) continue;
                // Updates und Systemkomponenten blendet auch „Programme und Features“ aus.
                if (app.GetValue("SystemComponent") is int sc && sc == 1) continue;
                if (app.Text("ParentKeyName") is string || app.Text("ReleaseType") is "Update" or "Hotfix" or "Security Update") continue;
                var msi = app.GetValue("WindowsInstaller") is int wi && wi == 1;
                var quiet = Text(app, "QuietUninstallString");
                var installed = app.Text("InstallDate") is string d && DateOnly.TryParseExact(d, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : (DateOnly?)null;
                var file = ProgramFile(Text(app, "DisplayIcon"));
                long? size = app.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
                list.Add(new SoftwareDto(
                    Id: prefix + "|" + sub,
                    Name: name,
                    Version: Text(app, "DisplayVersion"),
                    Publisher: Text(app, "Publisher"),
                    Location: Text(app, "InstallLocation"),
                    Source: (msi ? "msi" : "exe") + (wow32 ? "32" : ""),
                    Scope: scope,
                    User: user,
                    Installed: installed,
                    SizeBytes: size,
                    CanUninstall: (msi && IsGuid(sub)) || !string.IsNullOrWhiteSpace(quiet),
                    File: file?.Path,
                    FileVersion: file?.Version));
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
    }

    /// <summary>Text aus der Registrierung. Manche Installer schreiben Nullzeichen hinein, die gehören nicht zum Namen.</summary>
    [SupportedOSPlatform("windows")]
    private static string? Text(RegistryKey key, string name) => TrimText(key.Text(name));
    internal static string? TrimText(string? text) => CleanText.Of(text)?.Trim() is { Length: > 0 } clean ? clean : null;

    /// <summary>Programmdatei aus dem Symbol des Eintrags samt ihrer Version. Nur lokale .exe-Dateien, die weder Setup noch Deinstallation sind.</summary>
    [SupportedOSPlatform("windows")]
    private static (string Path, string Version)? ProgramFile(string? icon)
    {
        var path = Environment.ExpandEnvironmentVariables(icon ?? "").Trim();
        var comma = path.LastIndexOf(',');
        if (comma > 2) path = path[..comma];
        path = path.Trim('"', ' ');
        if (path.Length is < 8 or > 260 || path[1] != ':' || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        if (ProgramFinder.IsSetupName(Path.GetFileNameWithoutExtension(path)) || path.Contains(@"\Package Cache\", StringComparison.OrdinalIgnoreCase)) return null;
        try { return File.Exists(path) && ProgramFinder.VersionOf(FileVersionInfo.GetVersionInfo(path)) is { } version ? (path, version) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static List<(string Sid, string File)> OfflineProfiles(HashSet<string> loaded)
    {
        return UserHives.Profiles().Where(p => p.Sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !loaded.Contains(p.Sid))
            .Select(p => (p.Sid, File: Path.Combine(p.Directory, "NTUSER.DAT"))).Where(p => File.Exists(p.File)).Take(50).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static string? UserName(string sid)
    {
        try { return new System.Security.Principal.SecurityIdentifier(sid).Translate(typeof(System.Security.Principal.NTAccount)).Value.Split('\\').Last(); }
        catch (Exception ex) when (ex is System.Security.Principal.IdentityNotMappedException or SystemException) { return sid; }
    }

    private static bool IsGuid(string s) => s.Length == 38 && s[0] == '{' && Guid.TryParse(s, out _);

    public static async Task<AgentActionResult> UninstallAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!OperatingSystem.IsWindows()) return new AgentActionResult(false, "Deinstallieren geht bisher nur unter Windows.");
        var id = args.TryGetValue("id", out var v) ? v : "";
        var parts = id.Split('|', 2);
        if (parts.Length != 2 || parts[1].Length is 0 or > 200 || parts[1].Contains('\\')) return new AgentActionResult(false, "Ungültige Anwendung.");
        return await WindowsUninstallAsync(parts[0], parts[1]);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> WindowsUninstallAsync(string prefix, string sub)
    {
        RegistryKey? root = null;
        string path;
        try
        {
            if (prefix is "HKLM64" or "HKLM32")
            {
                root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                path = prefix == "HKLM64" ? UninstallKey : UninstallKey32;
            }
            else if (prefix.StartsWith("HKU:S-1-5-21-", StringComparison.Ordinal) && prefix.Length < 120 && !prefix.Contains('\\'))
            {
                root = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64).OpenSubKey(prefix[4..]);
                if (root is null) return new AgentActionResult(false, "Der Benutzer ist nicht angemeldet. Benutzer-Installationen lassen sich nur deinstallieren, solange er angemeldet ist.");
                path = UninstallKey;
            }
            else return new AgentActionResult(false, "Ungültige Anwendung.");
            using var app = root?.OpenSubKey(path + "\\" + sub);
            if (app?.GetValue("DisplayName") is not string name) return new AgentActionResult(false, "Die Anwendung ist nicht mehr installiert.");
            var msi = app.GetValue("WindowsInstaller") is int wi && wi == 1;
            ProcessStartInfo psi;
            if (msi && IsGuid(sub))
            {
                psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"));
                foreach (var a in new[] { "/x", sub, "/qn", "/norestart" }) psi.ArgumentList.Add(a);
            }
            else if (app.Text("QuietUninstallString") is string quiet && !string.IsNullOrWhiteSpace(quiet))
            {
                // Die Zeile stammt vom Hersteller aus der Registrierung (nur Administratoren können sie setzen).
                psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { Arguments = "/d /s /c \"" + quiet + "\"" };
            }
            else return new AgentActionResult(false, $"„{name}“ bietet keine stille Deinstallation. Bitte über Fernwartung deinstallieren.");
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            var p = VerboseLog.Start(psi)!;
            // Der Server wartet höchstens 45 Sekunden. Dauert es länger, läuft die Deinstallation im Hintergrund weiter.
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(TimeSpan.FromSeconds(35))) != exit)
            {
                _ = exit.ContinueWith(_ => p.Dispose(), TaskScheduler.Default);
                return new AgentActionResult(true, $"Deinstallation von „{name}“ läuft noch im Hintergrund. Bitte die Liste gleich neu laden.");
            }
            using var _p = p;
            return p.ExitCode switch
            {
                0 => new AgentActionResult(true, $"„{name}“ deinstalliert."),
                3010 or 1641 => new AgentActionResult(true, $"„{name}“ deinstalliert, ein Neustart ist nötig."),
                1605 => new AgentActionResult(true, $"„{name}“ war schon nicht mehr installiert."),
                var code => new AgentActionResult(false, $"Deinstallation von „{name}“ fehlgeschlagen (Code {code})."),
            };
        }
        finally { root?.Dispose(); }
    }

    // ---- Linux ----
    private static List<SoftwareDto> LinuxList()
    {
        var list = new List<SoftwareDto>();
        var dpkg = Run("dpkg-query", "-W -f=${Package}\\t${Version}\\t${Maintainer}\\t${Installed-Size}\\t${db:Status-Abbrev}\\t${source:Package}\\t${source:Version}\\n");
        var kernel = RunningKernel();
        foreach (var line in dpkg.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split('\t');
            if (f.Length < 5 || !f[4].StartsWith("ii")) continue;
            list.Add(new SoftwareDto("dpkg|" + f[0], f[0], f[1], Maintainer(f[2]), null, "dpkg", "machine", null, null,
                long.TryParse(f[3], out var kb) ? kb * 1024 : null, false,
                FromSource: f.Length > 5 ? IdleKernel(f[0], f[5], kernel) ? "-" : f[5] : null, SourceVersion: f.Length > 6 ? f[6] : null));
        }
        if (list.Count == 0)
        {
            var rpm = Run("rpm", "-qa --qf %{NAME}\\t%{VERSION}-%{RELEASE}\\t%{VENDOR}\\t%{SIZE}\\t%{SOURCERPM}\\t%{EPOCH}\\t%{ARCH}\\n");
            foreach (var line in rpm.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = line.Split('\t');
                if (f.Length < 4) continue;
                list.Add(new SoftwareDto("rpm|" + f[0], f[0], f[1], f[2] == "(none)" ? null : f[2], null, "rpm", "machine", null, null,
                    long.TryParse(f[3], out var b) ? b : null, false,
                    FromSource: f.Length < 7 ? null : f[0].StartsWith("kernel", StringComparison.Ordinal) && !IsRunning(f[0], f[1] + "." + f[6], kernel) ? "-" : SourceOfRpm(f[4]),
                    SourceVersion: f.Length < 6 ? null : (f[5] is "(none)" or "" ? "0" : f[5]) + ":" + f[1]));
            }
        }
        return list.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();

        static bool IsRunning(string name, string version, string running) => name is "kernel" or "kernel-core" or "kernel-default" or "kernel-modules" or "kernel-modules-core" && running.StartsWith(version, StringComparison.Ordinal);
        static string? Maintainer(string m) { var i = m.IndexOf('<'); var s = (i > 0 ? m[..i] : m).Trim(); return s.Length > 0 ? s : null; }
    }

    private static string RunningKernel()
    {
        try { return File.ReadAllText("/proc/sys/kernel/osrelease").Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>
    /// Alte Kernel bleiben installiert, laufen aber nicht. Für Schwachstellen zählt nur der laufende, und von dessen Paketen nur das eigentliche Abbild.
    /// </summary>
    internal static bool IdleKernel(string package, string source, string running)
        => (source == "linux" || source.StartsWith("linux-", StringComparison.Ordinal)) && System.Text.RegularExpressions.Regex.IsMatch(package, @"^linux-(image|headers|modules|libc-dev|tools|kbuild|compiler|hwe|aws|azure|gcp|oracle|generic|virtual|source|doc|cloud-tools|buildinfo|base)\b")
           && package != "linux-image-" + running && package != "linux-image-unsigned-" + running;

    /// <summary>openssl-3.2.2-6.el9.src.rpm → openssl</summary>
    internal static string? SourceOfRpm(string file)
    {
        var parts = file.Split('-');
        return parts.Length < 3 ? null : string.Join('-', parts[..^2]);
    }

    internal static string Run(string file, string args)
    {
        try
        {
            using var p = VerboseLog.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30_000);
            return output;
        }
        catch (System.ComponentModel.Win32Exception) { return ""; }
    }
}
