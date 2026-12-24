using System.Globalization;
using Bastion.Server.Agents;
using Bastion.Server.Data;

namespace Bastion.Server.Updates;

/// <summary>
/// Wie lange ein Betriebssystem noch Updates bekommt und ob es eine neue Hauptversion gibt (ab 0.68.2), für Windows, Debian, Ubuntu
/// und Proxmox VE. Nur Anzeige.
/// <para>
/// Die Daten stehen fest im Server und werden mit jeder Version gepflegt. Quellen, Stand 23.12.2026: Microsoft „Supported versions of
/// Windows client“, „Windows Server release information“ und Lifecycle-Seiten; Debian LTS; Ubuntu Releases; Proxmox VE FAQ.
/// </para>
/// </summary>
/// <param name="Level">bad = bekommt keine Updates mehr, warn = endet bald, info = neue Hauptversion verfügbar, ok = nichts zu tun.</param>
/// <param name="Newer">Neue Hauptversion, null = keine.</param>
public sealed record OsSupport(string Level, string Name, DateOnly? End, string? Newer, string Text)
{
    /// <summary>So lange vorher gilt das Ende als „bald“.</summary>
    public const int SoonDays = 180;

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    // Windows 10 und 11: Build, Name, Ende für Home/Pro, Ende für Enterprise/Education.
    private static readonly (int Build, string Name, DateOnly Pro, DateOnly Enterprise)[] Client =
    [
        (26300, "26H2", D(2028, 10, 10), D(2029, 10, 9)), (28000, "26H1", D(2028, 3, 14), D(2029, 3, 13)), (26200, "25H2", D(2027, 10, 12), D(2028, 10, 10)),
        (26100, "24H2", D(2026, 10, 13), D(2027, 10, 12)), (22631, "23H2", D(2025, 11, 11), D(2026, 11, 10)), (22621, "22H2", D(2024, 10, 8), D(2025, 10, 14)),
        (22000, "21H2", D(2023, 10, 10), D(2024, 10, 8)), (19045, "22H2", D(2025, 10, 14), D(2025, 10, 14)),
    ];
    private const string NewestWindows = "Windows 11 26H2";

    // LTSC: Build, Name, Ende, Ende bei IoT Enterprise.
    private static readonly (int Build, string Name, DateOnly End, DateOnly Iot)[] Ltsc =
    [
        (26100, "LTSC 2024", D(2029, 10, 9), D(2034, 10, 10)), (19044, "LTSC 2021", D(2027, 1, 12), D(2032, 1, 13)),
        (17763, "LTSC 2019", D(2029, 1, 9), D(2029, 1, 9)), (14393, "LTSB 2016", D(2026, 10, 13), D(2026, 10, 13)),
    ];

    private static readonly (int Build, string Name, DateOnly End)[] Server =
    [
        (26100, "Windows Server 2025", D(2034, 11, 14)), (20348, "Windows Server 2022", D(2031, 10, 14)), (17763, "Windows Server 2019", D(2029, 1, 9)),
        (14393, "Windows Server 2016", D(2027, 1, 12)), (9600, "Windows Server 2012 R2", D(2023, 10, 10)), (9200, "Windows Server 2012", D(2023, 10, 10)),
    ];

    private static readonly (int Major, DateOnly End)[] Debian = [(13, D(2030, 6, 30)), (12, D(2028, 6, 30)), (11, D(2026, 8, 31)), (10, D(2024, 6, 30)), (9, D(2022, 7, 1))];
    /// <summary>Proxmox nennt das Ende einer Fassung erst, wenn die nächste da ist.</summary>
    private static readonly (int Major, DateOnly? End)[] Proxmox = [(9, null), (8, D(2026, 8, 31)), (7, D(2024, 7, 31)), (6, D(2022, 9, 30))];
    private static readonly (string Version, DateOnly End, bool Lts)[] Ubuntu =
    [
        ("26.10", D(2027, 7, 15), false), ("26.04", D(2031, 5, 29), true), ("25.10", D(2026, 7, 9), false), ("25.04", D(2026, 1, 15), false), ("24.10", D(2025, 7, 10), false),
        ("24.04", D(2029, 5, 31), true), ("22.04", D(2027, 6, 1), true), ("20.04", D(2025, 5, 31), true), ("18.04", D(2023, 5, 31), true),
    ];

