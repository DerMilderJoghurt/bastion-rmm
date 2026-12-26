using Bastion.Agent.Discovery;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Netzwerkgeräte per SSH (ab 0.83.0): Eingaben, Antworten, Linux und FreeBSD, gespeicherter Stand.</summary>
public class SshTests
{
    private static readonly DateTimeOffset At = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Customer = Guid.NewGuid();
    private const string Key = "-----BEGIN OPENSSH PRIVATE KEY-----\nbeispiel\n-----END OPENSSH PRIVATE KEY-----";
    private const string HostKey = "ssh-ed25519 SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    // ---------- Agent ----------

    [Theory]
    [InlineData("a\r\nb\r\r\nc", "a\nb\nc")]
    [InlineData("\u001b[2J\u001b[1;1Hsw1# \u001b[0m", "sw1# ")]
    [InlineData("eins\n --More-- \r         \rzwei", "eins\nzwei     ")]
    [InlineData("eins\n--More--\b\b\b\b\b\b\b\b        \b\b\b\b\b\b\b\bzwei\n", "eins\nzwei\n")]
    [InlineData("\u001b]0;titel\u0007x\0y", "xy")]
    public void Terminal_text_is_what_a_person_would_see(string raw, string shown) => Assert.Equal(shown.TrimEnd(' '), SshTerminal.Clean(raw).TrimEnd(' '));

    [Fact]
    public void Answers_survive_packing()
    {
        var answer = new SshAnswer(SshStates.Ok, "", "192.0.2.10", HostKey, "SSH-2.0-Test", [new("Zeile 1\nZeile 2 „ä“\u0001", 0), new("", Error: "x", Truncated: true)], "sw1#");
        var back = SshAnswer.Unpack(answer.Pack())!;
        Assert.Equal((answer.State, answer.Ip, answer.HostKey, answer.Software, answer.Banner), (back.State, back.Ip, back.HostKey, back.Software, back.Banner));
        Assert.Equal(answer.Results, back.Results);
        Assert.Null(SshAnswer.Unpack(null));
        Assert.Null(SshAnswer.Unpack("kein base64!"));
        Assert.Null(SshAnswer.Unpack(Convert.ToBase64String("{}"u8.ToArray())));
    }

    // ---------- Eingaben ----------

    private static NetworkDeviceInput Input(Action<NetworkDeviceInput>? change = null)
    {
        var input = new NetworkDeviceInput { Customer = Customer, Name = "NAS", Host = "192.0.2.10", Kind = "nas", Ssh = true, SshUser = "leser", SshPassword = "beispiel", AutoRefresh = true };
        change?.Invoke(input);
        return input;
    }
    private static NetworkDeviceEntity Device() => new() { Id = Guid.NewGuid(), CustomerId = Customer, Host = "192.0.2.10", Ssh = true, SshUser = "leser", AutoRefresh = true, RefreshMinutes = 15, SshHostKey = HostKey };

    [Fact]
    public void Input_is_checked()
    {
        string? Try(Action<NetworkDeviceInput> change) => Input(change).Apply(Device(), new(), out _);
        Assert.Null(Try(_ => { }));
        Assert.Contains("SSH-Port", Try(i => i.SshPort = 0));
        Assert.Contains("SSH-Benutzer", Try(i => i.SshUser = " "));
        Assert.Contains("SSH-Passwort", Try(i => i.SshPassword = ""));
        Assert.Contains("Intervall", Try(i => i.RefreshMinutes = 1));
        Assert.Contains("privaten Schlüssel einfügen", Try(i => i.SshLogin = "key"));
        Assert.Contains("PuTTY", Try(i => (i.SshLogin, i.SshKey) = ("key", "PuTTY-User-Key-File-3: ssh-ed25519")));
        Assert.Contains("öffentliche", Try(i => (i.SshLogin, i.SshKey) = ("key", "ssh-ed25519 AAAA beispiel")));
        Assert.Contains("kein privater", Try(i => (i.SshLogin, i.SshKey) = ("key", "irgendwas")));
        Assert.Null(Try(i => (i.SshLogin, i.SshKey) = ("key", Key)));
        // Ausgeschaltet zählt nichts davon.
        Assert.Null(Try(i => (i.Ssh, i.SshUser, i.SshPassword) = (false, "", "")));
    }

