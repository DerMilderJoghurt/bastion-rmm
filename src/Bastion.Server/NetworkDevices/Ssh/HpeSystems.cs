using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using static Bastion.Server.NetworkDevices.SshText;

namespace Bastion.Server.NetworkDevices;

/// <summary>
/// HP ProCurve und ArubaOS-Switch (2530, 2930F, 5406R …). „show interfaces“ nennt nur die Summe beider Richtungen, darum fragt Bastion die Zähler mit „walkMIB“ ab.
/// Das liest dieselben Werte wie SNMP, aber über die angemeldete Verbindung, und braucht einen Benutzer mit Rechten als Manager.
/// </summary>
public sealed partial class ProCurveSystem : SwitchSystem
{
    public override string Key => "procurve";
    public override string Label => "HP ProCurve und ArubaOS-Switch";
    public override bool Recognizes(string text) => text.Contains("Image stamp:", StringComparison.OrdinalIgnoreCase);

    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "no page"), new("version", "show version"), new("system", "show system"), new("modules", "show modules"),
        new("mib", "walkMIB ifDescr ifType ifAdminStatus ifOperStatus ifHighSpeed ifPhysAddress ifHCInOctets ifHCOutOctets ifInErrors ifOutErrors ifInDiscards ifOutDiscards ifAlias", 60, 1 << 20),
        new("brief", "show interfaces brief", 30), new("names", "show name"), new("heat", "show system temperature"), new("fans", "show system fans"), new("power", "show system power-supply"),
    ];

    [GeneratedRegex(@"^\s*System Name\s*:[ \t]*(\S+)", RegexOptions.Multiline)] private static partial Regex Host();
    [GeneratedRegex(@"^\s*System Contact\s*:[ \t]*(\S.*?)\s*$", RegexOptions.Multiline)] private static partial Regex Contact();
    [GeneratedRegex(@"^\s*System Location\s*:[ \t]*(\S.*?)\s*$", RegexOptions.Multiline)] private static partial Regex Location();
    [GeneratedRegex(@"Software revision\s*:\s*(\S+)")] private static partial Regex Revision();
    [GeneratedRegex(@"^\s*([A-Z]{1,2}\.\d\d\.\S+)\s*$", RegexOptions.Multiline)] private static partial Regex Stamp();
    [GeneratedRegex(@"Serial Number\s*:\s*(\S+)")] private static partial Regex Serial();
    [GeneratedRegex(@"Up Time\s*:\s*(.+?)(?:\s{2,}|$)", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"CPU Util[^:\n]*:\s*(\d+)")] private static partial Regex Cpu();
    [GeneratedRegex(@"Memory\s+- Total\s*:\s*([\d,]+)")] private static partial Regex Total();
    [GeneratedRegex(@"\bFree\s*:\s*([\d,]+)")] private static partial Regex Free();
    [GeneratedRegex(@"Chassis:\s*(\S+(?: \S+)*)")] private static partial Regex Model();
    [GeneratedRegex(@"^\s*(\w+)\.(\d+)[ \t]*=[ \t]*(.*?)[ \t]*$", RegexOptions.Multiline)] private static partial Regex Value();
    [GeneratedRegex(@"^\s+(\S+?)\*?\s+(\S.*?)?\s*\|\s+\S+\s+(Yes|No)\s+(Up|Down)\s+(\d+)?(FDx|HDx)?", RegexOptions.Multiline)] private static partial Regex Brief();
    [GeneratedRegex(@"^ {2}(\S+) +\S+ {2,}(\S.*?)\s*$", RegexOptions.Multiline)] private static partial Regex Name();
    [GeneratedRegex(@"\b(\d+)\s?C\b")] private static partial Regex Heat();
    [GeneratedRegex(@"^\s*((?:Sys|Fan|PS)-?\S*|\d+)\s*\|\s*(.+?)\s*(?:\||$)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Fan();
    [GeneratedRegex(@"^\s*(?:\d+\s+)?(\d+)\s+(?:J\S+\s+)?(?:\S+\s+)?(Powered|Not Present|Not Powered|Failed|Permanent Failure|Fault\S*|Aux Not Powered)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var system = parts["system"];
        var (total, free) = (Count(Get(system, Total())), Count(Get(system, Free())));
        var version = First(Get(system, Revision()), Get(parts["version"], Stamp()));
        return Reading(now, Get(system, Host()), Get(parts["modules"], Model()) is { } m ? "HPE " + m : null, version is null ? null : "ArubaOS-Switch " + version, Get(system, Serial()), SshText.Uptime(Get(system, Uptime())),
            FromMib(parts["mib"]) is { Count: > 0 } all ? all : FromTable(parts["brief"], parts["names"]),
            new(Number(Get(system, Cpu())), total > 0 && free <= total ? (long)(total - free) : null, total > 0 ? (long)total : null, Degrees([Number(Get(parts["heat"], Heat()))]), null,
                PartList(Fan().Matches(parts["fans"]).Select(f => Part("fan", "Lüfter " + f.Groups[1].Value, f.Groups[2].Value.Replace("Fan ", "", StringComparison.OrdinalIgnoreCase))), Supply().Matches(parts["power"]).Select(s => Part("power", "Netzteil " + s.Groups[1].Value, s.Groups[2].Value)))),
            Get(system, Contact()), Get(system, Location()));
    }

    /// <summary>„ifHCInOctets.1 = 34714818“, je Schnittstelle eine Nummer.</summary>
    internal static List<SnmpInterfaceDto> FromMib(string text)
    {
        var list = new List<SnmpInterfaceDto>();
        foreach (var port in Value().Matches(text).GroupBy(m => Long(m.Groups[2].Value)).OrderBy(g => g.Key))
        {
            var all = port.GroupBy(m => m.Groups[1].Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Groups[3].Value, StringComparer.OrdinalIgnoreCase);
            string? Of(string key) => First(all.GetValueOrDefault(key));
            if (Of("ifDescr") is not { } name) continue;
            // Manche Versionen schreiben zur Zahl noch das Wort oder nur das Wort.
            static bool Is(string? value, string word) => value is not null && (value.StartsWith('1') || value.StartsWith(word, StringComparison.OrdinalIgnoreCase));
            list.Add(Port(name, Of("ifAlias"), (int)Long(Of("ifType")) is > 0 and var type ? type : TypeOf(name), Long(Of("ifHighSpeed")) * 1_000_000, Of("ifPhysAddress")?.Replace(" ", ""), Is(Of("ifAdminStatus"), "up"), Is(Of("ifOperStatus"), "up") ? "up" : "down",
                Count(Of("ifHCInOctets")), Count(Of("ifHCOutOctets")), Long(Of("ifInErrors")), Long(Of("ifOutErrors")), Long(Of("ifInDiscards")), Long(Of("ifOutDiscards"))));
        }
        return list;
    }

    private static List<SnmpInterfaceDto> FromTable(string brief, string names)
    {
        var alias = Name().Matches(names).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
        return [.. Brief().Matches(brief).Select(m => Port(m.Groups[1].Value, alias.GetValueOrDefault(m.Groups[1].Value), TypeOf(m.Groups[1].Value), Speed(Found(m, 5)), null, m.Groups[3].Value == "Yes", m.Groups[4].Value == "Up" ? "up" : "down", null, null,
            duplex: Found(m, 6) is { } d ? d == "FDx" : null))];
    }
}

/// <summary>Aruba CX.</summary>
public sealed partial class ArubaCxSystem : SwitchSystem
{
    public override string Key => "aoscx";
    public override string Label => "Aruba CX";
    public override bool Recognizes(string text) => Named().IsMatch(text);
    [GeneratedRegex(@"\b(ArubaOS|AOS)-CX\b")] private static partial Regex Named();

    protected override IReadOnlyList<Ask> Asks { get; } =
        [new("", "no page"), new("version", "show version"), new("system", "show system"), new("ports", "show interface", 45, 2 << 20), new("heat", "show environment temperature"), new("fans", "show environment fan"), new("power", "show environment power-supply")];

    [GeneratedRegex(@"^Hostname\s*:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Host();
    [GeneratedRegex(@"^System Contact\s*:[ \t]*(\S.*?)\s*$", RegexOptions.Multiline)] private static partial Regex Contact();
    [GeneratedRegex(@"^System Location\s*:[ \t]*(\S.*?)\s*$", RegexOptions.Multiline)] private static partial Regex Location();
    [GeneratedRegex(@"^Product Name\s*:\s*(.+?)\s*$", RegexOptions.Multiline)] private static partial Regex Model();
    [GeneratedRegex(@"^Chassis Serial Nbr\s*:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Serial();
    [GeneratedRegex(@"^(?:ArubaOS|AOS)-CX Version\s*:\s*(\S+)|^Version\s*:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"^Up Time\s*:\s*(.+)$", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"^CPU Util[^:\n]*:\s*(\d+)", RegexOptions.Multiline)] private static partial Regex Cpu();
    [GeneratedRegex(@"\b(\d+\.\d+)\s?C\b")] private static partial Regex Heat();
    [GeneratedRegex(@"^(\S*\d\S*)\s.*?\s(ok|fault|absent|uninitialized|empty|failed)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Fan();
    [GeneratedRegex(@"^(\d+/\d+)\s.*?\s(OK|Absent|Input fault|Output fault|Warning|Unsupported|Unknown)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var system = parts["system"];
        return Reading(now, Get(system, Host()), Get(system, Model()), First(Get(system, Version()), Get(parts["version"], Version())) is { } v ? "AOS-CX " + v : null, Get(system, Serial()), SshText.Uptime(Get(system, Uptime())), Ports(parts["ports"], ShowInterfaces.Pattern),
            new(Number(Get(system, Cpu())), null, null, Degrees(Heat().Matches(parts["heat"]).Select(h => Number(h.Groups[1].Value))), null,
                PartList(Fan().Matches(parts["fans"]).Select(f => Part("fan", "Lüfter " + f.Groups[1].Value, f.Groups[2].Value)), Supply().Matches(parts["power"]).Select(s => Part("power", "Netzteil " + s.Groups[1].Value, s.Groups[2].Value)))),
            Get(system, Contact()), Get(system, Location()));
    }
}

/// <summary>„display interface“ von Comware und Huawei, beide mit derselben Herkunft.</summary>
internal static partial class DisplayInterface
{
    public static readonly PortPattern Pattern = new(Header(), Alias(), Mac(), Speed(), Input(), Output(), InErrors(), OutErrors(), InDrops(), OutDrops());
    [GeneratedRegex(@"^(?<name>[A-Za-z]\S*)(?:\s*\n\s*current state| current state)\s*:\s*(?<state>[^\n]+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Header();
    [GeneratedRegex(@"^\s*Description:[ \t]*(\S[^\n]*?)\s*$", RegexOptions.Multiline)] private static partial Regex Alias();
    [GeneratedRegex(@"hardware address(?: is|:)\s*([0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4})", RegexOptions.IgnoreCase)] private static partial Regex Mac();
    [GeneratedRegex(@"^\s*(\d+(?:\.\d+)?\s?[GMK]bps)-speed mode|^\s*Speed\s*:\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Speed();
    [GeneratedRegex(@"^\s*Input(?: \(total\))?\s*:\s*\d+ packets,\s*(\d+) bytes", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Input();
    [GeneratedRegex(@"^\s*Output(?: \(total\))?\s*:\s*\d+ packets,\s*(\d+) bytes", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Output();
    [GeneratedRegex(@"(\d+) input errors|^\s*Input\s*:\s*\d+ packets(?:(?!^\s*Output)[\s\S])*?Total Error:\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex InErrors();
    [GeneratedRegex(@"(\d+) output errors|^\s*Output\s*:\s*\d+ packets[\s\S]*?Total Error:\s*(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex OutErrors();
    [GeneratedRegex(@"^\s*Input\s*:\s*\d+ packets(?:(?!^\s*Output)[\s\S])*?(?:Discard:\s*(\d+)|(\d+) drops)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex InDrops();
    [GeneratedRegex(@"^\s*Output\s*:\s*\d+ packets[\s\S]*?(?:Discard:\s*(\d+)|(\d+) drops)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex OutDrops();

    [GeneratedRegex(@"^\s*sysname (\S+)", RegexOptions.Multiline)] public static partial Regex Host();
}

/// <summary>HPE und H3C Comware (FlexNetwork 5130, 5500, 1950 …).</summary>
public sealed partial class ComwareSystem : SwitchSystem
{
    public override string Key => "comware";
    public override string Label => "HPE und H3C Comware";
    public override bool KnowsSoftware(string software) => software.Contains("Comware", StringComparison.OrdinalIgnoreCase);
    public override bool Recognizes(string text) => text.Contains("Comware", StringComparison.OrdinalIgnoreCase);

    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "screen-length disable"), new("version", "display version"), new("host", "display current-configuration | include sysname"), new("serial", "display device manuinfo"), new("ports", "display interface", 45, 2 << 20),
        new("cpu", "display cpu-usage"), new("memory", "display memory"), new("heat", "display environment"), new("fans", "display fan"), new("power", "display power"),
    ];

    [GeneratedRegex(@"Software, Version ([^\n]+?)\s*$", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"^((?:HPE?|H3C|3Com|Aruba)?\s?\S[^\n]*?) uptime is ([^\n]+)$", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"DEVICE_SERIAL_NUMBER\s*:\s*(\S+)")] private static partial Regex Serial();
    [GeneratedRegex(@"(\d+)% in last 1 minute")] private static partial Regex Cpu();
    [GeneratedRegex(@"^Mem:\s+(\d+)\s+(\d+)", RegexOptions.Multiline)] private static partial Regex Memory();
    [GeneratedRegex(@"\bhotspot\s+\d+\s+(\d+)", RegexOptions.IgnoreCase)] private static partial Regex Heat();
    [GeneratedRegex(@"Fan(?:[- ]tray)?\s+(\d+)\s*:?\s*\n?\s*(?:State|Status)\s*:\s*(\w+)", RegexOptions.IgnoreCase)] private static partial Regex Fan();
    [GeneratedRegex(@"^\s*(?:Power\s+)?(\d+)\s*(?:State:\s*)?(Normal|Absent|Fault|Error|Abnormal)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var up = Uptime().Match(parts["version"]);
        var memory = Memory().Match(parts["memory"]);
        return Reading(now, Get(parts["host"], DisplayInterface.Host()), Found(up), Get(parts["version"], Version()) is { } v ? "Comware " + v : null, Get(parts["serial"], Serial()), SshText.Uptime(Found(up, 2)), Ports(parts["ports"], DisplayInterface.Pattern),
            new(Number(Get(parts["cpu"], Cpu())), memory.Success ? Long(memory.Groups[2].Value) * 1024 : null, memory.Success ? Long(memory.Groups[1].Value) * 1024 : null, Degrees(Heat().Matches(parts["heat"]).Select(h => Number(h.Groups[1].Value))), null,
                PartList(Fan().Matches(parts["fans"]).Select(f => Part("fan", "Lüfter " + f.Groups[1].Value, f.Groups[2].Value)), Supply().Matches(parts["power"]).Select(s => Part("power", "Netzteil " + s.Groups[1].Value, s.Groups[2].Value)))));
    }
}

/// <summary>Huawei VRP: Switches und Router der Reihen S, CE und AR.</summary>
public sealed partial class HuaweiSystem : SwitchSystem
{
    public override string Key => "vrp";
    public override string Label => "Huawei VRP";
    public override bool Recognizes(string text) => Named().IsMatch(text);
    [GeneratedRegex(@"Huawei Versatile Routing Platform|VRP \(R\) software", RegexOptions.IgnoreCase)] private static partial Regex Named();

    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "screen-length 0 temporary"), new("version", "display version"), new("host", "display current-configuration | include sysname"), new("serial", "display esn"), new("ports", "display interface", 45, 2 << 20),
        new("cpu", "display cpu-usage"), new("memory", "display memory-usage"), new("heat", "display temperature all"), new("fans", "display fan"), new("power", "display power"),
    ];

    [GeneratedRegex(@"software, Version [\d.]+ \(([^)]+)\)", RegexOptions.IgnoreCase)] private static partial Regex Version();
    [GeneratedRegex(@"^(?:HUAWEI|Quidway)\s+(.+?)\s+(?:Router\s+|Routing Switch\s+)?uptime is ([^\n]+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Uptime();
    [GeneratedRegex(@"\bESN[^:\n]*:\s*(\S+)", RegexOptions.IgnoreCase)] private static partial Regex Serial();
    [GeneratedRegex(@"one minute:\s*(\d+)%|CPU Usage\s*:\s*(\d+)%", RegexOptions.IgnoreCase)] private static partial Regex Cpu();
    [GeneratedRegex(@"Total Memory(?: Is)?\s*:\s*(\d+)\s*(K?)", RegexOptions.IgnoreCase)] private static partial Regex Total();
    [GeneratedRegex(@"Total Memory Used(?: Is)?\s*:\s*(\d+)\s*(K?)", RegexOptions.IgnoreCase)] private static partial Regex Used();
    [GeneratedRegex(@"^\s*\d.*?\bNormal\s+(\d+)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Heat();
    [GeneratedRegex(@"^\s*\d+\s+(\d+)\s+(?:Present\s+)?(Normal|Abnormal|Absent|Fault\w*)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Fan();
    [GeneratedRegex(@"^\s*\d+\s+(PWR\w*|\d+)\s+(?:Present\s+)?(?:(?:AC|DC)\s+)?(Supply|NotSupply|Not Supply|Normal|Abnormal|Absent|Sleep)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var up = Uptime().Match(parts["version"]);
        static long? Bytes(Match m) => m.Success ? Long(m.Groups[1].Value) * (m.Groups[2].Length > 0 ? 1024 : 1) : null;
        return Reading(now, Get(parts["host"], DisplayInterface.Host()), Found(up) is { } m ? "Huawei " + m : null, Get(parts["version"], Version()) is { } v ? "Huawei VRP " + v : null, Get(parts["serial"], Serial()), SshText.Uptime(Found(up, 2)), Ports(parts["ports"], DisplayInterface.Pattern),
            new(Number(Get(parts["cpu"], Cpu())), Bytes(Used().Match(parts["memory"])), Bytes(Total().Match(parts["memory"])), Degrees(Heat().Matches(parts["heat"]).Select(h => Number(h.Groups[1].Value))), null,
                PartList(Fan().Matches(parts["fans"]).Select(f => Part("fan", "Lüfter " + f.Groups[1].Value, f.Groups[2].Value)), Supply().Matches(parts["power"]).Select(s => Part("power", "Netzteil " + s.Groups[1].Value, s.Groups[2].Value)))));
    }
}
