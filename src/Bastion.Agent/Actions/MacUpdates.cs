using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Weitere Updates auf dem Mac (ab 0.67.0): macOS über softwareupdate, Apps ohne Homebrew im Vergleich mit dessen Katalog und
/// Apps mit eigenem Updater (Sparkle). Microsoft-Programme laufen über <see cref="MicrosoftAutoUpdate"/>. Der App Store ist nicht dabei.
/// </summary>
internal static partial class MacUpdates
{
    private const string CatalogUrl = "https://formulae.brew.sh/api/cask.json";
    private const int MaxCatalog = 60 * 1024 * 1024, MaxFeed = 2 * 1024 * 1024, MaxFeeds = 60;

    // ---------- macOS ----------

    internal sealed record SystemUpdate(string Label, string Title, string? Version, bool Restart);

    /// <summary>
    /// „softwareupdate --list“: je Update eine Zeile „* Label: …“ und darunter „Title: …, Version: …, Size: …, Recommended: YES, Action: restart,“.
    /// </summary>
    internal static List<SystemUpdate> ParseSoftwareUpdate(string output)
    {
        var list = new List<SystemUpdate>();
        string? label = null;
        foreach (var line in output.Replace("\r", "").Split('\n').Select(l => l.Trim()))
        {
            if (LabelLine().Match(line) is { Success: true } m) { label = m.Groups[1].Value.Trim(); continue; }
            if (label is null || !line.StartsWith("Title:", StringComparison.Ordinal)) continue;
            string? Field(string name) => Regex.Match(line, $@"(?:^|, ){name}: (.*?)(?=, [A-Z][A-Za-z]+: |,?$)") is { Success: true } f ? f.Groups[1].Value.Trim() : null;
            list.Add(new SystemUpdate(label, Field("Title") is { Length: > 0 } t ? t : label, Field("Version"), Field("Action") is "restart" or "shut down"));
            label = null;
        }
        return list;
    }

    [GeneratedRegex(@"^\*\s*(?:Label:\s*)?(.+)$")] private static partial Regex LabelLine();

    internal static string SystemId(string label) => "macos:" + Regex.Replace(label, "[^A-Za-z0-9.+_-]+", "-").Trim('-');

    public static async Task<List<SystemUpdate>> SystemAsync()
    {
        var (code, output) = await UnixPackages.RunAsync("/usr/sbin/softwareupdate", ["--list"], TimeSpan.FromMinutes(10));
        return code == 0 ? ParseSoftwareUpdate(output) : throw new InvalidOperationException($"softwareupdate meldet {code}.");
    }

    internal static ExtraUpdateDto ToDto(SystemUpdate u) => new(SystemId(u.Label), u.Title, "macos", null, u.Version, u.Restart ? null : "install",
        u.Restart ? "Dieses Update braucht das Kennwort des Benutzers und einen Neustart. Bitte am Mac unter Systemeinstellungen, Allgemein, Softwareupdate installieren." : null, u.Restart);

    public static async Task<string?> InstallSystemAsync(string id, OutputLog log)
    {
        // Frisch suchen: Die Bezeichnung kommt von macOS und nicht aus dem Auftrag.
        if ((await SystemAsync()).FirstOrDefault(u => SystemId(u.Label) == id) is not { } update) return "macOS bietet dieses Update nicht mehr an.";
        if (update.Restart) return "Dieses Update geht nur am Mac selbst, es braucht das Kennwort und einen Neustart.";
        var (code, _) = await log.RunAsync(new System.Diagnostics.ProcessStartInfo("/usr/sbin/softwareupdate") { ArgumentList = { "--install", update.Label } }, TimeSpan.FromHours(1));
        if (code != 0) return $"softwareupdate meldet {code}.";
        return (await SystemAsync()).Any(u => u.Label == update.Label) ? "macOS bietet das Update weiter an, es wurde nicht eingespielt." : null;
    }

    // ---------- Installierte Apps ----------

    /// <param name="Store">Aus dem App Store, der aktualisiert sie selbst.</param>
    internal sealed record App(string Path, string Name, string? BundleId, string? Version, string? Build, string? Feed, bool Store, string? Cask, string? SoftwareId = null);

