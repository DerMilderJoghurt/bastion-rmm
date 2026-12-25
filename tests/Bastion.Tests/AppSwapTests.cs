using Bastion.Agent.Actions;

namespace Bastion.Tests;

/// <summary>Eine App wird ganz ersetzt oder gar nicht.</summary>
public sealed class AppSwapTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bastion-swap-").FullName;
    private string Holding => Path.Combine(_root, "beiseite");
    private string Apps => Path.Combine(_root, "Applications");
    private string Bundle => Path.Combine(Apps, "Beispiel.app");
    private readonly List<string> _log = [];

    public AppSwapTests() => Write(Bundle, "alt");
    public void Dispose() => Directory.Delete(_root, true);

    private static void Write(string bundle, string version)
    {
        Directory.CreateDirectory(Path.Combine(bundle, "Contents"));
        File.WriteAllText(Path.Combine(bundle, "Contents", "Info.plist"), version);
    }
    private string Version => File.ReadAllText(Path.Combine(Bundle, "Contents", "Info.plist"));
    private string[] Left => Directory.Exists(Holding) ? Directory.GetFileSystemEntries(Holding) : [];

    [Fact]
    public async Task The_new_app_finds_an_empty_place()
    {
        Assert.Null(await AppSwap.RunAsync(Bundle, Holding, () => { Assert.False(Directory.Exists(Bundle)); Write(Bundle, "neu"); return Task.FromResult<string?>(null); }, _log.Add));
        Assert.Equal("neu", Version);
        Assert.Empty(Left);
        Assert.Empty(_log);
    }

    [Fact]
    public async Task A_failed_install_brings_the_old_app_back()
    {
        // Halb kopiert und dann abgebrochen, ganz ohne neue App, und mit einer Ausnahme.
        Assert.Equal("brew meldet 1", await AppSwap.RunAsync(Bundle, Holding, () => { Write(Bundle, "halb"); return Task.FromResult<string?>("brew meldet 1"); }, _log.Add));
        Assert.Equal("alt", Version);
        Assert.Equal("Die neue App ist nicht angekommen.", await AppSwap.RunAsync(Bundle, Holding, () => Task.FromResult<string?>(null), _log.Add));
        Assert.Equal("alt", Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AppSwap.RunAsync(Bundle, Holding, () => throw new InvalidOperationException(), _log.Add));
        Assert.Equal("alt", Version);
        Assert.Empty(Left);
        Assert.Equal(3, _log.Count);
    }

    [Fact]
    public async Task Without_putting_the_old_app_aside_nothing_starts()
    {
        File.WriteAllText(Holding, ""); // dort lässt sich kein Ordner anlegen
        var started = false;
        Assert.StartsWith("Die App lässt sich nicht ersetzen: ", await AppSwap.RunAsync(Bundle, Holding, () => { started = true; return Task.FromResult<string?>(null); }, _log.Add));
        Assert.False(started);
        Assert.Equal("alt", Version);
    }

    [Fact]
    public void An_interrupted_swap_is_undone_later()
    {
        Directory.CreateDirectory(Path.Combine(Holding, "1"));
        Directory.Move(Bundle, Path.Combine(Holding, "1", "Beispiel.app"));
        AppSwap.Recover(Holding, Apps);
        Assert.Equal("alt", Version);
        // Ist die neue schon da, bleibt sie.
        Write(Path.Combine(Holding, "2", "Beispiel.app"), "uralt");
        AppSwap.Recover(Holding, Apps);
        Assert.Equal("alt", Version);
        Assert.Empty(Left);
    }

    [Fact]
    public void The_protection_of_macos_is_explained()
    {
        Assert.Contains("Festplattenvollzugriff", AppSwap.Explain("Error: Cannot remove '/Applications/Beispiel.app' because your terminal does not have App Management permissions.\nThen run this command again.\n"));
        Assert.Contains("Festplattenvollzugriff", AppSwap.Explain("chown: /Applications/Beispiel.app: Operation not permitted\n"));
        Assert.Null(AppSwap.Explain("Error: Cask 'beispiel' is unavailable\n"));
        Assert.Contains("Beispiel", AppSwap.Denied("Beispiel"));
        var cask = new PackageCommand("/usr/bin/sudo", [], "brew", c => c == 0);
        Assert.StartsWith("macOS verbietet", AppManagers.Failure(cask, 1, "Then run this command again.", "/Applications/Beispiel.app: Operation not permitted"));
        Assert.Equal("brew meldet 1: x", AppManagers.Failure(cask, 1, "x", "x"));
    }
}
