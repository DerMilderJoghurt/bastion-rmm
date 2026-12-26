using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using static Bastion.Server.NetworkDevices.SshText;

namespace Bastion.Server.NetworkDevices;

/// <summary>„show interfaces“, wie es Cisco vorgibt und Arista und Aruba CX ähnlich ausgeben.</summary>
internal static partial class ShowInterfaces
{
    public static readonly PortPattern Pattern = new(Header(), Alias(), Mac(), Speed(), Input(), Output(), InErrors(), OutErrors(), InDrops(), OutDrops());
    [GeneratedRegex(@"^(?:Interface |Aggregate )?(?<name>[^\s,]+)(?: ""(?<alias>[^""]*)"",)? is (?<state>(?:administratively|up|down|deleted|reset|standby|disabled|err|link)\b[^\n]*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Header();
    [GeneratedRegex(@"^\s+(?:Port )?Description(?: ?:| is)[ \t]*(\S[^\n]*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Alias();
    [GeneratedRegex(@"\baddress(?::| is)?[ \t]+([0-9a-f]{4}\.[0-9a-f]{4}\.[0-9a-f]{4}|[0-9a-f]{2}(?::[0-9a-f]{2}){5})", RegexOptions.IgnoreCase)] private static partial Regex Mac();
    [GeneratedRegex(@"duplex(?: mode)?(?:\([^)\n]*\))?,\s*(?:Auto-speed\s*\()?(\d+(?:\.\d+)?\s*[GMK]b[^\s,)]*)|^\s*Speed:?\s+(\d+(?:\.\d+)?\s*[GMK]b\S*)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Speed();
    [GeneratedRegex(@"packets input,?\s+(\d+) bytes|input packets\s+(?:\d+ unicast packets\s+\d+ multicast packets\s+\d+ broadcast packets\s+)?(\d+) bytes|\binput:\s+\d+ pkts, (\d+) bytes|^\s*Rx\s+[^\n]*?(\d+) total bytes|^\s*Bytes\s+(\d+)\s+\d+", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Input();
    [GeneratedRegex(@"packets output,?\s+(\d+) bytes|output packets\s+(?:\d+ unicast packets\s+\d+ multicast packets\s+\d+ broadcast packets\s+)?(\d+) bytes|\boutput:\s+\d+ pkts, (\d+) bytes|^\s*Tx\s+[^\n]*?(\d+) total bytes|^\s*Bytes\s+\d+\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex Output();
    [GeneratedRegex(@"(\d+) input errors?\b|^\s*Rx\s(?:(?!^\s*Tx\b)[\s\S])*?(\d+) errors|^\s*Errors\s+(\d+)\s+\d+", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex InErrors();
    [GeneratedRegex(@"(\d+) output errors?\b|^\s*Tx\s[\s\S]*?(\d+) errors|^\s*Errors\s+\d+\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex OutErrors();
    [GeneratedRegex(@"(\d+) input discards?\b|Input queue: \d+/\d+/(\d+)|^\s*Dropped\s+(\d+)\s+\d+|^\s*Rx\s(?:(?!^\s*Tx\b)[\s\S])*?errors\s+(\d+) dropped", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex InDrops();
    [GeneratedRegex(@"(\d+) output discards?\b|Total output drops: (\d+)|^\s*Dropped\s+\d+\s+(\d+)|^\s*Tx\s[\s\S]*?errors\s+(\d+) dropped", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex OutDrops();
}

/// <summary>Cisco IOS und IOS XE: Catalyst, ISR, ältere Router.</summary>
public sealed partial class CiscoIosSystem : SwitchSystem
{
    public override string Key => "ios";
    public override string Label => "Cisco IOS und IOS XE";
    public override bool Recognizes(string text) => Named().IsMatch(text);
    [GeneratedRegex(@"Cisco IOS|IOS \(tm\)")] private static partial Regex Named();

    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "terminal length 0"), new("version", "show version"), new("ports", "show interfaces", 45, 2 << 20), new("cpu", "show processes cpu | include CPU utilization"),
        new("memory", "show processes memory | include Total:"), new("environment", "show environment all"), new("power", "show environment power all"),
    ];

    [GeneratedRegex(@"^(\S+) uptime is (.+)$", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"^Cisco IOS[ -]XE Software, Version (\S+)", RegexOptions.Multiline)] private static partial Regex Xe();
    [GeneratedRegex(@"\bVersion ([^\s,]+)")] private static partial Regex Version();
    [GeneratedRegex(@"^Model [Nn]umber\s*:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Model();
    [GeneratedRegex(@"^[Cc]isco (\S+) \([^\n]*(?:processor|memory)", RegexOptions.Multiline)] private static partial Regex Chassis();
    [GeneratedRegex(@"^System [Ss]erial [Nn]umber\s*:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Serial();
    [GeneratedRegex(@"^Processor board ID (\S+)", RegexOptions.Multiline)] private static partial Regex Board();
    [GeneratedRegex(@"one minute:\s*(\d+)%")] private static partial Regex Cpu();
    [GeneratedRegex(@"Total:\s*(\d+),?\s+Used:\s*(\d+)")] private static partial Regex Memory();
    [GeneratedRegex(@"^(?![^\n]*Threshold)[^\n]*?\b(\d+)\s*(?:Degrees?\s+)?Celsius", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Heat();
    [GeneratedRegex(@"^\s*((?:Switch \d+ )?FAN(?:[ -]?(?!is\b)\S+)*) is (.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Fan();
    [GeneratedRegex(@"^\s*(\d+[AB]?)\s+(?:(?:PWR|C\d)\S*\s+\S+\s+)?(OK|Not Present|No Input Power|Bad|Faulty|Disabled|No Response)\b", RegexOptions.Multiline)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var text = parts["version"];
        var up = Uptime().Match(text);
        var memory = Memory().Match(parts["memory"]);
        var version = Get(text, Xe()) is { } xe ? "Cisco IOS XE " + xe : Get(text, Version()) is { } v ? "Cisco IOS " + v : null;
        return Reading(now, Found(up), First(Get(text, Model()), Get(text, Chassis())), version, First(Get(text, Serial()), Get(text, Board())), SshText.Uptime(Found(up, 2)), Ports(parts["ports"], ShowInterfaces.Pattern),
            new(Number(Get(parts["cpu"], Cpu())), memory.Success ? Long(memory.Groups[2].Value) : null, memory.Success ? Long(memory.Groups[1].Value) : null,
                Degrees(Heat().Matches(parts["environment"]).Select(m => Number(m.Groups[1].Value))), null,
                PartList(Fan().Matches(parts["environment"]).Select(m => Part("fan", m.Groups[1].Value, m.Groups[2].Value)), Supply().Matches(parts["power"]).Select(m => Part("power", "Netzteil " + m.Groups[1].Value, m.Groups[2].Value)))));
    }
}

/// <summary>Cisco NX-OS: Nexus.</summary>
public sealed partial class CiscoNxosSystem : SwitchSystem
{
    public override string Key => "nxos";
    public override string Label => "Cisco NX-OS (Nexus)";
    public override bool Recognizes(string text) => text.Contains("Nexus Operating System", StringComparison.Ordinal);

    protected override IReadOnlyList<Ask> Asks { get; } =
        [new("", "terminal length 0"), new("version", "show version"), new("ports", "show interface", 45, 2 << 20), new("load", "show system resources"), new("environment", "show environment")];

    [GeneratedRegex(@"^\s*Device name:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Host();
    [GeneratedRegex(@"^[ \t]+cisco (Nexus\s?\S+(?: \S*\d\S*)?)", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Model();
    [GeneratedRegex(@"^\s*(?:NXOS|system):\s+version\s+(\S+)", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"Processor Board ID\s+(\S+)", RegexOptions.IgnoreCase)] private static partial Regex Serial();
    [GeneratedRegex(@"uptime is (.+)$", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"CPU states\s*:[^\n]*?([\d.]+)% idle")] private static partial Regex Cpu();
    [GeneratedRegex(@"Memory usage:\s*(\d+)K total,\s*(\d+)K used")] private static partial Regex Memory();
    [GeneratedRegex(@"^\S+\s+\S.*?\s+\d+\s+\d+\s+(\d+)\s+(?:Ok|\w+)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Heat();
    [GeneratedRegex(@"^(Fan\S*(?:\s?\d\S*)?)\s+\S+\s+\S+(?:\s+\S+)?\s+(Ok|Absent|Failure|None|Shutdown|Fail\w*)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Fan();
    [GeneratedRegex(@"^(\d+)\s+\S+\s+[\d.]+ W\b.*?\s(Ok|Absent|Failure|Shutdown|Fail\w*)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var (text, load, environment) = (parts["version"], parts["load"], parts["environment"]);
        var memory = Memory().Match(load);
        return Reading(now, Get(text, Host()), Get(text, Model()) is { } m ? "Cisco " + m : null, Get(text, Version()) is { } v ? "Cisco NX-OS " + v : null, Get(text, Serial()), SshText.Uptime(Get(text, Uptime())), Ports(parts["ports"], ShowInterfaces.Pattern),
            new(Idle(Get(load, Cpu())), memory.Success ? Long(memory.Groups[2].Value) * 1024 : null, memory.Success ? Long(memory.Groups[1].Value) * 1024 : null,
                Degrees(Heat().Matches(environment).Select(h => Number(h.Groups[1].Value))), null,
                PartList(Fan().Matches(environment).Select(f => Part("fan", f.Groups[1].Value, f.Groups[2].Value)), Supply().Matches(environment).Select(s => Part("power", "Netzteil " + s.Groups[1].Value, s.Groups[2].Value)))));
    }
}

/// <summary>Cisco ASA. Ohne erhöhte Rechte zeigt sie nur wenig.</summary>
public sealed partial class CiscoAsaSystem : SwitchSystem
{
    public override string Key => "asa";
    public override string Label => "Cisco ASA";
    public override bool Recognizes(string text) => text.Contains("Adaptive Security Appliance", StringComparison.Ordinal);

    protected override IReadOnlyList<Ask> Asks { get; } =
        [new("", "terminal pager 0"), new("version", "show version"), new("ports", "show interface", 45, 2 << 20), new("cpu", "show cpu usage"), new("memory", "show memory")];

    [GeneratedRegex(@"Software Version (\S+)")] private static partial Regex Version();
    [GeneratedRegex(@"^Hardware:\s+([^\s,]+)", RegexOptions.Multiline)] private static partial Regex Model();
    [GeneratedRegex(@"^Serial Number:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Serial();
    [GeneratedRegex(@"^(\S+) up (\d.+)$", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"1 minute:\s*(\d+)%")] private static partial Regex Cpu();
    [GeneratedRegex(@"Used memory:\s*(\d+) bytes")] private static partial Regex Used();
    [GeneratedRegex(@"Total memory:\s*(\d+) bytes")] private static partial Regex Total();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var text = parts["version"];
        var up = Uptime().Match(text);
        return Reading(now, Found(up), Get(text, Model()) is { } m ? "Cisco " + m : null, Get(text, Version()) is { } v ? "Cisco ASA " + v : null, Get(text, Serial()), SshText.Uptime(Found(up, 2)), Ports(parts["ports"], ShowInterfaces.Pattern),
            new(Number(Get(parts["cpu"], Cpu())), Get(parts["memory"], Used()) is { } used ? Long(used) : null, Get(parts["memory"], Total()) is { } total ? Long(total) : null, null));
    }
}

/// <summary>Cisco Small Business und Business (SG300, SG350, CBS350) und baugleiche Switches, etwa Dell PowerConnect. Sie zeigen Tabellen statt Abschnitten.</summary>
public sealed partial class CiscoBusinessSystem : SwitchSystem
{
    public override string Key => "ciscosb";
    public override string Label => "Cisco Small Business (SG, SF, CBS)";
    public override bool Recognizes(string text) => Named().IsMatch(text);
    [GeneratedRegex(@"^(SW version\s+\d|Active-image:\s)", RegexOptions.Multiline)] private static partial Regex Named();

    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "terminal datadump"), new("version", "show version"), new("system", "show system"), new("serial", "show system id"), new("status", "show interfaces status", 30), new("admin", "show interfaces configuration", 30),
        new("names", "show interfaces description", 30), new("counters", "show interfaces counters", 45, 1 << 20), new("cpu", "show cpu utilization"),
    ];

    [GeneratedRegex(@"^SW version\s+(\d\S*)|^\s+Version:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"^\s*System Description:\s*(\S.*)$", RegexOptions.Multiline)] private static partial Regex Model();
    [GeneratedRegex(@"^\s*System Name:[ \t]*(\S+)", RegexOptions.Multiline)] private static partial Regex Host();
    [GeneratedRegex(@"^\s*System Up Time[^:]*(?::[^:]*){0,2}\):\s*(\d+),(\d+:\d+:\d+)", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"[Ss]erial number\s*:\s*(\S+)|^\s*\d\s+(\S{8,})\s*$", RegexOptions.Multiline)] private static partial Regex Serial();
    [GeneratedRegex(@"one minute:\s*(\d+)%")] private static partial Regex Cpu();
    [GeneratedRegex(@"^\s*((?:fa|gi|te|xg|tw|fi|fo|hu|e|g|po|ch|oob)\S*\d)\s+(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Row();
    [GeneratedRegex(@"\b(Up|Down|Not Present)\b", RegexOptions.IgnoreCase)] private static partial Regex State();
    [GeneratedRegex(@"\b(Full|Half)\s+(\d+[GMK]?)\b", RegexOptions.IgnoreCase)] private static partial Regex Link();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        static Dictionary<string, string> Rows(string text) => Row().Matches(text).GroupBy(m => m.Groups[1].Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Groups[2].Value.Trim(), StringComparer.OrdinalIgnoreCase);
        var (names, admin) = (Rows(parts["names"]), Rows(parts["admin"]));
        var (input, output) = (new Dictionary<string, ulong?>(StringComparer.OrdinalIgnoreCase), new Dictionary<string, ulong?>(StringComparer.OrdinalIgnoreCase));
        Dictionary<string, ulong?>? into = null;
        foreach (var line in Lines(parts["counters"]))
        {
            if (line.Contains("InOctets", StringComparison.OrdinalIgnoreCase)) into = input;
            else if (line.Contains("OutOctets", StringComparison.OrdinalIgnoreCase)) into = output;
            else if (into is not null && Row().Match(line) is { Success: true } r && Words(r.Groups[2].Value) is { Length: >= 4 } f) into.TryAdd(r.Groups[1].Value, Count(f[^1]));
        }
        var ports = new List<SnmpInterfaceDto>();
        foreach (var (name, rest) in Rows(parts["status"]))
        {
            var state = State().Match(rest).Value;
            if (state.Length == 0 || state.StartsWith("Not", StringComparison.OrdinalIgnoreCase)) continue;
            var link = Link().Match(rest);
            // Einstellungen: „Up“ heißt dort eingeschaltet, nicht verbunden.
            var enabled = !State().Match(admin.GetValueOrDefault(name, "")).Value.Equals("Down", StringComparison.OrdinalIgnoreCase);
            ports.Add(Port(name, names.GetValueOrDefault(name), TypeOf(name), Speed(Found(link, 2)), null, enabled, state.Equals("Up", StringComparison.OrdinalIgnoreCase) ? "up" : "down",
                input.GetValueOrDefault(name), output.GetValueOrDefault(name), duplex: link.Success ? link.Groups[1].Value.Equals("Full", StringComparison.OrdinalIgnoreCase) : null));
        }
        var up = Uptime().Match(parts["system"]);
        return Reading(now, Get(parts["system"], Host()), Get(parts["system"], Model()), Get(parts["version"], Version()), Get(parts["serial"], Serial()),
            up.Success ? Long(up.Groups[1].Value) * 86400 + SshText.Uptime(up.Groups[2].Value) : null, ports, new(Number(Get(parts["cpu"], Cpu())), null, null, null));
    }
}

/// <summary>Arista EOS.</summary>
public sealed partial class AristaSystem : SwitchSystem
{
    public override string Key => "eos";
    public override string Label => "Arista EOS";
    public override bool Recognizes(string text) => Named().IsMatch(text);
    [GeneratedRegex(@"^Arista\s+(\S+)", RegexOptions.Multiline)] private static partial Regex Named();

    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "terminal length 0"), new("version", "show version"), new("host", "show hostname"), new("ports", "show interfaces", 45, 2 << 20), new("cpu", "show processes top once | include Cpu"),
        new("heat", "show environment temperature"), new("cooling", "show environment cooling"), new("power", "show environment power"),
    ];

    [GeneratedRegex(@"^Hostname:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Host();
    [GeneratedRegex(@"^Software image version:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"^Serial number:[ \t]*(\S+)", RegexOptions.Multiline)] private static partial Regex Serial();
    [GeneratedRegex(@"^Uptime:\s*(.+)$", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"^Total memory:\s*(\d+)", RegexOptions.Multiline)] private static partial Regex Total();
    [GeneratedRegex(@"^Free memory:\s*(\d+)", RegexOptions.Multiline)] private static partial Regex Free();
    [GeneratedRegex(@"([\d.]+)[ %]*id\b")] private static partial Regex Cpu();
    [GeneratedRegex(@"^\d\S*\s.*?\s(\d+\.\d+)C?\s", RegexOptions.Multiline)] private static partial Regex Heat();
    [GeneratedRegex(@"cooling status is:\s*(.+?)\s*$", RegexOptions.Multiline)] private static partial Regex Cooling();
    [GeneratedRegex(@"^(\d+)\s+PWR\S*.*?\s(Ok|Power Loss|Failed|Not Inserted|Unknown)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var text = parts["version"];
        var (total, free) = (Long(Get(text, Total())) * 1024, Long(Get(text, Free())) * 1024);
        return Reading(now, Get(parts["host"], Host()), "Arista " + Get(text, Named()), Get(text, Version()) is { } v ? "Arista EOS " + v : null, Get(text, Serial()), SshText.Uptime(Get(text, Uptime())), Ports(parts["ports"], ShowInterfaces.Pattern),
            new(Idle(Get(parts["cpu"], Cpu())), total > 0 ? Math.Max(0, total - free) : null, total > 0 ? total : null, Degrees(Heat().Matches(parts["heat"]).Select(h => Number(h.Groups[1].Value))), null,
                PartList([Get(parts["cooling"], Cooling()) is { } c ? Part("fan", "Kühlung", c) : null], Supply().Matches(parts["power"]).Select(s => Part("power", "Netzteil " + s.Groups[1].Value, s.Groups[2].Value)))));
    }
}
