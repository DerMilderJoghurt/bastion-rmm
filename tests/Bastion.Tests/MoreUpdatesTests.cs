using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Weitere Update-Quellen (Agent ab 0.67.0) und was der Server dazu weiß.</summary>
public class MoreUpdatesTests
{
    // ---------- Mac ----------

    [Fact]
    public void SoftwareUpdateTrenntNeustart()
    {
        var list = MacUpdates.ParseSoftwareUpdate("""
            Software Update Tool

            Finding available software
            Software Update found the following new or updated software:
            * Label: Safari26.2-26.2
            	Title: Safari, Version: 26.2, Size: 170000KiB, Recommended: YES,
            * Label: macOS Tahoe 26.2-25C56
            	Title: macOS Tahoe 26.2, Version: 26.2, Size: 3500000KiB, Recommended: YES, Action: restart,
            """);
        Assert.Equal(2, list.Count);
        Assert.Equal(new MacUpdates.SystemUpdate("Safari26.2-26.2", "Safari", "26.2", false), list[0]);
        Assert.Equal(new MacUpdates.SystemUpdate("macOS Tahoe 26.2-25C56", "macOS Tahoe 26.2", "26.2", true), list[1]);
        Assert.Equal("install", MacUpdates.ToDto(list[0]).Action);
        Assert.Null(MacUpdates.ToDto(list[1]).Action);
        Assert.True(ExtraUpdates.ValidId(MacUpdates.ToDto(list[1]).Id));
        Assert.Empty(MacUpdates.ParseSoftwareUpdate("Software Update Tool\n\nNo new software available.\n"));
    }

    private static readonly byte[] Catalog = Encoding.UTF8.GetBytes("""
        [{"token":"beispiel","version":"2.1,4711","name":["Beispiel"],"deprecated":false,"disabled":false,"artifacts":[{"uninstall":[{"quit":"org.example.app"}]},{"app":["Beispiel.app"]}]},
         {"token":"beispiel@beta","version":"3.0","deprecated":false,"disabled":false,"artifacts":[{"app":["Beispiel.app"]}]},
         {"token":"paket","version":"5.0","deprecated":false,"disabled":false,"artifacts":[{"app":["Paket.app"]},{"pkg":["x.pkg"]}]},
         {"token":"doppelt-a","version":"5.0","deprecated":false,"disabled":false,"artifacts":[{"app":["Doppelt.app"]}]},
         {"token":"doppelt-b","version":"5.0","deprecated":false,"disabled":false,"artifacts":[{"app":["Doppelt.app"]}]},
         {"token":"alt","version":"5.0","deprecated":true,"disabled":false,"artifacts":[{"app":["Alt.app"]}]}]
        """);

    private static MacUpdates.App App(string file, string? id, string version, string build = "1") => new($"/Applications/{file}.app", file, id, version, build, null, false, null);

    [Fact]
    public void KatalogOrdnetNurEindeutigZu()
    {
        var catalog = MacUpdates.ParseCatalog(Catalog).ToLookup(c => c.File, StringComparer.OrdinalIgnoreCase);
        var hit = MacUpdates.Match(App("Beispiel", "org.example.app", "2.0"), catalog)!;
        Assert.Equal(("beispiel", "2.1", true), (hit.Token, hit.Version, hit.Simple));
        Assert.True(MacUpdates.Outdated(App("Beispiel", "org.example.app", "2.0"), hit));
        Assert.False(MacUpdates.Outdated(App("Beispiel", "org.example.app", "2.1"), hit));
        Assert.False(MacUpdates.Outdated(App("Beispiel", "org.example.app", "2.0", "2.1"), hit));
        Assert.Null(MacUpdates.Match(App("Beispiel", "org.example.andere", "2.0"), catalog));
        Assert.Null(MacUpdates.Match(App("Doppelt", "org.example.app", "2.0"), catalog));
        Assert.Null(MacUpdates.Match(App("Alt", "org.example.app", "2.0"), catalog));
        Assert.False(MacUpdates.Match(App("Paket", "org.example.app", "2.0"), catalog)!.Simple);
    }

