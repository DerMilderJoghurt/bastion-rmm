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

    [Fact]
    public void ListsOnlyOwnOpenTunnelsOfTheDevice()
    {
        var store = new TunnelStore(TimeProvider.System);
        Guid user = Guid.NewGuid(), agent = Guid.NewGuid();
        TunnelSession Open(Guid u, Guid a)
        {
            var t = store.Create(Guid.NewGuid(), a, u, "u", "pc", new Uri("http://192.0.2.1"));
            t.Agent.SetResult(null!);
            return t;
        }
        var mine = Open(user, agent);
        Open(Guid.NewGuid(), agent);
        Open(user, Guid.NewGuid());
        store.Create(Guid.NewGuid(), agent, user, "u", "pc", new Uri("http://192.0.2.1")); // Agent noch nicht verbunden
        Assert.Equal(mine.Token, Assert.Single(store.ForUser(user, agent)).Token);
        store.Close(mine);
        Assert.Empty(store.ForUser(user, agent));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task TooManyRequestsWaitInsteadOfFailing()
    {
        // Synology DSM lädt weit über 32 Dateien auf einmal, mehr nimmt der Agent nicht an.
        Assert.True(TunnelSession.MaxActive < RemoteTunnelProtocol.MaxConcurrent);
        var tunnel = Tunnel();
        var running = new List<uint>();
        for (var i = 0; i < TunnelSession.MaxActive; i++) running.Add((await tunnel.BeginAsync(CancellationToken.None)).Id);
        var next = tunnel.BeginAsync(CancellationToken.None);
        using var gone = new CancellationTokenSource();
        var aborted = tunnel.BeginAsync(gone.Token);
        Assert.False(next.IsCompleted);
        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => aborted);
        tunnel.End(running[0]);
        Assert.DoesNotContain((await next.WaitAsync(TimeSpan.FromSeconds(5))).Id, running);
    }

    [Theory]
    [InlineData("<link rel='stylesheet' href='a.css'>", true)]
    [InlineData("<link href=a.css rel=stylesheet>", true)]
    [InlineData("<link rel=stylesheet crossorigin href=a.css>", false)]
    [InlineData("<link rel=\"icon\" href=\"a.png\">", false)]
    public void StylesheetsAreReadableForScripts(string tag, bool added)
        => Assert.Equal(added, TunnelProxy.RewriteHtml("<head></head>" + tag, Tunnel()).Contains("<link crossorigin=\"use-credentials\""));

    [Theory]
    [InlineData("document", "text/html,*/*;q=0.8", true)]
    [InlineData("iframe", "text/html,*/*;q=0.8", true)]
    [InlineData("style", "text/css,*/*;q=0.1", true)]
    [InlineData("empty", "text/html", false)]
    [InlineData("empty", "*/*", false)]
    [InlineData("", "text/html,application/xhtml+xml", true)]
    [InlineData("", "application/json, text/plain, */*", false)]
    public void DataForScriptsStaysUnchanged(string dest, string accept, bool rewritten) => Assert.Equal(rewritten, TunnelProxy.IsRewritten(dest, accept));

    [Fact]
    public void ScriptsSeeNewCookiesButNotHttpOnly()
    {
        var hidden = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>();
        var cookies = TunnelProxy.ScriptCookies([["Set-Cookie", "lang=de; Path=/"], ["set-cookie", "sid=1; Path=/; httponly"], ["Content-Type", "text/html"]], hidden);
        Assert.Equal(["lang=de; Path=/"], cookies);
        Assert.Equal(["sid"], hidden.Keys);
        var html = TunnelProxy.RewriteHtml("<head></head>", TunnelProxy.View(Tunnel()), "a=1", cookies);
        Assert.Contains("""["lang=de; Path=/"].forEach(jc)""", html);
        Assert.DoesNotContain("__N__", html);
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
        Assert.Contains("""<meta charset="utf-8"><link crossorigin="use-credentials" rel="stylesheet" href="/tunnel/t/a.css" media="all">""", html);
    }

    [Theory]
    [InlineData("Access-Control-Allow-Origin", false)] // WatchGuard Firebox: „same-origin“
    [InlineData("access-control-allow-credentials", false)]
    [InlineData("Content-Security-Policy", false)]
    [InlineData("Content-Type", true)]
    [InlineData("Cache-Control", true)]
    public void OwnCorsHeadersOfTheDeviceAreDropped(string name, bool passed) => Assert.Equal(passed, TunnelProxy.IsPassedOn(name));

    [Theory]
    [InlineData("<script src='/a.js'></script>", true)]
    [InlineData("<script type=module src=/a.js></script>", true)]
    [InlineData("<script crossorigin src='/a.js'></script>", false)]
    [InlineData("<script src='a.js'></script>", false)]
    public void ScriptsReportTheirErrors(string tag, bool added)
        => Assert.Equal(added, TunnelProxy.RewriteHtml("<head></head>" + tag, Tunnel()).Contains("<script crossorigin=\"use-credentials\""));

    [Theory]
    [InlineData("same-origin", "iframe", true)] // das Fenster von Bastion
    [InlineData("cross-site", "document", true)]
    [InlineData("cross-site", "iframe", false)] // Rahmen, den die Seite des Geräts selbst enthält
    [InlineData("cross-site", "frame", false)]
    [InlineData("", "", true)]
    public void PagesStayInTheSandbox(string site, string dest, bool onlyBastion)
    {
        var policy = TunnelProxy.PolicyFor(site, dest);
        Assert.StartsWith("sandbox allow-scripts", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("allow-same-origin", policy);
        Assert.Equal(onlyBastion, policy.EndsWith("; frame-ancestors 'self'", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportsOfThePageAreCleaned()
    {
        Assert.Equal("x is not defined (Zeile 3, https://b.example/tunnel/…/js/a.js)", TunnelProxy.CleanReport("x is not\ndefined (Zeile 3, https://b.example/tunnel/geheim/js/a.js?sid=1)", "geheim"));
        Assert.Equal("nicht geladen: img /a/b.png", TunnelProxy.CleanReport("nicht geladen: img /a/b.png?token=abc", "geheim"));
        Assert.Equal(500, TunnelProxy.CleanReport(new string('x', 900), "geheim").Length);
    }

    [Fact]
    public void ChecksumsWithoutQuotesAreRemoved()
    {
        var html = TunnelProxy.RewriteHtml("<head></head><script src=/a.js integrity=sha384-ab+/c= defer></script>", Tunnel());
        Assert.Contains("src=/tunnel/tok/a.js defer></script>", html);
    }

    [Theory]
    [InlineData("<!-- <head> --><html><head><title>x</title>", "<!-- <head> --><html><head><script>")]
    [InlineData("<!DOCTYPE html><html lang=\"de\"><body>x", "<!DOCTYPE html><html lang=\"de\"><script>")]
    [InlineData("<header>x</header>", "<script>")]
    [InlineData("\uFEFF<!DOCTYPE html><body>x", "\uFEFF<!DOCTYPE html><script>")]
    public void ShimRunsAndKeepsTheDoctypeFirst(string html, string start) => Assert.StartsWith(start, TunnelProxy.RewriteHtml(html, Tunnel()), StringComparison.Ordinal);

    [Fact]
    public void ShimIsValidInXhtml()
    {
        var html = TunnelProxy.RewriteHtml("""<html xmlns="http://www.w3.org/1999/xhtml"><head><title>x</title></head><body/></html>""", TunnelProxy.View(Tunnel()), xhtml: true);
        Assert.Equal("html", System.Xml.Linq.XDocument.Parse(html).Root!.Name.LocalName);
    }

    [Fact]
    public void SandboxPagesGetTheRefererOfTheDevice()
    {
        var view = TunnelProxy.View(Tunnel());
        Assert.Equal("http://192.0.2.10:8080/", TunnelProxy.SandboxReferer(view, null));
        Assert.Equal("http://192.0.2.10:8080/auth/login?a=1", TunnelProxy.SandboxReferer(view, new Uri("http://192.0.2.10:8080/auth/login?a=1#x")));
        // An einen anderen Ursprung geht wie im Browser nur die Adresse ohne Pfad.
        Assert.Equal("http://192.0.2.10:8080/", TunnelProxy.SandboxReferer(TunnelProxy.ForOrigin(view, new Uri("https://www.example.org/")), new Uri("http://192.0.2.10:8080/auth/login?a=1")));
    }

    [Theory]
    [InlineData("cross-site", "text/html", true)]
    [InlineData("same-origin", "text/html", false)]
    [InlineData("none", "text/html", false)]
    [InlineData("", "text/html,*/*;q=0.8", false)]
    [InlineData("", "text/css,*/*;q=0.1", true)]
    public void FirstPageHasNoReferer(string site, string accept, bool followUp) => Assert.Equal(followUp, TunnelProxy.IsFollowUp(site, accept));

    [Theory]
    [InlineData("0; url=/login?a=1", "0; url=/tunnel/tok/login?a=1")]
    [InlineData("5;URL='http://192.0.2.10:8080/x'", "5;URL='/tunnel/tok/x'")]
    [InlineData("30", "30")]
    [InlineData("0; url=weiter.html", "0; url=weiter.html")]
    public void RewritesRefreshHeader(string value, string expected) => Assert.Equal(expected, TunnelProxy.RewriteRefresh(value, TunnelProxy.View(Tunnel())));

    [Theory]
    [InlineData("\n<!DOCTYPE html><html>", true)]
    [InlineData("<html>", true)]
    [InlineData("{\"a\":\"<html>\"}", false)]
    [InlineData("GIF89a", false)]
    [InlineData("", false)]
    public void RecognizesPagesWithoutContentType(string text, bool html) => Assert.Equal(html, TunnelProxy.LooksLikeHtml(System.Text.Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void EveryProblemIsLoggedOnce()
    {
        var tunnel = Tunnel();
        Assert.True(tunnel.IsNewProblem("GET /a 404"));
        Assert.False(tunnel.IsNewProblem("GET /a 404"));
        for (var i = 0; i < 200; i++) tunnel.IsNewProblem("GET /" + i);
        Assert.False(tunnel.IsNewProblem("GET /neu"));
    }
}
