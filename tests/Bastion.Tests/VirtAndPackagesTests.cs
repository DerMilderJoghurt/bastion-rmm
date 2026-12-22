using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Channels;

namespace Bastion.Tests;

/// <summary>Docker, Proxmox und Paketverwaltungen (ab 0.22.0): Parser und Prüfungen ohne echte Programme.</summary>
public class VirtAndPackagesTests
{
    private static Dictionary<string, string> A(params (string K, string V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    [Fact]
    public void Docker_demux_joins_frames_and_keeps_tty_output()
    {
        byte[] Frame(byte stream, string text)
        {
            var b = Encoding.UTF8.GetBytes(text);
            return [stream, 0, 0, 0, (byte)(b.Length >> 24), (byte)(b.Length >> 16), (byte)(b.Length >> 8), (byte)b.Length, .. b];
        }
        Assert.Equal("eins\nzwei\n", DockerActions.Demux([.. Frame(1, "eins\n"), .. Frame(2, "zwei\n")]));
        Assert.Equal("nur text", DockerActions.Demux(Encoding.UTF8.GetBytes("nur text")));
    }

    [Fact]
    public void Docker_ports_and_health()
    {
        var ports = DockerActions.FormatPorts([new("0.0.0.0", 80, 8080, "tcp"), new("::", 80, 8080, "tcp"), new("127.0.0.1", 53, 5353, "udp"), new(null, 9000, null, "tcp")]);
        Assert.Equal(["8080→80/tcp", "127.0.0.1:5353→53/udp"], ports);
        Assert.Equal("healthy", DockerActions.HealthOf("Up 2 hours (healthy)"));
        Assert.Null(DockerActions.HealthOf("Up 2 hours"));
    }

    [Fact]
    public void Proxmox_resources_keep_only_guests()
    {
        var json = """[{"id":"qemu/100","type":"qemu","vmid":100,"name":"web","node":"pve1","status":"running","cpu":0.25,"maxcpu":2,"template":0},{"id":"storage/pve1/local","type":"storage","node":"pve1"},{"id":"lxc/101","type":"lxc","vmid":101,"node":"pve1","status":"stopped","template":0}]""";
        var list = ProxmoxActions.ParseResources(json);
        Assert.Equal(["qemu/100", "lxc/101"], list.Select(g => g.Id));
        Assert.Equal(25, list[0].Cpu);
        Assert.Equal("lxc 101", list[1].Name);
    }

    [Fact]
    public void Proxmox_build_validates_and_maps_ops()
    {
        Assert.Null(ProxmoxActions.Build(A(("id", "qemu/100"), ("node", "pve1"), ("op", "shutdown")), DateTimeOffset.Now, out var pvesh, out _));
        Assert.Equal(["create", "/nodes/pve1/qemu/100/status/shutdown"], pvesh);
        Assert.Null(ProxmoxActions.Build(A(("id", "lxc/101"), ("node", "pve1"), ("op", "snapshot")), new DateTimeOffset(2026, 12, 22, 3, 4, 0, TimeSpan.Zero), out pvesh, out _));
        Assert.Equal(["create", "/nodes/pve1/lxc/101/snapshot", "--snapname", "bastion_20261222_0304"], pvesh);
        Assert.NotNull(ProxmoxActions.Build(A(("id", "qemu/100;rm"), ("node", "pve1"), ("op", "start")), DateTimeOffset.Now, out _, out _));
        Assert.NotNull(ProxmoxActions.Build(A(("id", "qemu/100"), ("node", "../x"), ("op", "start")), DateTimeOffset.Now, out _, out _));
        Assert.NotNull(ProxmoxActions.Build(A(("id", "qemu/100"), ("node", "pve1"), ("op", "rollback"), ("name", "1abc")), DateTimeOffset.Now, out _, out _));
        Assert.NotNull(ProxmoxActions.Build(A(("id", "qemu/100"), ("node", "pve1"), ("op", "destroy")), DateTimeOffset.Now, out _, out _));
    }

    [Fact]
    public void Proxmox_snapshots_drop_current()
    {
        var list = ProxmoxActions.ParseSnapshots("""[{"name":"vor_update","description":"Test","snaptime":1766300000},{"name":"current","parent":"vor_update"}]""");
        Assert.Equal("vor_update", Assert.Single(list).Name);
    }

    [Fact]
    public void Winget_table_is_parsed_by_header_columns()
    {
        var output = """
            Name               Id                     Version   Available Source
            -----------------------------------------------------------------------
            Mozilla Firefox    Mozilla.Firefox        120.0     121.0     winget
            7-Zip 23.01        7zip.7zip              23.01               winget
            Some Store App     9NBLGGH4NNS1           1.0                 msstore
            3 upgrades available.
            """;
        var list = AppManagers.ParseWingetTable(output);
        Assert.Equal(3, list.Count);
        Assert.Equal(("Mozilla.Firefox", "120.0", "121.0"), (list[0].Id, list[0].Version, list[0].Available));
        Assert.Null(list[1].Available);
        Assert.Equal("msstore", list[2].Source);
    }

    [Fact]
    public void Chocolatey_lists_merge_outdated()
    {
        var list = AppManagers.ParseChoco("chocolatey|2.2.2\ngit|2.40.0\n7zip|23.1.0\n", "git|2.40.0|2.43.0|false\n");
        Assert.Equal(["git", "7zip"], list.Select(a => a.Id));
        Assert.Equal("2.43.0", list[0].Available);
        Assert.True(AppManagers.ValidId("winget:Mozilla.Firefox"));
        Assert.True(AppManagers.ValidId("apt:libc6-dev"));
        Assert.False(AppManagers.ValidId("choco:git & calc"));
        Assert.False(AppManagers.ValidId("rpm:git"));
    }

    [Fact]
    public void Linux_package_outputs()
    {
        var apt = UnixPackages.ParseAptUpgradable("Listing...\ncurl/noble-updates 8.5.0-2ubuntu10.6 amd64 [upgradable from: 8.5.0-2ubuntu10.5]\n");
        Assert.Equal(("curl", "8.5.0-2ubuntu10.5", "8.5.0-2ubuntu10.6"), (apt[0].Id, apt[0].Version, apt[0].Available));
        var search = UnixPackages.ParseAptSearch("cowsay - configurable talking cow\nbad name - x\n");
        Assert.Equal("cowsay", Assert.Single(search).Id);
        Assert.Equal("configurable talking cow", search[0].Description);

        var dnf = UnixPackages.ParseDnfSearch("Last metadata expiration check: 0:01:00 ago.\n=== Name Matched: htop ===\nhtop.x86_64 : Interactive process viewer\n htop-debuginfo.x86_64\tDebug information\n");
        Assert.Equal(["htop", "htop-debuginfo"], dnf.Select(d => d.Id));

        var zyp = UnixPackages.ParseZypperUpdates("S | Repository | Name | Current Version | Available Version | Arch\n--+-----+-----+-----+-----+----\nv | Main | vim  | 9.0.1 | 9.0.2 | x86_64\n");
        Assert.Equal(("vim", "9.0.1", "9.0.2"), (zyp[0].Id, zyp[0].Version, zyp[0].Available));
        var zs = UnixPackages.ParseZypperSearch("S  | Name | Summary | Type\n---+------+---------+--------\ni+ | htop | Viewer  | package\n   | htop-x | Other | srcpackage\n");
        Assert.True(Assert.Single(zs).Installed);

        var pac = UnixPackages.ParsePacmanUpdates("linux 6.6.1-1 -> 6.6.2-1\n");
        Assert.Equal("6.6.2-1", pac[0].Available);
        var ps = UnixPackages.ParsePacmanSearch("extra/htop 3.3.0-1 [installed]\n    Interactive process viewer\nextra/btop 1.3.0-1\n    Resource monitor\n");
        Assert.Equal([true, false], ps.Select(p => p.Installed == true));
        Assert.Equal("Resource monitor", ps[1].Description);
    }

    [Fact]
    public void Homebrew_outdated_json()
    {
        var json = """{"formulae":[{"name":"git","installed_versions":["2.42.0"],"current_version":"2.43.0"}],"casks":[{"name":"firefox","installed_versions":"120.0","current_version":"121.0"}]}""";
        var list = UnixPackages.ParseBrewOutdated(json);
        Assert.Equal([("brew", "git", "2.42.0", "2.43.0"), ("cask", "firefox", "120.0", "121.0")], list.Select(a => (a.Source, a.Id, a.Version, a.Available!)));
    }

    [Fact]
    public void Container_console_never_falls_back_to_host_shell()
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Throws<InvalidOperationException>(() => ShellChannel.Resolve("pct:abc"));
        if (!File.Exists("/usr/sbin/pct")) Assert.Throws<InvalidOperationException>(() => ShellChannel.Resolve("pct:101"));
    }

    [Fact]
    public void Winget_versions_and_console_cleanup()
    {
        Assert.Equal(["4.2.25", "4.2.24"], AppManagers.ParseWingetVersions("Gefunden Notepad2 [x.Notepad2]\nVersion\n-------\n4.2.25\n4.2.24\n"));
        Assert.Equal("Fertig\nZeile 2", InstallJobs.Clean("\u001b[32mFertig\u001b[0m\n  \\ \r  - \rZeile 2"));
        Assert.True(AppManagers.ValidVersion("1.2.3-beta+4"));
        Assert.False(AppManagers.ValidVersion("1.0; calc"));
    }

    [Fact]
    public async Task Apt_command_pins_version()
    {
        if (!OperatingSystem.IsLinux() || UnixPackages.Managers() is not ["apt"]) return;
        var (cmd, error) = await AppManagers.CommandAsync("apt:cowsay", "install", "3.03+dfsg2-8", false);
        Assert.Null(error);
        Assert.Equal("cowsay=3.03+dfsg2-8", cmd!.Args[^1]);
        Assert.Equal("cowsay", (await AppManagers.CommandAsync("apt:cowsay", "uninstall", "1.0", false)).Command!.Args[^1]);
        Assert.NotNull((await AppManagers.CommandAsync("apt:cowsay", "install", "1;rm", false)).Error);
    }
}

public class SearchTests
{
    [Xunit.Theory]
    [Xunit.InlineData("abc", "abc")]
    [Xunit.InlineData("50%", "50\\%")]
    [Xunit.InlineData("a_b", "a\\_b")]
    [Xunit.InlineData("c:\\x", "c:\\\\x")]
    public void EscapeLike(string input, string expected)
        => Xunit.Assert.Equal(expected, Bastion.Server.Search.SearchEndpoint.EscapeLike(input));
}

public class DeviceListTests
{
    [Xunit.Fact]
    public void LanIpSkipsApipaAndPrefersActiveAdapter()
    {
        var json = """[{"Name":"a","Mac":"02:00:00:00:00:01","IPv4":["169.254.1.2"],"Up":true},{"Name":"b","Mac":"02:00:00:00:00:02","IPv4":["10.0.0.9"],"Up":false},{"Name":"c","Mac":"02:00:00:00:00:03","IPv4":["10.0.0.5"],"Up":true}]""";
        Xunit.Assert.Equal("10.0.0.5", Bastion.Server.Pages.IndexModel.LanIp(json));
        Xunit.Assert.Null(Bastion.Server.Pages.IndexModel.LanIp(null));
        Xunit.Assert.Null(Bastion.Server.Pages.IndexModel.LanIp("kaputt"));
    }

