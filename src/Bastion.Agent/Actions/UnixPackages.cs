using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Software installieren und aktualisieren unter Linux (apt, dnf, zypper, pacman) und macOS (Homebrew) (ab 0.22.0).
/// Der Agent läuft als root. Homebrew verweigert root, deshalb laufen brew-Befehle als Besitzer der Brew-Installation.
/// </summary>
public static partial class UnixPackages
{
    /// <summary>Paketquellen unter Linux und macOS (brew und cask = Homebrew, fürs Terminal und als App). Der Dialog „Software installieren“ kennt nur die aus <see cref="Managers"/>.</summary>
    public static readonly string[] Names = ["apt", "dnf", "zypper", "pacman", "brew", "cask", "snap", "flatpak", "mau"];

    /// <summary>Quellen neben der Paketverwaltung (ab 0.67.0). Snap und Flatpak können seit 0.78.0 auch installieren und entfernen, mau (Microsoft AutoUpdate) nur aktualisieren.</summary>
    public static List<string> AdditionalManagers()
    {
        var list = new List<string>();
        if (Flatpak.Installed) list.Add("flatpak");
        if (SnapStore.Installed) list.Add("snap");
        if (MicrosoftAutoUpdate.Installed) list.Add("mau");
        return list;
    }

    /// <summary>Reiter im Dialog „Software installieren“.</summary>
    public static List<string> DialogManagers() => [.. Managers(), .. AdditionalManagers().Where(m => m != "mau")];

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_@-]{0,127}$")] private static partial Regex PackageName();

    public static bool ValidName(string name) => PackageName().IsMatch(name);

    private static readonly string[] BrewPaths = ["/opt/homebrew/bin/brew", "/usr/local/bin/brew"];

    public static string? BrewPath() => OperatingSystem.IsMacOS() ? BrewPaths.FirstOrDefault(File.Exists) : null;

    /// <summary>Paketverwaltung des Systems: unter Linux die erste vorhandene, unter macOS Homebrew (Formeln und Casks).</summary>
    public static List<string> Managers()
    {
        if (OperatingSystem.IsMacOS()) return BrewPath() is null ? [] : ["brew", "cask"];
        if (!OperatingSystem.IsLinux()) return [];
        if (File.Exists("/usr/bin/apt-get") && File.Exists("/usr/bin/dpkg-query")) return ["apt"];
        if (File.Exists("/usr/bin/dnf")) return ["dnf"];
        if (File.Exists("/usr/bin/zypper")) return ["zypper"];
        if (File.Exists("/usr/bin/pacman")) return ["pacman"];
        return [];
    }

    /// <summary>Nachinstallierbar: Homebrew auf dem Mac, Flathub als Quelle für ein vorhandenes Flatpak.</summary>
    public static List<string> Installable()
        => OperatingSystem.IsMacOS() && BrewPath() is null ? ["brew"] : Flatpak.State is { } state && !state.Remotes.Contains(Flatpak.Flathub) ? [Flatpak.Flathub] : [];

    // ---------- Updates einlesen ----------

    public static async Task<List<AppVersionDto>> ScanAsync()
        => [.. await ScanMainAsync(), .. await ScanAdditionalAsync()];

    /// <summary>Snap, Flatpak und Microsoft AutoUpdate. Antwortet eine Quelle nicht, bleiben die anderen.</summary>
    public static async Task<List<AppVersionDto>> ScanAdditionalAsync()
    {
        var list = new List<AppVersionDto>();
        foreach (var manager in AdditionalManagers())
        {
            switch (manager)
            {
                case "snap":
                    var (_, refresh) = await RunAsync("/usr/bin/snap", ["refresh", "--list"], TimeSpan.FromMinutes(2), stdoutOnly: true);
                    var pending = ParseSnaps(refresh);
                    var installed = pending.Count == 0 ? [] : ParseSnaps((await RunAsync("/usr/bin/snap", ["list"], TimeSpan.FromSeconds(30), stdoutOnly: true)).Output);
                    list.AddRange(pending.Select(p => new AppVersionDto(p.Key, p.Key, installed.GetValueOrDefault(p.Key, ""), p.Value, "snap")));
                    break;
                case "flatpak":
                    list.AddRange(await Flatpak.UpdatesAsync());
                    await Flatpak.RefreshAsync();
                    break;
                case "mau":
                    list.AddRange(await MicrosoftAutoUpdate.ScanAsync());
                    break;
            }
        }
        return list;
    }

    /// <summary>Tabelle von „snap list“ und „snap refresh --list“: Name und Version stehen in den ersten beiden Spalten.</summary>
    internal static Dictionary<string, string> ParseSnaps(string output)
    {
        var lines = output.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToList();
        var head = lines.FindIndex(f => f.Length >= 4 && f[0] == "Name" && f[1] == "Version");
        return head < 0 ? [] : lines.Skip(head + 1).Where(f => f.Length >= 4 && ValidName(f[0])).GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.First()[1]);
    }

    /// <summary>„Kennung, Version, Name“, durch Tabulatoren getrennt; die Version fehlt bei manchen.</summary>
    internal static Dictionary<string, (string Version, string Name)> ParseFlatpaks(string output)
        => output.Split('\n').Select(l => l.TrimEnd('\r').Split('\t')).Where(f => f.Length >= 1 && f[0].Contains('.') && ValidName(f[0].Trim()))
            .GroupBy(f => f[0].Trim()).ToDictionary(g => g.Key, g => (g.First().ElementAtOrDefault(1)?.Trim() ?? "", g.First().ElementAtOrDefault(2)?.Trim() is { Length: > 0 } n ? n : g.Key));

    private static async Task<List<AppVersionDto>> ScanMainAsync()
    {
        var managers = Managers();
        if (managers.Count == 0) return [];
        switch (managers[0])
        {
            case "apt":
            {
                await RunAsync("apt-get", ["update", "-q"], TimeSpan.FromMinutes(10));
                var (_, list) = await RunAsync("apt", ["list", "--upgradable"], TimeSpan.FromMinutes(2));
                return ParseAptUpgradable(list);
            }
            case "dnf":
            {
                var (code, output) = await RunAsync("dnf", ["-q", "check-update"], TimeSpan.FromMinutes(10));
                if (code is not (0 or 100)) throw new InvalidOperationException($"dnf check-update meldet Fehler {code}.");
                var updates = UpdateManager.ParseDnf(output).Select(u => (Name: u.Id, New: u.Title.Split(" → ").Last())).ToList();
                var current = updates.Count == 0 ? new Dictionary<string, string>()
                    : RpmVersions((await RunAsync("rpm", ["-q", "--qf", "%{NAME} %{VERSION}-%{RELEASE}\\n", .. updates.Select(u => u.Name)], TimeSpan.FromMinutes(1))).Output);
                return updates.Select(u => new AppVersionDto(u.Name, u.Name, current.GetValueOrDefault(u.Name, ""), u.New, "dnf")).ToList();
            }
            case "zypper":
            {
                await RunAsync("zypper", ["-q", "-n", "refresh"], TimeSpan.FromMinutes(10));
                var (_, output) = await RunAsync("zypper", ["-q", "-n", "list-updates"], TimeSpan.FromMinutes(5));
                return ParseZypperUpdates(output);
            }
            case "pacman":
            {
                // checkupdates (pacman-contrib) synchronisiert in eine eigene Datenbank, ohne Teil-Upgrade-Gefahr.
                var (_, output) = File.Exists("/usr/bin/checkupdates")
                    ? await RunAsync("checkupdates", [], TimeSpan.FromMinutes(10))
                    : await RunAsync("pacman", ["-Qu"], TimeSpan.FromMinutes(2));
                return ParsePacmanUpdates(output);
            }
            default:
            {
                await RunBrewAsync(["update", "--quiet"], TimeSpan.FromMinutes(10));
                var (code, output) = await RunBrewAsync(["outdated", "--json=v2"], TimeSpan.FromMinutes(5), stdoutOnly: true);
                if (code != 0) throw new InvalidOperationException($"brew outdated meldet Fehler {code}: {LastLine(output)}");
                return ParseBrewOutdated(output);
            }
        }
    }

    /// <summary>„paket/quelle 1.2-3 amd64 [upgradable from: 1.2-2]“</summary>
    internal static List<AppVersionDto> ParseAptUpgradable(string output)
        => output.Split('\n').Select(l => Regex.Match(l.Trim(), @"^([^/\s]+)/\S+\s+(\S+)\s+\S+\s+\[upgradable from: ([^\]]+)\]"))
            .Where(m => m.Success)
            .Select(m => new AppVersionDto(m.Groups[1].Value, m.Groups[1].Value, m.Groups[3].Value, m.Groups[2].Value, "apt")).ToList();

    internal static Dictionary<string, string> RpmVersions(string output)
        => output.Split('\n').Select(l => l.Trim().Split(' ')).Where(f => f.Length == 2 && !f[0].Equals("package", StringComparison.Ordinal))
            .GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.Last()[1]);

    /// <summary>Tabelle „S | Repository | Name | Current Version | Available Version | Arch“.</summary>
    internal static List<AppVersionDto> ParseZypperUpdates(string output)
        => output.Split('\n').Select(l => l.Split('|').Select(c => c.Trim()).ToArray())
            .Where(f => f.Length >= 6 && f[0] == "v" && ValidName(f[2]))
            .Select(f => new AppVersionDto(f[2], f[2], f[3], f[4], "zypper")).ToList();

    /// <summary>„paket 1.0-1 -> 1.1-1“</summary>
    internal static List<AppVersionDto> ParsePacmanUpdates(string output)
        => output.Split('\n').Select(l => Regex.Match(l.Trim(), @"^(\S+)\s+(\S+)\s+->\s+(\S+)"))
            .Where(m => m.Success && ValidName(m.Groups[1].Value))
            .Select(m => new AppVersionDto(m.Groups[1].Value, m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, "pacman")).ToList();

    private sealed record BrewOutdated(List<BrewItem>? Formulae, List<BrewItem>? Casks);
    private sealed record BrewItem(string? Name, JsonElement Installed_versions, string? Current_version);

    /// <summary>„brew outdated --json=v2“: Formeln und Casks mit installierter und neuer Version.</summary>
    internal static List<AppVersionDto> ParseBrewOutdated(string json)
    {
        var start = json.IndexOf('{');
        if (start < 0) return [];
        var data = JsonSerializer.Deserialize<BrewOutdated>(json[start..], new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        static string Installed(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Array => e.EnumerateArray().Select(v => v.ToString()).LastOrDefault() ?? "",
            JsonValueKind.String => e.GetString() ?? "",
            _ => "",
        };
        IEnumerable<AppVersionDto> Map(List<BrewItem>? items, string source) => (items ?? [])
            .Where(i => i.Name is not null && ValidName(i.Name))
            .Select(i => new AppVersionDto(i.Name!, i.Name!, Installed(i.Installed_versions), i.Current_version, source));
        return [.. Map(data?.Formulae, "brew"), .. Map(data?.Casks, "cask")];
    }

    // ---------- Suche ----------

    public static async Task<AgentActionResult> SearchAsync(string manager, string q)
    {
        if (!DialogManagers().Contains(manager)) return new AgentActionResult(false, "Diese Paketquelle gibt es auf dem Gerät nicht.");
        List<AppVersionDto> hits;
        switch (manager)
        {
            case "flatpak":
                hits = Rank(await Flatpak.SearchAsync(q), q);
                break;
            case "snap":
            {
                // Der Store ordnet selbst nach Bedeutung.
                var (found, error) = await SnapStore.SearchAsync(q);
                if (error is not null) return new AgentActionResult(false, error);
                hits = [.. found.OrderBy(h => h.Id.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1).Take(40)];
                break;
            }
            case "apt":
            {
                var (_, output) = await RunAsync("apt-cache", ["search", "--names-only", "--", q], TimeSpan.FromSeconds(30));
                hits = Rank(ParseAptSearch(output), q);
                if (hits.Count > 0)
                {
                    var (_, status) = await RunAsync("dpkg-query", ["-W", "-f=${Package} ${Version} ${db:Status-Status}\\n", .. hits.Select(h => h.Id)], TimeSpan.FromSeconds(20));
                    var installed = status.Split('\n').Select(l => l.Trim().Split(' ')).Where(f => f.Length == 3 && f[2] == "installed")
                        .GroupBy(f => f[0]).ToDictionary(g => g.Key, g => g.First()[1]);
                    hits = hits.Select(h => installed.TryGetValue(h.Id, out var v) ? h with { Installed = true, Version = v } : h with { Installed = false }).ToList();
                }
                break;
            }
            case "dnf":
            {
                var (_, output) = await RunAsync("dnf", ["-q", "search", "--", q], TimeSpan.FromSeconds(38));
                hits = Rank(ParseDnfSearch(output), q);
                if (hits.Count > 0)
                {
                    var versions = RpmVersions((await RunAsync("rpm", ["-q", "--qf", "%{NAME} %{VERSION}-%{RELEASE}\\n", .. hits.Select(h => h.Id)], TimeSpan.FromSeconds(20))).Output);
                    hits = hits.Select(h => versions.TryGetValue(h.Id, out var v) ? h with { Installed = true, Version = v } : h with { Installed = false }).ToList();
                }
                break;
            }
            case "zypper":
            {
                var (_, output) = await RunAsync("zypper", ["-q", "-n", "search", "--", q], TimeSpan.FromSeconds(38));
                hits = Rank(ParseZypperSearch(output), q);
                break;
            }
            case "pacman":
            {
                var (_, output) = await RunAsync("pacman", ["-Ss", "--", q], TimeSpan.FromSeconds(30));
                hits = Rank(ParsePacmanSearch(output), q);
                break;
            }
            default:
            {
                var cask = manager == "cask";
                var (_, output) = await RunBrewAsync(["search", cask ? "--cask" : "--formula", "--", q], TimeSpan.FromSeconds(38), stdoutOnly: true);
                var (_, list) = await RunBrewAsync(["list", cask ? "--cask" : "--formula", "-1"], TimeSpan.FromSeconds(20), stdoutOnly: true);
                var installed = list.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
                hits = Rank(output.Split('\n').Select(l => l.Trim()).Where(l => ValidName(l))
                    .Select(n => new AppVersionDto(n, n, "", null, manager, installed.Contains(n))).ToList(), q);
                break;
            }
        }
        return new AgentActionResult(true, $"{hits.Count} Treffer", JsonSerializer.Serialize(hits, JsonSerializerOptions.Web));
    }

    /// <summary>Genaue Treffer zuerst, dann Namen, die mit dem Suchbegriff beginnen; höchstens 40.</summary>
    private static List<AppVersionDto> Rank(IEnumerable<AppVersionDto> hits, string q)
        => hits.DistinctBy(h => h.Id)
            .OrderBy(h => h.Id.Equals(q, StringComparison.OrdinalIgnoreCase) || h.Name.Equals(q, StringComparison.OrdinalIgnoreCase) ? 0
                : h.Id.StartsWith(q, StringComparison.OrdinalIgnoreCase) || h.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(h => h.Id.Length).ThenBy(h => h.Id, StringComparer.Ordinal).Take(40).ToList();

    /// <summary>„paket - Beschreibung“</summary>
    internal static List<AppVersionDto> ParseAptSearch(string output)
        => output.Split('\n').Select(l => Regex.Match(l.TrimEnd(), @"^(\S+) - (.*)$")).Where(m => m.Success && ValidName(m.Groups[1].Value))
            .Select(m => new AppVersionDto(m.Groups[1].Value, m.Groups[1].Value, "", null, "apt", null, m.Groups[2].Value)).ToList();

    /// <summary>dnf 4: „paket.arch : Beschreibung“, dnf 5: „ paket.arch<Tab>Beschreibung“. Überschriften („Matched …“, „=== … ===“) fallen weg.</summary>
    internal static List<AppVersionDto> ParseDnfSearch(string output)
        => output.Split('\n').Select(l => Regex.Match(l, @"^\s*([A-Za-z0-9][A-Za-z0-9.+_-]*)\.(noarch|x86_64|aarch64|i686|armv7hl|ppc64le|s390x|src)\s*(?::\s*|\t\s*|\s{2,})(.*)$"))
            .Where(m => m.Success)
            .Select(m => new AppVersionDto(m.Groups[1].Value, m.Groups[1].Value, "", null, "dnf", null, m.Groups[3].Value.Trim())).ToList();

    /// <summary>Tabelle „S | Name | Summary | Type“; S = i oder i+ heißt installiert.</summary>
    internal static List<AppVersionDto> ParseZypperSearch(string output)
        => output.Split('\n').Select(l => l.Split('|').Select(c => c.Trim()).ToArray())
            .Where(f => f.Length >= 4 && f[3] == "package" && ValidName(f[1]))
            .Select(f => new AppVersionDto(f[1], f[1], "", null, "zypper", f[0].StartsWith('i'), f[2])).ToList();

    /// <summary>„repo/paket 1.0-1 [installed]“, darunter eingerückt die Beschreibung.</summary>
    internal static List<AppVersionDto> ParsePacmanSearch(string output)
    {
        var list = new List<AppVersionDto>();
        var lines = output.Replace("\r", "").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = Regex.Match(lines[i], @"^[^/\s]+/(\S+)\s+(\S+)(.*)$");
            if (!m.Success || !ValidName(m.Groups[1].Value)) continue;
            var desc = i + 1 < lines.Length && lines[i + 1].StartsWith(' ') ? lines[i + 1].Trim() : null;
            list.Add(new AppVersionDto(m.Groups[1].Value, m.Groups[1].Value, m.Groups[2].Value, null, "pacman",
                m.Groups[3].Value.Contains("[installed", StringComparison.Ordinal), desc));
        }
        return list;
    }

    // ---------- Installieren, aktualisieren, entfernen ----------

    /// <summary>verb = install, upgrade oder uninstall. Gibt die Fehlermeldung zurück oder null.</summary>
    public static async Task<string?> RunPackageAsync(string manager, string package, string verb)
    {
        var (cmd, error) = await CommandAsync(manager, package, verb, null);
        if (cmd is null) return error;
        var (code, output) = await RunAsync(cmd.File, cmd.Args, TimeSpan.FromMinutes(30), cmd.Env?.ToDictionary());
        return cmd.IsOk(code) ? null : $"{cmd.Tool} meldet {code}: {LastLine(output)}";
    }

    private static readonly Dictionary<string, string> AptEnv = new() { ["DEBIAN_FRONTEND"] = "noninteractive" };

    /// <summary>Befehl für install, upgrade oder uninstall; version = bestimmte Version (apt, dnf, zypper), sonst die neueste.</summary>
    public static async Task<(PackageCommand? Command, string? Error)> CommandAsync(string manager, string package, string verb, string? version, params string[] extra)
    {
        if (!ValidName(package)) return (null, "Ungültiger Paketname.");
        if (AdditionalManagers().Contains(manager))
        {
            return manager switch
            {
                "snap" => SnapStore.Command(package, verb, extra),
                "flatpak" => await Flatpak.CommandAsync(package, verb, extra),
                _ when verb != "upgrade" => (null, "Über diese Quelle kann Bastion nur aktualisieren."),
                _ => await MicrosoftAutoUpdate.UpgradeAsync(package),
            };
        }
        if (!Managers().Contains(manager)) return (null, "Diese Paketquelle gibt es auf dem Gerät nicht.");
        var pinned = string.IsNullOrEmpty(version) || verb == "uninstall" ? null : version;
        static bool Zero(int c) => c == 0;
        switch (manager)
        {
            case "apt":
                string[] conf = ["-o", "Dpkg::Options::=--force-confdef", "-o", "Dpkg::Options::=--force-confold"];
                var target = pinned is null ? package : $"{package}={pinned}";
                return (new PackageCommand("/usr/bin/apt-get", verb switch
                {
                    "uninstall" => ["-y", "-o", "DPkg::Lock::Timeout=30", "remove", "--", package],
                    "upgrade" when pinned is null => ["-y", .. conf, "install", "--only-upgrade", "--", package],
                    _ => ["-y", .. conf, "install", "--", target],
                }, "apt-get", Zero, AptEnv), null);
            case "dnf":
                return (new PackageCommand("/usr/bin/dnf", [verb switch { "uninstall" => "remove", "upgrade" => "upgrade", _ => "install" }, "-y", "--",
                    pinned is null ? package : $"{package}-{pinned}"], "dnf", Zero), null);
            case "zypper":
                return (new PackageCommand("/usr/bin/zypper", ["-n", verb switch { "uninstall" => "remove", "upgrade" => "update", _ => "install" }, "--",
                    pinned is null ? package : $"{package}={pinned}"], "zypper", Zero), null);
            case "pacman":
                // Arch kennt keine Einzel-Updates ohne Teil-Upgrade: Aktualisieren heißt dort das ganze System (-Syu).
                return (new PackageCommand("/usr/bin/pacman", verb switch
                {
                    "uninstall" => ["-R", "--noconfirm", "--", package],
                    "upgrade" => ["-Syu", "--noconfirm"],
                    _ => ["-S", "--noconfirm", "--needed", "--", package],
                }, "pacman", Zero), null);
            default:
                if (BrewPath() is not { } brew) return (null, "Homebrew ist nicht installiert.");
                if (await BrewOwnerAsync(brew) is not { } user) return (null, "Der Besitzer der Homebrew-Installation ließ sich nicht ermitteln.");
                string[] cask = manager == "cask" ? ["--cask"] : [];
                return (new PackageCommand("/usr/bin/sudo", ["-u", user, "-H", "/usr/bin/env", .. BrewEnv, brew,
                    verb switch { "uninstall" => "uninstall", "upgrade" => "upgrade", _ => "install" }, .. cask, package], "brew", Zero), null);
        }
    }

    /// <summary>Verfügbare Versionen, neueste zuerst (apt, dnf, zypper); sonst leer = nur „Neueste“.</summary>
    public static async Task<List<string>> VersionsAsync(string manager, string package)
    {
        if (!ValidName(package) || !Managers().Contains(manager)) return [];
        switch (manager)
        {
            case "apt":
            {
                var (_, output) = await RunAsync("apt-cache", ["madison", "--", package], TimeSpan.FromSeconds(20));
                return output.Split('\n').Select(l => l.Split('|')).Where(f => f.Length >= 3 && f[0].Trim() == package).Select(f => f[1].Trim()).ToList();
            }
            case "dnf":
            {
                var (_, output) = await RunAsync("dnf", ["-q", "--showduplicates", "list", "--available", "--", package], TimeSpan.FromSeconds(38));
                return output.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    .Where(f => f.Length >= 3 && f[0].StartsWith(package + ".", StringComparison.Ordinal)).Select(f => f[1].Contains(':') ? f[1][(f[1].IndexOf(':') + 1)..] : f[1]).Reverse().ToList();
            }
            case "zypper":
            {
                var (_, output) = await RunAsync("zypper", ["-q", "-n", "search", "-s", "--match-exact", "--", package], TimeSpan.FromSeconds(38));
                return output.Split('\n').Select(l => l.Split('|').Select(c => c.Trim()).ToArray())
                    .Where(f => f.Length >= 6 && f[1] == package && f[2] == "package").Select(f => f[3]).ToList();
            }
            default: return [];
        }
    }

    // ---------- Homebrew ----------

    private static readonly string[] BrewEnv = ["HOMEBREW_NO_AUTO_UPDATE=1", "HOMEBREW_NO_ENV_HINTS=1", "HOMEBREW_NO_INSTALL_CLEANUP=1", "NONINTERACTIVE=1"];

    /// <summary>Besitzer der Homebrew-Installation (brew läuft nicht als root).</summary>
    private static async Task<string?> BrewOwnerAsync(string brew)
    {
        var (code, output) = await RunAsync("/usr/bin/stat", ["-f", "%Su", brew], TimeSpan.FromSeconds(5));
        var user = output.Trim();
        return code == 0 && user.Length > 0 && user != "root" && Regex.IsMatch(user, @"^[A-Za-z0-9._-]+$") ? user : null;
    }

    private static async Task<(int Code, string Output)> RunBrewAsync(string[] args, TimeSpan timeout, bool stdoutOnly = false)
    {
        if (BrewPath() is not { } brew) return (-1, "Homebrew ist nicht installiert.");
        if (await BrewOwnerAsync(brew) is not { } user) return (-1, "Der Besitzer der Homebrew-Installation ließ sich nicht ermitteln.");
        return await RunAsync("/usr/bin/sudo", ["-u", user, "-H", "/usr/bin/env", .. BrewEnv, brew, .. args], timeout, stdoutOnly: stdoutOnly);
    }

    /// <summary>Am Mac angemeldeter Benutzer, null = niemand.</summary>
    internal static async Task<string?> ConsoleUserAsync()
    {
        var (_, output) = await RunAsync("/usr/bin/stat", ["-f", "%Su", "/dev/console"], TimeSpan.FromSeconds(5));
        var user = output.Trim();
        return user is "" or "root" or "loginwindow" || !Regex.IsMatch(user, @"^[A-Za-z0-9._-]+$") ? null : user;
    }

    /// <summary>Lädt die neue Fassung schon herunter, solange die alte App noch da ist und geöffnet sein darf.</summary>
    internal static async Task<string?> FetchCaskAsync(string token, OutputLog log)
    {
        if (!ValidName(token)) return "Ungültiger Paketname.";
        if (BrewPath() is not { } brew) return "Homebrew ist nicht installiert.";
        if (await BrewOwnerAsync(brew) is not { } user) return "Der Besitzer der Homebrew-Installation ließ sich nicht ermitteln.";
        var (code, output) = await log.RunAsync(BrewAs(user, brew, "fetch", "--cask", token), TimeSpan.FromMinutes(60));
        return code == 0 ? null : $"brew meldet {code}: {LastLine(output)}";
    }

    private static ProcessStartInfo BrewAs(string user, string brew, params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/sudo") { WorkingDirectory = "/tmp" };
        foreach (var a in (string[])["-u", user, "-H", "/usr/bin/env", .. BrewEnv, brew, .. args]) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>
    /// App, die ohne Homebrew installiert wurde, durch die aktuelle Fassung aus Homebrew ersetzen (ab 0.67.0).
    /// Homebrew findet den Platz leer vor und muss die alte App nicht selbst löschen, dafür fehlte ihm oft das Recht.
    /// </summary>
    internal static async Task<string?> AdoptCaskAsync(string token, string bundle, OutputLog log)
    {
        if (!ValidName(token)) return "Ungültiger Paketname.";
        if (BrewPath() is not { } brew) return "Homebrew ist nicht installiert.";
        if (await BrewOwnerAsync(brew) is not { } user) return "Der Besitzer der Homebrew-Installation ließ sich nicht ermitteln.";
        return await AppSwap.RunAsync(bundle, async () =>
        {
            var (code, output) = await log.RunAsync(BrewAs(user, brew, "install", "--cask", "--force", token), TimeSpan.FromMinutes(60));
            return code == 0 ? null : AppSwap.Explain(output) ?? $"brew meldet {code}: {LastLine(output)}";
        }, log.Line);
    }

    /// <summary>
    /// Homebrew über das offizielle Installationspaket (.pkg aus dem neuesten Release von Homebrew/brew) einrichten.
    /// Besitzer wird der gerade am Mac angemeldete Benutzer (HOMEBREW_PKG_USER).
    /// </summary>
    public static async Task<string?> InstallBrewAsync()
    {
        if (!OperatingSystem.IsMacOS()) return "Homebrew gibt es nur auf dem Mac.";
        if (BrewPath() is not null) return "Homebrew ist schon installiert.";
        if (await ConsoleUserAsync() is not { } user)
            return "Es ist niemand am Mac angemeldet. Homebrew braucht einen angemeldeten Benutzer als Besitzer.";
        var dir = Path.Combine(Path.GetTempPath(), "bastion-brew-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Agent");
            using var release = JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/Homebrew/brew/releases/latest"));
            var url = release.RootElement.GetProperty("assets").EnumerateArray()
                .Select(a => a.GetProperty("browser_download_url").GetString())
                .FirstOrDefault(u => u is not null && u.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase) && u.StartsWith("https://github.com/Homebrew/brew/releases/", StringComparison.Ordinal));
            if (url is null) return "Im Homebrew-Release fehlt das Installationspaket.";
            var pkg = Path.Combine(dir, "Homebrew.pkg");
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                await Platform.Download.SaveAsync(http, request, pkg, TimeSpan.FromMinutes(30), CancellationToken.None);
            // Signatur des Pakets prüfen (Apple-Notarisierung), bevor installer es als root ausführt.
            var (check, checkOut) = await RunAsync("/usr/sbin/pkgutil", ["--check-signature", pkg], TimeSpan.FromMinutes(1));
            if (check != 0) return "Die Signatur des Homebrew-Pakets ist ungültig: " + LastLine(checkOut);
            await File.WriteAllTextAsync("/var/tmp/.homebrew_pkg_user.plist",
                $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n<plist version=\"1.0\"><dict><key>HOMEBREW_PKG_USER</key><string>{user}</string></dict></plist>\n");
            var (code, output) = await RunAsync("/usr/sbin/installer", ["-pkg", pkg, "-target", "/"], TimeSpan.FromMinutes(20));
            return code == 0 && BrewPath() is not null ? null : $"Homebrew ließ sich nicht installieren ({code}): {LastLine(output)}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException or IOException or JsonException or KeyNotFoundException)
        {
            return "Homebrew ließ sich nicht herunterladen: " + ex.Message;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string LastLine(string s) => s.Replace("\r", "").Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";

    internal static async Task<(int Code, string Output)> RunAsync(string file, string[] args, TimeSpan timeout, Dictionary<string, string>? env = null, bool stdoutOnly = false)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = "/tmp",
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["LC_ALL"] = "C";
            psi.Environment["LANG"] = "C";
            foreach (var (k, v) in env ?? []) psi.Environment[k] = v;
            using var p = VerboseLog.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return (-1, "Zeitüberschreitung"); }
            return (p.ExitCode, stdoutOnly ? await stdout : await stdout + await stderr);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (-1, ex.Message); }
    }
}
