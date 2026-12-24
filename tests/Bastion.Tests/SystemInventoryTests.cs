using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bastion.Agent.Platform.Inventory;
using Bastion.Server.Agents;
using Bastion.Server.Infrastructure;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Reiter „System“: was der Agent aus Dateien und Programmausgaben liest.</summary>
public class SystemInventoryTests
{
    [Fact]
    public void Hosts_without_the_usual_entries()
        => Assert.Equal([new HostEntryDto("192.0.2.10", "nas.example.com nas")], SystemInventory.ParseHosts("127.0.0.1 localhost\n::1 localhost ip6-localhost\nff02::1 ip6-allnodes\n# 192.0.2.9 alt\n192.0.2.10\tnas.example.com nas # Keller\n"));

    [Fact]
    public void Linux_routes_and_sockets()
    {
        var routes = LinuxSystem.ParseRoutes("Iface\tDestination\tGateway\tFlags\tRefCnt\tUse\tMetric\tMask\neth0\t00000000\t010200C0\t0003\t0\t0\t100\t00000000\t0\t0\t0\neth0\t000200C0\t00000000\t0001\t0\t0\t100\t00FFFFFF\t0\t0\t0\n");
        Assert.Equal([new("0.0.0.0/0", "192.0.2.1", "eth0", 100), new RouteDto("192.0.2.0/24", null, "eth0", 100)], routes);
        var v6 = LinuxSystem.ParseRoutes6("20010db8000000000000000000000000 40 00000000000000000000000000000000 00 00000000000000000000000000000000 00000100 00000001 00000000 00000001 eth0\nfe800000000000000000000000000000 40 00000000000000000000000000000000 00 00000000000000000000000000000000 00000100 00000001 00000000 00000001 eth0\n");
        Assert.Equal([new RouteDto("2001:db8::/64", null, "eth0", 256)], v6);
        var sockets = LinuxSystem.ParseSockets("  sl  local_address\n   0: 0100007F:1538 00000000:0000 0A 00000000:00000000 00:00000000 00000000   100        0 4711 1\n   1: 00000000:01BB 00000000:0000 0A 00000000:00000000 00:00000000 00000000   100        0 4712 1\n   2: 0100007F:1539 0100007F:1234 01 00000000:00000000 00:00000000 00000000   100        0 4713 1\n", "TCP").ToList();
        Assert.Equal([("TCP", IPAddress.Loopback, 5432, "4711"), ("TCP", IPAddress.Any, 443, "4712")], sockets);
    }

    [Fact]
    public void Ports_of_one_program_are_one_row()
    {
        var ports = SystemInventory.Ports([SystemInventory.Port("TCP", IPAddress.Any, 443, "caddy"), SystemInventory.Port("TCP", IPAddress.IPv6Any, 443, "caddy"), SystemInventory.Port("TCP", IPAddress.Loopback, 80, "web"),
            SystemInventory.Port("TCP", IPAddress.Parse("::ffff:192.0.2.5"), 80, "web"), SystemInventory.Port("UDP", IPAddress.Any, 51000, "browser")]).ToList();
        Assert.Equal([new("TCP", 80, "127.0.0.1, 192.0.2.5", false, "web"), new OpenPortDto("TCP", 443, "Alle", false, "caddy")], ports);
    }

    [Fact]
    public void Shares_from_samba_nfs_and_mac()
    {
        Assert.Equal([new("Daten", "/srv/daten", "SMB", "Für alle", false), new ShareDto("Intern$", "/srv/intern", "SMB", null, true)],
            LinuxSystem.ParseSamba("[global]\n path = /x\n[homes]\n browseable = no\n[Daten]\n comment = Für alle\n path = /srv/daten\n; alt\n[Intern$]\npath=/srv/intern\n"));
        Assert.Equal([new("/srv/nfs", "/srv/nfs", "NFS", "192.0.2.0/24(rw)", false), new ShareDto("/mein ordner", "/mein ordner", "NFS", "*(ro)", false)], LinuxSystem.ParseExports("# NFS\n/srv/nfs 192.0.2.0/24(rw)\n\"/mein ordner\" *(ro)\n"));
        Assert.Equal([new ShareDto("Bilder", "/Users/Shared/Bilder", "SMB", null, false)], MacSystem.ParseSharing("List of Share Points\nname:\t\tBilder\npath:\t\t/Users/Shared/Bilder\n\tsmb:\t{\n\t\tname:\tBilder\n"));
    }

