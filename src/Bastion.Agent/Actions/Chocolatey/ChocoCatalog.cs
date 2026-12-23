using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Extensions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Chocolatey;

/// <summary>
/// Vergleicht Programme, die nicht über Chocolatey kamen, mit den Paketquellen.
/// „choco outdated“ kennt nur eigene Pakete, deshalb fragt der Agent je Programm „choco info“. Antworten bleiben gespeichert, damit die
/// Paketquellen nur selten gefragt werden.
/// </summary>
/// <param name="info">Ausgabe von „choco info“ zu einem Paket.</param>
internal sealed partial class ChocoCatalog(string file, Func<string, Task<string>> info, Func<DateTimeOffset>? clock = null)
{
    /// <summary>So lange fragt ein Suchlauf höchstens nach, der Rest folgt beim nächsten.</summary>
    internal static readonly TimeSpan Budget = TimeSpan.FromMinutes(4), HitAge = TimeSpan.FromHours(20), MissAge = TimeSpan.FromDays(14);

    /// <param name="Title">null = dieses Paket gibt es nicht.</param>
    internal sealed record Entry(string? Title, string? Version, DateTimeOffset At);

    private readonly Lock _gate = new();
    private Dictionary<string, Entry>? _known;
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;

    // ---------- Vom Programmnamen zum Paket ----------

