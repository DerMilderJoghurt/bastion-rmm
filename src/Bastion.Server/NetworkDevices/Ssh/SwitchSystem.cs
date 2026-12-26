using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using static Bastion.Server.NetworkDevices.SshText;

namespace Bastion.Server.NetworkDevices;

/// <summary>Womit eine Ausgabe mit einem Abschnitt je Schnittstelle zerlegt wird. Der erste Treffer im Abschnitt zählt, jeweils mit seiner ersten gefüllten Gruppe.</summary>
/// <param name="Header">Erste Zeile eines Abschnitts mit den Gruppen „name“ und „state“, dazu „alias“, wenn der Name der Schnittstelle dort steht.</param>
internal sealed record PortPattern(Regex Header, Regex Alias, Regex Mac, Regex Speed, Regex Input, Regex Output, Regex InErrors, Regex OutErrors, Regex InDrops, Regex OutDrops);

/// <summary>Switches, Router und Firewalls mit eigener Eingabezeile statt einer Shell. Was ein Modell nicht kennt, fehlt einfach.</summary>
public abstract partial class SwitchSystem : SshSystem
{
    /// <param name="Name">Darunter steht die Ausgabe in <see cref="Parts"/>. Leer = Ausgabe egal.</param>
    protected sealed record Ask(string Name, string Command, int Seconds = 15, int MaxBytes = SshSteps.DefaultBytes);

    protected abstract IReadOnlyList<Ask> Asks { get; }
    public override bool Terminal => true;
    public override IReadOnlyList<SshStep> Steps => field ??= [.. Asks.Select(a => SshStep.Run(a.Command, a.Seconds, a.MaxBytes))];

    protected sealed class Parts(IReadOnlyList<Ask> asks, IReadOnlyList<SshStepResult> results)
    {
        /// <summary>Leer, wenn das Gerät den Befehl nicht kennt oder nicht erlaubt.</summary>
        public string this[string name] => asks.Select((a, i) => a.Name == name && i < results.Count && !Refused().IsMatch(results[i].Output) ? results[i].Output : "").FirstOrDefault(t => t.Length > 0) ?? "";
    }

    [GeneratedRegex(@"\A\s*(\^\s*)?(%\s|%?error:|syntax error|invalid input|unrecognized|unknown (command|action)|command (parse error|fail)|not authorized|permission denied|ambiguous)", RegexOptions.IgnoreCase)] private static partial Regex Refused();

    public sealed override SshReading? Read(IReadOnlyList<SshStepResult> results, DateTimeOffset now)
    {
        var parts = new Parts(Asks, results);
        return Recognizes(parts["version"]) ? Read(parts, now) : null;
    }

    protected abstract SshReading Read(Parts parts, DateTimeOffset now);

    protected SshReading Reading(DateTimeOffset now, string? name, string? model, string? version, string? serial, long? uptime, IReadOnlyList<SnmpInterfaceDto> ports, DeviceLoadDto load, string? contact = null, string? location = null)
        => new(new(Key, First(model), First(version), First(serial)), new(First(name), First(version), uptime, First(contact), First(location), null, now), ports.Count > 0 ? ports : null, load);

    // ---- Werkzeuge für alle ----
    /// <summary>Die erste gefüllte Gruppe, denn oft gibt es je Schreibweise eine eigene.</summary>
    protected static string? Get(string text, Regex pattern) => pattern.Match(text) is { Success: true } m ? First([.. m.Groups.Values.Skip(1).Select(g => g.Value)]) : null;
    protected static double? Degrees(IEnumerable<double?> all) => all.Where(t => t is > 0 and < 130).Max();
    protected static double? Idle(string? idle) => Number(idle) is { } n ? Math.Round(Math.Clamp(100 - n, 0, 100), 1) : null;

    /// <summary>Lüfter und Netzteile. Was nicht eingebaut ist, zählt nicht.</summary>
    protected static DevicePartDto? Part(string kind, string name, string state)
    {
        if (Missing().IsMatch(state)) return null;
        var fine = Fine().IsMatch(state);
        var german = fine ? "in Ordnung" : NoInput().IsMatch(state) ? "kein Strom" : "gestört";
        return new(kind, name.Trim(), german, fine ? "ok" : "bad");
    }
    [GeneratedRegex(@"^\s*(not[ -]?(present|installed|supported)|absent|empty|n/?a|--?|unsupported|unknown)\s*$", RegexOptions.IgnoreCase)] private static partial Regex Missing();
    [GeneratedRegex(@"^\s*(ok|good|normal|supply|powered|online|up)\b", RegexOptions.IgnoreCase)] private static partial Regex Fine();
    [GeneratedRegex(@"no (input )?power|power loss|not ?supply|no input|shutdown", RegexOptions.IgnoreCase)] private static partial Regex NoInput();