    [Xunit.Fact]
    public void OutdatedComparesWithServerVersion()
    {
        Xunit.Assert.True(Bastion.Server.Pages.IndexModel.IsOutdated("0.1.0"));
        Xunit.Assert.False(Bastion.Server.Pages.IndexModel.IsOutdated("999.0.0"));
        Xunit.Assert.False(Bastion.Server.Pages.IndexModel.IsOutdated(""));
    }
}

public class FilePermissionTests
{
    [Xunit.Fact]
    public void ParsesGetfacl()
    {
        var text = "user::rw-\nuser:alice:r--\ngroup::r--\nmask::r--\nother::---\ndefault:user::rwx\n";
        var list = Bastion.Agent.Channels.FileOperations.ParseGetfacl(text, "root", "staff", dir: false);
        Xunit.Assert.Equal("Besitzer: root", list[0].Account);
        Xunit.Assert.Equal("Lesen, Schreiben", list[0].Rights);
        Xunit.Assert.Equal("Benutzer: alice", list[1].Account);
        Xunit.Assert.Equal("Keine", list[4].Rights);
        Xunit.Assert.True(list[5].Inherited);
    }

    [Xunit.Fact]
    public void ModeAndRightsText()
    {
        Xunit.Assert.Equal("rwxr-x--- (750)", Bastion.Agent.Channels.FileOperations.ModeText(
            System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite | System.IO.UnixFileMode.UserExecute | System.IO.UnixFileMode.GroupRead | System.IO.UnixFileMode.GroupExecute));
        Xunit.Assert.Equal("Auflisten, Öffnen", Bastion.Agent.Channels.FileOperations.RightsText("r-x", dir: true));
    }
}
