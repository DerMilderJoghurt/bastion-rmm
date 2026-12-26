using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices.MikroTik;

using Rows = List<Dictionary<string, string>>;

/// <summary>Messwerte, die RouterOS nur auf Nachfrage liefert, etwa die ausgehandelte Geschwindigkeit eines Anschlusses.</summary>
public sealed record RosMonitor(string Key, string Area, string Path, IReadOnlyList<string> Props)
{
    public string Cli => $":foreach i in=[/{Path} find] do={{:local r [/{Path} monitor $i once as-value]; :put (\"{Ros.Row}\" . [/{Path} get $i name]{string.Concat(Props.Select(p => $" . \"{Ros.Column}\" . [:tostr ($r->\"{p}\")]"))})}}";
    public RosQuery Query => new(Path, Props);

    public static readonly IReadOnlyList<RosMonitor> All =
    [
        new("ethernet-monitor", "ethernet", "interface ethernet", ["status", "rate", "full-duplex", "sfp-module-present", "sfp-vendor-name", "sfp-temperature", "sfp-rx-power", "sfp-tx-power", "poe-out-status", "poe-out-power"]),
        new("wifi-monitor", "wifi", "interface wifi", ["state", "channel", "registered-peers", "authorized-peers", "tx-power"]),
        new("wireless-monitor", "wireless", "interface wireless", ["status", "channel", "registered-clients", "noise-floor", "overall-tx-ccq"]),
    ];
}

/// <summary>RouterOS von MikroTik, Version 6 und 7 (ab 0.83.0). Die Abfrage über REST liefert dieselben Zeilen.</summary>
public sealed class RouterOsSystem : SshSystem
{
    public const string Id = "routeros";
    public override string Key => Id;
    public override string Label => "MikroTik RouterOS";
    public override IReadOnlyList<SshStep> Steps { get; } =
        [.. RosCatalog.Regular.Select(q => SshStep.Run(Ros.Cli(q.Query), 20, 1024 * 1024)), .. RosMonitor.All.Select(m => SshStep.Run(m.Cli, 20))];

    public override bool KnowsSoftware(string software) => software.Contains("ROSSSH", StringComparison.Ordinal);
    public override bool Recognizes(string text) => text.Contains("MikroTik", StringComparison.Ordinal);

    public override SshReading? Read(IReadOnlyList<SshStepResult> results, DateTimeOffset now)
    {
        var all = new Dictionary<string, Rows>();
        foreach (var ((key, query), i) in RosCatalog.Regular.Select((q, i) => (q, i))) if (Ros.Parse(query, results.ElementAtOrDefault(i)) is { } rows) all[key] = rows;
        foreach (var (m, i) in RosMonitor.All.Select((m, i) => (m, i + RosCatalog.Regular.Count)))
            if (Ros.Parse(m.Query, results.ElementAtOrDefault(i)) is { Count: > 0 } rows) all[m.Key] = [.. rows.Select(Named)];
        return Read(all, now);
    }

    /// <summary>Bei Messwerten steht vorne der Name statt der Nummer.</summary>
    private static Dictionary<string, string> Named(Dictionary<string, string> row)
    {
        row["name"] = row.GetValueOrDefault(".id", "");
        row.Remove(".id");
        return row;
    }

    private static int Type(string? type) => type switch
    {
        "ether" => SshText.Ethernet, "bridge" => SshText.Bridge, "vlan" => SshText.Vlan, "bond" => SshText.Bond, "loopback" => SshText.Loopback, "wlan" or "wifi" or "cap" => SshText.Wifi,
        "wg" or "gre" or "gre-tunnel" or "ipip" or "ipip-tunnel" or "eoip" or "eoip-tunnel" or "vxlan" or "zerotier" => SshText.Tunnel,
        { } t when t.StartsWith("pppoe", StringComparison.Ordinal) || t.StartsWith("ppp", StringComparison.Ordinal) || t.StartsWith("l2tp", StringComparison.Ordinal) || t.StartsWith("ovpn", StringComparison.Ordinal) || t.StartsWith("sstp", StringComparison.Ordinal) || t.StartsWith("pptp", StringComparison.Ordinal) || t == "lte" => SshText.Ppp,
        _ => SshText.Virtual,
    };

