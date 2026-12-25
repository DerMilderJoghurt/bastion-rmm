using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Vergleicht, was auf einem Gerät installiert ist, mit den betroffenen Versionen aus der Datenbank.</summary>
public static partial class VulnMatcher
{
    /// <summary>Etwas auf dem Gerät, das betroffen sein kann.</summary>
    /// <param name="Compare">Version für den Vergleich.</param>
    /// <param name="Feeds">Nur diese Quellen gelten; null = NVD, CVE.org und Microsoft.</param>
    internal sealed record Target(string Key, string Name, string Group, string Version, string? Publisher, string Kind, string? Path, string? Packages, string Compare, string Scheme,
        string? Feed, IReadOnlyList<KnownPrograms.Candidate> Candidates, bool Certain, short Platform, IReadOnlyList<string>? Places = null, ScopedFolder? Ignored = null);

    internal sealed record Range(short Feed, long Cve, string Vendor, string Product, string? From, bool FromExclusive, string? To, bool ToInclusive, string? Note, short Platforms, string? Needs = null, string? Condition = null);

    internal sealed record Hit(Target Target, string Match, bool Certain, IReadOnlyList<Range> Ranges);

    /// <summary>Für die Pakete von OpenWrt, Synology, QNAP, Unraid und TrueNAS gibt es keine Quelle. Allgemeine Treffer wären dort meist falsch, deshalb vergleicht Bastion dort nichts.</summary>
    public static bool Covers(AgentEntity agent) => Covers(agent.SmallJson, agent.OsPlatform, agent.OsDescription);
    public static bool Covers(string? smallJson, string platform, string description)
        => smallJson is null || SmallAgents.Parse(smallJson)?.System is not ("synology" or "qnap" or "unraid" or "truenas" or "openwrt") && DistroFeeds.Of(platform, description) is not null;

