using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Server.Snmp;

namespace Bastion.Server.Checks.Server;

/// <summary>Was eine WatchGuard Firebox über SNMP nennt (ab 0.109.0). Alles steht unter 1.3.6.1.4.1.3097, die MIBs dazu gibt es nur beim Hersteller.</summary>
public static partial class WatchGuardFacts
{
    private const string Root = "1.3.6.1.4.1.3097", Info = Root + ".6.1", System = Root + ".6.3", Tunnel = Root + ".6.5.1.2.1", Cluster = Root + ".6.6", Pair = Root + ".5.1.1.2.1";

    public static bool Is(SnmpReading r) => r.Text(System + ".1.0") is not null || r.Text(System + ".80.0") is not null;

    /// <param name="Build">null = die Firebox nennt keinen.</param>
    public sealed record FirewareFact(string Number, string? Build);
    /// <summary>Die Firebox hat zwei Systeme, „sysa“ läuft und „sysb“ ist das für die Wiederherstellung: <c>&lt;sysa:2026.5.2.B755029&gt;  &lt;sysb:2025.1.1.B723057&gt;</c></summary>
    public static FirewareFact? Version(SnmpReading r) => r.Text(System + ".1.0") is { } text && (Running().Match(text) is { Success: true } a ? a : Plain().Match(text)) is { Success: true } m
        ? new(m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : null) : null;
    [GeneratedRegex(@"<\s*sysa\s*:\s*(\d+(?:\.\d+)+)(?:\.B(\d+))?", RegexOptions.IgnoreCase)] private static partial Regex Running();
    [GeneratedRegex(@"(\d+(?:\.\d+)+)(?:\.B(\d+))?", RegexOptions.IgnoreCase)] private static partial Regex Plain();

    /// <summary>„Firebox T45“. Als Beschreibung nennt sie nur ihr Modell.</summary>
    public static string Model(SnmpReading r)
    {
        var name = r.Text("1.3.6.1.2.1.1.1.0")?.Trim() ?? "";
        if (name.StartsWith("WatchGuard ", StringComparison.OrdinalIgnoreCase)) name = name[11..].Trim();
        return name.Length is 0 or > 80 ? "Firebox" : name.Contains("Fire", StringComparison.OrdinalIgnoreCase) || name.Contains("XTM", StringComparison.OrdinalIgnoreCase) ? name : "Firebox " + name;
    }

    /// <summary>Mittel der letzten fünf Minuten, die Firebox nennt es in Hundertstel Prozent.</summary>
    public static double? Cpu(SnmpReading r) => (r.Number(System + ".78.0") ?? r.Number(System + ".77.0")) is >= 0 and <= 10_000 and var load ? load / 100 : SnmpFacts.Cpu(r);
    public static double? Connections(SnmpReading r) => r.Number(System + ".80.0") is >= 0 and var n ? n : null;

    /// <param name="Ends">null = die Firebox nennt kein Datum.</param>
    /// <param name="Gone">Sie nennt sie selbst abgelaufen.</param>
    public sealed record LicenceFact(string Name, DateTimeOffset? Ends, bool Gone);
    /// <summary>Lizenzen aus dem Feature Key: <c>&lt;feature key&gt;(SUPPORT: Mon, Nov 20 2028 11:59:59 PM)</c>. Die meisten Fireboxen nennen dort nur den Support.</summary>
    public static IReadOnlyList<LicenceFact> Licences(SnmpReading r, TimeZoneInfo zone)
    {
        var offset = Offset(r);
        return [.. Licence().Matches(r.Text(Info + ".5.0") ?? "").Select(m => new LicenceFact(Title(m.Groups[1].Value.Trim()), Date(m.Groups[2], offset, zone), m.Groups[3].Success)).Where(l => l.Gone || l.Ends is not null).DistinctBy(l => l.Name).Take(30)];
    }
    [GeneratedRegex(@"([A-Za-z][\w .\-/]{0,60}?)\s*:\s*(?:(" + When + @")|(expired))", RegexOptions.IgnoreCase)] private static partial Regex Licence();
    private static string Title(string key) => key.ToUpperInvariant() switch { "SUPPORT" => "Support", "LIVESECURITY" => "LiveSecurity", _ => key };

