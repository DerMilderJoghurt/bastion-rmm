using System.Net;
using Bastion.Server;

namespace Bastion.Tests;

public class ReverseProxyTests
{
    [Fact]
    public void Parse_SingleIp_AlsoCoversMappedIpv6()
    {
        var networks = ReverseProxy.ParseTrustedProxies("192.168.1.1");
        Assert.Contains(networks, n => n.Contains(IPAddress.Parse("192.168.1.1")));
        Assert.Contains(networks, n => n.Contains(IPAddress.Parse("::ffff:192.168.1.1")));
        Assert.DoesNotContain(networks, n => n.Contains(IPAddress.Parse("192.168.1.2")));
    }

    [Fact]
    public void Parse_ListAndCidr()
    {
        var networks = ReverseProxy.ParseTrustedProxies("10.0.0.0/8, fd00::1");
        Assert.Contains(networks, n => n.Contains(IPAddress.Parse("10.1.2.3")));
        Assert.Contains(networks, n => n.Contains(IPAddress.Parse("fd00::1")));
    }

    [Fact]
    public void Parse_EmptyMeansNoProxy() => Assert.Empty(ReverseProxy.ParseTrustedProxies(""));

    [Fact]
    public void Parse_InvalidThrows()
        => Assert.Throws<InvalidOperationException>(() => ReverseProxy.ParseTrustedProxies("kein-proxy"));
}
