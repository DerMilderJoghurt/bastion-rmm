using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using static Bastion.Server.NetworkDevices.SshText;

namespace Bastion.Server.NetworkDevices;

/// <summary>Juniper Junos: EX, QFX, SRX, MX. Der Benutzer muss in der Eingabezeile von Junos landen, nicht in der Shell wie root.</summary>
public sealed partial class JunosSystem : SwitchSystem
{
    public override string Key => "junos";
    public override string Label => "Juniper Junos";
    public override bool Recognizes(string text) => Named().IsMatch(text);
    [GeneratedRegex(@"^(Junos: \S|JUNOS\s)", RegexOptions.Multiline)] private static partial Regex Named();

    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "set cli screen-length 0"), new("version", "show version | no-more"), new("ports", "show interfaces extensive | no-more", 60, 4 << 20), new("engine", "show chassis routing-engine | no-more"),
        new("environment", "show chassis environment | no-more"), new("hardware", "show chassis hardware | match Chassis"), new("uptime", "show system uptime | no-more"),
    ];

    private static readonly PortPattern Pattern = new(Header(), Alias(), Mac(), Speed(), Input(), Output(), InErrors(), OutErrors(), InDrops(), OutDrops());
    [GeneratedRegex(@"^Physical interface: (?<name>[^\s,]+)\s*,\s*(?<state>[^\n]+)$", RegexOptions.Multiline)] private static partial Regex Header();
    [GeneratedRegex(@"^ {2}Description: (\S[^\n]*?)\s*$", RegexOptions.Multiline)] private static partial Regex Alias();
    [GeneratedRegex(@"Current address: ([0-9a-f:]{17})")] private static partial Regex Mac();
    [GeneratedRegex(@"\bSpeed: (\d+(?:\.\d+)?\s?[GMK]?)", RegexOptions.IgnoreCase)] private static partial Regex Speed();
    [GeneratedRegex(@"^\s*Input\s+bytes\s*:\s*(\d+)", RegexOptions.Multiline)] private static partial Regex Input();
    [GeneratedRegex(@"^\s*Output\s+bytes\s*:\s*(\d+)", RegexOptions.Multiline)] private static partial Regex Output();
    [GeneratedRegex(@"Input errors:\s*(?:[^\n]*?\s)?Errors: (\d+)")] private static partial Regex InErrors();
    [GeneratedRegex(@"Output errors:\s*(?:[^\n]*?\s)?Errors: (\d+)")] private static partial Regex OutErrors();
    [GeneratedRegex(@"Input errors:\s*(?:[^\n]*?\s)?Drops: (\d+)")] private static partial Regex InDrops();
    [GeneratedRegex(@"Output errors:\s*(?:[^\n]*?\s)?Drops: (\d+)")] private static partial Regex OutDrops();
    /// <summary>Junos führt viele Schnittstellen nur für sich selbst.</summary>
    [GeneratedRegex(@"^(bme|cbp|cp|demux|dsc|em|esi|fti|gr|gre|ip|ipip|jsrv|lc|lsi|lsq|lt|mt|mtun|pd|pe|pfe|pfh|pimd|pime|pip|pp|ppd|ppe|rbeb|sp|tap|vcp|vme|vtep)\d*(-|\d*$)")] private static partial Regex Inner();

    [GeneratedRegex(@"^Hostname:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Host();
    [GeneratedRegex(@"^Model:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Model();
    [GeneratedRegex(@"^Junos:\s*(\S+)|^JUNOS[^\[\n]*\[([^\]]+)\]", RegexOptions.Multiline)] private static partial Regex Version();
    [GeneratedRegex(@"^Chassis\s+(\S+)\s+", RegexOptions.Multiline)] private static partial Regex Serial();
    [GeneratedRegex(@"System booted:[^(\n]*\(([^)]+?)(?: ago)?\)")] private static partial Regex Booted();
    [GeneratedRegex(@"^\s*Idle\s+(\d+) percent", RegexOptions.Multiline)] private static partial Regex Cpu();
    [GeneratedRegex(@"^\s*DRAM\s+(\d+) MB", RegexOptions.Multiline)] private static partial Regex Total();
    [GeneratedRegex(@"^\s*Memory utilization\s+(\d+) percent", RegexOptions.Multiline)] private static partial Regex Used();
    [GeneratedRegex(@"\b(\d+) degrees C")] private static partial Regex Heat();
    [GeneratedRegex(@"^(?:Temp|Fans|Power|Routing Engines)?\s*(\S(?:[^\n]*?\S)?)\s{2,}(OK|Failed|Absent|Check|Testing|Empty)\b", RegexOptions.Multiline)] private static partial Regex Row();
    [GeneratedRegex(@"\bfan\b", RegexOptions.IgnoreCase)] private static partial Regex Fan();
    [GeneratedRegex(@"power|\bPEM\b|\bPSU\b|\bPSM\b", RegexOptions.IgnoreCase)] private static partial Regex Supply();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var (text, engine, environment) = (parts["version"], parts["engine"], parts["environment"]);
        var total = Get(engine, Total()) is { } mb ? Long(mb) << 20 : 0;
        // „Power Supply 0 Fan“ ist ein Lüfter, eine Temperatur am Netzteil keines von beiden.
        var rows = Row().Matches(environment).Where(r => !r.Value.Contains("Temp", StringComparison.OrdinalIgnoreCase)).Select(r => (Name: r.Groups[1].Value, State: r.Groups[2].Value)).ToList();
        return Reading(now, Get(text, Host()), Get(text, Model()) is { } m ? "Juniper " + m : null, Get(text, Version()) is { } v ? "Junos " + v : null, Get(parts["hardware"], Serial()), Booted(parts["uptime"]), Ports(parts["ports"], Pattern, Inner()),
            new(Idle(Get(engine, Cpu())), total > 0 && Number(Get(engine, Used())) is { } percent ? (long)(total * percent / 100) : null, total > 0 ? total : null, Degrees(Heat().Matches(environment + engine).Select(h => Number(h.Groups[1].Value))), null,
                PartList(rows.Where(r => Fan().IsMatch(r.Name)).Select(r => Part("fan", r.Name, r.State)), rows.Where(r => !Fan().IsMatch(r.Name) && Supply().IsMatch(r.Name)).Select(r => Part("power", r.Name, r.State)))));
    }

    /// <summary>„(20w4d 03:21 ago)“</summary>
    private static long? Booted(string text) => Get(text, Booted()) is { } since ? SshText.Uptime(Joined().Replace(since, "$1 ")) : null;
    [GeneratedRegex(@"(\d+[ywdhms])(?=\d)")] private static partial Regex Joined();
}

/// <summary>Fortinet FortiGate.</summary>
public sealed partial class FortinetSystem : SwitchSystem
{
    public override string Key => "fortios";
    public override string Label => "Fortinet FortiGate";
    public override bool Recognizes(string text) => Named().IsMatch(text);
    [GeneratedRegex(@"^Version:\s*(Forti\S+)\s+v?([\d.]+)", RegexOptions.Multiline)] private static partial Regex Named();

    // „config global“ braucht es nur mit mehreren virtuellen Firewalls, sonst lehnt das Gerät es ab. Es öffnet nur den Bereich, geändert wird nichts.
    // Von den Schnittstellen kommen nur Name und Bezeichnung mit, denn in ihrer Konfiguration können Kennwörter stehen.
    protected override IReadOnlyList<Ask> Asks { get; } =
    [
        new("", "config global"), new("version", "get system status"), new("load", "get system performance status"), new("physical", "get system interface physical"), new("alias", "show system interface | grep -E \"edit |set alias\""),
        new("links", "diagnose netlink interface list", 30, 1 << 20), new("sensors", "execute sensor list"),
    ];

    private static readonly PortPattern Pattern = new(Header(), Nothing(), Mac(), Nothing(), Input(), Output(), InErrors(), OutErrors(), InDrops(), OutDrops());
    [GeneratedRegex(@"^if=(?<name>\S+) [^\n]*\n(?<state>(?:[^\n]*\n)??[^\n]*flags=[^\n]*)$", RegexOptions.Multiline)] private static partial Regex Header();
    [GeneratedRegex(@"(?!)")] private static partial Regex Nothing();
    [GeneratedRegex(@"\bhw_addr=([0-9a-f:]{17})")] private static partial Regex Mac();
    [GeneratedRegex(@"\brxb=(\d+)")] private static partial Regex Input();
    [GeneratedRegex(@"\btxb=(\d+)")] private static partial Regex Output();
    [GeneratedRegex(@"\brxe=(\d+)")] private static partial Regex InErrors();
    [GeneratedRegex(@"\btxe=(\d+)")] private static partial Regex OutErrors();
    [GeneratedRegex(@"\brxd=(\d+)")] private static partial Regex InDrops();
    [GeneratedRegex(@"\btxd=(\d+)")] private static partial Regex OutDrops();
    /// <summary>Schnittstellen, die FortiOS nur für sich selbst und die verwaltende Domäne führt.</summary>
    [GeneratedRegex(@"^(root|vsys_\S*|havdlink\d|dummy\d|lo|ips\S*|port_ha|npu\d_vlink\d|gre\d|sit\d|ip6\S*|tunl\d|\S+\.root)$")] private static partial Regex Inner();
    [GeneratedRegex(@"(?<![_a-z])flags=[^\n]*\brun\b")] private static partial Regex Running();
    [GeneratedRegex(@"(?<![_a-z])flags=[^\n]*\bup\b")] private static partial Regex Enabled();

    [GeneratedRegex(@"^Hostname:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Host();
    [GeneratedRegex(@"^Serial-Number:\s*(\S+)", RegexOptions.Multiline)] private static partial Regex Serial();
    [GeneratedRegex(@"^CPU states:[^\n]*?(\d+)% idle", RegexOptions.Multiline)] private static partial Regex Cpu();
    [GeneratedRegex(@"^Memory:\s*(\d+)k total,\s*(\d+)k used", RegexOptions.Multiline)] private static partial Regex Memory();
    [GeneratedRegex(@"^Uptime:\s*(.+)$", RegexOptions.Multiline)] private static partial Regex Uptime();
    [GeneratedRegex(@"==\[(\S+?)\]((?:(?!==\[)[\s\S])*)")] private static partial Regex Physical();
    [GeneratedRegex(@"^\s*status:\s*(\w+)", RegexOptions.Multiline)] private static partial Regex Status();
    [GeneratedRegex(@"^\s*speed:\s*(\d+\s?[GMK]?)", RegexOptions.Multiline)] private static partial Regex Speed();
    [GeneratedRegex(@"Duplex:\s*(full|half)", RegexOptions.IgnoreCase)] private static partial Regex Duplex();
    [GeneratedRegex(@"^\s*edit ""([^""]+)""\s*\n\s*set alias ""([^""]+)""", RegexOptions.Multiline)] private static partial Regex Alias();
    [GeneratedRegex(@"^\s*\d+\s+(\S.*?)\s*\.*\s+alarm=(\d)\s+value=([\d.]+)", RegexOptions.Multiline)] private static partial Regex Sensor();
    [GeneratedRegex(@"temp|tmp|LM75|\bTD\d|\bDTS\b|ADT\d", RegexOptions.IgnoreCase)] private static partial Regex Heat();

    protected override SshReading Read(Parts parts, DateTimeOffset now)
    {
        var version = Named().Match(parts["version"]);
        var memory = Memory().Match(parts["load"]);
        var alias = Alias().Matches(parts["alias"]).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
        var physical = Physical().Matches(parts["physical"]).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
        var links = parts["links"];
        var blocks = Header().Matches(links).GroupBy(m => m.Groups["name"].Value).ToDictionary(g => g.Key, g => g.First().Groups["state"].Value);
        var ports = Ports(links, Pattern, Inner()).Select(p =>
        {
            var card = physical.GetValueOrDefault(p.Name);
            var enabled = Enabled().IsMatch(blocks[p.Name]);
            var up = card is not null ? Get(card, Status()) == "up" : enabled && Running().IsMatch(blocks[p.Name]) && !blocks[p.Name].Contains("no_carrier", StringComparison.Ordinal);
            return p with { Alias = alias.GetValueOrDefault(p.Name), Enabled = enabled, Status = up ? "up" : "down", Speed = up && card is not null ? SshText.Speed(Get(card, Speed())) : 0, FullDuplex = up && card is not null && Get(card, Duplex()) is { } d ? d.Equals("full", StringComparison.OrdinalIgnoreCase) : null };
        }).ToList();
        var sensors = Sensor().Matches(parts["sensors"]).Select(m => (Name: m.Groups[1].Value, Alarm: m.Groups[2].Value != "0", Value: Number(m.Groups[3].Value))).ToList();
        return Reading(now, Get(parts["version"], Host()), Found(version)?.Replace("FortiGate-", "FortiGate ", StringComparison.Ordinal), "FortiOS " + version.Groups[2].Value, Get(parts["version"], Serial()), SshText.Uptime(Get(parts["load"], Uptime())), ports,
            new(Idle(Get(parts["load"], Cpu())), memory.Success ? Long(memory.Groups[2].Value) * 1024 : null, memory.Success ? Long(memory.Groups[1].Value) * 1024 : null, Degrees(sensors.Where(s => Heat().IsMatch(s.Name)).Select(s => s.Value)), null,
                PartList(sensors.Where(s => s.Name.StartsWith("FAN", StringComparison.OrdinalIgnoreCase)).Select(s => Part("fan", s.Name, s.Alarm ? "Fault" : "Ok")), sensors.Where(s => s.Name.StartsWith("PS", StringComparison.OrdinalIgnoreCase) && s.Name.Contains("Status", StringComparison.OrdinalIgnoreCase)).Select(s => Part("power", s.Name, s.Alarm ? "Fault" : "Ok")))));
    }
}
