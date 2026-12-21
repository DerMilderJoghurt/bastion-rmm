using System.IO.Compression;
using Bastion.Agent.Channels;

namespace Bastion.Tests;

public sealed class FileOperationsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bastion-fileops-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private string File(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, text);
        return full;
    }

    [Fact]
    public void CopyIntoSameFolderGetsExplorerStyleNames()
    {
        var a = File("a/Bericht.txt", "x");
        var first = FileOperations.Transfer([a], Path.Combine(_root, "a"), move: false, overwrite: false, default);
        var second = FileOperations.Transfer([a], Path.Combine(_root, "a"), move: false, overwrite: false, default);
        Assert.Equal("Bericht - Kopie.txt", Path.GetFileName(first[0]));
        Assert.Equal("Bericht - Kopie (2).txt", Path.GetFileName(second[0]));
    }

    [Fact]
    public void CopyAndMoveFoldersWithContent()
    {
        File("src/Ordner/eins.txt", "1");
        File("src/Ordner/unter/zwei.txt", "22");
        var target = Dir("ziel");
        var copied = FileOperations.Transfer([Path.Combine(_root, "src", "Ordner")], target, move: false, overwrite: false, default);
        Assert.Equal("22", System.IO.File.ReadAllText(Path.Combine(copied[0], "unter", "zwei.txt")));
        Assert.True(Directory.Exists(Path.Combine(_root, "src", "Ordner")));

        var other = Dir("anders");
        var moved = FileOperations.Transfer([copied[0]], other, move: true, overwrite: false, default);
        Assert.False(Directory.Exists(copied[0]));
        Assert.Equal("1", System.IO.File.ReadAllText(Path.Combine(moved[0], "eins.txt")));
    }

    [Fact]
    public void FolderCannotBeCopiedIntoItself()
    {
        var dir = Dir("selbst");
        var inner = Dir("selbst/innen");
        Assert.Throws<InvalidOperationException>(() => FileOperations.Transfer([dir], inner, move: false, overwrite: false, default));
        Assert.Throws<InvalidOperationException>(() => FileOperations.Transfer([dir], dir, move: true, overwrite: false, default));
    }

    [Fact]
    public void MoveIntoSameFolderChangesNothing()
    {
        var f = File("gleich/datei.txt", "x");
        var r = FileOperations.Transfer([f], Path.Combine(_root, "gleich"), move: true, overwrite: false, default);
        Assert.Equal(f, r[0]);
        Assert.True(System.IO.File.Exists(f));
    }

    [Fact]
    public void ZipContainsFoldersAndFiles()
    {
        File("z/Ordner/a.txt", "aaa");
        var b = File("z/b.txt", "bb");
        using var ms = new MemoryStream();
        var skipped = FileOperations.WriteZip([Path.Combine(_root, "z", "Ordner"), b], ms, default);
        Assert.Equal(0, skipped);
        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
        Assert.Contains("Ordner/a.txt", names);
        Assert.Contains("b.txt", names);
        using var reader = new StreamReader(zip.GetEntry("b.txt")!.Open());
        Assert.Equal("bb", reader.ReadToEnd());
    }

    [Fact]
    public void UsageSortsBySizeAndSumsFolders()
    {
        File("u/klein.txt", "1");
        File("u/gross/x.bin", new string('x', 5000));
        File("u/gross/tief/y.bin", new string('y', 5000));
        var (entries, total, incomplete) = FileOperations.Usage(Path.Combine(_root, "u"), TimeSpan.FromSeconds(10), default);
        Assert.False(incomplete);
        Assert.Equal(10001, total);
        Assert.Equal("gross", entries[0].Name);
        Assert.Equal(10000, entries[0].Size);
    }

    [Fact]
    public void PropertiesCountContent()
    {
        File("p/a.txt", "12345");
        File("p/sub/b.txt", "12");
        var p = FileOperations.Properties(Path.Combine(_root, "p"), TimeSpan.FromSeconds(10), default);
        Assert.True(p.Dir);
        Assert.Equal(7, p.Size);
        Assert.Equal(2, p.Files);
        Assert.Equal(1, p.Folders);
    }
}
