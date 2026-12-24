using Bastion.Agent.Actions;
using Bastion.Agent.Platform;

namespace Bastion.Tests;

/// <summary>Dienste löschen (ab 0.71.0): Was zum Betriebssystem oder zu Bastion gehört, bleibt gesperrt.</summary>
public class ServiceRemovalTests
{
    [Theory]
    [InlineData("AltesTool", @"C:\Program Files\Alt\tool.exe", null, false)]
    [InlineData("EdgeUpdate", @"C:\Program Files (x86)\Microsoft\EdgeUpdate\MicrosoftEdgeUpdate.exe", "Microsoft Corporation", false)]
    [InlineData("Spooler", @"C:\Windows\System32\spoolsv.exe", "Microsoft Corporation", true)]
    [InlineData("Themes", @"C:\WINDOWS\system32\svchost.exe", "Microsoft Corporation", true)]
    [InlineData("Fremd", @"C:\Windows\System32\svchost.exe", "Beispiel", true)]
    [InlineData("Treiber", @"C:\Windows\System32\DriverStore\FileRepository\x\y.exe", "Beispiel GmbH", false)]
    [InlineData("Weg", @"C:\Windows\weg.exe", null, true)]
    [InlineData("WinDefend", @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe", "Microsoft Corporation", true)]
    [InlineData("BastionAgent", @"C:\Program Files\Bastion\Bastion.Agent.exe", null, true)]
    [InlineData("Unklar", null, null, true)]
    [InlineData("WindowsApps", @"C:\Windows.old\x.exe", null, false)]
    public void Windows_eigene_Dienste_sind_gesperrt(string name, string? program, string? company, bool locked)
        => Assert.Equal(locked, ServiceRemoval.LockedWindows(name, program, @"C:\Windows", false, false, _ => company) is not null);

    [Fact]
    public void Geschuetzte_und_je_Benutzer_angelegte_Dienste_sind_gesperrt()
    {
        Assert.NotNull(ServiceRemoval.LockedWindows("AV", @"C:\Program Files\AV\av.exe", @"C:\Windows", true, false, _ => null));
        Assert.NotNull(ServiceRemoval.LockedWindows("X_1a2b", @"C:\Program Files\X\x.exe", @"C:\Windows", false, true, _ => null));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\A B\\x.exe\" -service", @"C:\Program Files\A B\x.exe")]
    [InlineData(@"C:\Program Files\A B\x.EXE -k netsvcs", @"C:\Program Files\A B\x.EXE")]
    [InlineData(@"C:\a.exe", @"C:\a.exe")]
    [InlineData(@"C:\a.exetra\b", null)]
    [InlineData("\"C:\\kaputt.exe", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Programm_aus_der_Befehlszeile(string? command, string? program) => Assert.Equal(program, ServiceRemoval.ProgramOf(command));

    [Fact]
    public void Abhaengige_Dienste_kommen_von_aussen_nach_innen()
    {
        var needs = new Dictionary<string, string[]> { ["B"] = ["a"], ["C"] = ["B", "RpcSs"], ["D"] = ["A"], ["E"] = ["RpcSs"], ["A"] = ["C"] }; // auch ein Kreis endet
        Assert.Equal(["C", "B", "D"], ServiceRemoval.Dependents("A", needs));
    }

    [Theory]
    [InlineData("LocalSystem", null)]
    [InlineData(@"NT AUTHORITY\LocalService", null)]
    [InlineData(@"BEISPIEL\gmsa$", null)]
    [InlineData(@".\dienst", @".\dienst")]
    public void Nur_eigene_Konten_brauchen_ihr_Kennwort_neu(string account, string? expected) => Assert.Equal(expected, ServiceRemoval.OwnAccount(account));

    [Fact]
    public void Linux_nur_eigene_Units()
    {
        Assert.NotNull(ServiceRemoval.LockedFile("/usr/lib/systemd/system/ssh.service"));
        Assert.NotNull(ServiceRemoval.LockedFile("/etc/systemd/system/bastion-agent.service"));
        Assert.NotNull(ServiceRemoval.LockedFile("/etc/systemd/system/snap.lxd.daemon.service"));
        Assert.NotNull(ServiceRemoval.LockedFile("/etc/systemd/system/../../../tmp/x.service"));
        Assert.NotNull(ServiceRemoval.LockedFile("/etc/systemd/system/gibt-es-nicht.service"));
        Assert.Equal("/usr/bin/x", ServiceRemoval.ExecPath("{ path=/usr/bin/x ; argv[]=/usr/bin/x --a ; ignore_errors=no }"));
        Assert.Null(ServiceRemoval.ExecPath(""));
    }

    [Fact]
    public void Sicherungen_lassen_sich_lesen_und_werden_begrenzt()
    {
        var root = Directory.CreateTempSubdirectory("bastion-backup-").FullName;
        Backups.RootOverride = root;
        try
        {
            var first = Backups.Save("probe", "erika", "eins");
            for (var i = 0; i < Backups.Keep; i++) Backups.Save("probe", "erika", $"nr {i}");
            Assert.Null(Backups.Find<string>("probe", first)); // die älteste ist gewichen
            var list = Backups.List<string>("probe");
            Assert.Equal((Backups.Keep, $"nr {Backups.Keep - 1}", "erika"), (list.Count, list[0].Data, list[0].By));
            File.WriteAllText(Path.Combine(root, "probe", Guid.NewGuid().ToString("N") + ".json"), "{kaputt");
            Assert.Equal(Backups.Keep, Backups.List<string>("probe").Count);
            Backups.Remove("probe", list[0].Id);
            Assert.Null(Backups.Find<string>("probe", list[0].Id));
            Assert.Null(Backups.Find<string>("probe", "../../etc/passwd"));
        }
        finally { Backups.RootOverride = null; Directory.Delete(root, true); }
    }
}
