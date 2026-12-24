using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>
/// Virenschutz, BitLocker und Dienste, die nicht starten konnten (ab 0.54.0). Nur der Zustand,
/// Wiederherstellungsschlüssel liest <see cref="BitLockerCollector"/>.
/// </summary>
public static class SecurityCollector
{
    /// <summary>Ab diesem Alter gelten Signaturen als veraltet.</summary>
    public static readonly TimeSpan SignatureLimit = TimeSpan.FromHours(48);

    /// <summary>
    /// Dienste bekannter Schutzprogramme. Windows Server hat kein Sicherheitscenter, bei dem sie sich anmelden könnten.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> KnownServices = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Sophos Endpoint Defense Service"] = "Sophos", ["SAVService"] = "Sophos", ["ekrn"] = "ESET", ["EPSecurityService"] = "Bitdefender",
        ["ntrtscan"] = "Trend Micro", ["Amsp"] = "Trend Micro", ["ds_agent"] = "Trend Micro Deep Security", ["SepMasterService"] = "Symantec Endpoint Protection",
        ["mfemms"] = "Trellix", ["SentinelAgent"] = "SentinelOne", ["CSFalconService"] = "CrowdStrike Falcon", ["AVKWCtl"] = "G DATA",
        ["avast! Antivirus"] = "Avast", ["AVG Antivirus"] = "AVG", ["AntiVirService"] = "Avira", ["WRSVC"] = "Webroot", ["MBAMService"] = "Malwarebytes",
        ["CylanceSvc"] = "Cylance", ["fsulhoster"] = "WithSecure", ["PSUAService"] = "Panda", ["CynetLauncher"] = "Cynet", ["cyserver"] = "Cortex XDR",
    };

    public static SecurityStatusDto? Collect(IReadOnlyList<ServiceDto>? services)
        => OperatingSystem.IsWindows() ? WindowsStatus(services ?? []) : null;

    [SupportedOSPlatform("windows")]
    private static SecurityStatusDto WindowsStatus(IReadOnlyList<ServiceDto> services)
    {
        var now = DateTimeOffset.UtcNow;
        var defender = Try(Defender, default);
        var products = Try(SecurityCenter, null) ?? FromServices(services);
        // Das Sicherheitscenter kennt nur „veraltet“, Defender selbst auch den Zeitpunkt.
        var list = products.Where(p => !IsDefender(p.Name)).ToList();
        if (defender.Product is { } d) list.Insert(0, d with { Outdated = IsOutdated(d.SignaturesUtc, now) });
        else list.AddRange(products.Where(p => IsDefender(p.Name)));
        return new SecurityStatusDto(list.Take(8).ToList(), Try<bool?>(SystemDriveProtected, null), defender.FullScan);
    }

    internal static bool IsDefender(string name) => name.Contains("Defender", StringComparison.OrdinalIgnoreCase);
    internal static bool? IsOutdated(DateTimeOffset? signatures, DateTimeOffset now) => signatures is { } s ? now - s > SignatureLimit : null;

    /// <summary>productState: Bits 12–15 = 1, wenn der Schutz läuft; Bits 4–7 = 1, wenn die Signaturen veraltet sind.</summary>
    internal static (bool Active, bool Outdated) ProductState(uint state) => (((state >> 12) & 0xF) == 1, ((state >> 4) & 0xF) == 1);

    internal static List<AntivirusDto> FromServices(IReadOnlyList<ServiceDto> services)
        => services.Where(s => KnownServices.ContainsKey(s.Name)).GroupBy(s => KnownServices[s.Name])
            .Select(g => new AntivirusDto(g.Key, g.Any(s => s.Status == "running"), null, null)).ToList();

    /// <summary>Angemeldete Schutzprogramme; null auf Windows Server.</summary>
    [SupportedOSPlatform("windows")]
    private static List<AntivirusDto>? SecurityCenter()
    {
        if (DeviceHealth.IsServer() == true) return null;
        return Query(@"\\.\root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct", o =>
        {
            var (active, outdated) = ProductState(Convert.ToUInt32(o["productState"] ?? 0u));
            return new AntivirusDto(o.Text("displayName")?.Trim() ?? "Unbekannt", active, outdated, null);
        }).DistinctBy(p => p.Name).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static (AntivirusDto? Product, DateTimeOffset? FullScan) Defender()
        => Query<(AntivirusDto? Product, DateTimeOffset? FullScan)>(@"\\.\root\Microsoft\Windows\Defender", "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureLastUpdated, FullScanEndTime FROM MSFT_MpComputerStatus",
            o => ((AntivirusDto?)new AntivirusDto("Microsoft Defender", o["AntivirusEnabled"] is true && o["RealTimeProtectionEnabled"] is true, null, Time(o["AntivirusSignatureLastUpdated"])),
                Time(o["FullScanEndTime"]))).FirstOrDefault();

    [SupportedOSPlatform("windows")]
    private static string ServiceName(ManagementBaseObject o) => o.Text("DisplayName") ?? o.Text("Name") ?? "";

    /// <summary>Ob BitLocker das Systemlaufwerk gerade schützt. Fehlt die Funktion (z. B. auf Servern), ist es nicht geschützt.</summary>
    [SupportedOSPlatform("windows")]
    private static bool? SystemDriveProtected()
    {
        var letter = Environment.SystemDirectory[..2];
        try
        {
            return Query(@"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption", $"SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = '{letter}'",
                o => (bool?)(Convert.ToUInt32(o["ProtectionStatus"] ?? 0u) == 1)).FirstOrDefault();
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace) { return false; }
    }

    /// <summary>
    /// Dienste, die von selbst starten sollten und mit einem Fehler beendet sind. Unter Windows sind 0 (sauber beendet)
    /// und 1077 (seit dem Systemstart nie gestartet) kein Fehler.
    /// </summary>
    public static IReadOnlyList<string>? FailedServices()
    {
        if (OperatingSystem.IsWindows())
            return Query(@"\\.\root\CIMV2", "SELECT DisplayName, Name, ExitCode FROM Win32_Service WHERE StartMode = 'Auto' AND State = 'Stopped' AND ExitCode <> 0 AND ExitCode <> 1077",
                ServiceName).Where(n => n.Length > 0).Take(50).ToList();
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/run/systemd/system")) return null;
        var psi = new System.Diagnostics.ProcessStartInfo("systemctl") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "list-units", "--type=service", "--state=failed", "--plain", "--no-legend", "--no-pager" }) psi.ArgumentList.Add(a);
        using var p = Bastion.Agent.Actions.VerboseLog.Start(psi)!;
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(15_000)) { p.Kill(true); return null; }
        return p.ExitCode == 0 ? ParseFailedUnits(output.GetAwaiter().GetResult()) : null;
    }

    internal static List<string> ParseFailedUnits(string output)
        => output.Split('\n').Select(l => l.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "")
            .Where(n => n.EndsWith(".service", StringComparison.Ordinal)).Take(50).ToList();

    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? Time(object? value)
    {
        if (value is not string { Length: > 14 } s) return null;
        try { var t = ManagementDateTimeConverter.ToDateTime(s); return t.Year < 2000 ? null : new DateTimeOffset(t).ToUniversalTime(); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static List<T> Query<T>(string scope, string wql, Func<ManagementBaseObject, T> map)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(30) });
        using var results = searcher.Get();
        var list = new List<T>();
        foreach (var o in results) using (o) list.Add(map(o));
        return list;
    }

    /// <summary>Fehlt eine der Quellen, zählen die übrigen.</summary>
    [SupportedOSPlatform("windows")]
    private static T Try<T>(Func<T> query, T fallback)
    {
        try { return query(); }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Ist nur Defender aus, antwortet er mit einem eigenen Fehler. Das ist keine Lücke, sondern sein Zustand.
            if (ex is System.Runtime.InteropServices.COMException or ManagementException { ErrorCode: ManagementStatus.InitializationFailure or ManagementStatus.TransportFailure or ManagementStatus.ProviderLoadFailure
                or ManagementStatus.CallCanceled or ManagementStatus.ShuttingDown or ManagementStatus.ServerTooBusy or ManagementStatus.Timedout }) Gaps.Note();
            return fallback;
        }
    }
}
