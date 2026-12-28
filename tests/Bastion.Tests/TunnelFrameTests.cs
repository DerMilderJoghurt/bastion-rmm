using Bastion.Server.Remote;

namespace Bastion.Tests;

public class TunnelFrameTests
{
    [Theory]
    [InlineData("if (window.top !== window.self) hide();", "if (window.__bastionTop !== window.self) hide();")]
    [InlineData("window.self===window.top", "window.self===window.__bastionTop")]
    [InlineData("window['top'].location", "window.__bastionTop.location")]
    [InlineData("window.parent.top.x", "window.__bastionTop.x")]
    [InlineData("$window.top.location.href", "$window.__bastionTop.location.href")]
    [InlineData("if(top!=self)top.location=self.location;", "if(window.__bastionTop!=self)window.__bastionTop.location=self.location;")]
    [InlineData("self!==top&&a()", "self!==window.__bastionTop&&a()")]
    [InlineData("a=self==top?1:2", "a=self==window.__bastionTop?1:2")]
    [InlineData("parent.top.location.href='/x'", "window.__bastionTop.location.href='/x'")]
    [InlineData("self.top.location='/login'", "window.__bastionTop.location='/login'")]
    [InlineData("e.top!==e.self", "e.__bastionTop!==e.self")]
    [InlineData("e.self!==e.top", "e.self!==e.__bastionTop")]
    [InlineData("return t!==t.top", "return t!==t.__bastionTop")]
    [InlineData("return t.top===t}", "return t.__bastionTop===t}")]
    [InlineData("""<a onclick="top.location='/x'">""", """<a onclick="window.__bastionTop.location='/x'">""")]
    public void PagesDoNotSeeTheFrame(string script, string expected) => Assert.Equal(expected, TunnelFrame.Rewrite(script));

    [Theory]
    [InlineData("var top = el.offset().top; if (top === self.y) {}")]
    [InlineData("a={top:1,left:2};b.top=a.top;self.top=5;x=self.top+1")]
    [InlineData("e.top===e.bottom||e.top!==t.top")]
    [InlineData("e.top===e.self.y")]
    [InlineData("el.style.top='1px';$('.top')")]
    [InlineData(".margin-top .top{top:0}")]
    [InlineData("a.stop.location;desktop.window;window.topBar;window.stop()")]
    [InlineData("rect.top.location")]
    [InlineData("if(this.top!==self.top)y()")]
    public void OwnPropertiesNamedTopStay(string script) => Assert.Equal(script, TunnelFrame.Rewrite(script));

    [Theory]
    [InlineData("script", "text/plain", true)]
    [InlineData("script", null, true)]
    [InlineData("empty", "application/javascript; charset=utf-8", true)]
    [InlineData("", "text/javascript", true)]
    [InlineData("empty", "application/json", false)]
    [InlineData("worker", "text/javascript", false)]
    [InlineData("image", "image/png", false)]
    public void RecognizesScripts(string dest, string? type, bool script) => Assert.Equal(script, TunnelFrame.IsScript(dest, type));

    [Fact]
    public void LongScriptsAreFast()
    {
        var text = string.Concat(Enumerable.Repeat("aB3$x.y_9top", 300_000)) + ";window.top";
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.EndsWith(";window.__bastionTop", TunnelFrame.Rewrite(text), StringComparison.Ordinal);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), started.Elapsed.ToString());
    }

    [Fact]
    public void InlineScriptsOfAPageAreIncluded()
    {
        var tunnel = new TunnelSession { Token = "tok", RelaySessionId = Guid.NewGuid(), AgentId = Guid.NewGuid(), UserName = "test", DeviceName = "pc", Target = new Uri("http://192.0.2.10") };
        var html = TunnelProxy.RewriteHtml("<head></head><script>if(top!=self)document.write('Rahmen')</script>", tunnel);
        Assert.Contains("<script>if(window.__bastionTop!=self)document.write('Rahmen')</script>", html);
        Assert.Contains("window.top!==window", html); // der Shim selbst muss den echten Rahmen sehen
    }
}
