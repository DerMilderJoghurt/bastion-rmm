using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Bastion.Server.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Bastion.Tests;

/// <summary>Seiten aktualisieren sich unbemerkt im Hintergrund (ab 0.98.0).</summary>
public sealed class FreshRequestTests
{
    [Theory]
    [InlineData("GET", true, true)]
    [InlineData("GET", false, false)]
    [InlineData("POST", true, false)]
    public void Nur_ein_Lesen_mit_der_Kopfzeile_ist_ein_Aktualisieren(string method, bool header, bool expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        if (header) http.Request.Headers[FreshRequests.Header] = "1";
        Assert.Equal(expected, http.Request.IsFresh());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Eine_wartende_Meldung_bleibt_beim_Aktualisieren_liegen(bool fresh)
    {
        var response = new StartingResponse();
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpResponseFeature>(response);
        http.Request.Method = "GET";
        if (fresh) http.Request.Headers[FreshRequests.Header] = "1";
        var store = new Messages { Kept = { ["Message"] = "Gespeichert" } };
        var page = new Page { TempData = new TempDataDictionary(http, store) };
        var action = new ActionContext(http, new(), new());
        new FreshRequests.KeepMessages().OnResultExecuting(new ResultExecutingContext(action, [], new EmptyResult(), page));

        // Die Seite zeigt die Meldung an, damit wäre sie sonst verbraucht.
        Assert.Equal("Gespeichert", page.TempData["Message"]);
        await response.StartAsync();
        page.TempData.Save();
        Assert.Equal(fresh, store.Kept.ContainsKey("Message"));
    }

    /// <summary>Ein Aufruf im Hintergrund ist kein Besuch, sonst rückte ein offen gelassenes Gerät in „Zuletzt verwendet“ immer wieder nach oben.</summary>
    [Fact]
    public void Aktualisieren_zaehlt_nicht_als_Besuch()
    {
        var visits = Directory.EnumerateFiles(Path.Combine(Server, "Pages"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadLines(f).Where(l => l.Contains("RecordVisitAsync(")).Select(l => (File: Path.GetRelativePath(Server, f), Line: l))).ToList();
        Assert.NotEmpty(visits);
        Assert.All(visits, v => Assert.True(v.Line.Contains("IsFresh(Request)"), $"{v.File}: {v.Line.Trim()}"));
    }

    /// <summary>Skripte mit eigener Uhr: Anzeigen, die nur zählen, und Aufträge oder Fenster, die gerade laufen. Alles andere nimmt bastionFresh.every, das stört niemanden.</summary>
    private static readonly string[] OwnClocks =
        ["fresh.js", "admin-passwords.js", "audit.js", "device-search.js", "language-settings.js", "live.js", "opnsense.js", "popup.js", "remote-record.js", "remote.js", "session.js", "virt.js", "worktime.js"];

    [Fact]
    public void Seiten_laden_nicht_mit_eigener_Uhr_nach()
    {
        var wrong = Scripts().Where(s => s.Text.Contains("setInterval(")).Select(s => s.Name).Except(OwnClocks).ToList();
        Assert.True(wrong.Count == 0, "Eigene Uhr statt bastionFresh.every: " + string.Join(", ", wrong));
        Assert.DoesNotContain(Scripts(), s => Regex.IsMatch(s.Text, @"setInterval\([^;]*location\.reload"));
        // McpConsent leitet nur nach der Zustimmung zum verbundenen Programm zurück.
        var pages = Directory.EnumerateFiles(Path.Combine(Server, "Pages"), "*.cshtml", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"setInterval\(|http-equiv=""refresh""") && !f.EndsWith("McpConsent.cshtml")).Select(f => Path.GetRelativePath(Server, f)).ToList();
        Assert.True(pages.Count == 0, "Eigene Uhr in der Seite: " + string.Join(", ", pages));
    }

    [Fact]
    public void Offenes_Menue_haelt_das_Aktualisieren_nicht_auf_und_bleibt_stehen()
    {
        var menu = Scripts().Single(s => s.Name == "menu.js").Text;
        Assert.Contains("'wheel'", menu);
        Assert.Contains("'touchmove'", menu);
    }

    [Fact]
    public void Jede_Seite_laedt_das_Skript()
    {
        var layout = File.ReadAllText(Path.Combine(Server, "Pages", "Shared", "_Layout.cshtml"));
        Assert.Contains("js/fresh.js", layout);
        Assert.Contains("data-build", layout);
        Assert.Contains($"'{FreshRequests.Header}'", Scripts().Single(s => s.Name == "fresh.js").Text);
    }

    private static List<(string Name, string Text)> Scripts() =>
        [.. Directory.EnumerateFiles(Path.Combine(Server, "wwwroot", "js"), "*.js").Select(f => (Path.GetFileName(f), File.ReadAllText(f)))];

    private static string Server => Path.Combine(Root(), "src", "Bastion.Server");
    private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private sealed class Page : PageModel;

    private sealed class Messages : ITempDataProvider
    {
        public Dictionary<string, object> Kept { get; private set; } = [];
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>(Kept);
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) => Kept = new(values);
    }

    /// <summary>Antwort, deren Beginn der Test selbst auslöst.</summary>
    private sealed class StartingResponse : HttpResponseFeature
    {
        private readonly Stack<(Func<object, Task> Call, object State)> _starting = new();
        public override void OnStarting(Func<object, Task> callback, object state) => _starting.Push((callback, state));
        public async Task StartAsync() { while (_starting.TryPop(out var s)) await s.Call(s.State); }
    }
}