    [Fact]
    public void AppcastOhneVorabversionenUndZuNeuesMacOs()
    {
        const string xml = """
            <?xml version="1.0"?><rss xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle"><channel>
            <item><sparkle:version>120</sparkle:version><sparkle:shortVersionString>1.2</sparkle:shortVersionString></item>
            <item><enclosure url="https://example.org/a.zip" sparkle:version="130" sparkle:shortVersionString="1.3"/></item>
            <item><sparkle:channel>beta</sparkle:channel><sparkle:version>200</sparkle:version></item>
            <item><sparkle:version>300</sparkle:version><sparkle:minimumSystemVersion>99</sparkle:minimumSystemVersion></item>
            </channel></rss>
            """;
        Assert.Equal(("130", "1.3"), MacUpdates.ParseAppcast(Encoding.UTF8.GetBytes(xml), new Version(15, 0)));
        Assert.ThrowsAny<System.Xml.XmlException>(() => MacUpdates.ParseAppcast("<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><a>&x;</a>"u8.ToArray(), new Version(15, 0)));
    }

    [Fact]
    public void AutoUpdateNurBekannteKennungen()
        => Assert.Equal([("MSau04", "4.80"), ("MSWD2019", "16.104.1"), ("TEAMS21", null)],
            MicrosoftAutoUpdate.Parse("Updates available:\n  Microsoft Word MSWD2019 Version 16.104.1\n  XMSWD2019Y 1.2\nTEAMS21\nMSau04 4.80\n"));

    // ---------- Linux ----------

    [Fact]
    public void SnapUndFlatpak()
    {
        var snaps = UnixPackages.ParseSnaps("Name     Version   Rev   Size   Publisher   Notes\nfirefox  146.0-1   5751  260MB  mozilla**   -\ncore24   20251210  1267  70MB   canonical** base\n");
        Assert.Equal("146.0-1", snaps["firefox"]);
        Assert.Equal(2, snaps.Count);
        Assert.Empty(UnixPackages.ParseSnaps("All snaps up to date.\n"));
        var flatpaks = UnixPackages.ParseFlatpaks("org.example.App\t2.0\tBeispiel\norg.example.Platform\t\t\nLooking for updates…\n");
        Assert.Equal(("2.0", "Beispiel"), flatpaks["org.example.App"]);
        Assert.Equal(("", "org.example.Platform"), flatpaks["org.example.Platform"]);
        Assert.Equal(2, flatpaks.Count);
    }

    [Theory]
    [InlineData("nginx", "registry-1.docker.io", "library/nginx", "latest")]
    [InlineData("grafana/grafana:12.1", "registry-1.docker.io", "grafana/grafana", "12.1")]
    [InlineData("docker.io/library/postgres:16", "registry-1.docker.io", "library/postgres", "16")]
    [InlineData("ghcr.io/example/app:v1", "ghcr.io", "example/app", "v1")]
    [InlineData("localhost:5000/app", "localhost:5000", "app", "latest")]
    public void ImageNamen(string image, string registry, string repository, string tag)
        => Assert.Equal(new DockerImages.Reference(registry, repository, tag), DockerImages.Parse(image));

    [Theory]
    [InlineData("nginx@sha256:abc")]
    [InlineData("sha256:abc")]
    [InlineData("ghcr.io/../x")]
    [InlineData("Gross/Klein")]
    public void ImageNamenOhneVergleich(string image) => Assert.Null(DockerImages.Parse(image));

    [Fact]
    public void TokenNurUeberHttps()
    {
        var ok = AuthenticationHeaderValue.Parse("Bearer realm=\"https://auth.docker.io/token\",service=\"registry.docker.io\",scope=\"x\"");
        Assert.Equal("https://auth.docker.io/token?scope=repository%3Alibrary%2Fnginx%3Apull&service=registry.docker.io", DockerImages.TokenAddress(ok, "library/nginx")!.AbsoluteUri);
        Assert.Null(DockerImages.TokenAddress(AuthenticationHeaderValue.Parse("Bearer realm=\"http://auth.example.org/token\""), "a"));
        Assert.Null(DockerImages.TokenAddress(AuthenticationHeaderValue.Parse("Basic realm=\"x\""), "a"));
        Assert.Null(DockerImages.TokenAddress(null, "a"));
    }