    public static List<App> Apps()
        => MacSoftware.List().Where(s => s.Location is { } l && l.EndsWith(".app", StringComparison.OrdinalIgnoreCase)).Select(s =>
        {
            var info = PropertyList.ReadFile(Path.Combine(s.Location!, "Contents", "Info.plist"));
            string? Text(string key) => info?.GetValueOrDefault(key) as string;
            return new App(s.Location!, s.Name, Text("CFBundleIdentifier"), Text("CFBundleShortVersionString"), Text("CFBundleVersion"), Text("SUFeedURL"),
                File.Exists(Path.Combine(s.Location!, "Contents", "_MASReceipt", "receipt")), s.Id.StartsWith("cask|", StringComparison.Ordinal) ? s.Id[5..] : null, s.Id);
        }).Where(a => a.BundleId?.StartsWith("com.apple.", StringComparison.Ordinal) != true).ToList();

    // ---------- Katalog von Homebrew ----------

    internal sealed record Cask(string Token, string? Version, List<string>? Name, bool Deprecated, bool Disabled, List<Dictionary<string, JsonElement>>? Artifacts);

    /// <summary>Ein Eintrag des Katalogs, den der Vergleich braucht: Dateiname der App, Kennungen und ob ein Installationspaket nötig ist.</summary>
    internal sealed record CatalogApp(string Token, string Version, string File, HashSet<string> BundleIds, bool Simple);

