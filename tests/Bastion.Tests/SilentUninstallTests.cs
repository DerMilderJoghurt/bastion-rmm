using System.Text;
using Bastion.Agent.Actions;

namespace Bastion.Tests;

/// <summary>Programme ohne eigenen stillen Befehl: Inno Setup und NSIS erkennt der Agent selbst (0.76.0).</summary>
public sealed class SilentUninstallTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();
    public void Dispose() => File.Delete(_file);

    [Theory]
    [InlineData("\"C:\\Program Files\\Beispiel App\\unins000.exe\"", "C:\\Program Files\\Beispiel App\\unins000.exe", "")]
    [InlineData("C:\\Program Files\\Beispiel App\\uninstall.exe", "C:\\Program Files\\Beispiel App\\uninstall.exe", "")]
    [InlineData("\"c:\\beispiel\\Uninstall Beispiel.exe\" /allusers", "c:\\beispiel\\Uninstall Beispiel.exe", "/allusers")]
    [InlineData("C:\\Beispiel App\\uninst.exe _?=C:\\Beispiel App", "C:\\Beispiel App\\uninst.exe", "_?=C:\\Beispiel App")]
    public void Trennt_Programm_und_Schalter(string line, string file, string args) => Assert.Equal((file, args), SilentUninstall.Split(line));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\\\\server\\freigabe\\uninstall.exe")]
    [InlineData("rundll32.exe beispiel.dll,Uninstall")]
    [InlineData("C:\\Beispiel\\entfernen.cmd")]
    [InlineData("C:\\Beispiel\\uninstall.exefoo")]
    public void Nur_Programme_auf_lokalen_Laufwerken(string? line) => Assert.Null(SilentUninstall.Command(line, true, _ => true));

    [Fact]
    public void Inno_Setup_bekommt_seine_Schalter()
    {
        Assert.Equal(("C:\\Beispiel\\unins001.exe", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG"), SilentUninstall.Command("\"C:\\Beispiel\\unins001.exe\" /LOG", true, _ => false));
        // Weder der Name des Programms noch der Eintrag allein reicht.
        Assert.Null(SilentUninstall.Command("C:\\Beispiel\\unins001.exe", false, _ => false));
        Assert.Null(SilentUninstall.Command("C:\\Beispiel\\setup.exe", true, _ => false));
    }

    [Fact]
    public void NSIS_laesst_den_Ordner_am_Ende()
        => Assert.Equal(("C:\\Beispiel\\uninst.exe", "/S /currentuser _?=C:\\Beispiel"), SilentUninstall.Command("C:\\Beispiel\\uninst.exe /currentuser _?=C:\\Beispiel", false, _ => true));

    [Theory]
    [InlineData("{0A1B2C3D-0000-0000-0000-000000000000}_is1", "", true)]
    [InlineData("Beispiel", "Inno Setup: App Path", true)]
    [InlineData("Beispiel", "UninstallString", false)]
    public void Erkennt_Eintraege_von_Inno_Setup(string key, string value, bool inno) => Assert.Equal(inno, SilentUninstall.IsInnoEntry(key, [value]));

    [Fact]
    public void Erkennt_NSIS_an_der_Kennung_in_der_Datei()
    {
        File.WriteAllBytes(_file, [.. new byte[70_000], 0xEF, 0xBE, 0xAD, 0xDE, .. Encoding.ASCII.GetBytes("NullsoftInst"), .. new byte[500]]);
        Assert.True(SilentUninstall.IsNsis(_file));
        File.WriteAllBytes(_file, new byte[70_000]);
        Assert.False(SilentUninstall.IsNsis(_file));
        Assert.False(SilentUninstall.IsNsis(_file + ".fehlt"));
    }
}
