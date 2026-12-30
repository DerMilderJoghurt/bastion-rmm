using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Remote;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Credentials;

/// <summary>Erinnert an Zugänge, die bald ablaufen. Verschickt wird das wie jede andere Benachrichtigung.</summary>
public static class CredentialExpiry
{
    /// <summary>Ab wann daran erinnert wird, null = noch nicht oder nie. Ein gerade geänderter Zugang zählt ab der Änderung.</summary>
    public static DateTimeOffset? Since(CredentialEntity c, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (c.ExpiresOn is not { } end) return null;
        var day = end.AddDays(-c.RemindDays).ToDateTime(TimeOnly.MinValue);
        var from = new DateTimeOffset(day, zone.GetUtcOffset(day));
        return from > now ? null : from > c.UpdatedUtc ? from : c.UpdatedUtc;
    }

    public static string Title(int days) => days < 0 ? "Zugang ist abgelaufen" : days == 0 ? "Zugang läuft heute ab" : days == 1 ? "Zugang läuft morgen ab" : $"Zugang läuft in {days} Tagen ab";

    internal static string Key(Guid id) => $"cred:{id:N}";

    public static async Task<List<NotifyIncident>> DueAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var list = (await db.Credentials.AsNoTracking().Where(c => c.ExpiresOn != null).ToListAsync(ct)).Select(c => (Credential: c, Since: Since(c, now, TimeZoneInfo.Local))).Where(x => x.Since is not null).ToList();
        if (list.Count == 0) return [];
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).DateTime);
        var (sites, agents, customers) = (list.Select(x => x.Credential.SiteId).ToHashSet(), list.Select(x => x.Credential.AgentId).ToHashSet(), list.Select(x => x.Credential.CustomerId).ToHashSet());
        var places = (await db.Customers.AsNoTracking().Where(c => customers.Contains(c.Id)).Select(c => new { c.Id, Site = (Guid?)null, SiteName = "", Customer = (Guid?)c.Id, c.Name, c.InheritedTags, c.Tags, Host = "" }).ToListAsync(ct))
            .Concat(await db.Sites.AsNoTracking().Where(s => sites.Contains(s.Id)).Select(s => new { s.Id, Site = (Guid?)s.Id, SiteName = s.Name, Customer = (Guid?)s.CustomerId, s.Customer!.Name, s.Customer.InheritedTags, s.Customer.Tags, Host = "" }).ToListAsync(ct))
            .Concat(await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).Select(a => new { a.Id, Site = a.SiteId, SiteName = a.Site!.Name, Customer = (Guid?)a.Site.CustomerId, a.Site.Customer!.Name, a.Site.Customer.InheritedTags, a.Site.Customer.Tags, Host = a.Hostname }).ToListAsync(ct))
            .ToDictionary(p => p.Id);
        List<NotifyIncident> found = [];
        foreach (var (c, since) in list)
        {
            if (!places.TryGetValue(c.CustomerId ?? c.SiteId ?? c.AgentId!.Value, out var p)) continue;
            var days = CredentialRules.DaysLeft(c, today)!.Value;
            found.Add(new(NotifyEvents.Credential, Key(c.Id), Key(c.Id), (short)(days < 0 ? 2 : 1), Title(days), $"{ConnectModes.Label(c.Kind)}: {CredentialRules.Title(c)}", since!.Value, true)
            {
                SiteId = p.Site, Site = p.SiteName ?? "", CustomerId = p.Customer, Customer = p.Name ?? "", CustomerTags = TagInheritance.Join(p.InheritedTags ?? [], p.Tags ?? []), Device = p.Host,
            });
        }
        return found;
    }
}
