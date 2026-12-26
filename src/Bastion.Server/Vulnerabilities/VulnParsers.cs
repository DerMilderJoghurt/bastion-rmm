using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Liest die Formate der Datenquellen und behält nur, was für den Abgleich nötig ist.</summary>
internal static partial class VulnParsers
{
    private const int MaxText = 700, MaxVersion = 80, MaxRanges = 400;

    private static string? Str(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static IEnumerable<JsonElement> Arr(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    private static JsonElement Obj(this JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    private static DateTimeOffset? Date(string? s)
        => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) && d.Year is > 1980 and < 2200 ? d : null;
    private static string? English(IEnumerable<JsonElement> list)
        => VulnNames.Clip(Spaces().Replace(list.FirstOrDefault(d => d.Str("lang")?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true).Str("value") ?? "", " ").Trim() is { Length: > 0 } t ? t : null, MaxText);

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    private static (float Score, string? Vector)? Cvss(JsonElement data)
        => data.ValueKind == JsonValueKind.Object && data.TryGetProperty("baseScore", out var s) && s.TryGetSingle(out var score) && score is >= 0 and <= 10 ? (score, VulnNames.Clip(data.Str("vectorString"), 300)) : null;

    // ---- NVD ----
    public static IEnumerable<VulnItem> Nvd(Stream json)
    {
        foreach (var item in new JsonItems(json).List("vulnerabilities"))
        {
            using var doc = JsonDocument.Parse(item);
            if (NvdItem(doc.RootElement.Obj("cve")) is { } row) yield return row;
        }
    }

    private static readonly string[] NvdMetrics = ["cvssMetricV31", "cvssMetricV30", "cvssMetricV40", "cvssMetricV2"];

    internal static VulnItem? NvdItem(JsonElement cve)
    {
        if (CveId.Parse(cve.Str("id")) is not { } id) return null;
        if (cve.Str("vulnStatus") == "Rejected") return new VulnItem(new CveRow(id, null, null, null, null, null, 0), [], Withdrawn: true);
        (float Score, string? Vector)? best = null;
        short rank = 0;
        foreach (var primary in new[] { true, false })
            foreach (var name in NvdMetrics)
                foreach (var m in cve.Obj("metrics").Arr(name))
                    if (best is null && m.Str("type") == "Primary" == primary && Cvss(m.Obj("cvssData")) is { } c) (best, rank) = (c, (short)(primary ? 3 : 2));
        var ranges = new List<RangeRow>();
        foreach (var config in cve.Arr("configurations"))
        {
            // „läuft auf Windows“ steht als eigener, nicht betroffener Eintrag daneben.
            short around = 0;
            var other = false;
            foreach (var match in config.Arr("nodes").SelectMany(n => n.Arr("cpeMatch")))
                if (match.Obj("vulnerable").ValueKind == JsonValueKind.False && Cpe(match.Str("criteria")) is { Part: "o" } os)
                {
                    if (Platform(os.Product) is var p and not 0) around |= p; else other = true;
                }
            var needs = Needs(config);
            foreach (var match in config.Arr("nodes").SelectMany(n => n.Arr("cpeMatch")))
                if (match.Obj("vulnerable").ValueKind == JsonValueKind.True && Cpe(match.Str("criteria")) is { } cpe && NvdRange(id, cpe, match, other ? (short)(around | VulnNames.Other) : around) is { } found
                    // Nur auf diese Systeme beschränkt ist schon Platforms, die Windows-Builds brauchen nichts weiter.
                    && (found.Vendor.Length > 0 ? found with { Needs = needs } : found) is var range && ranges.Count < MaxRanges && !ranges.Contains(range)) ranges.Add(range);
        }
        ChromeOnly(English(cve.Arr("descriptions")), ranges);
        return new VulnItem(new CveRow(id, best?.Score, best?.Vector, English(cve.Arr("descriptions")), Date(cve.Str("published")), Date(cve.Str("lastModified")), rank), ranges);
    }

    /// <summary>
    /// Was außer dem betroffenen Programm da sein muss: „Plugin X zusammen mit Programm Y“. Mehrere Blöcke mit AND müssen alle zutreffen, in einem Block genügt ein Eintrag.
    /// Reine Betriebssystem-Blöcke stehen schon in Platforms.
    /// </summary>
    private static string? Needs(JsonElement config)
    {
        if (config.Str("operator") != "AND") return null;
        var groups = new List<IReadOnlyList<VulnNeed>>();
        foreach (var node in config.Arr("nodes"))
        {
            var matches = node.Arr("cpeMatch").ToList();
            // Verneinte und verschachtelte Blöcke kommen praktisch nicht vor. Dann bleibt es beim normalen Fund.
            if (matches.Count == 0 || node.Obj("negate").ValueKind == JsonValueKind.True || node.Str("operator") == "AND" || matches.Any(m => m.Obj("vulnerable").ValueKind != JsonValueKind.False)) continue;
            var group = new List<VulnNeed>();
            foreach (var match in matches)
            {
                if (Cpe(match.Str("criteria")) is not { } cpe) continue;
                if (cpe.Part == "o") { group.Add(new("o", "", Platform(cpe.Product).ToString(CultureInfo.InvariantCulture))); continue; }
                string? from = Version(match.Str("versionStartIncluding")), after = Version(match.Str("versionStartExcluding")), to = Version(match.Str("versionEndExcluding")), last = Version(match.Str("versionEndIncluding"));
                if (from is null && after is null && to is null && last is null && cpe is { Part: "a", Version: not ("*" or "-"), Update: "*" or "-" } && Version(cpe.Version) is { } exact) (from, last) = (exact, exact);
                group.Add(new(cpe.Part, cpe.Vendor, cpe.Product, from ?? after, from is null && after is not null, to ?? last, to is null && last is not null));
            }
            if (group.Count > 0 && group.Any(n => n.Part != "o")) groups.Add(group);
        }
        return VulnNeeds.Write(groups);
    }

    [GeneratedRegex(@"^Microsoft (?:Office )?(Visio|Project)\b")] private static partial Regex OfficeExtra();

    [GeneratedRegex(@"Google Chrome (?:on )+((?:(?:Windows|Mac|macOS|Linux|Android|iOS|ChromeOS|Chrome ?OS)(?:, and |, | and | or )?)+)", RegexOptions.IgnoreCase)] private static partial Regex ChromeOn();

    /// <summary>Bei Chrome steht nur im Text, dass eine Lücke bloß ein System betrifft: „in Google Chrome on Android prior to …“.</summary>
    private static void ChromeOnly(string? text, List<RangeRow> ranges)
    {
        if (text is null || ChromeOn().Match(text) is not { Success: true } match) return;
        short platforms = 0;
        foreach (var word in match.Groups[1].Value.Split([", and ", ", ", " and ", " or ", " "], StringSplitOptions.RemoveEmptyEntries)) platforms |= Platform(word) is var p and not 0 ? p : VulnNames.Other;
        for (var i = 0; i < ranges.Count; i++) if (ranges[i] is { Vendor: "google", Product: "chrome" }) ranges[i] = ranges[i] with { Platforms = platforms };
    }

    private sealed record CpeName(string Part, string Vendor, string Product, string Version, string Update, string Edition, string Target);

    [GeneratedRegex(@"(?<!\\):")] private static partial Regex CpeSplit();

    private static CpeName? Cpe(string? text)
    {
        if (text is null) return null;
        var p = CpeSplit().Split(text);
        return p.Length < 13 ? null : new CpeName(p[2], VulnNames.Key(p[3]), VulnNames.Key(p[4]), p[5].Replace("\\", ""), p[6].Replace("\\", ""), p[9], p[10]);
    }

    private static short Platform(string? name)
    {
        var n = (name ?? "").ToLowerInvariant();
        return n.Contains("windows") ? VulnNames.Windows : n.StartsWith("mac") || n.Contains("macos") || n.Contains("os x") ? VulnNames.Mac : n.Contains("linux") || n.Contains("debian") || n.Contains("ubuntu") ? VulnNames.Linux
            : n.Contains("android") || n.Contains("iphone") || n.Contains("ipad") || n == "ios" || n.StartsWith("ios ") || n.Contains("chrome_os") || n.Contains("chromeos") || n.Contains("watchos") || n.Contains("tvos") ? VulnNames.Other : (short)0;
    }

    /// <summary>Erweiterungen für Webseiten und Baukästen sind über installierte Programme nicht zu finden und machten sonst einen großen Teil der Daten aus.</summary>
    private static bool Addon(string target) => target is "wordpress" or "joomla\\!" or "joomla" or "drupal" or "jenkins" or "node.js" or "typo3" or "magento" or "prestashop" or "maven" or "python" or "ruby" or "go" or "rust";

    private static RangeRow? NvdRange(long id, CpeName cpe, JsonElement match, short around)
    {
        if (cpe.Part == "h" || Addon(cpe.Target)) return null;
        string? from = Version(match.Str("versionStartIncluding")), after = Version(match.Str("versionStartExcluding")), to = Version(match.Str("versionEndExcluding")), last = Version(match.Str("versionEndIncluding"));
        var system = cpe.Part == "o";
        var windows = cpe.Vendor == "microsoft" && cpe.Product.StartsWith("windows", StringComparison.Ordinal);
        var firmware = system && FirmwareVulns.Vendors.Contains(cpe.Vendor);
        if (system && !windows && !firmware && cpe.Vendor != "apple") return null;
        if (system && windows)
            return VulnNames.BuildOf(to) is { } build ? new RangeRow(id, "", VulnNames.WindowsBuild(build, cpe.Product.Contains("server")), null, false, to, false) : null;
        if (system && !firmware && cpe.Product is not ("macos" or "mac_os_x")) return null;
        // Ohne Grenzen wäre jede Version betroffen, auch künftige: Das ist fast immer eine unfertige Angabe.
        if (to is null && last is null)
        {
            if (cpe.Version is "*" or "-" || cpe.Update is not ("*" or "-") || Version(cpe.Version) is not { } exact) return null;
            (from, after, last) = (exact, null, exact);
        }
        var target = Platform(cpe.Target);
        var product = cpe.Edition == "esr" ? cpe.Product + "_esr" : cpe.Product;
        return new RangeRow(id, cpe.Vendor, product, from ?? after, from is null && after is not null, to ?? last, to is null, null, target != 0 ? target : around);
    }

    private static string? Version(string? v)
    {
        v = v?.Trim();
        return string.IsNullOrEmpty(v) || v.Length > MaxVersion ? null : v;
    }

    // ---- CVE.org ----
    public static VulnItem? CveOrg(JsonElement root)
    {
        var meta = root.Obj("cveMetadata");
        if (CveId.Parse(meta.Str("cveId")) is not { } id) return null;
        if (meta.Str("state") == "REJECTED") return new VulnItem(new CveRow(id, null, null, null, null, null, 0), [], Withdrawn: true);
        var cna = root.Obj("containers").Obj("cna");
        var best = Metrics(cna);
        short rank = 2;
        if (best is null) (best, rank) = (root.Obj("containers").Arr("adp").Select(Metrics).FirstOrDefault(m => m is not null), 1);
        var ranges = new List<RangeRow>();
        foreach (var affected in cna.Arr("affected"))
        {
            if (ranges.Count >= MaxRanges) break;
            // Den Kernel und Pakete von Baukästen beurteilen die Distributionen bzw. niemand auf dem Gerät.
            if (affected.Str("vendor") is not { } vendor || affected.Str("product") is not { } product || affected.Str("packageName") is not null && affected.Str("collectionURL") is not null) continue;
            if (vendor.Equals("Linux", StringComparison.OrdinalIgnoreCase) || vendor is "n/a" || product is "n/a") continue;
            foreach (var r in OrgRanges(id, vendor, product, affected)) if (!ranges.Contains(r)) ranges.Add(r);
        }
        ChromeOnly(English(cna.Arr("descriptions")), ranges);
        return new VulnItem(new CveRow(id, best?.Score, best?.Vector, English(cna.Arr("descriptions")), Date(meta.Str("datePublished")), Date(meta.Str("dateUpdated")), best is null ? (short)0 : rank), ranges);
    }

    private static (float Score, string? Vector)? Metrics(JsonElement container)
    {
        foreach (var name in new[] { "cvssV3_1", "cvssV4_0", "cvssV3_0", "cvssV2_0" })
            foreach (var m in container.Arr("metrics"))
                if (Cvss(m.Obj(name)) is { } c) return c;
        return null;
    }

    [GeneratedRegex(@"^[vV]?\d[\w.\-+]*$")] private static partial Regex Plain();
    [GeneratedRegex(@"^(<=|>=|<|>|=)?\s*[vV]?(\d[\w.\-+]*)$")] private static partial Regex Bound();
    [GeneratedRegex(@"^[vV]?(\d[\w.\-+]*)\s+(?:to|through|bis|-)\s+[vV]?(\d[\w.\-+]*)$")] private static partial Regex Span();
    [GeneratedRegex(@"\s*\((?:x64|x86|64-bit|32-bit|arm64)\)$", RegexOptions.IgnoreCase)] private static partial Regex Arch();

    [GeneratedRegex(@"^(?:microsoft_)?(?:(asp\.net_core)|\.?net(?:_core)?)_(\d+\.\d+)(?:_runtime|_sdk|_installed_on_(windows|linux|mac_?os))?$")] private static partial Regex DotNet();

    private static List<RangeRow> OrgRanges(long id, string vendorName, string productName, JsonElement affected)
    {
        var result = new List<RangeRow>();
        var (vendor, product) = (VulnNames.Key(vendorName), VulnNames.Key(productName));
        if (product.Length == 0) return result;
        short platforms = 0;
        foreach (var p in affected.Arr("platforms")) if (p.ValueKind == JsonValueKind.String) platforms |= Platform(p.GetString());
        // „.NET 8.0 installed on Windows“ und „ASP.NET Core 9.0“: Die Versionen trennen die Zweige schon, für den Vergleich zählt nur das Produkt.
        string? branchOf = null;
        if (vendor == "microsoft" && DotNet().Match(product) is { Success: true } net)
        {
            branchOf = net.Groups[2].Value;
            product = net.Groups[1].Success ? "asp.net_core" : ".net";
            if (net.Groups[3].Success) platforms |= net.Groups[3].Value switch { "windows" => VulnNames.Windows, "linux" => VulnNames.Linux, _ => VulnNames.Mac };
        }
        var windows = vendor == "microsoft" && product.StartsWith("windows", StringComparison.Ordinal);

        var versions = affected.Arr("versions").Take(300).ToList();
        var open = new List<(string To, bool Inclusive)>(); // beginnt bei 0
        void Add(string? from, bool fromExclusive, string? to, bool inclusive)
        {
            if (to is null || to.Length > MaxVersion || !Plain().IsMatch(to)) return;
            if (windows)
            {
                if (!inclusive && VulnNames.BuildOf(to) is { } build) result.Add(new RangeRow(id, "", VulnNames.WindowsBuild(build, product.Contains("server")), null, false, to, false));
                return;
            }
            // Chrome nennt Anfang und Ende gleich: gemeint ist „alles davor“.
            if (from is null || !Plain().IsMatch(from) || from is "0" or "0.0" or "0.0.0" || !inclusive && VersionOrder.Compare("", from, to) >= 0) open.Add((to, inclusive));
            else result.Add(new RangeRow(id, vendor, product, from, fromExclusive, to, inclusive, null, platforms));
        }

        foreach (var v in versions.Where(v => v.Str("status") == "affected" && v.Str("versionType") is not ("git" or "original_commit_for_fix")))
        {
            var start = Arch().Replace(v.Str("version")?.Trim() ?? "", "");
            if (v.Str("lessThan") is { } less) Add(start, false, Arch().Replace(less.Trim(), ""), false);
            else if (v.Str("lessThanOrEqual") is { } last) Add(start, false, Arch().Replace(last.Trim(), ""), true);
            else if (Span().Match(start) is { Success: true } s) Add(s.Groups[1].Value, false, s.Groups[2].Value, true);
            else
            {
                string? from = null, to = null;
                bool exclusive = false, inclusive = false, ok = true;
                foreach (var part in start.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (Bound().Match(part) is not { Success: true } b) { ok = false; break; }
                    var value = b.Groups[2].Value;
                    switch (b.Groups[1].Value)
                    {
                        case "<": (to, inclusive) = (value, false); break;
                        case "<=": (to, inclusive) = (value, true); break;
                        case ">": (from, exclusive) = (value, true); break;
                        case ">=": (from, exclusive) = (value, false); break;
                        default: (from, to, inclusive) = (value, value, true); break;
                    }
                }
                if (ok) Add(from, exclusive, to, inclusive);
            }
        }
        // Mozilla nennt nur, was nicht betroffen ist: „ab 146“ und „140.6 bis 140.*“.
        if (affected.Str("defaultStatus") is "affected" or null && !versions.Any(v => v.Str("status") == "affected"))
            foreach (var v in versions.Where(v => v.Str("status") == "unaffected" && v.Str("versionType") is not ("git" or "original_commit_for_fix")))
                if (v.Str("version") is { } good && Plain().IsMatch(good) && (v.Str("lessThanOrEqual") ?? v.Str("lessThan"))?.EndsWith('*') == true) open.Add((good, false));

        // Mehrere Zweige, die alle „bei 0“ beginnen: Jeder gilt erst nach dem vorigen Zweig, sonst wäre 15.8 schon wegen „unter 27.3“ betroffen.
        var ends = open.Distinct().OrderBy(e => e.To, Comparer<string>.Create((a, b) => VersionOrder.Compare("", a, b))).ToList();
        for (var i = 0; i < ends.Count; i++)
        {
            // „.NET 11.0, alles vor 11.0.1“ meint nur den Zweig 11.0.
            var from = branchOf;
            if (i > 0)
            {
                string[] mine = ends[i].To.Split('.'), before = ends[i - 1].To.Split('.');
                var same = 0;
                while (same < Math.Min(mine.Length, before.Length) - 1 && mine[same] == before[same]) same++;
                // „unter 140.6“ und „unter 146“: Der zweite Bereich beginnt nach dem Zweig 140, also bei 141.
                from = long.TryParse(before[same], out var branch) ? string.Join('.', [.. before.Take(same), (branch + 1).ToString(CultureInfo.InvariantCulture)]) : string.Join('.', mine.Take(same + 1));
            }
            result.Add(new RangeRow(id, vendor, product, from, false, ends[i].To, ends[i].Inclusive, null, platforms));
        }
        return result;
    }

    // ---- CISA: bereits ausgenutzt ----
    public static List<ExploitedRow> Exploited(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        static DateOnly? Day(string? s) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        return doc.RootElement.Arr("vulnerabilities")
            .Select(v => CveId.Parse(v.Str("cveID")) is { } id && Day(v.Str("dateAdded")) is { } added ? new ExploitedRow(id, added, Day(v.Str("dueDate")), v.Str("knownRansomwareCampaignUse") == "Known") : null)
            .OfType<ExploitedRow>().DistinctBy(r => r.Cve).ToList();
    }

    // ---- EPSS: Angriffswahrscheinlichkeit ----
    /// <summary>cve,epss,percentile, davor eine Zeile mit „#“ zum Modell.</summary>
    public static IEnumerable<EpssRow> Epss(Stream csv)
    {
        using var reader = new StreamReader(csv, Encoding.UTF8);
        int cve = 0, score = 1, percentile = 2;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var p = line.Split(',');
            if (p[0].Trim().Equals("cve", StringComparison.OrdinalIgnoreCase) || p.Any(x => x.Trim().Equals("epss", StringComparison.OrdinalIgnoreCase)))
            {
                var heads = p.Select(x => x.Trim().ToLowerInvariant()).ToList();
                (cve, score, percentile) = (heads.IndexOf("cve"), heads.IndexOf("epss"), heads.IndexOf("percentile"));
                if (cve < 0 || score < 0) throw new InvalidDataException("Die Datei hat einen unbekannten Aufbau.");
                continue;
            }
            if (p.Length <= Math.Max(cve, score) || CveId.Parse(p[cve].Trim()) is not { } id || Share(p[score]) is not { } value) continue;
            yield return new EpssRow(id, value, percentile >= 0 && percentile < p.Length ? Share(p[percentile]) ?? 0 : 0);
        }
        static float? Share(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 1 ? n : null;
    }

    // ---- EUVD: Datenbank der EU ----
    /// <summary>Alle, die laut EUVD ausgenutzt werden: die Liste der EU und die der CISA zusammen.</summary>
    public static List<ExploitedRow> EuvdExploited(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        return (doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [])
            .Select(v => CveId.Parse(v.Str("cveId")?.Trim()) is { } id && DateOnly.TryParseExact(v.Str("dateAdded") is { Length: >= 10 } d ? d[..10] : null, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var added) ? new ExploitedRow(id, added, null, false) : null)
            .OfType<ExploitedRow>().DistinctBy(r => r.Cve).ToList();
    }

    /// <summary>EUVD-2026-1234,CVE-2026-5678 je Zeile, mit oder ohne Überschrift und in beliebiger Reihenfolge.</summary>
    public static IEnumerable<(long Cve, long Number)> EuvdIds(Stream csv)
    {
        using var reader = new StreamReader(csv, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split([',', ';', '\t', '"', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Select(CveId.ParseEuvd).FirstOrDefault(n => n is not null) is not { } number) continue;
            foreach (var cve in parts.Select(CveId.Parse).OfType<long>()) yield return (cve, number);
        }
    }

    /// <summary>Eine Seite der Suche: Gesamtzahl, Einträge auf dieser Seite und davon die mit CVE-Nummer.</summary>
    public static (int Total, int Count, List<VulnItem> Items) EuvdPage(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Die Datei hat einen unbekannten Aufbau.");
        var total = doc.RootElement.TryGetProperty("total", out var t) && t.TryGetInt32(out var n) ? n : 0;
        return (total, list.GetArrayLength(), list.EnumerateArray().SelectMany(Euvd).ToList());
    }

    /// <summary>Ein Eintrag der EUVD. Ohne CVE-Nummer fehlt er hier: Alles in Bastion hängt an der CVE.</summary>
    internal static IEnumerable<VulnItem> Euvd(JsonElement entry)
    {
        var text = entry.Str("description")?.Trim();
        if (text is not null && (text.StartsWith("** REJECT", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Rejected reason", StringComparison.OrdinalIgnoreCase))) yield break;
        var ids = (entry.Str("aliases") ?? "").Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(CveId.Parse).OfType<long>().Distinct().ToList();
        if (ids.Count == 0) yield break;
        float? score = entry.TryGetProperty("baseScore", out var s) && s.ValueKind == JsonValueKind.Number && s.GetSingle() is > 0 and <= 10 and var v ? v : null;
        var vendors = entry.Arr("enisaIdVendor").Select(x => x.Obj("vendor").Str("name")).OfType<string>().Distinct().Take(5).ToList();
        // Die EUVD nennt Hersteller und Programme getrennt. Bei mehreren passt nur die Verbindung, die es am Gerät wirklich gibt.
        var products = entry.Arr("enisaIdProduct").Select(x => (Name: x.Obj("product").Str("name"), Version: x.Str("product_version"))).Where(x => x.Name is not null and not "n/a").GroupBy(x => x.Name!)
            .Select(g => (g.Key, Affected: JsonSerializer.SerializeToElement(new { defaultStatus = "unaffected", versions = g.Select(x => EuvdVersion(x.Version)).OfType<Dictionary<string, string>>().ToList() }))).ToList();
        foreach (var id in ids)
        {
            var ranges = new List<RangeRow>();
            foreach (var vendor in vendors.Where(x => x is not "n/a" && !x.Equals("Linux", StringComparison.OrdinalIgnoreCase)))
                foreach (var (name, affected) in products)
                {
                    if (ranges.Count >= MaxRanges) break;
                    foreach (var r in OrgRanges(id, vendor, name, affected)) if (!ranges.Contains(r)) ranges.Add(r);
                }
            ChromeOnly(text, ranges);
            yield return new VulnItem(new CveRow(id, score, score is null ? null : entry.Str("baseScoreVector"), VulnNames.Clip(text, MaxText), EuvdDate(entry.Str("datePublished")), EuvdDate(entry.Str("dateUpdated")), -1), ranges);
        }
    }

    /// <summary>„1.2 &lt;1.4.7“, „0 ≤2.1“ oder „3.8.1“ in der Schreibweise von CVE.org. Anderes, etwa „All Versions“, ist kein Beleg und bleibt weg.</summary>
    internal static Dictionary<string, string>? EuvdVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        var at = text.IndexOfAny(['<', '≤']);
        if (at < 0 || at == 0 && !text.StartsWith('≤')) return Bound().IsMatch(text) || Span().IsMatch(text) ? new() { ["status"] = "affected", ["version"] = text } : null;
        var last = text[at] == '≤' || text.AsSpan(at).StartsWith("<=");
        var to = text[at..].TrimStart('<', '≤', '=', ' ');
        var from = text[..at].Trim();
        if (!Plain().IsMatch(to) || from.Length > 0 && !Plain().IsMatch(from) && !from.Equals("unspecified", StringComparison.OrdinalIgnoreCase)) return null;
        return new() { ["status"] = "affected", ["version"] = from.Length > 0 ? from : "0", [last ? "lessThanOrEqual" : "lessThan"] = to };
    }

    /// <summary>„Apr 15, 2026, 8:30:58 PM“, neuere Server trennen mit einem schmalen Leerzeichen. Auch ISO-Angaben gehen.</summary>
    internal static DateTimeOffset? EuvdDate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Replace('\u202f', ' ').Replace('\u00a0', ' ').Trim();
        return DateTimeOffset.TryParseExact(text, ["MMM d, yyyy, h:mm:ss tt", "MMM d, yyyy h:mm:ss tt"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out d) ? d.ToUniversalTime() : null;
    }

    // ---- Debian: Quellpaket → CVE → Release ----
    public static IEnumerable<(string Release, VulnItem Item)> Debian(Stream json, IReadOnlySet<string> releases)
    {
        foreach (var (package, value) in new JsonItems(json).Members())
        {
            using var doc = JsonDocument.Parse(value);
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (CveId.Parse(entry.Name) is not { } id) continue;
                var row = new CveRow(id, null, null, VulnNames.Clip(entry.Value.Str("description"), MaxText), null, null, 0);
                foreach (var name in releases)
                {
                    var release = entry.Value.Obj("releases").Obj(name);
                    if (release.ValueKind != JsonValueKind.Object || release.Str("urgency") is "unimportant" or "end-of-life") continue;
                    var version = release.Str("fixed_version");
                    if (release.Str("status") == "resolved" && version is not (null or "0")) yield return (name, new VulnItem(row, [new RangeRow(id, "", package, null, false, version, false)]));
                    else if (release.Str("status") == "open") yield return (name, new VulnItem(row, [new RangeRow(id, "", package, null, false, null, false)]));
                }
            }
        }
    }

    // ---- Ubuntu: OVAL ----
    [GeneratedRegex(@"^(\S+) (?:source package|kernel) in (?:(esm-[a-z]+)/)?[a-z]+,? (?:is affected and|was vulnerable but) has been fixed \(note: '([^']+)'\)")] private static partial Regex UbuntuFixed();
    [GeneratedRegex(@"^(\S+) (?:source package|kernel) in (?:(esm-[a-z]+)/)?[a-z]+,? (?:might be affected and may need fixing|is affected and needs fixing|is affected, but)")] private static partial Regex UbuntuOpen();

    public static IEnumerable<VulnItem> Ubuntu(Stream xml)
    {
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true, IgnoreComments = true });
        long? id = null;
        CveRow? row = null;
        var ranges = new List<RangeRow>();
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                // Danach folgen nur noch die Prüfvorschriften, der weitaus größte Teil der Datei.
                if (reader.LocalName == "definitions") yield break;
                if (reader.LocalName == "definition" && row is not null && ranges.Count > 0) yield return new VulnItem(row, Merge(ranges));
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element) continue;
            switch (reader.LocalName)
            {
                case "definition": (id, row) = (null, null); ranges = []; break;
                case "reference" when id is null && reader.GetAttribute("source") == "CVE":
                    if ((id = CveId.Parse(reader.GetAttribute("ref_id"))) is { } number) row = new CveRow(number, null, null, null, null, null, 0);
                    break;
                case "cve" when row is not null:
                    row = row with
                    {
                        Score = float.TryParse(reader.GetAttribute("cvss_score"), CultureInfo.InvariantCulture, out var score) ? score : Priority(reader.GetAttribute("priority")), Vector = reader.GetAttribute("cvss_vector"),
                        Published = DateTimeOffset.TryParseExact(reader.GetAttribute("public"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var day) ? day : null,
                    };
                    break;
                case "criterion" when id is { } cve && reader.GetAttribute("comment") is { } comment:
                    if (UbuntuFixed().Match(comment) is { Success: true } f) ranges.Add(new RangeRow(cve, "", f.Groups[1].Value, null, false, f.Groups[3].Value, false, f.Groups[2].Success ? "esm" : null));
                    else if (UbuntuOpen().Match(comment) is { Success: true } o) ranges.Add(new RangeRow(cve, "", o.Groups[1].Value, null, false, null, false));
                    break;
            }
        }
    }

    /// <summary>Ohne CVSS zählt die Einstufung von Ubuntu mit der Mitte ihres Bereichs.</summary>
    private static float? Priority(string? priority) => priority switch { "critical" => 9.5f, "high" => 8f, "medium" => 5.5f, "low" => 3f, "negligible" => 1f, _ => null };

    private static List<RangeRow> Merge(List<RangeRow> ranges)
        => ranges.GroupBy(r => r.Product).Select(g => g.OrderBy(r => r.To is null).ThenBy(r => r.Note is not null).First()).ToList();

    // ---- OSV: Red Hat, AlmaLinux, Rocky Linux, openSUSE ----
    public static IEnumerable<(string Ecosystem, VulnItem Item)> Osv(JsonElement root, IReadOnlySet<string> systems)
    {
        if (root.Str("withdrawn") is not null) yield break;
        var cves = root.Arr("upstream").Concat(root.Arr("aliases")).Concat(root.Arr("related")).Select(e => CveId.Parse(e.ValueKind == JsonValueKind.String ? e.GetString() : null)).OfType<long>().Distinct().Take(500).ToList();
        if (cves.Count == 0) yield break;
        var hits = new HashSet<(string System, string Package, string Fixed)>();
        foreach (var affected in root.Arr("affected"))
        {
            var package = affected.Obj("package");
            if (package.Str("name") is not { } name || package.Str("ecosystem") is not { } ecosystem || SystemOf(ecosystem) is not { } system || !systems.Contains(system)) continue;
            foreach (var e in affected.Arr("ranges").Where(r => r.Str("type") == "ECOSYSTEM").SelectMany(r => r.Arr("events")))
                if (e.Str("fixed") is { Length: > 0 and <= MaxVersion } version) hits.Add((system, name, version));
        }
        foreach (var system in hits.GroupBy(h => h.System))
            foreach (var cve in cves)
                yield return (system.Key, new VulnItem(new CveRow(cve, null, null, null, null, null, 0), system.Select(h => new RangeRow(cve, "", h.Package, null, false, h.Fixed, false)).ToList()));
    }

    [GeneratedRegex(@"^(?:AlmaLinux|Rocky Linux):(\d+)")] private static partial Regex Rebuild();
    [GeneratedRegex(@"^Red Hat:enterprise_linux:(\d+)(?:\.\d+)?(?:::|$)")] private static partial Regex RedHat();

    /// <summary>„AlmaLinux:9“ → almalinux:9, „Red Hat:enterprise_linux:9::baseos“ → redhat:9, „openSUSE:Leap 15.6“ → opensuse:15.6</summary>
    internal static string? SystemOf(string ecosystem)
        => Rebuild().Match(ecosystem) is { Success: true } a ? (ecosystem[0] == 'A' ? "almalinux:" : "rocky:") + a.Groups[1].Value
            : RedHat().Match(ecosystem) is { Success: true } r ? "redhat:" + r.Groups[1].Value
            : ecosystem.StartsWith("openSUSE:Leap ", StringComparison.Ordinal) ? "opensuse:" + ecosystem[14..] : null;

    // ---- Alpine: Quellpaket → erste behobene Version → Kennungen ----
    [GeneratedRegex(@"\bCVE-\d{4}-\d{4,}\b")] private static partial Regex CveIn();

    public static IEnumerable<VulnItem> Alpine(JsonElement root)
    {
        // Steht eine Lücke bei mehreren Versionen, gilt sie erst mit der neuesten als behoben.
        var found = new Dictionary<(long Cve, string Package), string>();
        foreach (var package in root.Arr("packages").Select(p => p.Obj("pkg")))
        {
            if (package.Str("name") is not { Length: > 0 } name || package.Obj("secfixes") is not { ValueKind: JsonValueKind.Object } fixes) continue;
            // „0“ heißt: Alpine war nie betroffen.
            foreach (var fix in fixes.EnumerateObject().Where(f => f.Name is { Length: > 1 and <= MaxVersion } && f.Value.ValueKind == JsonValueKind.Array))
                foreach (var id in fix.Value.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).SelectMany(e => CveIn().Matches(e.GetString()!)).Select(m => CveId.Parse(m.Value)).OfType<long>())
                    if (!found.TryGetValue((id, name), out var old) || VersionOrder.Compare(VersionOrder.Apk, fix.Name, old) > 0) found[(id, name)] = fix.Name;
        }
        return found.GroupBy(f => f.Key.Cve).Select(g => new VulnItem(new CveRow(g.Key, null, null, null, null, null, 0), g.Select(f => new RangeRow(g.Key, "", f.Key.Package, null, false, f.Value, false)).ToList()));
    }

