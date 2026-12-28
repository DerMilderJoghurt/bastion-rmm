using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Extensions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>
/// Gleicht offene Installationsfehler mit dem Inventar ab (ab 0.84.2). Hat jemand das Programm am Gerät selbst installiert, aktualisiert oder entfernt,
/// erfährt Bastion davon nur aus der Software-Liste. Im Zweifel bleibt der Fall offen: wenn mehrere Programme passen oder die Version nichts belegt.
/// </summary>
public static partial class InstallMatches
{
    private static readonly string[] SystemPackages = ["apt", "dnf", "zypper", "pacman", "apk", "opkg", "pkg"];
    private static readonly string[] Apps = ["winget", "office", "brew", "cask", "mau", "sparkle", "snap", "flatpak"];

    /// <summary>Nach einem vollständigen Inventar, dessen Software-Liste lückenlos ist.</summary>
    public static async Task CloseAsync(BastionDbContext db, Guid agent, DateTimeOffset now, OwnPackages.OwnOrders? own = null, CancellationToken ct = default)
    {
        var open = await db.InstallFailures.AsNoTracking().Where(f => f.AgentId == agent && f.FixedUtc == null)
            .Select(f => new InstallFailureEntity { Id = f.Id, AtUtc = f.AtUtc, Action = f.Action, Key = f.Key, Title = f.Title, Source = f.Source, Version = f.Version }).ToListAsync(ct);
        if (open.Count == 0) return;
        var state = await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => new { a.SoftwareJson, a.HealthJson }).FirstOrDefaultAsync(ct);
        if (Read<List<SoftwareDto>>(state?.SoftwareJson) is not { Count: > 0 and < SoftwareStore.MaxEntries } software) return;
        if (own is not null) await own.CloseAsync(db, agent, software, now, ct);
        var since = open.Min(f => f.AtUtc);
        var changes = await db.DeviceChanges.AsNoTracking().Where(c => c.AgentId == agent && c.Area == DeviceChanges.Software && c.AtUtc > since).ToListAsync(ct);
        // Kennt die Paketverwaltung das Programm, nennt sie seinen Namen in der Software-Liste. Der Fall selbst trägt nach einer Installation oft nur den Namen aus der Paketquelle.
        var apps = Read<UpdateStateDto>(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent && s.Kind == AgentActions.Updates).Select(s => s.DataJson).FirstOrDefaultAsync(ct))?.Apps ?? [];
        var pending = HealthStore.Parse(state!.HealthJson)?.AppUpdateList ?? [];
        var done = open.Where(f => IsDone(f, software, changes, Find(apps, f.Key)?.Name, Find(pending, f.Key)?.Available)).Select(f => f.Id).ToList();
        if (done.Count > 0) await db.InstallFailures.Where(f => done.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.FixedUtc, now), ct);
    }

    /// <param name="changes">Änderungen an der Software dieses Geräts.</param>
    /// <param name="known">Name des Programms laut Paketverwaltung.</param>
    /// <param name="offered">Version, auf die das Update noch aussteht.</param>
    internal static bool IsDone(InstallFailureEntity f, IReadOnlyList<SoftwareDto> software, IReadOnlyList<DeviceChangeEntity> changes, string? known, string? offered)
    {
        var listed = f.Key.Contains('|');
        var manager = listed ? "" : f.Key.IndexOf(':') is > 0 and var colon ? f.Key[..colon] : f.Source;
        var package = !listed && f.Key.StartsWith(manager + ":", StringComparison.Ordinal) ? f.Key[(manager.Length + 1)..] : f.Key;
        var system = SystemPackages.Contains(manager);
        // Windows-Updates, BIOS, Übernahmen und Docker-Images stehen nicht in der Software-Liste.
        if (!listed && !system && !Apps.Contains(manager) && !ExtensionPackage.IsId(manager)) return false;

        var names = new[] { f.Title, known }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => PackageTakeovers.KeyOf(n!)).ToHashSet();
        bool Named(string name) => system ? name.Equals(package, StringComparison.OrdinalIgnoreCase) : names.Contains(PackageTakeovers.KeyOf(name));
        var found = software.Where(s => s.Id.Equals(listed ? f.Key : $"{manager}|{package}", StringComparison.OrdinalIgnoreCase) || Named(s.Name)).ToList();
        var later = changes.Where(c => c.AtUtc > f.AtUtc && Named(c.Name)).ToList();

        if (f.Action == InstallActions.Uninstall)
            // Programme einzelner Benutzer fehlen auch, wenn sich deren Registrierung gerade nicht lesen lässt. Da zählt nur der Änderungsverlauf.
            return found.Count == 0 && (listed && !f.Key.StartsWith("HKU:", StringComparison.OrdinalIgnoreCase) || later.Any(c => c.Kind == DeviceChanges.Removed));

        if (found is not [var app]) return false;
        var renewed = later.Any(c => c.Kind == DeviceChanges.Added || c.Kind == DeviceChanges.Changed && Order(app, c.After, c.Before) > 0);
        if (f.Action is InstallActions.Reinstall or InstallActions.CleanReinstall) return renewed || app.Installed > DateOnly.FromDateTime(f.AtUtc.LocalDateTime);
        // Steht das Update noch aus, entscheidet dessen Version. Die Liste kann älter sein als das Inventar.
        if ((offered ?? f.Version) is { } wanted) return Order(app, app.Version, wanted) >= 0;
        // Ohne Zielversion steht im Namen oft die, die damals installiert war: „Seafile 9.0.21“.
        return renewed || f.Action == InstallActions.Upgrade && InName().Match(f.Title) is { Success: true } old && Order(app, app.Version, old.Value) > 0;
    }

    /// <summary>null, wenn eine der beiden keine Version ist.</summary>
    private static int? Order(SoftwareDto app, string? a, string? b)
        => a is null || b is null || !a.Any(char.IsAsciiDigit) || !b.Any(char.IsAsciiDigit) ? null : VersionOrder.Compare(app.Source, a, b);

    private static AppVersionDto? Find(IReadOnlyList<AppVersionDto> list, string key) => list.FirstOrDefault(a => $"{a.Source}:{a.Id}".Equals(key, StringComparison.OrdinalIgnoreCase));

    private static T? Read<T>(string? json) where T : class
    {
        try { return json is null ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    [GeneratedRegex(@"(?<=^|\s|\bv)\d+(?:\.\d+)+(?=\s|$)", RegexOptions.IgnoreCase)] private static partial Regex InName();
}
