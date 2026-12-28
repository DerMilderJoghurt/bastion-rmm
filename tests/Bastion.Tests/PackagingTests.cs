namespace Bastion.Tests;

public class PackagingTests
{
    internal static string RepoRoot()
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

    /// <summary>Wer den Agent auf einem gelöschten Gerät neu installiert, will ihn behalten. Das Skript fragt deshalb vorher nach (ab 0.98.0).</summary>
    [Theory]
    [InlineData("windows/install.ps1")]
    [InlineData("unix/install.sh")]
    public void Installers_ask_whether_the_device_was_deleted(string file)
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "packaging", file));
        foreach (var part in new[] { Bastion.Server.Agents.RemovedAgents.ReinstallPath, Bastion.Shared.Contracts.AgentProtocol.AgentIdHeader, Bastion.Shared.Contracts.AgentProtocol.AgentSecretHeader, "removed", "busy" })
            Assert.Contains(part, script, StringComparison.Ordinal);
    }

    /// <summary>Mit einem kurzen Namen in TEMP (ERIKA~1.BEI) bricht Remove-Item in Windows PowerShell 5.1 ab, auch mit „SilentlyContinue“. Nach einer geglückten Installation stand dann eine rote Meldung da.</summary>
    [Theory]
    [InlineData("packaging/windows/install.ps1")]
    [InlineData("src/Bastion.Connect/windows/install.ps1")]
    public void Installers_clean_up_without_an_error(string file)
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), file));
        var last = string.Join('\n', script[script.LastIndexOf("finally {", StringComparison.Ordinal)..].Split('\n').Where(l => !l.TrimStart().StartsWith('#')));
        Assert.DoesNotContain("Remove-Item", last, StringComparison.Ordinal);
        Assert.Contains("[IO.Directory]::Delete(", last, StringComparison.Ordinal);
    }
}
