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
    [InlineData("https://example.org/", "/tunnel/tok/~/https/example.org/")]
    [InlineData("https://www.example.org:8443/a#x", "/tunnel/tok/~/https/www.example.org:8443/a#x")]
    [InlineData("mailto:a@example.org", "mailto:a@example.org")]
    [InlineData("relativ.html", "relativ.html")]
    [InlineData("/tunnel/tok/schon", "/tunnel/tok/schon")]
    public void RewritesLocations(string input, string expected) => Assert.Equal(expected, TunnelProxy.RewriteUrl(input, Tunnel()));

    [Fact]
    public void OtherOriginsStayInTheTunnel()
    {
        var view = TunnelProxy.ForOrigin(TunnelProxy.View(Tunnel()), new Uri("https://www.example.org/"));
        Assert.Equal("/tunnel/tok/~/https/www.example.org", view.Prefix);
        // Pfade ab "/" gehören zum aktuellen Ursprung, das eigentliche Ziel bleibt erreichbar.
        Assert.Equal("/tunnel/tok/~/https/www.example.org/suche", TunnelProxy.RewriteUrl("/suche", view));
        Assert.Equal("/tunnel/tok/start", TunnelProxy.RewriteUrl("http://192.0.2.10:8080/start", view));
        Assert.Equal("https://www.example.org/a?b", TunnelProxy.UnmapPath(view, "/tunnel/tok/~/https/www.example.org/a?b"));
        Assert.Equal("http://192.0.2.10:8080/x", TunnelProxy.UnmapPath(view, "/tunnel/tok/x"));
        Assert.Null(TunnelProxy.UnmapPath(view, "/devices/1"));
        Assert.Equal("a=1; Path=/tunnel/tok/~/https/www.example.org/; SameSite=None; Secure", TunnelProxy.RewriteCookie("a=1", view, true));
        var html = TunnelProxy.RewriteHtml("<head></head><img src=\"https://cdn.example.net/i.png\"><a href=\"/x\">", view);
        Assert.Contains("src=\"/tunnel/tok/~/https/cdn.example.net/i.png\"", html);
        Assert.Contains("href=\"/tunnel/tok/~/https/www.example.org/x\"", html);
    }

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
        Assert.Contains("href=\"/tunnel/tok/~/http/cdn.example.org/x\"", html);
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

    [Fact]
    public void ModulesWithAbsolutePathsStayInTheTunnel()
    {
        // Wie die Anmeldeseite der FRITZ!Box: Module laden weitere Skripte über Pfade ab „/“.
        var view = new TunnelProxy.TunnelView("/tunnel/t", new Uri("http://192.0.2.1/"), "/tunnel/t", new Uri("http://192.0.2.1/"));
        var html = TunnelProxy.RewriteHtml("""<html><head><script type="module" src="/js/a.js"></script></head></html>""", view);
        var map = html.IndexOf("""<script type="importmap">{"imports":{"/":"/tunnel/t/","/tunnel/t/":"/tunnel/t/","http://192.0.2.1/":"/tunnel/t/"}}</script>""", StringComparison.Ordinal);
        Assert.InRange(map, 0, html.IndexOf("""src="/tunnel/t/js/a.js""", StringComparison.Ordinal));
        var other = TunnelProxy.RewriteHtml("<head></head>", TunnelProxy.ForOrigin(view, new Uri("https://nas.example:5001/")));
        Assert.Contains("\"/\":\"/tunnel/t/~/https/nas.example:5001/\"", other);
    }

    [Fact]
    public void PolicyAndChecksumsOfThePageAreRemoved()
    {
        var view = new TunnelProxy.TunnelView("/tunnel/t", new Uri("http://192.0.2.1/"), "/tunnel/t", new Uri("http://192.0.2.1/"));
        var html = TunnelProxy.RewriteHtml("""<head><meta http-equiv="Content-Security-Policy" content="default-src 'self'; img-src > 'none'"><meta charset="utf-8"><link rel="stylesheet" href="/a.css" integrity="sha256-abc=" media="all"></head>""", view);
        Assert.DoesNotContain("default-src", html);
        Assert.DoesNotContain("integrity=", html);
        Assert.Contains("""<meta charset="utf-8"><link rel="stylesheet" href="/tunnel/t/a.css" media="all">""", html);
    }
}