    /// <summary>Verbreitete Programme, deren Paket anders heißt als sie selbst.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["vlcmediaplayer"] = "vlc", ["microsoftvisualstudiocode"] = "vscode", ["keepasspasswordsafe"] = "keepass", ["zoomworkplace"] = "zoom", ["puttyrelease"] = "putty",
        ["oraclevmvirtualbox"] = "virtualbox", ["oraclevirtualbox"] = "virtualbox", ["microsoftpowertoys"] = "powertoys",
    };

    /// <summary>Hier laufen mehrere Versionen nebeneinander, die neueste ersetzt die installierte nicht.</summary>
    private static readonly HashSet<string> SideBySide = new(StringComparer.Ordinal) { "python", "php", "ruby", "postgresql", "nodejs", "golang", "mysql", "mariadb" };

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")] private static partial Regex Brackets();
    [GeneratedRegex(@"(?<=^|\s)(v?\d+(\.\d+)+\S*|x64|x86|amd64|arm64|win64|win32|(32|64)[- ]?bit|version|[a-z]{2}-[a-z]{2})(?=\s|$)", RegexOptions.IgnoreCase)] private static partial Regex Noise();
    [GeneratedRegex(@"[^a-z0-9]")] private static partial Regex NotPlain();

    /// <summary>„Muster-Editor 2.1 (x64 de)“ → „Muster-Editor“</summary>
    internal static string Clean(string name) => Regex.Replace(Noise().Replace(Brackets().Replace(name, " "), " "), @"\s+", " ").Trim(' ', '-', ',', '.');

    private static string Plain(string text) => NotPlain().Replace(text.ToLowerInvariant().Replace("+", "plus"), "");

    /// <summary>Name ohne vorangestellten Hersteller: „Mozilla Firefox“ von Mozilla → „Firefox“.</summary>
    private static string? WithoutVendor(string clean, string? publisher)
    {
        var space = clean.IndexOf(' ');
        return space > 0 && publisher?.Split(' ', ',')[0] is { Length: > 2 } vendor && clean[..space].Equals(vendor, StringComparison.OrdinalIgnoreCase) ? clean[(space + 1)..] : null;
    }

    /// <summary>Mögliche Pakete, das wahrscheinlichste zuerst. Leer, wenn Raten keinen Sinn hat.</summary>
    internal static List<string> Candidates(SourceProgram app)
    {
        var clean = Clean(app.Name);
        var plain = Plain(clean);
        if (Aliases.TryGetValue(plain, out var alias)) return [alias];
        // Von Microsoft kommen vor allem Laufzeiten und Bestandteile von Windows, RustDesk und Bastion pflegt Bastion selbst.
        if (plain.Length < 3 || plain.All(char.IsDigit) || app.Publisher?.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) == true
            || plain.StartsWith("bastion", StringComparison.Ordinal) || plain == "rustdesk") return [];
        var hyphen = string.Join('-', clean.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries).Select(Plain).Where(w => w.Length > 0));
        var list = new List<string> { plain, hyphen };
        if (WithoutVendor(clean, app.Publisher) is { } rest && Plain(rest) is { Length: >= 3 } r) list.Add(r);
        return list.Distinct().Where(c => c.Length <= 100).ToList();
    }

    /// <summary>Ist das Paket sicher dasselbe Programm? Der Titel muss passen und die Versionen müssen gleich zählen.</summary>
    internal static bool IsSure(SourceProgram app, string package, Entry entry)
    {
        var clean = Clean(app.Name);
        var title = Plain(Clean(entry.Title!));
        var named = Aliases.GetValueOrDefault(Plain(clean)) == package || title == Plain(clean) || WithoutVendor(clean, app.Publisher) is { } rest && title == Plain(rest);
        if (!named || SideBySide.Contains(package) || !LooseVersion.Comparable(entry.Version, app.Version)) return false;
        // „2024.1“ gegen „24.1“: Der Hersteller zählt anders als das Paket.
        return Year(entry.Version!) == Year(app.Version!);
        static bool Year(string v) => int.TryParse(v.TrimStart('v', 'V').Split('.')[0], out var n) && n is >= 1990 and < 2100;
    }

    /// <summary>Korrigierte Pakete hängen ein Datum an die Version („1.2.3.20240131“), das Programm darin bleibt gleich.</summary>
    internal static string PlainVersion(string version) => Regex.Replace(version, @"(?<=^\d+(\.\d+){2})\.(19|20)\d{6,8}$", "");

    // ---------- Abfrage ----------

    [GeneratedRegex(@"^\s*Title: (?<title>.*?) \| Published:", RegexOptions.Multiline)] private static partial Regex TitleLine();

    /// <summary>Ausgabe von „choco info“: null = Antwort unbrauchbar, Title null = gibt es nicht.</summary>
    internal static (string? Title, string? Version)? ParseInfo(string output, string package)
    {
        var text = output.Replace("\r", "");
        var head = Regex.Match(text, $@"^{Regex.Escape(package)} (?<version>\d\S*)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (head.Success && TitleLine().Match(text) is { Success: true } title)
            return title.Groups["title"].Value.Contains("deprecated", StringComparison.OrdinalIgnoreCase) ? (null, null) : (title.Groups["title"].Value.Trim(), PlainVersion(head.Groups["version"].Value));
        return Regex.IsMatch(text, @"^0 packages found", RegexOptions.Multiline) ? (null, null) : null;
    }

    /// <summary>Version aus „choco info“, wie die Quelle sie führt.</summary>
    internal static string? RawVersion(string output, string package)
        => ParseInfo(output, package) is { Title: not null } ? Regex.Match(output.Replace("\r", ""), $@"^{Regex.Escape(package)} (?<version>\d\S*)", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups["version"].Value : null;

    private const string Silent = "Chocolatey: Eine Paketquelle hat nicht geantwortet. Der Vergleich folgt beim nächsten Suchlauf.";

    private async Task<(string? Title, string? Version)?> AskAsync(string package)
    {
        if (ParseInfo(await info(package), package) is not { } found) return null;
        lock (_gate) { Load()[package] = new(found.Title, found.Version, Now); Save(); }
        return found;
    }

    /// <summary>Fragt ein Paket vor der Übernahme neu ab. Gibt die Fehlermeldung zurück oder null.</summary>
    public async Task<string?> UpdateAsync(string package) => await AskAsync(package) is { } found ? found.Title is null ? $"{package} gibt es in den Paketquellen nicht mehr." : null : Silent;

    /// <summary>Diese Pakete gibt es. Ein gemerktes „gibt es nicht“ gilt dann nicht mehr.</summary>
    public void Exists(IEnumerable<string> packages)
    {
        lock (_gate) foreach (var package in packages) if (Load().TryGetValue(package.ToLowerInvariant(), out var e) && e.Title is null) _known!.Remove(package.ToLowerInvariant());
    }

    private Entry? Known(string package)
    {
        lock (_gate) return Load().TryGetValue(package, out var e) && Now - e.At < (e.Title is null ? MissAge : HitAge) ? e : null;
    }

    /// <summary>Fragt nach, was noch nicht bekannt ist. Gibt einen Hinweis zurück, wenn das Verzeichnis nicht antwortet.</summary>
    public async Task<string?> RefreshAsync(IReadOnlyList<SourceProgram> programs, IReadOnlyList<SourcePackage> packages, Action<int, int>? progress = null)
    {
        // Was eine andere Quelle schon aktuell hält, kommt zuletzt: Dort ist die Übernahme nur eine Möglichkeit.
        var open = programs.Where(p => p.AllUsers && !IsInstalled(p, packages)).OrderBy(p => p.UpdatedElsewhere).ToList();
        var end = Now + Budget;
        for (var n = 0; n < open.Count; n++)
        {
            foreach (var package in Candidates(open[n]))
            {
                if (Known(package) is { } known) { if (known.Title is not null) break; continue; }
                if (Now > end) return null;
                progress?.Invoke(n + 1, open.Count);
                if (await AskAsync(package) is not { } found) return Silent;
                if (found.Title is not null) break;
            }
        }
        return null;
    }

    // ---------- Ergebnis ----------

    private static string? InstalledPackage(SourceProgram app, IReadOnlyList<SourcePackage> packages)
        => Candidates(app).FirstOrDefault(c => packages.Any(a => a.Id.Equals(c, StringComparison.OrdinalIgnoreCase)));

    private static bool IsInstalled(SourceProgram app, IReadOnlyList<SourcePackage> packages) => InstalledPackage(app, packages) is not null;

    /// <summary>Was über die Programme bekannt ist, ohne nachzufragen.</summary>
    public List<SourceMatch> Matches(IReadOnlyList<SourceProgram> programs, IReadOnlyList<SourcePackage> packages)
    {
        var list = new List<SourceMatch>();
        foreach (var app in programs.Where(p => p.AllUsers))
        {
            if (InstalledPackage(app, packages) is { } installed) { list.Add(new(app.Id, installed, app.Name, app.Version, "", true, false, Managed: true, null)); continue; }
            var hit = Candidates(app).Select(c => (Package: c, Entry: Known(c))).FirstOrDefault(x => x.Entry?.Title is not null);
            if (hit.Entry is not { } entry) continue;
            var sure = IsSure(app, hit.Package, entry);
            list.Add(new(app.Id, hit.Package, app.Name, app.Version, entry.Version!, sure, sure && LooseVersion.IsNewer(entry.Version, app.Version), false, entry.Title));
        }
        // Zwei Programme und ein Paket: Welches davon es ersetzt, ist offen.
        var twice = list.GroupBy(m => m.Package).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return list.Select(m => !m.Managed && twice.Contains(m.Package) ? m with { Sure = false, Newer = false } : m).ToList();
    }

    // ---------- Übernahme ----------

    /// <summary>
    /// Installiert das Paket über das vorhandene Programm. Ist schon dieselbe Version da, trägt Chocolatey es nur ein (-n), ohne das
    /// Installationsprogramm zu starten.
    /// </summary>
    public async Task<string?> AdoptAsync(string package, Func<IReadOnlyList<SourceProgram>> programs, IReadOnlyList<SourcePackage> packages, Func<string[], Task<int>> run, Action<string> note)
    {
        var before = programs();
        var fits = Matches(before, packages).Where(m => !m.Managed && m.Package.Equals(package, StringComparison.OrdinalIgnoreCase)).ToList();
        if (fits.Count == 0) return "Dieses Paket passt zu keinem installierten Programm mehr. Bitte neu suchen.";
        if (fits.Count > 1) return $"{package} passt zu mehreren Programmen: {string.Join(", ", fits.Select(f => f.Name))}. Bitte erst eines davon deinstallieren.";
        var match = fits[0];
        if (LooseVersion.IsNewer(match.Installed, match.Latest)) return $"Installiert ist {match.Installed}, Chocolatey hat nur {match.Latest}. Eine Übernahme würde das Programm zurücksetzen.";
        var same = LooseVersion.Comparable(match.Installed, match.Latest) && !LooseVersion.IsNewer(match.Latest, match.Installed);
        if (same) note("Die Version ist schon installiert. Chocolatey trägt das Programm nur ein, ohne es neu zu installieren.");
        var code = await run(["install", match.Package, .. ChocoSource.Always, .. same ? new[] { "-n" } : []]);
        if (code is not (0 or 1641 or 3010)) return $"choco meldet {code}. Die Ausgabe nennt den Grund.";
        if (same) return null;
        var old = before.First(p => p.Id == match.Program);
        var after = programs();
        var name = Plain(Clean(old.Name));
        // Steht der alte Eintrag unverändert da und ein neuer daneben, hat das Paket ein zweites Programm angelegt.
        var added = after.FirstOrDefault(p => p.AllUsers && Plain(Clean(p.Name)) == name && before.All(b => b.Id != p.Id));
        if (added is not null && after.Any(p => p.Id == old.Id && p.Version == old.Version))
            return $"{old.Name} {old.Version} ist noch da, daneben wurde {added.Name} {added.Version} installiert. Bitte die alte Fassung deinstallieren.";
        return null;
    }

    // ---------- Speicher ----------

    private Dictionary<string, Entry> Load()
    {
        if (_known is not null) return _known;
        try { if (File.Exists(file)) _known = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return _known ??= [];
    }

    private void Save()
    {
        foreach (var old in _known!.Where(e => Now - e.Value.At > MissAge).Select(e => e.Key).ToList()) _known!.Remove(old);
        try { File.WriteAllText(file, JsonSerializer.Serialize(_known)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
