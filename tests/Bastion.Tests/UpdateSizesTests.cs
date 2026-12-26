using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class UpdateSizesTests
{
    private const long MB = 1L << 20;

    [Theory]
    // So meldet es Windows Update: die Summe für alle denkbaren Geräte.
    [InlineData("KB5143579", "Security Updates", 92_877, null, false)]
    [InlineData("KB2267602", "Definition Updates", 1_536, null, false)]
    [InlineData("KB2267602", "Aktualisierungen", 1_536, null, false)]
    [InlineData("KB5137299", "Security Updates", 203, null, true)]
    [InlineData("KB5007651", "Definition Updates", 22, null, true)]
    [InlineData(null, "Upgrades", 6_200, null, true)]
    [InlineData(null, "Homebrew (App)", 12_000, "cask", true)]
    public void Only_plausible_sizes_stay(string? kb, string category, long size, string? source, bool shown)
        => Assert.Equal(shown ? size * MB : null, UpdateSizes.Known(new UpdateDto("x", "Update", kb, category, null, size * MB, "available", null, false, source)).SizeBytes);

    [Fact]
    public void Device_list_counts_system_and_programs_apart()
    {
        AppVersionDto app = new("Editor", "editor", "1.0", "1.1", "snap");
        static string Json(AgentHealthDto h) => Bastion.Server.Agents.HealthStore.Serialize(h);
        Assert.Equal((5, 2), Bastion.Server.Pages.IndexModel.UpdateCounts(Json(new(null, false, [], [], OsUpdates: 2, AppUpdates: 3, AppUpdateList: [app]))));
        // Linux und Mac melden nur eine Zahl, darin stecken auch die Programme.
        Assert.Equal((5, 4), Bastion.Server.Pages.IndexModel.UpdateCounts(Json(new(null, false, [], [], OsUpdates: 5, AppUpdateList: [app]))));
        Assert.Equal((0, 0), Bastion.Server.Pages.IndexModel.UpdateCounts(Json(new(null, false, [], [], OsUpdates: 0, AppUpdateList: [app]))));
    }
}
