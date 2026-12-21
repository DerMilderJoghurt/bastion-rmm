using Bastion.Server.Agents;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Tests;

public class AgentDownloadTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly IDataProtectionProvider Keys = new EphemeralDataProtectionProvider();

    [Fact]
    public void Link_IsValidOnlyForItsPlatform()
    {
        var links = new AgentDownloadLinks(Keys, TimeProvider.System);
        var token = links.CreateToken("linux-x64");
        Assert.True(links.IsValid(token, "linux-x64"));
        Assert.False(links.IsValid(token, "win-x64"));
        Assert.False(links.IsValid(token + "x", "linux-x64"));
        Assert.False(links.IsValid("", "linux-x64"));
        Assert.False(links.IsValid("nicht-base64!", "linux-x64"));
    }

    [Fact]
    public void Link_Expires()
    {
        var old = new AgentDownloadLinks(Keys, new FixedTime(DateTimeOffset.UtcNow.AddDays(-2)));
        var token = old.CreateToken("win-x64");
        Assert.False(new AgentDownloadLinks(Keys, TimeProvider.System).IsValid(token, "win-x64"));
    }

    [Fact]
    public void Platforms_OnlyKnownRids()
    {
        Assert.NotNull(AgentPackageCatalog.FindPlatform("OSX-ARM64"));
        Assert.Null(AgentPackageCatalog.FindPlatform("../../etc/passwd"));
        Assert.Equal("bastion-agent-win-arm64.zip", AgentPackageCatalog.FindPlatform("win-arm64")!.FileName);
        Assert.Equal("bastion-agent-linux-x64.tar.gz", AgentPackageCatalog.FindPlatform("linux-x64")!.FileName);
    }

    [Fact]
    public void ShellQuoting_EscapesSingleQuote()
        => Assert.Equal("'a'\\''b$c'", InstallCommands.Sh("a'b$c"));

    [Fact]
    public void PowerShellQuoting_DoublesAllApostrophes()
        => Assert.Equal("'a''b\u2019\u2019c$d'", InstallCommands.Ps("a'b\u2019c$d"));

    [Fact]
    public void LinuxCommand_ContainsUrlTokenAndThumbprint()
    {
        var cmd = InstallCommands.Build(AgentOs.Linux, "https://rmm.example.de/download/agent/linux-x64?t=abc",
            "https://rmm.example.de", "geheim", "AB12");
        Assert.Equal("d=$(mktemp -d) && curl -fsSL 'https://rmm.example.de/download/agent/linux-x64?t=abc' | tar -xzf - -C \"$d\" " +
                     "&& sudo \"$d/install.sh\" 'https://rmm.example.de' 'geheim' 'AB12'", cmd);
    }

    [Fact]
    public void WindowsCommand_RunsInstallScriptWithBypass()
    {
        var cmd = InstallCommands.Build(AgentOs.Windows, "https://rmm.example.de/download/agent/win-x64?t=abc",
            "https://rmm.example.de", "geheim", "");
        Assert.Contains("Invoke-WebRequest -UseBasicParsing -Uri 'https://rmm.example.de/download/agent/win-x64?t=abc'", cmd);
        Assert.EndsWith("-ExecutionPolicy Bypass -File \"$d\\install.ps1\" -ServerUrl 'https://rmm.example.de' -EnrollmentToken 'geheim'", cmd);
        Assert.DoesNotContain("Thumbprint", cmd);
    }
}
