using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Paket eines Zusatzprogramms für eine Plattform.</summary>
/// <param name="Sha256">Prüfsumme des Pakets auf diesem Server.</param>
/// <param name="Source">Dasselbe Programm beim Herausgeber. Fehlt nur bei älteren Images.</param>
public sealed record ToolFile(string Rid, string Sha256, long SizeBytes, AgentToolSource? Source);

/// <summary>Eine Version von PowerShell 7 oder ffmpeg, die dieser Server verteilen kann.</summary>
/// <param name="Id">null = aus dem Image. Diese Version gilt ohne Freigabe.</param>
public sealed record ToolRelease(Guid? Id, string Tool, string Version, IReadOnlyDictionary<string, ToolFile> Files, IReadOnlySet<Guid> TestAgents, DateTimeOffset? ReleasedUtc)
{
    public bool Released => Id is null || ReleasedUtc is not null;
    public string Label => $"{ToolReleases.NameOf(Tool)} {Version}";
}

/// <summary>Reihenfolge, in der freigegebene Versionen von PowerShell 7 und ffmpeg an die Geräte gehen (ab 0.80.0). Eigene Einstellungen, dieselben Regeln wie beim Agent.</summary>
public sealed class ToolSchedule(TimeProvider time, ScheduleZones? zones = null) : AgentSchedule(time, zones)
{
    private volatile IReadOnlyDictionary<(Guid Agent, string Tool), string> _running = new Dictionary<(Guid, string), string>();

    /// <summary>Hat das Gerät die Version schon? Dann behält es sie, auch wenn die Reihenfolge danach strenger wird.</summary>
    public bool Runs(Guid agent, string tool, string version) => _running.TryGetValue((agent, tool), out var v) && v == version;

    /// <summary>So heißt eine Version in der Reihenfolge und unter den gelöschten.</summary>
    public static string Key(string tool, string version) => $"{tool} {version}";

    protected override async Task<IReadOnlyDictionary<string, IReadOnlySet<Guid>>> FailedAsync(BastionDbContext db, CancellationToken ct)
    {
        var all = await db.DeviceTools.AsNoTracking().Select(t => new { t.AgentId, t.Tool, t.Version, t.FailedVersion }).ToListAsync(ct);
        _running = all.Where(t => t.Version is not null).ToDictionary(t => (t.AgentId, t.Tool), t => t.Version!);
        return all.Where(t => t.FailedVersion is not null).GroupBy(t => Key(t.Tool, t.FailedVersion!)).ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(t => t.AgentId).ToHashSet());
    }
}

/// <summary>
/// Versionen von PowerShell 7 und ffmpeg für Windows-Geräte (ab 0.80.0): die aus dem Image und neuere, die Bastion beim Herausgeber geholt und geprüft hat.
/// Die Geräte laden sie selbst aus dem Internet. Eine Kopie auf dem Server ist für alle da, die dort nicht hinkommen.
/// </summary>
public sealed partial class ToolReleases(AgentToolCatalog image, UpdateSigningKey signingKey, ToolSchedule schedule, IOptions<BastionOptions> options, IOptions<TlsOptions> tls)
{
    public static readonly IReadOnlyList<string> Tools = [ToolSources.PowerShell, ToolSources.Ffmpeg];
    public static readonly IReadOnlyList<string> Rids = ["win-x64", "win-arm64"];
    /// <summary>So neue Geräte bekommen die Programme auch mit einem älteren Agent sofort, siehe <see cref="Offers"/>.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(1);
    private volatile IReadOnlyList<ToolRelease> _all = [];

    /// <summary>Je Programm die höchste Version zuerst.</summary>
    public IReadOnlyList<ToolRelease> All => _all;
    public ToolSchedule Schedule => schedule;
    /// <summary>Laden die Geräte zuerst aus dem Internet? Setzt <see cref="ToolUpdates"/>.</summary>
    public bool Internet { get; internal set; } = true;