    internal static IEnumerable<CatalogApp> ReadCatalog(IEnumerable<Cask?> casks)
    {
        foreach (var c in casks)
        {
            // Nebenlinien wie firefox@beta und Einträge ohne feste Version taugen nicht zum Vergleich.
            if (c is null || c.Deprecated || c.Disabled || c.Token.Contains('@') || !UnixPackages.ValidName(c.Token) || c.Version is null or "latest" || c.Artifacts is null) continue;
            var files = new List<string>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var simple = true;
            foreach (var (kind, value) in c.Artifacts.SelectMany(a => a))
            {
                if (kind == "app" && value.ValueKind == JsonValueKind.Array)
                    files.AddRange(value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => Path.GetFileName(v.GetString()!)));
                else if (kind is "pkg" or "installer" or "preflight" or "postflight" or "suite") simple = false;
                else if (kind == "uninstall" && value.ValueKind == JsonValueKind.Array)
                    foreach (var entry in value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object))
                        if (entry.TryGetProperty("quit", out var quit)) ids.UnionWith(Strings(quit));
            }
            if (files.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1) yield return new CatalogApp(c.Token, c.Version.Split(',')[0], files[0], ids, simple);
        }
    }

    private static IEnumerable<string> Strings(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => [e.GetString()!],
        JsonValueKind.Array => e.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!),
        _ => [],
    };

    private static readonly JsonSerializerOptions CatalogJson = new(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };

    internal static List<CatalogApp> ParseCatalog(byte[] json) => ReadCatalog(JsonSerializer.Deserialize<List<Cask?>>(json, CatalogJson) ?? []).ToList();

    private static (List<CatalogApp> Apps, DateTime At)? _catalog;

    private static async Task<List<CatalogApp>> CatalogAsync(PublicFetch http)
    {
        if (_catalog is { } c && DateTime.UtcNow - c.At < TimeSpan.FromHours(20)) return c.Apps;
        var apps = ParseCatalog(await http.GetAsync(CatalogUrl, MaxCatalog, TimeSpan.FromMinutes(5)));
        _catalog = (apps, DateTime.UtcNow);
        return apps;
    }

    /// <summary>Passender Eintrag zu einer App ohne Homebrew; null bei keinem oder mehreren Treffern und wenn die Kennung nicht passt.</summary>
    internal static CatalogApp? Match(App app, ILookup<string, CatalogApp> byFile)
    {
        var hits = byFile[Path.GetFileName(app.Path)].Where(c => c.BundleIds.Count == 0 || app.BundleId is not null && c.BundleIds.Contains(app.BundleId)).Take(2).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    internal static bool Outdated(App app, CatalogApp entry) => LooseVersion.IsNewer(entry.Version, app.Version) && !string.Equals(entry.Version, app.Build, StringComparison.Ordinal);

    // ---------- Sparkle ----------

    /// <summary>Neueste Version aus der Update-Liste einer App; Vorabversionen (eigener Kanal) und solche für neueres macOS zählen nicht.</summary>
    internal static (string Build, string Shown)? ParseAppcast(byte[] xml, Version macos)
    {
        XNamespace sparkle = "http://www.andymatuschak.org/xml-namespaces/sparkle";
        using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxFeed });
        (string Build, string Shown)? best = null;
        foreach (var item in XDocument.Load(reader).Descendants("item").Take(500))
        {
            if (!string.IsNullOrWhiteSpace(item.Element(sparkle + "channel")?.Value)) continue;
            if (Version.TryParse(item.Element(sparkle + "minimumSystemVersion")?.Value.Trim() is { Length: > 0 } min ? min.Contains('.') ? min : min + ".0" : "0.0", out var needs) && needs > macos) continue;
            var enclosure = item.Element("enclosure");
            if (enclosure?.Attribute(sparkle + "os")?.Value is { } os && os != "macos") continue;
            var build = (item.Element(sparkle + "version")?.Value ?? enclosure?.Attribute(sparkle + "version")?.Value)?.Trim();
            if (string.IsNullOrEmpty(build)) continue;
            var shown = (item.Element(sparkle + "shortVersionString")?.Value ?? enclosure?.Attribute(sparkle + "shortVersionString")?.Value)?.Trim();
            if (best is null || LooseVersion.IsNewer(build, best.Value.Build)) best = (build, string.IsNullOrEmpty(shown) ? build : shown);
        }
        return best;
    }

    /// <param name="compared">Bekommt die Kennungen aller Apps, deren neueste Version bekannt ist, auch der aktuellen.</param>
    public static async Task<List<ExtraUpdateDto>> AppsAsync(IReadOnlySet<string> brewOutdated, List<string> notes, HashSet<string> compared)
    {
        AppSwap.Recover();
        var list = new List<ExtraUpdateDto>();
        using var http = new PublicFetch();
        // App-Store-Apps meldet der App Store, was Homebrew schon als veraltet kennt, steht dort.
        var apps = Apps().Where(a => !a.Store && (a.Cask is null || !brewOutdated.Contains(a.Cask))).ToList();
        // Word, Teams und Co. meldet Microsoft AutoUpdate. Edge gehört nicht dazu und wird wie jede andere App verglichen.
        foreach (var app in apps.Where(a => MicrosoftAutoUpdate.Covers(a.Name)).ToList())
        {
            apps.Remove(app);
            if (app.SoftwareId is { } id) compared.Add(id);
        }
        ILookup<string, CatalogApp>? catalog = null;
        try { catalog = (await CatalogAsync(http)).ToLookup(c => c.File, StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException) { notes.Add("Der Katalog von Homebrew ist nicht erreichbar: " + ex.Message); }
        var brew = UnixPackages.BrewPath() is not null;
        var feeds = new List<App>();
        foreach (var app in apps)
        {
            if (app.Cask is null && catalog is not null && Match(app, catalog) is { } entry)
            {
                if (app.SoftwareId is { } id && LooseVersion.Comparable(entry.Version, app.Version)) compared.Add(id);
                if (Outdated(app, entry))
                    list.Add(new ExtraUpdateDto("adopt:" + entry.Token, app.Name, "brewadopt", app.Version, entry.Version, brew && entry.Simple ? "adopt" : null,
                        !brew ? "Mit Homebrew ließe sich diese App über Bastion aktualisieren, es ist hier aber nicht installiert."
                        : entry.Simple ? null : "Diese App bringt ein eigenes Installationsprogramm mit und lässt sich nicht übernehmen.", App: app.SoftwareId));
                continue;
            }
            if (app.Feed is not null) feeds.Add(app);
        }
        var macos = Environment.OSVersion.Version;
        var found = new ExtraUpdateDto?[Math.Min(feeds.Count, MaxFeeds)];
        await Parallel.ForAsync(0, found.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, _) =>
        {
            var app = feeds[i];
            try
            {
                if (ParseAppcast(await http.GetAsync(app.Feed!, MaxFeed, TimeSpan.FromSeconds(15)), macos) is not { } newest) return;
                if (app.SoftwareId is { } id && LooseVersion.Comparable(newest.Build, app.Build)) lock (compared) compared.Add(id);
                if (LooseVersion.IsNewer(newest.Build, app.Build))
                    found[i] = new ExtraUpdateDto("sparkle:" + app.BundleId, app.Name, "sparkle", app.Version ?? app.Build, newest.Shown, null, "Die App aktualisiert sich selbst, sobald sie am Mac geöffnet wird.", App: app.SoftwareId);
            }
            // Eine einzelne App mit kaputter oder unerlaubter Adresse ist kein Fehler des Suchlaufs.
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or XmlException or IOException) { }
        });
        list.AddRange(found.OfType<ExtraUpdateDto>());
        return list;
    }

    /// <summary>
    /// App in Homebrew übernehmen. --adopt lehnt eine ältere Version ab, deshalb ersetzt Homebrew das Programm (--force).
    /// Einstellungen und Daten liegen außerhalb des Programms und bleiben.
    /// </summary>
    public static async Task<string?> AdoptAsync(string token, OutputLog log, QuitMode quit = QuitMode.Leave)
    {
        AppSwap.Recover();
        log.Line("Der Katalog von Homebrew wird geprüft …");
        using var http = new PublicFetch();
        List<CatalogApp> all;
        try { all = await CatalogAsync(http); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException) { return "Der Katalog von Homebrew ist nicht erreichbar: " + ex.Message; }
        var catalog = all.ToLookup(c => c.File, StringComparer.OrdinalIgnoreCase);
        var app = Apps().FirstOrDefault(a => a.Cask is null && !a.Store && Match(a, catalog)?.Token == token);
        if (app is null || Match(app, catalog) is not { Simple: true } entry) return "Diese App ist nicht mehr da oder lässt sich nicht übernehmen.";
        if (!Outdated(app, entry)) return "Diese App ist inzwischen aktuell.";
        if (Path.GetDirectoryName(app.Path) != "/Applications") return $"{app.Name} liegt nicht direkt im Ordner „Programme“. Homebrew würde eine zweite App daneben anlegen.";
        log.Line($"{app.Name} {app.Version} wird durch Version {entry.Version} ersetzt.");
        if (quit == QuitMode.Leave && await RunningAsync(app.Path)) return $"{app.Name} ist gerade geöffnet. Bitte erst schließen oder „Beenden, aktualisieren, starten“ wählen.";
        // Erst laden, dann beenden: So ist die App nur kurz zu, und ohne Verbindung bleibt sie offen.
        if (await UnixPackages.FetchCaskAsync(token, log) is { } problem) return problem;
        return await AppRestart.RunAsync(app.Name, new MacAppControl(app.Path), quit, async () =>
            // Ein Dienst oder ein anderer Benutzer kann die App noch offen halten.
            quit != QuitMode.Leave && await RunningAsync(app.Path) ? $"{app.Name} läuft noch im Hintergrund. Es wurde nichts geändert." : await UnixPackages.AdoptCaskAsync(token, app.Path, log), log.Line);
    }

    private static async Task<bool> RunningAsync(string bundle)
    {
        var (_, output) = await UnixPackages.RunAsync("/bin/ps", ["-axo", "comm="], TimeSpan.FromSeconds(15));
        return output.Split('\n').Any(l => l.StartsWith(bundle + "/", StringComparison.Ordinal));
    }
}

