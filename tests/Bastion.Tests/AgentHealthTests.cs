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
    public void DriveTitlesForPartitionsWithoutLetter()
    {
        Assert.Equal("C:\\", DetailsModel.DriveTitle(new DriveDto("C:", null, "NTFS", 1, 1, true)));
        Assert.Equal("Daten", DetailsModel.DriveTitle(new DriveDto("E:", "Daten", "NTFS", 1, 1, false)));
        Assert.Equal("EFI-Systempartition", DetailsModel.DriveTitle(new DriveDto("", null, "FAT32", 1, 1, true, true, "efi")));
        Assert.Equal("Wiederherstellungspartition", DetailsModel.DriveTitle(new DriveDto("", null, "NTFS", 1, 1, true, true, "recovery")));
        Assert.Equal("Volume ohne Laufwerksbuchstaben", DetailsModel.DriveTitle(new DriveDto("", null, null, 0, 0, false, false, "volume")));
    }
}
