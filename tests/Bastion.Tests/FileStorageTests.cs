using System.Buffers.Binary;
using System.Text;
using Bastion.Agent.Channels;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Speicheranalyse, Suche und Aufräumen im Dateibrowser (0.68.0).</summary>
public sealed class FileStorageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bastion-speicher").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Put(string relative, int size, DateTime? modified = null)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        if (modified is { } m) File.SetLastWriteTimeUtc(path, m);
        return path;
    }

    private SpaceAnalysis Analyze() => SpaceAnalysis.Run(_root, TimeSpan.FromMinutes(1), null, default);

    [Fact]
    public void AnalysisSortsBySizeAndKnowsEveryFolder()
    {
        Put("klein.txt", 1); Put("gross/x.bin", 5000); Put("gross/tief/y.bin", 5000); Put("gross/tief/.versteckt", 10);
        var analysis = Analyze();
        var (entries, total, scan) = analysis.Show(_root)!.Value;
        Assert.Equal((10011, 4, 2), (total, scan.Files, scan.Folders));
        Assert.Equal(["gross", "klein.txt"], entries.Select(e => e.Name));
        Assert.Equal(10010, entries[0].Size);
        var deep = analysis.Show(Path.Combine(_root, "gross", "tief") + Path.DirectorySeparatorChar)!.Value;
        Assert.Equal(5010, deep.Total);
        Assert.True(deep.Entries.Single(e => e.Name == ".versteckt").Hidden);
        Assert.Null(analysis.Show(_root + "-daneben"));
        Assert.Null(analysis.Show(Path.GetTempPath()));
    }

    [Fact]
    public void AnalysisSubtractsWhatWasDeleted()
    {
        Put("a/b/x.bin", 3000); Put("a/y.bin", 200); Put("z.bin", 10);
        var analysis = Analyze();
        var folder = Path.Combine(_root, "a", "b");
        var size = analysis.SizeOf(folder);
        Directory.Delete(folder, true);
        analysis.Removed(folder, size);
        var file = Path.Combine(_root, "a", "y.bin");
        size = analysis.SizeOf(file);
        File.Delete(file);
        analysis.Removed(file, size);
        var (_, total, scan) = analysis.Show(_root)!.Value;
        Assert.Equal((10, 1, 1), (total, scan.Files, scan.Folders));
        Assert.Equal(0, analysis.Show(Path.Combine(_root, "a"))!.Value.Total);
    }

    [Fact]
    public void AnalysisDoesNotFollowLinks()
    {
        if (OperatingSystem.IsWindows()) return; // braucht dort besondere Rechte
        Put("echt/x.bin", 4000);
        Directory.CreateSymbolicLink(Path.Combine(_root, "link"), Path.Combine(_root, "echt"));
        File.CreateSymbolicLink(Path.Combine(_root, "datei"), Path.Combine(_root, "echt", "x.bin"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "echt", "kreis"), _root);
        Assert.Equal(4000, Analyze().Show(_root)!.Value.Total);
    }

    [Fact]
    public void AnalysisCountsSparseFilesByOccupiedSpace()
    {
        if (!OperatingSystem.IsLinux()) return;
        using (var f = File.Create(Path.Combine(_root, "platte.img"))) f.SetLength(1L << 30);
        Assert.True(Analyze().Show(_root)!.Value.Total < 1 << 20);
    }

    [Fact]
    public void AnalysisCapsTheListButNotTheSum()
    {
        for (var i = 0; i < SpaceAnalysis.MaxEntries + 5; i++) Put($"d{i}", 3);
        var (entries, total, scan) = Analyze().Show(_root)!.Value;
        Assert.Equal((SpaceAnalysis.MaxEntries, 5, 15), (entries.Count, scan.More, scan.MoreSize));
        Assert.Equal(3 * (SpaceAnalysis.MaxEntries + 5), total);
    }

    private List<FileEntry> Search(FileSearch search)
    {
        var hits = new List<FileEntry>();
        new FileSearcher(search, (e, _) => hits.AddRange(e), default).Run([_root]);
        return hits;
    }

    [Fact]
    public void SearchCombinesNameTypeSizeAndDate()
    {
        var old = DateTime.UtcNow.AddYears(-1);
        Put("Urlaub/Film Strand.MP4", 5000, old); Put("Urlaub/Film kurz.mp4", 10); Put("Urlaub/film.txt", 9000); Put("Rechnung März.pdf", 100);
        Assert.Equal(["Film Strand.MP4", "Film kurz.mp4", "film.txt"], Search(new("FILM")).Select(h => h.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Film Strand.MP4", Search(new("strand film")).Single().Name);
        Assert.Equal(Path.Combine(_root, "Urlaub", "Film Strand.MP4"), Search(new(Extensions: ["mp4", "mkv"], MinSize: 1000)).Single().Path);
        Assert.Equal("Film kurz.mp4", Search(new(Extensions: [".mp4"], After: DateTimeOffset.UtcNow.AddDays(-1))).Single().Name);
        Assert.Equal("Film Strand.MP4", Search(new(Before: DateTimeOffset.UtcNow.AddDays(-30), Folders: false)).Single().Name);
        Assert.Equal("Urlaub", Search(new("urlaub", Folders: true)).Single().Name);
        Assert.Equal(2, Search(new("*.mp4")).Count);
        Assert.Single(Search(new("märz")));
        Assert.Single(Search(new("ma\u0308rz")));
        Assert.Throws<ArgumentException>(() => Search(new("  ")));
    }

    [Fact]
    public void SearchStopsAtTheLimit()
    {
        for (var i = 0; i < FileSearcher.MaxHits + 3; i++) Put($"t{i}.log", 0);
        var count = 0;
        var scan = new FileSearcher(new("t"), (e, _) => count += e.Count, default).Run([_root]);
        Assert.Equal((FileSearcher.MaxHits, 1), (count, scan.More));
    }

    private static byte[] Record(ulong id, ulong parent, string name, bool dir)
    {
        var text = Encoding.Unicode.GetBytes(name);
        var data = new byte[(60 + text.Length + 7) / 8 * 8];
        BinaryPrimitives.WriteInt32LittleEndian(data, data.Length);
        data[4] = 2;
        // Die oberen 16 Bit zählen, wie oft der Platz schon benutzt wurde.
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8), id | 7UL << 48);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16), parent | 5UL << 48);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(52), dir ? 0x10u : 0x20u);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(56), (ushort)text.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(58), 60);
        text.CopyTo(data, 60);
        return data;
    }

    [Fact]
    public void NtfsDirectoryGivesFullPaths()
    {
        var names = new NtfsNames(@"D:\", (name, dir) => !dir && name.Contains("plan"));
        // Der Ordner kommt erst nach seiner Datei, so wie es im Verzeichnis vorkommt.
        names.Add((byte[])[.. Record(100, 50, "plan.docx", false), .. Record(101, 5, "plan.txt", false), .. Record(102, 999, "plan verwaist", false)]);
        names.Add((byte[])[.. Record(5, 5, ".", true), .. Record(40, 5, "Büro", true), .. Record(50, 40, "plan-ordner", true), .. Record(60, 61, "Ring", true), .. Record(61, 60, "Ring", true), .. Record(103, 60, "plan im Ring", false)]);
        Assert.Equal([@"D:\Büro\plan-ordner\plan.docx", @"D:\plan.txt"], names.Paths());
    }

    [Fact]
    public void CleanupKeepsYoungFiles()
    {
        Put("alt.tmp", 100, DateTime.UtcNow.AddDays(-30)); Put("neu.tmp", 100);
        Assert.DoesNotContain(DiskCleanup.FilesIn(_root, old: true, default), f => f.Path.EndsWith("neu.tmp"));
        Assert.Equal(2, DiskCleanup.FilesIn(_root, old: false, default).Count());
    }

    [Fact]
    public void CleanupRunsFindSafely()
    {
        Assert.Equal(["/tmp", "-xdev", "-mindepth", "1", "-type", "f", "-mtime", "+6", "-ctime", "+6", "-not", "-path", "*/.net/*", "-print0", "-delete"], DiskCleanup.FindArguments(new("/tmp", null, true), true));
        Assert.DoesNotContain("-delete", DiskCleanup.FindArguments(new("/tmp", null, true), false));
        Assert.Equal([("root", "/root"), ("erika", "/home/erika")], DiskCleanup.ParsePasswd(["root:x:0:0:root:/root:/bin/bash", "daemon:x:1:1::/usr/sbin:/bin/sh", "erika:x:1000:1000::/home/erika/:/bin/bash", "nobody:x:65534:65534::/:/bin/false"]));
        Assert.Equal("Unbekannter Bereich.", DiskCleanup.Run(["/etc"], _ => { }, default).Single().Error);
    }

    [Fact]
    public void ProtocolSeparatesLookingFromDeleting()
    {
        Assert.True(RemoteFilesProtocol.IsReadOnly(RemoteFilesProtocol.OpSearch));
        Assert.True(RemoteFilesProtocol.IsReadOnly(RemoteFilesProtocol.OpCleanup));
        Assert.False(RemoteFilesProtocol.IsReadOnly(RemoteFilesProtocol.OpCleanupRun));
    }

    [Fact]
    public void DrivesIncludeTheSystemDrive() => Assert.Contains(FilesChannel.Drives(), d => d.TotalBytes > 0 && (d.IsSystem || d.Name == "/"));
}
