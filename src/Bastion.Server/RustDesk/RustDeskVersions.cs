using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.RustDesk;

/// <summary>Einstellung und Stand der RustDesk-Updates.</summary>
/// <param name="Auto">Neue Versionen von selbst verteilen, sonst zeigt Bastion sie nur an.</param>
/// <param name="Days">So viele Tage muss eine Version schon veröffentlicht sein.</param>
/// <param name="Active">Verteilte Version, wenn sie neuer ist als die eingebaute.</param>
/// <param name="Found">Neuere Version des Herstellers, die noch nicht verteilt wird.</param>
public sealed record RustDeskUpdateState(bool Auto = true, int Days = RustDeskUpdateState.DefaultDays, RustDeskRelease? Active = null, RustDeskRelease? Found = null, DateTimeOffset? CheckedUtc = null)
{
    public const int DefaultDays = 3;
    public static IReadOnlyList<(int Days, string Label)> Waits { get; } = [(0, "Sofort"), (3, "3 Tage nach Erscheinen"), (7, "7 Tage nach Erscheinen"), (14, "14 Tage nach Erscheinen")];

    /// <summary>Verteilt wird von selbst nur, was lange genug draußen ist.</summary>
    public bool IsDue(DateTimeOffset now) => Auto && Found is { } f && f.PublishedUtc.AddDays(Days) <= now;
}

/// <summary>
/// Welche RustDesk-Version die Agents bekommen (ab 0.64.0): die eingebaute oder eine neuere vom Hersteller. Die Dateien laden die Agents selbst
/// von dort, die Prüfsummen nennt GitHub zu jeder Datei des Releases.
/// </summary>
public sealed partial class RustDeskVersions
{
    private const string SettingKey = "rustdesk.updates";
    /// <summary>Ab hier wartet der Agent mit einem Update, bis niemand mehr verbunden ist. Ältere bekommen nur die eingebaute Version.</summary>
    public const string AgentMinVersion = "0.59.0";

    private volatile RustDeskUpdateState _state = new();
    public RustDeskUpdateState State => _state;
    public RustDeskRelease Current => _state.Active is { } a && IsNewer(a.Version, RustDeskPackages.BuiltIn.Version) ? a : RustDeskPackages.BuiltIn;
    public RustDeskRelease For(AgentEntity agent) => AgentFeatures.Supports(agent.AgentVersion, AgentMinVersion) ? Current : RustDeskPackages.BuiltIn;

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}$")]
    private static partial Regex VersionPattern();
    public static bool IsNewer(string a, string b) => Version.TryParse(a, out var x) && Version.TryParse(b, out var y) && x > y;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { if (json is not null) _state = JsonSerializer.Deserialize<RustDeskUpdateState>(json) ?? new(); }
        catch (JsonException) { _state = new(); }
    }

    public async Task SaveAsync(BastionDbContext db, RustDeskUpdateState state, CancellationToken ct)
    {
        // Was die eingebaute Version inzwischen eingeholt hat, ist erledigt.
        if (state.Found is { } f && (state.Active is { } a && !IsNewer(f.Version, a.Version) || !IsNewer(f.Version, RustDeskPackages.BuiltIn.Version))) state = state with { Found = null };
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = SettingKey });
        row.Value = JsonSerializer.Serialize(state);
        await db.SaveChangesAsync(ct);
        _state = state;
    }

    /// <summary>Liest das neueste Release des Herstellers. Es muss alle Dateien samt Prüfsumme enthalten, sonst gibt es eine Meldung.</summary>
    internal static RustDeskRelease Read(GitHubRelease release)
    {
        var version = release.TagName?.TrimStart('v') ?? "";
        if (release.Draft || release.Prerelease || !VersionPattern().IsMatch(version)) throw new InvalidDataException("GitHub nennt gerade keine fertige Version von RustDesk.");
        var files = new List<RustDeskFile>();
        foreach (var known in RustDeskPackages.BuiltIn.Files)
        {
            var name = RustDeskPackages.FileName(version, known.Suffix);
            var asset = release.Assets?.FirstOrDefault(a => a.Name == name) ?? throw new InvalidDataException($"Im Release {version} von RustDesk fehlt {name}.");
            if (asset.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(char.IsAsciiHexDigitLower))
                throw new InvalidDataException($"GitHub nennt für {name} keine Prüfsumme.");
            files.Add(known with { Size = asset.Size, Sha256 = digest[7..] });
        }
        return new(version, release.PublishedAt, files);
    }

    public sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? TagName, bool Draft, bool Prerelease, [property: JsonPropertyName("published_at")] DateTimeOffset PublishedAt, List<GitHubFile>? Assets);
    public sealed record GitHubFile(string Name, long Size, string? Digest);
}
