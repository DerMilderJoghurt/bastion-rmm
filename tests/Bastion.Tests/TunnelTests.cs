using Bastion.Server.Remote;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class TunnelTests
{
    private static TunnelSession Tunnel(string target = "http://192.0.2.10:8080") => new()
    {
        Token = "tok", RelaySessionId = Guid.NewGuid(), AgentId = Guid.NewGuid(), UserName = "test", DeviceName = "pc",
        Target = new Uri(target),
    };

    [Theory]
    [InlineData("192.0.2.10", "http://192.0.2.10/")]
    [InlineData("https://nas.local:5001/web", "https://nas.local:5001/web")]
    [InlineData("ftp://192.0.2.10", null)]
    [InlineData("http://user:pw@192.0.2.10", null)]
    [InlineData("", null)]
    public void NormalizesTargets(string input, string? expected)
        => Assert.Equal(expected, RemoteTunnelProtocol.NormalizeTarget(input)?.ToString());

    [Theory]
    [InlineData("/login", "/tunnel/tok/login")]
    [InlineData("http://192.0.2.10:8080/a?b=1", "/tunnel/tok/a?b=1")]
    [InlineData("//192.0.2.10:8080/x", "/tunnel/tok/x")]
    [InlineData("https://example.org/", "https://example.org/")]
    [InlineData("relativ.html", "relativ.html")]
    [InlineData("/tunnel/tok/schon", "/tunnel/tok/schon")]
    public void RewritesLocations(string input, string expected) => Assert.Equal(expected, TunnelProxy.RewriteUrl(input, Tunnel()));

    [Fact]
    public void CookiesAreScopedToTunnel()
    {
        var c = TunnelProxy.RewriteCookie("sid=1; Path=/; Domain=192.0.2.10; HttpOnly; SameSite=Strict", Tunnel(), secure: true);
        Assert.Equal("sid=1; Path=/tunnel/tok/; HttpOnly; SameSite=None; Secure", c);
        Assert.Equal("a=b; Path=/tunnel/tok/; SameSite=Lax", TunnelProxy.RewriteCookie("a=b", Tunnel(), secure: false));
    }

    [Fact]
    public void BastionCookiesNeverReachTheDevice()
        => Assert.Equal("sid=1; lang=de", TunnelProxy.FilterCookies("bastion.auth=x; sid=1; .AspNetCore.Antiforgery.abc=y; lang=de; bastion.tunnel=t"));

    [Fact]
    public void RewritesHtml()
    {
        var html = TunnelProxy.RewriteHtml("""<html><head><title>x</title></head><body><a href="/a">a</a><img src='/i.png'>""" +
            """<a href="http://192.0.2.10:8080/b">b</a><a href="//cdn.example.org/x">c</a><div style="background:url(/bg.png)"></div></body></html>""", Tunnel());
        Assert.Contains("href=\"/tunnel/tok/a\"", html);
        Assert.Contains("src='/tunnel/tok/i.png'", html);
        Assert.Contains("href=\"/tunnel/tok/b\"", html);
        Assert.DoesNotContain("/tunnel/tok/tunnel/", html);
        Assert.Contains("href=\"//cdn.example.org/x\"", html);
        Assert.Contains("url(/tunnel/tok/bg.png)", html);
        Assert.StartsWith("<html><head><script>", html);
    }

    [Theory]
    [InlineData("text/html; charset=utf-8", "html")]
    [InlineData("text/css", "css")]
    [InlineData("application/javascript", null)]
    [InlineData(null, null)]
    public void RewritesOnlyHtmlAndCss(string? type, string? kind) => Assert.Equal(kind, TunnelProxy.RewriteKind(type));

    [Fact]
    public void TunnelExpiresWhenIdle()
    {
        var time = new ManualTime();
        var store = new TunnelStore(time);
        var t = store.Create(Guid.NewGuid(), Guid.NewGuid(), null, "u", "pc", new Uri("http://192.0.2.1"));
        Assert.NotNull(store.Find(t.Token));
        Assert.Null(store.Find("falsch"));
        time.Now += TunnelStore.IdleTimeout + TimeSpan.FromMinutes(1);
        Assert.Null(store.Find(t.Token));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
