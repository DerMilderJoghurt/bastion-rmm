using Bastion.Agent.Platform;

namespace Bastion.Tests;

public class LinuxOsReleaseTests
{
    [Fact]
    public void ParseOsRelease_ReadsQuotedAndUnquotedValues()
    {
        string[] lines =
        [
            "PRETTY_NAME=\"Ubuntu 24.04.1 LTS\"",
            "ID=ubuntu",
            "# Kommentar",
            "",
            "VERSION_ID=\"24.04\"",
        ];

        var values = OsReleaseParser.Parse(lines);

        Assert.Equal("Ubuntu 24.04.1 LTS", values["PRETTY_NAME"]);
        Assert.Equal("ubuntu", values["ID"]);
        Assert.Equal("24.04", values["VERSION_ID"]);
        Assert.False(values.ContainsKey("# Kommentar"));
    }
}