    // ---- Was ist auf dem Gerät? ----
    internal static List<Target> Targets(AgentEntity agent, IReadOnlyList<SoftwareDto> software, IReadOnlyList<FoundProgramDto> found, FolderFilter? folders = null)
    {
        if (!Covers(agent)) return [];
        var targets = new List<Target>();
        var platform = agent.OsPlatform switch { "windows" => VulnNames.Windows, "macos" => VulnNames.Mac, _ => VulnNames.Linux };
        var system = DistroFeeds.Of(agent.OsPlatform, agent.OsDescription);
        if (agent.OsPlatform == "windows" && VulnNames.BuildOf(agent.OsVersion) is { } build)
            targets.Add(new Target("os", agent.OsDescription, agent.OsDescription, agent.OsVersion, "Microsoft", "os", null, null, agent.OsVersion, "", null,
                [new("", VulnNames.WindowsBuild(build, agent.OsDescription.Contains("Server", StringComparison.OrdinalIgnoreCase)))], true, platform));
        if (agent.OsPlatform == "macos" && agent.OsVersion.Length > 0)
            targets.Add(new Target("os", agent.OsDescription, "macOS " + agent.OsVersion.Split('.')[0], agent.OsVersion, "Apple", "os", null, null, agent.OsVersion, "", null, [new("apple", "macos"), new("apple", "mac_os_x")], true, platform));

        // Alpine führt seine Lücken je Quellpaket, FreeBSD je Paket. Der laufende Kern zählt nur beim reinen FreeBSD: OPNsense und pfSense bauen ihren eigenen.
        var (only, order) = system == "freebsd" ? ("pkg", VersionOrder.Pkg) : system?.StartsWith("alpine:", StringComparison.Ordinal) == true ? ("apk", VersionOrder.Apk) : (null, "");
        if (only is not null)
            foreach (var group in software.Where(s => s.Source == only && s.Version is not null).GroupBy(s => (Package: s.FromSource ?? s.Name, Version: s.Version!)))
            {
                var packages = string.Join(' ', group.Select(s => s.Name).Distinct().Order(StringComparer.Ordinal));
                targets.Add(new Target("pkg|" + group.Key.Package + "|" + group.Key.Version, group.Key.Package, $"{group.Key.Package} ({VulnFeeds.Label(system!)})", group.Key.Version, group.First().Publisher, "package", null, packages.Length > 4000 ? packages[..4000] : packages,
                    group.Key.Version, order, system, [new("", group.Key.Package)], true, platform));
            }
        if (system == "freebsd" && FreeBsdRelease().Match(agent.OsVersion) is { Success: true } release && agent.OsDescription.StartsWith("FreeBSD", StringComparison.OrdinalIgnoreCase))
            targets.Add(new Target("os", agent.OsDescription, "FreeBSD", agent.OsVersion, "FreeBSD", "os", null, null, release.Groups[1].Value + (release.Groups[2].Success ? "_" + release.Groups[2].Value : ""), order, system, [new("", "FreeBSD-kernel")], true, platform));

        var distro = agent.OsPlatform == "linux" && only is null ? system : null;
        if (distro is not null)
        {
            var dpkg = distro.StartsWith("debian:", StringComparison.Ordinal) || distro.StartsWith("ubuntu:", StringComparison.Ordinal);
            var scheme = dpkg ? VersionOrder.Dpkg : VersionOrder.Rpm;
            // Die Listen von Red Hat und seinen Abkömmlingen nennen die einzelnen Pakete, alle anderen das Quellpaket.
            var bySource = dpkg || distro.StartsWith("opensuse:", StringComparison.Ordinal);
            foreach (var group in software.Where(s => s.Source == (dpkg ? "dpkg" : "rpm") && s.FromSource != "-" && s.Version is not null)
                .GroupBy(s => (Package: Unsigned(bySource ? s.FromSource ?? s.Name : s.Name), Version: s.SourceVersion ?? s.Version!)))
            {
                var first = group.First();
                var packages = string.Join(' ', group.Select(s => s.Name).Distinct().Order(StringComparer.Ordinal));
                targets.Add(new Target("pkg|" + group.Key.Package + "|" + group.Key.Version, group.Key.Package, $"{group.Key.Package} ({VulnFeeds.Label(distro)})", group.Key.Version, first.Publisher, "package", null, packages.Length > 4000 ? packages[..4000] : packages,
                    group.Key.Version, scheme, distro, [new("", group.Key.Package)], true, platform));
            }
        }

        var places = new List<(IReadOnlyList<KnownPrograms.Candidate> Candidates, string Version, string? Folder)>();
        foreach (var s in software)
        {
            if (s.Source == only) continue;
            var package = s.Source is "dpkg" or "rpm";
            // Pakete aus fremden Quellen (Chrome, Edge, Docker) kennt die Distribution nicht. Nur fest hinterlegte Namen, sonst träfe es auch deren eigene Pakete.
            if (package && !Foreign.Contains(s.Name)) continue;
            var version = package ? Upstream(s.Version) : Newest(s.Version, s.FileVersion, s.Name);
            if (KnownPrograms.Find(s.Source == "snap" ? s.Detail ?? s.Name : s.Name, version, s.Source is "flatpak" or "snap" ? null : s.Publisher) is not { } known) continue;
            if (KnownPrograms.IsUpdater(null, known)) continue;
            // Bei Flatpak und Snap packt oft jemand anderes als der Hersteller, wie bei Homebrew.
            var brew = s.Source is "brew" or "cask" or "flatpak" or "snap";
            targets.Add(new Target(s.Id + (s.User is null ? "" : "|" + s.User), s.Name, KnownPrograms.Group(s.Name), known.Version, s.Publisher, "installed", s.File ?? s.Location, null, known.Version, "", null,
                known.Candidates, known.Certain && !brew, platform));
            if (!package) places.Add((known.Candidates, known.Version, Folder(s.Location) ?? Folder(s.File?[..Math.Max(0, s.File.LastIndexOfAny(['\\', '/']))])));
        }
        foreach (var group in found.Select(f => (File: f, Known: KnownPrograms.Find(f.Name, f.Version, f.Publisher)))
            .Where(x => x.Known is not null && !KnownPrograms.IsUpdater(x.File.Path, x.Known))
            // Der Agent sucht auch in den Ordnern installierter Programme (ab 0.74.0). Was davon schon als installiertes Programm zählt, käme sonst doppelt.
            .Where(x => !places.Any(p => p.Candidates.Any(x.Known!.Candidates.Contains) && (Inside(x.File.Path, p.Folder) || x.File.Kind != "setup" && SameVersion(p.Version, x.Known.Version))))
            // Dieselbe Laufzeit bringt mehrere Dateien mit („Microsoft Edge“ und „Microsoft Edge WebView2“). Sie ist trotzdem nur ein Programm.
            .GroupBy(x => x.File.Kind == "setup" ? "setup|" + x.File.Path : string.Join(' ', x.Known!.Candidates) + "|" + x.Known.Version + (x.Known.Certain ? "" : "|" + x.File.Publisher)))
        {
            var main = group.OrderBy(x => KnownPrograms.IsHelper(x.File.Path)).ThenByDescending(x => x.File.Name.Length).ThenBy(x => x.File.Path, StringComparer.OrdinalIgnoreCase).First();
            var (f, known) = (main.File, main.Known!);
            // Alle Fundorte, je Ordner einer. Ein Ort zählt noch? Dann steht er vorn, und das Programm bleibt in der Liste.
            var all = group.Prepend(main).SelectMany(x => (x.File.Others ?? []).Prepend(x.File.Path)).DistinctBy(Parent, StringComparer.OrdinalIgnoreCase).Select(p => (Path: p, Rule: folders?.Find(p))).OrderBy(x => x.Rule is not null).ToList();
            var copies = group.All(x => x.File.Copies == (x.File.Others?.Count ?? 0)) ? all.Count - 1 : Math.Max(all.Count - 1, f.Copies);
            targets.Add(new Target($"file|{all[0].Path}", f.Name, KnownPrograms.Group(f.Name), known.Version, f.Publisher, f.Kind == "setup" ? "setup" : "portable", all[0].Path, copies > 0 ? copies.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
                known.Version, "", null, known.Candidates, known.Certain, platform, all.Skip(1).Select(x => x.Path).ToList(), all[0].Rule));
        }
        return targets.DistinctBy(t => t.Key).ToList();
    }

