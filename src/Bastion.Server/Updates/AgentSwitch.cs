using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>Was dem Umstieg eines Geräts auf den Go-Agent noch fehlt.</summary>
public enum AgentSwitchWait { None, Approval, Old }

/// <summary>
/// Unter Linux und macOS löst ab Agent 0.86.0 ein Agent in Go den bisherigen in .NET ab (ab 0.82.0). Der erste Wechsel geht nie von selbst:
/// Er braucht für das Gerät oder für alle eine Freigabe, auch wenn sich neue Agent-Versionen sonst automatisch verteilen. Danach sind
/// Updates wieder gewöhnliche Updates.
/// </summary>
public static class AgentSwitch
{
    public const string GoVersion = "0.86.0";
    /// <summary>Das Gerät darf umsteigen.</summary>
    public const string Go = "go";
    /// <summary>Das Gerät bleibt beim bisherigen Agent, jemand hat es zurückgestellt.</summary>
    public const string Old = "old";
    /// <summary>Einstellung: Der Umstieg ist für alle Geräte freigegeben.</summary>
    public const string Key = "agent.go";

    /// <summary>Gilt nur für Pakete, die es früher in .NET gab. Der kleine Agent war schon immer in Go.</summary>
    public static bool Concerns(string? rid) => rid is not null && (rid.StartsWith("linux-", StringComparison.OrdinalIgnoreCase) || rid.StartsWith("osx-", StringComparison.OrdinalIgnoreCase));

    public static bool IsOld(string? version, string? rid) => Concerns(rid) && UpdateSignature.IsValidVersion(version) && UpdateSignature.CompareVersions(version!, GoVersion) < 0;

    /// <summary>Darf ein Gerät mit <paramref name="installed"/> die Version <paramref name="target"/> bekommen?</summary>
    /// <param name="choice">Festlegung für das Gerät, <see cref="Go"/> oder <see cref="Old"/>.</param>
    /// <param name="forAll">Der Umstieg ist für alle freigegeben.</param>
    /// <param name="test">Das Gerät ist Testgerät für diese Version.</param>
    public static AgentSwitchWait WaitFor(string? installed, string target, string? rid, string? choice, bool forAll, bool test)
        => !IsOld(installed, rid) || UpdateSignature.CompareVersions(target, GoVersion) < 0 ? AgentSwitchWait.None
            : choice == Old ? AgentSwitchWait.Old : choice == Go || forAll || test ? AgentSwitchWait.None : AgentSwitchWait.Approval;
}

/// <summary>Schreibt, welche Geräte umsteigen dürfen und welche beim bisherigen Agent bleiben.</summary>
public sealed class AgentSwitches(AgentReleases releases, TimeProvider time)
{
    /// <summary>So lange darf ein zurückgestelltes Gerät sich noch mit dem Go-Agent melden: Wechsel, Probezeit und das nächste Inventar.</summary>
    private static readonly TimeSpan Settling = TimeSpan.FromMinutes(20);

    /// <param name="choice"><see cref="AgentSwitch.Go"/>, <see cref="AgentSwitch.Old"/> oder null für „nichts festgelegt“.</param>
    public async Task SetAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, string? choice, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await db.Agents.Where(a => agents.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.AgentSwitch, choice).SetProperty(a => a.AgentSwitchUtc, now), ct);
        if (choice == AgentSwitch.Old)
            // Auch als Testgerät bekäme es die Version sonst gleich wieder.
            foreach (var release in (await db.AgentReleases.Where(r => r.Kind == AgentReleaseEntity.AgentKind).ToListAsync(ct)).Where(r => r.TestAgents.Any(agents.Contains)))
                release.TestAgents = release.TestAgents.Where(id => !agents.Contains(id)).ToList();
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
    }

    public async Task ForAllAsync(BastionDbContext db, bool on, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == AgentSwitch.Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = AgentSwitch.Key });
        row.Value = on ? AgentSwitch.Go : "";
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
    }

    /// <summary>
    /// Läuft auf einem zurückgestellten Gerät nach einer Weile doch der Go-Agent, hat der Wechsel nicht geklappt oder jemand hat neu installiert.
    /// Dann gilt die Festlegung nicht mehr, sonst bliebe es für immer ohne Updates.
    /// </summary>
    public async Task ReportedAsync(BastionDbContext db, Guid agent, string? version, string? rid, CancellationToken ct)
    {
        if (!releases.IsHeld(agent) || !AgentSwitch.Concerns(rid) || AgentSwitch.IsOld(version, rid)) return;
        var before = time.GetUtcNow() - Settling;
        if (await db.Agents.AnyAsync(a => a.Id == agent && a.AgentSwitch == AgentSwitch.Old && a.AgentSwitchUtc < before, ct)) await SetAsync(db, [agent], null, ct);
    }
}

/// <summary>
/// Der .NET-Teil für die Bildschirm-Fernwartung unter Linux und macOS (ab 0.82.0). Er liegt im Agent-Paket neben dem Go-Agent und geht als
/// Zusatzprogramm „screen“ nur an Geräte mit grafischer Oberfläche, immer in der Version ihres Agents.
/// </summary>
public sealed class ScreenPackages(AgentReleases releases, UpdateSigningKey signingKey)
{
    public const string Tool = "screen";

    public ToolOfferDto? Offer(string? agentVersion, string? rid)
        => signingKey.IsLoaded && Find(agentVersion, rid) is { } package
            ? new ToolOfferDto(Tool, agentVersion!, package.Rid, package.Sha256, package.SizeBytes, signingKey.SignTool(Tool, package.Rid, agentVersion!, package.Sha256)) : null;

    public string? FileFor(string? agentVersion, string? rid) => Find(agentVersion, rid)?.Path;

    /// <summary>Auch aus einer zurückgezogenen Version: Wer sie schon hat, braucht den passenden Teil weiter.</summary>
    private (string Rid, string Path, long SizeBytes, string Sha256)? Find(string? agentVersion, string? rid)
        => AgentSwitch.Concerns(rid) && Agents.AgentPackageCatalog.Screens.FirstOrDefault(p => p.Rid == "screen-" + rid!.ToLowerInvariant()) is { } platform
            && releases.All.FirstOrDefault(r => r.Version == agentVersion) is { } release && releases.Package(release, platform) is { } package
            ? (rid!.ToLowerInvariant(), package.Path, package.SizeBytes, package.Sha256) : null;
}