    [Fact]
    public void Only_what_is_needed_stays_stored()
    {
        var device = Device();
        Assert.Null(Input(i => (i.SshLogin, i.SshKey, i.SshPassphrase) = ("key", Key.ReplaceLineEndings("\r\n"), "geheim")).Apply(device, new(SshPassword: "alt"), out var secrets));
        Assert.Equal((null, Key + "\n", "geheim"), (secrets.SshPassword, secrets.SshKey, secrets.SshPassphrase));
        // Leere Felder lassen den Schlüssel stehen, ein neuer Schlüssel bringt nicht das alte Kennwort mit.
        Assert.Null(Input(i => i.SshLogin = "key").Apply(device, secrets, out var same));
        Assert.Equal(secrets, same);
        Assert.Null(Input(i => (i.SshLogin, i.SshKey) = ("key", Key + "neu")).Apply(device, secrets, out var other));
        Assert.Null(other.SshPassphrase);
        Assert.Null(Input(i => i.Ssh = false).Apply(device, secrets, out var none));
        Assert.Equal(new DeviceSecrets(), none);
    }

    [Fact]
    public void Another_target_needs_a_new_password_and_forgets_the_host_key()
    {
        var old = new DeviceSecrets(SshPassword: "alt");
        var device = Device();
        Assert.NotNull(Input(i => (i.Host, i.SshPassword) = ("192.0.2.99", "")).Apply(Device(), old, out _));
        Assert.Null(Input().Apply(device, old, out _));
        Assert.Equal(HostKey, device.SshHostKey);
        Assert.Null(Input(i => i.SshPort = 2222).Apply(device, old, out _));
        Assert.Equal((2222, null), (device.SshPort, device.SshHostKey));
        // Nur ein Schlüssel in der richtigen Form wird übernommen.
        Assert.Null(Input(i => (i.SshPort, i.SshHostKey) = (2222, "unsinn")).Apply(device, old, out _));
        Assert.Null(device.SshHostKey);
        Assert.Null(Input(i => (i.SshPort, i.SshHostKey) = (2222, HostKey)).Apply(device, old, out _));
        Assert.Equal(HostKey, device.SshHostKey);
        Assert.Null(Input(i => i.Host = "192.0.2.99").Apply(device, old, out _));
        Assert.Null(device.SshHostKey);
    }

    // ---------- Linux und FreeBSD ----------

    private static SshReading Unix(string output) => new UnixSystem().Read([new(output.ReplaceLineEndings("\n"), 0)], At)!;