    private static string Parent(string path) => path.LastIndexOfAny(['\\', '/']) is > 0 and var i ? path[..i] : path;

    [GeneratedRegex(@"^[A-Z]:\\?(Program Files( \(x86\))?|ProgramData|Windows|Users(\\[^\\]+(\\(Desktop|Downloads|Documents|AppData(\\(Local(\\Programs|\\Temp)?|LocalLow|Roaming))?))?)?)?$|^/(Users(/[^/]+(/(Applications|Desktop|Downloads|Documents))?)?|Applications|Library|opt)?$", RegexOptions.IgnoreCase)] private static partial Regex SharedFolders();
    /// <summary>Ordner eines Programms. Manche Setups tragen „C:\Program Files“ oder den Benutzerordner ein, der gehört nicht ihnen allein.</summary>
    internal static string? Folder(string? path) => path?.Trim(' ', '"').TrimEnd('\\', '/') is { Length: > 3 } p && !SharedFolders().IsMatch(p) ? p : null;
    internal static bool Inside(string path, string? folder) => folder is not null && path.Length > folder.Length && (path[folder.Length] is '\\' or '/') && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>24.08 und 24.8.0.0 sind dieselbe Version, 6.0.18 und 6.0.18.32519 auch: Was beide nennen, muss gleich sein.</summary>
    internal static bool SameVersion(string a, string b)
    {
        var (x, y) = (a.Split('.'), b.Split('.'));
        var n = Math.Min(x.Length, y.Length);
        return n > 1 && VersionOrder.Compare("", string.Join('.', x.Take(n)), string.Join('.', y.Take(n))) == 0;
    }

