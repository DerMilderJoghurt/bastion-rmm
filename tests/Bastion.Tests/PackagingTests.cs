namespace Bastion.Tests;

public class PackagingTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BastionRmm.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository-Wurzel nicht gefunden");
    }

    /// <summary>Ohne BOM liest Windows PowerShell 5.1 die Skripte als ANSI, Umlaute werden zu Zeichensalat.</summary>
    [Fact]
    public void PowerShellScripts_HaveUtf8Bom()
    {
        var scripts = Directory.GetFiles(Path.Combine(RepoRoot(), "packaging"), "*.ps1", SearchOption.AllDirectories);
        Assert.NotEmpty(scripts);
        foreach (var script in scripts)
        {
            var bytes = File.ReadAllBytes(script);
            Assert.True(bytes is [0xEF, 0xBB, 0xBF, ..], $"{Path.GetFileName(script)} braucht ein UTF-8-BOM");
        }
    }
}