    [Fact]
    public void Linux_nas()
    {
        var r = Unix("""

            @@kernel
            Linux 4.4.302+ x86_64
            @@host
            nas1
            @@df
            Filesystem 1024-blocks Used Available Capacity Mounted on
            /dev/md0 2385528 1500000 766744 67% /
            /dev/mapper/cachedev_0 1000000000 400000000 600000000 40% /volume1
            /dev/mapper/cachedev_0 1000000000 400000000 600000000 40% /volume1/@docker
            /dev/loop0 1000 1000 0 100% /tmp/loop
            tmpfs 4000000 10 3999990 1% /run
            @@stat1
            cpu  100 0 100 800 0 0 0 0 0 0
            @@uptime
            86400.12 1000.00
            @@mem
            MemTotal:        4000000 kB
            MemFree:          100000 kB
            Buffers:          100000 kB
            Cached:           800000 kB
            @@md
            Personalities : [raid1] [raid6] [raid5] [raid4]
            md2 : active raid5 sda5[0] sdc5[2]
                  3897559296 blocks super 1.2 level 5, 64k chunk, algorithm 2 [3/2] [U_U]
                  [=>...................]  recovery =  8.1% (1/2) finish=1.0min speed=1K/sec
            md0 : active raid1 sda1[0] sdb1[1]
                  2490176 blocks [12/2] [UU__________]
            @@syno
            majorversion="7"
            productversion="7.2.1"
            buildnumber="69057"
            smallfixnumber="5"
            os_name="DSM"
            @@model
            DS920+
            @@temp
            38000
            45
            -5000
            @@fan
            fan1|0||0|
            fan2|1200||0|CPU
            fan3|0|1||
            @@stat2
            cpu  130 0 110 860 0 0 0 0 0 0
            @@net
            lo||772|0x9|unknown|1|00:00:00:00:00:00|||5|5|0|0|0|0|
            eth0||1|0x1003|up|1|02:00:5e:10:00:01|1000|full|123456|654321|1|2|3|4|
            eth1||1|0x1003|down|0|02:00:5e:10:00:02|-1|unknown|0|0|0|0|0|0|Reserve
            bond0|bond|1|0x1403|up|1|02:00:5e:10:00:01|2000|full|7|8|0|0|0|0|
            wg0||65534|0x10091|unknown|1|||| 9|10|0|0|0|0|
            @@end

            """);
        Assert.Equal(("unix", "nas1", 86400L), (r.Facts.System, r.System.Name, r.System.UptimeSeconds));
        Assert.Contains("DS920+", r.Facts.Model);
        Assert.Contains("7.2.1", r.Facts.Version);
        Assert.True(r.Load is { Cpu: 40, MemoryTotal: 4000000L * 1024, MemoryUsed: 3000000L * 1024, Temperature: 45 });
        // Abbilder und Arbeitsspeicher zählen nicht, dasselbe Laufwerk nur einmal.
        Assert.Equal(["/", "/volume1"], r.Load!.Volumes!.Select(v => v.Name));
        Assert.Equal(["fan CPU ok 1200 U/min", "fan Lüfter 3 bad gestört", "raid md2 bad 2 von 3 Festplatten, wird wiederhergestellt (8.1%)", "raid md0 ok in Ordnung"], r.Load.Parts!.Select(p => $"{p.Kind} {p.Name} {p.Level} {p.State}"));
        var eth0 = r.Interfaces!.Single(p => p.Name == "eth0");
        Assert.True(eth0 is { Speed: 1_000_000_000, Status: "up", InBytes: 123456, OutBytes: 654321, InErrors: 1, OutErrors: 2, InDiscards: 3, OutDiscards: 4, FullDuplex: true, Mac: "02:00:5E:10:00:01" });
        Assert.True(r.Interfaces!.Single(p => p.Name == "eth1") is { Alias: "Reserve", Status: "down", Speed: 0 });
        Assert.Equal([161, 131, 24], new[] { "bond0", "wg0", "lo" }.Select(n => r.Interfaces!.Single(p => p.Name == n).Type));
        Assert.Equal("lo", r.Interfaces![^1].Name);
    }

