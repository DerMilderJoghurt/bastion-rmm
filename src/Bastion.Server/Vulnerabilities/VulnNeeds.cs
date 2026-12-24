using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Eine Voraussetzung: a = Programm, h = Hardware, o = Betriebssystem (dann steht in <paramref name="Product"/> die Zahl aus <see cref="VulnNames"/>).</summary>
internal sealed record VulnNeed(string Part, string Vendor, string Product, string? From = null, bool FromExclusive = false, string? To = null, bool ToInclusive = false);

/// <param name="Missing">Nachweislich nicht erfüllt.</param>
/// <param name="Open">Im Klartext, was sich nicht feststellen lässt; null = erfüllt oder nicht erfüllt.</param>
internal sealed record VulnNeedState(bool Missing, string? Open)
{
    public static readonly VulnNeedState Met = new(false, null), Absent = new(true, null);
}

/// <summary>
/// Manche Lücken gelten nur zusammen mit etwas anderem, etwa ein Zusatzmodul nur mit seinem Programm (ab 0.70.2). Bastion prüft das am Gerät. Weiß es nicht sicher
/// Bescheid, ist der Fund „bedingt“.
/// In der Datenbank: Blöcke durch „&amp;“, die alle zutreffen müssen, darin Einträge durch „;“, von denen einer genügt.
/// </summary>
internal sealed partial class VulnNeeds(IReadOnlyList<VulnMatcher.Target> targets, IReadOnlyList<SoftwareDto> software, string platform, bool complete)
{
    private const int MaxNeeds = 12;
    private const string More = "…";

    public static string? Write(IReadOnlyList<IReadOnlyList<VulnNeed>> groups)
    {
        static string Clean(string? text) => (text ?? "").Replace(";", "").Replace("&", "%26").Replace("|", "");
        static string One(VulnNeed n) => n.From is null && n.To is null ? $"{n.Part}|{Clean(n.Vendor)}|{Clean(n.Product)}"
            : $"{n.Part}|{Clean(n.Vendor)}|{Clean(n.Product)}|{(n.FromExclusive ? ">" : "")}{Clean(n.From)}|{(n.ToInclusive ? "=" : "")}{Clean(n.To)}";
        var blocks = groups.Select(g =>
        {
            var list = g.Select(One).Distinct().ToList();
            // Lange Listen nennen meist jede einzelne Version. Dann genügt das Programm, ob die Version passt, bleibt offen.
            if (list.Count > MaxNeeds) list = g.Select(n => One(n with { From = null, To = null })).Distinct().Take(MaxNeeds).Append(More).ToList();
            return string.Join(';', list);
        }).Distinct().ToList();
        return blocks.Count == 0 ? null : string.Join('&', blocks);
    }

    internal static List<(List<VulnNeed> Needs, bool More)> Read(string text)
        => text.Split('&').Select(block => (block.Split(';').Where(x => x != More).Select(x => x.Split('|')).Where(p => p.Length is 3 or 5).Select(p =>
        {
            static string? Bound(string t, char mark) => t.TrimStart(mark) is { Length: > 0 } v ? v : null;
            var (vendor, product) = (p[1].Replace("%26", "&"), p[2].Replace("%26", "&"));
            return p.Length == 3 ? new VulnNeed(p[0], vendor, product) : new VulnNeed(p[0], vendor, product, Bound(p[3], '>'), p[3].StartsWith('>'), Bound(p[4], '='), p[4].StartsWith('='));
        }).ToList(), block.Contains(More))).ToList();

    [GeneratedRegex(@"^Microsoft (?:Office )?Visio(?! Viewer)\b", RegexOptions.IgnoreCase)] private static partial Regex Visio();
    [GeneratedRegex(@"^Microsoft (?:Office )?Project\b", RegexOptions.IgnoreCase)] private static partial Regex Project();

