using System.Text;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Ursache und Protokoll einer fehlgeschlagenen Installation (0.76.1).</summary>
public class InstallErrorTests
{
    [Theory]
    [InlineData("msi", 1618, null, "", "busy")]
    [InlineData("msi", 1602, null, "", "cancelled")]
    [InlineData("msi", 1625, null, "", "policy")]
    [InlineData("winget", unchecked((int)0x8A150011), null, "", "hash")]
    [InlineData("winget", unchecked((int)0x8A150006), 1618, "", "busy")] // Der Code des Installationsprogramms sagt mehr als der von winget.
    [InlineData("apt", 100, null, "E: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process 4711 (apt)", "busy")]
    [InlineData("apt", 100, null, "E: You don't have enough free space in /var/cache/apt/archives/.", "space")]
    [InlineData("apt", 100, null, "Temporary failure resolving 'deb.example.org'", "network")]
    [InlineData("exe", 4711, null, "", InstallCauses.Unknown)]
    public void Causes_are_found(string source, int code, int? inner, string output, string expected) => Assert.Equal(expected, InstallCauses.Find(source, code, inner, null, output));

    [Theory] // ab 0.89.1
    [InlineData(unchecked((int)0x8A150002), "Winget lehnt einen der Parameter oder seinen Wert ab.", "argument")]
    [InlineData(unchecked((int)0x8A150002), "Dieses winget ist zu alt, um Pakete vorab herunterzuladen. Das Programm ist unverändert installiert.", "oldwinget")]
    [InlineData(null, "Winget findet dieses Programm auf dem Gerät nicht.", "missing")]
    [InlineData(null, "Für alle Benutzer findet winget dieses Programm nicht. Vermutlich ist es nur für einen Benutzer installiert.", "missing")]
    [InlineData(1, "Winget findet für dieses Programm kein passendes Update. Solche Programme aktualisieren meist Windows.", "noupdate")]
    public void Own_messages_name_the_cause(int? code, string message, string expected)
    {
        Assert.Equal(expected, InstallCauses.Find("winget", code, null, message, null));
        Assert.True(InstallCauses.All.ContainsKey(expected));
    }

    [Fact]
    public void Every_cause_has_a_text()
    {
        Assert.All(InstallCauses.All.Values, c => Assert.False(string.IsNullOrWhiteSpace(c.Text), c.Key));
        Assert.Contains(InstallCauses.Unknown, InstallCauses.All.Keys);
        Assert.Contains(InstallCauses.Failed, InstallCauses.All.Keys);
        Assert.Equal("1603", InstallCauses.Show(1603));
        Assert.Equal("0x8A150011", InstallCauses.Show(unchecked((int)0x8A150011)));
    }

    [Fact]
    public void Logs_lose_nulls_and_secrets_and_keep_the_failure_and_the_end()
    {
        Assert.Equal("Fehler", InstallLog.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Fehler")]));
        Assert.DoesNotContain('\0', InstallLog.Decode("a\0b"u8));
        var secret = InstallLog.Mask("Property(S): ADMINPASSWORD = Beispiel123\nPIDKEY=AAAAA-BBBBB-CCCCC-DDDDD-EEEEE");
        Assert.DoesNotContain("Beispiel123", secret);
        Assert.DoesNotContain("AAAAA-BBBBB", secret);
        var text = string.Join('\n', Enumerable.Range(1, 20_000).Select(i => i == 500 ? "Action ended 10:00:00: InstallFiles. Return value 3." : $"Zeile {i} mit etwas Text"));
        var brief = InstallLog.Shorten(text, 10_000);
        Assert.True(brief.Length <= 11_000, brief.Length.ToString());
        Assert.Contains("Return value 3", brief); // die Stelle, an der es scheitert
        Assert.EndsWith("Zeile 20000 mit etwas Text", brief);
        Assert.Contains("ausgelassen", brief);
        Assert.Equal("kurz", InstallLog.Shorten("kurz"));
        Assert.Equal(brief, InstallLog.Unpack(InstallLog.Pack(brief)));
        Assert.Null(InstallLog.Unpack(null));
    }

    [Fact]
    public void Installers_get_a_log_file()
    {
        var (msi, file) = InstallerLog.For(@"C:\Windows\System32\msiexec.exe", "/x {A} /qn");
        // Ohne Rechte am Ordner gibt es keine Datei, dann läuft die Installation ohne Protokoll.
        if (file is not null) Assert.Equal($"/x {{A}} /qn /l*v \"{file}\"", msi);
        Assert.Equal(("/x {A} /qn /l*v C:\\a.log", (string?)null), InstallerLog.For("msiexec.exe", "/x {A} /qn /l*v C:\\a.log"));
        Assert.Equal(("/S", (string?)null), InstallerLog.For("uninst.exe", "/S"));
        Assert.Null(InstallerLog.Take(null));
        Assert.Null(InstallerLog.Take(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".log")));
    }
}