    [Fact]
    public void Ssh_settings_before_the_first_match()
    {
        var facts = LinuxSystem.Ssh("PermitRootLogin yes\n#PasswordAuthentication no\nMatch User backup\nPasswordAuthentication no\n");
        Assert.Equal(["Mit Kennwort erlaubt", "Erlaubt"], facts.Select(f => f.Value));
        Assert.Equal("Nur mit Schlüssel", LinuxSystem.Ssh("")[0].Value);
    }

    [Fact]
    public void Printers_never_show_credentials()
    {
        var printers = Cups.Parse("printer Buero is idle.  enabled since heute\nprinter Lager disabled since heute -\n", "device for Buero: ipp://anna:geheim@192.0.2.20/ipp/print\ndevice for Lager: usb://Marke/Modell\n", "system default destination: Buero\n");
        Assert.Equal([new("Buero", null, "ipp://192.0.2.20/ipp/print", true, false, "Bereit"), new PrinterDto("Lager", null, "usb://Marke/Modell", false, false, "Angehalten")], printers);
        Assert.Equal("ipp://192.0.2.20", Cups.Clean("ipp://anna:geheim@192.0.2.20"));
    }

    [Fact]
    public void Journal_entries_are_grouped()
    {
        const string Json = """
            {"__REALTIME_TIMESTAMP":"1767000000000000","PRIORITY":"3","SYSLOG_IDENTIFIER":"sshd","MESSAGE":"Fehler bei Vorgang 1234"}
            {"__REALTIME_TIMESTAMP":"1767000100000000","PRIORITY":"3","SYSLOG_IDENTIFIER":"sshd","MESSAGE":"Fehler bei Vorgang 5678"}
            {"__REALTIME_TIMESTAMP":"1767000050000000","PRIORITY":"4","SYSLOG_IDENTIFIER":"kernel","MESSAGE":"Etwas ist heiss"}
            {"__REALTIME_TIMESTAMP":"1767000050000000","PRIORITY":"4","MESSAGE":[1,2,3]}
            """;
        var events = SystemInventory.Group(LinuxSystem.ParseJournal(Json)).ToList();
        Assert.Equal(2, events.Count);
        Assert.Equal((2, "error", "Fehler bei Vorgang 5678"), (events[0].Count, events[0].Level, events[0].Message));
        Assert.Equal(("Kernel", "warning"), (events[1].Log, events[1].Level));
    }

    [Fact]
    public void Certificates_come_without_their_key()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=nas.example.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder(); names.AddDnsName("nas.example.com"); names.AddDnsName("www.example.com"); request.CertificateExtensions.Add(names.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var pem = rsa.ExportPkcs8PrivateKeyPem() + "\n" + cert.ExportCertificatePem() + "\n-----BEGIN CERTIFICATE-----\nkaputt\n-----END CERTIFICATE-----\n";
        var found = Assert.Single(SystemInventory.ParsePem(pem, 5));
        Assert.False(found.HasPrivateKey);
        var dto = SystemInventory.Certificate(found, "/etc/nginx/nas.pem", null);
        Assert.Equal(("nas.example.com", "nas.example.com, www.example.com"), (dto.Subject, dto.Names));
        found.Dispose();
    }

    [Theory, InlineData("default", "0.0.0.0/0"), InlineData("192.0.2", "192.0.2.0/24"), InlineData("10/8", "10.0.0.0/8"), InlineData("198.51.100.0/25", "198.51.100.0/25")]
    public void Mac_shortens_networks(string text, string target) => Assert.Equal(target, MacSystem.Target(text));

