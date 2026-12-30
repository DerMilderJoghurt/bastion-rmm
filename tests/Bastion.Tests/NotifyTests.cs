using System.Net;
using System.Text;
using Bastion.Server.Branding;
using Bastion.Server.Community;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.Notifications;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Benachrichtigungen (ab 0.112.0): Regeln, Ruhezeiten, Standort, Wortlaut und die Kanäle.</summary>
public class NotifyTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 13, 12, 0, 0, TimeSpan.Zero); // ein Mittwoch
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly NotifyTiming Usual = new();
    private static readonly Guid Customer = Guid.NewGuid();

    private static (NotifyRuleEntity Entity, NotifyRule Rule) Rule(string name, NotifyRule rule, int order = 1) => (new() { Id = Guid.NewGuid(), Name = name, Order = order, Enabled = true, SinceUtc = Now.AddDays(-30) }, rule.Channel.Length > 0 || !rule.Send ? rule : rule with { Channel = NotifyChannels.Telegram });
    private static NotifyIncident Offline(string device = "SRV-01", short level = 2, DateTimeOffset? at = null) => new(NotifyEvents.Offline, "alarm:" + device, "offline:" + device, level, "Gerät offline", "", at ?? Now.AddMinutes(-5), true)
        { Device = device, Customer = "Musterfirma", CustomerId = Customer, Site = "Zentrale", RemindFrom = 1, Members = [new(NotifyRule.Server, ["Kasse"])] };
    private static NotifyIncident Check(string sensor, short level = 2) => new(NotifyEvents.Check, "alarm:check", "check:1", level, "Speicher fast voll", "", Now, true) { Check = "Speicher", Sensor = sensor, CustomerId = Customer, Members = [new(NotifyRule.Workstation, [])] };
    private static NotifyNow At(DateTimeOffset? at = null, NotifyTiming? timing = null, DateTimeOffset? quiet = null, Dictionary<Guid, string>? contacts = null) => new(at ?? Now, timing ?? Usual, quiet, contacts ?? []);
    private static List<NotifyDeliveryEntity> Next(NotifyNow now, List<(NotifyRuleEntity, NotifyRule)> rules, List<NotifyIncident> incidents, List<NotifyDeliveryEntity>? open = null, Func<NotifyDeliveryEntity, NotifyOver?>? over = null, Dictionary<(Guid, string), (DateTimeOffset, short)>? last = null)
        => NotifyPlan.Next(now, rules, incidents, open ?? [], last ?? [], over ?? (_ => new(false, false, "")));
    private static NotifyDeliveryEntity Sent(NotifyDeliveryEntity d, DateTimeOffset at, string? reference = null) { (d.State, d.SentUtc, d.Attempts, d.Reference) = (NotifyDeliveryEntity.Sent, at, 1, reference); return d; }

    // ---- Regeln ----

    [Fact]
    public void Alles_Angegebene_muss_passen_bei_Meldungen_und_Checks_reicht_ein_Treffer()
    {
        Assert.True(new NotifyRule().Matches(Offline()));
        Assert.True(new NotifyRule { Events = ["offline"], Sensors = ["storage"] }.Matches(Offline()));
        Assert.True(new NotifyRule { Events = ["offline"], Sensors = ["storage"] }.Matches(Check("storage")));
        Assert.False(new NotifyRule { Events = ["offline"], Sensors = ["storage"] }.Matches(Check("ping")));
        Assert.False(new NotifyRule { Events = ["offline"] }.Matches(Check("storage")));
        Assert.False(new NotifyRule { Customers = [Guid.NewGuid()] }.Matches(Offline()));
        Assert.True(new NotifyRule { Customers = [Customer], Classes = ["server"], DeviceTags = ["kasse"] }.Matches(Offline()));
        Assert.False(new NotifyRule { Classes = ["workstation"] }.Matches(Offline()));
        Assert.False(new NotifyRule { DeviceTags = ["Drucker"] }.Matches(Offline()));
    }

    [Fact]
    public void Einzelne_Skripte_gelten_nur_fuer_den_Check_Skript()
    {
        var (mine, other) = (Guid.NewGuid(), Guid.NewGuid());
        var rule = new NotifyRule { Sensors = ["script", "ping"], Scripts = [mine], Channel = "mail" };
        Assert.True(rule.Matches(Check("script") with { Script = mine }));
        Assert.False(rule.Matches(Check("script") with { Script = other }));
        Assert.False(rule.Matches(Check("script")));
        Assert.True(rule.Matches(Check("ping")));
        Assert.True((rule with { Scripts = [] }).Matches(Check("script") with { Script = other }));
        Assert.NotEqual(rule.Scope(), (rule with { Scripts = [other] }).Scope());
        // Regeln aus der ersten 0.112.0 kennen das Feld nicht.
        Assert.Empty(NotifyRule.Parse("""{"sensors":["script"],"channel":"mail"}""").Scripts);
        Assert.Equal([mine], NotifyRule.Parse(rule.Json()).Scripts);
        // Ohne den Check würde die Regel sonst für alles gelten.
        Assert.Contains("Einzelne Skripte", (rule with { Sensors = [] }).Problem(new()));
    }

    [Theory]
    [InlineData("windows", "Server", null, false, "windows")]
    [InlineData("macos", "Workstation", null, true, "mac")]
    [InlineData("linux", "Server", null, false, "linux-server")]
    [InlineData("linux", null, null, true, "linux-client")]
    [InlineData("linux", "Server", "Server", true, "linux-server")]
    [InlineData("linux", "Server", "Workstation", false, "linux-client")]
    [InlineData("linux", "NAS", null, false, "")]
    [InlineData("freebsd", "Firewall", null, false, "")]
    [InlineData(null, null, null, false, "")]
    public void System_trennt_Linux_Server_und_Client(string? platform, string? type, string? chosen, bool desktop, string system) => Assert.Equal(system, NotifyRule.SystemOf(platform, type, chosen, desktop));

    [Fact]
    public void System_gilt_zusammen_mit_der_Geraeteklasse()
    {
        static NotifyIncident On(string kind, string system) => Offline() with { Members = [new(kind, [], system)] };
        var client = On("server", "linux-client");
        Assert.True(new NotifyRule { Systems = ["mac", "linux-client"] }.Matches(client));
        Assert.False(new NotifyRule { Systems = ["linux-server"] }.Matches(client));
        Assert.True(new NotifyRule { Systems = ["linux-client"], Classes = ["workstation"] }.Matches(client));
        Assert.True(new NotifyRule { Classes = ["server"] }.Matches(client));
        Assert.False(new NotifyRule { Classes = ["workstation"] }.Matches(client));
        Assert.False(new NotifyRule { Systems = ["windows"] }.Matches(On("network", "")));
        Assert.False(new NotifyRule { Systems = ["windows"], Classes = ["workstation"] }.Matches(On("server", "windows")));
        Assert.Contains("Systeme sind", new NotifyRule { Systems = ["amiga"] }.Problem(new()));
    }

    [Fact]
    public void Ab_Zustand_gilt_nur_wo_es_Warnung_und_Kritisch_gibt()
    {
        Assert.False(new NotifyRule { Level = 2 }.Matches(Check("ping", 1)));
        Assert.True(new NotifyRule { Level = 2 }.Matches(Check("ping", 2)));
        Assert.True(new NotifyRule { Level = 2 }.Matches(new(NotifyEvents.Device, "x", "x", 0, "Neues Gerät", "", Now, false) { Members = [new(NotifyRule.Server, [])] }));
    }

    [Fact]
    public void Nichts_senden_stoppt_alles_darunter_Senden_nicht()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new()), Rule("b", new(), 2), Rule("still", new() { Send = false, DeviceTags = ["Kasse"] }, 3), Rule("c", new(), 4)];
        Assert.Equal(["a", "b"], NotifyRule.Walk(rules, Offline()).Select(r => r.Name));
        Assert.Equal(["a", "b", "c"], NotifyRule.Walk(rules, Check("ping")).Select(r => r.Name));
    }

    [Fact]
    public void Standort_schweigt_nur_wenn_alle_seine_Geraete_still_sind()
    {
        var site = new NotifyIncident(NotifyEvents.Site, "site", "site", 2, "Standort nicht erreichbar", "", Now, true) { Members = [new(NotifyRule.Server, ["Kasse"]), new(NotifyRule.Server, [])] };
        var mute = new NotifyRule { Send = false, DeviceTags = ["Kasse"] };
        Assert.False(mute.Matches(site));
        Assert.True(mute.Matches(site with { Members = [new(NotifyRule.Server, ["Kasse"])] }));
        Assert.True(new NotifyRule { Events = ["offline"] }.Matches(site));
    }

    [Fact]
    public void Falsche_Regeln_sagen_warum()
    {
        var on = new NotifySettings { Telegram = true, Mail = true };
        Assert.Null(new NotifyRule { Channel = "telegram" }.Problem(on));
        Assert.Contains("Kanal wählen", new NotifyRule().Problem(on));
        Assert.Contains("noch nicht eingeschaltet", new NotifyRule { Channel = "graph" }.Problem(on));
        Assert.Contains("gibt es nicht", new NotifyRule { Channel = "telegram", Events = ["quatsch"] }.Problem(on));
        Assert.Contains("nur per E-Mail", new NotifyRule { Channel = "telegram", Contact = true }.Problem(on));
        Assert.Contains("Empfänger", new NotifyRule { Channel = "mail", To = "kein postfach" }.Problem(on));
        Assert.Null(new NotifyRule { Send = false }.Problem(on));
        Assert.Equal([], NotifyRule.Parse("""{"events":null,"customers":null,"channel":null,"text":null}""").Events);
        Assert.Equal("", NotifyRule.Parse("kaputt").Channel);
    }

    // ---- Ablauf ----

    [Fact]
    public void Ein_Alarm_meldet_sich_einmal_wird_schlimmer_und_endet_als_Antwort()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new() { To = "-100, -200" })];
        var first = Next(At(), rules, [Offline(level: 1)]);
        Assert.Equal(["-100", "-200"], first.Select(d => d.Recipient));
        Assert.All(first, d => Assert.Equal((NotifyDeliveryEntity.Open, NotifyDeliveryEntity.Waiting), (d.Kind, d.State)));
        Assert.Empty(Next(At(Now.AddMinutes(1)), rules, [Offline(level: 1)], first));

        first.ForEach(d => Sent(d, Now, d.Recipient + "/7"));
        var worse = Next(At(Now.AddMinutes(2)), rules, [Offline()], first);
        Assert.All(worse, d => Assert.Equal((NotifyDeliveryEntity.Worse, (short)2), (d.Kind, d.Level)));
        var end = Next(At(Now.AddMinutes(9)), rules, [], [.. first, .. worse.Select(d => Sent(d, Now.AddMinutes(3), d.Recipient + "/8"))]);
        Assert.Equal(2, end.Count);
        Assert.All(end, d => Assert.Equal((NotifyDeliveryEntity.End, "Gerät wieder online", d.Recipient + "/8"), (d.Kind, d.Title, d.Reference)));
        Assert.All(first, d => Assert.NotNull(d.ClosedUtc));
    }

    [Fact]
    public void Was_niemand_gelesen_hat_braucht_keine_Entwarnung()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new())];
        var open = Next(At(), rules, [Offline()]);
        Assert.Empty(Next(At(Now.AddSeconds(20)), rules, [], open));
        Assert.Equal(NotifyDeliveryEntity.Dropped, open[0].State);
        // Kunde stillgelegt oder Gerät gelöscht: auch keine.
        var sent = Next(At(), rules, [Offline()]); Sent(sent[0], Now);
        Assert.Empty(Next(At(Now.AddMinutes(1)), rules, [], sent, _ => new(true, false, "")));
        Assert.NotNull(sent[0].ClosedUtc);
    }

    [Fact]
    public void Entwarnung_folgt_der_Regel()
    {
        foreach (var (how, count, reference) in new[] { (NotifyRule.Never, 0, null), (NotifyRule.Fresh, 1, null), (NotifyRule.Reply, 1, "x/1") })
        {
            List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new() { Recovery = how })];
            var open = Next(At(), rules, [Offline()]); Sent(open[0], Now, "x/1");
            var end = Next(At(Now.AddMinutes(5)), rules, [], open);
            Assert.Equal(count, end.Count);
            if (count > 0) Assert.Equal(reference, end[0].Reference);
        }
    }

    [Fact]
    public void Dasselbe_Problem_kommt_nicht_sofort_wieder_ausser_schlimmer()
    {
        var rule = Rule("a", new() { Wait = 30 });
        Dictionary<(Guid, string), (DateTimeOffset, short)> last = new() { [(rule.Entity.Id, "offline:SRV-01")] = (Now.AddMinutes(-10), 1) };
        Assert.Empty(Next(At(), [rule], [Offline(level: 1)], last: last));
        Assert.Single(Next(At(), [rule], [Offline(level: 2)], last: last));
        Assert.Single(Next(At(Now.AddMinutes(25)), [rule], [Offline(level: 1)], last: last));
    }

    [Fact]
    public void Eine_neue_Regel_meldet_nichts_Altes()
    {
        var rule = Rule("a", new()); rule.Entity.SinceUtc = Now;
        Assert.Empty(Next(At(), [rule], [Offline(at: Now.AddHours(-3))]));
        Assert.Single(Next(At(), [rule], [Offline(at: Now.AddSeconds(1))]));
    }

    [Fact]
    public void Erinnerung_nur_bei_offenem_Kritischen_und_im_Abstand()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new())];
        var open = Next(At(), rules, [Offline()]); Sent(open[0], Now);
        Assert.Empty(Next(At(Now.AddHours(3.9)), rules, [Offline()], open));
        var again = Assert.Single(Next(At(Now.AddHours(4)), rules, [Offline()], open));
        Assert.Equal(NotifyDeliveryEntity.Remind, again.Kind);
        Assert.StartsWith("Erinnerung: Gerät offline seit 4 Stunden", again.Title);
        Assert.Empty(Next(At(Now.AddHours(4)), rules, [Offline() with { Handled = true }], open));
        Assert.Empty(Next(At(Now.AddHours(4), Usual with { Remind = false }), rules, [Offline()], open));
        Assert.Empty(Next(At(Now.AddHours(9)), [(rules[0].Item1, rules[0].Item2 with { Remind = 0 })], [Offline()], open));
        // Eine Sicherung erinnert höchstens einmal am Tag.
        Assert.Empty(Next(At(Now.AddHours(9)), rules, [Offline() with { RemindFrom = 24 }], open));
    }

    [Fact]
    public void Wartung_und_Standort_halten_einzelne_Geraete_still()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new() { Events = ["offline"], Classes = ["server"] })];
        Assert.Empty(Next(At(), rules, [Offline() with { Maintained = true }]));
        Assert.Single(Next(At(timing: Usual with { Maintenance = false }), rules, [Offline() with { Maintained = true }]));
        var site = new NotifyIncident(NotifyEvents.Site, "site:1", "site:1", 2, "Standort nicht erreichbar", "", Now, true) { Site = "Zentrale", Members = [new(NotifyRule.Workstation, [])] };
        var told = Assert.Single(Next(At(), rules, [Offline() with { Behind = "site:1" }, Offline("SRV-02") with { Behind = "site:1" }, site]));
        Assert.Equal(NotifyEvents.Site, told.Event);
    }

    [Fact]
    public void Der_Hauptkontakt_geht_vor_sonst_der_Empfaenger_der_Regel()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new() { Channel = "mail", Contact = true, To = "technik@example.de" })];
        Assert.Equal("chef@example.de", Next(At(contacts: new() { [Customer] = "chef@example.de" }), rules, [Offline()])[0].Recipient);
        Assert.Equal("technik@example.de", Next(At(), rules, [Offline()])[0].Recipient);
    }

    // ---- Ruhe und Sammeln ----

    [Fact]
    public void In_der_Ruhezeit_kommt_nur_Kritisches_sofort()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new()), Rule("immer", new() { Quiet = false, To = "9" }, 2)];
        var until = Now.AddHours(8);
        var made = Next(At(quiet: until), rules, [Offline(level: 2), Check("ping", 1)]);
        Assert.Equal([("2", "waiting"), ("2", "waiting"), ("1", "held"), ("1", "waiting")], made.Select(d => (d.Level.ToString(), d.State)));
        Assert.Equal(until, made[2].DueUtc);
        Assert.Empty(NotifyPlan.Due(At(Now.AddHours(7), quiet: until), [made[2]]));
        Assert.True(Assert.Single(NotifyPlan.Due(At(until), [made[2]])).Morning);
        // Wird es nachts kritisch, geht es gleich raus.
        Next(At(Now.AddHours(1), quiet: until), rules, [Offline(level: 2), Check("ping", 2)], made);
        Assert.Equal((NotifyDeliveryEntity.Waiting, (short)2), (made[2].State, made[2].Level));
    }

    [Fact]
    public void Ab_drei_Meldungen_kommt_eine_gemeinsame_Nachricht()
    {
        List<(NotifyRuleEntity, NotifyRule)> rules = [Rule("a", new())];
        var three = Next(At(), rules, [Offline("A"), Offline("B"), Offline("C")]);
        Assert.Empty(NotifyPlan.Due(At(Now.AddSeconds(59)), three));
        Assert.Equal(3, Assert.Single(NotifyPlan.Due(At(Now.AddSeconds(60)), three)).Rows.Count);
        Assert.Equal(2, NotifyPlan.Due(At(Now.AddSeconds(60)), three[..2]).Count);
        Assert.Equal(3, NotifyPlan.Due(At(timing: Usual with { Collect = false }), Next(At(timing: Usual with { Collect = false }), rules, [Offline("A"), Offline("B"), Offline("C")])).Count);
    }

    [Theory]
    [InlineData("2027-01-13T21:30", "2027-01-14T07:00")] // Mittwoch, 22:30 in Berlin
    [InlineData("2027-01-13T04:00", "2027-01-13T07:00")]
    [InlineData("2027-01-13T11:00", null)]
    [InlineData("2027-01-15T21:30", "2027-01-18T07:00")] // Freitagabend bis Montag früh
    [InlineData("2027-01-16T11:00", "2027-01-18T07:00")]
    [InlineData("2027-03-28T00:30", "2027-03-29T07:00")] // Nacht der Zeitumstellung
    public void Ruhezeit_endet_am_naechsten_freien_Morgen(string utc, string? local)
    {
        var until = (Usual with { Quiet = true }).QuietUntil(DateTimeOffset.Parse(utc + "Z", System.Globalization.CultureInfo.InvariantCulture), Berlin);
        Assert.Equal(local, until is { } u ? TimeZoneInfo.ConvertTime(u, Berlin).ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture) : null);
        Assert.Null(Usual.QuietUntil(Now, Berlin));
    }

    [Fact]
    public void Zeiten_haben_Grenzen()
    {
        Assert.Null(Usual.Problem());
        Assert.NotNull((Usual with { QuietDays = [0, 1, 2, 3, 4, 5, 6] }).Problem());
        Assert.NotNull((Usual with { CollectFrom = 1 }).Problem());
        Assert.NotNull((Usual with { SiteFrom = 1 }).Problem());
        Assert.NotNull((Usual with { RemindHours = 0 }).Problem());
    }

    // ---- Standort ----

    [Fact]
    public void Ein_Standort_faellt_als_Ganzes_aus_und_kommt_als_Ganzes_zurueck()
    {
        var site = Guid.NewGuid(); var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList(); var grace = TimeSpan.FromMinutes(2);
        List<NotifyContact> All(params bool[] on) => [.. ids.Select((id, i) => new NotifyContact(id, site, "PC" + i, on[i], true, !on[i], on[i] ? Now : Now.AddMinutes(-1)))];
        Assert.Empty(NotifySite.Next(new Dictionary<Guid, NotifySite>(), All(false, false, true), Usual, Now, grace));
        var soon = NotifySite.Next(new Dictionary<Guid, NotifySite>(), All(false, false, false), Usual, Now, grace);
        Assert.False(soon[site].Sure);
        var sure = NotifySite.Next(soon, All(false, false, false), Usual, Now.AddMinutes(2), grace);
        Assert.True(sure[site].Sure);
        // Das erste ist zurück, die anderen haben noch einen Moment.
        var back = NotifySite.Next(sure, All(true, false, false), Usual, Now.AddMinutes(5), grace);
        Assert.NotNull(back[site].Back);
        Assert.Empty(NotifySite.Next(back, All(true, false, false), Usual, Now.AddMinutes(9), grace));
        Assert.Empty(NotifySite.Next(back, All(true, true, true), Usual, Now.AddMinutes(6), grace));
        Assert.Empty(NotifySite.Next(new Dictionary<Guid, NotifySite>(), All(false, false, false), Usual with { Site = false }, Now, grace));
        // Ein seit Tagen ausgeschalteter PC macht aus einem Ausfall noch keinen Standort.
        var alone = All(false, false, false); alone[1] = alone[1] with { LastSeen = Now.AddDays(-3) }; alone[2] = alone[2] with { LastSeen = Now.AddDays(-4) };
        Assert.Empty(NotifySite.Next(new Dictionary<Guid, NotifySite>(), alone, Usual, Now, grace));
    }

    // ---- Wortlaut ----

    private static NotifyDeliveryEntity Row(string device = "SRV-01", string kind = NotifyDeliveryEntity.Open, short level = 2, string title = "Gerät offline") => new() { Event = NotifyEvents.Offline, Kind = kind, Level = level, Title = title, Device = device, Site = "Zentrale", Customer = "Muster & Söhne", CustomerId = Customer, AtUtc = Now.AddMinutes(-9), CreatedUtc = Now };
    private static Notification Text(NotifyMessage m, string channel = NotifyChannels.Mail, NotifyRule? rule = null, bool english = false)
    {
        var before = Texts.Current;
        try { if (english) Texts.Current = new(new LanguageStore().Find("en")!, DateStyle.German); return NotifyText.Of(m, channel, rule, "https://rmm.example.de/", Now); }
        finally { Texts.Current = before; }
    }

    [Fact]
    public void Eine_Meldung_sagt_was_wo_und_seit_wann()
    {
        var mail = Text(new([Row()], false));
        Assert.Equal("Kritisch: Gerät offline, SRV-01 (Muster & Söhne)", mail.Title);
        Assert.Contains("https://rmm.example.de/customers/" + Customer, mail.Message);
        Assert.StartsWith("🔴 Gerät offline", Text(new([Row()], false), NotifyChannels.Telegram).Title);
        Assert.True(Text(new([Row(kind: NotifyDeliveryEntity.End)], false)).Solved);
    }

    [Fact]
    public void Eigener_Text_fuellt_nur_bekannte_Platzhalter()
    {
        var own = Text(new([Row("PC {Kunde}")], false), rule: new() { Subject = "{Status}: {Gerät}", Text = "{Meldung} bei {Kunde}, {Quatsch}" });
        Assert.Equal("Kritisch: PC {Kunde}", own.Title);
        Assert.Equal("Gerät offline bei Muster & Söhne, {Quatsch}", own.Message);
    }

    [Fact]
    public void Gemeinsame_Nachrichten_zaehlen_richtig_auch_auf_Englisch()
    {
        List<NotifyDeliveryEntity> rows = [Row("A"), Row("B"), Row("C")];
        Assert.Contains("3 Geräte offline bei Muster & Söhne", Text(new(rows, false)).Title);
        Assert.Equal("Critical: 3 devices offline at Muster & Söhne", Text(new(rows, false), english: true).Title);
        rows[0].ClosedUtc = Now;
        Assert.Contains("3 Meldungen aus der Nacht, 2 noch offen", Text(new(rows, true)).Title);
        var english = Text(new(rows, true), english: true);
        Assert.Contains("3 events from the night, 2 still open", english.Title);
        Assert.Contains("Open in Bastion", english.Message);
        foreach (var german in new[] { "Meldung", "Gerät", "wieder", "Öffnen", "offen" }) Assert.DoesNotContain(german, english.Title + english.Message, StringComparison.Ordinal);
        var lots = Text(new([.. Enumerable.Range(0, 60).Select(i => Row("PC" + i))], false));
        Assert.True(lots.Message.Split('\n').Length < 60);
    }

    // ---- Kanäle ----

    private sealed class Net(Func<HttpRequestMessage, string, (int Status, string Body)> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<(string Url, string? Auth, string Body)> Asked { get; } = [];
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Asked.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            Assert.NotNull(request.Content?.Headers.ContentLength);
            var (status, text) = answer(request, body);
            return new((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    private static Notifier With(Net net, Func<Func<string, string>, NotifySettings> make)
    {
        var n = new Notifier(net, new EphemeralDataProtectionProvider(), Microsoft.Extensions.Options.Options.Create(new Bastion.Server.BastionOptions()), new LanguageStore(), new DemoMode(false), new BrandSettings(), TimeProvider.System, NullLogger<Notifier>.Instance);
        typeof(Notifier).GetField("_settings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(n, make(n.Seal));
        return n;
    }
    private static readonly Notification Sample = new("offline", "Gerät offline ß", "SRV-01\nseit 12:00") { Level = 2 };

    [Fact]
    public async Task Microsoft_365_meldet_sich_einmal_an_und_schickt_eine_ganze_Mail()
    {
        var net = new Net((r, _) => r.RequestUri!.Host.StartsWith("login", StringComparison.Ordinal) ? (200, """{"access_token":"abc","expires_in":3600}""") : (202, ""));
        var n = With(net, seal => new() { Graph = true, GraphTenant = "tenant", GraphApp = "app", GraphSecret = seal("geheim+1"), GraphFrom = "bastion@example.de", GraphTo = "a@example.de" });
        var (reference, error) = await n.DeliverAsync(NotifyChannels.Graph, "", Sample, default);
        Assert.Null(error); Assert.EndsWith("@example.de>", reference);
        Assert.Null((await n.DeliverAsync(NotifyChannels.Graph, "b@example.de, c@example.de", Sample with { ReplyTo = "<alt@example.de>" }, default)).Error);
        Assert.Equal(3, net.Asked.Count);
        Assert.Contains("client_secret=geheim%2B1", net.Asked[0].Body);
        Assert.Equal(("https://graph.microsoft.com/v1.0/users/bastion%40example.de/sendMail", "Bearer abc"), (net.Asked[1].Url.Replace("bastion@", "bastion%40"), net.Asked[1].Auth));
        var mime = Encoding.ASCII.GetString(Convert.FromBase64String(net.Asked[2].Body));
        Assert.Contains("b@example.de", mime); Assert.Contains("c@example.de", mime); Assert.Contains("In-Reply-To: <alt@example.de>\r\n", mime);
        Assert.Contains("SRV-01\nseit 12:00", Encoding.UTF8.GetString(Convert.FromBase64String(mime.Split("\r\n\r\n", 2)[1])).ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task Fehler_von_Microsoft_stehen_in_einfachen_Worten_da_und_verraten_nichts()
    {
        var net = new Net((_, _) => (401, """{"error":"invalid_client","error_description":"AADSTS7000222: The provided client secret keys for app 'app' are expired."}"""));
        Assert.Contains("abgelaufen", (await With(net, seal => new() { Graph = true, GraphTenant = "t", GraphApp = "a", GraphSecret = seal("geheim"), GraphFrom = "a@example.de", GraphTo = "a@example.de" }).DeliverAsync("graph", "", Sample, default)).Error);
        Assert.Equal("Microsoft lehnt die Anmeldung ab.", NotifyChannels.SignInProblem("<script>: x"));
        var denied = new Net((r, _) => r.RequestUri!.Host.StartsWith("login", StringComparison.Ordinal) ? (200, """{"access_token":"abc"}""") : (403, ""));
        Assert.Contains("Mail.Send", (await With(denied, seal => new() { Graph = true, GraphTenant = "t", GraphApp = "a", GraphSecret = seal("geheim"), GraphFrom = "a@example.de", GraphTo = "a@example.de" }).DeliverAsync("graph", "", Sample, default)).Error);
    }

    [Fact]
    public async Task Telegram_antwortet_auf_die_erste_Nachricht()
    {
        var net = new Net((_, _) => (200, """{"ok":true,"result":{"message_id":42}}"""));
        var n = With(net, seal => new() { Telegram = true, TelegramToken = seal("1:abc"), TelegramChat = "-100" });
        Assert.Equal("-100/42", (await n.DeliverAsync("telegram", "", Sample, default)).Reference);
        await n.DeliverAsync("telegram", "", Sample with { ReplyTo = "-100/42" }, default);
        Assert.Contains("\"message_id\":42", net.Asked[1].Body);
        await n.DeliverAsync("telegram", "-200", Sample with { ReplyTo = "-100/42" }, default);
        Assert.DoesNotContain("\"message_id\":42", net.Asked[2].Body);
    }

    [Fact]
    public async Task Apprise_bekommt_Art_Tags_und_Anmeldung()
    {
        var net = new Net((_, _) => (200, "{}"));
        var n = With(net, seal => new() { Apprise = true, AppriseUrl = "https://apprise.example.de/", AppriseKey = "bastion", AppriseUser = "u", ApprisePassword = seal("p") });
        Assert.Null((await n.DeliverAsync("apprise", "technik", Sample with { Solved = true }, default)).Error);
        Assert.Equal("https://apprise.example.de/notify/bastion", net.Asked[0].Url);
        Assert.Equal("Basic dTpw", net.Asked[0].Auth);
        Assert.Contains("\"type\":\"success\"", net.Asked[0].Body); Assert.Contains("\"tag\":\"technik\"", net.Asked[0].Body);
        Assert.Contains("Tag", (await With(new((_, _) => (424, "")), _ => new() { Apprise = true, AppriseUrl = "https://a.example", AppriseKey = "x" }).DeliverAsync("apprise", "", Sample, default)).Error);
        Assert.Contains("Schlüssel", (await With(new((_, _) => (204, "")), _ => new() { Apprise = true, AppriseUrl = "https://a.example", AppriseKey = "x" }).DeliverAsync("apprise", "", Sample, default)).Error);
    }

    [Fact]
    public async Task Das_Token_des_Webhooks_geht_nie_an_einen_anderen_Server()
    {
        var net = new Net((_, _) => (200, ""));
        var n = With(net, seal => new() { Webhook = true, WebhookUrl = "https://n8n.example.de/webhook/a", WebhookToken = seal("t") });
        await n.DeliverAsync("webhook", "", Sample, default);
        await n.DeliverAsync("webhook", "https://n8n.example.de/webhook/b", Sample, default);
        await n.DeliverAsync("webhook", "https://n8n.example.de.boese.example/webhook/b", Sample, default);
        await n.DeliverAsync("webhook", "http://n8n.example.de/webhook/b", Sample, default);
        Assert.Equal(["Bearer t", "Bearer t", null, null], net.Asked.Select(a => a.Auth));
        Assert.Equal("Dieser Kanal ist nicht eingeschaltet.", (await n.DeliverAsync("mail", "", Sample, default)).Error);
    }

    [Theory]
    [InlineData("mail", "a@example.de, b@example.de", true)]
    [InlineData("mail", "a@example.de\r\nBcc: x@example.de", false)]
    [InlineData("telegram", "-1001234567890", true)]
    [InlineData("telegram", "@kanal", true)]
    [InlineData("telegram", "quatsch chat", false)]
    [InlineData("webhook", "https://n8n.example.de/x", true)]
    [InlineData("webhook", "file:///etc/passwd", false)]
    [InlineData("apprise", "technik,chef", true)]
    [InlineData("apprise", "a/b", false)]
    [InlineData("brieftaube", "x", false)]
    public void Empfaenger_werden_geprueft(string channel, string to, bool fine) => Assert.Equal(fine, NotifyChannels.Problem(channel, to, true) is null);

    [Fact]
    public void Kopfzeilen_lassen_sich_nicht_einschleusen()
    {
        var mime = NotifyChannels.Mime("a@example.de", "IT\r\nBcc: y@example.de", ["b@example.de"], "Gerät\r\nBcc: x@example.de", "Text", "<1@example.de>", null, Now);
        Assert.DoesNotContain("\nBcc", mime);
        Assert.True(mime.All(c => c < 128));
    }

    // ---- Kategorien der Community ----

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Fact]
    public void Geheime_Adressen_stehen_weder_im_Log_noch_im_Verlauf()
    {
        // Der HttpClient schreibt sonst jede Adresse ins Log, bei Telegram samt Token des Bots.
        foreach (var line in File.ReadLines(Path.Combine(Root(), "src/Bastion.Server/Program.cs")).Where(l => l.Contains("Notifier.HttpClientName") || l.Contains("WorkflowSteps.HttpClientName"))) Assert.EndsWith(".RemoveAllLoggers();", line);
        Assert.Equal("https://hooks.example.com", NotifyChannels.Shown(NotifyChannels.Webhook, "https://hooks.example.com/services/geheim"));
        Assert.Equal("technik@example.com", NotifyChannels.Shown(NotifyChannels.Mail, "technik@example.com"));
    }

    [Fact]
    public void Kategorien_schlagen_vor_und_fragen_nach_wie_im_Community_Repo()
    {
        const string name = "Backup prüfen", about = "Meldet, wenn die letzte Sicherung zu alt ist.", script = "Get-WBSummary";
        var sorts = CommunityCategories.Read("""
            [{"key":"backup","name":"Backup","en":"Backup","aliases":["Datensicherung"],"words":["backup","sicherung","veeam","get-wbsummary"],"count":3},
             {"key":"services","name":"Dienste","en":"Services","aliases":[],"words":["dienst"],"count":1},
             {"key":"meine-sachen","name":"Meine  Sachen"},{"key":"../x","name":"Pfad"},{"key":"boese","name":"<b>x</b>"},{"key":"services","name":"Doppelt"}]
            """);
        Assert.Equal(["backup", "services", "meine-sachen"], sorts.All.Select(c => c.Key));
        Assert.Equal("backup", sorts.Guess(name, about, ["veeam"], script));
        Assert.Equal("backup", sorts.Doubt("services", name, about, ["veeam"], script));
        Assert.Equal("", sorts.Doubt("backup", name, about, ["veeam"], script));
        Assert.Equal("", sorts.Doubt("", name, about, [], script));
        Assert.Equal("", sorts.Doubt("Ganz neu", name, about, [], script));
        Assert.Equal("", sorts.Guess("Shopping Mapping", "", [], ""));
        Assert.Equal(("backup", "services", "meine-sachen", ""), (sorts.Find("Datensicherung"), sorts.Find(" DIENSTE "), sorts.Find("meine sachen"), sorts.Find("Ganz neu")));
        // Vorhandenes gibt den Schlüssel, Neues den aufgeräumten Namen.
        Assert.Equal(("services", "Ganz neu", ""), (sorts.Choose("services "), sorts.Choose(" Ganz   neu "), sorts.Choose(" ")));
        foreach (var bad in new[] { "x", "12", "<script>", "a\u0000b", new string('a', 41), "https://example.com" }) Assert.Throws<ShareException>(() => sorts.Choose(bad));
        Assert.Equal(sorts.Write(), CommunityCategories.Read(sorts.Write()).Write());
        Assert.Empty(CommunityCategories.Read(null).All);
        Assert.Empty(CommunityCategories.Read("kein json").All);
    }

    [Fact]
    public void Eigene_Systeme_und_Namen_von_Kategorien_werden_geprueft()
    {
        Assert.Equal(["windows", "Proxmox VE"], ShareKinds.CleanSystems([" Windows ", "Proxmox  VE", "proxmox ve", "<b>", "x", new string('a', 31)]));
        Assert.Equal(ShareKinds.MaxSystems, ShareKinds.CleanSystems(Enumerable.Range(1, 40).Select(i => $"System {i}")).Count);
        Assert.Empty(ShareKinds.CleanSystems(null));
        Assert.Equal("Büro & Druck", CommunityCategories.CleanName("  Büro  &  Druck "));
        Assert.Null(CommunityCategories.CleanName("a"));
        Assert.Null(CommunityCategories.CleanName("<script>"));
        Assert.Null(CommunityCategories.CleanName(new string('a', 41)));
    }

    [Fact]
    public void Eintraege_ohne_Kategorie_gehen_weiter()
    {
        string Entry(string more) => $$"""{"entries":[{"key":"1/a","id":"{{Guid.NewGuid()}}","kind":"script","name":"X","description":"","vendor":"","systems":[],"tags":[],"author":"a","authorId":1,"version":1,"hash":"{{new string('a', 64)}}","bastion":"0.111.0","news":"","issue":1,"up":0,"works":[],"versions":[],"parts":[]{{more}}}]}""";
        Assert.Equal("", Assert.Single(CommunityLists.Items(Entry(""))).Category);
        Assert.Equal("backup", Assert.Single(CommunityLists.Items(Entry(",\"category\":\"backup\",\"suggested\":\"\""))).Category);
        Assert.Equal("kommt-spaeter", Assert.Single(CommunityLists.Items(Entry(",\"category\":\"kommt-spaeter\""))).Category);
        Assert.Equal("", Assert.Single(CommunityLists.Items(Entry(",\"category\":null"))).Category);
    }

    // ---- Ab 0.113.0: eigener Text, Fehlersuche, Microsoft 365 ----

    private static Notification Mail(NotifySettings own, string channel = NotifyChannels.Mail, string kind = NotifyDeliveryEntity.Open, string site = "Zentrale", NotifyRule? rule = null)
        => NotifyText.Of(new([new NotifyDeliveryEntity { Event = NotifyEvents.Offline, Kind = kind, Level = 2, Title = "Gerät offline", Detail = "Seit dem Morgen.", Device = "PC-1", Site = site, Customer = "Muster GmbH", AtUtc = Now.AddMinutes(-20), ClosedUtc = kind == NotifyDeliveryEntity.End ? Now : null }], false), channel, rule, "", Now, own);

    [Fact]
    public void OwnTextIsOnlyForMail()
    {
        NotifySettings own = new() { TextSubject = "{Gerät} ({Standort})", TextBody = "Hallo,\n{Standort}\n{Meldung}", EndBody = "Wieder da nach {Dauer}" };
        Assert.Equal(("PC-1 (Zentrale)", "Hallo,\nZentrale\nGerät offline"), (Mail(own).Title, Mail(own).Message));
        Assert.Equal(("PC-1", "Hallo,\nGerät offline"), (Mail(own, site: "").Title, Mail(own, site: "").Message));
        Assert.Equal("Wieder da nach 20 Minuten", Mail(own, kind: NotifyDeliveryEntity.End).Message);
        Assert.Equal(Mail(new(), NotifyChannels.Telegram).Message, Mail(own, NotifyChannels.Telegram).Message);
        Assert.Equal("Aus der Regel", Mail(own, rule: new() { Text = "Aus der Regel" }).Message);
    }

    [Fact]
    public void TheStandardTemplateSaysTheSameAsNoTemplate()
    {
        NotifySettings own = new() { TextSubject = NotifyText.MailSubject, TextBody = NotifyText.MailBody };
        Assert.Equal(Mail(new()).Title, Mail(own).Title);
        Assert.Equal(Mail(new()).Message, Mail(own).Message);
    }

    [Theory]
    [InlineData(404, "ErrorInvalidUser", "Postfach"), InlineData(403, "ErrorAccessDenied", "Recht"), InlineData(400, "MailboxNotEnabledForRESTAPI", "Postfach"), InlineData(400, "ErrorInvalidRecipients", "Senden")]
    public void MicrosoftSaysWhereItFailed(int status, string code, string step) => Assert.Equal(step, MailCheck.Graph(status, code, "a@example.de").Step);

    [Fact]
    public void BlockedSignInPointsToTheOtherWay()
    {
        Assert.Contains("bedingter Zugriff", GraphConnect.Problem("invalid_grant", "AADSTS53003: Access has been blocked"));
        Assert.Contains("Globaler Administrator", GraphConnect.Problem("invalid_grant", "AADSTS90094: consent"));
    }

    [Fact]
    public void QuotesCannotLeaveTheExchangeCommand() => Assert.Contains("'o''brien@example.de'", GraphConnect.Limit("app", "", "o'brien@example.de"));

    [Fact]
    public async Task MailCheckNamesTheStep()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            await using var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 da");
            while (await reader.ReadLineAsync() is { } line) await writer.WriteLineAsync(line.StartsWith("RCPT", StringComparison.Ordinal) ? "554 5.7.1 Relay access denied" : "250 ok");
        });
        var steps = await MailCheck.SmtpAsync("127.0.0.1", ((System.Net.IPEndPoint)listener.LocalEndpoint).Port, false, "", "", "a@example.de", ["b@example.org"], default);
        await server;
        Assert.Equal([true, true, true, true, false], steps.Select(s => s.Ok));
        Assert.Contains("leitet an „b@example.org“ nichts weiter", steps[4].Text);
    }
}
