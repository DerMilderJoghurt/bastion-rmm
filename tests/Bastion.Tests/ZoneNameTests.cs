using Bastion.Server.Assignments;

namespace Bastion.Tests;

public class ZoneNameTests
{
    [Theory]
    [InlineData("W. Europe Standard Time", "Europe/Berlin")]
    [InlineData("W. Europe Standard Time (UTC+01:00)", "Europe/Berlin")]
    [InlineData("Europe/Vienna (UTC+01:00)", "Europe/Vienna")]
    [InlineData("America/New_York", "America/New_York")]
    [InlineData("Etc/UTC", "UTC")]
    [InlineData("Coordinated Universal Time", "UTC")]
    [InlineData("UTC (UTC+00:00)", "UTC")]
    [InlineData("CET", "CET")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void ShowsTheZoneByName(string? reported, string? expected) => Assert.Equal(expected, ZoneNames.Of(reported));

    [Fact]
    public void WindowsNamesPassTheCheckOfTheAgent()
    {
        Assert.Equal("W. Europe Standard Time", ZoneNames.Windows("Europe/Berlin"));
        Assert.Null(ZoneNames.Windows("Gibt/Es nicht"));
        foreach (var zone in Bastion.Server.Pages.Devices.DetailsModel.TimeZones)
            Assert.Matches("^[A-Za-z0-9 .()+-]{1,64}$", ZoneNames.Windows(zone));
    }
}
