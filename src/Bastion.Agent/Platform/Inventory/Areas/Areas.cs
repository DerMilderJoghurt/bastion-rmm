using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>Eine Zeile eines Bereichs aus <see cref="SystemAreas"/>: Name der Spalte → Text, Zahl oder Millisekunden seit 1970.</summary>
internal sealed class AreaRow : Dictionary<string, object?>
{
    public AreaRow(params (string Key, object? Value)[] values) { foreach (var (key, value) in values) Put(key, value); }
    public string Text(string key) => this.GetValueOrDefault(key) as string ?? "";
    public AreaRow Put(string key, object? value)
    {
        value = value switch
        {
            DateTimeOffset d => d.Year is > 1980 and < 9000 ? d.ToUnixTimeMilliseconds() : null,
            DateTime d => d.Year is > 1980 and < 9000 ? new DateTimeOffset(d).ToUnixTimeMilliseconds() : null,
            string s => CleanText.Of(s)!.Trim(),
            _ => value,
        };
        if (value is not (null or "")) this[key] = value;
        return this;
    }
}

/// <summary>
/// Die Bereiche aus <see cref="SystemAreas"/> auslesen (ab 0.79.0). Jede Methode gibt null zurück, wenn es den Bereich auf diesem Gerät nicht gibt:
/// Er taucht dann in Bastion nicht auf. Eine leere Liste heißt dagegen: nachgesehen, nichts da.
/// Kennwörter, Schlüssel und Inhalte von Dateien, Postfächern oder Datenbanken liest hier nichts aus.
/// </summary>
internal static partial class Areas
{
    public const int MaxRows = 5000;

    public static string? Collect(string kind)
    {
        var rows = kind switch
        {
            "sys.extensions" => Extensions(),
            "sys.remotetools" => RemoteTools(),
            "sys.storeapps" => OperatingSystem.IsWindows() ? StoreApps() : null,
            "sys.office" => OperatingSystem.IsWindows() ? Office() : null,
            "sys.defaults" => OperatingSystem.IsWindows() ? Defaults() : null,
            "sys.containers" => Containers(),
            "sys.attached" => OperatingSystem.IsWindows() ? AttachedWindows() : OperatingSystem.IsMacOS() ? AttachedMac() : AttachedLinux(),
            "sys.memory" => OperatingSystem.IsWindows() ? MemoryWindows() : OperatingSystem.IsMacOS() ? MemoryMac() : MemoryLinux(),
            "sys.mobile" => OperatingSystem.IsWindows() ? MobileWindows() : OperatingSystem.IsMacOS() ? null : MobileLinux(),
            "sys.win11" => OperatingSystem.IsWindows() ? Windows11.Collect() : null,
            "sys.time" => Time(),
            BackupAreas.Jobs or BackupAreas.Runs => OperatingSystem.IsWindows() ? BackupJobs.Collect(kind) : null,
            BackupAreas.Space => OperatingSystem.IsWindows() ? VeeamSpace.Collect() : null,
            PowerRules.Area => PowerSettings.Read() is { } power ? [PowerSettings.Row(power)] : null,
            SystemAreas.RuntimeArea => Runtimes(),
            SystemAreas.UsageArea => OperatingSystem.IsWindows() ? UsageWindows() : OperatingSystem.IsMacOS() ? UsageMac() : null,
            "sys.battery" => OperatingSystem.IsWindows() ? BatteryWindows() : OperatingSystem.IsMacOS() ? BatteryMac() : BatteryLinux(),
            "sys.secureboot" => OperatingSystem.IsWindows() ? SecureBoot() : null,
            "sys.hardening" => OperatingSystem.IsWindows() ? Hardening() : null,
            "sys.audit" => OperatingSystem.IsWindows() ? AuditPolicy() : null,
            "sys.privacy" => OperatingSystem.IsWindows() ? AppAccess() : null,
            "sys.defender" => OperatingSystem.IsWindows() ? DefenderExclusions() : null,
            "sys.sshkeys" => SshKeys(),
            "sys.macsecurity" => OperatingSystem.IsMacOS() ? MacSecurity() : null,
            "sys.macprofiles" => OperatingSystem.IsMacOS() ? MacProfiles() : null,
            "sys.profiles" => OperatingSystem.IsWindows() ? ProfilesWindows() : ProfilesUnix(),
            "sys.drives" => OperatingSystem.IsWindows() ? DrivesWindows() : DrivesUnix(),
            "sys.onedrive" => OperatingSystem.IsWindows() ? OneDrive() : null,
            "sys.outlook" => OperatingSystem.IsWindows() ? OutlookFiles() : null,
            "sys.entra" => OperatingSystem.IsWindows() ? Entra() : null,
            "sys.policies" => OperatingSystem.IsWindows() ? Policies() : null,
            "sys.wifi" => OperatingSystem.IsWindows() ? WifiWindows() : OperatingSystem.IsMacOS() ? WifiMac() : WifiLinux(),
            "sys.vpn" => OperatingSystem.IsWindows() ? VpnWindows() : OperatingSystem.IsMacOS() ? VpnMac() : VpnLinux(),
            "sys.cron" => OperatingSystem.IsWindows() ? null : Cron(),
            "sys.sql" => OperatingSystem.IsWindows() ? Sql() : null,
            "sys.websites" => OperatingSystem.IsWindows() ? Websites() : null,
            "sys.dhcp" => OperatingSystem.IsWindows() ? Dhcp() : null,
            "sys.dns" => OperatingSystem.IsWindows() ? Dns() : null,
            "sys.exchange" => OperatingSystem.IsWindows() ? Exchange() : null,
            "sys.domain" => OperatingSystem.IsWindows() ? Domain() : null,
            "sys.stale" => OperatingSystem.IsWindows() ? Stale() : null,
            "sys.licenses" => OperatingSystem.IsWindows() ? Licenses() : null,
            _ => null,
        };
        return rows is null ? null : JsonSerializer.Serialize(rows.Take(MaxRows), CleanTextConverter.Web);
    }

