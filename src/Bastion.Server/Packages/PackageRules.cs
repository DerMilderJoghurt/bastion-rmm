using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Patching;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Packages;

/// <summary>Ein Paket in einer Konfiguration.</summary>
/// <param name="Id">„winget:Mozilla.Firefox“, so wie der Agent es nennt.</param>
/// <param name="Version">null = immer die neueste.</param>
/// <param name="Parameters">Weitere Parameter für das Installationsprogramm. Sie können einen Lizenzschlüssel enthalten und gehören nie ins Protokoll.</param>
/// <param name="InstalledAs">Name, unter dem das Programm auf dem Gerät steht, wenn es jemand auf anderem Weg installiert hat. Sterne stehen für beliebigen Text.</param>
public sealed record ConfigPackage(string Id, string Name, string? Version = null, string? Parameters = null, string? InstalledAs = null);

/// <summary>Paketquelle, für die es im Patchmanagement einen eigenen Punkt gibt.</summary>
/// <param name="Managers">Womit die Kennungen der Pakete anfangen. Homebrew trennt Programme mit Fenster von denen fürs Terminal.</param>
public sealed record PackageSource(string Key, string Label, string Platform, IReadOnlyList<string> Managers)
{
    public bool Has(string? id) => id?.Split(':', 2) is [var manager, _] && Managers.Contains(manager);
    /// <summary>Nur winget und eigene Pakete können im Namen des angemeldeten Benutzers installieren.</summary>
    public bool AsUser => Key == "winget" || Own;
    /// <summary>Eigene Pakete: Die Dateien liegen in Bastion, einen Katalog dazu gibt es nicht.</summary>
    public bool Own => Key == OwnPackaging.Manager;
    public bool Windows => Platform == "windows";
    /// <summary>Alle Pakete der Systemquellen von Linux stehen im Katalog, den die Geräte schicken.</summary>
    public bool FromDevices => Key is "apt" or "dnf";
    /// <summary>Diese Verwalter liefern immer die neueste Version, eine ältere lässt sich nicht wählen.</summary>
    public bool Latest => Key is "brew" or "flatpak" or "snap";
    /// <summary>Ohne Katalog geht jede Suche über ein Gerät.</summary>
    public bool Slow => !Own && !CatalogPlan.Has(Key);
    /// <summary>Was am Gerät fehlt, wenn es diese Quelle dort nicht gibt.</summary>
    public string Tool => Key == "flatpak" ? "Flatpak" : Label;
    /// <summary>Name in der Mitte eines Worts, zum Beispiel „WinGet-Pakete“.</summary>
    public string Many => Own ? Label : Label + "-Pakete";
}

/// <summary>Was mit einem Paket auf einem Gerät passiert.</summary>
/// <param name="Action">install oder upgrade, null = übersprungen.</param>
/// <param name="Reason">Nur wenn übersprungen, siehe <see cref="PackageRules.Skips"/>.</param>
/// <param name="From">Installierte Version.</param>
/// <param name="To">Neue Version, null = die neueste, sie steht noch nicht fest.</param>
/// <param name="Note">Einzelheit zum Grund, zum Beispiel unter welchem Namen das Programm schon da ist.</param>
public sealed record PackageVerdict(string? Action, string? Reason = null, string? From = null, string? To = null, string? Note = null);

/// <summary>Regeln für Programmpakete im Patchmanagement (ab 0.99.0). Hier wird nur gerechnet, <see cref="PackageService"/> setzt es um.</summary>
public static partial class PackageRules
{
    public const string Install = "install", Upgrade = "upgrade", Uninstall = "uninstall";
    public const string Keep = "keep", Update = "update", All = "all";
    public const string System = "system", User = "user";
    public const string Manual = "manual", Kiosk = "kiosk";
    public const string Excepted = "exception", Current = "current", Absent = "absent", Newer = "newer", Elsewhere = "other", Tried = "tried", Unclear = "unclear", NoTool = "notool", OldAgent = "oldagent", Gone = "gone", OtherCustomer = "customer", Unreleased = "unreleased", Test = "test";

