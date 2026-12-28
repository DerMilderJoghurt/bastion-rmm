using Bastion.Agent.Actions;
using Bastion.Agent.Platform.Inventory;
using Bastion.Sensors;
using Bastion.Server.Certificates;
using Bastion.Server.Checks.Server;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Übersicht der Zertifikate aller Geräte (0.104.0).</summary>
public class CertificateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private const string Hash = "0123456789ABCDEF0123456789ABCDEF01234567";
    private static CertificateDto Cert(double days, string[]? uses = null, string? renew = null, bool ca = false, string hash = Hash, string subject = "shop.example.com", string issuer = "Beispiel CA", double life = 365)
        => new(subject, issuer, Now.AddDays(days - life), Now.AddDays(days), hash, "Eigene Zertifikate", true, null, uses, renew, null, ca);

    // ---- Bewertung ----

    [Theory]
    [InlineData(-.5, "Abgelaufen", "bad", -1)]
    [InlineData(6.5, "Läuft bald ab", "bad", 6)]
    [InlineData(7.5, "Läuft bald ab", "warn", 7)]
    [InlineData(29.5, "Läuft bald ab", "warn", 29)]
    [InlineData(30.5, "Gültig", "ok", 30)]
    public void Days_decide_the_colour(double days, string state, string tone, int left) => Assert.Equal(new CertificateStand(state, tone, left), new CertificateRules().Judge(Cert(days, ["nginx: shop"]), Now));

    [Fact]
    public void Authorities_warn_earlier_and_count_even_without_a_user()
    {
        Assert.Equal("warn", new CertificateRules().Judge(Cert(53, [], ca: true), Now).Tone);
        Assert.Equal("ok", new CertificateRules(CaWarn: 0).Judge(Cert(53, [], ca: true), Now).Tone);
        Assert.Equal("warn", new CertificateRules(CaWarn: 0).Judge(Cert(20, [], ca: true), Now).Tone);
    }

    [Fact]
    public void Unused_ones_stay_grey_but_unknown_ones_count()
    {
        Assert.Equal(("Abgelaufen", ""), (new CertificateRules().Judge(Cert(-5, []), Now).State, new CertificateRules().Judge(Cert(-5, []), Now).Tone));
        Assert.Equal("bad", new CertificateRules(Unused: true).Judge(Cert(-5, []), Now).Tone);
        Assert.Equal("bad", new CertificateRules().Judge(Cert(-5), Now).Tone);
        Assert.Equal("ok", new CertificateRules().Judge(Cert(200, []), Now).Tone);
    }

    [Theory]
    [InlineData("auto", 5, true, "Erneuert sich selbst", "ok")]
    [InlineData("auto", 5, false, "Läuft bald ab", "bad")]
    [InlineData("auto", -5, true, "Abgelaufen", "bad")]
    [InlineData("failed", 20, true, "Erneuerung gescheitert", "warn")]
    [InlineData("failed", 5, true, "Erneuerung gescheitert", "bad")]
    public void Self_renewing_ones_only_count_when_it_fails(string renew, int days, bool only, string state, string tone)
        => Assert.Equal((state, tone), (new CertificateRules(RenewOnly: only).Judge(Cert(days + .5, ["nginx: shop"], renew), Now) is var s ? s.State : "", s.Tone));

    [Theory]
    [InlineData(30, 7, 60, true)]
    [InlineData(7, 7, 0, true)]
    [InlineData(5, 7, 60, false)]
    [InlineData(0, 0, 60, false)]
    [InlineData(366, 7, 60, false)]
    [InlineData(30, -1, 60, false)]
    [InlineData(30, 7, 400, false)]
    public void Limits_make_sense(int warn, int bad, int ca, bool ok) => Assert.Equal(ok, new CertificateRules(warn, bad, ca).Error is null);

    // ---- Eine Zeile je Gerät und Zertifikat ----

    [Fact]
    public void Same_certificate_in_two_places_is_one_row()
    {
        var one = CertificateBoard.Merge([Cert(20, null) with { HasKey = false }, Cert(20, ["IIS: Shop"]) with { Store = "Webhosting", Renew = "failed", RenewNote = "Grund" }]);
        Assert.Equal(["IIS: Shop"], one.Uses!);
        Assert.Equal((true, "failed", "Grund"), (one.HasKey, one.Renew, one.RenewNote));
        Assert.Null(CertificateBoard.Merge([Cert(20), Cert(20)]).Uses);
    }

    [Fact]
    public void Ids_survive_the_round_trip()
    {
        var agent = Guid.NewGuid();
        Assert.Equal((agent, Hash), CertificateBoard.Parse(CertificateBoard.IdOf(agent, Hash.ToLowerInvariant())));
        Assert.All(["", null, Hash, new string('x', 72), $"{agent:N}{Hash[..^1]}ß"], id => Assert.Null(CertificateBoard.Parse(id)));
    }

    [Fact]
    public void Unreadable_data_shows_nothing_instead_of_failing() => Assert.All(["", "{", "null", null], json => Assert.Empty(CertificateBoard.Read(json)));

    [Fact]
    public void Only_what_nobody_uses_may_go()
    {
        Assert.Null(CertificateBoard.Locked(Cert(5, []), "windows", AgentFeatures()));
        Assert.All([(Cert(5, ["IIS: Shop"]), "windows", AgentFeatures()), (Cert(5), "windows", AgentFeatures()), (Cert(5, [], ca: true), "windows", AgentFeatures()), (Cert(5, []), "linux", AgentFeatures()), (Cert(5, []), "windows", "0.95.0")],
            c => Assert.NotNull(CertificateBoard.Locked(c.Item1, c.Item2, c.Item3)));
        Assert.Null(CertificateActions.Refuse(Cert(5, [])));
        Assert.All([null, Cert(5), Cert(5, ["IIS: Shop"]), Cert(5, [], ca: true)], c => Assert.NotNull(CertificateActions.Refuse(c)));
        static string AgentFeatures() => Server.Agents.AgentFeatures.RolesMinVersion;
    }

    [Fact]
    public void Deleting_needs_its_own_right_and_is_logged()
    {
        var op = SystemOps.Find(AgentActions.SystemCertificates, "delete")!;
        Assert.Equal((Permissions.CertificatesManageDelete, "certificate.delete"), (op.Permission, op.Audit));
        Assert.All(["certificate.delete", "certificate.hide", "certificate.show", "certificate.rules"], a => Assert.NotEqual(a, AuditActions.Describe(a)));
    }

    // ---- Wer es benutzt (Windows) ----

    [Fact]
    public void Iis_sites_are_found_by_their_binding()
    {
        const string config = """
            <configuration><system.applicationHost><sites>
              <site name="Shop"><bindings><binding protocol="http" bindingInformation="*:80:" /><binding protocol="https" bindingInformation="*:443:shop.example.com" sslFlags="1" /></bindings></site>
              <site name="Intranet"><bindings><binding protocol="https" bindingInformation="*:443:" /></bindings></site>
              <site name="Sechs"><bindings><binding protocol="https" bindingInformation="[::1]:8443:" /></bindings></site>
            </sites></system.applicationHost></configuration>
            """;
        var found = CertificateUses.Web(config, [new("shop.example.com:443", "A1", Guid.Empty), new("0.0.0.0:443", "B2", Guid.Empty), new("[::1]:8443", "C3", Guid.Empty), new("0.0.0.0:9999", "D4", Guid.Empty), new("0.0.0.0:444", "E5", new("ba195980-cd49-458b-9e23-c84ee0adcd75"))]).ToList();
        Assert.Contains(("A1", "IIS: Shop"), found);
        Assert.Contains(("B2", "IIS: Intranet"), found);
        Assert.Contains(("C3", "IIS: Sechs"), found);
        Assert.Contains(("D4", "Windows: Port 9999"), found);
        Assert.Contains(("E5", "VPN (SSTP)"), found);
    }

    [Fact]
    public void Exchange_names_its_services()
        => Assert.Equal([(Hash, "Exchange: Outlook und Webdienste"), (Hash, "Exchange: Mailversand und Empfang"), ("AB", "Exchange: Anmeldung zwischen Servern")], CertificateUses.ParseExchange($"{Hash}|IIS, SMTP\r\nCD|None\r\n\r\nAB|Auth\r\n"));

    /// <summary>„Niemand“ erlaubt das Löschen. Deshalb steht es nur da, wenn der Agent es wirklich weiß.</summary>
    [Fact]
    public void Nobody_is_only_said_when_it_is_certain()
    {
        CertificateDto Of(CertificateDto c, bool complete = true) => Assert.Single(CertificateUses.Apply([c], [("ab", "IIS: Shop")], null, complete, "SRV-01", Now));
        Assert.Empty(Of(Cert(50)).Uses!);
        Assert.Null(Of(Cert(50), complete: false).Uses);
        Assert.Equal(["IIS: Shop"], Of(Cert(50, hash: "AB"), complete: false).Uses!);
        // Sein eigenes Zertifikat nimmt Windows auch ohne Eintrag, etwa für LDAPS oder das WLAN.
        Assert.Null(Of(Cert(50, subject: "srv-01.example.com")).Uses);
        Assert.Empty(Of(Cert(50, subject: "SRV-01", issuer: "SRV-01")).Uses!);
    }

    [Fact]
    public void Renewal_is_recognised_by_its_tool()
    {
        CertificateDto Of(CertificateDto c, string? tool) => Assert.Single(CertificateUses.Apply([c], [], tool, true, "SRV-01", Now));
        Assert.Null(Of(Cert(60, life: 90), null).Renew);
        Assert.Equal(CertificateRenew.Auto, Of(Cert(60, life: 90), "win-acme").Renew);
        Assert.Equal(CertificateRenew.Failed, Of(Cert(10, life: 90), "win-acme").Renew);
        Assert.Null(Of(Cert(10, life: 365), "win-acme").Renew);
        Assert.Equal(CertificateRenew.Auto, Of(Cert(10, issuer: "SRV-01", subject: "SRV-01") with { Store = "Remotedesktop" }, null).Renew);
    }

    // ---- Check ----

    private static SensorReading Measure(CertificateDto[] list, params string[] hidden) => CertificateSensor.Measure(list, hidden, new(), new ServerMeasure(new SensorInput(new Dictionary<string, string>()), Now, true, null, null));

    [Fact]
    public void Check_names_what_expires()
    {
        var r = Measure([Cert(200, ["IIS: A"], hash: "A1", subject: "a.example.com"), Cert(-3.5, ["IIS: B"], hash: "B2", subject: "b.example.com"), Cert(20.5, ["IIS: C"], hash: "C3", subject: "c.example.com")]);
        Assert.Equal((SensorStatus.Error, -4d, 3d, 2d), (r.Status, r.Values["days"], r.Values["count"], r.Values["trouble"]));
        Assert.Contains("b.example.com: seit 4 Tagen abgelaufen", r.Message);
        Assert.Contains("c.example.com: läuft in 20 Tagen ab", r.Message);
        Assert.Equal(SensorStatus.Warning, Measure([Cert(-3, ["IIS: B"], hash: "B2"), Cert(20, ["IIS: C"], hash: "C3")], "b2").Status);
    }

    [Fact]
    public void Check_is_calm_without_trouble()
    {
        Assert.Equal("1 Zertifikat, alles in Ordnung", Measure([Cert(200, ["IIS: A"])]).Message);
        Assert.Equal(SensorStatus.NotAvailable, Measure([Cert(-10, [])]).Status);
        Assert.Equal(SensorStatus.NotAvailable, Measure([]).Status);
        // Nur selbst erneuernde: Sie bestimmen nicht, wie viele Tage übrig sind.
        Assert.DoesNotContain("days", Measure([Cert(10, ["nginx: shop"], "auto")]).Values.Keys);
    }
}