    /// <returns>null = das ist kein RouterOS.</returns>
    public static SshReading? Read(IReadOnlyDictionary<string, Rows> all, DateTimeOffset now)
    {
        IReadOnlyDictionary<string, string> One(string key) => all.GetValueOrDefault(key)?.FirstOrDefault() ?? [];
        Rows Many(string key) => all.GetValueOrDefault(key) ?? [];
        var (resource, board) = (One("resource"), One("routerboard"));
        if (resource.Get("version") is not { } version) return null;
        var model = SshText.First(board.Get("model"), resource.Get("board-name"));
        var rates = Many("ethernet-monitor").Where(r => r.ContainsKey("name")).DistinctBy(r => r["name"]).ToDictionary(r => r["name"]);
        var ports = Many("interfaces").Where(r => r.ContainsKey("name")).Select(r =>
        {
            var name = r["name"];
            var rate = rates.GetValueOrDefault(name);
            return SshText.Port(name, r.Get("comment"), Type(r.Get("type")), Ros.Speed(rate?.Get("rate")), r.Get("mac-address"), !r.On("disabled"), r.On("running") ? "up" : "down", SshText.Count(r.Get("rx-byte")), SshText.Count(r.Get("tx-byte")),
                SshText.Long(r.Get("rx-error")), SshText.Long(r.Get("tx-error")), SshText.Long(r.Get("rx-drop")), SshText.Long(r.Get("tx-drop")), rate?.Get("full-duplex") is { } duplex && rate.ContainsKey("rate") ? duplex == "true" : null);
        }).ToList();
        var (free, total) = (Ros.Long(resource.Get("free-memory")), Ros.Long(resource.Get("total-memory")));
        var volumes = Ros.Long(resource.Get("total-hdd-space")) is > 0 and var size ? new List<VolumeDto> { new("Speicher des Routers", size, Ros.Long(resource.Get("free-hdd-space")) ?? 0) } : [];
        var (heat, parts) = Health(Many("health"), One("health6"));
        return new(new(Id, model, "RouterOS " + version, SshText.First(board.Get("serial-number"), One("license").Get("software-id"), One("license").Get("system-id"))),
            new(One("identity").Get("name"), $"MikroTik {model}".TrimEnd(), Ros.Seconds(resource.Get("uptime")), One("snmp").Get("contact"), One("snmp").Get("location"), null, now), ports,
            new(Ros.Number(resource.Get("cpu-load")), total is not null && free is not null ? total - free : null, total, heat, volumes, parts), all);
    }

    /// <summary>RouterOS 7 nennt eine Liste, RouterOS 6 einen Eintrag mit festen Namen.</summary>
    private static (double? Heat, List<DevicePartDto> Parts) Health(Rows list, IReadOnlyDictionary<string, string> old)
    {
        var values = list.Where(r => r.ContainsKey("name")).Select(r => (Name: r["name"], Value: r.Get("value"))).Concat(old.Select(o => (Name: o.Key, Value: (string?)o.Value))).Where(v => v.Value is not null).ToList();
        double? heat = values.Where(v => v.Name.Contains("temperature", StringComparison.Ordinal)).Select(v => Ros.Number(v.Value!.TrimEnd('C'))).Where(t => t is > 0 and < 130).Max();
        var parts = new List<DevicePartDto>();
        foreach (var (name, value) in values)
        {
            if (name.StartsWith("fan", StringComparison.Ordinal) && name.EndsWith("-speed", StringComparison.Ordinal) && Ros.Long(value!.Replace("RPM", "")) is > 0 and var speed) parts.Add(new("fan", $"Lüfter {name[3..^6]}".TrimEnd(), $"{speed} U/min", "ok"));
            else if (name.StartsWith("psu", StringComparison.Ordinal) && name.EndsWith("-state", StringComparison.Ordinal)) parts.Add(new("power", $"Netzteil {name[3..^6]}", value == "ok" ? "in Ordnung" : value == "no-ac" ? "ohne Strom" : value!, value == "ok" ? "ok" : "bad"));
        }
        return (heat, parts);
    }
}