    protected static IReadOnlyList<DevicePartDto> PartList(params IEnumerable<DevicePartDto?>[] all) => [.. all.SelectMany(p => p).OfType<DevicePartDto>()];

    internal static List<SnmpInterfaceDto> Ports(string text, PortPattern pattern, Regex? hide = null)
    {
        var list = new List<SnmpInterfaceDto>();
        var heads = pattern.Header.Matches(text);
        for (var i = 0; i < heads.Count; i++)
        {
            var name = heads[i].Groups["name"].Value;
            if (Never().IsMatch(name) || hide?.IsMatch(name) == true) continue;
            var block = text[heads[i].Index..(i + 1 < heads.Count ? heads[i + 1].Index : text.Length)];
            var state = heads[i].Groups["state"].Value.Trim();
            var enabled = !Off().IsMatch(state) && !AdminDown().IsMatch(block);
            var up = enabled && Up().IsMatch(state) && !ProtocolDown().IsMatch(state);
            var alias = First(heads[i].Groups["alias"].Value, Get(block, pattern.Alias)?.Trim('"'));
            // Ab Werk steht dort der Name der Schnittstelle selbst.
            if (alias is not null && alias.Contains(name, StringComparison.OrdinalIgnoreCase) && alias.EndsWith("interface", StringComparison.OrdinalIgnoreCase)) alias = null;
            long Errors(Regex r) => Long(Get(block, r));
            list.Add(Port(name, alias, TypeOf(name), Speed(Get(block, pattern.Speed)), Get(block, pattern.Mac), enabled, up ? "up" : "down", Count(Get(block, pattern.Input)), Count(Get(block, pattern.Output)),
                Errors(pattern.InErrors), Errors(pattern.OutErrors), Errors(pattern.InDrops), Errors(pattern.OutDrops), Half().IsMatch(block) ? false : Full().IsMatch(block) ? true : null));
        }
        return list;
    }

    [GeneratedRegex(@"^(null|async|cplane|voip)", RegexOptions.IgnoreCase)] private static partial Regex Never();
    [GeneratedRegex(@"administrative|admin down|disabled", RegexOptions.IgnoreCase)] private static partial Regex Off();
    [GeneratedRegex(@"^\s*admin\s+state(\s+is|:)\s+down", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex AdminDown();
    [GeneratedRegex(@"^\*?up\b|physical link is up", RegexOptions.IgnoreCase)] private static partial Regex Up();
    [GeneratedRegex(@"line protocol is (?!up)", RegexOptions.IgnoreCase)] private static partial Regex ProtocolDown();
    [GeneratedRegex(@"half[- ]duplex|duplex\s*:\s*half", RegexOptions.IgnoreCase)] private static partial Regex Half();
    [GeneratedRegex(@"full[- ]duplex|duplex\s*:\s*full", RegexOptions.IgnoreCase)] private static partial Regex Full();

    /// <summary>So nennen die Hersteller ihre Schnittstellen, kurz und lang.</summary>
    internal static int TypeOf(string name) => Kinds().Match(name) switch
    {
        { Success: false } => name.Contains('.') ? Vlan : Ethernet,
        var m when m.Groups["vlan"].Success => Vlan,
        var m when m.Groups["loop"].Success => Loopback,
        var m when m.Groups["bond"].Success => Bond,
        var m when m.Groups["tunnel"].Success => Tunnel,
        var m when m.Groups["ppp"].Success => Ppp,
        _ => Wifi,
    };
    [GeneratedRegex(@"^(?:(?<vlan>vlan|irb|bvi|me0\.)|(?<loop>loopback|inloopback|lo\d)|(?<bond>port-?channel|po\d|bridge-aggregation|route-aggregation|eth-trunk|ae\d|lag|trk\d|bundle-ether)|(?<tunnel>tunnel|tu\d|st0|vxlan|nve|ssl\.|l2t\.|naf\.)|(?<ppp>dialer|ppp|virtual-(?:access|template|ppp))|(?<wifi>wlan|dot11|wifi))", RegexOptions.IgnoreCase)] private static partial Regex Kinds();
}