    private static readonly HashSet<string> Foreign =
    [
        "google-chrome-stable", "microsoft-edge-stable", "brave-browser", "opera-stable", "vivaldi-stable", "teamviewer", "teamviewer-host", "anydesk", "rustdesk", "docker-ce", "code", "powershell", "grafana", "zoom", "slack-desktop", "signal-desktop",
    ];

    [GeneratedRegex(@"^(\d+\.\d+)-RELEASE(?:-p(\d+))?$")] private static partial Regex FreeBsdRelease();

    /// <summary>linux-signed-hwe-6.8 → linux-hwe-6.8: Die signierten Kernel tragen einen eigenen Namen, gemeint ist derselbe.</summary>
    private static string Unsigned(string package)
        => package.StartsWith("linux-signed", StringComparison.Ordinal) ? "linux" + package[12..].Replace("-amd64", "").Replace("-arm64", "") : package;

    /// <summary>5:28.1.1-1~debian.13~trixie → 28.1.1</summary>
    private static string? Upstream(string? version)
    {
        if (version is null) return null;
        var v = version[(version.IndexOf(':') + 1)..];
        var dash = v.LastIndexOf('-');
        return dash > 0 ? v[..dash] : v;
    }

    /// <summary>Die Programmdatei zählt nur, wenn sie zum selben Versionsschema gehört: 131.0.1 im Eintrag, 131.0.2 in der Datei.</summary>
    internal static string? Newest(string? version, string? file, string name)
    {
        if (string.IsNullOrWhiteSpace(version)) return file;
        if (string.IsNullOrWhiteSpace(file) || file.Split('.')[0] != version.TrimStart('v', 'V').Split('.')[0]) return version;
        return VersionOrder.Compare("", file, version) > 0 ? file : version;
    }

    // ---- Treffer ----
    internal static bool Affected(Range range, string version, string scheme)
    {
        if (range.From is { } from && VersionOrder.Compare(scheme, version, from) is var a && (a < 0 || a == 0 && range.FromExclusive)) return false;
        return range.To is not { } to || VersionOrder.Compare(scheme, version, to) is var b && (b < 0 || b == 0 && range.ToInclusive);
    }