    // ---- FreeBSD: VuXML ----
    public static IEnumerable<VulnItem> VuXml(Stream xml)
    {
        // Die Datei nennt eine DTD im Netz. Sie wird nicht geladen.
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = true, IgnoreComments = true });
        reader.MoveToContent();
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "vuln") { reader.Read(); continue; }
            var vuln = (XElement)XNode.ReadFrom(reader);
            IEnumerable<XElement> Of(XElement e, string name) => e.Elements().Where(x => x.Name.LocalName == name);
            if (Of(vuln, "cancelled").Any()) continue;
            var ids = vuln.Descendants().Where(e => e.Name.LocalName == "cvename").Select(e => CveId.Parse(e.Value.Trim())).OfType<long>().Distinct().Take(500).ToList();
            if (ids.Count == 0) continue;
            var ranges = new List<(string Package, string? From, bool Exclusive, string? To, bool Inclusive)>();
            foreach (var part in Of(vuln, "affects").Elements().Where(e => e.Name.LocalName is "package" or "system"))
            {
                var names = Of(part, "name").Select(n => n.Value.Trim()).Where(n => n.Length is > 0 and <= 200).Distinct().ToList();
                foreach (var range in Of(part, "range"))
                {
                    string? Value(string name) => Of(range, name).FirstOrDefault()?.Value.Trim() is { Length: > 0 and <= MaxVersion } v ? v : null;
                    var (lt, le, gt, ge, eq) = (Value("lt"), Value("le"), Value("gt"), Value("ge"), Value("eq"));
                    if ((lt ?? le ?? gt ?? ge ?? eq) is null) continue;
                    foreach (var name in names) ranges.Add(eq is not null ? (name, eq, false, eq, true) : (name, gt ?? ge, gt is not null, lt ?? le, lt is null && le is not null));
                }
            }
            if (ranges.Count is 0 or > 5000) continue;
            var text = VulnNames.Clip(Of(vuln, "topic").FirstOrDefault()?.Value.Trim(), MaxText);
            foreach (var id in ids)
                yield return new VulnItem(new CveRow(id, null, null, text, null, null, 0), ranges.Distinct().Select(r => new RangeRow(id, "", r.Package, r.From, r.Exclusive, r.To, r.Inclusive)).ToList());
        }
    }

    // ---- Microsoft ----
    /// <summary>Hersteller und Produkt der Zeilen, die nur sagen, welches Update (KB) eine Version bringt, z. B. 6.0.25 bei .NET. Ob ein Programm betroffen ist, entscheiden sie nicht.</summary>
    internal const string Kb = "kb";

    public static IEnumerable<VulnItem> Microsoft(Stream json)
    {
        var products = new Dictionary<string, string>();
        void Tree(string name, ReadOnlyMemory<byte> value)
        {
            if (name != "ProductTree") return;
            using var doc = JsonDocument.Parse(value);
            foreach (var p in doc.RootElement.Arr("FullProductName")) if (p.Str("ProductID") is { } id && p.Str("Value") is { } text) products[id] = text;
        }
        foreach (var item in new JsonItems(json).List("Vulnerability", Tree))
        {
            using var doc = JsonDocument.Parse(item);
            var root = doc.RootElement;
            if (CveId.Parse(root.Str("CVE")) is not { } id) continue;
            var fixes = new Dictionary<(string Vendor, string Product), (string Build, string? Note)>();
            var updates = new Dictionary<string, string>();
            foreach (var r in root.Arr("Remediations"))
            {
                // Servicing-Stack-Updates zählen im Build nicht mit.
                if (r.Str("FixedBuild") is not { Length: > 0 } build || r.Str("SubType") == "Servicing Stack Update" || !Plain().IsMatch(build)) continue;
                var kb = r.Obj("Description").Str("Value") is { Length: >= 6 and <= 8 } k && k.All(char.IsAsciiDigit) ? "KB" + k : null;
                var other = false;
                foreach (var p in r.Arr("ProductID"))
                {
                    if (p.GetString() is not { } pid || !products.TryGetValue(pid, out var name)) continue;
                    var key = name.StartsWith("Windows ", StringComparison.Ordinal) && VulnNames.BuildOf(build) is { } number ? ("", VulnNames.WindowsBuild(number, name.Contains("Server")))
                        : name.StartsWith("Microsoft Edge", StringComparison.Ordinal) ? ("microsoft", "edge_chromium")
                        : name.StartsWith("Microsoft Office LTSC 20", StringComparison.Ordinal) ? ("microsoft", "office_ltsc_" + name[22..26]) : ((string, string)?)null;
                    // Zu einem Build gibt es oft mehrere Updates (Hotpatch, außer der Reihe): Das kleinste schließt die Lücke bereits.
                    if (key is { } target && (!fixes.TryGetValue(target, out var known) || VersionOrder.Compare("", build, known.Build) < 0)) fixes[target] = (build, kb);
                    other |= key is null;
                }
                if (other && kb is not null) updates.TryAdd(build, kb);
            }
            if (fixes.Count == 0 && updates.Count == 0) continue;
            (float Score, string? Vector)? best = null;
            foreach (var s in root.Arr("CVSSScoreSets"))
                if (s.TryGetProperty("BaseScore", out var b) && b.TryGetSingle(out var score) && score > (best?.Score ?? 0)) best = (score, s.Str("Vector"));
            // Bei Lücken in Visio und Project nennt Microsoft das ganze Office. Beide sind aber eigene Produkte und stehen nur dann in der Programmliste, wenn sie da sind.
            var extra = OfficeExtra().Match(root.Obj("Title").Str("Value") ?? "") is { Success: true } m ? VulnNeeds.Write([[new("a", "microsoft", m.Groups[1].Value.ToLowerInvariant())]]) : null;
            yield return new VulnItem(new CveRow(id, best?.Score, best?.Vector, VulnNames.Clip(root.Obj("Title").Str("Value"), MaxText), null, null, best is null ? (short)0 : (short)2),
                fixes.Select(f => new RangeRow(id, f.Key.Vendor, f.Key.Product, null, false, f.Value.Build, false, f.Value.Note, 0, f.Key.Product.StartsWith("office_", StringComparison.Ordinal) ? extra : null)).Concat(updates.Select(u => new RangeRow(id, Kb, Kb, null, false, u.Key, false, u.Value))).ToList());
        }
    }
}