    public const int MaxName = 100, MaxPackages = 200, MaxTimes = 12, MaxParameters = 300, MaxInstalledAs = 200, MaxReason = 1000, MaxVersion = 64, MaxDevices = 500;
    /// <summary>So lange wartet ein Auftrag von Hand auf das Gerät.</summary>
    public static readonly TimeSpan ManualLimit = TimeSpan.FromDays(7);
    /// <summary>So lange nach dem Termin schickt Bastion noch etwas aus einer Konfiguration.</summary>
    public static readonly TimeSpan PassLimit = TimeSpan.FromHours(6);
    /// <summary>Etwas weniger als ein Tag, damit ein täglicher Termin nicht sich selbst im Weg steht.</summary>
    public static readonly TimeSpan Again = TimeSpan.FromHours(23);

    private static readonly IReadOnlyList<PackageSource> Own =
    [
        new("winget", "WinGet", "windows", ["winget"]),
        new("brew", "Homebrew", "macos", ["cask", "brew"]),
        new("apt", "APT", "linux", ["apt"]),
        new("dnf", "DNF", "linux", ["dnf"]),
        new("flatpak", "Flathub", "linux", ["flatpak"]),
        new("snap", "Snap", "linux", ["snap"]),
        new(OwnPackaging.Manager, "Eigene Pakete", "windows", [OwnPackaging.Manager]),
    ];

    /// <summary>Alle Quellen, dazu die Paketverwaltungen aus Erweiterungen, solange sie eingeschaltet sind.</summary>
    public static IReadOnlyList<PackageSource> Sources(Updates.ExtensionCatalog extensions)
        => [Own[0], .. extensions.Sources.Where(s => !Own.Any(o => o.Key == s.Id)).Select(s => new PackageSource(s.Id, s.Name, "windows", [s.Id])), .. Own.Skip(1)];

    /// <summary>Alle Quellen für eine Auswahl mit Reitern, siehe package-pick.js.</summary>
    /// <remarks>slow: Ohne Katalog geht jede Suche über ein Gerät.</remarks>
    public static IEnumerable<object> Shown(Updates.ExtensionCatalog extensions) => Sources(extensions).Select(s => new { s.Key, s.Label, s.Platform, s.Managers, s.Own, s.AsUser, s.Slow, Set = false })
            .Append(new { SoftwareSets.Key, Label = "Softwarepakete", Platform = "", Managers = (IReadOnlyList<string>)[SoftwareSets.Key], Own = false, AsUser = false, Slow = false, Set = true });

    public static PackageSource? Find(Updates.ExtensionCatalog extensions, string? key) => Sources(extensions).FirstOrDefault(s => s.Key == key);
    /// <summary>Quelle zur Kennung eines Pakets.</summary>
    public static PackageSource? SourceOf(Updates.ExtensionCatalog extensions, string? id) => Sources(extensions).FirstOrDefault(s => s.Has(id));

