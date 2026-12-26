using System.Net;
using Bastion.Server;
using Bastion.Server.Demo;
using Bastion.Server.Geo;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Zugriffsregeln, Kontosperre, Kennwortregeln, Reverse Proxy und Zeitplan der Länder-Datenbank (ab 0.89.0).</summary>
public class SignInProtectionTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static IPAddress Ip(string text) => IPAddress.Parse(text);

    private static GeoData Geo() => new(null!, null!, null!, null!, TimeProvider.System, NullLogger<GeoData>.Instance);

    /// <summary>Wächter ohne Datenbank: 203.0.113.0/24 ist Deutschland, 198.51.100.0/24 Brasilien, alles andere unbekannt.</summary>
    private static AccessGuard Guard(Clock? clock = null, string option = "on")
        => new(Geo(), Options.Create(new BastionOptions { AccessRules = option }), new DemoMode(false), clock ?? new Clock(), NullLogger<AccessGuard>.Instance)
        {
            Country = ip => ip.ToString() switch { var s when s.StartsWith("203.0.113.") => "DE", var s when s.StartsWith("198.51.100.") => "BR", _ => null },
            Resolve = (host, _) => host == "buero.example.de" ? Task.FromResult(new[] { Ip("198.51.100.9") }) : throw new System.Net.Sockets.SocketException(11001),
        };

    [Theory]
    [InlineData("192.168.1.7", "192.168.1.7")]
    [InlineData("192.168.1.7/24", "192.168.1.0/24")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:DB8::1/64", "2001:db8::/64")]
    [InlineData("Buero.Example.de.", "buero.example.de")]
    [InlineData("0.0.0.0/0", "0.0.0.0/0")]
    public void AccessEntry_UnderstandsAddressesNetsAndHosts(string text, string expected) => Assert.Equal(expected, AccessEntry.Parse(text)?.Text);

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("192.168.1")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/-1")]
    [InlineData("buero.example.de/24")]
    [InlineData("https://example.de")]
    [InlineData("-x.example.de")]
    public void AccessEntry_RejectsEverythingElse(string text) => Assert.Null(AccessEntry.Parse(text));

    [Fact]
    public void AccessEntry_CountsAnIPv6NetAsOneLine()
    {
        Assert.Equal("2001:db8:1:2::/64", AccessEntry.LineOf(Ip("2001:db8:1:2:aaaa::1")).Text);
        Assert.Equal("203.0.113.7", AccessEntry.LineOf(Ip("::ffff:203.0.113.7")).Text);
    }

    [Fact]
    public void CountryRule_AllowsOnlyChosenCountries_ButNeverLocksOutLocalOrUnknown()
    {
        var guard = Guard();
        guard.Use(new AccessRules { CountryMode = AccessRules.Allow, Countries = ["DE"] });
        Assert.Null(guard.Check(Ip("203.0.113.5")));
        Assert.Equal(AccessDenial.Country, guard.Check(Ip("198.51.100.5"))?.Kind);
        Assert.Null(guard.Check(Ip("192.168.1.5")));
        Assert.Null(guard.Check(Ip("127.0.0.1")));
        Assert.Null(guard.Check(Ip("192.0.2.1"))); // kein Land bekannt
        guard.Use(new AccessRules { CountryMode = AccessRules.Block, Countries = ["DE"] });
        Assert.NotNull(guard.Check(Ip("203.0.113.5")));
        Assert.Null(guard.Check(Ip("198.51.100.5")));
    }

    [Fact]
    public async Task AllowList_IsAnException_AndExclusiveOnlyWithItsSwitch()
    {
        var guard = Guard();
        var rules = new AccessRules { CountryMode = AccessRules.Allow, Countries = ["DE"], AllowList = "buero.example.de # Büro\n\n# nur Kommentar\n192.0.2.0/24" };
        guard.Use(rules);
        Assert.NotNull(guard.Check(Ip("198.51.100.9")));
        await guard.ResolveAsync(guard.Entries, default);
        Assert.Null(guard.Check(Ip("198.51.100.9")));
        Assert.Null(guard.Check(Ip("203.0.113.5")));
        guard.Use(rules with { OnlyAllowed = true });
        Assert.Equal(AccessDenial.NotAllowed, guard.Check(Ip("203.0.113.5"))?.Kind);
        Assert.Equal(AccessDenial.NotAllowed, guard.Check(Ip("192.168.1.5"))?.Kind);
        Assert.Null(guard.Check(Ip("192.0.2.77")));
        Assert.Null(guard.Check(Ip("::1")));
    }

    [Theory] // Eine Sperre von Hand geht der Erlaubt-Liste vor, eine automatische nicht.
    [InlineData(true, "203.0.113.5", false)]
    [InlineData(true, "203.0.113.6", true)]
    [InlineData(false, "203.0.113.5", true)]
    [InlineData(false, "198.51.100.7", false)]
    public void BlockList_AndAllowList(bool auto, string address, bool denied)
    {
        var guard = Guard();
        guard.Use(new AccessRules { AllowList = "203.0.113.5" });
        guard.Listed = [new(new() { Address = "203.0.113.0/24", Auto = auto }, AccessEntry.Parse("203.0.113.0/24")!)];
        Assert.Equal(denied ? AccessDenial.Listed : null, guard.Check(Ip(address))?.Kind);
    }

    [Fact]
    public async Task Hostname_KeepsItsLastAddress_WhenDnsFails()
    {
        var clock = new Clock();
        var ok = true;
        var guard = new AccessGuard(Geo(), Options.Create(new BastionOptions()), new DemoMode(false), clock, NullLogger<AccessGuard>.Instance)
        {
            Country = _ => "BR", Resolve = (_, _) => ok ? Task.FromResult(new[] { Ip("198.51.100.9") }) : throw new System.Net.Sockets.SocketException(11001),
        };
        guard.Use(new AccessRules { OnlyAllowed = true, AllowList = "buero.example.de" });
        await guard.ResolveAsync(guard.Entries, default);
        ok = false;
        clock.Now += TimeSpan.FromMinutes(10);
        await guard.ResolveAsync(guard.Entries, default);
        Assert.Null(guard.Check(Ip("198.51.100.9")));
        Assert.NotNull(guard.HostOf("buero.example.de")!.Error);
    }

    [Theory]
    [InlineData("off", true)]
    [InlineData("FALSE", true)]
    [InlineData("on", false)]
    [InlineData("", false)]
    public void EmergencyExit_TurnsTheRulesOff(string option, bool off)
    {
        var guard = Guard(option: option);
        guard.Use(new AccessRules { OnlyAllowed = true, AllowList = "192.0.2.1" });
        Assert.Equal(off, guard.Check(Ip("203.0.113.5")) is null);
    }

    [Theory]
    [InlineData("/api/agent/register", true)]
    [InlineData("/hubs/agent", true)]
    [InlineData("/download/agent/win-x64", true)]
    [InlineData("/healthz", true)]
    [InlineData("/relay/7f/agent", true)]
    [InlineData("/relay/7f/viewer", false)]
    [InlineData("/login", false)]
    [InlineData("/installs", false)]
    [InlineData("/", false)]
    public void Agents_AreNeverBlocked(string path, bool free) => Assert.Equal(free, AccessGuard.IsForDevices(path));

    [Fact]
    public void Failures_BlockTheAddress_WithinTheWindow()
    {
        var clock = new Clock();
        var guard = Guard(clock);
        guard.Use(new AccessRules { Attempts = 3, Window = 10 });
        Assert.Null(guard.Failed(Ip("203.0.113.5")));
        Assert.Null(guard.Failed(Ip("203.0.113.5")));
        clock.Now += TimeSpan.FromMinutes(11);
        Assert.Null(guard.Failed(Ip("203.0.113.5")));
        Assert.Null(guard.Failed(Ip("203.0.113.6")));
        Assert.Null(guard.Failed(Ip("203.0.113.5")));
        Assert.Equal("203.0.113.5", guard.Failed(Ip("203.0.113.5"))?.Text);
        Assert.Null(guard.Failed(Ip("203.0.113.5"))); // zählt von vorn
    }

    [Fact]
    public void Failures_SkipLocalAndAllowedAddresses()
    {
        var guard = Guard();
        guard.Use(new AccessRules { Attempts = 1, AllowList = "203.0.113.5" });
        Assert.Null(guard.Failed(Ip("192.168.1.9")));
        Assert.Null(guard.Failed(Ip("203.0.113.5")));
        Assert.NotNull(guard.Failed(Ip("203.0.113.6")));
        guard.Use(new AccessRules { Attempts = 1, SkipLocal = false });
        Assert.NotNull(guard.Failed(Ip("192.168.1.9")));
        Assert.Null(guard.Failed(Ip("127.0.0.1")));
        guard.Use(new AccessRules { Attempts = 0, SkipLocal = false });
        Assert.Null(guard.Failed(Ip("203.0.113.6")));
    }

    [Fact]
    public void Rules_AreChecked()
    {
        Assert.NotNull(new AccessRules { CountryMode = AccessRules.Allow }.Checked().Error);
        Assert.NotNull(new AccessRules { CountryMode = AccessRules.Allow, Countries = ["ZZ"] }.Checked().Error);
        Assert.NotNull(new AccessRules { AllowList = "quatsch" }.Checked().Error);
        Assert.NotNull(new AccessRules { OnlyAllowed = true, AllowList = "# leer" }.Checked().Error);
        Assert.NotNull(new AccessRules { Window = 0 }.Checked().Error);
        var (rules, error) = new AccessRules { CountryMode = AccessRules.Block, Countries = ["ru", "CN", "cn"], AllowList = "192.168.1.0/24\0 # Büro\r\n" }.Checked();
        Assert.Null(error);
        Assert.Equal(["CN", "RU"], rules!.Countries);
        Assert.DoesNotContain('\0', rules.AllowList);
    }

    // ---- Kennwörter ----
    [Theory]
    [InlineData("kurz", false)]
    [InlineData("langgenugaber", false)]
    [InlineData("Langgenug12!", true)]
    [InlineData("Langgenug1!!", false)]
    public void PasswordDemand_ChecksEveryKind(string password, bool ok)
        => Assert.Equal(ok, new PasswordDemand { MinLength = 12, Upper = 1, Digits = 2, Special = 1 }.Check(password) is null);

    [Fact]
    public void PasswordDemand_RejectsImpossibleRules()
    {
        Assert.NotNull(new PasswordDemand { MinLength = 8, Upper = 5, Lower = 5 }.Error);
        Assert.NotNull(new PasswordDemand { MinLength = 7 }.Error);
        Assert.Null(new PasswordDemand().Error);
        Assert.NotNull(PasswordPolicy.Check("Admin-Kennwort-1", "admin-kennwort-1"));
    }

    // ---- Einbetten und Passkeys ----
    [Theory]
    [InlineData("https://ha.example.de:8123/ http://192.168.1.5", "https://ha.example.de:8123 http://192.168.1.5")]
    [InlineData("https://*.example.de\nhttps://*.example.de", "https://*.example.de")]
    [InlineData("", "")]
    [InlineData("example.de", null)]
    [InlineData("*", null)]
    [InlineData("https://a.example.de; script-src *", null)]
    [InlineData("https://a.example.de/pfad", null)]
    public void Embed_AcceptsOnlyOrigins(string text, string? expected) => Assert.Equal(expected, LoginRules.CheckEmbed(text).Text);

    [Fact]
    public void Frame_AllowsOnlySelfByDefault()
    {
        var rules = new LoginRules();
        var http = new DefaultHttpContext();
        rules.Frame(http);
        Assert.Equal("frame-ancestors 'self'", http.Response.Headers.ContentSecurityPolicy);
        Assert.Equal("SAMEORIGIN", http.Response.Headers.XFrameOptions);
        rules.Current = new(Embed: "https://ha.example.de");
        http = new DefaultHttpContext();
        rules.Frame(http);
        Assert.Equal("frame-ancestors 'self' https://ha.example.de", http.Response.Headers.ContentSecurityPolicy);
        Assert.Equal(0, http.Response.Headers.XFrameOptions.Count);
        http = new DefaultHttpContext();
        http.Request.Path = "/tunnel/x/";
        rules.Frame(http);
        Assert.Equal(0, http.Response.Headers.ContentSecurityPolicy.Count);
    }

    [Theory]
    [InlineData("rmm.example.de", "https://rmm.example.de")]
    [InlineData("https://RMM.example.de:8443/login", "https://rmm.example.de:8443")]
    [InlineData("", "")]
    [InlineData("http://rmm.example.de", null)]
    [InlineData("https://192.168.1.5", null)]
    [InlineData("https://server", null)]
    public void Address_NeedsHttpsAndADomain(string text, string? expected) => Assert.Equal(expected, LoginRules.CheckAddress(text).Text);

    [Theory]
    [InlineData("", "rmm.example.de", "rmm.example.de")]
    [InlineData("https://example.de", "rmm.example.de", "example.de")]
    [InlineData("https://rmm.example.de", "rmm.example.de", "rmm.example.de")]
    [InlineData("https://rmm.example.de", "xrmm.example.de", "xrmm.example.de")]
    [InlineData("https://rmm.example.de", "192.168.1.5", "192.168.1.5")]
    public void PasskeyDomain_IsOnlyOneTheBrowserAccepts(string address, string host, string expected)
        => Assert.Equal(expected, new LoginRules { Current = new(Address: address) }.PasskeyDomain(host));

    // ---- Reverse Proxy ----
    private static async Task<(IPAddress? Seen, bool Untrusted, ProxySettings Settings, HttpContext Http)> ProxyAsync(string own, string peer, string? forwarded, string env = "")
    {
        var settings = new ProxySettings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bastion:TrustedProxies"] = env }).Build(), NullLoggerFactory.Instance);
        settings.Apply(own);
        var app = new ApplicationBuilder(new ServiceCollection().AddSingleton(settings).BuildServiceProvider());
        ProxySettings.Use(app);
        (IPAddress?, bool) seen = default;
        app.Run(http => { seen = (http.Connection.RemoteIpAddress, ProxySettings.IsUntrusted(http)); return Task.CompletedTask; });
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = Ip(peer);
        if (forwarded is not null) http.Request.Headers["X-Forwarded-For"] = forwarded;
        await app.Build()(http);
        return (seen.Item1, seen.Item2, settings, http);
    }

    [Fact]
    public async Task Proxy_IsBelievedOnlyWhenTrusted()
    {
        Assert.Equal((Ip("203.0.113.5"), false), await SeenAsync("192.168.1.1", "192.168.1.1", "203.0.113.5"));
        Assert.Equal((Ip("203.0.113.5"), false), await SeenAsync("", "192.168.1.1", "203.0.113.5", "192.168.1.0/24"));
        Assert.Equal((Ip("192.168.1.2"), true), await SeenAsync("192.168.1.1", "192.168.1.2", "203.0.113.5"));
        Assert.Equal((Ip("192.168.1.2"), false), await SeenAsync("", "192.168.1.2", null));
        static async Task<(IPAddress?, bool)> SeenAsync(string own, string peer, string? forwarded, string env = "") { var r = await ProxyAsync(own, peer, forwarded, env); return (r.Seen, r.Untrusted); }
    }

    [Fact]
    public async Task Proxy_PredictsTheAddressBeforeSaving()
    {
        var (_, _, settings, http) = await ProxyAsync("", "192.168.1.1", "192.0.2.9, 203.0.113.5");
        Assert.Equal(Ip("203.0.113.5"), settings.AddressWith(http, "192.168.1.1"));
        Assert.Equal(Ip("192.168.1.1"), settings.AddressWith(http, ""));
        Assert.Equal(Ip("192.168.1.1"), ProxySettings.PeerOf(http));
    }

    [Theory]
    [InlineData("192.168.1.1\n172.18.0.0/16 # Docker", "192.168.1.1\n172.18.0.0/16")]
    [InlineData("0.0.0.0/0", null)]
    [InlineData("proxy.example.de", null)]
    [InlineData("*", null)]
    public void Proxy_AcceptsOnlyAddressesAndSmallNets(string text, string? expected) => Assert.Equal(expected, ProxySettings.Check(text).Text);

    // ---- Zeitplan ----
    [Fact]
    public void GeoTiming_FindsTheNextTime()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var since = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero); // Samstag, 13 Uhr in Berlin
        Assert.Equal(since.AddHours(6), new GeoTiming().Next(since, berlin));
        Assert.Null(new GeoTiming(Auto: false).Next(since, berlin));
        Assert.Equal(new DateTimeOffset(2026, 12, 27, 3, 0, 0, TimeSpan.Zero), new GeoTiming(At: "04:00").Next(since, berlin));
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 13, 30, 0, TimeSpan.Zero), new GeoTiming(At: "14:30").Next(since, berlin));
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 3, 0, 0, TimeSpan.Zero), new GeoTiming(At: "04:00", Days: 1 << (int)DayOfWeek.Monday).Next(since, berlin));
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 3, 0, 0, TimeSpan.Zero), new GeoTiming(At: "04:00", Days: 1 << (int)DayOfWeek.Saturday).Next(since, berlin));
        // Am 28.03.2027 springt die Uhr von 2 auf 3 Uhr.
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 1, 30, 0, TimeSpan.Zero), new GeoTiming(At: "02:30").Next(new(2027, 3, 27, 12, 0, 0, TimeSpan.Zero), berlin));
        Assert.False(new GeoTiming(At: "04:00", Days: 0).Valid);
        Assert.False(new GeoTiming(At: "25:00").Valid);
        Assert.False(new GeoTiming(Hours: 0).Valid);
    }

    // ---- Benachrichtigungen ----
    [Fact]
    public void Notifications_AreChecked()
    {
        Assert.Null(new NotifySettings().Error());
        Assert.NotNull(new NotifySettings { Webhook = true, WebhookUrl = "file:///etc/passwd" }.Error());
        Assert.NotNull(new NotifySettings { Telegram = true, TelegramToken = "x" }.Error());
        Assert.NotNull(new NotifySettings { Mail = true, MailHost = "smtp.example.de", MailFrom = "bastion@example.de", MailTo = "technik" }.Error());
        Assert.Null(new NotifySettings { Mail = true, MailHost = "smtp.example.de", MailFrom = "bastion@example.de", MailTo = "a@example.de, b@example.de" }.Error());
    }
}
