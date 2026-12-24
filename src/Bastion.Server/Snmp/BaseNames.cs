using System.Globalization;
using System.Text.RegularExpressions;

namespace Bastion.Server.Snmp;

/// <summary>Die Grundnamen, die Bastion ohne hochgeladene MIBs kennt (names.txt), und die Typen aus den Grundmodulen.</summary>
public static partial class BaseNames
{
    /// <summary>Module, die niemand hochladen muss, solange ein anderes nur Namen daraus braucht, die hier stehen.</summary>
    public static readonly IReadOnlySet<string> Modules = new HashSet<string>(StringComparer.Ordinal)
    {
        "SNMPv2-SMI", "SNMPv2-TC", "SNMPv2-CONF", "SNMPv2-MIB", "RFC1155-SMI", "RFC1065-SMI", "RFC-1212", "RFC-1215", "RFC1212", "RFC1215", "RFC1213-MIB", "RFC1158-MIB", "IF-MIB", "IP-MIB", "TCP-MIB", "UDP-MIB",
        "HOST-RESOURCES-MIB", "IANAifType-MIB", "INET-ADDRESS-MIB", "SNMP-FRAMEWORK-MIB", "HCNUM-TC", "BRIDGE-MIB", "Q-BRIDGE-MIB", "RMON-MIB", "SYSAPPL-MIB", "UUID-TC-MIB", "TRANSPORT-ADDRESS-MIB", "RFC1253-MIB",
    };

    private static MibType Enum(params string[] names) => new("INTEGER", names.Select((n, i) => (n, i)).Where(x => x.n.Length > 0).ToDictionary(x => (long)x.i, x => x.n));

    public static readonly IReadOnlyDictionary<string, MibType> Types = new Dictionary<string, MibType>(StringComparer.Ordinal)
    {
        ["Integer32"] = new("INTEGER"), ["Unsigned32"] = new("Gauge32"), ["Gauge"] = new("Gauge32"), ["Counter"] = new("Counter32"), ["NetworkAddress"] = new("IpAddress"), ["UInteger32"] = new("Gauge32"),
        ["DisplayString"] = new("OCTET STRING", Hint: "255a"), ["PhysAddress"] = new("OCTET STRING", Hint: "1x:"), ["MacAddress"] = new("OCTET STRING", Hint: "1x:"), ["DateAndTime"] = new("OCTET STRING", Hint: "2d-1d-1d,1d:1d:1d.1d,1a1d:1d"),
        ["TruthValue"] = Enum("", "true", "false"), ["RowStatus"] = Enum("", "active", "notInService", "notReady", "createAndGo", "createAndWait", "destroy"), ["StorageType"] = Enum("", "other", "volatile", "nonVolatile", "permanent", "readOnly"),
        ["TestAndIncr"] = new("INTEGER"), ["TimeStamp"] = new("TimeTicks"), ["TimeInterval"] = new("INTEGER"), ["AutonomousType"] = new("OBJECT IDENTIFIER"), ["VariablePointer"] = new("OBJECT IDENTIFIER"),
        ["RowPointer"] = new("OBJECT IDENTIFIER"), ["InstancePointer"] = new("OBJECT IDENTIFIER"), ["ObjectName"] = new("OBJECT IDENTIFIER"), ["NotificationName"] = new("OBJECT IDENTIFIER"), ["TDomain"] = new("OBJECT IDENTIFIER"), ["TAddress"] = new("OCTET STRING"),
        ["SnmpAdminString"] = new("OCTET STRING", Hint: "255t"), ["SnmpEngineID"] = new("OCTET STRING"), ["Utf8String"] = new("OCTET STRING", Hint: "255t"), ["LongUtf8String"] = new("OCTET STRING", Hint: "255t"), ["OwnerString"] = new("OCTET STRING", Hint: "255a"),
        ["InterfaceIndex"] = new("INTEGER"), ["InterfaceIndexOrZero"] = new("INTEGER"), ["ProductID"] = new("OBJECT IDENTIFIER"), ["KBytes"] = new("INTEGER"), ["InternationalDisplayString"] = new("OCTET STRING", Hint: "255t"),
        ["InetAddressType"] = new("INTEGER", new Dictionary<long, string> { [0] = "unknown", [1] = "ipv4", [2] = "ipv6", [3] = "ipv4z", [4] = "ipv6z", [16] = "dns" }), ["InetAddress"] = new("OCTET STRING"),
        ["InetAddressIPv4"] = new("OCTET STRING", Hint: "1d.1d.1d.1d"), ["InetAddressIPv6"] = new("OCTET STRING", Hint: "2x:2x:2x:2x:2x:2x:2x:2x"), ["InetPortNumber"] = new("Gauge32"), ["InetAddressPrefixLength"] = new("Gauge32"),
        ["CounterBasedGauge64"] = new("Counter64"), ["ZeroBasedCounter64"] = new("Counter64"), ["ZeroBasedCounter32"] = new("Counter32"), ["VlanId"] = new("INTEGER"), ["PortList"] = new("OCTET STRING"), ["BridgeId"] = new("OCTET STRING", Hint: "1x:"), ["VlanIndex"] = new("Gauge32"),
        ["IANAifType"] = new("INTEGER", new Dictionary<long, string> { [1] = "other", [6] = "ethernetCsmacd", [23] = "ppp", [24] = "softwareLoopback", [53] = "propVirtual", [62] = "fastEther", [71] = "ieee80211", [117] = "gigabitEthernet",
            [131] = "tunnel", [135] = "l2vlan", [136] = "l3ipvlan", [161] = "ieee8023adLag", [166] = "mpls", [209] = "bridge" }),
    };

