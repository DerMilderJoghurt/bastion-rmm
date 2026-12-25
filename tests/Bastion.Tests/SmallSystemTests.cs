using System.Text;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Ab 0.82.0: Schwachstellen und Updates auf Alpine, FreeBSD und OPNsense, dazu der Umstieg auf den Go-Agent.</summary>
public class SmallSystemTests
{
    /// <summary>Aufsteigend, gleiche mit „=“. Die Reihenfolge stammt von „pkg version -t“ (OPNsense 26.7) und „apk version -t“ (Alpine 3.22).</summary>
    [Theory]
    [InlineData(VersionOrder.Pkg, "1.0pl1 < 1.0.alpha = 1.0.a < 1.0.b2 = 1.0.beta2 < 1.0.d1 < 1.0.g20240101 < 1.0.p1 < 1.0rc1 = 1.0.r1 = 1.0.rc1 < 1.0.snap2 < 1.0.0 = 1.0 < 1.0_1 < 1.0_2 < 1.0_10 < 1.0.1 < 1.0a < 1.0a1 < 1.0b < 1.0p1 < 1.1 < 1.05 < 1.10 < 2.4.6 < 2.4.62_2 < 8.23.0_1 < 9.99 < 10.0 < 20240101 < 1.0,1 < 1.1.1w,1 < 1.1.1zd,1 < 3.0.14_1,1 < 3.5.10,1 < 9.9p1_1,1 < 10.0.p2,1 < 0.9,2")]
    [InlineData(VersionOrder.Apk, "0.1.09-r0 < 0.1.1-r0 < 1.0_alpha-r0 < 1.0_beta3-r0 < 1.0_pre1-r0 < 1.0_rc1-r0 < 1.0_rc2-r0 < 1.0 < 1.0-r0 < 1.0-r1 < 1.0-r10 < 1.0_git20240101-r0 < 1.0_p1-r0 < 1.0_p1_git20230101-r0 < 1.0a-r0 < 1.0b-r0 < 1.0.0-r0 < 1.0.1-r0 < 1.05-r0 < 1.1-r0 < 1.1.1w-r1 < 1.10-r0 < 2.4.6-r0 < 2.4.62-r0 < 3.5.4-r0 < 9.9_p2-r0 < 10.0_p1-r7 < 20240101-r0")]
    public void Versions_sort_like_the_package_manager(string scheme, string order)
    {
        var all = order.Split(" < ").SelectMany((group, place) => group.Split(" = ").Select(v => (Version: v, Place: place))).ToList();
        Assert.All(all.SelectMany(a => all.Select(b => (a, b))), p =>
            Assert.True(Math.Sign(VersionOrder.Compare(scheme, p.a.Version, p.b.Version)) == Math.Sign(p.a.Place.CompareTo(p.b.Place)), $"{p.a.Version} und {p.b.Version}"));
    }

    [Theory]
    [InlineData("linux", "Alpine Linux v3.22", "alpine:3.22")]
    [InlineData("linux", "Alpine Linux 3.22.1", "alpine:3.22")]
    [InlineData("linux", "Alpine Linux edge", null)]
    [InlineData("linux", "Alpine Linux v3.23_alpha20251016", null)]
    [InlineData("freebsd", "OPNsense 26.7", "freebsd")]
    [InlineData("linux", "OpenWrt 24.10.4", null)]
    public void Every_system_gets_its_list(string platform, string description, string? feed) => Assert.Equal(feed, DistroFeeds.Of(platform, description));

    [Fact]
    public void Alpine_list_names_the_first_fixed_version()
    {
        using var doc = JsonDocument.Parse("""
            {"distroversion":"v3.22","packages":[
              {"pkg":{"name":"curl","secfixes":{"8.14.1-r2":["CVE-2025-10148","CVE-2025-9086 GHSA-xxxx"],"8.9.0-r0":["CVE-2024-6874"],"0":["CVE-2021-22897"]}}},
              {"pkg":{"name":"openssl","secfixes":{"3.5.1-r0":["CVE-2025-4575"],"3.5.4-r0":["CVE-2025-4575 (Nachbesserung)"]}}},
              {"pkg":{"name":"ohne","secfixes":null}}]}
            """);
        var ranges = VulnParsers.Alpine(doc.RootElement).SelectMany(i => i.Ranges).ToList();
        Assert.Equal(4, ranges.Count);
        Assert.Contains(ranges, r => r is { Product: "curl", To: "8.14.1-r2", ToInclusive: false } && r.Cve == CveId.Parse("CVE-2025-9086"));
        Assert.Equal("3.5.4-r0", Assert.Single(ranges, r => r.Product == "openssl").To);
        Assert.DoesNotContain(ranges, r => r.Cve == CveId.Parse("CVE-2021-22897"));
    }

