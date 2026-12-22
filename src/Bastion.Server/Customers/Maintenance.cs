using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Gerät, Standort oder Kunde mit eigenem Wartungsmodus (ab 0.46.0 auch an Standort und Kunde).</summary>
public interface IMaintainable
{
    DateTimeOffset? MaintenanceUntilUtc { get; set; }
    string? MaintenanceNote { get; set; }
    string? MaintenanceBy { get; set; }
    DateTimeOffset? MaintenanceSetUtc { get; set; }
}

/// <summary>
/// Wartungsmodus mit Vererbung: Was an Kunde oder Standort gesetzt ist, gilt für alle Geräte darunter, auch für später
/// hinzugefügte. Es wird nichts kopiert, deshalb endet die geerbte Wartung nur dort, wo sie gesetzt wurde.
/// </summary>
public static class Maintenance
{
    public const int MaxHours = 24 * 366;

    /// <summary>Eine wirksame Wartung. Origin ist leer, wenn sie am angezeigten Objekt selbst gesetzt ist.</summary>
    public sealed record Entry(DateTimeOffset Until, string? Note, string? By, DateTimeOffset? SetUtc, string Origin, string? OriginUrl);

    public static bool Active(IMaintainable? e, DateTimeOffset now) => e?.MaintenanceUntilUtc is { } until && until > now;

    /// <summary>Alle wirksamen Wartungen, die eigene zuerst, dann Standort und Kunde.</summary>
    public static IReadOnlyList<Entry> For(AgentEntity? agent, SiteEntity? site, CustomerEntity? customer, DateTimeOffset now)
    {
        var list = new List<Entry>();
        var self = true;
        void Add(IMaintainable? e, string origin, string? url)
        {
            if (e is null) return;
            if (Active(e, now)) list.Add(new(e.MaintenanceUntilUtc!.Value, e.MaintenanceNote, e.MaintenanceBy, e.MaintenanceSetUtc, self ? "" : origin, self ? null : url));
            self = false;
        }
        Add(agent, "", null);
        Add(site, $"vom Standort {site?.Name}", $"/sites/{site?.Id}");
        Add(customer, $"vom Kunden {customer?.Name}", $"/customers/{customer?.Id}");
        return list;
    }

    /// <summary>Standorte, deren Geräte über Standort oder Kunde in Wartung sind.</summary>
    public static async Task<HashSet<Guid>> SitesAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
        => [.. await db.Sites.AsNoTracking()
            .Where(s => s.MaintenanceUntilUtc > now || s.Customer!.MaintenanceUntilUtc > now)
            .Select(s => s.Id).ToListAsync(ct)];

    /// <summary>Gerät selbst oder über Standort/Kunde in Wartung.</summary>
    public static bool Covers(AgentEntity agent, IReadOnlySet<Guid> sites, DateTimeOffset now)
        => Active(agent, now) || (agent.SiteId is { } id && sites.Contains(id));

    /// <summary>
    /// Setzt oder beendet die Wartung. hours: 0 = aus, -1 = bis zum Abschalten, -2 = bis zum Zeitpunkt <paramref name="until"/>
    /// (Ortszeit des Servers), sonst Stunden. Liefert den Text für das Protokoll oder eine Fehlermeldung.
    /// </summary>
    public static (string? Details, string? Error) Set(IMaintainable e, int hours, DateTime? until, string? note, string by, DateTimeOffset now)
    {
        DateTimeOffset? end;
        switch (hours)
        {
            case 0: end = null; break;
            case -1: end = DateTimeOffset.MaxValue.AddYears(-1); break;
            case -2:
                if (until is not { } local) return (null, "Bitte einen Zeitpunkt angeben.");
                local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
                end = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
                if (end <= now) return (null, "Der Zeitpunkt liegt in der Vergangenheit.");
                break;
            case > 0 and <= MaxHours: end = now.AddHours(hours); break;
            default: return (null, "Die Dauer ist ungültig.");
        }
        note = note?.Trim();
        e.MaintenanceUntilUtc = end;
        e.MaintenanceNote = end is null || string.IsNullOrEmpty(note) ? null : note[..Math.Min(note.Length, 500)];
        e.MaintenanceBy = end is null ? null : by;
        e.MaintenanceSetUtc = end is null ? null : now;
        return (end is null ? "aus" : "an, " + Text(end.Value) + (e.MaintenanceNote is { } n ? $", Grund: {n}" : ""), null);
    }

    /// <summary>„bis 04.01.2027, 10:00 (Berlin (UTC+01:00))“ oder „bis auf Weiteres“.</summary>
    public static string Text(DateTimeOffset until) => until.Year > 9000 ? "bis auf Weiteres" : "bis " + Stamp(until, TimeZoneInfo.Local);

    /// <summary>Zeitpunkt mit Zeitzone des Servers.</summary>
    public static string Stamp(DateTimeOffset time, TimeZoneInfo zone)
    {
        var t = TimeZoneInfo.ConvertTime(time, zone);
        var text = t.ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);
        if (zone.Id.EndsWith("UTC", StringComparison.Ordinal)) return text + " (UTC)";
        var city = zone.Id[(zone.Id.LastIndexOf('/') + 1)..].Replace('_', ' ');
        return $"{text} ({city} (UTC{(t.Offset < TimeSpan.Zero ? "-" : "+")}{t.Offset:hh\\:mm}))";
    }
}