    // ---- Benutzer ----
    /// <param name="Id">Windows: SID, sonst der Name.</param>
    internal sealed record Person(string Id, string Name, string Home);

    /// <summary>Alle Menschen mit einem Ordner auf dem Gerät.</summary>
    internal static List<Person> People()
    {
        if (OperatingSystem.IsWindows()) return WindowsPeople();
        if (OperatingSystem.IsMacOS())
            return Dirs("/Users").Where(d => Path.GetFileName(d) is not ("Shared" or "Guest") and not ['.', ..]).Select(d => new Person(Path.GetFileName(d), Path.GetFileName(d), d)).Append(new("root", "root", "/var/root")).ToList();
        return ParsePasswd(Read("/etc/passwd"));
    }

    [SupportedOSPlatform("windows")]
    private static List<Person> WindowsPeople()
        => UserHives.Profiles().Where(p => Directory.Exists(p.Directory)).Select(p => new Person(p.Sid, UserHives.AccountName(p.Sid), p.Directory)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>root und normale Benutzer mit Anmeldung.</summary>
    internal static List<Person> ParsePasswd(string text)
        => text.Split('\n').Select(l => l.Split(':')).Where(p => p.Length >= 7 && int.TryParse(p[2], out var uid) && (uid == 0 || uid is >= 1000 and < 60000) && !p[6].EndsWith("/nologin", StringComparison.Ordinal) && !p[6].EndsWith("/false", StringComparison.Ordinal))
            .Select(p => new Person(p[0], p[0], p[5])).DistinctBy(p => p.Id).ToList();

    /// <summary>Registrierung eines Benutzers lesen, auch wenn er nicht angemeldet ist. Klappt es nicht, fehlt nur dieser Benutzer.</summary>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<T> PerUser<T>(string what, string key, Func<Person, Microsoft.Win32.RegistryKey, IEnumerable<T>> read)
    {
        var all = new List<T>();
        foreach (var p in People())
            try { all.AddRange(UserHives.Use(p.Id, key, false, k => k is null ? [] : read(p, k).ToList())); }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException) { SystemInventory.Missing($"{what} von {p.Name}", ex.Message); }
        return all;
    }