    [Fact]
    public void Mac_output()
    {
        Assert.Equal([new("0.0.0.0/0", "192.0.2.1", "en0", null), new RouteDto("192.0.2.0/24", null, "en0", null)],
            MacSystem.ParseRoutes("Routing tables\n\nInternet:\nDestination        Gateway            Flags        Netif Expire\ndefault            192.0.2.1          UGScg          en0\n127                127.0.0.1          UCS            lo0\n192.0.2            link#4             UCS            en0      !\n192.0.2.7          aa:bb:cc:dd:ee:ff  UHLWI          en0\n"));
        Assert.Equal([new("TCP", 22, "Alle", false, "launchd"), new OpenPortDto("TCP", 631, "127.0.0.1", true, "cupsd")], MacSystem.ParseLsof("p1\nclaunchd\nn*:22\np2\nccupsd\nn127.0.0.1:631\nn192.0.2.7:5000->192.0.2.8:80\n", "TCP"));
        Assert.Equal([new DriverDto("Beispiel VPN", "com.example.vpn", "1.2.3", null, "Netzwerk")], MacSystem.ParseExtensions("1 extension(s)\n--- com.apple.system_extension.network_extension\nenabled\tactive\tteamID\tbundleID (version)\tname\t[state]\n*\t*\tTEAM\tcom.example.vpn (1.2.3/45)\tBeispiel VPN\t[activated enabled]\n"));
        Assert.Equal("Safari", MacSystem.Program("Safari-2026-12-24-101530.ips"));
    }

#pragma warning disable CA1416 // reine Textprüfung, braucht kein Windows
    [Theory, InlineData("192.0.2.0/24", true), InlineData("0.0.0.0/0", true), InlineData("192.0.2.255/32", false), InlineData("127.0.0.0/8", false), InlineData("ff00::/8", false), InlineData("fe80::/64", false)]
    public void Windows_routes_without_noise(string target, bool useful) => Assert.Equal(useful, WindowsSystem.IsUseful(target));

    [Theory]
    [InlineData("Daten", 0L, true, false)]
    [InlineData("C$", 2147483648L, true, true)]
    [InlineData("IPC$", 2147483651L, true, true)]
    [InlineData("Empfang", 1L, false, false)]
    public void Windows_shares_without_printers(string name, long type, bool listed, bool hidden)
    {
        var share = WindowsSystem.Share(name, "", null, type);
        Assert.Equal(listed, share is not null);
        if (listed) Assert.Equal(hidden, share!.Hidden);
    }

    /// <summary>Aufbau von SHARE_INFO_2 aus lmshare.h auf 64 Bit.</summary>
    [Fact]
    public void Windows_share_structure()
    {
        Assert.Equal(56, System.Runtime.InteropServices.Marshal.SizeOf<WindowsShares.ShareInfo2>());
        Assert.Equal(40, (int)System.Runtime.InteropServices.Marshal.OffsetOf<WindowsShares.ShareInfo2>("Path"));
    }

    [Fact]
    public void Devices_that_did_not_report_have_a_reason()
    {
        const string Now = "0.79.0";
        Assert.Null(InfraDevices.MissingReason(AgentFeatures.SystemMinVersion, Now, null, has: true, any: true));
        // Den Bereich gibt es dort nicht, z. B. Drucker unter Linux ohne CUPS.
        Assert.Null(InfraDevices.MissingReason(AgentFeatures.SystemMinVersion, Now, null, has: false, any: true));
        Assert.Contains("zu alt", InfraDevices.MissingReason(AgentFeatures.SystemMinVersion, "0.77.0", null, has: false, any: false));
        Assert.Equal("Noch keine Inventarisierung mit dem neuen Agent", InfraDevices.MissingReason(AgentFeatures.SystemMinVersion, Now, null, has: false, any: false));
        Assert.StartsWith("Nicht lesbar: Zugriff verweigert", InfraDevices.MissingReason(AgentFeatures.SystemMinVersion, Now, "Zugriff verweigert", has: false, any: true));
        Assert.EndsWith("Stand davor.", InfraDevices.MissingReason(AgentFeatures.SystemMinVersion, Now, "Zugriff verweigert.", has: true, any: true));
    }

    [Fact]
    public void Errors_of_areas_are_stored_without_null_characters()
    {
        Assert.Null(SnapshotStore.Errors(null));
        Assert.Null(SnapshotStore.Errors(new Dictionary<string, string>()));
        var stored = SnapshotStore.ParseErrors(SnapshotStore.Errors(new Dictionary<string, string> { [AgentActions.SystemShares] = "Zugriff\0 verweigert" + new string('x', 900) }));
        Assert.StartsWith("Zugriff verweigert", stored[AgentActions.SystemShares]);
        Assert.Equal(400, stored[AgentActions.SystemShares].Length);
        Assert.Empty(SnapshotStore.ParseErrors(null));
    }

    [Fact]
    public void Every_area_has_a_title() => Assert.All(AgentActions.SystemKinds, k => Assert.NotNull(AgentActions.SystemTitle(k)));
}
