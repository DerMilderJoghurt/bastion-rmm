using Bastion.Agent.Actions;
using Bastion.Server.Pages.Devices;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class AgentHealthTests
{
    [Fact]
    public void OnlyRepeatedProblemsInWindowAreReported()
    {
        var log = new LogBuffer();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 3; i++) log.Track("ERROR", "Hub", "Verbindung zu {Url} fehlgeschlagen", $"Verbindung zu x{i} fehlgeschlagen", now.AddMinutes(-i));
        log.Track("WARN", "Updater", "einmal", "einmal", now);
        // Alt: außerhalb des Fensters
        for (var i = 0; i < 5; i++) log.Track("WARN", "Alt", "alt", "alt", now - LogBuffer.ProblemWindow - TimeSpan.FromMinutes(1));
        var problems = log.RecurringProblems(now);
        var p = Assert.Single(problems);
        Assert.Equal("Hub", p.Source);
        Assert.Equal(3, p.Count);
        Assert.Equal("ERROR", p.Level);
    }

    [Fact]
    public void SolvedProblemsDisappear()
    {
        var log = new LogBuffer();
        void Fail(string source, string? subject) { for (var i = 0; i < 3; i++) log.Track("WARN", source, "fehlgeschlagen", "fehlgeschlagen", subject: subject); }
        Fail("AgentConnectionService", null); Fail("AgentActionRunner", "software"); Fail("AgentActionRunner", "roles");
        Assert.Equal(3, log.RecurringProblems().Count);
        log.Resolve("AgentConnectionService");
        log.Resolve("AgentActionRunner", "software");
        Assert.Single(log.RecurringProblems());
    }

    [Fact]
    public void OneFailedInventoryPartIsEnough()
    {
        var log = new LogBuffer();
        log.Track("WARN", "InventoryCollector", "x", "Rollen nicht abgefragt", subject: "Rollen");
        var p = Assert.Single(log.RecurringProblems());
        Assert.Equal("Inventarisierung", Bastion.Server.Agents.AgentProblems.Area(p.Source));
        Assert.False(Bastion.Server.Agents.AgentProblems.IsSevere(p));
        Assert.True(Bastion.Server.Agents.AgentProblems.IsSevere(p with { Level = "ERROR" }));
        log.Resolve("InventoryCollector");
        Assert.Empty(log.RecurringProblems());
    }

    [Fact]
    public void OldAgentsShowOnlyCurrentProblems()
    {
        var now = DateTimeOffset.UtcNow;
        AgentProblemDto P(string source, int minutes) => new("WARN", source, "x", 11, now.AddMinutes(-minutes));
        var health = new AgentHealthDto(null, null, null, [P("AgentConnectionService", 1), P("UpdateManager", 90), P("UpdateManager", 5)]);
        Assert.Equal(health.Problems![2], Assert.Single(Bastion.Server.Agents.AgentProblems.Current(health, now)));
        Assert.Empty(Bastion.Server.Agents.AgentProblems.Current(null, now));
    }

    [Fact]
    public void DriveTitlesForPartitionsWithoutLetter()
    {
        Assert.Equal("C:\\", DetailsModel.DriveTitle(new DriveDto("C:", null, "NTFS", 1, 1, true)));
        Assert.Equal("Daten", DetailsModel.DriveTitle(new DriveDto("E:", "Daten", "NTFS", 1, 1, false)));
        Assert.Equal("EFI-Systempartition", DetailsModel.DriveTitle(new DriveDto("", null, "FAT32", 1, 1, true, true, "efi")));
        Assert.Equal("Wiederherstellungspartition", DetailsModel.DriveTitle(new DriveDto("", null, "NTFS", 1, 1, true, true, "recovery")));
        Assert.Equal("Volume ohne Laufwerksbuchstaben", DetailsModel.DriveTitle(new DriveDto("", null, null, 0, 0, false, false, "volume")));
    }
}
