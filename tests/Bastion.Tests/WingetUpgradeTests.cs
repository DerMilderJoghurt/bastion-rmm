using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>winget-Updates, die nicht zur maschinenweiten Installation passen (ab 0.68.0).</summary>
public class WingetUpgradeTests
{
    private static readonly PackageCommand Command = new("winget.exe", AppManagers.WingetInstall("upgrade", "Foo.Bar", [], false, []), "winget", c => c == 0);

    private static async Task<(WingetUpgrade.Result Result, List<string> Calls)> RunAsync(params object[] answers)
    {
        var calls = new List<string>();
        var result = await WingetUpgrade.RunAsync(Command, false, (cmd, user) =>
        {
            var answer = answers[calls.Count];
            calls.Add($"{(user ? "user" : "system")}{(cmd.Args.Contains("--scope") ? "+scope" : "")}");
            return answer is Exception ex ? throw ex : Task.FromResult((int)answer);
        }, _ => { });
        return (result, calls);
    }

    [Fact]
    public async Task ErsterVersuchReicht()
    {
        var (result, calls) = await RunAsync(0);
        Assert.Null(result.Error);
        Assert.Equal(["system+scope"], calls);
    }

    [Theory]
    [InlineData(WingetUpgrade.NotFound)]
    [InlineData(WingetUpgrade.NotApplicable)]
    public async Task OhneScopeUndDannAlsBenutzer(int missing)
    {
        var (second, calls) = await RunAsync(missing, 0);
        Assert.Null(second.Error);
        Assert.Equal(["system+scope", "system"], calls);

        (var third, calls) = await RunAsync(missing, missing, 0);
        Assert.Null(third.Error);
        Assert.Equal(["system+scope", "system", "user"], calls);
    }

    [Theory]
    [InlineData(WingetUpgrade.NotApplicable)]
    [InlineData(9009)]
    public async Task AufKeinemWeg(int last)
    {
        var (result, _) = await RunAsync(WingetUpgrade.NotApplicable, WingetUpgrade.NotFound, last);
        Assert.True(result.Elsewhere);
        Assert.Contains("kein passendes Update", result.Error);
    }

    /// <summary>Kennt winget das Programm auf keinem Weg, wurde es am Gerät entfernt (ab Agent 0.91.1).</summary>
    [Theory]
    [InlineData(WingetUpgrade.NotFound)]
    [InlineData(9009)]
    public async Task NichtMehrInstalliert(int last)
    {
        var (result, _) = await RunAsync(WingetUpgrade.NotFound, WingetUpgrade.NotFound, last);
        Assert.Contains("inzwischen entfernt", result.Error);
        Assert.DoesNotContain("Microsoft Store", result.Error);
        Assert.Equal(WingetUpgrade.NotFound, result.Code);
    }

    [Fact]
    public async Task NiemandAngemeldetBleibtOffen()
    {
        var (result, _) = await RunAsync(WingetUpgrade.NotFound, WingetUpgrade.NotFound, new InvalidOperationException("Es ist niemand am Bildschirm angemeldet."));
        Assert.False(result.Elsewhere);
        Assert.Contains("angemeldet", result.Error);
    }

    [Fact]
    public async Task AndererFehlerBeendetDieVersuche()
    {
        var (result, calls) = await RunAsync(unchecked((int)0x8A150101));
        Assert.Contains("läuft gerade", result.Error);
        Assert.False(result.Elsewhere);
        Assert.Single(calls);
        Assert.Equal("winget meldet 1603: Fehler", AppManagers.Failure(Command, 1603, "Fehler"));
    }

    [Fact]
    public void NichtEinspielbareZaehlenNicht()
    {
        var file = Path.Combine(Path.GetTempPath(), $"winget-{Guid.NewGuid():N}.json");
        try
        {
            AppVersionDto App(string id, string? available) => new(id, id, "1.0", available, "winget");
            new UpdateNotes(file).Add("Foo.Bar");
            var list = new UpdateNotes(file).Apply([App("Foo.Bar", "2.0"), App("Microsoft.UI.Xaml.2.8", "8.1"), App("Microsoft.VCLibs.Desktop.14", "14.1"), App("Andere.App", "3.0")]);
            Assert.Equal("Andere.App", Assert.Single(PendingUpdates.Software(list)).Id);
            Assert.All(list.Take(3), a => Assert.NotNull(a.Note));
            // Gleiche Version bleibt ausgeblendet, eine neuere gilt wieder als offen.
            Assert.Empty(PendingUpdates.Software(new UpdateNotes(file).Apply([App("Foo.Bar", "2.0")])));
            Assert.Single(PendingUpdates.Software(new UpdateNotes(file).Apply([App("Foo.Bar", "2.1")])));
            Assert.Single(PendingUpdates.Software(new UpdateNotes(file).Apply([App("Foo.Bar", "2.0")])));
        }
        finally { File.Delete(file); }
    }
}