    /// <param name="At">Stand der Signaturen.</param>
    public sealed record SignatureFact(string Name, string Version, DateTimeOffset At);
    /// <summary><c>&lt;ips_version:18.454&gt;(Wed, Dec 23 2026 06:39:06 PM)</c></summary>
    public static IReadOnlyList<SignatureFact> Signatures(SnmpReading r, TimeZoneInfo zone)
    {
        var offset = Offset(r);
        return [.. new[] { ".3.0", ".4.0" }.Select(o => Signature().Match(r.Text(Info + o) ?? "")).Where(m => m.Success)
            .Select(m => (Name: m.Groups[1].Value.ToUpperInvariant() switch { "GAV" => "Gateway AntiVirus", "IPS" => "Intrusion Prevention", var other => other }, Version: m.Groups[2].Value.Trim(), At: Date(m.Groups[3], offset, zone)))
            .Where(s => s.At is not null).Select(s => new SignatureFact(s.Name, s.Version, s.At!.Value))];
    }
    [GeneratedRegex(@"<\s*(\w+?)_version\s*:\s*([^>]*)>\s*\(\s*(" + When + ")", RegexOptions.IgnoreCase)] private static partial Regex Signature();

    // ---- Zeiten ----
    private const string When = @"[A-Za-z]{3},? +[A-Za-z]{3} +\d{1,2},? +\d{4} +\d{1,2}:\d{2}:\d{2}(?: *[AP]M)?";
    private static DateTimeOffset? Date(Group text, TimeSpan? offset, TimeZoneInfo zone)
        => text.Success && DateTime.TryParseExact(Spaces().Replace(text.Value.Replace(",", "", StringComparison.Ordinal), " "), ["ddd MMM d yyyy h:mm:ss tt", "ddd MMM d yyyy H:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? new(at, offset ?? zone.GetUtcOffset(at)) : null;
    [GeneratedRegex(" +")] private static partial Regex Spaces();
    /// <summary>Die Texte nennen keine Zeitzone, wohl aber die Uhr der Firebox.</summary>
    private static TimeSpan? Offset(SnmpReading r) => Clock(r.Text(Info + ".1.0"))?.Offset;

    /// <summary>DateAndTime mit Zeitzone, ohne sie wäre die Uhrzeit nur geraten.</summary>
    private static DateTimeOffset? Clock(string? value)
    {
        if (value is null || SnmpFacts.Bytes(value) is not { Length: >= 11 } b || b[8] is not ((byte)'+' or (byte)'-') || b[9] > 13 || b[10] > 59) return null;
        try { return new(b[0] << 8 | b[1], b[2], b[3], b[4], b[5], Math.Min((int)b[6], 59), new TimeSpan(b[9], b[10], 0) * (b[8] == '-' ? -1 : 1)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    // ---- VPN ----
    /// <param name="Peer">Adresse der Gegenstelle. Einen Namen nennt die Firebox nicht.</param>
    /// <param name="Since">Seit wann der jetzige Schlüssel gilt, also höchstens so lange, wie der Tunnel schon steht.</param>
    public sealed record TunnelFact(string Peer, DateTimeOffset? Since, long Received, long Sent);
    /// <summary>Bestehende IPsec-Tunnel, je Gegenstelle einer. Ein getrennter steht nicht in der Liste.</summary>
    public static IReadOnlyList<TunnelFact> Tunnels(SnmpReading r)
    {
        var (since, peers) = (r.Column(Tunnel + ".6"), r.Column(Pair + ".3"));
        var (received, sent) = (r.NumbersOf(Pair + ".6"), r.NumbersOf(Pair + ".7"));
        long Sum(IReadOnlyDictionary<string, double> from, string peer) => (long)(peers.Where(p => p.Value.Trim() == peer).Sum(p => from.GetValueOrDefault(p.Key)) * 1024);
        return [.. r.Column(Tunnel + ".3").Select(t => (Row: t.Key, Peer: t.Value.Trim())).Concat(peers.Select(p => (Row: "", Peer: p.Value.Trim()))).Where(t => t.Peer is not ("" or "0.0.0.0"))
            .GroupBy(t => t.Peer).Select(g => new TunnelFact(g.Key, g.Where(t => t.Row.Length > 0).Select(t => Clock(since.GetValueOrDefault(t.Row))).Min(), Sum(received, g.Key), Sum(sent, g.Key))).OrderBy(t => t.Peer, StringComparer.Ordinal)];
    }

    // ---- FireCluster ----
    /// <param name="Id">Seriennummer, null = das Mitglied fehlt.</param>
    /// <param name="Role">0 aus, 1 arbeitet mit, 2 Ersatz, 3 führt, 4 wartet, 5 Reserve.</param>
    /// <param name="Health">100 = gesund.</param>
    /// <param name="Ports">Zustand der überwachten Anschlüsse, 100 = alle verbunden.</param>
    public sealed record MemberFact(int Number, string? Id, int Role, int? Health, int? Ports)
    {
        public bool Leads => Role == 3;
        public string Does => Role switch { 1 or 3 => "aktiv", 2 or 5 => "Reserve", 4 => "wartet", _ => "nicht aktiv" };
    }
    /// <summary>Mitglieder eines FireCluster, leer = die Firebox gehört zu keinem.</summary>
    public static IReadOnlyList<MemberFact> Members(SnmpReading r)
    {
        if (r.Number(Cluster + ".1.0") != 1) return [];
        MemberFact Member(int number, int from) => new(number, r.Text($"{Cluster}.{from}.0")?.Trim() is { Length: > 0 } id && !id.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? id : null,
            (int)(r.Number($"{Cluster}.{from + 1}.0") ?? 0), (int?)r.Number($"{Cluster}.{from + 2}.0"), (int?)r.Number($"{Cluster}.{from + 4}.0"));
        return [Member(1, 2), Member(2, 8)];
    }
}

/// <summary>Merkt sich die Gegenstellen einer Firebox, denn die nennt nur Tunnel, die gerade stehen.</summary>
public sealed class WatchGuardPeers
{
    /// <summary>So lange muss eine Gegenstelle am Stück verbunden sein, bis Bastion sie kennt. Notebooks mit Mobile VPN schaffen das nicht.</summary>
    private static readonly TimeSpan Learns = TimeSpan.FromDays(1), Gap = TimeSpan.FromMinutes(20), Forgets = TimeSpan.FromDays(30);
    private const int Most = 1000;

    public sealed class Peer { public DateTimeOffset Since { get; set; } public DateTimeOffset Last { get; set; } public bool Known { get; set; } }
    public Dictionary<string, Peer> All { get; set; } = [];

    public void Note(IReadOnlyList<WatchGuardFacts.TunnelFact> tunnels, DateTimeOffset at, ILogger logger, Guid device)
    {
        foreach (var t in tunnels.Take(Most))
        {
            if (!All.TryGetValue(t.Peer, out var p)) All[t.Peer] = p = new() { Since = t.Since < at ? t.Since.Value : at, Last = at };
            // Beim Wechsel des Schlüssels fehlt ein Tunnel kurz.
            if (at - p.Last > Gap) p.Since = t.Since > p.Last && t.Since < at ? t.Since.Value : at;
            if (at > p.Last) p.Last = at;
            if (p.Known || at - p.Since < Learns) continue;
            p.Known = true;
            logger.LogInformation("WatchGuard {Device}: Gegenstelle {Peer} gemerkt, sie ist seit einem Tag verbunden", device, t.Peer);
        }
        foreach (var (ip, p) in All.Where(p => at - p.Value.Last > (p.Value.Known ? Forgets : TimeSpan.FromHours(1))).ToList())
        {
            All.Remove(ip);
            if (p.Known) logger.LogInformation("WatchGuard {Device}: Gegenstelle {Peer} vergessen, sie war 30 Tage nicht verbunden", device, ip);
        }
    }

    /// <summary>Gegenstellen, die verbunden sein sollten und es nicht sind.</summary>
    /// <param name="only">Nur diese, leer = alle, die Bastion kennt.</param>
    public IReadOnlyList<(string Peer, DateTimeOffset? Last)> Lost(IReadOnlyList<WatchGuardFacts.TunnelFact> tunnels, IReadOnlyList<string> only)
        => [.. (only.Count > 0 ? only : All.Where(p => p.Value.Known).Select(p => p.Key)).Distinct().Where(ip => !tunnels.Any(t => t.Peer == ip)).Order(StringComparer.Ordinal).Select(ip => (ip, All.GetValueOrDefault(ip)?.Last))];
}
