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

    /// <summary>
    /// Kennzeichen für die Programme, die für alle installiert sind (ab 0.91.1). Ändert es sich, kam seit dem letzten Mal ein Programm dazu, ging weg oder
    /// wurde aktualisiert. Liest nur Namen und Versionen aus der Registrierung. Null = das gibt es nur unter Windows.
    /// </summary>
    internal static string? Fingerprint()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var text = new System.Text.StringBuilder();
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            foreach (var path in new[] { UninstallKey, UninstallKey32 })
            {
                using var key = hklm.OpenSubKey(path);
                foreach (var sub in key?.GetSubKeyNames() ?? [])
                {
                    using var app = key!.OpenSubKey(sub);
                    text.Append(path.Length).Append(sub).Append('|').Append(app is null ? null : Text(app, "DisplayVersion")).Append('\n');
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString())));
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

    /// <summary>Ergebnis einer Deinstallation. Gemeldet wird es erst, wenn kein weiterer Versuch folgt.</summary>
    /// <param name="Text">Was herauskam, wenn es geklappt hat.</param>
    internal sealed record Uninstalled(string Key, string Name, string Source, string? Version, bool User, string? Error, int? Code, string Text, string? Log = null)
    {
        public static Uninstalled Refused(string key, string name, string error) => new(key, name, OperatingSystem.IsWindows() ? "exe" : "dpkg", null, false, error, null, "");
    }

    /// <summary>
    /// Lässt sich das Programm deinstallieren? Gibt seinen Namen zurück oder, warum nicht. Nimmt apt weitere Pakete mit, nennt die Antwort sie,
    /// und erst mit der bestätigten Liste in „with“ geht es weiter.
    /// </summary>
    public static async Task<(AgentActionResult? Refusal, string Name)> CheckUninstallAsync(IReadOnlyDictionary<string, string> args)
    {
        if (OperatingSystem.IsMacOS()) return (new AgentActionResult(false, "Deinstallieren geht hier nur unter Windows und Linux, auf dem Mac über „Software installieren“."), "");
        if (!OperatingSystem.IsWindows()) return await LinuxCheckAsync(args);
        using var target = WindowsTarget(args.GetValueOrDefault("id") ?? "");
        return (target.Refusal is { } no ? new AgentActionResult(false, no) : null, target.Name);
    }

    /// <summary>Deinstalliert und wartet, bis das Programm fertig ist. Wirft nicht.</summary>
    internal static Task<Uninstalled> UninstallAsync(IReadOnlyDictionary<string, string> args, OutputLog output)
        => OperatingSystem.IsWindows() ? WindowsUninstallAsync(args.GetValueOrDefault("id") ?? "", output) : LinuxUninstallAsync(args, output);

    /// <summary>Eintrag in „Programme und Features“, aufgelöst zu einem stillen Befehl.</summary>
    private sealed record Target(string Prefix, string Sub, string Path, string Name, string? Version, string File, string Arguments, bool User, string? Refusal) : IDisposable
    {
        public IDisposable? Root { get; init; }
        public void Dispose() => Root?.Dispose();
        public static Target No(string why, string name = "") => new("", "", "", name, null, "", "", false, why);
    }

    [SupportedOSPlatform("windows")]
    private static Target WindowsTarget(string id)
    {
        const string Away = "Der Benutzer ist nicht angemeldet. Benutzer-Installationen lassen sich nur deinstallieren, solange er angemeldet ist.";
        var parts = id.Split('|', 2);
        if (parts.Length != 2 || parts[1].Length is 0 or > 200 || parts[1].Contains('\\')) return Target.No("Ungültige Anwendung.");
        var (prefix, sub) = (parts[0], parts[1]);
        RegistryKey? root;
        string path;
        if (prefix is "HKLM64" or "HKLM32")
        {
            root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            path = prefix == "HKLM64" ? UninstallKey : UninstallKey32;
        }
        else if (prefix.StartsWith("HKU:S-1-5-21-", StringComparison.Ordinal) && prefix.Length < 120 && !prefix.Contains('\\'))
        {
            root = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64).OpenSubKey(prefix[4..]);
            if (root is null) return Target.No(Away);
            path = UninstallKey;
        }
        else return Target.No("Ungültige Anwendung.");
        using var app = root.OpenSubKey(path + "\\" + sub);
        var name = app is null ? null : Text(app, "DisplayName");
        var user = prefix.StartsWith("HKU:", StringComparison.Ordinal);
        var refusal = name is null ? "Die Anwendung ist nicht mehr installiert." : QuietCommand(app!, sub) is null ? $"„{name}“ bietet keine stille Deinstallation. Bitte über Fernwartung deinstallieren."
            : user && Session(prefix) is null ? Away : null;
        if (refusal is not null) { root.Dispose(); return Target.No(refusal, name ?? ""); }
        var (file, arguments) = QuietCommand(app!, sub)!.Value;
        return new Target(prefix, sub, path, name!, app!.Text("DisplayVersion"), file, arguments, user, null) { Root = root };
    }

    /// <summary>Sitzung des Benutzers, dem ein Eintrag „HKU:S-1-5-21-…“ gehört.</summary>
    [SupportedOSPlatform("windows")]
    internal static RemoteSessionEntry? Session(string prefix)
    {
        var account = UserName(prefix[4..]);
        return WindowsSessions.List().Where(x => x.User.Length > 0 && string.Equals(x.User, account, StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.State == "Aktiv").FirstOrDefault();
    }

    /// <summary>So lange darf ein Deinstallationsprogramm brauchen. Danach wartet es vermutlich unsichtbar auf eine Eingabe.</summary>
    private static readonly TimeSpan UninstallLimit = TimeSpan.FromMinutes(60);

    [SupportedOSPlatform("windows")]
    private static async Task<Uninstalled> WindowsUninstallAsync(string id, OutputLog output)
    {
        using var target = WindowsTarget(id);
        var name = target.Name;
        if (target.Refusal is { } no) return Uninstalled.Refused(id, name.Length > 0 ? name : id, no);
        var (with, logFile) = target.User ? (target.Arguments, null) : InstallerLog.For(target.File, target.Arguments);
        var source = target.File.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase) ? "msi" : target.Arguments.StartsWith("/VERYSILENT", StringComparison.Ordinal) ? "inno" : target.Arguments.StartsWith("/S", StringComparison.Ordinal) ? "nsis" : "exe";
        Uninstalled Result(string? error, int? code, string text = "") => new(id, name, source, target.Version, target.User, error, code, text, InstallerLog.Take(logFile));
        output.Line($"[start] {target.File} {target.Arguments}{(target.User ? " runAs=Benutzer" : "")}");
        int? exit;
        try
        {
            // Seinen eigenen Eintrag kann der Benutzer ändern. Mit den Rechten des Dienstes dürfte er so alles, und die Deinstallation fände seine Einträge nicht.
            exit = target.User ? await new Channels.WindowsUserSession(Session(target.Prefix)!.Id) { Hidden = true }.RunAsync(target.File, [target.Arguments], UninstallLimit)
                : await RunAsync(new ProcessStartInfo(target.File, with) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740) { return Result($"„{name}“ braucht zum Deinstallieren Administratorrechte, die der Benutzer nicht hat. Bitte über Fernwartung deinstallieren.", 740); }
        catch (System.ComponentModel.Win32Exception ex) { return Result($"Deinstallation von „{name}“ startet nicht: {ex.Message}", ex.NativeErrorCode); }
        catch (Exception ex) { return Result($"Deinstallation von „{name}“ startet nicht: {ex.Message}", null); }
        output.Line($"[ende] Exit-Code {exit?.ToString(CultureInfo.InvariantCulture) ?? "unbekannt"}");
        // Inno Setup und NSIS arbeiten in einer Kopie weiter, damit sie sich selbst löschen können. Fertig ist es erst, wenn der Eintrag weg ist.
        for (var end = DateTime.UtcNow.AddMinutes(10); exit == 0 && Listed(target.Prefix, target.Path, target.Sub); await Task.Delay(500))
            if (DateTime.UtcNow > end) return Result($"Das Deinstallationsprogramm von „{name}“ meldet Erfolg, das Programm ist aber noch eingetragen.", 0);
        return exit switch
        {
            0 => Result(null, 0, $"„{name}“ deinstalliert."),
            3010 or 1641 => Result(null, exit, $"„{name}“ deinstalliert, ein Neustart ist nötig."),
            1605 => Result(null, exit, $"„{name}“ war schon nicht mehr installiert."),
            { } code => Result($"Deinstallation von „{name}“ fehlgeschlagen (Code {code}).", code),
            null => Result($"Die Deinstallation von „{name}“ ist nach {(int)UninstallLimit.TotalMinutes} Minuten noch nicht fertig.", null),
        };
    }

    /// <summary>Befehl, den das Programm selbst zum Deinstallieren eingetragen hat, ohne die Schalter für „ohne Fenster“.</summary>
    [SupportedOSPlatform("windows")]
    internal static (string File, string Arguments)? OwnUninstaller(string id)
    {
        if (Place(id) is not { } place) return null;
        using var root = RegistryKey.OpenBaseKey(place.User ? RegistryHive.Users : RegistryHive.LocalMachine, RegistryView.Registry64);
        using var app = root.OpenSubKey(place.Key);
        return app is null ? null : SilentUninstall.Split(app.Text("UninstallString"));
    }

    /// <summary>Steht das Programm noch in „Programme und Features“?</summary>
    [SupportedOSPlatform("windows")]
    internal static bool Listed(string id)
    {
        if (Place(id) is not { } place) return false;
        using var root = RegistryKey.OpenBaseKey(place.User ? RegistryHive.Users : RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(place.Key);
        return key is not null;
    }

    private static (bool User, string Key)? Place(string id) => id.Split('|', 2) is not [var prefix, { Length: > 0 } sub] || sub.Contains('\\') ? null
        : prefix switch { "HKLM64" => (false, UninstallKey + "\\" + sub), "HKLM32" => (false, UninstallKey32 + "\\" + sub), _ when prefix.StartsWith("HKU:S-1-5-21-", StringComparison.Ordinal) => (true, prefix[4..] + "\\" + UninstallKey + "\\" + sub), _ => null };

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
        using var limit = new CancellationTokenSource(UninstallLimit);
        try { await p.WaitForExitAsync(limit.Token); }
        // Sonst käme die Warteschlange nie weiter.
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
        return p.ExitCode;
    }

    // ---- Linux ----

    private static (string Source, string Package, string Manager) LinuxTarget(IReadOnlyDictionary<string, string> args)
    {
        var (source, package) = (args.GetValueOrDefault("id") ?? "").Split('|', 2) is [var s, var p] ? (s, p) : ("", "");
        return source is not ("dpkg" or "rpm" or "flatpak" or "snap") || !UnixPackages.ValidName(package) ? ("", "", "")
            : (source, package, source switch { "dpkg" => "apt", "rpm" => UnixPackages.Managers().FirstOrDefault() ?? "", _ => source });
    }

    private static string LinuxName(string source, string package) => Flatpak.Split(package) is var (app, user) && source == "flatpak" && user is not null ? $"{app} ({user})" : package;

    /// <summary>Id = „dpkg|curl“, „rpm|curl“, „flatpak|org.example.App@max“ oder „snap|firefox“.</summary>
    private static async Task<(AgentActionResult? Refusal, string Name)> LinuxCheckAsync(IReadOnlyDictionary<string, string> args)
    {
        var (source, package, manager) = LinuxTarget(args);
        if (package.Length == 0) return (new AgentActionResult(false, "Ungültige Anwendung."), "");
        AgentActionResult? No(string text, string? output = null) => new(false, text, output);
        AgentActionResult? refusal = null;
        if (manager == "apt")
        {
            var (code, plan) = await UnixPackages.RunAsync("/usr/bin/apt-get", ["-s", "remove", "--", package], TimeSpan.FromSeconds(30));
            var others = AptRemovals(plan).Where(n => n != package).ToList();
            var agreed = (args.GetValueOrDefault("with") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            if (code != 0) refusal = No($"„{package}“ lässt sich nicht entfernen: " + plan.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim());
            else if (others.Count > MaxRemovals) refusal = No($"Ohne „{package}“ müssten {others.Count} weitere Pakete weg. So viel entfernt Bastion nicht auf einmal, bitte am Gerät erledigen.");
            else if (others.Any(n => !agreed.Contains(n))) refusal = No($"Dabei würden auch {others.Count} weitere Pakete entfernt: {string.Join(", ", others)}", string.Join(',', others));
        }
        else if (source == "rpm")
        {
            var (code, needed) = await UnixPackages.RunAsync("/usr/bin/rpm", ["-e", "--test", "--", package], TimeSpan.FromSeconds(30));
            if (code != 0) refusal = No($"„{package}“ lässt sich nicht entfernen, andere Pakete brauchen es: " + string.Join(", ", needed.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0).Take(5)));
        }
        if (refusal is null && await UnixPackages.CommandAsync(manager, package, "uninstall", null) is (null, var error)) refusal = No(error ?? "Das geht hier nicht.");
        return (refusal, LinuxName(source, package));
    }

    /// <summary>Würde das Entfernen andere Pakete mitnehmen oder scheitern? Dann kommt das Programm beim Neuinstallieren nicht vollständig zurück.</summary>
    internal static async Task<string?> RemovalProblemAsync(string manager, string package)
    {
        if (manager is not ("apt" or "dnf" or "zypper")) return null; // pacman, Homebrew, Flatpak und Snap entfernen nichts, was noch gebraucht wird.
        var (refusal, _) = await LinuxCheckAsync(new Dictionary<string, string> { ["id"] = (manager == "apt" ? "dpkg|" : "rpm|") + package });
        return refusal is null ? null : $"{refusal.Message.TrimEnd('.')}. Deshalb deinstalliert Bastion es nicht. „Darüber installieren“ geht trotzdem.";
    }

    private static async Task<Uninstalled> LinuxUninstallAsync(IReadOnlyDictionary<string, string> args, OutputLog output)
    {
        var id = args.GetValueOrDefault("id") ?? "";
        // Seit dem Einreihen kann sich etwas geändert haben, auch welche Pakete mit gehen.
        var (refusal, name) = await LinuxCheckAsync(args);
        if (refusal is not null) return Uninstalled.Refused(id, name.Length > 0 ? name : id, refusal.Message);
        var (source, package, manager) = LinuxTarget(args);
        var (cmd, error) = await UnixPackages.CommandAsync(manager, package, "uninstall", null);
        if (cmd is null) return Uninstalled.Refused(id, name, error ?? "Das geht hier nicht.");
        var psi = new ProcessStartInfo(cmd.File) { WorkingDirectory = "/tmp" };
        foreach (var a in cmd.Args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        foreach (var (k, v) in cmd.Env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        output.Line($"[start] {cmd.Display}");
        var (exit, text) = await output.RunAsync(psi, TimeSpan.FromMinutes(30));
        output.Line($"[ende] Exit-Code {exit}");
        var problem = cmd.IsOk(exit) ? null : $"Deinstallation von „{name}“ fehlgeschlagen: " + (text.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? $"Code {exit}");
        return new Uninstalled(id, name, cmd.Tool, null, false, problem, exit, $"„{name}“ deinstalliert.");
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
