using Bastion.Sensors;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Vulnerabilities;

namespace Bastion.Tests;

/// <summary>Inbetriebnahme und „Schwachstellen anzeigen“ für Kunde und Standort (ab 0.80.0).</summary>
public class CommissioningTests
{
    private static DeviceCheck Check(bool setup, bool enabled = true, string? problem = null) => new(new CheckEntity { Id = Guid.NewGuid(), Name = "Ping", Sensor = "ping", Enabled = enabled }, null, null, null, problem, setup);

    [Fact]
    public void In_Einrichtung_laeuft_kein_Check()
    {
        Assert.True(Check(setup: false).Runs);
        Assert.False(Check(setup: true).Runs);
        // Der Schalter am Check selbst bleibt, wie er war.
        Assert.True(Check(setup: true).Enabled);
    }

    [Fact]
    public void Statt_Kritisch_steht_dort_In_Einrichtung()
    {
        var bad = new CheckStateEntity { Status = (short)SensorStatus.Error, Measured = (short)SensorStatus.Error };
        Assert.Equal((CheckViews.Setup, null), CheckViews.Shown(Check(setup: true), bad, alarm: true, maintenance: false, closed: null));
        Assert.Equal("bad", CheckViews.Shown(Check(setup: false), bad, alarm: true, maintenance: false, closed: null).Status);
        // Von Hand ausgeschaltet bleibt ausgeschaltet, auch während der Einrichtung.
        Assert.Equal("off", CheckViews.Shown(Check(setup: true, enabled: false), bad, alarm: false, maintenance: false, closed: null).Status);
        Assert.Equal("In Einrichtung", CheckViews.StatusText(CheckViews.Setup));
    }

    [Fact]
    public void Der_Kunde_gilt_fuer_alle_seine_Standorte()
    {
        var (customer, site) = (new CustomerEntity { Name = "Muster GmbH" }, new SiteEntity { Name = "Zentrale" });
        Assert.Null(Commissioning.Origin(site, customer));
        Assert.Null(Commissioning.Origin(null, null));
        site.InSetup = true;
        Assert.Contains("Standort „Zentrale“", Commissioning.Origin(site, customer));
        customer.InSetup = true;
        Assert.Contains("Kunde „Muster GmbH“", Commissioning.Origin(site, customer));
    }

    [Theory]
    [InlineData(true, "true", true)]
    [InlineData(true, "false", false)]
    [InlineData(false, "true", false)]
    [InlineData(false, "false", true)]
    public void Zuweisungen_koennen_danach_fragen(bool armed, string value, bool hit)
    {
        var filter = AssignmentFilter.Sanitize(new FilterNode { Op = "and", Items = [new FilterNode { Field = "armed", Cmp = "eq", Value = value }] });
        var rule = new RuleDefinition(Guid.NewGuid(), "Test", true, new HashSet<Guid>(), new HashSet<Guid>(), filter);
        var device = new DeviceFacts(Guid.NewGuid(), "PC-01", ["Workstation"], "Windows 11 Pro", null, null, null, [], Guid.NewGuid(), "Muster GmbH", Guid.NewGuid(), "Zentrale", [], [], Armed: armed);
        Assert.Equal(hit, new AssignmentEvaluator(new Dictionary<Guid, RuleDefinition> { [rule.Id] = rule }).Matches(rule, device));
    }

    [Fact]
    public void Schwachstellen_der_Standort_geht_vor_dem_Kunden()
    {
        var (customer, other, plain, on, off) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var hide = new VulnDisplay { Show = false };
        var rules = (VulnDisplays)new VulnDisplays().With(VulnDisplays.Customer, customer, hide).With(VulnDisplays.Site, on, new VulnDisplay()).With(VulnDisplays.Site, off, hide);
        var visible = rules.Visible().Compile();
        bool Shows(Guid? site, Guid of)
        {
            var place = site is { } id ? new SiteEntity { Id = id, Name = "Werk", CustomerId = of } : null;
            var shown = visible(new AgentEntity { SiteId = site, Site = place });
            // Die Regel im Speicher und die für die Datenbank müssen dasselbe sagen.
            Assert.Equal(shown, rules.OffAt(site, "Werk", site is null ? null : of, "Muster GmbH") is null);
            if (place is not null) Assert.Equal(shown, rules.SitesShown(new[] { place }.AsQueryable()).Any());
            return shown;
        }
        Assert.False(Shows(plain, customer));
        Assert.True(Shows(on, customer));
        Assert.True(Shows(plain, other));
        Assert.False(Shows(off, other));
        Assert.True(Shows(null, customer));
        Assert.Equal("Kunde „Muster GmbH“", rules.OffAt(plain, "Werk", customer, "Muster GmbH"));
        Assert.Equal("Standort „Werk“", rules.OffAt(off, "Werk", other, "Muster GmbH"));
    }

    [Fact]
    public void Die_Datenbank_liest_dieselbe_Angabe() => Assert.Contains("\"show\":false", ScopedRules<VulnDisplay>.ToJson(new VulnDisplay { Show = false }));
}