    [Fact]
    public void Freebsd_firewall()
    {
        var r = Unix("""
            @@kernel
            FreeBSD 14.3-RELEASE-p5 amd64
            @@host
            fw1.example.com
            @@pool
            zroot	100000000000	25000000000	DEGRADED
            @@stat1
            100 0 50 10 1000
            @@date
            1767603600
            @@sysctl
            kern.boottime: { sec = 1767600000, usec = 0 } Mon Jan  5 08:00:00 2026
            hw.physmem: 8000000000
            hw.pagesize: 4096
            hw.model: Beispiel CPU
            vm.stats.vm.v_free_count: 1000000
            vm.stats.vm.v_inactive_count: 100000
            vm.stats.vm.v_laundry_count: 0
            @@heat
            dev.cpu.0.temperature: 51.0C
            dev.cpu.1.temperature: 53.0C
            @@opnsense
            OPNsense 25.7.9 (amd64)
            @@stat2
            110 0 60 10 1080
            @@ifconfig
            igb0: flags=1008843<UP,BROADCAST,RUNNING,SIMPLEX,MULTICAST,LOWER_UP> metric 0 mtu 1500
            	description: WAN (wan)
            	ether 02:00:5e:10:00:11
            	media: Ethernet autoselect (1000baseT <full-duplex>)
            	status: active
            igb1: flags=8802<BROADCAST,SIMPLEX,MULTICAST> metric 0 mtu 1500
            	ether 02:00:5e:10:00:12
            	status: no carrier
            pflog0: flags=0<> metric 0 mtu 33152
            lo0: flags=1008049<UP,LOOPBACK,RUNNING,MULTICAST,LOWER_UP> metric 0 mtu 16384
            @@netstat
            Name    Mtu Network       Address              Ipkts Ierrs Idrop     Ibytes    Opkts Oerrs     Obytes  Coll
            igb0   1500 <Link#1>      02:00:5e:10:00:11      100     1     2       5000      200     3       6000     0
            igb1*  1500 <Link#2>      02:00:5e:10:00:12        0     0     0          0        0     0          0     0
            lo0   16384 <Link#4>      lo0                      5     0     0         50        5     0         50     0
            @@end
            """);
        Assert.Contains("OPNsense 25.7.9", r.Facts.Version);
        Assert.Equal(3600, r.System.UptimeSeconds);
        Assert.True(r.Load is { Cpu: 20, MemoryTotal: 8_000_000_000, Temperature: 53 });
        Assert.Equal(8_000_000_000 - 1_100_000L * 4096, r.Load!.MemoryUsed);
        Assert.Contains(r.Load.Parts!, p => p is { Kind: "raid", Name: "zroot", Level: "bad" });
        Assert.Equal(["igb0", "igb1", "lo0"], r.Interfaces!.Select(p => p.Name));
        Assert.True(r.Interfaces![0] is { Alias: "WAN (wan)", Speed: 1_000_000_000, Status: "up", InBytes: 5000, OutBytes: 6000, InErrors: 1, InDiscards: 2, OutErrors: 3, FullDuplex: true });
        Assert.True(r.Interfaces[1] is { Enabled: false, Status: "down" });
    }

    [Fact]
    public void Script_fits_every_shell()
    {
        var step = Assert.Single(new UnixSystem().Steps);
        // csh verträgt keine Zeilenumbrüche im Text, und ein einfaches Anführungszeichen beendet ihn.
        Assert.DoesNotContain('\n', step.Text);
        Assert.Equal(2, step.Text.Count(c => c == '\''));
        Assert.DoesNotContain("; ;;", step.Text);
    }

    // ---------- Gespeicherter Stand ----------

    private static NetDeviceResult Plain(double? ping = null) => new(Guid.Empty, "192.0.2.10", null, ping, false, null, false, null, null, null);
    private static SshOutcome Outcome(ulong bytes, int seconds = 0) => new(new(SshStates.Ok, "", null, HostKey, null, []),
        new(new("ios", "Beispiel 24G", "Version\0 1", null), new("sw1", null, 1000 + seconds, null, null, null, At.AddSeconds(seconds)), [SshText.Port("Gi1", null, 6, 1_000_000_000, null, true, "up", bytes, bytes)], new(12, 1, 2, 40)));

    [Fact]
    public void Readings_are_kept_and_give_traffic()
    {
        var d = Device();
        Assert.Empty(NetworkDeviceMonitor.Store(d, Plain(), true, At, ssh: Outcome(1_000_000)));
        Assert.Equal((true, null), (d.Online, d.Problem));
        var data = NetworkDeviceData.Parse(d.DataJson)!;
        Assert.Equal(("sw1", "Beispiel 24G", "Version 1", 12d), (data.System!.Name, data.Ssh!.Model, data.Ssh.Version, data.Load!.Cpu));
        var rate = Assert.Single(NetworkDeviceMonitor.Store(d, Plain(), true, At.AddSeconds(100), ssh: Outcome(2_000_000, 100)));
        Assert.Equal(80_000, rate.In);
    }