    /// <param name="ranges">Alle Bereiche zu den Produkten des Geräts, nach Produkt.</param>
    /// <param name="needs">Prüft Voraussetzungen am Gerät; null = nicht geprüft, dann ist jede offen.</param>
    /// <param name="trust">Je Quelle, welche bei Widerspruch gilt: die kleinste Zahl.</param>
    internal static Hit? Match(Target target, ILookup<string, Range> ranges, Func<short, int> trust, VulnNeeds? needs = null)
    {
        var rows = new List<Range>();
        foreach (var c in target.Candidates)
            rows.AddRange(ranges[c.Product].Where(r => (c.Vendor is null ? KnownPrograms.SameVendor(r.Vendor, target.Publisher, r.Product) : c.Vendor == r.Vendor) && (r.Platforms == 0 || (r.Platforms & target.Platform) != 0)));
        // Das SDK von .NET zählt ab 100 (10.0.403), die Laufzeit darunter (10.0.16). Seine Lücken gelten nicht für die Laufzeit.
        if (target.Candidates.Any(c => c is { Vendor: "microsoft", Product: ".net" }) && Patch(target.Compare) < 100) rows = rows.Where(r => r.To is null || Patch(r.To) < 100).ToList();
        if (rows.Count == 0) return null;
        // Paketströme von Red Hat (nodejs:18, nodejs:20): Nur der Strom des installierten Pakets zählt.
        if (target.Scheme == VersionOrder.Rpm)
            rows = rows.Where(r => r.To is null || r.To.Contains(".module") == target.Compare.Contains(".module") && (!r.To.Contains(".module") || Stream(r.To) == Stream(target.Compare))).ToList();
        var hits = new List<Range>();
        foreach (var cve in rows.GroupBy(r => r.Cve))
        {
            var best = cve.Min(r => trust(r.Feed));
            var mine = cve.Where(r => trust(r.Feed) == best);
            var affected = mine.Where(r => Affected(r, target.Compare, target.Scheme)).ToList();
            // Bei rpm gibt es zu einer Lücke oft mehrere Updates. Ist eines davon schon drauf, ist sie zu.
            if (affected.Count == 0 || target.Scheme == VersionOrder.Rpm && affected.Count < mine.Count()) continue;
            // Gilt die Lücke nur zusammen mit etwas, das hier nicht da ist, zählt sie nicht. Lässt es sich nicht feststellen, ist sie „bedingt“.
            if (affected.Any(r => r.Needs is not null))
            {
                var states = affected.Select(r => (Range: r, State: r.Needs is null ? VulnNeedState.Met : needs?.Check(r.Needs) ?? VulnNeeds.Open(r.Needs))).Where(x => !x.State.Missing).ToList();
                if (states.Count == 0) continue;
                affected = states.Any(x => x.State.Open is null) ? states.Where(x => x.State.Open is null).Select(x => x.Range).ToList() : states.Select(x => x.Range with { Condition = x.State.Open }).ToList();
            }
            hits.Add(affected.Aggregate((x, y) => x.To is null || y.To is not null && VersionOrder.Compare(target.Scheme, y.To, x.To) < 0 ? y : x));
        }
        if (hits.Count == 0) return null;
        var top = hits.GroupBy(h => (h.Vendor, h.Product)).MaxBy(g => g.Count())!.Key;
        return new Hit(target, top.Vendor.Length > 0 ? $"{top.Vendor}:{top.Product}" : top.Product, target.Certain, hits);
    }

    private static int Patch(string version) => version.Split('.') is [_, _, var patch, ..] && int.TryParse(patch, out var n) ? n : 0;

    private static string Stream(string version)
    {
        var v = version[(version.IndexOf(':') + 1)..].Split('.');
        return v[0];
    }

    // ---- Ein Gerät vergleichen und speichern ----
    /// <summary>
    /// Quellen, die für alle Betriebssysteme gelten, die verlässlichste zuerst: Microsoft nennt für Windows und Edge die KB-Nummer dazu,
    /// die NVD prüft Bereiche nach, CVE.org ist am schnellsten. Die EUVD gilt nur, wenn sonst niemand die Lücke kennt.
    /// </summary>
    internal static readonly string[] General = ["msrc", "nvd", "cve", VulnFeeds.Euvd];

    /// <summary>Welche Quelle bei Widerspruch gilt: die kleinste Zahl.</summary>
    internal static Func<short, int> Trust(IReadOnlyDictionary<string, short> feeds)
        => id => Array.FindIndex(General, k => feeds.TryGetValue(k, out var f) && f == id) is var at && at < 0 ? General.Length : at;

    /// <returns>false, wenn es das Gerät nicht mehr gibt.</returns>
    public static async Task<bool> CheckAsync(BastionDbContext db, ScanFolders rules, Guid agentId, DateTimeOffset now, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return false;
        if (!Covers(agent)) return true;
        var scan = await db.VulnScans.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == agentId, ct);
        var software = Read<List<SoftwareDto>>(agent.SoftwareJson) ?? [];
        var found = Read<List<FoundProgramDto>>(scan?.FilesJson) ?? [];
        var targets = Targets(agent, software, found, new FolderFilter(await rules.CollectAsync(db, agentId, ct), agent.OsPlatform));
        var feeds = await db.VulnFeeds.AsNoTracking().ToDictionaryAsync(f => f.Key, f => f.Id, ct);

