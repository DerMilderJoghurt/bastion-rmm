using Bastion.Agent.Platform;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Teil des Schwachstellen-Scans (ab 0.73.0): sucht auf allen eigenen Laufwerken Programme, die ohne Installation da sind oder in anderen stecken, und alte Setup-Dateien. Gelesen werden nur
/// Name und Version aus den Dateien, ausgeführt wird nichts.
/// </summary>
public sealed partial class ProgramFinder(Microsoft.Extensions.Options.IOptions<AgentOptions> options, ILogger<ProgramFinder> logger)
{
    private static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(30);
    private const int MaxDepth = 24;

    private readonly Lock _gate = new();
    private bool _running;
    private int _files;
    private ScanProgressDto? _progress;
    private VulnScanDto? _last;
    private CancellationTokenSource? _stop;

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        switch (args.GetValueOrDefault("op"))
        {
            case "state":
                lock (_gate) return new(true, "", JsonSerializer.Serialize(_running || _last is null ? new VulnScanDto(_running, _files, Progress: _running ? _progress : null) : _last, JsonSerializerOptions.Web));
            case "start":
                lock (_gate)
                {
                    if (_running) return new(true, "Der Scan läuft schon.");
                    (_running, _files, _last, _stop, _progress) = (true, 0, null, new CancellationTokenSource(), new(ScanProgressDto.Software, 0));
                }
                var (files, stop) = (args.GetValueOrDefault("files") == "1", _stop.Token);
                var ignore = Ignored(args.GetValueOrDefault("skip"));
                new Thread(() => Run(files, ignore, stop)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Schwachstellen-Scan" }.Start();
                return new(true, "Scan gestartet.");
            // Ab 0.74.0. Danach steht der Agent wieder wie vor dem Scan da, das Ergebnis bis hierhin zählt nicht.
            case "cancel":
                lock (_gate) { if (!_running) return new(true, "Es läuft kein Scan."); _stop!.Cancel(); }
                return new(true, "Scan abgebrochen.");
            case "check":
                try { return new(true, "", JsonSerializer.Serialize(ProgramCheck.Run(JsonSerializer.Deserialize<List<VulnCheckRequestDto>>(args.GetValueOrDefault("items") ?? "[]", JsonSerializerOptions.Web) ?? []), JsonSerializerOptions.Web)); }
                catch (JsonException) { return new(false, "Unbekannter Auftrag."); }
            default:
                return new(false, "Unbekannter Auftrag.");
        }
    }