    [Fact]
    public void Problems_are_named_and_old_values_stay()
    {
        var d = Device();
        NetworkDeviceMonitor.Store(d, Plain(), true, At, ssh: Outcome(1));
        var json = d.DataJson;
        // Falsches Kennwort: Das Gerät ist da, nur lesen geht nicht.
        NetworkDeviceMonitor.Store(d, Plain(), true, At.AddMinutes(15), ssh: new(new(SshStates.Login, "Benutzer oder Kennwort stimmt nicht.", null, HostKey, null, [])));
        Assert.Equal((true, "SSH: Benutzer oder Kennwort stimmt nicht.", json), (d.Online, d.Problem, d.DataJson));
        // Das überwachende Gerät konnte nicht fragen, das sagt nichts über dieses.
        NetworkDeviceMonitor.Store(d, Plain(), true, At.AddMinutes(30), ssh: new(new(SshStates.Monitor, "offline", null, null, null, [])));
        Assert.True(d.Online);
        for (var i = 3; i < 5; i++) NetworkDeviceMonitor.Store(d, Plain(), true, At.AddMinutes(15 * i), ssh: new(new(SshStates.Unreachable, "Das Gerät ist über SSH nicht erreichbar.", null, null, null, [])));
        Assert.False(d.Online);
    }

    [Fact]
    public void A_device_with_only_ssh_is_read_even_while_offline()
    {
        var d = Device();
        Assert.True(NetworkDeviceMonitor.IsDue(d, At));
        (d.Online, d.RefreshedUtc) = (false, At.AddMinutes(-15));
        Assert.True(NetworkDeviceMonitor.IsDue(d, At));
        d.RefreshedUtc = At.AddMinutes(-5);
        Assert.False(NetworkDeviceMonitor.IsDue(d, At));
        // Mit Ping fragt Bastion erst wieder, wenn es antwortet.
        (d.Ping, d.RefreshedUtc) = (true, At.AddMinutes(-15));
        Assert.False(NetworkDeviceMonitor.IsDue(d, At));
        d.Online = true;
        Assert.True(NetworkDeviceMonitor.IsDue(d, At));
    }

    [Theory]
    [InlineData(8L << 30, "8 GB")]
    [InlineData(11L << 39, "5,5 TB")]
    public void Large_volumes_are_shown_in_terabytes(long bytes, string shown) => Assert.Equal(shown, NetworkDeviceFormat.Bytes(bytes));

    // ---------- Dateien und Demo ----------

    [Fact]
    public void Files_are_only_taken_when_nothing_is_missing()
    {
        var files = new SshFiles(TimeProvider.System);
        var put = files.Put(Guid.NewGuid(), "backup.bin", [1, 2, 3]);
        Assert.Equal((SshSteps.Put, "039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81"), (put.Kind, put.Sha256));
        var get = files.Get(Guid.NewGuid(), "backup.bin");
        Assert.NotNull(get.File);
        Assert.Null(files.Take(get, new("", Sha256: put.Sha256)));
        Assert.Throws<ArgumentException>(() => files.Put(Guid.NewGuid(), "x", new byte[SshSteps.MaxFile + 1]));
    }

    [Fact]
    public void Demo_nas_answers_like_a_real_one()
    {
        var order = new SshOrder("10.22.10.8", new(22, "bastion", DemoSsh.Secrets.SshPassword), new UnixSystem().Steps);
        var answer = DemoNetworkDevices.Answer(order, At);
        Assert.Equal(SshStates.Ok, answer.State);
        Assert.Matches(@"^[a-z0-9@.-]{3,64} SHA256:[A-Za-z0-9+/]{43}$", answer.HostKey);
        var r = new UnixSystem().Read(answer.Results, At)!;
        Assert.Equal(("nas-kanzlei", "Beispiel NAS 4-Bay", 3), (r.System.Name, r.Facts.Model, r.Interfaces!.Count));
        Assert.True(r.Load is { Cpu: > 0, MemoryTotal: > 0, Temperature: > 0, Volumes.Count: 2, Parts.Count: 4 });
        Assert.Equal(SshStates.Login, DemoNetworkDevices.Answer(order with { Access = order.Access with { Password = "falsch" } }, At).State);
        Assert.Equal(SshStates.HostKey, DemoNetworkDevices.Answer(order with { Access = order.Access with { HostKey = HostKey } }, At).State);
        Assert.Equal(SshStates.Unreachable, DemoNetworkDevices.Answer(order with { Host = "10.22.10.2" }, At).State);
    }
}
