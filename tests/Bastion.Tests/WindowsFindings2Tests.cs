using System.Text;
using Bastion.Agent.Actions;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Weitere Funde vom echten Windows zur 0.106.0: Ausgaben, Ursachen, winget mit erhöhten Rechten, Jobs ohne Gerät.</summary>
public sealed class WindowsFindings2Tests
{
    [Theory]
    [InlineData("WinMerge", "WinMerge x64", true)]
    [InlineData("WinMerge", "WinMerge 2.16.44 x64", true)]
    [InlineData("Beispiel", "Beispiel win64", true)]
    [InlineData("Beispiel", "Beispiel x64dbg", false)]
    [InlineData("Firefox", "Firefox Focus", false)]
    public void Programme_mit_Zusatz_gehoeren_zum_Paket(string package, string program, bool same) => Assert.Equal(same, ProgramMatch.Same(package, program));

    [Theory]
    [InlineData("winget", 0x8A150017, "", "version")]
    [InlineData("winget", 0xC0000022, "", "denied")]
    [InlineData("msi", 1624, "", "transform")]
    [InlineData("choco", 1603, "", InstallCauses.Failed)]
    [InlineData("choco", 1624, "", "transform")]
    [InlineData("choco", 1, "beispiel not installed. The package was not found with the source(s) listed.", "notfound")]
    [InlineData("choco", 1, "beispiel is not installed. Cannot uninstall a non-existent package.", "missing")]
    [InlineData("choco", 1, "The path '…' for the selected source could not be resolved.", "nosource")]
    [InlineData("choco", 1, "The remote name could not be resolved: 'pakete.example.com'", "network")]
    [InlineData("own", 0, "Version 1.0 ist nicht freigegeben.", "unreleased")]
    public void Ursachen(string source, long code, string output, string expected)
    {
        Assert.Equal(expected, InstallCauses.Find(source, code == 0 ? null : unchecked((int)code), null, output, output));
        Assert.True(InstallCauses.All.ContainsKey(expected));
    }

    [Fact]
    public void Im_Protokoll_zaehlt_der_erste_Fehler_den_die_Liste_kennt()
        => Assert.Equal("drive", InstallCauses.Find("msi", 1603, null, null, "Error 2203. Database error\nError 1327. Invalid Drive: H:\\\nError 1303. x"));

    [Fact]
    public void Ohne_Code_und_Protokoll_steht_der_Grund_selbst_da()
    {
        Assert.Equal("Das Gerät war weg.", InstallCauses.For(InstallCauses.Unknown, null, " Das Gerät war weg. ", false).Text);
        Assert.Equal("transform", InstallCauses.For("transform", 1624, "x", true).Key);
        Assert.Same(InstallCauses.All[InstallCauses.Unknown], InstallCauses.For(null, 4711, "x", true));
        Assert.DoesNotContain("Schau", InstallCauses.For(null, 4711, "x", false).Advice);
    }

    [Theory]
    [InlineData("Fehler 5\nhttps://chocolatey.org/compare\n[ende] Exit-Code 1", "Fehler 5")]
    [InlineData("Paket fehlt\nEnjoy using Chocolatey? Explore more amazing features to take your\nexperience to the next level at\n https://chocolatey.org/compare\n", "Paket fehlt")]
    [InlineData("[start] winget\n[hinweis] Läuft mit den Administratorrechten des angemeldeten Benutzers.\n", "")]
    [InlineData("Siehe https://example.com/hilfe\n", "Siehe https://example.com/hilfe")]
    public void Die_letzte_Zeile_ist_nie_Werbung_oder_eine_Marke(string output, string expected) => Assert.Equal(expected, InstallJobs.LastLine(output));

    // ---- Umlaute ----