        var hits = new List<Hit>();
        var needs = new VulnNeeds(targets, software, agent.OsPlatform, scan?.ScannedUtc is not null && software.Count > 0);
        var trust = Trust(feeds);
        foreach (var part in targets.GroupBy(t => t.Feed))
        {
            var ids = part.Key is { } feed ? feeds.TryGetValue(feed, out var one) ? [one] : [] : General.Where(feeds.ContainsKey).Select(k => feeds[k]).ToArray();
            if (ids.Length == 0) continue;
            var products = part.SelectMany(t => t.Candidates).Select(c => c.Product).Distinct().ToArray();
            var rows = await db.VulnRanges.AsNoTracking().Where(r => products.Contains(r.Product) && ids.Contains(r.Feed))
                .Select(r => new Range(r.Feed, r.Cve, r.Vendor, r.Product, r.From, r.FromExclusive, r.To, r.ToInclusive, r.Note, r.Platforms, r.Needs, null)).ToListAsync(ct);
            var lookup = rows.ToLookup(r => r.Product);
            foreach (var target in part) if (Match(target, lookup, trust, needs) is { } hit) hits.Add(hit);
        }
        await UpdatesAsync(db, hits, feeds.GetValueOrDefault("msrc"), ct);
        // Ohne Software-Liste (Agent eben erst verbunden, Abfrage gescheitert) sähe alles nach „behoben“ aus.
        if (software.Count == 0 && await db.VulnPrograms.AnyAsync(p => p.AgentId == agentId && (p.Kind == "installed" || p.Kind == "package"), ct)) return true;
        await SaveAsync(db, agent, targets, hits, Present(software, found), now, ct);
        return true;
    }

    /// <summary>Ergänzt bei Programmen von Microsoft die KB-Nummer des Updates, das die Lücke schließt.</summary>
    private static async Task UpdatesAsync(BastionDbContext db, List<Hit> hits, short feed, CancellationToken ct)
    {
        var cves = hits.SelectMany(h => h.Ranges).Where(r => r is { Vendor: "microsoft", Note: null, To: not null }).Select(r => r.Cve).Distinct().ToArray();
        if (cves.Length == 0 || feed == 0) return;
        var known = (await db.VulnRanges.AsNoTracking().Where(r => r.Feed == feed && r.Product == VulnParsers.Kb && cves.Contains(r.Cve) && r.To != null && r.Note != null).Select(r => new { r.Cve, r.To, r.Note }).ToListAsync(ct)).ToLookup(r => r.Cve, r => (r.To!, r.Note!));
        for (var i = 0; i < hits.Count; i++)
            hits[i] = hits[i] with { Ranges = hits[i].Ranges.Select(r => r is { Vendor: "microsoft", Note: null } ? r with { Note = Update(r, hits[i].Target.Compare, known[r.Cve]) } : r).ToList() };
    }

    /// <summary>Das Update mit genau der Version, ab der die Lücke zu ist. Nennt die Quelle nur die letzte betroffene, zählt das nächste Update im selben Zweig.</summary>
    internal static string? Update(Range range, string version, IEnumerable<(string Build, string Kb)> updates)
        => range.To is not { } to ? null
            : !range.ToInclusive ? updates.FirstOrDefault(u => VersionOrder.Compare("", u.Build, to) == 0).Kb
            : updates.Where(u => VersionOrder.Compare("", u.Build, to) > 0 && u.Build.Split('.').Take(2).SequenceEqual(version.Split('.').Take(2))).OrderBy(u => u.Build, Comparer<string>.Create((a, b) => VersionOrder.Compare("", a, b))).FirstOrDefault().Kb;

    /// <summary>Warum eine Lücke weg ist: Programm aktualisiert oder nicht mehr da. null: Dieselbe Version ist noch da, nur die Quelle hat sich korrigiert; dann gab es die Lücke dort nie.</summary>
    internal static (string? Outcome, string? Version) Outcome(string old, IReadOnlyList<string>? installed)
        => installed is null or [] ? ("removed", null) : installed.Contains(old) ? (null, null)
            // Liegen mehrere Zweige nebeneinander (.NET 8 und 9), ist der Nachfolger der mit dem ähnlichsten Anfang.
            : ("updated", installed.MaxBy(v => old.Split('.').Zip(v.Split('.')).TakeWhile(x => x.First == x.Second).Count()));

    /// <summary>Wo der Agent das Programm gefunden hat, z. B. der Schlüssel in der Registrierung.</summary>
    internal static string? Place(string kind, string key)
    {
        if (kind == "package") return "Paketdatenbank des Systems";
        if (kind != "installed" || key.Split('|') is not [var root, var sub, ..]) return null;
        const string uninstall = @"Microsoft\Windows\CurrentVersion\Uninstall\";
        return root == "HKLM64" ? @"HKLM\SOFTWARE\" + uninstall + sub : root == "HKLM32" ? @"HKLM\SOFTWARE\WOW6432Node\" + uninstall + sub
            : root.StartsWith("HKU:", StringComparison.Ordinal) ? $@"HKU\{root[4..]}\SOFTWARE\" + uninstall + sub : null;
    }

    private static T? Read<T>(string? json) where T : class
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    /// <summary>Alles, was am Gerät noch da ist, auch wenn der Abgleich es nicht mehr als eigenes Programm zählt.</summary>
    internal static HashSet<string> Present(IReadOnlyList<SoftwareDto> software, IReadOnlyList<FoundProgramDto> found)
        => [.. software.Select(s => s.Id + (s.User is null ? "" : "|" + s.User) + "\n" + s.Version), .. found.SelectMany(f => (f.Others ?? []).Prepend(f.Path).Select(p => $"file|{p}\n{f.Version}"))];

    private static async Task SaveAsync(BastionDbContext db, AgentEntity agent, List<Target> targets, List<Hit> hits, HashSet<string> present, DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var old = await db.VulnFindings.AsNoTracking().Join(db.VulnPrograms.Where(p => p.AgentId == agent.Id), f => f.ProgramId, p => p.Id, (f, p) => new { p.Key, p.Group, p.Name, p.Version, p.IgnoredBy, f.Cve, f.FirstSeenUtc }).ToListAsync(ct);
        var seen = old.GroupBy(o => (o.Group, o.Cve)).ToDictionary(g => g.Key, g => g.Min(o => o.FirstSeenUtc));
        // Die Prüfung am Gerät gilt weiter, solange dieselbe Version da ist. Der nächste Scan prüft sie neu.
        var checks = await db.VulnPrograms.AsNoTracking().Where(p => p.AgentId == agent.Id && p.CheckState != null).ToDictionaryAsync(p => (p.Key, p.Version), ct);
        await db.VulnPrograms.Where(p => p.AgentId == agent.Id).ExecuteDeleteAsync(ct);
        var programs = hits.Select(h => (Hit: h, Row: new VulnProgramEntity
        {
            AgentId = agent.Id, Key = h.Target.Key, Name = h.Target.Name, Group = h.Target.Group, Version = h.Target.Version, Publisher = h.Target.Publisher, Kind = h.Target.Kind, Path = h.Target.Path, Packages = h.Target.Packages,
            Match = h.Match, Certain = h.Certain, Places = h.Target.Places is { Count: > 0 } places ? string.Join('\n', places) : null, IgnoredBy = h.Target.Ignored?.Folder.Path, IgnoredScope = h.Target.Ignored?.Key,
        })).ToList();
        foreach (var (_, row) in programs)
            if (checks.TryGetValue((row.Key, row.Version), out var check)) (row.CheckState, row.CheckSteps, row.CheckedUtc) = (check.CheckState, check.CheckSteps, check.CheckedUtc);
        db.VulnPrograms.AddRange(programs.Select(p => p.Row));
        await db.SaveChangesAsync(ct);
        // Eine Lücke, die es in der Tabelle der Lücken nicht gibt, ließe sich nicht anzeigen.
        var wanted = hits.SelectMany(h => h.Ranges).Select(r => r.Cve).Distinct().ToArray();
        var known = (await db.VulnCves.Where(c => wanted.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var still = hits.SelectMany(h => h.Ranges.Where(r => known.Contains(r.Cve)).Select(r => (h.Target.Group, r.Cve))).ToHashSet();
        var installed = targets.GroupBy(t => t.Group).ToDictionary(g => g.Key, g => g.Select(t => t.Version).ToList());
        // Was nur noch in einem ignorierten Ordner lag oder unverändert da ist und seit einer Korrektur nicht mehr zählt, hat niemand behoben.
        db.VulnHistory.AddRange(old.Where(o => o.IgnoredBy is null && !still.Contains((o.Group, o.Cve)) && !present.Contains(o.Key + "\n" + o.Version)).DistinctBy(o => (o.Group, o.Cve))
            .Select(o => (Old: o, Now: Outcome(o.Version, installed.GetValueOrDefault(o.Group)))).Where(x => x.Now.Outcome is not null).Select(x =>
        {
            var (o, (outcome, version)) = x;
            return new VulnHistoryEntity { AgentId = agent.Id, Cve = o.Cve, Name = o.Name, Group = o.Group, Version = o.Version, NewVersion = version, Outcome = outcome!, FirstSeenUtc = seen[(o.Group, o.Cve)], GoneUtc = now };
        }));
        await db.SaveChangesAsync(ct);
        var connection = (Npgsql.NpgsqlConnection)db.Database.GetDbConnection();
        await using (var writer = await connection.BeginBinaryImportAsync("copy vuln_findings (program_id, cve, feed, fixed_version, last_version, note, condition, first_seen_utc) from stdin (format binary)", ct))
        {
            foreach (var (hit, row) in programs)
                foreach (var r in hit.Ranges.Where(r => known.Contains(r.Cve)))
                {
                    await writer.StartRowAsync(ct);
                    await writer.WriteAsync(row.Id, NpgsqlTypes.NpgsqlDbType.Bigint, ct);
                    await writer.WriteAsync(r.Cve, NpgsqlTypes.NpgsqlDbType.Bigint, ct);
                    await writer.WriteAsync(r.Feed, NpgsqlTypes.NpgsqlDbType.Smallint, ct);
                    foreach (var text in new[] { r.ToInclusive ? null : r.To, r.ToInclusive ? r.To : null, r.Note, r.Condition })
                        if (text is null) await writer.WriteNullAsync(ct); else await writer.WriteAsync(text, NpgsqlTypes.NpgsqlDbType.Text, ct);
                    await writer.WriteAsync(seen.TryGetValue((row.Group, r.Cve), out var first) ? first.ToUniversalTime() : now, NpgsqlTypes.NpgsqlDbType.TimestampTz, ct);
                }
            await writer.CompleteAsync(ct);
        }
        var unsupported = DistroFeeds.Of(agent.OsPlatform, agent.OsDescription) is null ? $"Für „{agent.OsDescription}“ kennt Bastion keine Liste der Schwachstellen. Geprüft werden nur bekannte Programme aus fremden Quellen." : null;
        await db.Database.ExecuteSqlAsync($"""
            insert into vuln_scans (agent_id, checked_utc, unsupported) values ({agent.Id}, {now}, {unsupported})
            on conflict (agent_id) do update set checked_utc = excluded.checked_utc, unsupported = excluded.unsupported
            """, ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }
}
