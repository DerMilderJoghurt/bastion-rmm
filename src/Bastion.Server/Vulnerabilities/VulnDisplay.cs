using System.Linq.Expressions;
using Bastion.Server.Assignments;
using Bastion.Server.Data;

namespace Bastion.Server.Vulnerabilities;

/// <summary>„Schwachstellen anzeigen“ je Kunde und Standort (ab 0.80.0). Gescannt wird immer, es geht nur um die Anzeige.</summary>
public sealed record VulnDisplay : IScopedRule<VulnDisplay>
{
    public bool Show { get; init; } = true;
    [System.Text.Json.Serialization.JsonIgnore] public bool Enabled => Show;
    public VulnDisplay Clean() => this;
}

/// <summary>Der Standort geht vor dem Kunden. Für die Auswertung in der Datenbank steht dieselbe Regel in <see cref="VulnView"/>.</summary>
public sealed class VulnDisplays() : ScopedRules<VulnDisplay>(Kind)
{
    public const string Kind = "vuln.show";

    /// <summary>Geräte, deren Schwachstellen angezeigt werden.</summary>
    public Expression<Func<AgentEntity, bool>> Visible()
    {
        var (offCustomers, offSites, onSites) = (Off(Customer), Off(Site), Of(Site, true));
        return a => a.SiteId == null || !offSites.Contains(a.SiteId.Value) && (onSites.Contains(a.SiteId.Value) || !offCustomers.Contains(a.Site!.CustomerId));
    }

    /// <summary>Dasselbe für Standorte.</summary>
    public IQueryable<SiteEntity> SitesShown(IQueryable<SiteEntity> sites)
    {
        var (offCustomers, offSites, onSites) = (Off(Customer), Off(Site), Of(Site, true));
        return sites.Where(s => !offSites.Contains(s.Id) && (onSites.Contains(s.Id) || !offCustomers.Contains(s.CustomerId)));
    }

    private Guid[] Of(string scope, bool show) => [.. All.Where(r => r.Scope == scope && r.Rule.Show == show).Select(r => r.Target)];
    /// <summary>Kunden oder Standorte, bei denen es ausgeschaltet ist.</summary>
    public Guid[] Off(string scope) => Of(scope, false);

    /// <summary>Wo die Anzeige ausgeschaltet ist, zum Beispiel „Kunde „Muster GmbH““. null = sie ist an.</summary>
    public string? OffAt(Guid? site, string? siteName, Guid? customer, string? customerName) => ForSite(site, siteName, customer, customerName) is { Rule.Show: false } rule ? rule.From : null;
}
