using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Bastion.Agent.Platform;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// BIOS, Firmware und Treiber von Dell, HP und Lenovo (ab 0.67.0), nur auf echten Geräten. Bastion liefert nichts davon mit:
/// Dell Command | Update und HP Image Assistant kommen per winget vom Hersteller, für Lenovo lädt Bastion das freie PowerShell-Modul
/// LSUClient (MIT) in einer festen, geprüften Fassung. Alles geschieht nur per Klick, neu gestartet wird nie.
/// </summary>
internal static class VendorUpdates
{
    public const string SetupId = "vendor:setup", ScanId = "vendor:scan", BiosId = "vendor:bios", DriverId = "vendor:driver";

    internal enum Vendor { Dell, Hp, Lenovo }

    /// <summary>Hersteller aus den Angaben des BIOS. Virtuelle Maschinen und Server mit eigenen Werkzeugen (PowerEdge, ProLiant, ThinkSystem) fallen heraus.</summary>
    internal static Vendor? Detect(string? manufacturer, string? model)
    {
        var maker = manufacturer?.Trim() ?? "";
        var type = model ?? "";
        if (new[] { "PowerEdge", "PowerVault", "ProLiant", "ThinkSystem", "Virtual" }.Any(s => type.Contains(s, StringComparison.OrdinalIgnoreCase))) return null;
        return maker.ToUpperInvariant() switch { "DELL INC." or "DELL" or "ALIENWARE" => Vendor.Dell, "HP" or "HEWLETT-PACKARD" => Vendor.Hp, "LENOVO" => Vendor.Lenovo, _ => null };
    }

    /// <param name="Bios">BIOS bzw. UEFI; alles andere läuft unter „Treiber und Firmware“.</param>
    internal sealed record Found(string Name, string? Installed, string? Version, bool Bios);

    private static readonly string Folder = Path.Combine(AgentPaths.DefaultDataDirectory(), "vendor");
    private static (List<Found> Items, DateTime At)? _last;

    internal static string Label(Vendor vendor) => vendor switch { Vendor.Dell => "Dell", Vendor.Hp => "HP", _ => "Lenovo" };
    internal static string ToolName(Vendor vendor) => vendor switch { Vendor.Dell => "Dell Command | Update", Vendor.Hp => "HP Image Assistant", _ => "LSUClient" };

