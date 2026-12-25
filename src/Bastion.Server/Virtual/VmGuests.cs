using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Virtual;

/// <summary>VM oder Container, wie ein Host sie meldet.</summary>
/// <param name="Kind">hyperv oder proxmox, zugleich der Reiter der Geräteseite.</param>
/// <param name="Node">Proxmox-Knoten, auf dem der Gast liegt. In einem Cluster nennt jeder Knoten alle Gäste.</param>
public sealed record HostGuest(Guid HostId, string Host, DateTimeOffset At, string Kind, string Id, string Name, string? Node, bool Running, string? MachineId, IReadOnlyList<string> Macs)
{
    public bool IsContainer => Id.StartsWith("lxc/", StringComparison.Ordinal);

    /// <summary>Derselbe Gast, auch wenn ihn mehrere Hosts melden: nach einem Umzug, als Replikat oder im Cluster.</summary>
    public string Key => Kind == VmGuests.HyperV ? $"{Kind}|{Id}"
        : $"{Kind}|{Id}|{(MachineId is not null || Macs.Count > 0 ? $"{MachineId}|{string.Join(',', Macs.Order(StringComparer.Ordinal))}" : $"{Node}|{Name}")}";
}

/// <summary>Ein Gast mit dem Host, bei dem man ihn öffnet.</summary>
public sealed record GuestGroup(HostGuest Best, IReadOnlyList<HostGuest> All)
{
    public bool OnHost(Guid host) => All.Any(g => g.HostId == host);
}

/// <summary>Woran ein Gerät seine VM erkennt.</summary>
public sealed record GuestDevice(Guid Id, string Name, string? MachineId, IReadOnlyList<string> Macs);

/// <summary>Auswahl von Hand; leere Art = keine Verknüpfung.</summary>
public sealed record GuestChoice(Guid DeviceId, Guid? HostId, string Kind, string GuestId, string GuestName);

/// <summary>Findet zu jedem Gerät die VM auf dem Host (ab 0.76.1), nur bei eindeutigen Treffern.</summary>
public static class VmGuests
{
    public const string HyperV = "hyperv", Proxmox = "proxmox";

