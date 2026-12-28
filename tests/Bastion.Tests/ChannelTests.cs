using Bastion.Agent.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class ChannelTests
{
    [Theory]
    [InlineData("roots", true)]
    [InlineData("list", true)]
    [InlineData("download", true)]
    [InlineData("home", true)]
    [InlineData("upload", false)]
    [InlineData("delete", false)]
    [InlineData("rename", false)]
    [InlineData("mkdir", false)]
    [InlineData("anything", false)]
    public void ReadOnlyOps(string op, bool readOnly) => Assert.Equal(readOnly, RemoteFilesProtocol.IsReadOnly(op));

    [Theory]
    [InlineData("datei.txt")]
    [InlineData("Neuer Ordner")]
    public void AcceptsPlainNames(string name) => Assert.Equal(name, FilesChannel.SafeName(name));

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("")]
    [InlineData(null)]
    public void RejectsPathsAsNames(string? name) => Assert.Throws<ArgumentException>(() => FilesChannel.SafeName(name));

    [Fact]
    public void FullPathRequiresValue()
    {
        Assert.Throws<ArgumentException>(() => FilesChannel.Full(""));
        Assert.Throws<ArgumentException>(() => FilesChannel.Full("a\0b"));
        Assert.Equal(Path.GetFullPath("/tmp"), FilesChannel.Full("/tmp/x/.."));
    }

    [Fact]
    public void ShellResolvesToExistingDefault()
    {
        var (file, _, name) = ShellChannel.Resolve(null);
        Assert.False(string.IsNullOrEmpty(file));
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("pwsh", "pwsh", null)]
    [InlineData("cmd@2", "cmd", 2u)]
    [InlineData("powershell@0", "powershell", null)]
    [InlineData("bash@x", "bash", null)]
    [InlineData("@5", null, 5u)]
    public void ShellOptionCarriesUserSession(string? option, string? shell, uint? session)
        => Assert.Equal((shell, session), RemoteShellProtocol.ParseOption(option));

    [Fact]
    public void WindowsCommandLineQuoting()
    {
        Assert.Equal("a \"b c\"", TerminalFactory.QuoteWindows(["a", "b c"]));
        Assert.Equal("\"d\\\"e\"", TerminalFactory.QuoteWindows(["d\"e"]));
        Assert.Equal("\"C:\\Program Files\\\\\"", TerminalFactory.QuoteWindows(["C:\\Program Files\\"]));
        Assert.Equal("\"\"", TerminalFactory.QuoteWindows([""]));
    }

    [Fact]
    public async Task TerminalRunsShellWithPty()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/usr/bin/script")) return;
        using var terminal = TerminalFactory.Start("/bin/sh", ["-c", "tty >/dev/null && echo pty-ok; stty size"], "/tmp", 90, 33);
        using var reader = new StreamReader(terminal.Output);
        var output = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("pty-ok", output);
        Assert.Contains("33 90", output);
    }

    [Fact]
    public void ReloadNeedsNewSessionOnceViewerConnected()
    {
        var store = new Bastion.Server.Remote.RemoteSessionStore(TimeProvider.System);
        var session = store.Create(Guid.NewGuid(), "test", kind: RemoteChannelKinds.Shell);
        Assert.False(session.ViewerClaimed);
        Assert.True(session.TryClaimViewer());
        Assert.True(session.ViewerClaimed);
    }

    [Fact]
    public void ViewerPermissionsExist()
    {
        foreach (var key in new[] { Bastion.Server.Users.Permissions.EventsView, Bastion.Server.Users.Permissions.RegistryView, Bastion.Server.Users.Permissions.RegistryEditChange })
            Assert.True(Bastion.Server.Users.Permissions.IsKnown(key));
        Assert.Contains(Bastion.Server.Users.Permissions.RegistryView, Bastion.Server.Users.Permissions.Find(Bastion.Server.Users.Permissions.RegistryEditChange)!.Implies);
    }

    [Fact]
    public void UserDesktopExists()
    {
        var (path, _) = FilesChannel.UserDesktop();
        Assert.True(Directory.Exists(path));
    }
}