    public static readonly IReadOnlyList<(string Key, string Label)> Kinds = [(Keep, "Installieren und aktuell halten"), (Update, "Nur Updates"), (All, "Alle Pakete aktualisieren")];
    public static readonly IReadOnlyList<(string Key, string Label)> Actions = [(Install, "Installation"), (Upgrade, "Update"), (Uninstall, "Deinstallation")];
    public static readonly IReadOnlyList<(string Key, string Label)> States =
    [
        (PackageJobEntity.Waiting, "Wartet auf das Gerät"), (PackageJobEntity.Running, "Läuft"), (PackageJobEntity.Ok, "Erfolgreich"), (PackageJobEntity.Reboot, "Neustart nötig"),
        (PackageJobEntity.Failed, "Fehlgeschlagen"), (PackageJobEntity.Blocked, "Nicht gestartet"), (PackageJobEntity.Undelivered, "Nicht zugestellt"), (PackageJobEntity.Skipped, "Übersprungen"),
    ];
    /// <summary>Warum ein Paket übersprungen wurde.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Skips =
    [
        (Excepted, "Steht auf der Liste der Ausnahmen"), (Current, "Schon aktuell"), (Absent, "Nicht installiert, die Konfiguration macht nur Updates"), (Newer, "Es ist schon eine neuere Version installiert"),
        (Elsewhere, "Schon auf anderem Weg installiert"), (Tried, "Vor Kurzem schon versucht, morgen wieder"), (Unclear, "Die installierte Version ist nicht zu erkennen"), (NoTool, "Die Paketverwaltung fehlt auf dem Gerät"),
        (OldAgent, "Der Agent auf dem Gerät ist dafür zu alt"), (Gone, "Das Paket gibt es nicht mehr"), (OtherCustomer, "Das Paket gilt nur für einen anderen Kunden"), (Unreleased, "Noch keine Version freigegeben"),
    ];
    public static readonly IReadOnlyList<(string Key, string Label)> Occasions = [(PatchRules.CaughtUp, "Nachgeholt"), (PatchRules.Booted, "Beim Systemstart"), (Manual, "Von Hand"), (Kiosk, "Im Kiosk"), (Test, "Testlauf")];

    public static string Label(IEnumerable<(string Key, string Label)> of, string? key) => PatchRules.Label(of, key);

    // ---------- Pakete ----------

    // Dieselben Grenzen wie beim Agent, was hier durchgeht, nimmt er auch an.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_@/-]{0,127}$")] private static partial Regex PackageName();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+:~_-]{0,63}$")] private static partial Regex VersionText();
    public static bool ValidId(string? id) => id?.Split(':', 2) is [{ Length: > 0 and <= 32 }, var name] && PackageName().IsMatch(name);
    public static bool ValidVersion(string? version) => version is not null && VersionText().IsMatch(version);

