using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Aufräumen (ab 0.66.0): Papierkörbe, alte temporäre Dateien und Reste von Updates. Was dazugehört, legt allein der Agent fest,
/// vom Server kommen nur die Namen der Bereiche.
/// </summary>
internal static class DiskCleanup
{
    /// <summary>Jüngere temporäre Dateien braucht vielleicht noch jemand. Die Datenträgerbereinigung von Windows nimmt dieselbe Frist.</summary>
    internal static readonly TimeSpan MinAge = TimeSpan.FromDays(7);
    /// <summary>Hier packt .NET Teile laufender Programme aus, auch die des Agents.</summary>
    private const string DotnetFolder = ".net";

    public static IReadOnlyList<CleanupItem> Measure(CancellationToken ct)
        => OperatingSystem.IsWindows() ? WindowsMeasure(ct) : UnixMeasure(ct);

    /// <param name="progress">Bereich, der gerade dran ist.</param>
    public static IReadOnlyList<CleanupItem> Run(IReadOnlyCollection<string> keys, Action<string> progress, CancellationToken ct)
    {
        var result = new List<CleanupItem>();
        foreach (var key in keys.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            progress(key);
            try { result.Add(OperatingSystem.IsWindows() ? WindowsRun(key, ct) : UnixRun(key, ct)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                result.Add(new CleanupItem(key, 0, 0, Error: ex.Message));
            }
        }
        return result;
    }

    // ---- Windows ----
    [SupportedOSPlatform("windows")]
    private static List<CleanupItem> WindowsMeasure(CancellationToken ct)
    {
        CleanupItem Sum(string key)
        {
            var files = WindowsFolders(key).SelectMany(f => FilesIn(f, key != CleanupKeys.Trash, ct)).ToList();
            return new CleanupItem(key, files.Sum(f => f.Size), files.Count);
        }
        return [Sum(CleanupKeys.Temp), Sum(CleanupKeys.Trash), Sum(CleanupKeys.UpdateDownloads), new CleanupItem(CleanupKeys.UpdateComponents, null, 0)];
    }

    [SupportedOSPlatform("windows")]
    private static CleanupItem WindowsRun(string key, CancellationToken ct)
    {
        if (key == CleanupKeys.UpdateComponents) return Components(ct);
        long size = 0, count = 0, failed = 0;
        foreach (var folder in WindowsFolders(key))
        {
            foreach (var file in FilesIn(folder, key != CleanupKeys.Trash, ct))
            {
                if (WindowsDelete.Inside(folder, file.Path)) { size += file.Size; count++; } else failed++;
            }
            // Leere Ordner danach, die tiefsten zuerst. Volle bleiben von selbst stehen.
            var limit = DateTime.UtcNow - MinAge;
            foreach (var dir in FoldersIn(folder, key != CleanupKeys.Trash).OrderByDescending(d => d.Length).ToList())
                if (key == CleanupKeys.Trash || Directory.GetCreationTimeUtc(dir) < limit) WindowsDelete.Inside(folder, dir);
        }
        return new CleanupItem(key, size, count, failed);
    }

    [SupportedOSPlatform("windows")]
    private static List<string> WindowsFolders(string key)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        switch (key)
        {
            case CleanupKeys.Temp:
                return Existing([Path.Combine(windows, "Temp"), .. Profiles().Select(p => Path.Combine(p, "AppData", "Local", "Temp"))]);
            case CleanupKeys.UpdateDownloads:
                return Existing([Path.Combine(windows, "SoftwareDistribution", "Download")]);
            case CleanupKeys.Trash:
                return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => Path.Combine(d.Name, "$Recycle.Bin"))
                    .Where(Directory.Exists).SelectMany(bin => FolderWalk.Read(bin, []) is { } users
                        ? users.Where(u => u.Descend && u.Name.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)).Select(u => Path.Combine(bin, u.Name)) : []).ToList();
            default:
                throw new InvalidOperationException("Unbekannter Bereich.");
        }
    }

    private static List<string> Existing(IEnumerable<string> folders) => folders.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).ToList();

    [SupportedOSPlatform("windows")]
    private static List<string> Profiles()
    {
        using var list = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        return (list?.GetSubKeyNames() ?? []).Where(n => n.StartsWith("S-1-5-21-", StringComparison.Ordinal) || n.StartsWith("S-1-12-1-", StringComparison.Ordinal)).Select(n =>
        {
            using var profile = list!.OpenSubKey(n);
            return profile?.Text("ProfileImagePath");
        }).OfType<string>().Where(p => Path.IsPathFullyQualified(p) && !p.StartsWith(@"\\", StringComparison.Ordinal)).ToList();
    }

    internal sealed record Leftover(string Path, long Size);

    /// <param name="old">Nur Dateien, die seit <see cref="MinAge"/> weder angelegt noch geändert wurden.</param>
    internal static IEnumerable<Leftover> FilesIn(string folder, bool old, CancellationToken ct)
    {
        var limit = DateTime.UtcNow - MinAge;
        foreach (var dir in FoldersIn(folder, old).Prepend(folder))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var e in FolderWalk.Read(dir, []) ?? [])
            {
                if (e.Dir || !old && dir == folder && e.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var path = Path.Combine(dir, e.Name);
                // Ausgepackte Dateien tragen oft ein altes Änderungsdatum, sind aber eben erst entstanden.
                if (old && (e.Modified > limit || File.GetCreationTimeUtc(path) > limit)) continue;
                yield return new Leftover(path, e.Size);
            }
        }
    }

    private static IEnumerable<string> FoldersIn(string folder, bool temporary)
    {
        var open = new Stack<string>([folder]);
        while (open.TryPop(out var dir))
        {
            foreach (var e in FolderWalk.Read(dir, []) ?? [])
            {
                if (!e.Dir || !e.Descend || temporary && e.Name == DotnetFolder) continue;
                var path = Path.Combine(dir, e.Name);
                open.Push(path);
                yield return path;
            }
        }
    }

    /// <summary>
    /// Alte Fassungen von Systemdateien, die nach Updates liegen bleiben. Windows hat dafür einen eigenen Befehl. Er läuft zu Ende, auch
    /// wenn das Fenster in Bastion inzwischen zu ist, denn abbrechen darf man ihn nicht.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static CleanupItem Components(CancellationToken ct)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        var before = drive.AvailableFreeSpace;
        using var dism = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "Dism.exe"), ["/Online", "/Cleanup-Image", "/StartComponentCleanup", "/Quiet", "/NoRestart"])
        {
            UseShellExecute = false, CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Der Befehl von Windows startet nicht.");
        dism.WaitForExitAsync(ct).GetAwaiter().GetResult();
        const int restart = 3010;
        if (dism.ExitCode is not (0 or restart)) throw new InvalidOperationException($"Windows meldet Fehler {dism.ExitCode} (0x{dism.ExitCode:X8}). Läuft gerade ein Update oder steht ein Neustart aus?");
        return new CleanupItem(CleanupKeys.UpdateComponents, Math.Max(0, drive.AvailableFreeSpace - before), 0);
    }

    // ---- Linux und macOS ----
    /// <summary>Ein Aufruf von find. Es löscht relativ zum geöffneten Ordner und lässt sich deshalb nicht umlenken.</summary>
    /// <param name="User">Führt es mit den Rechten dieses Benutzers aus, null = als Dienst.</param>
    internal sealed record Target(string Folder, string? User, bool Old);

    private static List<Target> UnixTargets(string key)
    {
        var mac = OperatingSystem.IsMacOS();
        return (key switch
        {
            CleanupKeys.Temp => new[] { mac ? "/private/tmp" : "/tmp", mac ? "/private/var/tmp" : "/var/tmp" }.Select(f => new Target(f, null, true)),
            CleanupKeys.Trash => Homes().SelectMany(h => mac ? [new Target(h.Home + "/.Trash", h.User, false)]
                : new[] { "files", "info" }.Select(f => new Target($"{h.Home}/.local/share/Trash/{f}", h.User, false))),
            _ => throw new InvalidOperationException("Unbekannter Bereich."),
        }).Where(t => Directory.Exists(t.Folder)).ToList();
    }

    private static IEnumerable<(string User, string Home)> Homes()
    {
        if (OperatingSystem.IsMacOS()) return Directory.GetDirectories("/Users").Select(d => (User: Path.GetFileName(d), Home: d)).Where(h => h.User != "Shared" && !h.User.StartsWith('.'));
        return ParsePasswd(File.ReadAllLines("/etc/passwd"));
    }

    internal static IEnumerable<(string User, string Home)> ParsePasswd(IEnumerable<string> lines)
        => lines.Select(l => l.Split(':')).Where(p => p.Length >= 7 && uint.TryParse(p[2], out var id) && id is 0 or >= 1000 and < 60000 && p[5].StartsWith('/') && p[5] != "/")
            .Select(p => (p[0], p[5].TrimEnd('/')));

    internal static List<string> FindArguments(Target target, bool delete)
    {
        List<string> args = [target.Folder, "-xdev", "-mindepth", "1"];
        // ctime ändert sich auch, wenn eine Datei mit altem Datum gerade erst ausgepackt wurde.
        if (target.Old) args.AddRange(["-type", "f", "-mtime", "+6", "-ctime", "+6", "-not", "-path", $"*/{DotnetFolder}/*"]);
        args.Add("-print0");
        if (delete) args.Add("-delete");
        return args;
    }

    private static (List<Leftover> Files, string? Error) Find(Target target, bool delete, CancellationToken ct)
    {
        List<string> call = ["find", .. FindArguments(target, delete)];
        if (target.User is { } user && user != "root") call = OperatingSystem.IsMacOS() ? ["/usr/bin/sudo", "-n", "-u", user, "--", .. call] : ["runuser", "-u", user, "--", .. call];
        using var process = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(call[0], call.Skip(1)) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = "/" })
                            ?? throw new InvalidOperationException("find startet nicht.");
        using var stop = ct.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var paths = process.StandardOutput.ReadToEnd().Split('\0', StringSplitOptions.RemoveEmptyEntries);
        process.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (delete) return ([], errors.Result.Split('\n').FirstOrDefault(l => l.Length > 0));
        var files = new List<Leftover>();
        foreach (var path in paths)
        {
            try { if (new FileInfo(path) is { Exists: true } f && !f.Attributes.HasFlag(FileAttributes.Directory)) files.Add(new(path, FolderWalk.Occupied(f))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return (files, errors.Result.Split('\n').FirstOrDefault(l => l.Length > 0));
    }

    /// <summary>Heruntergeladene Pakete, die nach der Installation liegen bleiben.</summary>
    private static (string Folder, string Command, string[] Args)? PackageCache()
        => !OperatingSystem.IsLinux() ? null
            : Directory.Exists("/var/cache/apt/archives") ? ("/var/cache/apt/archives", "apt-get", ["clean"])
            : Directory.Exists("/var/cache/libdnf5") ? ("/var/cache/libdnf5", "dnf", ["clean", "packages"])
            : Directory.Exists("/var/cache/dnf") ? ("/var/cache/dnf", "dnf", ["clean", "packages"]) : null;

    private static (long Size, long Files) Packages(string folder, CancellationToken ct)
    {
        var files = FilesIn(folder, false, ct).Where(f => Path.GetExtension(f.Path) is ".deb" or ".rpm").ToList();
        return (files.Sum(f => f.Size), files.Count);
    }

    private static List<CleanupItem> UnixMeasure(CancellationToken ct)
    {
        CleanupItem Sum(string key)
        {
            var found = UnixTargets(key).Select(t => Find(t, false, ct)).ToList();
            var files = found.SelectMany(f => f.Files).ToList();
            // Auf dem Mac darf der Dienst ohne Festplattenvollzugriff nicht in den Papierkorb sehen.
            return new CleanupItem(key, files.Sum(f => f.Size), files.Count, Error: key == CleanupKeys.Trash && files.Count == 0 ? found.Select(f => f.Error).FirstOrDefault(e => e is not null) : null);
        }
        List<CleanupItem> result = [Sum(CleanupKeys.Temp), Sum(CleanupKeys.Trash)];
        if (PackageCache() is { } cache && Packages(cache.Folder, ct) is var packages) result.Add(new CleanupItem(CleanupKeys.Packages, packages.Size, packages.Files));
        return result;
    }

    private static CleanupItem UnixRun(string key, CancellationToken ct)
    {
        if (key == CleanupKeys.Packages)
        {
            var cache = PackageCache() ?? throw new InvalidOperationException("Unbekannter Bereich.");
            var before = Packages(cache.Folder, ct);
            using var clean = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(cache.Command, cache.Args) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false })!;
            var output = clean.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = clean.StandardError.ReadToEnd().Trim();
            clean.WaitForExit();
            if (clean.ExitCode != 0) throw new InvalidOperationException(error.Length > 0 ? error : $"{cache.Command} meldet Fehler {clean.ExitCode}.");
            var after = Packages(cache.Folder, ct);
            return new CleanupItem(key, Math.Max(0, before.Size - after.Size), Math.Max(0, before.Files - after.Files));
        }
        long size = 0, count = 0, failed = 0;
        foreach (var target in UnixTargets(key))
        {
            var before = Find(target, false, ct).Files;
            Find(target, true, ct);
            var left = Find(target, false, ct).Files;
            size += Math.Max(0, before.Sum(f => f.Size) - left.Sum(f => f.Size));
            count += Math.Max(0, before.Count - left.Count);
            failed += left.Count;
        }
        return new CleanupItem(key, size, count, failed);
    }
}
