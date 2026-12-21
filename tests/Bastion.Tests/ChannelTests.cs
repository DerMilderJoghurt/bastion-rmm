using Bastion.Agent.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class ChannelTests
{
    [Theory]
    [InlineData("roots", true)]
    [InlineData("list", true)]
    [InlineData("download", true)]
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
        var (file, _, name, _) = ShellChannel.Resolve(null);
        Assert.False(string.IsNullOrEmpty(file));
        Assert.False(string.IsNullOrEmpty(name));
    }
}