    [SupportedOSPlatform("windows")]
    private static Vendor? Here()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return Detect(bios?.Text("SystemManufacturer"), $"{bios?.Text("SystemProductName")} {bios?.Text("SystemFamily")}");
    }

    private static string ProgramFiles(bool x86) => Environment.GetFolderPath(x86 ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles);

    /// <summary>
    /// Nur aus Ordnern, in die Benutzer nicht schreiben dürfen: Der Agent startet das Programm mit Systemrechten. Deshalb zählt
    /// eine Kopie unter C:\SWSetup nicht.
    /// </summary>
    private static string? Tool(Vendor vendor) => (vendor switch
    {
        Vendor.Dell => new[] { Path.Combine(ProgramFiles(false), "Dell", "CommandUpdate", "dcu-cli.exe"), Path.Combine(ProgramFiles(true), "Dell", "CommandUpdate", "dcu-cli.exe") },
        Vendor.Hp => [Path.Combine(ProgramFiles(false), "HP", "HPIA", "HPImageAssistant.exe"), Path.Combine(ProgramFiles(true), "HP", "HPIA", "HPImageAssistant.exe")],
        _ => [Path.Combine(Folder, LenovoFolder, "LSUClient.psd1")],
    }).FirstOrDefault(File.Exists);

    [SupportedOSPlatform("windows")]
    public static List<ExtraUpdateDto> List()
    {
        if (Here() is not { } vendor) return [];
        if (Tool(vendor) is null)
            return [new ExtraUpdateDto(SetupId, $"BIOS und Treiber von {Label(vendor)}", "vendor", null, null, "setup", vendor == Vendor.Lenovo
                ? "Zum Prüfen lädt Bastion das freie PowerShell-Modul LSUClient (MIT-Lizenz) von GitHub. Die Updates selbst kommen von Lenovo."
                : $"Zum Prüfen braucht Bastion {ToolName(vendor)}. Es kommt über winget direkt von {Label(vendor)}, dessen Nutzungsbedingungen gelten.")];
        return Rows(vendor, _last);
    }

    internal static List<ExtraUpdateDto> Rows(Vendor vendor, (List<Found> Items, DateTime At)? last)
    {
        var scan = new ExtraUpdateDto(ScanId, $"BIOS und Treiber von {Label(vendor)}", "vendor", null, null, "scan",
            last is null ? "Noch nicht gesucht. Die Suche dauert einige Minuten." : last.Value.Items.Count == 0 ? $"Aktuell, zuletzt gesucht mit {ToolName(vendor)}." : null);
        if (last is null) return [scan];
        return [.. last.Value.Items.OrderByDescending(i => i.Bios).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select((i, n) =>
                new ExtraUpdateDto(i.Bios ? BiosId : $"{DriverId}:{n}", i.Name, "vendor", i.Installed, i.Version, i.Bios ? "install" : null,
                    i.Bios ? "Wird beim nächsten Neustart eingespielt. BitLocker hält Bastion dafür bis zum Neustart an." : null, i.Bios)),
            // Die Werkzeuge spielen Treiber nur zusammen ein, deshalb ein Knopf für alle.
            .. last.Value.Items.Count(i => !i.Bios) is > 0 and var count
                ? [new ExtraUpdateDto(DriverId, $"{(count == 1 ? "Den Treiber" : $"Alle {count} Treiber")} von {Label(vendor)} einspielen", "vendor", null, null, "install", "Bild, Ton und Netzwerk können dabei kurz ausfallen.")]
                : Array.Empty<ExtraUpdateDto>(),
            scan];
    }

    // ---------- Einrichten ----------

    private const string LenovoVersion = "1.8.2", LenovoFolder = "LSUClient-" + LenovoVersion;
    /// <summary>Prüfsumme über alle Dateien des Moduls (siehe <see cref="Fingerprint"/>), damit nur genau diese Fassung läuft.</summary>
    private const string LenovoSha256 = "f26fcd986bf331dac1dcb0bd7cfc26155e55311f66aeb138d3e9174fc4491c1b";

    [SupportedOSPlatform("windows")]
    public static async Task<string?> SetupAsync(OutputLog log)
    {
        if (Here() is not { } vendor) return "Für dieses Gerät gibt es kein Herstellerwerkzeug.";
        if (Tool(vendor) is not null) return null;
        Directory.CreateDirectory(Folder);
        var error = vendor switch
        {
            Vendor.Dell => await AppManagers.InstallAsync("winget:Dell.CommandUpdate", log),
            Vendor.Hp => await SetupHpAsync(log),
            _ => await SetupLenovoAsync(),
        };
        return error ?? (Tool(vendor) is null ? $"{ToolName(vendor)} wurde nicht gefunden, obwohl die Installation fertig ist." : null);
    }

    /// <summary>HP entpackt sein Paket sonst nach C:\SWSetup, wo Benutzer schreiben dürfen. Deshalb laden, Signatur prüfen und nach „Programme“ entpacken.</summary>
    private static async Task<string?> SetupHpAsync(OutputLog log)
    {
        if (AppManagers.WingetPath() is not { } winget) return "winget ist nicht installiert.";
        var r = await PowerShellRunner.RunAsync("""
            $dir = Join-Path $env:BASTION_ARG_FOLDER 'hpia-download'
            Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
            New-Item -ItemType Directory $dir | Out-Null
            try {
                & $env:BASTION_ARG_WINGET download --id HP.ImageAssistant --exact --download-directory $dir --accept-package-agreements --accept-source-agreements --disable-interactivity | Out-Host
                $exe = Get-ChildItem $dir -Recurse -Filter *.exe | Select-Object -First 1
                if (-not $exe) { throw 'winget hat HP Image Assistant nicht geladen.' }
                $sig = Get-AuthenticodeSignature $exe.FullName
                if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|, )O=("?)HP Inc\.?\2(,|$)') { throw 'Die Signatur von HP Image Assistant ist ungültig.' }
                $target = Join-Path $env:ProgramFiles 'HP\HPIA'
                $p = Start-Process $exe.FullName -ArgumentList '/s', '/e', '/f', "`"$target`"" -PassThru -Wait -WindowStyle Hidden
                "Entpackt nach $target (Exit-Code $($p.ExitCode))."
            } finally { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue }
            """, new Dictionary<string, string> { ["folder"] = Folder, ["winget"] = winget }, TimeSpan.FromMinutes(20), log.Line);
        return r.ExitCode == 0 ? null : r.Error;
    }

    private static async Task<string?> SetupLenovoAsync()
    {
        try
        {
            using var http = new PublicFetch();
            var files = Unpack(await http.GetAsync($"https://github.com/jantari/LSUClient/archive/refs/tags/v{LenovoVersion}.zip", 4 * 1024 * 1024, TimeSpan.FromMinutes(2)));
            if (Fingerprint(files) != LenovoSha256) return "Das Modul LSUClient auf GitHub ist nicht die geprüfte Fassung. Es wird nicht verwendet.";
            foreach (var (name, data) in files)
            {
                var path = Path.Combine(Folder, LenovoFolder, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, data);
            }
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException) { return "LSUClient ließ sich nicht laden: " + ex.Message; }
    }

    private static readonly string[] LenovoFiles = ["LICENSE", "LSUClient.psd1", "LSUClient.psm1", "LSUClient.Format.ps1xml", "LSUClient.Types.cs"];

    internal static SortedDictionary<string, byte[]> Unpack(byte[] zip)
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        using var archive = new ZipArchive(new MemoryStream(zip));
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName[(entry.FullName.IndexOf('/') + 1)..];
            var script = (name.StartsWith("public/", StringComparison.Ordinal) || name.StartsWith("private/", StringComparison.Ordinal)) && name.EndsWith(".ps1", StringComparison.Ordinal) && name.Count(c => c == '/') == 1;
            if (!script && !LenovoFiles.Contains(name) || name.Contains('\\') || entry.Length > 1024 * 1024) continue;
            using var stream = entry.Open();
            using var data = new MemoryStream();
            stream.CopyTo(data);
            files[name] = data.ToArray();
        }
        return files;
    }

    /// <summary>SHA-256 über „Name Prüfsumme“ je Datei. GitHub packt dasselbe Archiv nicht immer gleich, die Dateien darin bleiben gleich.</summary>
    internal static string Fingerprint(SortedDictionary<string, byte[]> files)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(files.Select(f => $"{f.Key} {Convert.ToHexStringLower(SHA256.HashData(f.Value))}\n")))));

    // ---------- Suchen ----------

    [SupportedOSPlatform("windows")]
    public static async Task<string?> ScanAsync()
    {
        if (Here() is not { } vendor || Tool(vendor) is not { } tool) return "Das Werkzeug des Herstellers fehlt.";
        var (items, error) = vendor switch { Vendor.Dell => await ScanDellAsync(tool), Vendor.Hp => await ScanHpAsync(tool), _ => await ScanLenovoAsync(tool) };
        if (items is not null) _last = (items, DateTime.UtcNow);
        return error;
    }

    /// <summary>Leerer Ordner für den Bericht eines Werkzeugs.</summary>
    private static string Fresh(string name)
    {
        var path = Path.Combine(Folder, name);
        if (Directory.Exists(path)) Directory.Delete(path, true);
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task<int> RunAsync(string tool, string[] args, TimeSpan timeout, OutputLog? log)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(tool) { WorkingDirectory = Folder };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return (await (log ?? new OutputLog()).RunAsync(psi, timeout)).Code;
    }

    internal static string DellError(int code) => code switch
    {
        3 => "Dell Command | Update erkennt dieses Gerät nicht als Dell.", 5 => "Es steht noch ein Neustart aus einem früheren Update an.",
        6 => "Dell Command | Update läuft gerade schon.", 7 => "Dell unterstützt dieses Modell nicht mit Dell Command | Update.",
        3000 or 3001 or 3002 or 3003 or 3004 or 3005 => "Der Dienst „Dell Client Management Service“ läuft nicht richtig.", _ => $"Dell Command | Update meldet {code}.",
    };

    private static async Task<(List<Found>?, string?)> ScanDellAsync(string tool)
    {
        var report = Fresh("dell");
        var code = await RunAsync(tool, ["/scan", "-report=" + report], TimeSpan.FromMinutes(30), null);
        if (code == 500) return ([], null);
        var file = Path.Combine(report, "DCUApplicableUpdates.xml");
        if (code is not (0 or 1) || !File.Exists(file)) return (null, DellError(code));
        return Read(file, ParseDell);
    }

    private static (List<Found>?, string?) Read(string file, Func<string, List<Found>> parse)
    {
        try { return (parse(File.ReadAllText(file)), null); }
        catch (Exception ex) when (ex is XmlException or IOException) { return (null, "Der Bericht des Herstellerwerkzeugs ist nicht lesbar: " + ex.Message); }
    }

    private static XElement Root(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XElement.Load(reader);
    }

    /// <summary>Bericht von „dcu-cli /scan -report“: updates/update mit name, version und type, je nach Fassung als Element oder Attribut.</summary>
    internal static List<Found> ParseDell(string xml)
        => Root(xml).DescendantsAndSelf().Where(e => e.Name.LocalName == "update").Select(u =>
        {
            string? Field(string name) => (u.Attribute(name)?.Value ?? u.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value)?.Trim() is { Length: > 0 } t ? t : null;
            return new Found(Field("name") ?? "Update", null, Field("version"), Field("type")?.Equals("BIOS", StringComparison.OrdinalIgnoreCase) == true);
        }).ToList();

    private static async Task<(List<Found>?, string?)> ScanHpAsync(string tool)
    {
        var report = Fresh("hp");
        var code = await RunAsync(tool, ["/Operation:Analyze", "/Category:BIOS,Drivers,Firmware", "/Selection:All", "/Action:List", "/Silent", "/ReportFolder:" + report], TimeSpan.FromMinutes(30), null);
        if (code is 256 or 257) return ([], null);
        if (code != 0) return (null, HpError(code));
        var file = Directory.EnumerateFiles(report, "*.xml", SearchOption.AllDirectories).FirstOrDefault();
        return file is null ? (null, "HP Image Assistant hat keinen Bericht geschrieben.") : Read(file, ParseHp);
    }

    internal static string HpError(int code) => code switch
    {
        3020 => "Mindestens ein Paket von HP ließ sich nicht installieren.", 4096 => "HP unterstützt dieses Modell nicht mit HP Image Assistant.",
        4098 => "HP Image Assistant hat keine Verbindung ins Internet.", _ => $"HP Image Assistant meldet {code}.",
    };

    /// <summary>Bericht von HP Image Assistant: HPIA/Recommendations/BIOS|Drivers|Firmware/Recommendation.</summary>
    internal static List<Found> ParseHp(string xml)
        => Root(xml).Descendants().Where(e => e.Name.LocalName == "Recommendation" && e.Parent?.Name.LocalName is { } p && p.ToUpperInvariant() is "BIOS" or "DRIVERS" or "FIRMWARE").Select(r =>
        {
            string? Field(string name) => r.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } t ? t : null;
            return new Found(Field("TargetComponent") ?? "Update", Field("TargetVersion"), Field("ReferenceVersion"), r.Parent!.Name.LocalName.Equals("BIOS", StringComparison.OrdinalIgnoreCase));
        }).ToList();

    // Nur Pakete, die Lenovo als unbeaufsichtigt kennzeichnet: Die übrigen zeigen Fenster oder starten selbst neu.
    private const string LenovoList = """
        Import-Module $env:BASTION_ARG_MODULE
        $updates = @(Get-LSUpdate | Where-Object { $_.Installer.Unattended -and "$($_.Type)" -in 'Driver', 'BIOS', 'Firmware' })
        """;

    private sealed record LenovoItem(string? Title, string? Version, string? Type);

    private static async Task<(List<Found>?, string?)> ScanLenovoAsync(string module)
    {
        var r = await PowerShellRunner.RunAsync(LenovoList + "\n" + """
            'json ' + (ConvertTo-Json -Compress -InputObject @($updates | ForEach-Object { [pscustomobject]@{ title = $_.Title; version = "$($_.Version)"; type = "$($_.Type)" } }))
            """, new Dictionary<string, string> { ["module"] = module }, TimeSpan.FromMinutes(30));
        var json = r.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("json ", StringComparison.Ordinal));
        if (r.ExitCode != 0 || json is null) return (null, "Die Suche bei Lenovo ist fehlgeschlagen: " + (r.Error.Length > 0 ? r.Error : "keine Antwort"));
        return ParseLenovo(json[5..]);
    }

    internal static (List<Found>?, string?) ParseLenovo(string json)
    {
        try { return ((JsonSerializer.Deserialize<List<LenovoItem>>(json, JsonSerializerOptions.Web) ?? []).Select(i => new Found(i.Title ?? "Update", null, i.Version, i.Type == "BIOS")).ToList(), null); }
        catch (JsonException) { return (null, "Die Antwort von LSUClient ist nicht lesbar."); }
    }

    // ---------- Einspielen ----------

    [SupportedOSPlatform("windows")]
    public static async Task<string?> InstallAsync(bool bios, OutputLog log)
    {
        if (Here() is not { } vendor || Tool(vendor) is not { } tool) return "Das Werkzeug des Herstellers fehlt.";
        if (bios && !OnMains()) return "Das Gerät läuft auf Akku. Ein BIOS-Update geht nur mit angeschlossenem Netzteil.";
        var suspended = false;
        if (bios)
        {
            var r = await PowerShellRunner.RunAsync("""
                if (-not (Get-Command Suspend-BitLocker -ErrorAction SilentlyContinue)) { 'none'; return }
                $v = Get-BitLockerVolume -MountPoint $env:SystemDrive
                if ($v.ProtectionStatus -ne 'On') { 'none'; return }
                Suspend-BitLocker -MountPoint $env:SystemDrive -RebootCount 1 | Out-Null
                if ((Get-BitLockerVolume -MountPoint $env:SystemDrive).ProtectionStatus -eq 'On') { throw 'Der Schutz ist noch an.' }
                'suspended'
                """, timeout: TimeSpan.FromMinutes(2));
            // Ohne angehaltenes BitLocker fragt das Gerät nach dem Neustart nach dem Wiederherstellungsschlüssel. Dann lieber gar nicht.
            if (r.ExitCode != 0) return "BitLocker ließ sich nicht anhalten, das BIOS-Update wurde nicht gestartet: " + r.Error;
            if (suspended = r.Output.Trim() == "suspended") log.Line("BitLocker ist bis zum nächsten Neustart angehalten.");
        }
        string? error;
        try
        {
            error = vendor switch
            {
                Vendor.Dell => await InstallDellAsync(tool, bios, log),
                Vendor.Hp => await InstallHpAsync(tool, bios, log),
                _ => await InstallLenovoAsync(tool, bios, log),
            };
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) { error = ex.Message; }
        if (error is null) { _last = _last is { } l ? (l.Items.Where(i => i.Bios != bios).ToList(), l.At) : null; log.Line(bios ? "Das BIOS-Update ist vorbereitet. Es wird beim nächsten Neustart eingespielt." : "Fertig. Manche Treiber gelten erst nach einem Neustart."); }
        else if (suspended)
        {
            await PowerShellRunner.RunAsync("Resume-BitLocker -MountPoint $env:SystemDrive | Out-Null", timeout: TimeSpan.FromMinutes(2));
            log.Line("BitLocker schützt wieder.");
        }
        return error;
    }

    private static async Task<string?> InstallDellAsync(string tool, bool bios, OutputLog log)
    {
        var code = await RunAsync(tool, ["/applyUpdates", "-updateType=" + (bios ? "bios" : "driver,firmware"), "-autoSuspendBitLocker=enable", "-reboot=disable"], TimeSpan.FromHours(2), log);
        return code is 0 or 1 or 500 ? null : DellError(code);
    }

    private static async Task<string?> InstallHpAsync(string tool, bool bios, OutputLog log)
    {
        var code = await RunAsync(tool, ["/Operation:Analyze", "/Category:" + (bios ? "BIOS" : "Drivers,Firmware"), "/Selection:All", "/Action:Install", "/Silent",
            "/ReportFolder:" + Fresh("hp"), "/SoftpaqDownloadFolder:" + Fresh("hp-packages")], TimeSpan.FromHours(2), log);
        return code is 0 or 256 or 257 or 3010 ? null : HpError(code);
    }

    private static async Task<string?> InstallLenovoAsync(string module, bool bios, OutputLog log)
    {
        var r = await PowerShellRunner.RunAsync(LenovoList + "\n" + """
            $updates = @($updates | Where-Object { ("$($_.Type)" -eq 'BIOS') -eq ($env:BASTION_ARG_BIOS -eq '1') })
            $failed = @()
            foreach ($u in $updates) {
                [Console]::Out.WriteLine("$($u.Title) wird installiert …")
                $result = $u | Install-LSUpdate -Path $env:BASTION_ARG_PACKAGES
                if ($result.Success) { [Console]::Out.WriteLine("Fertig, danach nötig: $($result.PendingAction)") }
                else { $failed += "$($u.Title): $($result.FailureReason)" }
            }
            if ($failed.Count) { throw ($failed -join '; ') }
            """, new Dictionary<string, string> { ["module"] = module, ["bios"] = bios ? "1" : "0", ["packages"] = Fresh("lenovo-packages") }, TimeSpan.FromHours(2), log.Line);
        return r.ExitCode == 0 ? null : r.Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte AcLine, Battery, Percent, Saver; public int Life, FullLife; }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);

    /// <summary>Am Netz, oder das Gerät hat gar keinen Akku. Unbekannt gilt als Akku.</summary>
    internal static bool Mains(byte ac, byte battery) => ac == 1 || NoBattery(battery);

    /// <summary>128 = Windows kennt keinen Akku, 255 = es weiß es nicht.</summary>
    internal static bool NoBattery(byte battery) => battery != 255 && (battery & 128) != 0;

    /// <summary>Kein Akku im Gerät, ohne WMI gefragt. Auf Windows Server lehnt WMI die Frage danach manchmal noch Minuten nach dem Start ab.</summary>
    [SupportedOSPlatform("windows")]
    internal static bool NoBattery() => GetSystemPowerStatus(out var s) && NoBattery(s.Battery);

    [SupportedOSPlatform("windows")]
    private static bool OnMains() => GetSystemPowerStatus(out var s) && Mains(s.AcLine, s.Battery);
}
