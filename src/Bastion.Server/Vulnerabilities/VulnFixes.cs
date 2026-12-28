using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Wie Bastion die Lücken eines Programms auf einem Gerät schließen kann.</summary>
/// <param name="Version">Zielversion oder KB-Nummer.</param>
/// <param name="Args">Auftrag für den Agent (AgentActions.UpdateAction).</param>
/// <param name="Closes">So viele Lücken schließt das Update.</param>
public sealed record VulnFix(string Version, string Source, IReadOnlyDictionary<string, string> Args, int Closes, string Permission)
{
    public string Action => Args.GetValueOrDefault("op") == "appupgrade" ? "apps.appupgrade" : "updates.install";

    /// <summary>„quelle:paket“ für „Neu installieren“, null bei Windows-Updates und mehreren Paketen auf einmal.</summary>
    public string? Package => Args.GetValueOrDefault("op") == "appupgrade" ? Args.GetValueOrDefault("id") : Source is "apt" or "dnf" or "zypper" or "pacman" or "apk" or "pkg" && Args.GetValueOrDefault("ids") is { } ids && !ids.Contains(',') ? $"{Source}:{VulnFixes.Name(ids, Source)}" : null;
}

/// <summary>Gleiche Lücken eines Programms zusammengefasst: Für den Vergleich zählt nur, ab wann sie behoben sind.</summary>
internal sealed record VulnGap(string? Fixed, string? Last, string? Note, int Count);

/// <summary>
/// Sucht zu einem Programm mit Lücken das passende Update aus dem letzten Inventar. Es gibt nur dann eines, wenn es mindestens eine der Lücken schließt.
/// </summary>
internal static partial class VulnFixes
{
    [GeneratedRegex(@"^[a-z][a-z0-9]{1,15}:[A-Za-z0-9][A-Za-z0-9._+\-@/]{0,127}$")] private static partial Regex Package();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+:_@-]{0,127}$")] private static partial Regex UpdateId();
    [GeneratedRegex(@"(?:Kumulatives Update|Cumulative Update|Sicherheitsupdate|Security Update|Monthly Rollup|Monatliches Sicherheitsqualitätsrollup).*Windows|Windows.*(?:Security Update|Sicherheitsupdate|Kumulatives Update|Cumulative Update)", RegexOptions.IgnoreCase)] private static partial Regex Cumulative();
    [GeneratedRegex(@"\.NET|Preview|Vorschau|Malicious|bösartig", RegexOptions.IgnoreCase)] private static partial Regex NotSystem();

    public static VulnFix? Find(VulnProgramEntity program, IReadOnlyCollection<VulnGap> gaps, AgentHealthDto? health, string platform) => program.Kind switch
    {
        "os" when platform == "windows" => Windows(gaps, health?.OsUpdateList ?? []),
        "package" => Packages(program, gaps, health?.OsUpdateList ?? []),
        "installed" => App(program, gaps, health?.AppUpdateList ?? []),
        _ => null,
    };

    private static VulnFix? Windows(IReadOnlyCollection<VulnGap> gaps, IReadOnlyList<UpdateDto> updates)
    {
        var known = gaps.Select(g => g.Note).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Sammelupdates enthalten alle früheren. Das neueste schließt deshalb auch, was ältere KB-Nummern trägt.
        var update = updates.Where(u => u.Status == "available" && UpdateId().IsMatch(u.Id) && !NotSystem().IsMatch(u.Title) && (u.Kb is { } kb && known.Contains(kb) || Cumulative().IsMatch(u.Title)))
            .OrderByDescending(u => u.Date).ThenByDescending(u => u.Kb).FirstOrDefault();
        var closes = gaps.Where(g => g.Fixed is not null).Sum(g => g.Count);
        return update is null || closes == 0 ? null : new VulnFix(update.Kb ?? update.Title, "Windows Update", new Dictionary<string, string> { ["op"] = "install", ["ids"] = update.Id }, closes, Permissions.UpdatesInstallNow);
    }

    /// <summary>„curl:amd64“ (apt) und „apk:curl“ → curl</summary>
    internal static string Name(string id, string? source) => source is not null && id.StartsWith(source + ":", StringComparison.Ordinal) ? id[(source.Length + 1)..] : id.Split(':')[0];

    /// <summary>Die OPNsense aktualisiert sich nur im Ganzen und startet dabei neu. Das geht nur bewusst unter „Updates“, nicht von hier aus.</summary>
    private static VulnFix? Packages(VulnProgramEntity program, IReadOnlyCollection<VulnGap> gaps, IReadOnlyList<UpdateDto> updates)
    {
        var names = (program.Packages ?? program.Name).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var mine = updates.Where(u => u.Status == "available" && UpdateId().IsMatch(u.Id) && names.Contains(Name(u.Id, u.Source)) && u.Source != "opnsense").ToList();
        if (mine.Count == 0) return null;
        var scheme = mine[0].Source switch { "dnf" when program.Match.Length > 0 => VersionOrder.Rpm, "zypper" => VersionOrder.Rpm, "apk" => VersionOrder.Apk, "pkg" => VersionOrder.Pkg, _ => VersionOrder.Dpkg };
        var version = mine.Select(u => u.NewVersion).OfType<string>().FirstOrDefault();
        var closes = gaps.Where(g => g.Fixed is { } f && (version is null || VersionOrder.Compare(scheme, Epoch(version, f), f) >= 0)).Sum(g => g.Count);
        return closes == 0 ? null : new VulnFix(version ?? "Paketupdate", mine[0].Source ?? "Paketupdate", new Dictionary<string, string> { ["op"] = "install", ["ids"] = string.Join(',', mine.Select(u => u.Id).Distinct()) }, closes, Permissions.UpdatesInstallNow);
    }

    /// <summary>Die Update-Liste nennt die Epoche nicht immer, die Liste der Lücken schon.</summary>
    private static string Epoch(string version, string like) => !version.Contains(':') && like.IndexOf(':') is > 0 and var i ? like[..(i + 1)] + version : version;

    private static VulnFix? App(VulnProgramEntity program, IReadOnlyCollection<VulnGap> gaps, IReadOnlyList<AppVersionDto> updates)
    {
        var candidates = updates.Where(u => !string.IsNullOrEmpty(u.Available) && Package().IsMatch(u.Source + ":" + u.Id)).ToList();
        var update = candidates.FirstOrDefault(u => string.Equals(u.Name, program.Name, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(u => string.Equals(KnownPrograms.Group(u.Name), program.Group, StringComparison.OrdinalIgnoreCase));
        if (update is null) return null;
        var version = update.Available!;
        var closes = gaps.Where(g => g.Fixed is { } f ? VersionOrder.Compare("", version, f) >= 0 : g.Last is { } l && VersionOrder.Compare("", version, l) > 0).Sum(g => g.Count);
        return closes == 0 ? null : new VulnFix(version, update.Source, new Dictionary<string, string> { ["op"] = "appupgrade", ["id"] = update.Source + ":" + update.Id, ["name"] = update.Name }, closes, Permissions.SoftwareInstallUpgrade);
    }
}
