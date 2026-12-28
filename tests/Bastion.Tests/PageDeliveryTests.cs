using System.Reflection;
using Bastion.Server.Data;
using Bastion.Server.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bastion.Tests;

/// <summary>Schnellere Seiten (0.76.2): was gepackt wird, was der Browser behält und was Listen nicht mehr laden.</summary>
public class PageDeliveryTests
{
    private sealed class Versions : IFileVersionProvider
    {
        public string AddFileVersionToPath(PathString requestPathBase, string path) => path == "/js/nav.js" ? path + "?v=abc&l=en-1" : path == "/js/dom.js" ? path + "?v=abc" : path;
    }

    private static HttpContext Get(string path, string query = "", string? site = null)
    {
        var http = new DefaultHttpContext();
        (http.Request.Path, http.Request.QueryString) = (path, new QueryString(query));
        if (site is not null) http.Request.Headers["Sec-Fetch-Site"] = site;
        return http;
    }

    [Theory]
    [InlineData("/js/dom.js", "?v=abc", true)]
    [InlineData("/js/nav.js", "?v=abc&l=en-1", true)]
    [InlineData("/js/dom.js", "?v=alt", false)]
    [InlineData("/js/dom.js", "", false)]
    [InlineData("/js/fremd.js", "?v=abc", false)]
    public void Nur_die_passende_Fassung_bleibt_lange_im_Browser(string path, string query, bool kept)
    {
        var http = Get(path, query);
        PageDelivery.Keep(http, new Versions());
        Assert.Equal(kept ? PageDelivery.Forever : "", http.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData("/customers", "same-origin", true)]
    [InlineData("/customers", "none", true)]
    [InlineData("/customers", "cross-site", false)]
    [InlineData("/customers", "same-site", false)]
    [InlineData("/customers", null, false)]
    [InlineData("/css/site.css", null, true)]
    [InlineData("/js/nav.js", "cross-site", true)]
    [InlineData("/tunnel/abc/index.html", "same-origin", false)]
    [InlineData("/hubs/agent", "same-origin", false)]
    [InlineData("/api/agent/config", "same-origin", false)]
    public void Gepackt_wird_nur_was_Bastion_selbst_anfordert(string path, string? site, bool packed) => Assert.Equal(packed, PageDelivery.Allowed(Get(path, site: site).Request));

    /// <summary>Reiter in einer Zeile gilt ab Werk für alle, auch in der Datenbank.</summary>
    [Fact]
    public void Tabs_are_in_one_row_by_default()
    {
        Assert.True(new UserEntity().OneRowTabs);
        using var db = Context();
        Assert.Equal(true, db.Model.FindEntityType(typeof(UserEntity))!.FindProperty(nameof(UserEntity.OneRowTabs))!.GetDefaultValue());
    }

    private static BastionDbContext Context() => new(new DbContextOptionsBuilder<BastionDbContext>().UseNpgsql("Host=127.0.0.1").Options);

    [Fact]
    public void Listen_laden_kein_Inventar_aber_alles_andere()
    {
        using var db = Context();
        var sql = db.Agents.AsNoTracking().Include(a => a.Site!.Customer).Where(a => a.Hostname != "").WithoutInventory().ToQueryString();
        var columns = db.Model.FindEntityType(typeof(AgentEntity))!.GetProperties().ToList();
        var heavy = columns.Where(p => AgentRows.Inventory.Contains(p.Name)).ToList();
        Assert.Equal(AgentRows.Inventory.Length, heavy.Count);
        foreach (var column in heavy) Assert.DoesNotContain($"a.\"{column.GetColumnName()}\"", sql);
        foreach (var column in columns.Except(heavy)) Assert.Contains($"a.\"{column.GetColumnName()}\"", sql);
        // Der Kunde kommt über Include mit, zum Beispiel für die Regel von RustDesk.
        Assert.Contains($".\"{db.Model.FindEntityType(typeof(CustomerEntity))!.FindProperty(nameof(CustomerEntity.RustDeskJson))!.GetColumnName()}\"", sql);
    }

    /// <summary>Kommt eine Spalte mit Inventar dazu, soll jemand entscheiden, ob Listen sie brauchen.</summary>
    [Fact]
    public void Alle_Json_Spalten_sind_zugeordnet()
    {
        string[] light = ["SessionsJson", "DrivesJson", "NetworkJson", "HealthJson", "AgentInterfaceJson", "BitLockerIssueJson", "RemoteRuleJson", "AgentUpdateJson", "SmallJson", "GuardJson", "UninstallFailureJson", "DefenderRuleJson"];
        var all = typeof(AgentEntity).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Where(n => n.EndsWith("Json", StringComparison.Ordinal));
        Assert.Equal(all.Order(), light.Concat(AgentRows.Inventory).Order());
    }
}