    [Fact]
    public void FirmwareNurAnzeige()
    {
        var row = Assert.Single(LinuxUpdates.ParseFirmware("""{"Devices":[{"Name":"System Firmware","DeviceId":"a1","Version":"1.10","Releases":[{"Version":"1.12"},{"Version":"1.11"}]},{"Name":"Ohne","Releases":[]}]}"""));
        Assert.Equal(("System Firmware", "1.10", "1.12", null), (row.Name, row.Version, row.Available, row.Action));
        Assert.Empty(LinuxUpdates.ParseFirmware("{}"));
    }

    [Theory]
    [InlineData("7f1200000000-7f1200100000 r-xp 00000000 08:01 1234                       /usr/lib/x86_64-linux-gnu/libssl.so.3 (deleted)", "/usr/lib/x86_64-linux-gnu/libssl.so.3")]
    [InlineData("7f1200000000-7f1200100000 r--p 00000000 08:01 1234                       /usr/lib/x86_64-linux-gnu/libssl.so.3 (deleted)", null)]
    [InlineData("7f1200000000-7f1200100000 r-xp 00000000 08:01 1234                       /usr/lib/x86_64-linux-gnu/libssl.so.3", null)]
    [InlineData("7f1200000000-7f1200100000 r-xp 00000000 00:01 1234                       /tmp/x.so (deleted)", null)]
    public void ErsetzteDateien(string line, string? file) => Assert.Equal(file, LinuxUpdates.ReplacedFile(line));

    [Theory]
    [InlineData("0::/system.slice/nginx.service\n", "nginx.service")]
    [InlineData("0::/system.slice/system-postgresql.slice/postgresql@16-main.service", "postgresql@16-main.service")]
    [InlineData("0::/system.slice/docker-abc123.scope", null)]
    [InlineData("0::/lxc/101/ns/system.slice/nginx.service", null)]
    [InlineData("0::/user.slice/user-1000.slice/session-3.scope", null)]
    public void DienstZumProzess(string cgroup, string? unit) => Assert.Equal(unit, LinuxUpdates.UnitOf(cgroup));

    [Fact]
    public void WichtigeDiensteNurPerNeustart()
    {
        Assert.True(LinuxUpdates.NeedsReboot("dbus.service"));
        Assert.True(LinuxUpdates.NeedsReboot("user@1000.service"));
        Assert.False(LinuxUpdates.NeedsReboot("nginx.service"));
    }

    [Theory]
    [InlineData("pve-manager/9.1.2/9d436f37a0ac4172 (running kernel: 6.17.2-1-pve)", "9.1.2")]
    [InlineData("", null)]
    public void ProxmoxVersion(string output, string? version) => Assert.Equal(version, DeviceHealth.ParseProxmoxVersion(output));

    // ---------- Windows ----------

    [Fact]
    public void OfficeKanalAusAdresse()
    {
        Assert.Equal("492350f6-3a01-4f97-b9c0-c7c6ddf67d60", OfficeUpdate.Channel("http://officecdn.microsoft.com/pr/492350F6-3a01-4f97-b9c0-c7c6ddf67d60"));
        Assert.Null(OfficeUpdate.Channel(@"\\server\office"));
        Assert.Null(OfficeUpdate.Channel(null));
    }

#pragma warning disable CA1416 // Reine Auswertung, läuft überall.
    [Fact]
    public void RichtlinienWerdenErkannt()
    {
        Assert.Contains("WSUS", WindowsProducts.Managed("http://wsus.example.org", true, null));
        Assert.Null(WindowsProducts.Managed("http://wsus.example.org", false, null));
        Assert.Contains("Gruppenrichtlinie", WindowsProducts.Managed(null, false, 1));
        Assert.NotNull(WindowsProducts.StoreBlocked(1, null));
        Assert.NotNull(WindowsProducts.StoreBlocked(null, 2));
        Assert.Null(WindowsProducts.StoreBlocked(0, 4));
    }
#pragma warning restore CA1416

