using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>Laufzeitumgebungen und Programmnutzung (ab 0.83.0).</summary>
internal static partial class Areas
{
    // ---- Laufzeitumgebungen ----
    /// <param name="product">Danach sucht der Server das Support-Ende, zusammen mit <paramref name="cycle"/>.</param>
    /// <param name="system">Kommt vom Betriebssystem und bekommt seine Updates von dort.</param>
    internal static AreaRow Runtime(string title, string kind, string version, string? arch, string product, string cycle, string? path = null, string? maker = null, bool system = false)
        => new(("title", title), ("kind", kind), ("version", version), ("arch", arch), ("maker", maker), ("path", path), ("product", product), ("cycle", cycle), ("system", system ? "1" : null));

    private static List<AreaRow> Runtimes()
    {
        var rows = new List<AreaRow>();
        foreach (var (root, arch) in OperatingSystem.IsWindows()
            ? new[] { (@"C:\Program Files\dotnet", Environment.Is64BitOperatingSystem ? "64" : "32"), (@"C:\Program Files (x86)\dotnet", "32") }
            : new[] { ("/usr/share/dotnet", ""), ("/usr/lib/dotnet", ""), ("/usr/lib64/dotnet", ""), ("/opt/dotnet", ""), ("/usr/local/share/dotnet", "") })
            // /usr/share/dotnet ist manchmal nur eine Verknüpfung auf /usr/lib/dotnet.
            if (Directory.Exists(root) && new DirectoryInfo(root).LinkTarget is null) rows.AddRange(DotNet(root, arch, system: root.StartsWith("/usr/lib", StringComparison.Ordinal)));
        rows.AddRange(Java());
        if (OperatingSystem.IsWindows()) { rows.AddRange(FrameworkWindows()); rows.AddRange(VisualC(SoftwareActions.Collect() ?? [])); rows.AddRange(PowerShellWindows()); rows.AddRange(PythonWindows()); }
        else { rows.AddRange(PowerShellUnix()); rows.AddRange(PythonUnix()); }
        return rows.DistinctBy(r => (r.Text("title"), r.Text("version"), r.Text("arch"), r.Text("path"))).OrderBy(r => r.Text("kind"), StringComparer.OrdinalIgnoreCase).ThenByDescending(r => Version.TryParse(r.Text("version").Split('-')[0], out var v) ? v : new()).ThenBy(r => r.Text("title"), StringComparer.Ordinal).ToList();
    }

