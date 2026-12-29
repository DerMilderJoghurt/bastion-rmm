using System.Text.Json.Serialization;

namespace Bastion.Server.Notifications;

/// <param name="Lost">Ohne Ankündigung weg.</param>
public sealed record NotifyContact(Guid Id, Guid Site, string Name, bool Connected, bool Watched, bool Lost, DateTimeOffset? LastSeen);

/// <summary>Ein Standort, von dem gerade kein Agent mehr da ist.</summary>
/// <param name="Devices">Überwachte Geräte, die zusammen verschwunden sind.</param>
/// <param name="Sure">false = noch in der Frist. Einzelne Geräte warten so lange.</param>
/// <param name="Back">Seit wann das erste wieder da ist.</param>
public sealed record NotifySite(DateTimeOffset At, List<Guid> Devices, bool Sure, DateTimeOffset? Back)
{
    /// <summary>So kurz hintereinander zählt es als ein Ausfall.</summary>
    public static readonly TimeSpan Together = TimeSpan.FromMinutes(10);
    /// <summary>So lange dürfen die übrigen Geräte nach der Rückkehr des ersten brauchen.</summary>
    private static readonly TimeSpan Return = TimeSpan.FromMinutes(3);

    [JsonIgnore] public DateTimeOffset From => At - Together;

    public static Dictionary<Guid, NotifySite> Next(IReadOnlyDictionary<Guid, NotifySite> known, IEnumerable<NotifyContact> contacts, NotifyTiming timing, DateTimeOffset now, TimeSpan warnAfter)
    {
        Dictionary<Guid, NotifySite> result = [];
        if (!timing.Site) return result;
        foreach (var site in contacts.GroupBy(c => c.Site))
        {
            var on = site.Any(c => c.Connected);
            if (known.GetValueOrDefault(site.Key) is { Sure: true } old)
            {
                if (!on) result[site.Key] = old with { Back = null };
                else if (now - (old.Back ?? now) < Return && site.Any(c => !c.Connected && old.Devices.Contains(c.Id))) result[site.Key] = old with { Back = old.Back ?? now };
                continue;
            }
            var lost = site.Where(c => c is { Watched: true, Lost: true, LastSeen: not null }).ToList();
            if (on || lost.Count < timing.SiteFrom) continue;
            var last = lost.Max(c => c.LastSeen!.Value);
            // Was schon länger fehlt, hat mit diesem Ausfall nichts zu tun.
            var group = lost.Where(c => c.LastSeen >= last - Together).ToList();
            if (group.Count >= timing.SiteFrom) result[site.Key] = new(group.Min(c => c.LastSeen!.Value), group.ConvertAll(c => c.Id), now - last >= warnAfter, null);
        }
        return result;
    }
}