    [Theory]
    [InlineData("Dell Inc.", "Latitude 5450", "Dell")]
    [InlineData("HP", "EliteBook 840", "Hp")]
    [InlineData("LENOVO", "21HM ThinkPad", "Lenovo")]
    [InlineData("Dell Inc.", "PowerEdge R650", null)]
    [InlineData("Microsoft Corporation", "Virtual Machine", null)]
    [InlineData("QEMU", "Standard PC", null)]
    public void Hersteller(string maker, string model, string? vendor) => Assert.Equal(vendor, VendorUpdates.Detect(maker, model)?.ToString());

    [Fact]
    public void BerichteDerHersteller()
    {
        VendorUpdates.Found[] dell = [new("BIOS 1.9", null, "1.9.0", true), new("Netzwerktreiber", null, "23.1", false)];
        Assert.Equal(dell, VendorUpdates.ParseDell("<updates><update><name>BIOS 1.9</name><version>1.9.0</version><type>BIOS</type></update><update name=\"Netzwerktreiber\" version=\"23.1\" type=\"Driver\"/></updates>"));
        Assert.Equal([new("System BIOS", "1.1", "1.2", true), new("Audio", "5", "6", false)], VendorUpdates.ParseHp("""
            <HPIA><Recommendations><BIOS><Recommendation><TargetComponent>System BIOS</TargetComponent><TargetVersion>1.1</TargetVersion><ReferenceVersion>1.2</ReferenceVersion></Recommendation></BIOS>
            <Drivers><Recommendation><TargetComponent>Audio</TargetComponent><TargetVersion>5</TargetVersion><ReferenceVersion>6</ReferenceVersion></Recommendation></Drivers>
            <Software><Recommendation><TargetComponent>Nicht dabei</TargetComponent></Recommendation></Software></Recommendations></HPIA>
            """));
        Assert.Equal([new("BIOS Update", null, "1.40", true)], VendorUpdates.ParseLenovo("""[{"title":"BIOS Update","version":"1.40","type":"BIOS"}]""").Item1!);
        Assert.NotNull(VendorUpdates.ParseLenovo("kaputt").Item2);

        var rows = VendorUpdates.Rows(VendorUpdates.Vendor.Dell, ([.. dell], DateTime.UtcNow));
        Assert.Equal(["vendor:bios", "vendor:driver:0", "vendor:driver", "vendor:scan"], rows.Select(r => r.Id == "vendor:driver:1" ? "vendor:driver:0" : r.Id));
        Assert.Equal(["install", null, "install", "scan"], rows.Select(r => r.Action));
        Assert.Equal("scan", Assert.Single(VendorUpdates.Rows(VendorUpdates.Vendor.Hp, null)).Action);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(0, 1, false)]
    [InlineData(255, 128, true)]
    [InlineData(255, 255, false)]
    public void BiosNurAmNetz(byte ac, byte battery, bool mains) => Assert.Equal(mains, VendorUpdates.Mains(ac, battery));

    // ---------- Gemeinsam ----------

    [Theory]
    [InlineData("1.10", "1.9", true)]
    [InlineData("v2.0", "1.9", true)]
    [InlineData("1.2.0", "1.2", false)]
    [InlineData("1.2b3", "1.1", false)]
    [InlineData("2.0", null, false)]
    public void VersionsVergleich(string candidate, string? installed, bool newer) => Assert.Equal(newer, LooseVersion.IsNewer(candidate, installed));