    /// <summary>Typen, die SNMP selbst kennt.</summary>
    public static readonly IReadOnlySet<string> Basic = new HashSet<string>(StringComparer.Ordinal)
    { "INTEGER", "OCTET STRING", "OBJECT IDENTIFIER", "BITS", "Counter32", "Counter64", "Gauge32", "TimeTicks", "IpAddress", "Opaque", "NULL", "ObjectSyntax", "SimpleSyntax", "ApplicationSyntax", "ExtUTCTime" };

    public static readonly IReadOnlyList<MibNode> Nodes = Load();
    public static readonly IReadOnlyDictionary<string, MibNode> ByName = Nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);

    [GeneratedRegex(@"^(.*?)\s*(?:\[([^\]]+)\]|\{([^}]+)\})?$")] private static partial Regex TextPattern();

    private static List<MibNode> Load()
    {
        using var stream = typeof(BaseNames).Assembly.GetManifestResourceStream("snmp-names") ?? throw new InvalidOperationException("Die Liste der SNMP-Namen fehlt.");
        using var reader = new StreamReader(stream);
        List<MibNode> nodes = [];
        var root = "";
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('|', StringSplitOptions.TrimEntries);
            var oid = f[0].StartsWith('.') ? root + f[0] : root = f[0];
            var text = TextPattern().Match(f[3]);
            var names = text.Groups[3].Success ? text.Groups[3].Value.Split(',', StringSplitOptions.TrimEntries).Select(x => x.Split('=')).ToDictionary(x => long.Parse(x[1], CultureInfo.InvariantCulture), x => x[0]) : null;
            var kind = f[2] switch { "group" => MibKind.Group, "table" => MibKind.Table, _ when f[2].StartsWith("row:", StringComparison.Ordinal) => MibKind.Row, _ => MibKind.Scalar };
            // Was unter einer Zeile steht, ist eine Spalte.
            if (kind == MibKind.Scalar && nodes.LastOrDefault(n => n.Kind == MibKind.Row) is { } row && oid.StartsWith(row.Oid + ".", StringComparison.Ordinal)) kind = MibKind.Column;
            var type = kind is MibKind.Scalar or MibKind.Column ? MibIndex.Flatten(new(f[2], names), Types.GetValueOrDefault) : null;
            nodes.Add(new(oid, f[1], "", kind, type, "read-only", text.Groups[2].Success ? text.Groups[2].Value : null, text.Groups[1].Value, kind == MibKind.Row ? f[2][4..].Split(',') : []));
        }
        return nodes;
    }
}