    /// <summary>null: lässt sich nicht feststellen.</summary>
    private bool? Has(VulnNeed need)
    {
        if (need.Part == "o") return platform switch { "windows" => VulnNames.Windows, "macos" => VulnNames.Mac, _ => VulnNames.Linux } is var mine && short.TryParse(need.Product, CultureInfo.InvariantCulture, out var systems) && (systems & mine) != 0;
        if (need.Part != "a") return null;
        if (need is { Vendor: "microsoft", Product: "visio" or "project" })
            return software.Any(s => (need.Product == "visio" ? Visio() : Project()).IsMatch(s.Name)) ? true : complete && platform == "windows" ? false : null;
        var range = new VulnMatcher.Range(0, 0, need.Vendor, need.Product, need.From, need.FromExclusive, need.To, need.ToInclusive, null, 0);
        var found = targets.Where(t => t.Scheme.Length == 0 && t.Candidates.Any(c => c.Product == need.Product && (c.Vendor is null ? KnownPrograms.SameVendor(need.Vendor, t.Publisher, need.Product) : c.Vendor == need.Vendor))).ToList();
        if (found.Count > 0) return found.Any(t => VulnMatcher.Affected(range, t.Compare, ""));
        // Dass etwas fehlt, ist nur bei Programmen sicher, die Bastion am Namen erkennt, und nur nach einem Scan, der auch Programme ohne Installation findet.
        return complete && platform is ("windows" or "macos") && KnownPrograms.Knows(need.Vendor, need.Product) ? false : null;
    }

    public VulnNeedState Check(string needs)
    {
        var open = new List<string>();
        foreach (var (block, more) in Read(needs))
        {
            var states = block.Select(n => (Need: n, State: Has(n))).ToList();
            if (states.Any(s => s.State == true)) continue;
            var unknown = states.Where(s => s.State is null).Select(s => s.Need).ToList();
            if (unknown.Count == 0 && !more) return VulnNeedState.Absent;
            open.Add(Text(unknown.Count > 0 ? unknown : block, more));
        }
        return open.Count == 0 ? VulnNeedState.Met : new(false, Sentence(open));
    }

    /// <summary>Ohne Blick auf ein Gerät: alles offen.</summary>
    public static VulnNeedState Open(string needs) => new(false, Sentence(Read(needs).Select(b => Text(b.Needs, b.More))));

    private static string Sentence(IEnumerable<string> parts) => VulnNames.Clip("Nur " + string.Join(" und ", parts), 400)!;

    private static string Text(IReadOnlyList<VulnNeed> needs, bool more)
    {
        var hardware = needs.All(n => n.Part == "h");
        var names = needs.Select(Label).Distinct().ToList();
        var rest = names.Count - 3;
        var list = rest > 0 || more ? string.Join(", ", names.Take(3)) + (more ? " oder Ähnlichem" : $" oder {rest} weiteren") : names.Count > 1 ? string.Join(", ", names.SkipLast(1)) + " oder " + names[^1] : names[0];
        return (hardware ? "mit der Hardware " : "zusammen mit ") + list;
    }

    /// <summary>„symantec_endpoint_protection“ von „broadcom“ → Broadcom Symantec Endpoint Protection</summary>
    private static string Label(VulnNeed n)
    {
        static string Words(string key) => string.Join(' ', key.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length <= 3 && w.Any(char.IsAsciiDigit) ? w.ToUpperInvariant() : char.ToUpperInvariant(w[0]) + w[1..]));
        if (n.Part == "o") return short.TryParse(n.Product, CultureInfo.InvariantCulture, out var p) ? p switch { VulnNames.Windows => "Windows", VulnNames.Mac => "macOS", VulnNames.Linux => "Linux", _ => "einem anderen System" } : "einem anderen System";
        var (vendor, product) = (Words(n.Vendor), Words(n.Product));
        var name = product.StartsWith(vendor.Split(' ')[0], StringComparison.OrdinalIgnoreCase) || vendor.Replace(" ", "").StartsWith(product.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ? product : vendor + " " + product;
        return name + (n.From is not null && n.From == n.To ? " " + n.From : (n.From is null ? "" : (n.FromExclusive ? " nach " : " ab ") + n.From) + (n.To is null ? "" : (n.ToInclusive ? " bis " : " vor ") + n.To));
    }
}