    [Theory]
    [InlineData("https://example.org/feed.xml", true)]
    [InlineData("http://example.org/feed.xml", false)]
    [InlineData("file:///etc/passwd", false)]
    public void NurHttps(string url, bool allowed) => Assert.Equal(allowed, PublicFetch.Allowed(new Uri(url)));

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("2a00:1450::1", true)]
    public void NurOeffentlicheAdressen(string address, bool ok) => Assert.Equal(ok, PublicFetch.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("vendor:bios", true)]
    [InlineData("adopt:firefox", true)]
    [InlineData("service:nginx.service", false)]
    [InlineData("docker:web", false)]
    [InlineData("macos:--all; reboot", false)]
    [InlineData("adopt:--force", false)]
    public void NurErlaubteKennungen(string id, bool ok) => Assert.Equal(ok, ExtraUpdates.ValidId(id));

    // ---------- Server: Office ----------

    private const string Current = "492350f6-3a01-4f97-b9c0-c7c6ddf67d60";
    private const string Releases = """
        [{"channel":"Current","latestVersion":"16.0.20625.20262","officeVersions":[{"cdnBaseUrl":"http://officecdn.microsoft.com/pr/492350F6-3a01-4f97-b9c0-c7c6ddf67d60"}]},
         {"channel":"X","latestVersion":null,"officeVersions":[{"cdnBaseUrl":"http://officecdn.microsoft.com/pr/7ffbc6bf-bc32-4f92-8982-f9dd17fd3114"}]}]
        """;

    private static OfficeVersions Office()
    {
        var office = new OfficeVersions(null!, NullLogger<OfficeVersions>.Instance);
        office.Set(OfficeVersions.Parse(Releases));
        return office;
    }

    private static UpdateStateDto State(OfficeDto? office) => new(null, null, [], [], null, 0, null, null, false, false) { Office = office };

    [Fact]
    public void VeraltetesOfficeIstEinUpdate()
    {
        var state = Office().Apply(State(new OfficeDto("O365BusinessRetail", "16.0.19000.1", Current, "x64")));
        var update = Assert.Single(state.Available);
        Assert.Equal(("office:c2r", "Microsoft 365 (Aktueller Kanal, 64 Bit)", "16.0.20625.20262"), (update.Id, update.Title, update.NewVersion));
        Assert.Equal("office", Assert.Single(state.Apps!).Source);
        Assert.Empty(state.Extras ?? []);
    }

    [Theory]
    [InlineData("16.0.20625.20262", Current, null, "Aktuell")]
    [InlineData("16.0.1.1", Current, "policy", "Gruppenrichtlinie")]
    [InlineData("16.0.1.1", null, null, "eigenen Quelle")]
    [InlineData("16.0.1.1", "7ffbc6bf-bc32-4f92-8982-f9dd17fd3114", null, "nicht bekannt")]
    public void SonstNurHinweis(string version, string? channel, string? blocked, string note)
    {
        var state = Office().Apply(State(new OfficeDto("ProPlus2024Volume", version, channel, "x86", blocked)));
        Assert.Empty(state.Available);
        var row = Assert.Single(state.Extras!);
        Assert.Contains(note, row.Note);
        Assert.StartsWith("Microsoft Office 2024 (", row.Name);
        Assert.Null(row.Action);
    }

    // ---------- Server: Ende der Unterstützung ----------

    private static readonly DateOnly Today = new(2026, 12, 23);

    [Theory]
    [InlineData("Windows 11 Pro", "26200.7171", "info", "12.10.2027")]
    [InlineData("Windows 11 Enterprise", "26200.7171", "info", "10.10.2028")]
    [InlineData("Windows 11 Pro", "26100.1", "bad", "13.10.2026")]
    [InlineData("Windows 11 Pro Education", "26100.1", "bad", "13.10.2026")]
    [InlineData("Windows 11 Education", "26100.1", "info", "12.10.2027")]
    [InlineData("Windows 11 Enterprise LTSC 2024", "26100.1", "ok", "09.10.2029")]
    [InlineData("Windows 11 Pro", "26300.1", "ok", "10.10.2028")]
    [InlineData("Windows 10 Pro", "19045.1", "bad", "14.10.2025")]
    [InlineData("Windows 10 Enterprise LTSC 2021", "19044.1", "warn", "12.01.2027")]
    [InlineData("Windows 10 IoT Enterprise LTSC 2021", "19044.1", "ok", "13.01.2032")]
    [InlineData("Windows Server 2022 Standard", "20348.1", "info", "14.10.2031")]
    [InlineData("Windows Server 2016 Standard", "14393.1", "warn", "12.01.2027")]
    [InlineData("Windows Server 2025 Datacenter", "26100.1", "ok", "14.11.2034")]
    public void WindowsUnterstuetzung(string name, string build, string level, string end)
    {
        var s = OsSupport.For("windows", name, build, null, false, Today)!;
        Assert.Equal(level, s.Level);
        Assert.Contains(end, s.Text);
    }

    [Theory]
    [InlineData("Debian GNU/Linux 12 (bookworm)", "12", null, "info", "Debian 13")]
    [InlineData("Debian GNU/Linux 13 (trixie)", "13", null, "ok", null)]
    [InlineData("Debian GNU/Linux 13 (trixie)", "13", "9.1.2", "ok", null)]
    [InlineData("Debian GNU/Linux 12 (bookworm)", "12", "8.4.1", "bad", "Proxmox VE 9")]
    [InlineData("Ubuntu 24.04.3 LTS", "24.04", null, "info", "Ubuntu 26.04 LTS")]
    [InlineData("Ubuntu 22.04.5 LTS", "22.04", null, "warn", "Ubuntu 26.04 LTS")]
    [InlineData("Ubuntu 26.04 LTS", "26.04", null, "ok", null)]
    [InlineData("Ubuntu 25.10", "25.10", null, "bad", "Ubuntu 26.10")]
    public void LinuxHauptversion(string name, string version, string? proxmox, string level, string? newer)
    {
        var s = OsSupport.For("linux", name, version, proxmox, proxmox is not null, Today)!;
        Assert.Equal((level, newer), (s.Level, s.Newer));
    }

    [Theory]
    [InlineData("Red Hat Enterprise Linux 9.6 (Plow)", "9.6", "Red Hat Enterprise Linux 9", "2032-05-31")]
    [InlineData("AlmaLinux 10.1 (Heliotrope Lion)", "10.1", "AlmaLinux 10", "2035-05-31")]
    [InlineData("Rocky Linux 8.10 (Green Obsidian)", "8.10", "Rocky Linux 8", "2029-05-31")]
    [InlineData("Fedora Linux 44 (Workstation Edition)", "44", "Fedora 44", "2027-06-02")]
    [InlineData("openSUSE Leap 16.0", "16.0", "openSUSE Leap 16.0", "2027-10-31")]
    [InlineData("Linux Mint 22.2", "22.2", "Linux Mint 22", "2029-04-30")]
    public void AndereDistributionen(string name, string version, string expected, string end)
    {
        var s = OsSupport.For("linux", name, version, null, false, Today)!;
        Assert.Equal((expected, DateOnly.Parse(end, System.Globalization.CultureInfo.InvariantCulture), null), (s.Name, s.End, s.Newer));
    }

    [Fact]
    public void UnbekanntesSystemOhneAussage()
    {
        Assert.Null(OsSupport.For("linux", "Fedora Linux 70", "70", null, false, Today));
        Assert.Null(OsSupport.For("linux", "Arch Linux", null, null, false, Today));
        Assert.Null(OsSupport.For("windows", "Windows 11 Pro", "29000.1", null, false, Today));
        Assert.Null(OsSupport.For("macos", "macOS 26", "25A1", null, false, Today));
        Assert.Null(OsSupport.For("linux", "Debian GNU/Linux 12", "12", null, true, Today));
    }

    // ---- Ab 0.68.3 ----
    [Fact]
    public void OfficeGehtAuchBeiLeererEigenerListe()
    {
        Assert.Null(UpdateManager.Refusal("install", null, ids: 1, available: 0));
        Assert.NotNull(UpdateManager.Refusal("install", null, ids: 0, available: 0));
        Assert.Null(UpdateManager.Refusal("scan", null, 0, 0));
        Assert.NotNull(UpdateManager.Refusal("install", "scan", 1, 0));
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static UpdateDto Past(string id, string status, int daysAgo, string? kb = null, string? reason = null) => new(id, "Titel " + id, kb, null, null, null, status, Now.AddDays(-daysAgo), false, Reason: reason);

    [Fact]
    public void FehlgeschlagenNurWasSeitherNichtGeklapptHat()
    {
        var state = new UpdateStateDto(Now, "windows", [new("offen", "Offen", null, null, null, null, "available", null, false), new("winget:Muster.Editor", "Editor", null, null, null, null, "available", null, false, "winget")],
            [Past("offen", "failed", 1, reason: "0x80070643"), Past("offen", "failed", 3), Past("geklappt", "failed", 5), Past("geklappt", "installed", 4),
             Past("signatur-1", "failed", 6, "KB2267602"), Past("signatur-2", "installed", 5, "KB2267602"), Past("wieder", "installed", 9), Past("wieder", "failed", 8, reason: "0x8024ABCD"), Past("alt", "failed", 200)],
            null, 0, null, null, false, true,
            Failures: [new("winget:Muster.Editor", "Editor", "winget", "2.0", Now, "winget meldet 1"), new("adopt:beispiel", "Beispiel", "brewadopt", "2.0", Now.AddDays(-2), "Beispiel ist gerade geöffnet.")]);
        var list = FailedUpdates.List(state, Now);
        Assert.Equal(["winget:Muster.Editor", "offen", "adopt:beispiel", "wieder"], list.Select(f => f.Id));
        Assert.Equal([true, true, false, false], list.Select(f => f.Open));
        Assert.Contains("0x80070643", list[1].Reason);
        Assert.Contains("0x8024ABCD", list[3].Reason);
        // Nochmals angewendet (gespeicherter Stand) bleibt es dabei.
        Assert.Equal(list, FailedUpdates.List(state with { Failures = list }, Now));
    }

    [Fact]
    public void AgentMerktFehlschlaegeBisEsKlappt()
    {
        var file = Path.Combine(Path.GetTempPath(), $"bastion-{Guid.NewGuid():N}.json");
        try
        {
            var store = new UpdateFailures(file);
            store.Record("winget:Muster.Editor", "Editor", "winget", "2.0", null);
            Assert.False(File.Exists(file));
            store.Record("winget:Muster.Editor", "Editor", "winget", "2.0", "erster Fehler");
            store.Record("winget:Muster.Editor", "Editor", "winget", "2.0", new string('x', 900));
            var one = Assert.Single(new UpdateFailures(file).List());
            Assert.True(one.Reason!.Length < 410);
            store = new UpdateFailures(file);
            store.Record("winget:muster.editor", "Editor", "winget", "2.0", null);
            Assert.Empty(new UpdateFailures(file).List());
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("3.7", "3.7.0", true)]
    [InlineData("2.1", "2.0b3", false)]
    [InlineData("2.1", null, false)]
    public void AktuellNurBeiLesbarenVersionen(string newest, string? installed, bool comparable) => Assert.Equal(comparable, LooseVersion.Comparable(newest, installed));

    // Der Agent kürzt Leerzeichen weg. Der Server prüft danach das Recht und muss deshalb dieselben Einträge sehen.
    [Theory]
    [InlineData(null, " takeover:muster/paket", "takeover:muster/paket")]
    [InlineData(" takeover:muster/paket", "sparkle:x", "takeover:muster/paket")]
    [InlineData("sparkle:x,\u00a0takeover:muster/paket ,, ", null, "sparkle:x|takeover:muster/paket")]
    [InlineData("", "sparkle:x", "sparkle:x")]
    [InlineData(" , ", null, "")]
    public void EintraegeWieImAgent(string? ids, string? extra, string expected)
        => Assert.Equal(expected, string.Join('|', Bastion.Server.Pages.Devices.DetailsModel.ExtraItems(ids, extra)));
}