    /// <summary>Alle Versionen liegen nebeneinander in Ordnern, die so heißen wie sie.</summary>
    internal static IEnumerable<AreaRow> DotNet(string root, string arch, bool system)
    {
        foreach (var (folder, name) in new[] { ("shared/Microsoft.NETCore.App", ".NET-Laufzeit"), ("shared/Microsoft.AspNetCore.App", "ASP.NET Core"), ("shared/Microsoft.WindowsDesktop.App", ".NET Desktop"), ("sdk", ".NET SDK") })
            foreach (var dir in Dirs(Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar))))
                if (Path.GetFileName(dir) is var version && Regex.IsMatch(version, @"^\d+\.\d+\.\d+") && version.Split('.') is var p)
                    yield return Runtime($"{name} {p[0]}{(p[0] is "1" or "2" or "3" ? "." + p[1] : "")}", ".NET", version, arch, "dotnet", p[0] is "1" or "2" or "3" ? $"{p[0]}.{p[1]}" : p[0], dir, "Microsoft", system);
    }

    /// <summary>Jede Java-Ausgabe legt eine Datei „release“ mit Version und Hersteller an.</summary>
    private static IEnumerable<AreaRow> Java()
    {
        var homes = new List<string>();
        if (OperatingSystem.IsWindows())
            foreach (var root in new[] { @"C:\Program Files", @"C:\Program Files (x86)" })
                foreach (var maker in new[] { "Java", "Eclipse Adoptium", "Eclipse Foundation", "AdoptOpenJDK", "Microsoft", "Amazon Corretto", "Zulu", "BellSoft", "OpenJDK", "Semeru", "SapMachine", "RedHat", "Azul Systems" })
                    homes.AddRange(Dirs(Path.Combine(root, maker), maker == "Microsoft" ? "jdk*" : "*"));
        else if (OperatingSystem.IsMacOS()) homes.AddRange(Dirs("/Library/Java/JavaVirtualMachines").Select(d => Path.Combine(d, "Contents", "Home")));
        else homes.AddRange(Dirs("/usr/lib/jvm").Concat(Dirs("/opt", "*jdk*")).Concat(Dirs("/opt", "*java*")).Where(d => new DirectoryInfo(d).LinkTarget is null));
        return homes.Select(home => JavaRow(Read(Path.Combine(home, "release")), home, home.StartsWith("/usr/lib/jvm", StringComparison.Ordinal))).OfType<AreaRow>();
    }

    internal static AreaRow? JavaRow(string release, string home, bool system)
    {
        string? Value(string name) => Regex.Match(release, $"^{name}=\"?([^\"\\r\\n]*)\"?", RegexOptions.Multiline) is { Success: true } m && m.Groups[1].Value.Trim() is { Length: > 0 } v ? v : null;
        if (Value("JAVA_VERSION") is not { } version) return null;
        // Bis Java 8 hieß es „1.8.0_391“.
        var major = version.StartsWith("1.", StringComparison.Ordinal) ? version[2..].Split('.', '_')[0] : version.Split('.', '-', '+')[0];
        var maker = Value("IMPLEMENTOR") ?? (home.Contains("Program Files", StringComparison.Ordinal) && home.Contains(@"\Java\", StringComparison.Ordinal) ? "Oracle Corporation" : null);
        bool Is(string text) => maker?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        var product = Is("Oracle") ? "oracle" : Is("Adoptium") || Is("Temurin") || Is("AdoptOpenJDK") ? "temurin" : Is("Microsoft") ? "msjdk" : Is("Amazon") ? "corretto" : Is("Azul") ? "zulu" : "java";
        // Aus den Paketen der Distribution kommt Java ohne eigenen Namen des Herstellers.
        return Runtime($"Java {major}", "Java", version, Value("OS_ARCH") switch { "amd64" or "x86_64" or "aarch64" => "64", "x86" or "i386" or "i586" => "32", _ => null }, product, major, home, maker, system && product == "java");
    }

    /// <summary>Release-Nummern aus „How to: Determine which .NET Framework versions are installed“.</summary>
    internal static string? FrameworkVersion(int release) => release switch
    {
        >= 533320 => "4.8.1", >= 528040 => "4.8", >= 461808 => "4.7.2", >= 461308 => "4.7.1", >= 460798 => "4.7", >= 394802 => "4.6.2", >= 394254 => "4.6.1", >= 393295 => "4.6", >= 379893 => "4.5.2", >= 378675 => "4.5.1", >= 378389 => "4.5", _ => null,
    };

    [SupportedOSPlatform("windows")]
    private static IEnumerable<AreaRow> FrameworkWindows()
    {
        const string Ndp = @"SOFTWARE\Microsoft\NET Framework Setup\NDP";
        if (Machine(Ndp + @"\v4\Full", "Release") is int release && FrameworkVersion(release) is { } four) yield return Runtime($".NET Framework {four}", ".NET Framework", Machine(Ndp + @"\v4\Full", "Version") as string ?? four, null, "netfx", four, maker: "Microsoft");
        if (Machine(Ndp + @"\v3.5", "Install") is 1) yield return Runtime(".NET Framework 3.5", ".NET Framework", Machine(Ndp + @"\v3.5", "Version") as string ?? "3.5", null, "netfx", "3.5", maker: "Microsoft");
    }

    /// <summary>Aus der Programmliste: „Microsoft Visual C++ 2015-2022 Redistributable (x64) - 14.44.35211“, neuer „Microsoft Visual C++ v14 Redistributable (x64)“.</summary>
    internal static IEnumerable<AreaRow> VisualC(IEnumerable<SoftwareDto> software)
    {
        foreach (var s in software)
        {
            if (Regex.Match(s.Name, @"^Microsoft Visual C\+\+\s+(?:v14|(\d{4})(?:\s*-\s*(\d{4}))?)\b.*Redistributable", RegexOptions.IgnoreCase) is not { Success: true } m) continue;
            var number = s.Version ?? Regex.Match(s.Name, @"\d+\.\d+\.\d+(\.\d+)?").Value;
            var major = number.Split('.')[0];
            var arch = Regex.IsMatch(s.Name, @"x64|arm64|amd64", RegexOptions.IgnoreCase) ? "64" : Regex.IsMatch(s.Name, @"x86", RegexOptions.IgnoreCase) || s.Source.EndsWith("32", StringComparison.Ordinal) ? "32" : null;
            yield return Runtime($"Visual C++ {(m.Groups[1].Success ? m.Groups[1].Value + (m.Groups[2].Success ? "-" + m.Groups[2].Value : "") : "v14")}", "Visual C++", number, arch, "vcredist", major == "14" && number.Split('.') is { Length: > 1 } p ? $"14.{p[1]}" : major, maker: "Microsoft");
        }
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<AreaRow> PowerShellWindows()
    {
        if (Machine(@"SOFTWARE\Microsoft\PowerShell\3\PowerShellEngine", "PowerShellVersion") is string five) yield return Runtime($"Windows PowerShell {string.Join('.', five.Split('.').Take(2))}", "PowerShell", five, null, "winps", string.Join('.', five.Split('.').Take(2)), maker: "Microsoft", system: five.StartsWith("5.1", StringComparison.Ordinal));
        foreach (var dir in Dirs(@"C:\Program Files\PowerShell").Concat(Dirs(@"C:\Program Files (x86)\PowerShell")))
            if (File.Exists(Path.Combine(dir, "pwsh.exe")) && CleanText.Of(System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(dir, "pwsh.exe")).ProductVersion) is { Length: > 0 } version) yield return Pwsh(version, dir);
    }

    private static IEnumerable<AreaRow> PowerShellUnix()
    {
        foreach (var dir in Dirs("/opt/microsoft/powershell").Concat(Dirs("/usr/local/microsoft/powershell")).Append("/snap/powershell/current/opt/powershell"))
            if (Regex.Match(SystemTool.Run(Path.Combine(dir, "pwsh"), "-NoLogo", "-Version"), @"PowerShell (\S+)") is { Success: true } m) yield return Pwsh(m.Groups[1].Value, dir);
    }

    internal static AreaRow Pwsh(string version, string dir)
    {
        version = Regex.Match(version, @"^\d+(\.\d+)*(-[A-Za-z0-9.]+)?").Value;
        var cycle = string.Join('.', version.Split('-')[0].Split('.').Take(2));
        return Runtime($"PowerShell {cycle}", "PowerShell", version, null, "pwsh", cycle, dir, "Microsoft");
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<AreaRow> PythonWindows()
    {
        var rows = new List<AreaRow>();
        void From(RegistryKey? core, string? arch)
        {
            foreach (var name in core?.GetSubKeyNames() ?? [])
            {
                using var key = core!.OpenSubKey(name);
                if (key is null) continue;
                using var install = key.OpenSubKey("InstallPath");
                // Nach dem Entfernen bleibt der Schlüssel manchmal stehen, dann fehlt der Ordner.
                if (install?.Text(null) is not { Length: > 0 } path || !File.Exists(Path.Combine(path, "python.exe"))) continue;
                rows.Add(Python(key.Text("Version") ?? name.Split('-')[0], arch ?? (key.Text("SysArchitecture") == "32bit" || name.EndsWith("-32", StringComparison.Ordinal) ? "32" : "64"), path.TrimEnd('\\'), false));
            }
        }
        using (var core = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Python\PythonCore")) From(core, null);
        using (var core = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Python\PythonCore")) From(core, "32");
        PerUser("Python", @"Software\Python\PythonCore", (_, core) => { From(core, null); return Array.Empty<int>(); }).ToList();
        return rows;
    }

    private static IEnumerable<AreaRow> PythonUnix()
    {
        if (OperatingSystem.IsMacOS())
        {
            foreach (var dir in Dirs("/Library/Frameworks/Python.framework/Versions").Concat(Dirs("/opt/homebrew/opt", "python@*")).Concat(Dirs("/usr/local/opt", "python@*")))
                if (Path.GetFileName(dir).Replace("python@", "", StringComparison.Ordinal) is var cycle && Regex.IsMatch(cycle, @"^\d+\.\d+$") && PythonVersion(Path.Combine(dir, "bin", "python" + cycle)) is { } version) yield return Python(version, null, dir, false);
            yield break;
        }
        foreach (var (folder, system) in new[] { ("/usr/bin", true), ("/usr/local/bin", false) })
            foreach (var file in Files(folder, "python*").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^python\d\.\d+$")))
                if (PythonVersion(file) is { } version) yield return Python(version, null, file, system);
    }

    private static string? PythonVersion(string file) => Regex.Match(SystemTool.Run(file, "--version"), @"Python (\d+\.\d+\.\d+\S*)") is { Success: true } m ? m.Groups[1].Value : null;

    internal static AreaRow Python(string version, string? arch, string path, bool system)
    {
        var cycle = string.Join('.', version.Split('.').Take(2));
        return Runtime($"Python {cycle}", "Python", version, arch, "python", cycle, path, null, system);
    }

    // ---- Programmnutzung ----
    /// <summary>Ein Start: ganzer Pfad ohne Laufwerk, nur der Dateiname (Prefetch) oder der Name der Verknüpfung. Der Benutzer bleibt außen vor.</summary>
    internal sealed record Started(string? Path, string? File, string? Link, DateTimeOffset At);

    [SupportedOSPlatform("windows")]
    private static List<AreaRow> UsageWindows()
    {
        var seen = new List<Started>();
        // Der Explorer merkt sich je Benutzer, was über Startmenü, Taskleiste und Doppelklick gestartet wurde.
        seen.AddRange(PerUser("Programmnutzung", @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist", (_, root) =>
        {
            var list = new List<Started>();
            foreach (var id in root.GetSubKeyNames())
            {
                using var count = root.OpenSubKey(id + @"\Count");
                foreach (var name in count?.GetValueNames() ?? []) if (count!.GetValue(name) is byte[] data && UserAssist(name, data) is { } x) list.Add(x);
            }
            return list;
        }));
        // Windows 10 und 11 halten die letzten Tage aller Programme fest, auch die im Hintergrund.
        using (var bam = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings"))
            foreach (var sid in bam?.GetSubKeyNames() ?? [])
                using (var user = bam!.OpenSubKey(sid))
                    foreach (var name in user?.GetValueNames() ?? []) if (user!.GetValue(name) is byte[] { Length: >= 8 } data && Regex.Match(name, @"^\\Device\\HarddiskVolume\d+(\\.+)$") is { Success: true } m && FileTime(data, 0) is { } at) seen.Add(new(CleanText.Of(m.Groups[1].Value), null, null, at));
        // Windows aktualisiert diese Dateien bei jedem Start. Auf Servern ist das ab Werk aus.
        foreach (var file in Files(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch"), "*.pf"))
            if (Regex.Match(Path.GetFileName(file), @"^(.+)-[0-9A-F]{8}\.pf$", RegexOptions.IgnoreCase) is { Success: true } m) seen.Add(new(null, m.Groups[1].Value, null, File.GetLastWriteTimeUtc(file)));
        return UsageRows((SoftwareActions.Collect() ?? []).Select(s => (s, ProgramFiles(s))), seen);
    }

    /// <summary>Programmdateien einer Anwendung, höchstens drei Ordner tief.</summary>
    private static List<string> ProgramFiles(SoftwareDto s)
    {
        var folder = s.Location?.Trim('"', ' ').TrimEnd('\\') is { Length: > 3 } given ? given : s.File is { } file ? Path.GetDirectoryName(file) : null;
        // Ordner, in denen viele Programme liegen, sagen nichts über dieses eine.
        if (folder is null || folder.Count(c => c == '\\') < 2 || folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return s.File is { } only && only.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? [only] : [];
        try { return [.. Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 3 }).Take(400)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return s.File is { } f ? [f] : []; }
    }

    /// <summary>Name in ROT13, ab Stelle 60 der letzte Start. Bekannte Ordner stehen als Kennung davor.</summary>
    internal static Started? UserAssist(string name, byte[] data)
    {
        if (data.Length < 68 || FileTime(data, 60) is not { } at) return null;
        var text = new string([.. name.Select(c => c switch { >= 'a' and <= 'z' => (char)((c - 'a' + 13) % 26 + 'a'), >= 'A' and <= 'Z' => (char)((c - 'A' + 13) % 26 + 'A'), _ => c })]);
        if (text.StartsWith("UEME_", StringComparison.Ordinal)) return null;
        if (text.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return new(null, null, text.Split('\\')[^1][..^4], at);
        text = Regex.Replace(text, @"^\{([0-9A-Fa-f-]{36})\}", m => m.Groups[1].Value.ToUpperInvariant() switch
        {
            "6D809377-6AF0-444B-8957-A3773F02200E" or "905E63B6-C1BF-494E-B29C-65B732D3D21A" => @"C:\Program Files", "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E" => @"C:\Program Files (x86)",
            "F1B32785-6FBA-4FCF-9D55-7B8E7F157091" => @"C:\?\AppData\Local", _ => m.Value,
        });
        return text.Length > 3 && text[1] == ':' && text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new(text[2..], null, null, at) : null;
    }

    private static DateTimeOffset? FileTime(byte[] data, int start)
        => BitConverter.ToInt64(data, start) is > 0 and var ticks && ticks < 2650467743990000000 && DateTimeOffset.FromFileTime(ticks) is { Year: > 2000 } at ? at.ToUniversalTime() : null;

    /// <summary>Diese Dateien gehören zu vielen Programmen oder starten von allein und sagen nichts über die Nutzung.</summary>
    internal static bool IsHelper(string file) => Regex.IsMatch(Path.GetFileNameWithoutExtension(file.Replace('\\', '/')), @"^(unins|uninst|setup|install|update|upgrade|maintenance|crash|elevat|repair|report|helper|service|notif|vc_?redist|dotnet)|(setup|install(er)?|updat(e|er)|uninstall(er)?|crash(pad|report).*|helper|service|svc|elevation|notification.*)$", RegexOptions.IgnoreCase);

    internal static List<AreaRow> UsageRows(IEnumerable<(SoftwareDto Software, List<string> Files)> programs, IReadOnlyList<Started> seen)
    {
        static Dictionary<string, DateTimeOffset> Latest(IEnumerable<(string? Key, DateTimeOffset At)> all) => all.Where(x => x.Key is not null).GroupBy(x => x.Key!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Max(x => x.At), StringComparer.OrdinalIgnoreCase);
        var (paths, names, links) = (Latest(seen.Select(s => (s.Path, s.At))), Latest(seen.Select(s => (s.File, s.At))), Latest(seen.Select(s => (s.Link, s.At))));
        // Liegt eine Datei gleichen Namens bei mehreren Programmen, verrät Prefetch nicht, welche davon lief.
        var all = programs.Select(p => (p.Software, Files: p.Files.Where(f => !IsHelper(f)).ToList())).ToList();
        var shared = all.SelectMany(p => p.Files.Select(f => FileKey(f)).Distinct(StringComparer.OrdinalIgnoreCase)).GroupBy(f => f, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = new List<AreaRow>();
        foreach (var (s, files) in all)
        {
            var hits = new List<DateTimeOffset>();
            foreach (var f in files)
            {
                if (f.Length > 2 && f[1] == ':' && paths.TryGetValue(f[2..], out var exact)) hits.Add(exact);
                // Programme im Ordner eines Benutzers: Die Kennung steht dort ohne seinen Namen.
                else if (f.IndexOf(@"\AppData\Local\", StringComparison.OrdinalIgnoreCase) is > 0 and var local && paths.TryGetValue(@"\?" + f[local..], out var own)) hits.Add(own);
                if (!shared.Contains(FileKey(f)) && names.TryGetValue(FileKey(f), out var pre)) hits.Add(pre);
            }
            var plain = PlainName(s.Name);
            if (links.TryGetValue(s.Name, out var link) || links.TryGetValue(plain, out link)) hits.Add(link);
            // Ohne eigene Programmdatei ist es etwas wie ein Treiber oder eine Laufzeit, danach fragt hier niemand.
            if (files.Count == 0 && hits.Count == 0) continue;
            rows.Add(new(("title", s.Name), ("last", hits.Count == 0 ? null : (object)hits.Max().UtcDateTime.Date.AddHours(12)), ("version", s.Version), ("maker", s.Publisher), ("installed", s.Installed?.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc)), ("size", s.SizeBytes)));
        }
        return rows.GroupBy(r => (r.Text("title"), r.Text("version"))).Select(g => g.MaxBy(r => r.GetValueOrDefault("last") as long? ?? 0)!).OrderBy(r => r.GetValueOrDefault("last") as long? ?? 0).ThenBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Prefetch kürzt Namen auf 29 Zeichen.</summary>
    private static string FileKey(string file) => Path.GetFileName(file.Replace('\\', '/')) is { Length: > 29 } name ? name[..29] : Path.GetFileName(file.Replace('\\', '/'));

    /// <summary>„7-Zip 24.08 (x64)“ → „7-Zip“, so heißen meist die Verknüpfungen.</summary>
    internal static string PlainName(string name) => Regex.Replace(Regex.Replace(name, @"\s*\([^)]*\)", ""), @"\s+(version\s+)?v?\d+(\.\d+)+.*$", "", RegexOptions.IgnoreCase).Trim();

    private static List<AreaRow> UsageMac()
    {
        var rows = new List<AreaRow>();
        foreach (var app in Dirs("/Applications", "*.app"))
        {
            var facts = SystemTool.Run("/usr/bin/mdls", "-name", "kMDItemLastUsedDate", "-name", "kMDItemVersion", "-name", "kMDItemDateAdded", app);
            if (facts.Length > 0) rows.Add(MacUsage(Path.GetFileNameWithoutExtension(app), facts));
        }
        return rows.OrderBy(r => r.GetValueOrDefault("last") as long? ?? 0).ToList();
    }

    /// <summary>„kMDItemLastUsedDate = 2026-11-02 08:15:00 +0000“, bei nie gestarteten „(null)“.</summary>
    internal static AreaRow MacUsage(string name, string facts)
    {
        DateTime? Day(string key) => Regex.Match(facts, $@"{key}\s*=\s*(\d{{4}}-\d\d-\d\d)") is { Success: true } m ? DateTime.ParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).AddHours(12) : null;
        return new(("title", name), ("last", Day("kMDItemLastUsedDate")), ("version", Regex.Match(facts, "kMDItemVersion\\s*=\\s*\"([^\"]+)\"").Groups[1].Value), ("installed", Day("kMDItemDateAdded")));
    }

    // ---- Akku ----
    /// <param name="health">Restkapazität in Prozent, falls das Gerät sie selbst nennt.</param>
    internal static AreaRow? Battery(string? name, long design, long full, int? cycles, string? maker, string? kind, string? serial, int? health = null)
    {
        health ??= design > 0 && full > 0 ? (int)Math.Min(100, Math.Round(full * 100.0 / design)) : null;
        if (health is null && cycles is null) return null;
        var (state, tone) = health switch { null => ("Unbekannt", null), >= 80 => ("Gut", "ok"), >= 60 => ("Nachgelassen", "warn"), _ => ("Verbraucht", "bad") };
        return new(("title", string.IsNullOrWhiteSpace(name) ? "Akku" : name), ("state", state), ("tone", tone), ("health", health), ("cycles", cycles is > 0 ? cycles : null), ("full", full > 0 ? full : null), ("design", design > 0 ? design : null), ("maker", maker), ("kind", kind), ("serial", serial));
    }

    [SupportedOSPlatform("windows")]
    private static List<AreaRow> BatteryWindows()
    {
        if (Actions.VendorUpdates.NoBattery()) return [];
        if (WindowsSystem.Query(WindowsSystem.Cim, "SELECT DeviceID FROM Win32_Battery", o => WindowsSystem.Text(o, "DeviceID")).Count == 0) return [];
        var file = Path.Combine(Path.GetTempPath(), $"bastion-akku-{Guid.NewGuid():N}.xml");
        try
        {
            SystemTool.Run(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/batteryreport", "/xml", "/output", file, "/duration", "1");
            return BatteryReport(Read(file));
        }
        finally { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    internal static List<AreaRow> BatteryReport(string xml)
    {
        if (xml.Length == 0) { Gaps.Note(); return []; }
        XDocument doc;
        try { doc = XDocument.Parse(CleanText.Of(xml)!); } catch (System.Xml.XmlException) { Gaps.Note(); return []; }
        return doc.Descendants().Where(e => e.Name.LocalName == "Battery" && e.Parent?.Name.LocalName == "Batteries").Select(b =>
        {
            string? Of(string name) => b.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } v ? v : null;
            long Number(string name) => long.TryParse(Of(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            return Battery(Of("Id"), Number("DesignCapacity"), Number("FullChargeCapacity"), Number("CycleCount") is > 0 and < 100000 and var c ? (int)c : null, Of("Manufacturer"), BatteryKind(Of("Chemistry")), Of("SerialNumber"));
        }).OfType<AreaRow>().ToList();
    }

    private static string? BatteryKind(string? code) => code?.ToUpperInvariant() switch { "LION" or "LI-I" or "LI-ION" or "LIO" => "Lithium-Ionen", "LIP" or "LIPO" or "LI-P" or "LI-POLY" => "Lithium-Polymer", "NIMH" => "Nickel-Metallhydrid", "PBAC" => "Blei", _ => code };

    private static List<AreaRow> BatteryLinux()
        => [.. Dirs("/sys/class/power_supply").Where(d => Read(Path.Combine(d, "type")).Trim() == "Battery" && Read(Path.Combine(d, "scope")).Trim() != "Device").Select(d => BatteryFolder(name => Read(Path.Combine(d, name)).Trim() is { Length: > 0 } v ? v : null)).OfType<AreaRow>()];

    /// <summary>Der Kernel nennt Mikrowattstunden oder Mikroamperestunden, letztere mal Spannung.</summary>
    internal static AreaRow? BatteryFolder(Func<string, string?> read)
    {
        long Number(string name) => long.TryParse(read(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var volt = Number("voltage_min_design") is > 0 and var v ? v / 1e6 : 0;
        long Capacity(string energy, string charge) => Number(energy) is > 0 and var e ? e / 1000 : (long)(Number(charge) / 1000.0 * volt);
        var (design, full) = (Capacity("energy_full_design", "charge_full_design"), Capacity("energy_full", "charge_full"));
        int? health = design == 0 && Number("charge_full_design") is > 0 and var d ? (int)Math.Min(100, Math.Round(Number("charge_full") * 100.0 / d)) : null;
        return Battery(read("model_name"), design, full, Number("cycle_count") is > 0 and var c ? (int)c : null, read("manufacturer"), BatteryKind(read("technology")), read("serial_number"), health);
    }

    private static List<AreaRow> BatteryMac() => SystemTool.Run("/usr/sbin/system_profiler", "SPPowerDataType", "-json") is { Length: > 0 } json ? MacBattery(json) : [];

    internal static List<AreaRow> MacBattery(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (At(doc.RootElement, "SPPowerDataType") is not { ValueKind: System.Text.Json.JsonValueKind.Array } parts) return [];
        return parts.EnumerateArray().Select(p =>
        {
            if (At(p, "sppower_battery_health_info") is not { } health) return null;
            int? Number(string name) => int.TryParse(Str(At(health, name))?.TrimEnd('%', ' '), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
            return Battery("Akku", 0, 0, Number("sppower_battery_cycle_count"), "Apple", null, Str(At(p, "sppower_battery_model_info", "sppower_battery_serial_number")), Number("sppower_battery_health_maximum_capacity"));
        }).OfType<AreaRow>().ToList();
    }
}