    /// <summary>
    /// Weitere Linux-Fassungen (ab 0.71.0), Stand 24.12.2026: Red Hat Life Cycle, AlmaLinux und Rocky Linux Release Notes, Fedora-Zeitplan, openSUSE Lifetime,
    /// endoflife.date für Linux Mint. Der Name steht am Anfang von PRETTY_NAME.
    /// </summary>
    private static readonly (string Prefix, string Name, bool Minor, (string Version, DateOnly End)[] Releases)[] OtherLinux =
    [
        ("Red Hat Enterprise Linux", "Red Hat Enterprise Linux", false, [("10", D(2035, 5, 31)), ("9", D(2032, 5, 31)), ("8", D(2029, 5, 31)), ("7", D(2024, 6, 30))]),
        ("AlmaLinux", "AlmaLinux", false, [("10", D(2035, 5, 31)), ("9", D(2032, 5, 31)), ("8", D(2029, 5, 31))]),
        ("Rocky Linux", "Rocky Linux", false, [("10", D(2035, 5, 31)), ("9", D(2032, 5, 31)), ("8", D(2029, 5, 31))]),
        ("Fedora", "Fedora", false, [("44", D(2027, 6, 2)), ("43", D(2026, 12, 2)), ("42", D(2026, 5, 27)), ("41", D(2025, 12, 15))]),
        ("openSUSE Leap", "openSUSE Leap", true, [("16.0", D(2027, 10, 31)), ("15.6", D(2026, 4, 30)), ("15.5", D(2024, 12, 31))]),
        ("Linux Mint", "Linux Mint", false, [("22", D(2029, 4, 30)), ("21", D(2027, 4, 30)), ("20", D(2025, 4, 30))]),
    ];

    private static OsSupport? OtherFor(string description, string? version, DateOnly today)
    {
        if (OtherLinux.FirstOrDefault(o => description.StartsWith(o.Prefix, StringComparison.OrdinalIgnoreCase)) is not { Name: { } name } known) return null;
        var number = known.Minor ? version : version?.Split('.')[0];
        // Ob es schon etwas Neueres gibt, sagt Bastion hier nicht: Diese Liste führt nicht jede Fassung.
        return known.Releases.FirstOrDefault(r => r.Version == number) is { Version: { } v } hit ? Create($"{name} {v}", hit.End, null, today, name.StartsWith("Red", StringComparison.Ordinal) ? "ohne verlängerten Support" : null) : null;
    }

    public static OsSupport? For(AgentEntity a) => For(a.OsPlatform, a.OsDescription, a.OsBuild, HealthStore.Parse(a.HealthJson)?.ProxmoxVersion, HealthStore.Parse(a.HealthJson)?.Proxmox == true, DateOnly.FromDateTime(DateTime.UtcNow));

