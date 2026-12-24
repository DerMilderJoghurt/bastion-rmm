using Bastion.Agent.Channels;
using Bastion.Agent.Interface;

namespace Bastion.Tests;

/// <summary>Verknüpfungen zum Agent-Fenster (ab 0.70.3).</summary>
public sealed class PanelShortcutTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bastion-links").FullName;
    private string State => Path.Combine(_root, "state", "shortcuts.json");
    private readonly List<string> _written = [];
    public void Dispose() => Directory.Delete(_root, true);

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private void Keep(string name, string target, params string[] folders)
        => PanelShortcuts.Keep(State, folders, name, target, (path, t) => { _written.Add(Path.GetFileName(path)); File.WriteAllText(path, t); });

    [Fact]
    public void Geloeschte_Verknuepfung_kommt_wieder()
    {
        var desktop = Folder("desktop");
        var file = Path.Combine(desktop, "Bastion Agent.lnk");
        Keep("Bastion Agent", "v1", desktop);
        Keep("Bastion Agent", "v1", desktop);
        Assert.Single(_written);
        File.Delete(file);
        Keep("Bastion Agent", "v1", desktop);
        Assert.True(File.Exists(file));
        // Neue Version des Programms: Sie zeigt auf den neuen Pfad.
        Keep("Bastion Agent", "v2", desktop);
        Assert.Equal("v2", File.ReadAllText(file));
    }

    [Fact]
    public void Ausgeschaltet_oder_umbenannt_verschwindet_nur_die_eigene()
    {
        string desktop = Folder("desktop"), start = Folder("start");
        File.WriteAllText(Path.Combine(desktop, "Beispiel IT.lnk"), "Webseite der Firma");
        Keep("Beispiel IT", "v1", desktop, start);
        Assert.Equal("Webseite der Firma", File.ReadAllText(Path.Combine(desktop, "Beispiel IT.lnk")));
        Assert.True(File.Exists(Path.Combine(desktop, "Beispiel IT (Bastion Agent).lnk")));
        Assert.True(File.Exists(Path.Combine(start, "Beispiel IT.lnk")));
        Keep("Anders", "v1", desktop);
        Assert.Equal(["Anders.lnk", "Beispiel IT.lnk"], Directory.GetFiles(desktop).Select(Path.GetFileName).Order());
        Assert.Empty(Directory.GetFiles(start));
        Keep("Anders", "");
        Assert.Equal(["Beispiel IT.lnk"], Directory.GetFiles(desktop).Select(Path.GetFileName));
        Assert.False(File.Exists(State));
    }

    [Theory]
    [InlineData(null, "Bastion Agent")]
    [InlineData("  ", "Bastion Agent")]
    [InlineData("A/B: C?", "A B C")]
    [InlineData("Beispiel GmbH.", "Beispiel GmbH")]
    public void Dateiname(string? name, string expected) => Assert.Equal(expected, PanelShortcuts.FileName(name));

    [Fact]
    public void Desktop_unter_Linux()
    {
        var home = Folder("home");
        Assert.Equal(home + "/Desktop", PanelShortcuts.LinuxDesktopFolder(home));
        Directory.CreateDirectory(home + "/.config");
        File.WriteAllText(home + "/.config/user-dirs.dirs", "# x\nXDG_DESKTOP_DIR=\"$HOME/Schreibtisch\"\n");
        Assert.Equal(home + "/Schreibtisch", PanelShortcuts.LinuxDesktopFolder(home));
        File.WriteAllText(home + "/.config/user-dirs.dirs", "XDG_DESKTOP_DIR=\"$HOME/\"\n");
        Assert.Null(PanelShortcuts.LinuxDesktopFolder(home));
        Assert.Contains("Name=Beispiel IT\n", UnixLinks.PanelEntry("/opt/x/bastion-connect", "Beispiel IT\n"));
        Assert.Contains("Name=Bastion Agent\n", UnixLinks.PanelEntry("/opt/x/bastion-connect"));
    }
}