    /// <summary>Alle Programme einer Konfiguration, auch die aus ihren Softwarepaketen. Ein einzeln eingetragenes Programm geht vor, dort stehen Version und Parameter.</summary>
    public static List<ConfigPackage> Packages(PackageConfigEntity c)
    {
        var own = Lines(c).Where(p => !SoftwareSets.Is(p.Id)).ToList();
        if (c.FromSets.Count == 0) return own;
        var known = own.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. own, .. c.FromSets.Where(p => known.Add(p.Id))];
    }

    /// <summary>Was in der Konfiguration selbst steht: einzelne Programme und Softwarepakete („set:…“).</summary>
    public static List<ConfigPackage> Lines(PackageConfigEntity c)
    {
        try { return JsonSerializer.Deserialize<List<ConfigPackage>>(c.PackagesJson, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    private static readonly JsonSerializerOptions Compact = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public static string ToJson(IEnumerable<ConfigPackage> packages) => JsonSerializer.Serialize(packages, Compact);

    /// <summary>Leerzeichen weg, Leeres ist null.</summary>
    public static ConfigPackage Clean(ConfigPackage p)
        => new((p.Id ?? "").Trim(), Trimmed(p.Name) ?? Bare(p.Id ?? "").Trim(), Trimmed(p.Version), Trimmed(p.Parameters), Trimmed(p.InstalledAs));
    private static string? Trimmed(string? s) => string.IsNullOrWhiteSpace(s) ? null : CleanText.Of(s.Trim());

    /// <summary>„Mozilla.Firefox“ ohne den Verwalter davor.</summary>
    public static string Bare(string id) => id[(id.IndexOf(':') + 1)..];

    // ---------- Konfigurationen ----------

    public static PackageConfigEntity Fresh(string source) => new()
    {
        Source = source, Schedule = Timetable.Timed, Times = [12 * 60], Every = 240, Repeat = Customers.MaintenanceWindows.Daily, Days = Customers.MaintenanceWindows.EveryDay, MonthDay = 1, Missed = Timetable.UntilNext, Auto = true,
    };

    public static string? Problem(PackageConfigEntity c, PackageSource source)
    {
        if (string.IsNullOrWhiteSpace(c.Name)) return "Bitte einen Namen angeben.";
        if (c.Name.Length > MaxName) return $"Der Name darf höchstens {MaxName} Zeichen haben.";
        if (!c.Auto && !c.Kiosk) return "Bitte „Automatisch verteilen“ oder „Im Kiosk anbieten“ einschalten, sonst tut die Konfiguration nichts.";
        if (c.Tags.Count > MaxTags) return $"Eine Konfiguration hat höchstens {MaxTags} Tags.";
        if (c.Tags.Exists(t => t.Length > 40 || t.Any(char.IsControl))) return "Ein Tag darf höchstens 40 Zeichen haben.";
        if (c.RunAs is not (System or User) || c.RunAs == User && !source.AsUser) return "Dieses Konto gibt es hier nicht.";
        if (!Kinds.Any(k => k.Key == c.What)) return "Diese Einstellung gibt es nicht.";
        if (c.What == All && source.Own) return "Eigene Pakete bitte einzeln auswählen.";
        if (c.What == All && c.Kiosk) return "Für den Kiosk bitte einzelne Pakete auswählen.";
        var packages = Lines(c);
        if (c.What != All && packages.Count == 0) return "Bitte mindestens ein Paket hinzufügen.";
        if (packages.Count > MaxPackages) return $"Eine Konfiguration fasst höchstens {MaxPackages} Pakete.";
        foreach (var p in packages)
        {
            if (SoftwareSets.Is(p.Id))
            {
                if (p.Version is null && p.Parameters is null && p.InstalledAs is null && p.Name.Length <= 300) continue;
                return "Version und Parameter gehören zu einem einzelnen Programm, nicht zu einem Softwarepaket.";
            }
            if (!ValidId(p.Id) || !source.Has(p.Id)) return $"„{p.Name}“ ist kein Paket dieser Quelle.";
            if (p.Name.Length > 300) return "Der Name eines Pakets ist zu lang.";
            if (p.Version is not null && !ValidVersion(p.Version)) return $"Bei „{p.Name}“ ist die Version ungültig.";
            if (p.Version is not null && source.Latest) return OnlyLatest(source);
            if (ParameterProblem(p.Parameters, source) is { } problem) return $"{p.Name}: {problem}";
            if (p.InstalledAs is { } name && (name.Length > MaxInstalledAs || name.Trim('*', ' ').Length < 3)) return $"Bei „{p.Name}“ braucht „Installiert als“ mindestens drei Zeichen.";
        }
        if (packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice) return $"„{twice.First().Name}“ steht doppelt in der Liste.";
        // Sonst käme das Programm beim nächsten Durchgang wieder, und niemand verstünde, warum.
        if (c is { Auto: true, Kiosk: true, KioskRemove: true, What: Keep }) return "„Deinstallieren erlauben“ passt nicht zu „Automatisch verteilen“ mit „Installieren und aktuell halten“: Bastion würde das Programm gleich wieder installieren.";
        if (!c.Auto) return null;
        if (c.Schedule == Timetable.None && !c.AtBoot) return "Ohne Zeitplan bitte „Beim Systemstart durchführen“ einschalten.";
        return c.Schedule == Timetable.Now ? "Diesen Zeitplan gibt es nicht." : Timetable.Problem(c, MaxTimes, 0);
    }

    public static string OnlyLatest(PackageSource source) => $"{source.Label} kennt nur die neueste Version.";

    /// <summary>Snap und Flatpak nehmen weitere Parameter nur beim Installieren an.</summary>
    public static string? ParametersFor(string id, string? action, string? parameters) => action != Install && (id.StartsWith("snap:", StringComparison.Ordinal) || id.StartsWith("flatpak:", StringComparison.Ordinal)) ? null : parameters;

    /// <summary>Zeichen, mit denen sich an winget vorbei etwas anderes starten ließe, nimmt der Agent nicht an.</summary>
    public static string? ParameterProblem(string? parameters, PackageSource source)
        => source.Own ? OwnPackages.OwnPlaceholders.Problem(parameters) : parameters is null ? null : parameters.Length > MaxParameters ? $"Die Parameter dürfen höchstens {MaxParameters} Zeichen haben."
            : parameters.Any(c => char.IsControl(c) || "&|<>^%!".Contains(c)) ? "In den Parametern sind die Zeichen & | < > ^ % und ! nicht erlaubt."
            : parameters.Count(c => c == '"') % 2 != 0 ? "In den Parametern fehlt ein Anführungszeichen."
            : Allowed.GetValueOrDefault(source.Key) is { } allowed && parameters.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(p => !allowed.Any(a => a == p && !a.EndsWith('=') || a.EndsWith('=') && p.Length > a.Length && p.StartsWith(a, StringComparison.Ordinal))) is { } bad
                ? $"Der Parameter {bad} geht bei {source.Label} nicht. Erlaubt sind: {string.Join(", ", allowed)}" : null;

    /// <summary>
    /// APT und DNF laufen als root und könnten über manche Parameter beliebige Befehle starten oder die Prüfung der Signatur abschalten, deshalb gehen nur diese.
    /// Der Agent prüft sie noch einmal („extraOptions“ in unix/pkgs/managers.go).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> Allowed = new Dictionary<string, string[]>
    {
        ["apt"] = ["--no-install-recommends", "--install-recommends", "--install-suggests", "--allow-downgrades", "--allow-change-held-packages", "--reinstall", "--fix-missing", "-t=", "--target-release="],
        ["dnf"] = ["--best", "--nobest", "--allowerasing", "--skip-broken", "--refresh", "--enablerepo=", "--disablerepo=", "--exclude=", "--setopt=install_weak_deps=False", "--setopt=install_weak_deps=True"],
        ["flatpak"] = ["--from="],
        ["snap"] = ["--classic"],
    };
    public const int MaxTags = 20;

    /// <summary>„Alle 4 Stunden, ab Systemstart“ oder „Nur im Kiosk“.</summary>
    public static string Text(PackageConfigEntity c) => c.Auto ? Timetable.Text(c) : "Nur im Kiosk";

    /// <summary>Was dazukommt, je Punkt ein kurzer Text.</summary>
    public static IReadOnlyList<string> Extras(PackageConfigEntity c) => [.. new[]
    {
        c.Auto && c.AtBoot && c.Schedule != Timetable.None ? "Auch beim Systemstart" : null, c.Auto && c.Schedule is Timetable.Timed or Timetable.Once && c.Missed != Timetable.Skip ? "Holt Verpasstes nach" : null, c.Auto && c.Kiosk ? "Auch im Kiosk" : null,
        c.What == All ? "Alle Pakete" : Lines(c).Count(p => !SoftwareSets.Is(p.Id)) is var n && n == 1 ? "1 Paket" : n > 0 || Lines(c).Count == 0 ? $"{n} Pakete" : null,
        c.What == All ? null : Lines(c).Count(p => SoftwareSets.Is(p.Id)) is var sets && sets == 1 ? "1 Softwarepaket" : sets > 0 ? $"{sets} Softwarepakete" : null, c.What == Update ? "Nur Updates" : null,
    }.OfType<string>()];

    /// <summary>Für das Protokoll, ohne die Werte der Parameter.</summary>
    public static string Details(PackageConfigEntity c)
    {
        var packages = Lines(c);
        return $"{Label(Kinds, c.What)}, {Text(c)}{(c.Auto && c.AtBoot ? ", auch beim Systemstart" : "")}{(c.Kiosk ? c.KioskRemove ? ", im Kiosk mit Deinstallieren" : ", im Kiosk" : "")}, läuft als {(c.RunAs == User ? "angemeldeter Benutzer" : "System")}"
            + (c.What == All ? "" : ": " + string.Join(", ", packages.Take(10).Select(p => p.Name + (p.Version is null ? "" : $" {p.Version}") + (p.Parameters is null ? "" : " mit Parametern"))) + (packages.Count > 10 ? $" und {packages.Count - 10} weitere" : ""));
    }

    // ---------- Entscheiden ----------

    /// <summary>Was mit einem Paket geschieht.</summary>
    /// <param name="excepted">Eine Ausnahme sperrt es.</param>
    /// <param name="tried">In den letzten 23 Stunden gescheitert oder ohne Wirkung.</param>
    public static PackageVerdict Decide(ConfigPackage p, string what, PackageStand stand, bool excepted, Func<string?, bool> tried)
    {
        var manager = p.Id.Split(':')[0];
        if (excepted) return new(null, Excepted, stand.Find(p)?.Version);
        var own = OwnPackages.OwnBook.IsOwn(p.Id);
        if (own && stand.Own.Problem(p) is { } problem) return new(null, problem, stand.Find(p)?.Version);
        // Was fehlt, richtet der Agent vor der Installation selbst ein. Nur für Updates lohnt sich das nicht, dann ist auch nichts darüber installiert.
        if (!own && !stand.Managers.Contains(manager) && !(what == Keep && stand.Setup.Contains(manager))) return new(null, NoTool);
        if (stand.Find(p) is not { } here)
        {
            if (what != Keep) return new(null, Absent);
            if (stand.Elsewhere(p) is { } other) return new(null, Elsewhere, other.Version, Note: other.Name);
            var to = p.Version ?? (own ? stand.Own.Book?.Find(p.Id)?.Newest?.Version : null);
            return tried(to) ? new(null, Tried) : new(Install, To: to);
        }
        if (p.Version is { } fixedVersion)
        {
            if (Same(here.Version, fixedVersion)) return new(null, Current, here.Version);
            if (!char.IsAsciiDigit(here.Version.FirstOrDefault(char.IsLetterOrDigit))) return new(null, Unclear, here.Version);
            if (Compare(here.Version, fixedVersion) > 0) return new(null, Newer, here.Version, fixedVersion);
            return tried(fixedVersion) ? new(null, Tried, here.Version, fixedVersion) : new(Upgrade, null, here.Version, fixedVersion);
        }
        if (string.IsNullOrEmpty(here.Available) || here.Available == here.Version) return new(null, Current, here.Version);
        return tried(here.Available) ? new(null, Tried, here.Version, here.Available) : new(Upgrade, null, here.Version, here.Available);
    }

    /// <summary>„26.00“ und „26.0“ sind dieselbe Version, winget schreibt sie nicht immer gleich.</summary>
    public static bool Same(string? a, string? b) => ProgramVersion.Same(a, b);
    public static int Compare(string a, string b) => ProgramVersion.Compare(a, b);

    /// <summary>Trifft „LibreOffice *“ den Namen eines installierten Programms?</summary>
    public static bool NameMatches(string pattern, string name) => ProgramMatch.Matches(pattern, name);

    // ---------- Ergebnis ----------

    /// <summary>Fertig, aber erst nach einem Neustart: die Codes von Windows Installer und von winget.</summary>
    public static bool NeedsReboot(int? code) => code is 3010 or 1641 or unchecked((int)0x8A150109) or unchecked((int)0x8A15010B);

    /// <summary>Ursachen, die von selbst vergehen. Danach versucht Bastion es beim nächsten Durchgang wieder, nicht erst am nächsten Tag.</summary>
    public static bool Passing(string? cause) => cause is "inuse" or "nouser" or "busy" or "network" or "download" or "reboot";

    /// <summary>Anlass für das Log des Agents.</summary>
    internal static string Why(PackageJobEntity j) => j.ConfigId is not null && j.Occasion != Kiosk
        ? $"Konfiguration „{j.By}“" + (j.Occasion == PatchRules.CaughtUp ? ", nachgeholt" : j.Occasion == PatchRules.Booted ? ", beim Systemstart" : ", nach Zeitplan") : $"von {j.By}";
}

/// <summary>Installiertes Paket.</summary>
/// <param name="Available">Neuere Version, sonst null.</param>
public sealed record InstalledPackage(string Id, string Name, string Version, string? Available);

/// <summary>Programm aus der Software-Liste des Geräts.</summary>
public sealed record ForeignProgram(string Id, string Name, string Version, bool CanUninstall);

/// <summary>Was auf einem Gerät installiert ist, aus der letzten Suche nach Updates und der Software-Liste.</summary>
public sealed class PackageStand
{
    /// <summary>Paketverwaltungen auf dem Gerät: winget, apt, brew …</summary>
    public IReadOnlySet<string> Managers { get; private init; } = new HashSet<string>();
    /// <summary>Weitere Paketverwaltungen, die dort fehlen und die der Agent vor der ersten Installation selbst einrichtet.</summary>
    public IReadOnlySet<string> Setup { get; private init; } = new HashSet<string>();
    public IReadOnlyDictionary<string, InstalledPackage> Packages { get; private init; } = new Dictionary<string, InstalledPackage>();
    private IReadOnlyList<ForeignProgram> Programs { get; init; } = [];
    private IReadOnlyList<SoftwareDto> Software { get; init; } = [];
    /// <summary>Eigene Pakete.</summary>
    public OwnPackages.OwnSide Own { get; private init; } = NoOwn;
    private static readonly OwnPackages.OwnSide NoOwn = new(null, null, new Dictionary<Guid, OwnPackages.OwnKnown>());
    /// <summary>Das Gerät hat noch nie einen Stand gemeldet.</summary>
    public bool Unknown { get; private init; }

    public InstalledPackage? Find(string id) => Packages.GetValueOrDefault(id);
    /// <summary>Bei eigenen Paketen zählt auch „Installiert als“ aus der Konfiguration.</summary>
    public InstalledPackage? Find(ConfigPackage p) => p.InstalledAs is not null && Own.Book?.Find(p.Id) is { } item ? Own.Find(item, p.InstalledAs, Software) : Find(p.Id);

    /// <summary>Diese richtet niemand nebenbei ein, dafür gibt es am Gerät eigene Knöpfe.</summary>
    private static readonly string[] ByHand = ["winget", "brew", "flatpak", "flathub", "snap"];

    /// <param name="agent">Version des Agents. Erst ab 0.96.1 richtet er eine fehlende Paketverwaltung vor dem Auftrag ein.</param>
    public static PackageStand Of(UpdateStateDto? state, IReadOnlyList<SoftwareDto>? software, string? agent = null, OwnPackages.OwnSide? own = null)
    {
        Dictionary<string, InstalledPackage> packages = new(StringComparer.OrdinalIgnoreCase);
        // Unter Linux und auf dem Mac nennt der Agent in den Updates nur, was ein Update hat. Alles übrige steht in der Software-Liste.
        foreach (var s in software ?? [])
            if (s.Id.Split('|', 2) is [var kind, var name] && kind switch { "dpkg" => "apt", "rpm" => "dnf", "brew" or "cask" or "flatpak" or "snap" => kind, _ => null } is { } manager)
                packages[$"{manager}:{name}"] = new($"{manager}:{name}", s.Name, s.Version ?? "", null);
        var names = (software ?? []).ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var a in state?.Apps ?? [])
        {
            var id = $"{a.Source}:{a.Id}";
            var (version, available) = (a.Version, string.IsNullOrEmpty(a.Available) || a.Available == a.Version ? null : a.Available);
            // Wer ein Programm von Hand aktualisiert, ändert zuerst die Software-Liste. Die Suche nach Updates zieht erst später nach.
            if (a.Source == "winget" && names[a.Name].ToList() is [{ Version: { Length: > 0 } now }] && PackageRules.ValidVersion(now) && PackageRules.ValidVersion(version) && PackageRules.Compare(now, version) > 0)
                (version, available) = (now, available is not null && PackageRules.Compare(now, available) >= 0 ? null : available);
            packages[id] = new(id, a.Name, version, available);
        }
        foreach (var item in own?.Book?.Items ?? [])
            if (item.For(own!.Customer) && own.Find(item, null, software ?? []) is { } there) packages[item.Key] = there;
        var managers = (state?.Managers ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (own?.Book is not null) managers.Add(OwnPackaging.Manager);
        return new()
        {
            Unknown = state is null, Managers = managers, Packages = packages, Own = own ?? NoOwn, Software = software ?? [],
            Setup = AgentFeatures.Supports(agent, AgentFeatures.PackageSetupMinVersion) ? (state?.Installable ?? []).Except(ByHand).ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(),
            Programs = [.. (software ?? []).Select(s => new ForeignProgram(s.Id, s.Name, s.Version ?? "", s.CanUninstall))],
        };
    }

    /// <summary>Dasselbe Programm, aber nicht über diese Paketquelle installiert: nach dem Namen aus der Konfiguration, sonst nach dem Namen des Pakets.</summary>
    public ForeignProgram? Elsewhere(ConfigPackage p)
        // Unter Linux kommt alles aus derselben Paketverwaltung.
        => OwnPackages.OwnBook.IsOwn(p.Id) || p.Id.StartsWith("apt:", StringComparison.Ordinal) || p.Id.StartsWith("dnf:", StringComparison.Ordinal) ? null
            : Programs.FirstOrDefault(x => p.InstalledAs is { } pattern ? PackageRules.NameMatches(pattern, x.Name) : ProgramMatch.Same(p.Name, x.Name));

    /// <summary>Was von diesem Paket da ist, auch wenn es jemand von Hand am Gerät installiert hat und die Paketverwaltung nichts davon weiß.</summary>
    /// <param name="newest">Neueste Version aus dem Katalog.</param>
    public InstalledPackage? Here(ConfigPackage p, string? newest)
    {
        if (Find(p) is { } known) return known;
        if (Elsewhere(p) is not { } other) return null;
        // Nur winget aktualisiert auch, was es nicht selbst installiert hat. Homebrew bricht ab, wenn die App schon da ist.
        var newer = p.Id.StartsWith("winget:", StringComparison.Ordinal) && PackageRules.ValidVersion(newest) && PackageRules.ValidVersion(other.Version) && char.IsAsciiDigit(other.Version[0]) && PackageRules.Compare(newest!, other.Version) > 0;
        return new(p.Id, other.Name, other.Version, newer ? newest : null);
    }

    /// <summary>Programme, von denen die Paketverwaltung nichts weiß, mit allen Namen, unter denen ein Paket dazu im Katalog stehen kann (klein geschrieben).</summary>
    public IEnumerable<(ForeignProgram Program, IEnumerable<string> Names)> Foreign()
    {
        var known = Packages.Values.Where(p => !OwnPackages.OwnBook.IsOwn(p.Id)).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Programs.Where(x => !known.Contains(x.Name)).Select(x => (x, NamesOf(x.Name)));
    }

    /// <summary>„7-Zip 26.00 (x64)“ kann „7-Zip 26.00 (x64)“, „7-Zip 26.00“ oder „7-Zip“ sein, „WinMerge x64“ auch „WinMerge“.</summary>
    private static IEnumerable<string> NamesOf(string program)
    {
        yield return program.ToLowerInvariant();
        for (var i = 1; i < program.Length - 1; i++)
            if (program[i] == ' ' && program[i - 1] != ' ' && ProgramMatch.Same(program[..i], program)) yield return program[..i].ToLowerInvariant();
    }
}
