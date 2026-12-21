using Bastion.Agent.Uninstall;
using Bastion.Server.Agents;

namespace Bastion.Tests;

public class RemovalTests
{
    [Theory]
    [InlineData(@"C:\Program Files\BastionRMM")]
    [InlineData(@"C:\ProgramData\BastionRMM")]
    [InlineData("/opt/bastion-agent")]
    [InlineData("/var/lib/bastion-agent")]
    [InlineData("/Library/Application Support/BastionRMM")]
    [InlineData("/usr/local/bastion-agent")]
    public void StandardDirectoriesAreAccepted(string dir)
    {
        if (dir.Contains('\\') && !OperatingSystem.IsWindows()) dir = dir.Replace('\\', '/').Replace("C:", "/c");
        AgentUninstaller.RequireSafe(dir);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/opt")]
    [InlineData("/usr/local/bin")]
    [InlineData("/home/user")]
    [InlineData("/opt/bastion'; rm -rf /")]
    [InlineData("/opt/x/bastion$HOME")]
    public void DangerousDirectoriesAreRefused(string dir)
        => Assert.Throws<InvalidOperationException>(() => AgentUninstaller.RequireSafe(dir));

    [Fact]
    public void LinuxScriptStopsServiceLast()
    {
        var script = AgentUninstaller.LinuxScript("/opt/bastion-agent", "/var/lib/bastion-agent");
        Assert.Contains("rm -rf '/opt/bastion-agent' '/var/lib/bastion-agent'", script);
        Assert.True(script.IndexOf("systemctl stop", StringComparison.Ordinal) > script.IndexOf("rm -rf", StringComparison.Ordinal));
        Assert.EndsWith("systemctl stop bastion-agent >/dev/null 2>&1 || true", script.TrimEnd());
    }

    [Fact]
    public void MacScriptUnloadsLast()
    {
        var script = AgentUninstaller.MacScript("/usr/local/bastion-agent", "/Library/Application Support/BastionRMM");
        Assert.Contains("'/Library/Application Support/BastionRMM'", script);
        Assert.EndsWith("launchctl bootout system/de.bastion-rmm.agent >/dev/null 2>&1 || true", script.TrimEnd());
    }

    [Fact]
    public void WindowsScriptStopsServiceFirst()
    {
        var install = OperatingSystem.IsWindows() ? @"C:\Program Files\BastionRMM" : "/c/Program Files/BastionRMM";
        var data = OperatingSystem.IsWindows() ? @"C:\ProgramData\BastionRMM" : "/c/ProgramData/BastionRMM";
        var script = AgentUninstaller.WindowsScript(install, data);
        Assert.Contains("\r\n", script);
        Assert.True(script.IndexOf("net stop BastionAgent", StringComparison.Ordinal) < script.IndexOf("rmdir", StringComparison.Ordinal));
        Assert.Contains($"rmdir /s /q \"{install}\"", script);
    }

    [Fact]
    public void TrackerAbortsAndForgetsConnections()
    {
        var tracker = new AgentConnectionTracker();
        var id = Guid.NewGuid();
        var a = new FakeContext("a");
        var b = new FakeContext("b");
        tracker.Connected(id, a);
        tracker.Connected(id, b);
        tracker.Disconnected(id, "a");
        Assert.True(tracker.IsConnected(id));
        tracker.Abort(id);
        Assert.False(tracker.IsConnected(id));
        Assert.False(a.Aborted);
        Assert.True(b.Aborted);
    }

    private sealed class FakeContext(string id) : Microsoft.AspNetCore.SignalR.HubCallerContext
    {
        public bool Aborted { get; private set; }
        public override string ConnectionId => id;
        public override string? UserIdentifier => null;
        public override System.Security.Claims.ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Aborted = true;
    }
}
