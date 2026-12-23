using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Teil des Schwachstellen-Scans (ab 0.73.0): sucht Programme, die ohne Installation auf dem Gerät liegen, und alte Setup-Dateien. Gelesen werden nur
/// Name und Version aus den Dateien, ausgeführt wird nichts.
/// </summary>
public sealed partial class ProgramFinder(ILogger<ProgramFinder> logger)
{
    private static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(10);
    private const int MaxDepth = 14;

    private readonly Lock _gate = new();
    private bool _running;
    private int _files;
    private VulnScanDto? _last;

    public AgentActionResult Action(IReadOnlyDictionary<string, string> args)
    {
        switch (args.GetValueOrDefault("op"))
        {
            case "state":
                lock (_gate) return new(true, "", JsonSerializer.Serialize(_running || _last is null ? new VulnScanDto(_running, _files) : _last, JsonSerializerOptions.Web));
            case "start":
                lock (_gate)
                {
                    if (_running) return new(true, "Der Scan läuft schon.");
                    (_running, _files, _last) = (true, 0, null);
                }
                var files = args.GetValueOrDefault("files") == "1";
                new Thread(() => Run(files)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Schwachstellen-Scan" }.Start();
                return new(true, "Scan gestartet.");
            case "check":
                try { return new(true, "", JsonSerializer.Serialize(ProgramCheck.Run(JsonSerializer.Deserialize<List<VulnCheckRequestDto>>(args.GetValueOrDefault("items") ?? "[]", JsonSerializerOptions.Web) ?? []), JsonSerializerOptions.Web)); }
                catch (JsonException) { return new(false, "Unbekannter Auftrag."); }
            default:
                return new(false, "Unbekannter Auftrag.");
        }
    }

    private void Run(bool withFiles)
    {
        IReadOnlyList<SoftwareDto>? software = null;
        List<FoundProgramDto>? found = null;
        string? note = null;
        try
        {
            software = SoftwareActions.Collect();
            if (withFiles) found = Search(Roots(), software ?? [], MaxTime, n => { lock (_gate) _files = n; }, out note);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Schwachstellen-Scan fehlgeschlagen");
            note = "Die Suche nach Programmen ohne Installation brach ab: " + ex.Message;
        }
        lock (_gate)
        {
            _last = new VulnScanDto(false, _files, DateTimeOffset.UtcNow, software, found, note);
            _running = false;
        }
    }

    // ---- Wo gesucht wird ----
    private static List<string> Roots()
    {
        if (OperatingSystem.IsWindows())
            return DriveInfo.GetDrives().Where(d => { try { return d.DriveType == DriveType.Fixed && d.IsReady; } catch (IOException) { return false; } }).Select(d => d.RootDirectory.FullName).ToList();
        return (OperatingSystem.IsMacOS() ? ["/Users"] : new[] { "/home", "/root", "/opt", "/srv" }).Where(Directory.Exists).ToList();
    }

    /// <summary>Windows selbst, installierte Programme und Zwischenspeicher: Dort liegt nichts, was jemand von Hand abgelegt hat.</summary>
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "WindowsApps", "Package Cache", "node_modules", ".git", ".nuget", ".cache", "Temp", "INetCache", "Caches", "Trash", ".Trash", "$WinREAgent", "Windows.old", "Recovery", "Installer Cache",
    };

    private static HashSet<string> SkipPaths(IEnumerable<SoftwareDto> software)
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path) { if (path?.TrimEnd('\\', '/', ' ', '"') is { Length: > 3 } p) skip.Add(p); }
        if (OperatingSystem.IsWindows())
        {
            Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        }
        // Programme, die sich je Benutzer oder an anderer Stelle installiert haben, stehen schon in der Software-Liste.
        foreach (var s in software) { if (s.Source is "dpkg" or "rpm") continue; Add(s.Location); Add(Path.GetDirectoryName(s.File)); }
        return skip;
    }

    internal static List<FoundProgramDto> Search(IEnumerable<string> roots, IReadOnlyList<SoftwareDto> software, TimeSpan limit, Action<int> progress, out string? note)
    {
        var clock = Stopwatch.StartNew();
        var skip = SkipPaths(software);
        var found = new Dictionary<(string Kind, string Name, string Version), FoundProgramDto>();
        var files = 0;
        note = null;
        var folders = new Stack<(string Path, int Depth)>(roots.Reverse().Select(r => (r, 0)));
        while (folders.TryPop(out var folder))
        {
            if (clock.Elapsed > limit) { note = $"Die Suche nach Programmen ohne Installation endete nach {(int)limit.TotalMinutes} Minuten, bevor alle Ordner an der Reihe waren."; break; }
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(folder.Path).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline }).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo)
                {
                    if (folder.Depth < MaxDepth && !SkipNames.Contains(entry.Name) && !skip.Contains(entry.FullName) && !entry.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) folders.Push((entry.FullName, folder.Depth + 1));
                    continue;
                }
                files++;
                if (files % 2000 == 0) progress(files);
                if (Describe((FileInfo)entry) is not { } program) continue;
                var key = (program.Kind, program.Name, program.Version);
                if (found.TryGetValue(key, out var known)) found[key] = known with { Copies = known.Copies + 1 };
                else if (found.Count < VulnScanDto.MaxFound) found[key] = program;
            }
        }
        progress(files);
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
        return Numbers().Match((info.ProductVersion ?? info.FileVersion ?? "").Replace(", ", ".").Replace(',', '.')) is { Success: true } m ? m.Value : null;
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
        var product = info.ProductName?.Trim() is { Length: > 1 } p ? p : info.FileDescription?.Trim();
        var setup = IsSetupName(stem) || IsSetupName(info.FileDescription ?? "") || IsSetupName(info.OriginalFilename?.Split('.')[0] ?? "") || IsSetupName(info.InternalName ?? "") || (info.Comments ?? "").Contains("Inno Setup", StringComparison.OrdinalIgnoreCase);
        // Manche Setup-Dateien tragen die Version nur im Namen.
        var version = Clean(info.ProductVersion) ?? VersionOf(info);
        if (string.IsNullOrEmpty(product) || version is null || version.All(c => c is '0' or '.')) return FromName(file) is { } named ? named with { Kind = setup ? "setup" : "portable" } : null;
        return new FoundProgramDto(setup ? "setup" : "portable", SetupSuffix().Replace(product, "").Trim(), version, info.CompanyName?.Trim() is { Length: > 0 } c ? c : null, file.FullName);
    }

    [GeneratedRegex(@"[\s\-]+(setup|installer|installation|install)$", RegexOptions.IgnoreCase)] private static partial Regex SetupSuffix();
    [GeneratedRegex(@"^\d+(\.\d+)+$")] private static partial Regex Plain();
    private static string? Clean(string? version) => version?.Trim() is { Length: > 0 and < 40 } v && Plain().IsMatch(v) ? v : null;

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
