using Bastion.Server;

namespace Bastion.Tests;

public class AppInfoTests
{
    [Fact]
    public void Version_HasNoBuildMetadata()
    {
        var version = AppInfo.Version;

        Assert.DoesNotContain('+', version);
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", version);
        Assert.StartsWith(typeof(AppInfo).Assembly.GetName().Version!.ToString(3), version);
    }
}