    public string Directory => Path.Combine(tls.Value.DataDirectory, "tool-packages");
    public string PathOf(string tool, string version, string rid) => Path.Combine(Directory, $"{tool}-{version}-{rid}.zip");

    public static string NameOf(string tool) => tool switch { ToolSources.PowerShell => "PowerShell", ToolSources.Ffmpeg => "ffmpeg", _ => tool };

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}(?:\.\d{1,4})?(?:-\d{1,6}|-[0-9a-f]{12})?\z")] private static partial Regex VersionPattern();
    [GeneratedRegex(@"^(\d{1,4})\.(\d{1,4})(?:\.(\d{1,4}))?(?:-(\d{1,6})\z)?")] private static partial Regex Numbers();

    /// <summary>„7.6.11“, „8.1.3-1018“ (Stand nach 8.1.3) und die Schreibweise der Images bis 0.79.0, „8.1-4f1c0a9be2d3“.</summary>
    public static bool IsVersion(string? version) => version is not null && VersionPattern().IsMatch(version);

    public static readonly Comparer<string> Order = Comparer<string>.Create((a, b) =>
    {
        static int[] Parts(string v) => Numbers().Match(v) is { Success: true } m ? [.. Enumerable.Range(1, 4).Select(i => m.Groups[i].Success ? int.Parse(m.Groups[i].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : 0)] : [0, 0, 0, 0];
        return Parts(a).Zip(Parts(b), (x, y) => x.CompareTo(y)).FirstOrDefault(c => c != 0);
    });

    public static IReadOnlyList<ToolFile> Files(ToolReleaseEntity release)
    {
        try { return JsonSerializer.Deserialize<List<ToolFile>>(release.FilesJson) ?? []; }
        catch (JsonException) { return []; }
    }

    public async Task ReloadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var fromImage = Tools.SelectMany(tool => Rids.Select(rid => image.Find(tool, rid)).OfType<AgentTool>().GroupBy(t => t.Version)
            .Select(g => new ToolRelease(null, tool, g.Key, g.ToDictionary(t => t.Rid, t => new ToolFile(t.Rid, t.Sha256, t.SizeBytes, t.Source)), new HashSet<Guid>(), null))).ToList();
        // Fehlt die Datei auf dem Server, etwa nach dem Einspielen einer Sicherung, holt die nächste Suche sie wieder. Was auch im Image steckt, kommt von dort.
        var stored = (await db.ToolReleases.AsNoTracking().ToListAsync(ct)).Where(r => Tools.Contains(r.Tool) && !fromImage.Any(i => i.Tool == r.Tool && i.Version == r.Version))
            .Select(r => new ToolRelease(r.Id, r.Tool, r.Version, Files(r).Where(f => File.Exists(PathOf(r.Tool, r.Version, f.Rid))).ToDictionary(f => f.Rid), r.TestAgents.ToHashSet(), r.ReleasedUtc));
        _all = [.. fromImage.Concat(stored).OrderBy(r => r.Tool == ToolSources.PowerShell ? 0 : 1).ThenByDescending(r => r.Version, Order)];
    }

    private bool Gets(Guid agent, ToolRelease r) => r.Id is null || r.TestAgents.Contains(agent)
        || r.Released && (schedule.Runs(agent, r.Tool, r.Version) || schedule.WaitFor(agent, ToolSchedule.Key(r.Tool, r.Version), r.ReleasedUtc) is null);

    /// <summary>Diese Version soll das Gerät gerade haben.</summary>
    public ToolRelease? For(Guid agent, string? rid, string tool) => rid is null ? null : _all.FirstOrDefault(r => r.Tool == tool && r.Files.ContainsKey(rid) && Gets(agent, r));

    /// <summary>Freigegeben, aber das Gerät ist noch nicht dran.</summary>
    public (ToolRelease Release, AgentWait Wait)? PlannedFor(Guid agent, string? rid, string tool)
        => rid is not null && _all.FirstOrDefault(r => r.Tool == tool && r.Files.ContainsKey(rid) && r.Released) is { } r && !Gets(agent, r)
           && schedule.WaitFor(agent, ToolSchedule.Key(r.Tool, r.Version), r.ReleasedUtc) is { } wait ? (r, wait) : null;

    /// <summary>
    /// Signierte Angebote für ein Gerät, leer wenn Agent-Updates in der Konfiguration abgeschaltet sind.
    /// Ältere Agents können nur vom Server laden. Damit nach einem Update nicht alle auf einmal kommen, warten sie auf den neuen Agent. Frisch installierte nicht, denen fehlen die Programme noch.
    /// </summary>
    public IReadOnlyList<ToolOfferDto> Offers(Guid agent, string? agentVersion, string? rid, DateTimeOffset createdUtc, bool now = false)
    {
        if (!options.Value.AgentAutoUpdate || !signingKey.IsLoaded || rid is null || !Rids.Contains(rid)) return [];
        var direct = AgentFeatures.Supports(agentVersion, AgentFeatures.ToolSourceMinVersion);
        List<ToolOfferDto> offers = [];
        foreach (var tool in Tools)
        {
            if (For(agent, rid, tool) is not { } release) continue;
            var file = release.Files[rid];
            var source = Internet ? file.Source : null;
            if (source is not null && !direct && DateTimeOffset.UtcNow - createdUtc > Fresh) continue;
            offers.Add(new(tool, release.Version, rid, file.Sha256, file.SizeBytes, signingKey.SignTool(tool, rid, release.Version, file.Sha256),
                source is not null && direct ? new(source.Url, source.Sha256, source.SizeBytes, signingKey.SignTool(tool, rid, release.Version, source.Sha256)) : null, now));
        }
        return offers;
    }

    /// <summary>Datei zum Herunterladen. Ältere Agents nennen keine Version, dann ist es die für dieses Gerät.</summary>
    public string? FileFor(Guid agent, string rid, string tool, string? version)
    {
        var release = version is null ? For(agent, rid, tool) : _all.FirstOrDefault(r => r.Tool == tool && r.Version == version && r.Files.ContainsKey(rid));
        return release is null ? null : release.Id is null ? image.Find(tool, rid)?.Path : PathOf(tool, release.Version, rid);
    }

    /// <summary>Was ein Gerät meldet.</summary>
    public static async Task StoreAsync(BastionDbContext db, Guid agent, IReadOnlyList<ToolStateDto>? tools, DateTimeOffset now, CancellationToken ct)
    {
        var fresh = (tools ?? []).Where(t => t?.Name is not null && Tools.Contains(t.Name)).DistinctBy(t => t.Name).ToDictionary(t => t.Name);
        if (fresh.Count == 0) return;
        static string? Version(string? v) => IsVersion(v) ? v : null;
        static string? Clip(string? v, int max) => CleanText.Of(v) is { Length: > 0 } t ? t[..Math.Min(t.Length, max)] : null;
        var known = await db.DeviceTools.Where(t => t.AgentId == agent).ToListAsync(ct);
        db.DeviceTools.RemoveRange(known.Where(k => !fresh.ContainsKey(k.Tool)));
        foreach (var t in fresh.Values)
        {
            if (known.FirstOrDefault(k => k.Tool == t.Name) is not { } row) db.DeviceTools.Add(row = new() { AgentId = agent, Tool = t.Name });
            row.Version = Version(t.Version);
            row.LoadedFrom = row.Version is not null && t.From is ToolStateDto.Internet or ToolStateDto.Server ? t.From : null;
            row.FailedVersion = Version(t.FailedVersion);
            row.Error = row.FailedVersion is null ? null : Clip(t.Error, 500);
            row.Own = Clip(t.Own, 32);
            row.AtUtc = now;
        }
        await db.SaveChangesAsync(ct);
    }
}
