using Bastion.Server.Agents;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class PendingUpdatesTests
{
    private static readonly AppVersionDto SevenZip = new("7-Zip", "7zip.7zip", "26.04", "26.06", "winget");
    private static readonly AppVersionDto Current = new("Editor", "example.editor", "1.0", null, "winget");
    private static readonly UpdateDto Kb = new("0b5f", "Sicherheitsupdate", "KB5000001", "Security Updates", "Critical", 1000, "available", null, true);
    private static readonly UpdateDto AppAsUpdate = new("winget:7zip.7zip", "7-Zip", null, "winget", null, null, "available", null, false, "winget", "26.04", "26.06");

    private static UpdateStateDto State(string? job = null, DateTimeOffset? scanned = null)
        => new(scanned, "Windows Update", [Kb, AppAsUpdate], [], job, 0, null, null, false, true, [SevenZip, Current]);

    [Fact]
    public void Merge_TakesLiveResultIntoStoredHealth()
    {
        var stored = new AgentHealthDto("default", true, ["x"], []);
        var merged = PendingUpdates.Merge(stored, State(scanned: DateTimeOffset.UtcNow), windows: true)!;
        Assert.Equal(["7zip.7zip"], merged.AppUpdateList!.Select(a => a.Id));
        Assert.Equal(1, merged.AppUpdates);
        // Das winget-Update zählt nicht zusätzlich als Windows-Update.
        Assert.Equal(1, merged.OsUpdates);
        Assert.Equal(["0b5f"], merged.OsUpdateList!.Select(u => u.Id));
        Assert.True(merged.RebootPending);
        // Nach dem Speichern und Lesen ist derselbe Stand keine Änderung mehr.
        Assert.Null(PendingUpdates.Merge(HealthStore.Parse(HealthStore.Serialize(merged)), State(scanned: DateTimeOffset.UtcNow), windows: true));
    }

    [Fact]
    public void Merge_IgnoresUnfinishedScans()
    {
        Assert.Null(PendingUpdates.Merge(null, State(job: "scan", scanned: DateTimeOffset.UtcNow), windows: true));
        Assert.Null(PendingUpdates.Merge(null, new UpdateStateDto(null, null, [], [], null, 0, null, null, false, true), windows: true));
    }

    [Fact]
    public void KeepLast_SurvivesAgentRestartButAcceptsEmptyResult()
    {
        var stored = new AgentHealthDto(null, null, null, null, OsUpdates: 1, AppUpdates: 1, AppUpdateList: [SevenZip], OsUpdateList: [Kb]);
        var restarted = PendingUpdates.KeepLast(new AgentHealthDto(null, false, null, null), stored);
        Assert.Single(restarted.AppUpdateList!);
        Assert.Equal(1, restarted.OsUpdates);
        var done = PendingUpdates.KeepLast(new AgentHealthDto(null, false, null, null, OsUpdates: 0, AppUpdates: 0, AppUpdateList: [], OsUpdateList: []), stored);
        Assert.Empty(done.AppUpdateList!);
        Assert.Equal(0, done.OsUpdates);
    }

    [Fact]
    public void Optionale_Updates_zaehlen_nicht_als_ausstehend()
    {
        var preview = Kb with { Id = "vorschau", Kb = "KB5000009", Optional = true };
        var stored = new AgentHealthDto("default", true, ["x"], []);
        var merged = PendingUpdates.Merge(stored, State(scanned: DateTimeOffset.UtcNow) with { Optional = [preview] }, windows: true)!;
        Assert.Equal(1, merged.OsUpdates);
        Assert.Equal(["0b5f"], merged.OsUpdateList!.Select(u => u.Id));
        Assert.Equal(["vorschau"], merged.OptionalUpdates!.Select(u => u.Id));
        var read = HealthStore.Parse(HealthStore.Serialize(merged));
        Assert.Null(PendingUpdates.Merge(read, State(scanned: DateTimeOffset.UtcNow) with { Optional = [preview] }, windows: true));
        // Bietet Windows es nicht mehr an, verschwindet es.
        Assert.Null(PendingUpdates.Merge(read, State(scanned: DateTimeOffset.UtcNow), windows: true)!.OptionalUpdates);
        // Nach einem Neustart des Agents bleibt es bis zur nächsten Suche, danach gilt sein Stand.
        Assert.Single(PendingUpdates.KeepLast(new AgentHealthDto(null, false, null, null), merged).OptionalUpdates!);
        Assert.Null(PendingUpdates.KeepLast(new AgentHealthDto(null, false, null, null, OsUpdates: 0, OsUpdateList: []), merged).OptionalUpdates);
    }
}
