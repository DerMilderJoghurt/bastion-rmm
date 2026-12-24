using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Ordner am Gerät auswählen, ab Agent 0.77.0.</summary>
public sealed class FolderActionsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bastion-folders-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private static FolderListDto List(string path)
    {
        var r = FolderActions.List(new Dictionary<string, string> { ["path"] = path });
        Assert.True(r.Ok, r.Message);
        return JsonSerializer.Deserialize<FolderListDto>(r.Output!, JsonSerializerOptions.Web)!;
    }

    [Fact]
    public void Nur_Ordner_nach_Namen_und_ohne_Verknuepfungen()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Zoo"));
        Directory.CreateDirectory(Path.Combine(_root, "archiv"));
        Directory.CreateDirectory(Path.Combine(_root, ".versteckt"));
        File.WriteAllText(Path.Combine(_root, "datei.txt"), "x");
        if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(Path.Combine(_root, "link"), _root);
        var list = List(_root);
        Assert.Equal([".versteckt", "archiv", "Zoo"], list.Folders.Select(f => f.Name));
        Assert.True(list.Folders[0].Hidden);
        Assert.Equal(Path.Combine(_root, "archiv"), list.Folders[1].Path);
        Assert.Equal(Path.GetDirectoryName(_root), list.Parent);
        Assert.False(list.More);
    }

    [Fact]
    public void Ohne_Pfad_beginnt_es_ganz_oben()
    {
        var list = List("");
        Assert.NotEmpty(list.Folders);
        if (!OperatingSystem.IsWindows()) { Assert.Equal("/", list.Path); Assert.Null(list.Parent); }
    }

    [Theory]
    [InlineData(@"\\server\freigabe")]
    [InlineData("//server/freigabe")]
    [InlineData("etc")]
    [InlineData("/gibt/es/nicht")]
    public void Netzwerk_und_falsche_Pfade_gehen_nicht(string path)
        => Assert.False(FolderActions.List(new Dictionary<string, string> { ["path"] = path }).Ok);
}
