using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Credentials;

/// <param name="From">„customer“, „site“ oder „device“.</param>
/// <param name="Source">Name des Kunden oder Standorts, von dem er kommt.</param>
/// <param name="HiddenAt">Ebene, auf der er ausgeblendet ist, null = sichtbar.</param>
public sealed record FoundCredential(CredentialEntity Credential, string From, string Source, string? HiddenAt);

/// <summary>Findet heraus, welche gespeicherten Zugänge wo gelten (ab 0.113.0).</summary>
public sealed class CredentialBook(BastionDbContext db)
{
    /// <summary>Alle Zugänge an einem Gerät, eigene und geerbte. Unpassende („Gilt für“) fehlen ganz.</summary>
    public async Task<List<FoundCredential>> ForDeviceAsync(AgentEntity agent, CancellationToken ct)
    {
        var place = await db.Sites.AsNoTracking().Where(s => s.Id == agent.SiteId).Select(s => new { s.Name, s.CustomerId, Customer = s.Customer!.Name }).FirstOrDefaultAsync(ct);
        var customer = place?.CustomerId;
        var rows = await db.Credentials.AsNoTracking().Where(c => c.AgentId == agent.Id || agent.SiteId != null && c.SiteId == agent.SiteId || customer != null && c.CustomerId == customer).ToListAsync(ct);
        var ids = rows.ConvertAll(c => c.Id);
        var hides = await db.CredentialHides.AsNoTracking().Where(h => ids.Contains(h.CredentialId) && (h.AgentId == agent.Id || h.SiteId == agent.SiteId && h.SiteId != null)).ToListAsync(ct);
        return [.. rows.Where(c => CredentialRules.Fits(c, agent)).Select(c => new FoundCredential(c, CredentialRules.ScopeOf(c), c.CustomerId is not null ? place?.Customer ?? "" : c.SiteId is not null ? place?.Name ?? "" : agent.Hostname, HiddenAt(c, hides)))
            .OrderBy(f => f.From switch { CredentialRules.Device => 0, CredentialRules.Site => 1, _ => 2 }).ThenBy(f => CredentialRules.Title(f.Credential), StringComparer.OrdinalIgnoreCase)];
    }

    internal static string? HiddenAt(CredentialEntity c, IEnumerable<CredentialHideEntity> hides)
    {
        if (c.AgentId is not null) return null;
        var mine = hides.Where(h => h.CredentialId == c.Id).ToList();
        return c.CustomerId is not null && mine.Exists(h => h.SiteId is not null) ? CredentialRules.Site : mine.Exists(h => h.AgentId is not null) ? CredentialRules.Device : null;
    }

    /// <summary>Wie viele Geräte den Zugang angeboten bekommen.</summary>
    public async Task<Dictionary<Guid, int>> DevicesAsync(IReadOnlyCollection<CredentialEntity> list, CancellationToken ct) => (await CoveredAsync(list, ct)).ToDictionary(p => p.Key, p => p.Value.Count);

    /// <summary>An welchen Geräten der Zugang angeboten wird.</summary>
    public async Task<Dictionary<Guid, List<Guid>>> CoveredAsync(IReadOnlyCollection<CredentialEntity> list, CancellationToken ct)
    {
        if (list.Count == 0) return [];
        var agents = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { Agent = new AgentEntity { Id = a.Id, SiteId = a.SiteId, OsPlatform = a.OsPlatform, Domain = a.Domain }, Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).ToListAsync(ct);
        var ids = list.Select(c => c.Id).ToList();
        var hides = (await db.CredentialHides.AsNoTracking().Where(h => ids.Contains(h.CredentialId)).ToListAsync(ct)).ToLookup(h => h.CredentialId);
        return list.ToDictionary(c => c.Id, c => agents.Where(a => CredentialRules.Covers(c, a.Agent, a.Customer) && CredentialRules.Fits(c, a.Agent) && !hides[c.Id].Any(h => h.AgentId == a.Agent.Id || h.SiteId is { } s && s == a.Agent.SiteId && c.SiteId is null)).Select(a => a.Agent.Id).ToList());
    }

    /// <summary>Kunde, zu dem ein Zugang gehört. Danach richten sich die Rechte.</summary>
    public Task<Guid?> CustomerOfAsync(CredentialEntity c, CancellationToken ct) => c.CustomerId is { } own ? Task.FromResult<Guid?>(own)
        : c.SiteId is { } site ? db.Sites.Where(s => s.Id == site).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct)
        : db.Agents.Where(a => a.Id == c.AgentId).Select(a => a.Site != null ? (Guid?)a.Site.CustomerId : null).FirstOrDefaultAsync(ct);

    /// <summary>Darf ihn dieser Benutzer an diesem Gerät benutzen? Prüft Recht, Benutzerliste, Geltung und Ausblenden noch einmal.</summary>
    /// <returns>Der Zugang oder warum nicht.</returns>
    public async Task<(CredentialEntity? Credential, string? Problem)> UsableAsync(Guid id, AgentEntity agent, EffectiveAccess access, Guid? user, string kind, CancellationToken ct)
    {
        if ((await ForDeviceAsync(agent, ct)).Find(f => f.Credential.Id == id && f.HiddenAt is null)?.Credential is not { } c || c.Kind != kind) return (null, "Diesen Zugang gibt es hier nicht mehr.");
        return !access.Has(Permissions.CredentialsUse, agent.Site?.CustomerId) || !AllowedFor(c, user) ? (null, "Diesen Zugang darfst du nicht benutzen.") : (c, null);
    }

    public static bool AllowedFor(CredentialEntity c, Guid? user) => c.UserIds.Count == 0 || user is { } u && c.UserIds.Contains(u);

    public async Task UsedAsync(CredentialEntity c, AgentEntity agent, Guid user, string name, DateTimeOffset now, CancellationToken ct)
    {
        var on = agent.Hostname.Length > 255 ? agent.Hostname[..255] : agent.Hostname;
        await db.Credentials.Where(x => x.Id == c.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedUtc, now).SetProperty(x => x.LastUsedBy, name).SetProperty(x => x.LastUsedOn, on), ct);
        if (await db.CredentialUses.Where(x => x.CredentialId == c.Id && x.AgentId == agent.Id && x.UserId == user).ExecuteUpdateAsync(s => s.SetProperty(x => x.Utc, now), ct) == 0)
            await db.Database.ExecuteSqlAsync($"INSERT INTO credential_uses (credential_id, agent_id, user_id, utc) VALUES ({c.Id}, {agent.Id}, {user}, {now}) ON CONFLICT DO NOTHING", ct);
    }
}
