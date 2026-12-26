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

    private static readonly string Install = OperatingSystem.IsWindows() ? @"C:\Program Files\BastionRMM" : "/c/Program Files/BastionRMM", Data = OperatingSystem.IsWindows() ? @"C:\ProgramData\BastionRMM" : "/c/ProgramData/BastionRMM";

    [Fact]
    public void AgentRunsThePackagedScriptAndThenRemovesItsFolders()
    {
        var unix = AgentUninstaller.UnixScript("/opt/bastion-agent", "/var/lib/bastion-agent", "/tmp/bastion-uninstall-1.sh");
        Assert.True(unix.IndexOf("'/tmp/bastion-uninstall-1.sh' --from-agent", StringComparison.Ordinal) is > 0 and var run && run < unix.IndexOf("rm -rf '/opt/bastion-agent' '/var/lib/bastion-agent'", StringComparison.Ordinal));
        var windows = AgentUninstaller.WindowsScript(Install, Data, @"C:\Windows\Temp\bastion-uninstall-1.ps1");
        Assert.DoesNotContain("\n", windows.Replace("\r\n", ""));
        var order = new[] { "bastion-uninstall-1.ps1\" -Quiet", "schtasks.exe /delete /tn BastionAgentGuard", "net stop BastionAgentGuard >nul", "net stop BastionAgent >nul", "sc.exe delete BastionAgent >nul", $"rmdir /s /q \"{Install}\"", $"rmdir /s /q \"{Data}\"" }.Select(x => windows.IndexOf(x, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
    }

    [Theory]
    [InlineData("windows", "BastionAgent", "BastionAgentGuard", "schtasks.exe /delete", @"Uninstall\BastionRMM Agent", "BastionAgentRestart", "bastion-connect", "rustdesk.json", "agent-window.json", ".net")]
    [InlineData("linux", "bastion-agent.service", "bastion-agent-guard.timer", "/etc/cron.d/bastion-agent", "/opt/bastion-agent", "/var/lib/bastion-agent", "/run/bastion-agent", "bastion-agent-connect.desktop", "bastion-agent-window.desktop", "rustdesk.json", "agent-window.json", ".net/bastion-agent")]
    [InlineData("macos", "de.bastion-rmm.agent.plist", "de.bastion-rmm.agent.guard.plist", "/usr/local/bastion-agent", "/Library/Application Support/BastionRMM", "/Library/Logs/BastionRMM", "/var/run/bastion-agent", "Bastion Connect.app", "rustdesk.json", "agent-window.json")]
    public void EveryWayRemovesEverything(string os, params string[] parts)
    {
        // Agent und Server haben dasselbe Skript dabei, auch in der gebauten Fassung.
        var script = Bastion.Server.Agents.UninstallScripts.Script(os);
        Assert.Equal(script, new StreamReader(new MemoryStream(AgentUninstaller.PackagedScript(os))).ReadToEnd());
        Assert.All(parts, p => Assert.Contains(p, script));
        Assert.DoesNotContain("previous.json", script);
    }

    [Fact]
    public void WindowsScriptKeepsItsByteOrderMark() => Assert.Equal<byte>([0xEF, 0xBB, 0xBF], AgentUninstaller.PackagedScript("windows")[..3]);

    [Fact]
    public void UninstallCommands()
    {
        var url = Bastion.Server.Agents.UninstallScripts.Url("https://rmm.example.com", "linux");
        Assert.Equal("https://rmm.example.com/uninstall/linux.sh", url);
        Assert.Equal("curl -fsSL 'https://rmm.example.com/uninstall/linux.sh' | sudo sh", Bastion.Server.Agents.UninstallScripts.OneLiner("linux", url, false));
        Assert.EndsWith("| sudo sh -s -- --yes", Bastion.Server.Agents.UninstallScripts.OneLiner("macos", url, true));
        Assert.EndsWith("| iex", Bastion.Server.Agents.UninstallScripts.OneLiner("windows", "https://rmm.example.com/uninstall/windows.ps1", false));
        Assert.EndsWith("-Quiet", Bastion.Server.Agents.UninstallScripts.OneLiner("windows", "https://rmm.example.com/uninstall/windows.ps1", true));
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