    /// <summary>null = unbekanntes System oder unbekannte Version. Dann sagt Bastion lieber nichts.</summary>
    internal static OsSupport? For(string platform, string description, string? build, string? proxmoxVersion, bool proxmox, DateOnly today) => platform switch
    {
        "windows" => int.TryParse(build?.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? Windows(description, b, today) : null,
        "linux" when proxmox => Major(proxmoxVersion) is { } pve ? Numbered("Proxmox VE", pve, Proxmox, today, null) : null,
        "linux" when description.StartsWith("Debian", StringComparison.Ordinal) => Major(build) is { } debian ? Numbered("Debian", debian, Debian.Select(d => (d.Major, (DateOnly?)d.End)).ToArray(), today, null) : null,
        "linux" when description.StartsWith("Ubuntu", StringComparison.Ordinal) => UbuntuFor(build, today),
        "linux" => OtherFor(description, build, today),
        _ => null,
    };

    private static int? Major(string? version) => int.TryParse(version?.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static OsSupport? Windows(string description, int build, DateOnly today)
    {
        bool Has(string text) => description.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Has("Server"))
        {
            // Halbjährliche Ausgaben (z. B. 23H2) stehen nicht in der Liste.
            return Server.FirstOrDefault(s => s.Build == build) is { Name: { } server } hit
                ? Create(server, hit.End, build < Server[0].Build ? Server[0].Name : null, today, build <= 9600 ? "ohne erweiterte Sicherheitsupdates (ESU)" : null) : null;
        }
        var windows = build >= 22000 ? "Windows 11" : "Windows 10";
        if (Has("LTSC") || Has("LTSB"))
            return Ltsc.FirstOrDefault(l => l.Build == build) is { Name: { } name } l ? Create($"{windows} {name}", Has("IoT") ? l.Iot : l.End, null, today, null) : null;
        if (Client.FirstOrDefault(c => c.Build == build) is not { Name: { } release } c)
            // Ältere Ausgaben als die hier genannten bekommen keine Updates mehr, neuere kennt diese Bastion-Version noch nicht.
            return build is >= 10240 and < 19045 ? Create($"{windows} (Build {build})", D(2025, 10, 14), NewestWindows, today, null) : null;
        // „Pro Education“ und „Pro for Workstations“ gehören zu Pro.
        var enterprise = !Has(" Pro") && (Has("Enterprise") || Has("Education"));
        return Create($"{windows} {release} ({(enterprise ? "Enterprise, Education" : "Home, Pro")})", enterprise ? c.Enterprise : c.Pro, build == 26300 || release == "26H1" ? null : NewestWindows, today,
            windows == "Windows 10" ? "ohne erweiterte Sicherheitsupdates (ESU)" : null);
    }

    private static OsSupport? Numbered(string name, int major, (int Major, DateOnly? End)[] releases, DateOnly today, string? hint)
    {
        var known = releases.Where(r => r.Major == major).ToList();
        if (known.Count == 0) return null;
        return Create($"{name} {major}", known[0].End, major < releases[0].Major ? $"{name} {releases[0].Major}" : null, today, hint);
    }

    private static OsSupport? UbuntuFor(string? version, DateOnly today)
    {
        if (Ubuntu.FirstOrDefault(u => u.Version == version) is not { Version: { } v } hit) return null;
        // Wer eine LTS-Fassung nutzt, bekommt auch nur die nächste LTS-Fassung angeboten.
        var newest = Ubuntu.First(u => !hit.Lts || u.Lts);
        var newer = string.CompareOrdinal(newest.Version, v) > 0 ? $"Ubuntu {newest.Version}{(newest.Lts ? " LTS" : "")}" : null;
        return Create($"Ubuntu {v}{(hit.Lts ? " LTS" : "")}", hit.End, newer, today, hit.Lts ? "ohne Ubuntu Pro" : null);
    }

    private static OsSupport Create(string name, DateOnly? end, string? newer, DateOnly today, string? hint)
    {
        var level = end is null ? newer is null ? "ok" : "info" : end < today ? "bad" : end.Value.DayNumber - today.DayNumber <= SoonDays ? "warn" : newer is null ? "ok" : "info";
        var date = end?.ToString("dd.MM.yyyy", German);
        var suffix = hint is null ? "" : $" ({hint})";
        var text = level switch
        {
            "bad" => $"{name} bekommt seit dem {date} keine Updates mehr{suffix}.",
            "warn" => $"{name} bekommt nur noch bis zum {date} Updates{suffix}.",
            _ => end is null ? $"{name} wird unterstützt, ein Ende steht noch nicht fest." : $"{name} bekommt Updates bis zum {date}{suffix}.",
        };
        return new OsSupport(level, name, end, newer, text + (newer is null ? "" : $" Neue Version: {newer}."));
    }

    /// <summary>Kurzform für die Spalte der Geräteliste.</summary>
    public string Short => End is null ? "Kein Ende bekannt" : Level == "bad" ? $"Abgelaufen {End:dd.MM.yyyy}" : $"Bis {End:dd.MM.yyyy}";
}