    /// <summary>Ordner, die der Server ausnimmt. Was sich nicht lesen lässt, wird lieber durchsucht als übergangen.</summary>
    private static List<FolderPattern> Ignored(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return (JsonSerializer.Deserialize<List<string>>(json, JsonSerializerOptions.Web) ?? []).Select(t => FolderPattern.Read(t, out _, out _)).OfType<string>().Select(t => new FolderPattern(t, !OperatingSystem.IsLinux())).ToList(); }
        catch (JsonException) { return []; }
    }

    /// <summary>So viele Ordner hatte der letzte vollständige Scan. Daraus rechnet der nächste seinen Fortschritt.</summary>
    private string CountFile => Path.Combine(options.Value.DataDirectory, "vuln-scan-folders");
    private int LastCount() { try { return int.TryParse(File.ReadAllText(CountFile), out var n) ? n : 0; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; } }

    private void Run(bool withFiles, IReadOnlyList<FolderPattern> ignore, CancellationToken stop)
    {
        var skipped = new List<string>();
        IReadOnlyList<SoftwareDto>? software = null;
        List<FoundProgramDto>? found = null;
        string? note = null;
        var clock = Stopwatch.StartNew();
        try
        {
            software = SoftwareActions.Collect();
            if (withFiles)
            {
                var folders = 0;
                found = Search(Roots(), software ?? [], MaxTime, (files, progress) => { lock (_gate) (_files, _progress) = (files, progress); folders = progress.FolderCount; }, out note, stop, ignore, skipped, LastCount());
                if (note is null) try { File.WriteAllText(CountFile, folders.ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Schwachstellen-Scan fehlgeschlagen");
            note = "Die Suche nach Programmen ohne Installation brach ab: " + ex.Message;
        }
        if (stop.IsCancellationRequested) logger.LogInformation("Schwachstellen-Scan abgebrochen nach {Seconds} Sekunden", (int)clock.Elapsed.TotalSeconds);
        else logger.LogInformation("Schwachstellen-Scan fertig: {Software} installierte Programme, {Files} Dateien geprüft, {Portable} Programme ohne Installation und {Setups} Setup-Dateien gefunden, Dauer {Duration:m\\:ss} Minuten",
            software?.Count ?? 0, _files, found?.Count(f => f.Kind != "setup") ?? 0, found?.Count(f => f.Kind == "setup") ?? 0, clock.Elapsed);
        lock (_gate)
        {
            _last = stop.IsCancellationRequested ? null : new VulnScanDto(false, _files, DateTimeOffset.UtcNow, software, found, note, Skipped: skipped);
            _running = false;
        }
        MemoryRelief.Soon();
    }

    // ---- Wo gesucht wird ----
    private static List<string> Roots()
        => OperatingSystem.IsWindows() ? DriveInfo.GetDrives().Where(d => { try { return d.DriveType == DriveType.Fixed && d.IsReady; } catch (IOException) { return false; } }).Select(d => d.RootDirectory.FullName).ToList() : ["/"];

    /// <summary>Papierkorb und Zwischenspeicher. Dort liegt nichts, was jemand selbst abgelegt hat oder startet.</summary>
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "WindowsApps", "Package Cache", ".git", ".cache", "INetCache", "Caches", "Trash", ".Trash", "$WinREAgent", "Windows.old", "Recovery", "Installer Cache",
    };

    /// <summary>Dateisysteme auf eigenen Datenträgern. Alles andere (Netzlaufwerke, /proc, Speicher, Snap-Abbilder) lässt die Suche aus.</summary>
    private static readonly HashSet<string> LocalFileSystems = ["ext2", "ext3", "ext4", "xfs", "btrfs", "zfs", "f2fs", "jfs", "reiserfs", "bcachefs", "vfat", "exfat", "ntfs", "ntfs3", "fuseblk"];

    private static HashSet<string> SkipPaths()
    {
        var skip = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        void Add(string? path) { if (path?.TrimEnd('\\', '/', ' ', '"') is { Length: > 3 } p) skip.Add(p); }
        if (OperatingSystem.IsWindows())
        {
            // Alte Fassungen, Zwischenspeicher der Updates und die Setups installierter Programme: Davon startet nichts, es gäbe nur Fehlalarme.
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var name in new[] { "WinSxS", "SoftwareDistribution", "servicing", "Installer", "assembly", "CbsTemp" }) Add(Path.Combine(windows, name));
        }
        else if (OperatingSystem.IsMacOS())
            foreach (var path in new[] { "/System", "/Volumes", "/dev", "/cores", "/net", "/home", "/private/var/vm", "/private/var/folders", "/private/var/db" }) Add(path);
        else
        {
            // Container haben ihre eigenen Programme, ihre Schichten gehören nicht zum Gerät. In /var/cache liegen die Pakete der Paketverwaltung.
            foreach (var path in new[] { "/proc", "/sys", "/dev", "/run", "/snap", "/var/cache", "/var/lib/docker", "/var/lib/containerd", "/var/lib/containers", "/var/lib/lxc", "/var/lib/lxd", "/var/lib/snapd", "/var/lib/flatpak", "/var/lib/kubelet" }) skip.Add(path);
            try { foreach (var path in ForeignMounts(File.ReadLines("/proc/self/mounts"))) skip.Add(path); }
            catch (IOException) { }
        }
        return skip;
    }

    /// <summary>Eingehängte Ordner, die nicht auf einem eigenen Datenträger liegen. „/“ zählt immer, auch wenn der Agent selbst in einem Container läuft.</summary>
    internal static IEnumerable<string> ForeignMounts(IEnumerable<string> mounts)
        => mounts.Select(l => l.Split(' ')).Where(f => f.Length > 2 && f[1] != "/" && !LocalFileSystems.Contains(f[2])).Select(f => Regex.Replace(f[1], @"\\([0-7]{3})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString()));

    [GeneratedRegex(@"\([^)]*\)|\b[vr]?\d+(\.\d+)+\S*|\b(x64|x86|64-bit|32-bit|64bit|32bit)\b", RegexOptions.IgnoreCase)] private static partial Regex NameExtras();
    /// <summary>„7-Zip 24.08 (x64)“ → „7zip“, damit sich Ordner und Software-Einträge vergleichen lassen.</summary>
    internal static string PlainName(string name) => string.Concat(NameExtras().Replace(name, "").Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>Eigene Dateien von Windows gehören dem TrustedInstaller. Ihren Stand prüft der Server über die Build-Nummer.</summary>
    [SupportedOSPlatform("windows")]
    private static bool IsPartOfWindows(FileInfo file)
    {
        try { return file.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))?.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SystemException) { return false; }
    }

    private static readonly string? WindowsFolder = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\" : null;

    /// <summary>Anteil eines Laufwerks am Ganzen, geschätzt nach belegtem Platz.</summary>
    private static double Share(string root)
    {
        try { var d = new DriveInfo(root); return Math.Max(1, d.TotalSize - d.TotalFreeSpace); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return 1; }
    }

    /// <param name="progress">Geprüfte Dateien und Stand der Suche.</param>
    /// <param name="ignore">Ordner, die nicht durchsucht werden.</param>
    /// <param name="skipped">Sammelt, welche davon es am Gerät wirklich gibt.</param>
    /// <param name="known">So viele Ordner hatte der letzte Scan, 0 = unbekannt. Dann verteilt die Suche den Anteil jedes Ordners auf seine Unterordner.</param>
    internal static List<FoundProgramDto> Search(IEnumerable<string> roots, IReadOnlyList<SoftwareDto> software, TimeSpan limit, Action<int, ScanProgressDto> progress, out string? note, CancellationToken stop = default,
        IReadOnlyList<FolderPattern>? ignore = null, List<string>? skipped = null, int known = 0)
    {
        var clock = Stopwatch.StartNew();
        var skip = SkipPaths();
        var installed = software.Select(s => (PlainName(s.Name), s.Version ?? "")).ToHashSet();
        var found = new Dictionary<(string Kind, string Name, string Version), FoundProgramDto>();
        var (files, count, done, part) = (0, 0, 0d, 0d);
        note = null;
        var drives = roots.Select(r => (Root: r, Share: Share(r))).ToList();
        var all = drives.Sum(d => d.Share);
        var folders = new Stack<(string Path, int Depth, double Weight, string Drive)>(drives.AsEnumerable().Reverse().Select(d => (d.Root, 0, d.Share / all, d.Root)));
        bool Ignored(string path)
        {
            if (ignore is not { Count: > 0 } || !ignore.Any(p => p.IsFolder(path))) return false;
            if (skipped?.Count < VulnScanDto.MaxSkipped) skipped.Add(path);
            return true;
        }
        void Report(string drive)
        {
            // Nie rückwärts, und ganz fertig ist die Suche erst am Ende.
            part = Math.Clamp(known > 0 ? (double)count / known : done, part, 0.99);
            progress(files, new(ScanProgressDto.Folders, part, known == 0, drive, count));
        }
        while (folders.TryPop(out var folder))
        {
            stop.ThrowIfCancellationRequested();
            if (clock.Elapsed > limit) { note = $"Die Suche nach Programmen ohne Installation endete nach {(int)limit.TotalMinutes} Minuten, bevor alle Ordner an der Reihe waren."; break; }
            if (folder.Depth == 0 && Ignored(folder.Path)) { done += folder.Weight; continue; }
            if (++count % 100 == 1) Report(folder.Drive);
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(folder.Path).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline }).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { done += folder.Weight; continue; }
            var inside = folder.Depth >= MaxDepth ? [] : entries.OfType<DirectoryInfo>().Where(d => !SkipNames.Contains(d.Name) && !skip.Contains(d.FullName) && !d.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && !Ignored(d.FullName)).ToList();
            foreach (var sub in inside) folders.Push((sub.FullName, folder.Depth + 1, folder.Weight / inside.Count, folder.Drive));
            if (inside.Count == 0) done += folder.Weight;
            foreach (var file in entries.OfType<FileInfo>())
            {
                files++;
                if (files % 2000 == 0) Report(folder.Drive);
                if (Describe(file) is not { } program) continue;
                if (OperatingSystem.IsWindows() && file.FullName.StartsWith(WindowsFolder!, StringComparison.OrdinalIgnoreCase) && IsPartOfWindows(file)) continue;
                // Dieselbe Fassung steht schon als installiertes Programm in der Liste.
                if (program.Kind != "setup" && installed.Contains((PlainName(program.Name), program.Version))) continue;
                var key = (program.Kind, program.Name, program.Version);
                if (found.TryGetValue(key, out var copy)) found[key] = copy with { Copies = copy.Copies + 1, Others = copy.Others is not { Count: >= FoundProgramDto.MaxOthers } ? [.. copy.Others ?? [], file.FullName] : copy.Others };
                else if (found.Count < VulnScanDto.MaxFound) found[key] = program;
            }
        }
        progress(files, new(ScanProgressDto.Folders, 1, FolderCount: count));
        return [.. found.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
    }

    // ---- Was ist das für eine Datei? ----
    [GeneratedRegex(@"(^|[\W_]|\d)(setup|install(er)?|update(r)?|redist|full|offline|bootstrapper|unins\w*|uninst\w*)($|[\W_]|\d)|setup$|installer$", RegexOptions.IgnoreCase)] private static partial Regex SetupWords();
    [GeneratedRegex(@"\d+(?:\.\d+)+")] private static partial Regex Numbers();
    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9+]*(?:[-_ .][A-Za-z+]+)*?)[-_ .]?v?(\d+(?:\.\d+)+)", RegexOptions.None)] private static partial Regex NameAndVersion();

    internal static bool IsSetupName(string name) => SetupWords().IsMatch(name);

    /// <summary>Die Dateiversion als Zahlen; der Text daneben enthält oft Zusätze oder Kommas.</summary>
    internal static string? VersionOf(FileVersionInfo info)
    {
        if (info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0) return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
        return Numbers().Match((CleanText.Of(info.ProductVersion ?? info.FileVersion) ?? "").Replace(", ", ".").Replace(',', '.')) is { Success: true } m ? m.Value : null;
    }

    internal static FoundProgramDto? Describe(FileInfo file)
    {
        try
        {
            var name = file.Name;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return file.Length < 10_000 ? null : Executable(file);
            if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) return OperatingSystem.IsWindows() ? MsiPackage.Read(file.FullName) : FromName(file);
            if (name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase)) return FromName(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    private static FoundProgramDto? Executable(FileInfo file)
    {
        var info = FileVersionInfo.GetVersionInfo(file.FullName);
        var stem = Path.GetFileNameWithoutExtension(file.Name);
        // Teile von Windows, auch als Kopie in anderen Ordnern: Ihre Version ist die von Windows.
        if (info.ProductName is { } system && system.Contains("Windows", StringComparison.Ordinal) && (system.Contains("Operating System", StringComparison.OrdinalIgnoreCase) || system.Contains("Betriebssystem", StringComparison.OrdinalIgnoreCase))) return null;
        var product = CleanText.Of(info.ProductName)?.Trim() is { Length: > 1 } p ? p : CleanText.Of(info.FileDescription)?.Trim();
        var setup = IsSetupName(stem) || IsSetupName(info.FileDescription ?? "") || IsSetupName(info.OriginalFilename?.Split('.')[0] ?? "") || IsSetupName(info.InternalName ?? "") || (info.Comments ?? "").Contains("Inno Setup", StringComparison.OrdinalIgnoreCase);
        // Manche Setup-Dateien tragen die Version nur im Namen.
        var version = Clean(info.ProductVersion) ?? VersionOf(info);
        if (string.IsNullOrEmpty(product) || version is null || version.All(c => c is '0' or '.')) return FromName(file) is { } named ? named with { Kind = setup ? "setup" : "portable" } : null;
        return new FoundProgramDto(setup ? "setup" : "portable", SetupSuffix().Replace(product, "").Trim(), version, CleanText.Of(info.CompanyName)?.Trim() is { Length: > 0 } c ? c : null, file.FullName);
    }

    [GeneratedRegex(@"[\s\-]+(setup|installer|installation|install)$", RegexOptions.IgnoreCase)] private static partial Regex SetupSuffix();
    [GeneratedRegex(@"^\d+(\.\d+)+$")] private static partial Regex Plain();
    private static string? Clean(string? version) => CleanText.Of(version)?.Trim() is { Length: > 0 and < 40 } v && Plain().IsMatch(v) ? v : null;

    /// <summary>putty-0.78-installer.msi → putty 0.78; ohne Version im Namen gibt es nichts zu vergleichen.</summary>
    internal static FoundProgramDto? FromName(FileInfo file)
        => NameAndVersion().Match(file.Name) is { Success: true } m
            ? new FoundProgramDto(file.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) ? "portable" : "setup", SetupSuffix().Replace(m.Groups[1].Value.Replace('_', ' '), "").Trim(), m.Groups[2].Value, null, file.FullName) : null;

    /// <summary>Liest Name und Version aus einem MSI-Paket, ohne es zu starten.</summary>
    [SupportedOSPlatform("windows")]
    private static class MsiPackage
    {
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiOpenDatabaseW(string path, IntPtr persist, out IntPtr database);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiDatabaseOpenViewW(IntPtr database, string query, out IntPtr view);
        [DllImport("msi.dll")] private static extern uint MsiViewExecute(IntPtr view, IntPtr record);
        [DllImport("msi.dll")] private static extern uint MsiViewFetch(IntPtr view, out IntPtr record);
        [DllImport("msi.dll", CharSet = CharSet.Unicode)] private static extern uint MsiRecordGetStringW(IntPtr record, uint field, StringBuilder value, ref uint size);
        [DllImport("msi.dll")] private static extern uint MsiCloseHandle(IntPtr handle);

        public static FoundProgramDto? Read(string path)
        {
            if (MsiOpenDatabaseW(path, IntPtr.Zero, out var database) != 0) return null;
            try
            {
                return Property(database, "ProductName") is { } name && Property(database, "ProductVersion") is { } version ? new FoundProgramDto("setup", name, version, Property(database, "Manufacturer"), path) : null;
            }
            finally { _ = MsiCloseHandle(database); }
        }

        private static string? Property(IntPtr database, string name)
        {
            if (MsiDatabaseOpenViewW(database, $"SELECT `Value` FROM `Property` WHERE `Property`='{name}'", out var view) != 0) return null;
            try
            {
                if (MsiViewExecute(view, IntPtr.Zero) != 0 || MsiViewFetch(view, out var record) != 0) return null;
                try
                {
                    var text = new StringBuilder(512);
                    uint size = 511;
                    return MsiRecordGetStringW(record, 1, text, ref size) == 0 && text.ToString().Trim() is { Length: > 0 } value ? value : null;
                }
                finally { _ = MsiCloseHandle(record); }
            }
            finally { _ = MsiCloseHandle(view); }
        }
    }
}