    /// <summary>MAC-Adresse nur aus Hexziffern, damit die Schreibweisen von Windows, Linux, Hyper-V und Proxmox zusammenpassen. Leere Adressen fallen weg.</summary>
    internal static string? Mac(string? text)
    {
        var hex = new string((text ?? "").Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        return hex.Length == 12 && hex != "000000000000" && hex != "FFFFFFFFFFFF" ? hex : null;
    }

    internal static string? Machine(string? text) => Guid.TryParse(text, out var id) && id != Guid.Empty ? id.ToString() : null;

    internal static List<string> Macs(IEnumerable<string?> all) => all.Select(Mac).OfType<string>().Distinct().Take(32).ToList();

    /// <summary>Gäste aus dem gespeicherten Stand eines Hosts: Liste und Einzelheiten.</summary>
    internal static List<HostGuest> Read(Guid host, string hostName, DateTimeOffset at, string kind, string? list, string? details)
    {
        if (kind == HyperV)
        {
            var known = Json<Dictionary<string, VmDetailDto>>(details) ?? [];
            return (Json<List<VmDto>>(list) ?? known.Values.Select(d => d.Vm).ToList())
                .Select(v => new HostGuest(host, hostName, at, kind, v.Id, v.Name, null, v.State.Equals("running", StringComparison.OrdinalIgnoreCase), Machine(v.Id), Macs(known.GetValueOrDefault(v.Id)?.Network?.Select(n => n.Mac) ?? []))).ToList();
        }
        var more = Json<Dictionary<string, PveDetailDto>>(details) ?? [];
        return (Json<List<PveGuestDto>>(list) ?? []).Where(g => !g.Template)
            .Select(g => new HostGuest(host, hostName, at, kind, g.Id, g.Name, g.Node, g.Status == "running", Machine(more.GetValueOrDefault(g.Id)?.Uuid), Macs(more.GetValueOrDefault(g.Id)?.Network?.Select(n => n.Mac) ?? []))).ToList();
    }

    internal static HashSet<string> Ids(string kind, string list)
        => [.. kind == AgentActions.HyperVList ? (Json<List<VmDto>>(list) ?? []).Select(v => v.Id) : (Json<List<PveGuestDto>>(list) ?? []).Select(g => g.Id)];

    /// <summary>Fasst gleiche Gäste zusammen. Geöffnet wird der Host, auf dem der Gast liegt, sonst der mit dem neuesten Stand.</summary>
    internal static List<GuestGroup> Group(IEnumerable<HostGuest> guests)
        => guests.GroupBy(g => g.Key).Select(g => new GuestGroup(
                g.OrderByDescending(x => x.Kind == Proxmox && ShortName(x.Host).Equals(x.Node, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(x => x.Kind == HyperV && x.Running).ThenByDescending(x => x.At).First(), g.ToList()))
            .OrderBy(g => g.Best.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static string ShortName(string host) => host.Split('.')[0];

    /// <summary>Ordnet Geräte und Gäste einander zu. Die Auswahl von Hand geht vor, sonst zählt die MAC-Adresse und bei mehreren oder keinem Treffer die Kennung der Maschine.</summary>
    internal static Dictionary<Guid, GuestGroup> Match(IReadOnlyList<GuestGroup> groups, IReadOnlyList<GuestDevice> devices, IReadOnlyList<GuestChoice> choices)
    {
        var result = new Dictionary<Guid, GuestGroup>();
        var chosen = choices.ToDictionary(c => c.DeviceId);
        foreach (var c in choices.Where(c => c.Kind.Length > 0))
            if (Find(groups, c) is { } group) result[c.DeviceId] = group;
        var taken = result.Values.Select(g => g.Best.Key).ToHashSet();
        var byMac = groups.SelectMany(g => g.All.SelectMany(x => x.Macs).Distinct().Select(m => (Mac: m, Group: g))).ToLookup(x => x.Mac, x => x.Group);
        var byMachine = groups.SelectMany(g => g.All.Select(x => x.MachineId).OfType<string>().Distinct().Select(m => (Id: m, Group: g))).ToLookup(x => x.Id, x => x.Group);
        var found = new List<(Guid Device, GuestGroup Group)>();
        foreach (var d in devices.Where(d => !chosen.ContainsKey(d.Id)))
        {
            // Ein Host steht nicht in der eigenen Liste, auch wenn er selbst eine VM ist.
            var mac = d.Macs.SelectMany(m => byMac[m]).Where(g => !g.OnHost(d.Id)).DistinctBy(g => g.Best.Key).ToList();
            var machine = d.MachineId is null ? [] : byMachine[d.MachineId].Where(g => !g.OnHost(d.Id)).DistinctBy(g => g.Best.Key).ToList();
            var hits = mac.Count switch { 1 => mac, 0 => machine, _ => mac.IntersectBy(machine.Select(g => g.Best.Key), g => g.Best.Key).ToList() };
            if (hits is [var only]) found.Add((d.Id, only));
        }
        // Zwei Geräte an derselben VM, etwa ein alter Eintrag nach einer Neuinstallation: Dann entscheidet die Auswahl von Hand.
        foreach (var g in found.GroupBy(f => f.Group.Best.Key).Where(g => g.Count() == 1 && !taken.Contains(g.Key))) result[g.First().Device] = g.First().Group;
        return result;
    }

    internal static GuestGroup? Find(IReadOnlyList<GuestGroup> groups, GuestChoice c)
    {
        var same = groups.Where(g => g.Best.Kind == c.Kind && g.Best.Id == c.GuestId).ToList();
        if (same.FirstOrDefault(g => c.HostId is { } host && g.OnHost(host)) is { } there) return there;
        var named = same.Where(g => c.Kind == HyperV || g.Best.Name == c.GuestName).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    private static T? Json<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }
}
