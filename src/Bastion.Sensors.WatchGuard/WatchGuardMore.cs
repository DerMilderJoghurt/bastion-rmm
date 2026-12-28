using System.Net;
using System.Net.Sockets;

namespace Bastion.Sensors.WatchGuard;

/// <summary>Durchsatz, Richtlinien, DHCP, PPPoE und Zähler der Tunnel (ab 1.1.0 des Sensors). Gelesen an einer Firebox mit Fireware 2026.5.2, nur PPPoE steht allein in der Beschreibung des Herstellers.</summary>
internal static class WatchGuardMore
{
    private const string Root = "1.3.6.1.4.1.3097", System = Root + ".6.3", Policy = Root + ".4.2.2.1", Tunnel = Root + ".6.5.1.2.1", Dhcp = Root + ".6.2.1", Pppoe = Root + ".6.2.3";

    /// <summary>Bytes seit dem Start der Firebox.</summary>
    public static (double? Received, double? Sent) Traffic(ISnmpValues r) => (r.Number(System + ".9.0"), r.Number(System + ".8.0"));

    /// <param name="Active">Verbindungen, die gerade offen sind.</param>
    /// <param name="Discarded">Verworfene Pakete seit dem Start.</param>
    public sealed record PolicyFact(string Name, double Bytes, double Active, double Discarded);
    public static IReadOnlyList<PolicyFact> Policies(ISnmpValues r)
    {
        var (bytes, active, discarded) = (r.NumbersOf(Policy + ".3"), r.NumbersOf(Policy + ".18"), r.NumbersOf(Policy + ".14"));
        return [.. r.Column(Policy + ".2").Select(p => (p.Key, Name: Report.Clean(p.Value))).Where(p => p.Name.Length > 0).GroupBy(p => p.Name.Length > 80 ? p.Name[..80] : p.Name)
            .Select(g => new PolicyFact(g.Key, g.Sum(p => bytes.GetValueOrDefault(p.Key)), g.Sum(p => active.GetValueOrDefault(p.Key)), g.Sum(p => discarded.GetValueOrDefault(p.Key)))).Take(500)];
    }

    /// <summary>Ein Schlüssel eines Tunnels. Beim Wechsel zählt die Firebox von vorn, deshalb gehört sein Beginn dazu.</summary>
    public sealed record KeyFact(string Peer, string Start, double Received, double Sent, double Errors);
    public static IReadOnlyList<KeyFact> Keys(ISnmpValues r)
    {
        var (starts, received, sent) = (r.Column(Tunnel + ".6"), r.NumbersOf(Tunnel + ".28"), r.NumbersOf(Tunnel + ".29"));
        // 32 bis 35 sind Fehler beim Empfangen, 36 bis 39 beim Senden.
        var errors = Enumerable.Range(32, 8).Select(i => r.NumbersOf($"{Tunnel}.{i}")).ToList();
        return [.. r.Column(Tunnel + ".3").Where(t => t.Value.Trim() is not ("" or "0.0.0.0")).Take(1000).GroupBy(t => (Peer: t.Value.Trim(), Start: starts.GetValueOrDefault(t.Key) ?? ""))
            .Select(g => new KeyFact(g.Key.Peer, g.Key.Start, 1024 * g.Sum(t => received.GetValueOrDefault(t.Key)), 1024 * g.Sum(t => sent.GetValueOrDefault(t.Key)), g.Sum(t => errors.Sum(e => e.GetValueOrDefault(t.Key)))))];
    }

    /// <param name="Relay">Die Firebox leitet Anfragen an diesen Server weiter.</param>
    /// <param name="Size">Adressen im Bereich, 0 = unbekannt.</param>
    /// <param name="Lease">So lange gilt eine Adresse, in Sekunden.</param>
    public sealed record DhcpFact(string? Relay, string From, string To, long Size, int Used, double Lease);
    /// <summary>null = kein DHCP an der Firebox.</summary>
    public static DhcpFact? Addresses(ISnmpValues r)
    {
        var mode = r.Number(Dhcp + ".1.0");
        if (mode == 2) return new(r.Text(Dhcp + ".7.0")?.Trim() ?? "", "", "", 0, 0, 0);
        if (mode != 1) return null;
        var (from, to) = (r.Text(Dhcp + ".2.0")?.Trim() ?? "", r.Text(Dhcp + ".3.0")?.Trim() ?? "");
        var (first, last) = (Number(from), Number(to));
        var size = first is { } a && last is { } b && a > 0 && b >= a ? b - a + 1 : 0;
        var leases = r.Column(Dhcp + ".6.1.2").Values.Select(v => v.Trim()).Distinct().ToList();
        // Mit mehreren Netzen nennt die Firebox nur einen Bereich, vergibt aber in allen.
        var used = leases.Count > 0 && size > 0 ? leases.Count(l => Number(l) is { } ip && ip >= first && ip <= last) : (int)(r.Number(Dhcp + ".5.0") ?? leases.Count);
        return new(null, from, to, size, used, (r.Number(Dhcp + ".4.0") ?? 0) / 100);
    }
    private static long? Number(string ip) => IPAddress.TryParse(ip, out var a) && a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is var b ? (long)b[0] << 24 | (long)b[1] << 16 | (long)b[2] << 8 | b[3] : null;

    /// <param name="Ip">null = keine Adresse bekommen, also getrennt.</param>
    /// <param name="Seconds">Dauer der Verbindung.</param>
    public sealed record PppoeFact(string? Ip, bool Trying, double Seconds);
    /// <summary>null = PPPoE ist nicht eingerichtet.</summary>
    public static PppoeFact? Dial(ISnmpValues r) => r.Number(Pppoe + ".1.0") == 1
        ? new(r.Text(Pppoe + ".3.0")?.Trim() is { Length: > 0 } ip and not "0.0.0.0" ? ip : null, r.Number(Pppoe + ".2.0") is >= 1 and < 5, (r.Number(Pppoe + ".9.0") ?? 0) / 100) : null;
}
