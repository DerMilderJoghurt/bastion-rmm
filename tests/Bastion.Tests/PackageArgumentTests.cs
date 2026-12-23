using Bastion.Agent.Actions;

namespace Bastion.Tests;

/// <summary>Feste und weitere Parameter für winget und Chocolatey.</summary>
public sealed class PackageArgumentTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("  ", "")]
    [InlineData("--force  --locale de-DE", "--force|--locale|de-DE")]
    [InlineData("--override \"/S /L=1031\"", "--override|/S /L=1031")]
    [InlineData("--params \"\"", "--params|")]
    public void Teilt_an_Leerzeichen(string? text, string expected) => Assert.Equal(expected, string.Join('|', AppManagers.SplitArguments(text)!));

    [Theory]
    [InlineData("--force & calc")]
    [InlineData("--log %TEMP%")]
    [InlineData("--force\ncalc")]
    [InlineData("--override \"/S")]
    public void Lehnt_ab_was_cmd_auswertet(string text) => Assert.Null(AppManagers.SplitArguments(text));

    [Fact]
    public void Winget_setzt_die_festen_Parameter_genau_einmal()
    {
        var args = AppManagers.WingetInstall("install", "Foo.Bar", ["--version", "1.0"], false, ["--silent", "-h", "--force"]);
        Assert.Equal("install --id Foo.Bar --exact --version 1.0 --silent --accept-package-agreements --accept-source-agreements --disable-interactivity --scope machine --force", string.Join(' ', args));
        Assert.Equal(["--scope", "user"], AppManagers.WingetInstall("install", "Foo.Bar", [], true, [])[^2..]);
        Assert.Single(AppManagers.WingetInstall("install", "Foo.Bar", [], false, ["--scope", "user"]), a => a == "--scope");
    }

    [Fact]
    public void Chocolatey_setzt_die_festen_Parameter_genau_einmal()
        => Assert.Equal("install foo -y --no-progress --ignore-checksums", string.Join(' ', AppManagers.ChocoInstall("install", "foo", [], ["-y", "--yes", "--ignore-checksums"])));

    [Fact]
    public async Task Weitere_Parameter_nur_beim_Installieren()
    {
        Assert.NotNull((await AppManagers.CommandAsync("winget:Foo.Bar", "upgrade", null, false, "--force")).Error);
        Assert.NotNull((await AppManagers.CommandAsync("apt:cowsay", "install", null, false, "--force")).Error);
    }
}
