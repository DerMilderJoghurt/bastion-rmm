using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Bekannte Schwachstellen der Firmware eines Routers, NAS oder einer Firewall (ab 0.83.0). Verglichen wird mit NVD und CVE.org, so wie bei Programmen.</summary>
public static partial class FirmwareVulns
{
    /// <param name="Severity">4 kritisch, 3 hoch, 2 mittel, 1 niedrig, 0 noch nicht bewertet.</param>
    /// <param name="Fixed">Erste Version ohne die Lücke, null = die Quelle nennt keine.</param>
    public sealed record Found(string Cve, short Severity, float? Score, string? Fixed);

    /// <summary>Hersteller, deren Betriebssysteme die NVD unter „o“ führt und die Bastion vergleichen kann.</summary>
    internal static readonly IReadOnlySet<string> Vendors = new HashSet<string>
        { "mikrotik", "qnap", "synology", "avm", "opnsense", "netgate", "pfsense", "draytek", "fortinet", "sophos", "ui", "ubnt", "zyxel", "tp_link", "lancom_systems", "securepoint" };

    /// <summary>Nur CVE.org nennt bei Fireware jede Reihe mit eigener Grenze, deshalb steht der Hersteller nicht unter <see cref="Vendors"/>.</summary>
    private const string WatchGuard = "watchguard";

    [GeneratedRegex(@"\d+(?:\.\d+)+(?:-\d+)?")] private static partial Regex Dotted();
    [GeneratedRegex(@"(\d+\.\d+(?:\.\d+)?)(?:-(\d+))?(?: Update (\d+))?", RegexOptions.IgnoreCase)] private static partial Regex Dsm();
    [GeneratedRegex(@"\b(Vigor\s?\d{3,4}\w*)", RegexOptions.IgnoreCase)] private static partial Regex Vigor();

    /// <summary>Unter welchen Namen die Quellen die Firmware führen, und ihre Version zum Vergleichen.</summary>
    /// <param name="device">Hersteller, Modell und Beschreibung, so wie das Gerät sie nennt.</param>
    internal static (IReadOnlyList<(string Vendor, string Product)> Names, string Version)? Identify(string device, string version)
    {
        bool Is(string word) => device.Contains(word, StringComparison.OrdinalIgnoreCase) || version.Contains(word, StringComparison.OrdinalIgnoreCase);
        var number = Dotted().Match(version) is { Success: true } m ? m.Value : null;
        if (Is("DSM") || Is("Synology"))
            return Dsm().Match(version) is { Success: true } d ? ([("synology", "diskstation_manager"), ("synology", "diskstation_manager_dsm")], d.Groups[1].Value + (d.Groups[2].Success ? "-" + d.Groups[2].Value + (d.Groups[3].Success ? "-" + d.Groups[3].Value : "") : "")) : null;
        if (number is null) return null;
        if (Is("RouterOS") || Is("MikroTik")) return ([("mikrotik", "routeros")], number);
        // Ohne die vierte Stelle sähe jede Version wie die erste ihrer Reihe aus.
        if (Is("QuTS")) return number.Count(c => c == '.') >= 3 ? ([("qnap", "quts_hero"), ("qnap_systems_inc", "quts_hero")], number) : null;
        if (Is("QNAP") || Is("QTS")) return number.Count(c => c == '.') >= 3 ? ([("qnap", "qts"), ("qnap_systems_inc", "qts")], number) : null;
        if (Is("OPNsense")) return ([("opnsense", "opnsense")], number);
        if (Is("pfSense")) return ([("netgate", "pfsense"), ("netgate", "pfsense_plus"), ("pfsense", "pfsense")], number);
        if (Is("FRITZ!")) return ([("avm", "fritz_os")], number);
        if (Is("WatchGuard") || Is("Fireware")) return ([(WatchGuard, "fireware_os")], number);
        if (Is("FortiGate") || Is("FortiOS")) return ([("fortinet", "fortios")], number);
        if (Vigor().Match(device) is { Success: true } v) { var model = VulnNames.Key(v.Value.Replace(" ", "", StringComparison.Ordinal)); return ([("draytek", model + "_firmware"), ("draytek", model)], number); }
        return null;
    }

    /// <summary>
    /// Ältere Fireboxen bekommen Updates in einer eigenen Reihe, etwa 12.5.13 für T15 und T35, während für alle anderen erst 12.11.4 hilft. Beide Angaben stehen nebeneinander,
    /// und nach der zweiten wäre 12.5.13 noch betroffen. Nennt die Quelle für die eigene Reihe eine Version, die drauf ist, ist die Lücke zu.
    /// </summary>
    internal static bool FixedInTrain(IEnumerable<VulnMatcher.Range> ranges, string version)
    {
        static string Train(string v) => string.Join('.', v.Split('.').Take(2));
        return ranges.Any(r => r is { To: { } to, ToInclusive: false } && Train(to) == Train(version) && VersionOrder.Compare(VersionOrder.General, version, to) >= 0);
    }

    /// <returns>null = Bastion kennt die Firmware nicht oder hat noch keine Daten dazu.</returns>
    public static async Task<IReadOnlyList<Found>?> FindAsync(BastionDbContext db, string device, string version, CancellationToken ct)
    {
        if (Identify(device, version) is not { } known) return null;
        var feeds = await db.VulnFeeds.AsNoTracking().Where(f => f.FetchedUtc != null).ToDictionaryAsync(f => f.Key, f => f.Id, ct);
        var ids = VulnMatcher.General.Where(feeds.ContainsKey).Select(k => feeds[k]).ToArray();
        if (ids.Length == 0) return null;
        var products = known.Names.Select(n => n.Product).Distinct().ToArray();
        var rows = await db.VulnRanges.AsNoTracking().Where(r => products.Contains(r.Product) && ids.Contains(r.Feed))
            .Select(r => new VulnMatcher.Range(r.Feed, r.Cve, r.Vendor, r.Product, r.From, r.FromExclusive, r.To, r.ToInclusive, r.Note, 0, null, null)).ToListAsync(ct);
        if (known.Names[0].Vendor == WatchGuard) rows = [.. rows.GroupBy(r => r.Cve).Where(g => !FixedInTrain(g, known.Version)).SelectMany(g => g)];
        var target = new VulnMatcher.Target("firmware", device, device, version, null, "os", null, null, known.Version, "", null, [.. known.Names.Select(n => new KnownPrograms.Candidate(n.Vendor, n.Product))], true, 0);
        if (VulnMatcher.Match(target, rows.ToLookup(r => r.Product), VulnMatcher.Trust(feeds)) is not { } hit) return [];
        var cves = hit.Ranges.Select(r => r.Cve).ToArray();
        var scores = await db.VulnCves.AsNoTracking().Where(c => cves.Contains(c.Id)).Select(c => new { c.Id, c.Severity, c.Score }).ToDictionaryAsync(c => c.Id, ct);
        return [.. hit.Ranges.Select(r => new Found(CveId.Text(r.Cve), scores.GetValueOrDefault(r.Cve)?.Severity ?? 0, scores.GetValueOrDefault(r.Cve)?.Score, r.ToInclusive ? null : r.To))
            .OrderByDescending(f => f.Score ?? 0).ThenByDescending(f => f.Cve, StringComparer.Ordinal)];
    }
}