    /// <summary>winget schreibt UTF-8, PowerShell liest es in der Codepage der Konsole. Umlaute aus ipconfig, gezeichnete Rahmen und Balken bleiben, wie sie sind.</summary>
    [Theory]
    [InlineData(850)]
    [InlineData(437)]
    public void Utf8_read_as_the_console_code_page_comes_back(int number)
    {
        var page = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(number)!;
        foreach (var text in new[] { "Verfügbar für Größe: 3 „Pakete“ …", "██▒▒ 40 %" })
            Assert.Equal(text, ConsoleText.Repair(page.GetString(System.Text.Encoding.UTF8.GetBytes(text)), page));
        foreach (var text in new[] { "Primäres DNS-Suffix: größer", "├──┬──┐ │ ═╗ ┴ ┼", "├─ für", "" }) Assert.Equal(text, ConsoleText.Repair(text, page));
    }

    [Fact]
    public void Alte_Zeichensaetze_und_geteilte_Zeichen()
    {
        Assert.Equal("ungültig, gültig, gültig ß", ConsoleText.Encoding.GetString([.. "ung"u8, 0x81, .. "ltig, g"u8, 0xFC, .. "ltig, gültig "u8, 0xE1]));
        var decoder = ConsoleText.Encoding.GetDecoder();
        var chars = new char[16];
        var text = "";
        // Jedes Byte kommt einzeln an.
        foreach (var b in (byte[])[.. "ä€"u8, 0x84, (byte)'x']) text += new string(chars, 0, decoder.GetChars([b], 0, 1, chars, 0));
        Assert.Equal("ä€äx", text);
    }

    [Fact]
    public async Task Ein_Programm_mit_alten_Umlauten()
    {
        if (OperatingSystem.IsWindows()) return;
        var (_, output) = await new OutputLog().RunAsync(new System.Diagnostics.ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", @"printf 'g\374ltig \303\274'" } }, TimeSpan.FromSeconds(20));
        Assert.Equal("gültig ü", output);
    }

    // ---- winget mit erhöhten Rechten ----

    private static byte[] Link(uint tag, params string[] texts)
    {
        var data = Encoding.Unicode.GetBytes(string.Join('\0', texts) + "\0");
        return [.. BitConverter.GetBytes(tag), .. BitConverter.GetBytes((ushort)(data.Length + 4)), 0, 0, 3, 0, 0, 0, .. data];
    }

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.27.350.0_x64__8wekyb3d8bbwe\winget.exe", true)]
    [InlineData(@"C:\Users\test\winget.exe", false)]
    [InlineData(@"C:\Program Files\WindowsApps\Andere.App_1.0_x64__abcdefghjkmnp\winget.exe", false)]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1_x64__8wekyb3d8bbwe\..\..\..\Users\winget.exe", false)]
    public void Nur_der_Verweis_auf_das_echte_winget_bekommt_erhoehte_Rechte(string target, bool genuine)
    {
        Assert.Equal(target, WingetAlias.Target(Link(0x8000001B, "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe!winget", target, "0")));
        Assert.Equal(genuine, WingetAlias.IsGenuine(target));
    }

    [Fact]
    public void Andere_Verweise_gelten_nicht()
    {
        Assert.Null(WingetAlias.Target(Link(0xA000000C, "a", "b", "c", "0")));
        Assert.Null(WingetAlias.Target([1, 2, 3]));
        Assert.False(WingetAlias.IsGenuine(null));
        Assert.DoesNotContain(' ', WingetAlias.Relative);
    }

    // ---- Jobs ----

    [Fact]
    public void In_welchem_Reiter_ein_Job_steht()
    {
        static JobEntity Job(int devices, int rules) => new() { Devices = [.. Enumerable.Range(0, devices).Select(_ => Guid.NewGuid())], Rules = [.. Enumerable.Range(0, rules).Select(_ => Guid.NewGuid())] };
        Assert.True(JobRules.ForOne(Job(1, 0)));
        Assert.True(JobRules.ForOne(Job(0, 0))); // sein Gerät gibt es nicht mehr
        Assert.False(JobRules.ForOne(Job(2, 0)));
        Assert.False(JobRules.ForOne(Job(1, 1)));
    }
}