/// <summary>
/// Microsoft AutoUpdate (msupdate) für Word, Excel, Outlook, Teams und die übrigen Microsoft-Programme auf dem Mac (ab 0.67.0).
/// Offene Programme schließt es nicht, das täte nur --terminate.
/// </summary>
internal static partial class MicrosoftAutoUpdate
{
    private const string Tool = "/Library/Application Support/Microsoft/MAU2.0/Microsoft AutoUpdate.app/Contents/MacOS/msupdate";

    /// <summary>Kennungen aus der Dokumentation von Microsoft mit Name und Datei der App.</summary>
    private static readonly Dictionary<string, (string Name, string? File)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MSau04"] = ("Microsoft AutoUpdate", null), ["MSWD2019"] = ("Microsoft Word", "Microsoft Word"), ["XCEL2019"] = ("Microsoft Excel", "Microsoft Excel"),
        ["PPT32019"] = ("Microsoft PowerPoint", "Microsoft PowerPoint"), ["OPIM2019"] = ("Microsoft Outlook", "Microsoft Outlook"), ["ONMC2019"] = ("Microsoft OneNote", "Microsoft OneNote"),
        ["ONDR18"] = ("OneDrive", "OneDrive"), ["TEAMS10"] = ("Microsoft Teams (klassisch)", "Microsoft Teams classic"), ["TEAMS21"] = ("Microsoft Teams", "Microsoft Teams"),
        ["IMCP01"] = ("Unternehmensportal", "Company Portal"), ["MSRD10"] = ("Windows App", "Windows App"), ["MSFB16"] = ("Skype for Business", "Skype for Business"),
        ["WDAV00"] = ("Microsoft Defender", "Microsoft Defender"), ["WDAVCONSUMER"] = ("Microsoft Defender", "Microsoft Defender"), ["MSCP10"] = ("Microsoft Copilot", "Copilot"),
        ["MSRH01"] = ("Remote Help", "Microsoft Remote Help"), ["MSQA01"] = ("Quick Assist", null), ["OLIC02"] = ("Microsoft-Lizenzhilfe", null), ["WDAVSHIM"] = ("Microsoft Defender Shim", null),
    };

    public static bool Installed => OperatingSystem.IsMacOS() && File.Exists(Tool);

    /// <summary>Wo die App zu einer Kennung liegt; null, wenn es nichts zu schließen gibt.</summary>
    public static string? BundleOf(string id) => Known.GetValueOrDefault(id).File is { } file ? $"/Applications/{file}.app" : null;

    /// <summary>Hat die letzte Abfrage geklappt? Sonst ist über diese Programme nichts bekannt.</summary>
    private static volatile bool _answered;

    /// <summary>Meldet Microsoft AutoUpdate die Updates dieser App?</summary>
    public static bool Covers(string app) => _answered && Installed && Known.Values.Any(k => k.File == app);

    [GeneratedRegex(@"\b\d+\.\d+(?:\.\d+)*\b")] private static partial Regex VersionText();

    /// <summary>
    /// Ausgabe von „msupdate --list“. Microsoft beschreibt ihr Format nicht, deshalb zählen nur die dokumentierten Kennungen
    /// und eine Versionsnummer in derselben Zeile.
    /// </summary>
    internal static List<(string Id, string? Version)> Parse(string output)
        => output.Split('\n').SelectMany(line => Known.Keys.Where(id => Regex.IsMatch(line, $@"(?<![A-Za-z0-9]){id}(?![A-Za-z0-9])", RegexOptions.IgnoreCase))
                .Select(id => (id, VersionText().Match(line) is { Success: true } m ? m.Value : null)))
            .DistinctBy(x => x.id).OrderBy(x => x.id == "MSau04" ? 0 : 1).ToList();

    public static async Task<List<AppVersionDto>> ScanAsync()
    {
        _answered = false;
        if (!Installed) return [];
        var (file, args, _) = await CommandAsync(["--list"]);
        var (code, output) = await UnixPackages.RunAsync(file, args, TimeSpan.FromMinutes(3));
        if (code != 0) return [];
        _answered = true;
        return Parse(output).Select(u =>
        {
            var (name, app) = Known[u.Id];
            var info = u.Id == "MSau04" ? PropertyList.ReadFile(Tool[..Tool.IndexOf("/MacOS/", StringComparison.Ordinal)] + "/Info.plist")
                : app is null ? null : PropertyList.ReadFile($"/Applications/{app}.app/Contents/Info.plist");
            // Der Dateiname ist auch der Name in der Software-Liste, darüber findet sie das Update.
            return new AppVersionDto(app ?? name, u.Id, info?.GetValueOrDefault("CFBundleShortVersionString") as string ?? "", u.Version ?? "neuere Version", "mau");
        }).ToList();
    }

    public static async Task<(PackageCommand? Command, string? Error)> UpgradeAsync(string id)
    {
        if (!Installed) return (null, "Microsoft AutoUpdate ist nicht installiert.");
        if (Known.Keys.FirstOrDefault(k => k.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { } known) return (null, "Unbekanntes Microsoft-Programm.");
        var (file, args, _) = await CommandAsync(["--install", "--apps", known, "--wait", "1200"]);
        return (new PackageCommand(file, args, "msupdate", c => c == 0), null);
    }

    /// <summary>msupdate gehört in die Sitzung des angemeldeten Benutzers; ist niemand da, läuft es als root.</summary>
    private static async Task<(string File, string[] Args, string? User)> CommandAsync(string[] args)
    {
        if (await UnixPackages.ConsoleUserAsync() is not { } user) return (Tool, args, null);
        var (code, uid) = await UnixPackages.RunAsync("/usr/bin/id", ["-u", user], TimeSpan.FromSeconds(5));
        return code != 0 ? (Tool, args, null) : ("/bin/launchctl", ["asuser", uid.Trim(), "/usr/bin/sudo", "-u", user, "-H", Tool, .. args], user);
    }
}
