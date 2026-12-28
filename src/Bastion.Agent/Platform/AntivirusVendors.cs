using System.Text.RegularExpressions;

namespace Bastion.Agent.Platform;

/// <summary>Woran Bastion einen Virenscanner erkennt. Windows Server hat kein Sicherheitscenter, dort bleiben nur Dienste, Dateitreiber und installierte Programme.</summary>
/// <param name="Services">Namen der Dienste. Ein Stern am Ende steht für die Versionsnummer.</param>
/// <param name="Drivers">Dateitreiber, soweit bekannt. Unbekannte findet der Agent über ihre Gruppe.</param>
/// <param name="Name">Muster für den Namen in der Programmliste und im Sicherheitscenter.</param>
/// <param name="Not">Programme desselben Herstellers, die keine Virenscanner sind.</param>
/// <param name="Console">Was sich nur beim Hersteller einstellen lässt.</param>
internal sealed record AntivirusVendor(string Id, string Title, string Maker, string[] Services, string[] Drivers, string Name, string? Not = null, string Console = "der Konsole des Herstellers")
{
    public bool Service(string name) => Services.Any(s => s[^1] == '*' ? name.StartsWith(s[..^1], StringComparison.OrdinalIgnoreCase) : string.Equals(s, name, StringComparison.OrdinalIgnoreCase));
    public bool Driver(string name) => Drivers.Contains(name, StringComparer.OrdinalIgnoreCase);
    public bool Named(string name) => Hit(Name, name) && (Not is null || !Hit(Not, name));
    private static bool Hit(string pattern, string text) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}

internal static class AntivirusVendors
{
    public const string Eset = "eset", Sophos = "sophos", Bitdefender = "bitdefender", Kaspersky = "kaspersky";

    public static readonly IReadOnlyList<AntivirusVendor> All =
    [
        new(Eset, "ESET", "ESET", ["ekrn"], ["eamonm", "eamsi"], @"^ESET (Endpoint|Server|File|Mail|Security|NOD32|Internet|Smart|Home|Cyber|PROTECT Endpoint)", "Management Agent|Inspect|Bridge", "der ESET-Konsole"),
        new(Sophos, "Sophos", "Sophos", ["Sophos Endpoint Defense Service", "SAVService"], ["SophosED", "savonaccess"], @"^Sophos (Endpoint|Anti-Virus|Server|Intercept|Home)", "Self Help|AutoUpdate|Connect|SSL VPN", "Sophos Central"),
        new(Bitdefender, "Bitdefender", "Bitdefender", ["EPSecurityService", "VSSERV"], ["atc", "trufos", "vlflt", "gemma"], @"^Bitdefender", "Agent$|VPN|Relay", "der Konsole von Bitdefender"),
        new(Kaspersky, "Kaspersky", "Kaspersky", ["AVP", "AVP.KES*", "AVP2*", "kavfs"], ["klif"], @"^Kaspersky (Endpoint|Security|Anti|Internet|Total|Small|Standard|Plus|Premium|Free)", "Network Agent|Security Center|VPN|Password", "Kaspersky Security Center"),
        new("trend", "Trend Micro", "Trend Micro", ["ntrtscan", "Amsp", "ds_agent"], ["TmPreFlt", "TmXPFlt", "tmeyes"], @"^(Trend Micro (Apex|Worry|OfficeScan|Deep|Security|Internet|Maximum|Antivirus|Endpoint)|Trend Vision One Endpoint)"),
        new("symantec", "Symantec Endpoint Protection", "Broadcom", ["SepMasterService"], ["SRTSP", "SymEFASI"], @"^Symantec Endpoint"),
        new("norton", "Norton", "Gen Digital", ["NortonSecurity", "NortonAntivirus", "Norton Antivirus"], [], @"^Norton (Security|360|Antivirus|Internet)"),
        new("trellix", "Trellix", "Trellix", ["mfemms"], ["mfehidk", "mfeavfk"], @"^(Trellix|McAfee) (Endpoint|VirusScan|LiveSafe|Total|Internet|Anti)", "Agent"),
        new("sentinelone", "SentinelOne", "SentinelOne", ["SentinelAgent"], ["SentinelMonitor"], @"^Sentinel ?(One|Agent)"),
        new("crowdstrike", "CrowdStrike Falcon", "CrowdStrike", ["CSFalconService"], ["CSAgent"], @"^CrowdStrike (Windows Sensor|Sensor|Falcon)", null, "der Falcon-Konsole"),
        new("gdata", "G DATA", "G DATA", ["AVKWCtl"], ["MiniIcpt"], @"^G ?DATA (Security|AntiVirus|Internet|Total|CyberDefense)", "Administrator|ManagementServer"),
        new("avast", "Avast", "Gen Digital", ["avast! Antivirus"], ["aswMonFlt"], @"^Avast (Free|Premium|Business|Antivirus|One|Pro|Internet)"),
        new("avg", "AVG", "Gen Digital", ["AVG Antivirus"], ["avgMonFlt"], @"^AVG (Anti|Internet|Business|Ultimate|Free)"),
        new("avira", "Avira", "Gen Digital", ["AntiVirService", "AviraSecurity"], ["avgntflt"], @"^Avira (Antivirus|Security|Free|Pro)", "Phantom|Speedup"),
        new("webroot", "Webroot", "OpenText", ["WRSVC"], ["WRkrn"], @"^Webroot"),
        new("malwarebytes", "Malwarebytes", "Malwarebytes", ["MBAMService", "MBEndpointAgent"], ["mbam", "MBAMFarflt"], @"^Malwarebytes( |$)", "Privacy|AdwCleaner"),
        new("cylance", "Cylance", "Arctic Wolf", ["CylanceSvc"], ["CylanceDrv"], @"^Cylance"),
        new("withsecure", "WithSecure", "WithSecure", ["fsulhoster", "fshoster"], ["fsatp"], @"^(WithSecure|F-Secure)", "VPN|KEY"),
        new("panda", "Panda", "WatchGuard", ["PSUAService", "NanoServiceMain"], ["PSINFile"], @"^(Panda (Endpoint|Dome|Antivirus|Adaptive)|WatchGuard (EPDR|EPP|EDR))"),
        new("cynet", "Cynet", "Cynet", ["CynetLauncher"], [], @"^Cynet"),
        new("cortex", "Cortex XDR", "Palo Alto Networks", ["cyserver"], ["cyvrfsfd"], @"^Cortex XDR"),
        new("fortinet", "FortiClient", "Fortinet", ["FA_Scheduler"], ["FortiRmon"], @"^FortiEDR"),
        new("elastic", "Elastic Defend", "Elastic", ["ElasticEndpoint"], ["ElasticEndpointDriver"], @"^Elastic Endpoint"),
    ];

    public static AntivirusVendor? OfService(string name) => All.FirstOrDefault(v => v.Service(name));
    public static AntivirusVendor? OfName(string name) => All.FirstOrDefault(v => v.Named(name)) ?? All.FirstOrDefault(v => name.StartsWith(v.Title, StringComparison.OrdinalIgnoreCase));
}
