using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>Installierte Anwendungen (Windows: Uninstall-Schlüssel für Maschine und angemeldete Benutzer; Linux: dpkg bzw. rpm, dazu Flatpak und Snap; Mac: Apps und Homebrew).</summary>
public static class SoftwareActions
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Für die Inventarisierung: Liste oder null, wenn das System nicht unterstützt wird.</summary>
    public static IReadOnlyList<SoftwareDto>? Collect()
        => OperatingSystem.IsWindows() ? WindowsList() : OperatingSystem.IsLinux() ? WithAgent([.. LinuxList(), .. Flatpak.ListAsync().GetAwaiter().GetResult(), .. SnapStore.ListAsync().GetAwaiter().GetResult()]) : OperatingSystem.IsMacOS() ? WithAgent(MacSoftware.List()) : null;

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
            {
                // Meldet sich der Benutzer gerade an oder ab, fehlen seine Programme nur in diesem Moment.
                if (!UserHives.Mounted(sid, file, users, hive =>
                {
                    using var root = hive(false);
                    Read(root, UninstallKey, "HKU:" + sid, false, "user", UserName(sid), list);
                    return true;
                }).Done) Platform.Gaps.Note();
            }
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
                    CanUninstall: QuietCommand(app, sub) is not null,
                    File: file?.Path,
                    FileVersion: file?.Version));
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
    }

    /// <summary>Programm und Schalter für die stille Deinstallation oder null, wenn es keine gibt.</summary>
    [SupportedOSPlatform("windows")]
    private static (string File, string Arguments)? QuietCommand(RegistryKey app, string sub)
    {
        if (app.GetValue("WindowsInstaller") is int wi && wi == 1 && IsGuid(sub)) return (Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/x {sub} /qn /norestart");
        // Den Agent entfernt man über „Gerät entfernen“.
        var known = InstalledProgram.RegistryPath.EndsWith("\\" + sub, StringComparison.OrdinalIgnoreCase) || app.GetValue("NoRemove") is int and 1 ? null
            : SilentUninstall.Command(app.Text("UninstallString"), SilentUninstall.IsInnoEntry(sub, app.GetValueNames()));
        // Was Inno Setup als stillen Befehl einträgt, zeigt trotzdem ein Fenster. Bei allen anderen weiß es der Hersteller am besten.
        if (known is { } inno && inno.Arguments.StartsWith("/VERYSILENT", StringComparison.Ordinal)) return inno;
        return app.Text("QuietUninstallString") is string quiet && !string.IsNullOrWhiteSpace(quiet)
            ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /c \"" + quiet + "\"") : known;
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
        if (OperatingSystem.IsMacOS()) return new AgentActionResult(false, "Deinstallieren geht hier nur unter Windows und Linux, auf dem Mac über „Software installieren“.");
        if (!OperatingSystem.IsWindows()) return await LinuxUninstallAsync(args);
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
            if (QuietCommand(app, sub) is not var (file, arguments)) return new AgentActionResult(false, $"„{name}“ bietet keine stille Deinstallation. Bitte über Fernwartung deinstallieren.");
            var user = prefix.StartsWith("HKU:", StringComparison.Ordinal);
            var (with, logFile) = user ? (arguments, null) : InstallerLog.For(file, arguments);
            Task<int?> run;
            if (user)
            {
                // Seinen eigenen Eintrag kann der Benutzer ändern. Mit den Rechten des Dienstes dürfte er so alles, und die Deinstallation fände seine Einträge nicht.
                var account = UserName(prefix[4..]);
                var session = WindowsSessions.List().Where(x => x.User.Length > 0 && string.Equals(x.User, account, StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.State == "Aktiv").FirstOrDefault();
                if (session is null) return new AgentActionResult(false, "Der Benutzer ist nicht angemeldet. Benutzer-Installationen lassen sich nur deinstallieren, solange er angemeldet ist.");
                run = new Channels.WindowsUserSession(session.Id) { Hidden = true }.RunAsync(file, [arguments], TimeSpan.FromMinutes(30));
            }
            else run = RunAsync(new ProcessStartInfo(file, with) { UseShellExecute = false, CreateNoWindow = true });
            var source = file.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase) ? "msi" : arguments.StartsWith("/VERYSILENT", StringComparison.Ordinal) ? "inno" : arguments.StartsWith("/S", StringComparison.Ordinal) ? "nsis" : "exe";
            var finish = FinishAsync(run, $"{prefix}|{sub}", name, app.Text("DisplayVersion"), source, user, logFile, prefix, path);
            // Der Server wartet höchstens 45 Sekunden. Dauert es länger, läuft die Deinstallation im Hintergrund weiter und meldet ihr Ergebnis selbst.
            return await Task.WhenAny(finish, Task.Delay(TimeSpan.FromSeconds(35))) == finish ? await finish
                : new AgentActionResult(true, $"Deinstallation von „{name}“ läuft noch im Hintergrund. Bitte die Liste gleich neu laden.");
        }
        finally { root?.Dispose(); }
    }

    /// <summary>Wartet auf das Ende, meldet es für „Installationsfehler“ und sagt, was herauskam. Wirft nie.</summary>
    [SupportedOSPlatform("windows")]
    private static async Task<AgentActionResult> FinishAsync(Task<int?> run, string id, string name, string? version, string source, bool user, string? logFile, string prefix, string path)
    {
        var job = Guid.NewGuid().ToString("N")[..12];
        AgentActionResult Report(string? error, int? code, string done)
        {
            var log = InstallerLog.Take(logFile);
            InstallReports.Add(InstallActions.Uninstall, id, name, source, error, code, null, log, version, job, user);
            return error is null ? new AgentActionResult(true, done) : new AgentActionResult(false, error, AgentActions.ReportPrefix + job);
        }
        int? exit;
        try { exit = await run; }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740) { return Report($"„{name}“ braucht zum Deinstallieren Administratorrechte, die der Benutzer nicht hat. Bitte über Fernwartung deinstallieren.", 740, ""); }
        catch (System.ComponentModel.Win32Exception ex) { return Report($"Deinstallation von „{name}“ startet nicht: {ex.Message}", ex.NativeErrorCode, ""); }
        catch (Exception ex) { return Report($"Deinstallation von „{name}“ startet nicht: {ex.Message}", null, ""); }
        // Inno Setup und NSIS arbeiten in einer Kopie weiter, damit sie sich selbst löschen können. Fertig ist es erst, wenn der Eintrag weg ist.
        for (var end = DateTime.UtcNow.AddMinutes(10); exit == 0 && Listed(prefix, path, id[(id.IndexOf('|') + 1)..]); await Task.Delay(500))
            if (DateTime.UtcNow > end) return Report($"Das Deinstallationsprogramm von „{name}“ meldet Erfolg, das Programm ist aber noch eingetragen.", 0, "");
        return exit switch
        {
            0 => Report(null, 0, $"„{name}“ deinstalliert."),
            3010 or 1641 => Report(null, exit, $"„{name}“ deinstalliert, ein Neustart ist nötig."),
            1605 => Report(null, exit, $"„{name}“ war schon nicht mehr installiert."),
            { } code => Report($"Deinstallation von „{name}“ fehlgeschlagen (Code {code}).", code, ""),
            null => Report($"Die Deinstallation von „{name}“ ist nach 30 Minuten noch nicht fertig.", null, ""),
        };
    }

    [SupportedOSPlatform("windows")]
    private static bool Listed(string prefix, string path, string sub)
    {
        using var root = RegistryKey.OpenBaseKey(prefix.StartsWith("HKU:", StringComparison.Ordinal) ? RegistryHive.Users : RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey((prefix.StartsWith("HKU:", StringComparison.Ordinal) ? prefix[4..] + "\\" : "") + path + "\\" + sub);
        return key is not null;
    }

    private static async Task<int?> RunAsync(ProcessStartInfo info)
    {
        using var p = VerboseLog.Start(info)!;
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    // ---- Linux ----

    /// <summary>
    /// Id = „dpkg|curl“, „rpm|curl“, „flatpak|org.example.App@max“ oder „snap|firefox“. Nimmt apt dabei weitere Pakete mit, passiert zuerst nichts:
    /// Die Antwort nennt sie, und erst mit der bestätigten Liste in „with“ wird entfernt.
    /// </summary>
    private static async Task<AgentActionResult> LinuxUninstallAsync(IReadOnlyDictionary<string, string> args)
    {
        var (source, package) = (args.GetValueOrDefault("id") ?? "").Split('|', 2) is [var s, var p] ? (s, p) : ("", "");
        if (source is not ("dpkg" or "rpm" or "flatpak" or "snap") || !UnixPackages.ValidName(package)) return new AgentActionResult(false, "Ungültige Anwendung.");
        var manager = source switch { "dpkg" => "apt", "rpm" => UnixPackages.Managers().FirstOrDefault() ?? "", _ => source };
        if (manager == "apt")
        {
            var (code, plan) = await UnixPackages.RunAsync("/usr/bin/apt-get", ["-s", "remove", "--", package], TimeSpan.FromSeconds(30));
            if (code != 0) return new AgentActionResult(false, $"„{package}“ lässt sich nicht entfernen: " + plan.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim());
            var others = AptRemovals(plan).Where(n => n != package).ToList();
            var agreed = (args.GetValueOrDefault("with") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            if (others.Count > MaxRemovals) return new AgentActionResult(false, $"Ohne „{package}“ müssten {others.Count} weitere Pakete weg. So viel entfernt Bastion nicht auf einmal, bitte am Gerät erledigen.");
            if (others.Any(n => !agreed.Contains(n))) return new AgentActionResult(false, $"Dabei würden auch {others.Count} weitere Pakete entfernt: {string.Join(", ", others)}", string.Join(',', others));
        }
        else if (source == "rpm")
        {
            var (code, needed) = await UnixPackages.RunAsync("/usr/bin/rpm", ["-e", "--test", "--", package], TimeSpan.FromSeconds(30));
            if (code != 0) return new AgentActionResult(false, $"„{package}“ lässt sich nicht entfernen, andere Pakete brauchen es: " + string.Join(", ", needed.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0).Take(5)));
        }
        var (cmd, error) = await UnixPackages.CommandAsync(manager, package, "uninstall", null);
        if (cmd is null) return new AgentActionResult(false, error ?? "Das geht hier nicht.");
        var name = Flatpak.Split(package) is var (app, user) && source == "flatpak" && user is not null ? $"{app}“ für „{user}" : package;
        // Der Server wartet höchstens 45 Sekunden. Dauert es länger, läuft die Deinstallation im Hintergrund weiter.
        var run = FinishAsync();
        return await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(25))) == run ? await run
            : new AgentActionResult(true, $"Deinstallation von „{name}“ läuft noch im Hintergrund. Bitte die Liste gleich neu laden.");

        async Task<AgentActionResult> FinishAsync()
        {
            var (exit, output) = await UnixPackages.RunAsync(cmd.File, cmd.Args, TimeSpan.FromMinutes(30), cmd.Env?.ToDictionary());
            var problem = cmd.IsOk(exit) ? null : $"Deinstallation von „{name}“ fehlgeschlagen: " + ((cmd.Tool == "brew" ? AppSwap.Explain(output) : null) ?? output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? $"Code {exit}");
            var job = Guid.NewGuid().ToString("N")[..12];
            InstallReports.Add(InstallActions.Uninstall, $"{source}|{package}", package, cmd.Tool, problem, exit, output, jobId: job);
            return problem is null ? new AgentActionResult(true, $"„{name}“ deinstalliert.") : new AgentActionResult(false, problem, AgentActions.ReportPrefix + job);
        }
    }

    private const int MaxRemovals = 40;

    /// <summary>„Remv curl [8.5.0-2ubuntu10.6]“ aus dem Probelauf von apt-get.</summary>
    internal static List<string> AptRemovals(string output)
        => output.Split('\n').Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(f => f.Length > 1 && f[0] is "Remv" or "Purg").Select(f => f[1]).Distinct().ToList();

    private static List<SoftwareDto> LinuxList()
    {
        var list = new List<SoftwareDto>();
        var dpkg = Run("dpkg-query", "-W -f=${Package}\\t${Version}\\t${Maintainer}\\t${Installed-Size}\\t${db:Status-Abbrev}\\t${source:Package}\\t${source:Version}\\t${binary:Summary}\\t${Essential}\\n");
        var apt = File.Exists("/usr/bin/apt-get");
        var kernel = RunningKernel();
        foreach (var line in dpkg.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split('\t');
            if (f.Length < 5 || !f[4].StartsWith("ii")) continue;
            list.Add(new SoftwareDto("dpkg|" + f[0], f[0], f[1], Maintainer(f[2]), null, "dpkg", "machine", null, null,
                long.TryParse(f[3], out var kb) ? kb * 1024 : null, apt && (f.Length < 9 || f[8] != "yes"),
                FromSource: f.Length > 5 ? IdleKernel(f[0], f[5], kernel) ? "-" : f[5] : null, SourceVersion: f.Length > 6 ? f[6] : null, Detail: f.Length > 7 && f[7].Length > 0 ? f[7] : null));
        }
        if (list.Count == 0)
        {
            var rpm = Run("rpm", "-qa --qf %{NAME}\\t%{VERSION}-%{RELEASE}\\t%{VENDOR}\\t%{SIZE}\\t%{SOURCERPM}\\t%{EPOCH}\\t%{ARCH}\\t%{SUMMARY}\\n");
            var manager = UnixPackages.Managers() is ["dnf" or "zypper"];
            foreach (var line in rpm.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = line.Split('\t');
                if (f.Length < 4) continue;
                list.Add(new SoftwareDto("rpm|" + f[0], f[0], f[1], f[2] == "(none)" ? null : f[2], null, "rpm", "machine", null, null,
                    long.TryParse(f[3], out var b) ? b : null, manager && f[0] != "gpg-pubkey",
                    FromSource: f.Length < 7 ? null : f[0].StartsWith("kernel", StringComparison.Ordinal) && !IsRunning(f[0], f[1] + "." + f[6], kernel) ? "-" : SourceOfRpm(f[4]),
                    SourceVersion: f.Length < 6 ? null : (f[5] is "(none)" or "" ? "0" : f[5]) + ":" + f[1], Detail: f.Length > 7 && f[7].Length > 0 ? f[7] : null));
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
            // Die Ausgabe kann halb sein. Nur wenn es das Programm nicht gibt, fehlt auch nichts.
            if (!p.WaitForExit(30_000) || p.ExitCode != 0) Platform.Gaps.Note();
            return output;
        }
        catch (System.ComponentModel.Win32Exception) { return ""; }
    }
}