    private const string VuXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE vuxml PUBLIC "-//vuxml.org//DTD VuXML 1.1//EN" "http://www.vuxml.org/dtd/vuxml-1/vuxml-11.dtd">
        <vuxml xmlns="http://www.vuxml.org/apps/vuxml-1">
          <vuln vid="a"><topic>curl -- Beispiel</topic>
            <affects><package><name>curl</name><name>linux-curl</name><range><ge>8.0</ge><lt>8.23.0_1</lt></range><range><eq>7.5</eq></range></package></affects>
            <description><body xmlns="http://www.w3.org/1999/xhtml"><p>Text</p></body></description>
            <references><cvename>CVE-2025-0001</cvename><cvename>CVE-2025-0002</cvename></references></vuln><vuln vid="b"><cancelled/></vuln>
          <vuln vid="c"><topic>FreeBSD -- Kern</topic><affects><system><name>FreeBSD-kernel</name><range><ge>15.1</ge><lt>15.1_2</lt></range></system></affects><references><cvename>CVE-2025-0003</cvename></references></vuln>
          <vuln vid="d"><topic>Ohne Kennung</topic><affects><package><name>x</name><range><lt>1</lt></range></package></affects><references><url>https://example.com</url></references></vuln>
        </vuxml>
        """;

    [Fact]
    public void FreeBsd_list_is_read_with_all_ranges()
    {
        var items = VulnParsers.VuXml(new MemoryStream(Encoding.UTF8.GetBytes(VuXml))).ToList();
        Assert.Equal(["CVE-2025-0001", "CVE-2025-0002", "CVE-2025-0003"], items.Select(i => CveId.Text(i.Cve.Id)));
        Assert.Equal(4, items[0].Ranges.Count);
        Assert.Contains(items[0].Ranges, r => r is { Product: "linux-curl", From: "8.0", FromExclusive: false, To: "8.23.0_1", ToInclusive: false });
        Assert.Contains(items[0].Ranges, r => r is { Product: "curl", From: "7.5", To: "7.5", ToInclusive: true });
        Assert.Equal("curl -- Beispiel", items[0].Cve.Text);
    }

    private static AgentEntity Device(string system, string platform, string description, string version = "") => new()
    {
        Hostname = "FW-01", OsPlatform = platform, OsDescription = description, OsVersion = version, Architecture = "x64", AgentVersion = "0.86.0", SecretHash = [], SmallJson = SmallAgents.Write(new(system, "rc", [], [])),
    };
    private static SoftwareDto Package(string source, string name, string version, string? from = null) => new($"{source}:{name}", name, version, null, null, source, "machine", null, null, null, true, from);

    private static VulnMatcher.Hit? Match(AgentEntity device, SoftwareDto package, IEnumerable<VulnItem> items)
        => VulnMatcher.Match(Assert.Single(VulnMatcher.Targets(device, [package], []), t => t.Kind == "package"),
            items.SelectMany(i => i.Ranges).Select(r => new VulnMatcher.Range(1, r.Cve, r.Vendor, r.Product, r.From, r.FromExclusive, r.To, r.ToInclusive, r.Note, r.Platforms)).ToLookup(r => r.Product), _ => 0);

    [Fact]
    public void Packages_of_the_firewall_are_compared()
    {
        var items = VulnParsers.VuXml(new MemoryStream(Encoding.UTF8.GetBytes(VuXml))).ToList();
        var firewall = Device("opnsense", "freebsd", "OPNsense 26.7", "15.1-RELEASE-p1");
        Assert.Equal(2, Match(firewall, Package("pkg", "curl", "8.21.0"), items)!.Ranges.Count);
        Assert.Null(Match(firewall, Package("pkg", "curl", "8.23.0_1"), items));
        // Den Kern baut die OPNsense selbst, für ihn gilt die Liste nicht. Beim reinen FreeBSD schon.
        Assert.DoesNotContain(VulnMatcher.Targets(firewall, [], []), t => t.Kind == "os");
        Assert.Equal("15.1_1", Assert.Single(VulnMatcher.Targets(Device("freebsd", "freebsd", "FreeBSD 15.1-RELEASE-p1", "15.1-RELEASE-p1"), [], [])).Compare);
    }

    [Fact]
    public void Alpine_compares_by_source_package()
    {
        using var doc = JsonDocument.Parse("""{"packages":[{"pkg":{"name":"openssl","secfixes":{"3.5.4-r0":["CVE-2025-9230"]}}}]}""");
        var hit = Match(Device("alpine", "linux", "Alpine Linux v3.22"), Package("apk", "libcrypto3", "3.5.1-r0", "openssl"), VulnParsers.Alpine(doc.RootElement));
        Assert.Equal(("openssl", "libcrypto3"), (hit!.Target.Name, hit.Target.Packages));
    }

    [Theory]
    [InlineData("synology", "linux", "Debian GNU/Linux 12 (bookworm)", false)]
    [InlineData("openwrt", "linux", "OpenWrt 24.10.4", false)]
    [InlineData("linux", "linux", "Debian GNU/Linux 12 (bookworm)", true)]
    [InlineData("opnsense", "freebsd", "OPNsense 26.7", true)]
    [InlineData("alpine", "linux", "Alpine Linux edge", false)]
    public void Only_systems_with_a_list_are_compared(string system, string platform, string description, bool covered) => Assert.Equal(covered, VulnMatcher.Covers(Device(system, platform, description)));

    /// <summary>Die Firewall aktualisiert sich nur im Ganzen. Von den Schwachstellen aus darf das nie nebenbei passieren.</summary>
    [Fact]
    public void Fixes_never_start_a_firewall_update()
    {
        static VulnFix? Find(string source, string id) => VulnFixes.Find(new VulnProgramEntity { Kind = "package", Name = "curl", Packages = "curl", Match = "curl" }, [new("8.23.0_1", null, null, 2)],
            new AgentHealthDto(null, false, [], [], OsUpdateList: [new UpdateDto(id, "curl", null, null, null, null, "available", null, false, source, "8.21.0", "8.23.0_1")]), "freebsd");
        Assert.Null(Find("opnsense", "opnsense:curl"));
        var fix = Find("pkg", "pkg:curl")!;
        Assert.Equal(("pkg:curl", 2, "pkg:curl"), (fix.Args["ids"], fix.Closes, fix.Package));
        Assert.Empty(Reinstall.Modes("pkg"));
    }

    // ---- Umstieg auf den Go-Agent ----
    [Theory]
    [InlineData("0.84.0", "0.86.0", "linux-x64", null, false, false, AgentSwitchWait.Approval)]
    [InlineData("0.84.0", "0.86.0", "osx-arm64", null, true, false, AgentSwitchWait.None)]
    [InlineData("0.84.0", "0.86.0", "linux-x64", null, false, true, AgentSwitchWait.None)]
    [InlineData("0.84.0", "0.86.0", "linux-x64", AgentSwitch.Go, false, false, AgentSwitchWait.None)]
    [InlineData("0.84.0", "0.86.0", "linux-x64", AgentSwitch.Old, true, true, AgentSwitchWait.Old)]
    [InlineData("0.84.0", "0.85.0", "linux-x64", AgentSwitch.Old, false, false, AgentSwitchWait.None)]
    [InlineData("0.86.0", "0.87.0", "linux-x64", null, false, false, AgentSwitchWait.None)]
    [InlineData("0.84.0", "0.86.0", "win-x64", null, false, false, AgentSwitchWait.None)]
    [InlineData("0.85.0", "0.86.0", "go-freebsd-x64", null, false, false, AgentSwitchWait.None)]
    public void The_first_switch_needs_an_approval(string installed, string target, string rid, string? choice, bool forAll, bool test, AgentSwitchWait expected)
        => Assert.Equal(expected, AgentSwitch.WaitFor(installed, target, rid, choice, forAll, test));
}