    // ---- Dateien ----
    private static string Read(string file) { try { return File.ReadAllText(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; } }
    private static string[] Dirs(string path, string pattern = "*") { try { return Directory.Exists(path) ? Directory.GetDirectories(path, pattern) : []; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; } }
    private static string[] Files(string path, string pattern = "*") { try { return Directory.Exists(path) ? Directory.GetFiles(path, pattern) : []; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; } }
    private static JsonElement? Json(string file)
    {
        try { return JsonDocument.Parse(Read(file) is { Length: > 0 } text ? text : "null", new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }).RootElement is { ValueKind: JsonValueKind.Object } o ? o : null; }
        catch (JsonException) { return null; }
    }
    private static JsonElement? At(JsonElement? e, params string[] path)
    {
        foreach (var p in path) { if (e is not { ValueKind: JsonValueKind.Object } o || !o.TryGetProperty(p, out var next)) return null; e = next; }
        return e;
    }
    private static string? Str(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString() : e is { ValueKind: JsonValueKind.Number } n ? n.GetRawText() : null;

    /// <summary>Größe eines Ordners. Verknüpfungen zählen nicht, und der Vorgang läuft mit niedrigster Priorität und kleinen Pausen.</summary>
    internal static long SizeOf(string folder, CancellationToken ct)
    {
        long sum = 0;
        var seen = 0;
        var open = new Stack<string>([folder]);
        while (open.TryPop(out var dir))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
                {
                    if (++seen % 4000 == 0) Thread.Sleep(15);
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && e.LinkTarget is not null) continue;
                    if (e is DirectoryInfo) open.Push(e.FullName); else sum += ((FileInfo)e).Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return sum;
    }

    /// <summary>Führt etwas Langes mit niedrigster Priorität aus, unter Windows auch auf der Platte.</summary>
    internal static T Quietly<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            if (OperatingSystem.IsWindows()) SetThreadPriority(GetCurrentThread(), 0x00010000);
            try { result = work(); } catch (Exception ex) { error = ex; }
        }) { IsBackground = true, Priority = ThreadPriority.Lowest };
        thread.Start(); thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern bool SetThreadPriority(IntPtr thread, int priority);

    // ---- PowerShell ----
    /// <summary>Skript, das eine Liste von Objekten ausgibt. Zeitpunkte kommen als Millisekunden, dafür gibt es ms().</summary>
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> Script(string script, int seconds = 90)
    {
        const string Head = """
            function ms($d) { if ($d -and $d.Year -gt 1980 -and $d.Year -lt 9000) { ([DateTimeOffset]$d).ToUnixTimeMilliseconds() } }
            $rows = New-Object System.Collections.ArrayList
            function add($h) { [void]$rows.Add([pscustomobject]$h) }

            """;
        var result = PowerShellRunner.RunAsync(Head + script + "\nConvertTo-Json -InputObject @($rows) -Compress -Depth 4", timeout: TimeSpan.FromSeconds(seconds)).GetAwaiter().GetResult();
        if (result.ExitCode != 0) throw new InvalidOperationException(result.Error.Length > 0 ? result.Error : "PowerShell hat die Abfrage abgebrochen.");
        return ParseRows(result.Output);
    }

    internal static List<AreaRow> ParseRows(string json)
    {
        var rows = new List<AreaRow>();
        if (json.Length == 0) return rows;
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToArray() : [doc.RootElement])
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var row = new AreaRow();
            foreach (var p in e.EnumerateObject())
                row.Put(p.Name, p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(), JsonValueKind.Number => p.Value.TryGetInt64(out var n) ? n : p.Value.GetDouble(), JsonValueKind.True => "Ja", JsonValueKind.False => "Nein",
                    JsonValueKind.Array => string.Join('\n', p.Value.EnumerateArray().Select(x => x.ToString())), _ => null,
                });
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Wenn das Programm fehlt, gibt es den Bereich nicht.</summary>
    [SupportedOSPlatform("windows")]
    private static bool HasService(string name) => WindowsServices.Installed(name);
    [SupportedOSPlatform("windows")]
    private static bool Closed(Microsoft.Win32.RegistryKey key) { key.Dispose(); return true; }

    private static string Days(double days) => days < 1 ? "heute" : days < 2 ? "1 Tag" : $"{days:0} Tage";
}
