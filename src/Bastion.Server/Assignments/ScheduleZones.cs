using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Nach welcher Uhr sich Zeitpläne eines Kunden, Standorts oder Geräts richten (ab 0.70.2). Anzeigen bleiben in der Zeitzone des Servers.</summary>
public sealed record ZoneRule : IScopedRule<ZoneRule>
{
    /// <summary>IANA-Name, null = was das Gerät selbst meldet.</summary>
    public string? Zone { get; init; }

    [JsonIgnore] public bool Enabled => true;
    [JsonIgnore] public string Text => Zone?.Replace('_', ' ') ?? "Zeitzone des Geräts";
    public ZoneRule Clean() => Zone is null || ServerTimeZone.IsValid(Zone) ? this : new();
}

/// <param name="From">Woher sie kommt, in Worten.</param>
/// <param name="FromDevice">Der Agent meldet sie, sie zieht mit, wenn das Gerät umgestellt wird.</param>
/// <param name="Unknown">Die Zeitzone des Geräts sollte gelten, Bastion kennt sie aber nicht.</param>
public sealed record ScheduleZone(TimeZoneInfo Zone, string From, bool FromDevice = false, bool Unknown = false)
{
    public string Label => Name(Zone);
    /// <summary>Weicht sie von der des Servers ab, gehört sie neben jede eingegebene Uhrzeit.</summary>
    public bool Differs => !Zone.HasSameRules(TimeZoneInfo.Local);
    public static string Name(TimeZoneInfo zone) => (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id).Replace('_', ' ');
}

/// <summary>Zeitzone für Zeitpläne: Gerät vor Standort vor Kunde vor Server. Zuweisungen gibt es dafür nicht.</summary>
public sealed class ScheduleZones() : ScopedRules<ZoneRule>("timezone")
{
    public const string ServerDefault = "Einstellungen, Allgemein";
    private volatile ImmutableDictionary<Guid, TimeZoneInfo> _devices = ImmutableDictionary<Guid, TimeZoneInfo>.Empty;

    /// <summary>Für Abläufe, die sehr oft fragen. Stand der letzten Minute, siehe <see cref="RefreshAsync"/>.</summary>
    public TimeZoneInfo Of(Guid agent) => _devices.GetValueOrDefault(agent) ?? TimeZoneInfo.Local;

    public async Task RefreshAsync(BastionDbContext db, CancellationToken ct)
        => _devices = Any ? (await db.Agents.AsNoTracking().Select(a => new { a.Id, a.SiteId, CustomerId = (Guid?)a.Site!.CustomerId, a.TimeZone }).ToListAsync(ct))
            .Select(a => (a.Id, For(a.Id, a.SiteId, null, a.CustomerId, null, a.TimeZone).Zone)).Where(a => a.Zone != TimeZoneInfo.Local).ToImmutableDictionary(a => a.Id, a => a.Zone)
            : ImmutableDictionary<Guid, TimeZoneInfo>.Empty;

    /// <param name="reported">Was der Agent meldet, z. B. „Europe/Berlin (UTC+01:00)“.</param>
    /// <param name="inherited">Ohne die eigene Regel des Geräts.</param>
    public ScheduleZone For(Guid agent, Guid? site, string? siteName, Guid? customer, string? customerName, string? reported, bool inherited = false)
        => Pick(Levels(inherited ? null : agent, site, siteName, customer, customerName), DeviceZone(reported));

    /// <summary>Für einen gemeinsamen Zeitpunkt mehrerer Geräte. „Vom Gerät gemeldet“ hilft da nicht weiter, dann gilt die nächste Ebene darüber.</summary>
    public ScheduleZone ForScope(Guid? site, string? siteName, Guid? customer, string? customerName) => Pick(Levels(null, site, siteName, customer, customerName), null) with { Unknown = false };

    public ScheduleZone For(AgentEntity a, bool inherited = false) => For(a.Id, a.SiteId, a.Site?.Name, a.Site?.CustomerId, a.Site?.Customer?.Name, a.TimeZone, inherited);

    private IEnumerable<(ZoneRule Rule, string From)> Levels(Guid? agent, Guid? site, string? siteName, Guid? customer, string? customerName)
    {
        if (agent is { } a && Own(Device, a) is { } own) yield return (own, "eigene Einstellung");
        if (site is { } s && Own(Site, s) is { } bySite) yield return (bySite, $"Standort „{siteName}“");
        if (customer is { } c && Own(Customer, c) is { } byCustomer) yield return (byCustomer, $"Kunde „{customerName}“");
    }

    private static ScheduleZone Pick(IEnumerable<(ZoneRule Rule, string From)> levels, TimeZoneInfo? device)
    {
        var unknown = false;
        foreach (var (rule, from) in levels)
        {
            if (rule.Zone is { } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return new(zone, from, Unknown: unknown);
            if (device is not null) return new(device, from, FromDevice: true);
            unknown = true;
        }
        return new(TimeZoneInfo.Local, ServerDefault, Unknown: unknown);
    }

    public static TimeZoneInfo? DeviceZone(string? reported)
        => reported?.Split(" (UTC")[0] is { Length: > 0 } name && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? zone : null;

    /// <summary>
    /// Ortszeit in einen Zeitpunkt umrechnen. Fällt sie in die übersprungene Stunde der Sommerzeit, gilt die nächste gültige Minute. Gibt es sie
    /// im Herbst zweimal, gilt die erste.
    /// </summary>
    public static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) local = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0).AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

/// <summary>Ob die Verfügbarkeit eines Arbeitsplatzes im Verlauf zu sehen ist (ab 0.70.2). Server sind immer zu sehen.</summary>
public sealed record AvailabilityRule : IScopedRule<AvailabilityRule>
{
    public bool Show { get; init; } = true;
    [JsonIgnore] public bool Enabled => Show;
    public AvailabilityRule Clean() => this;
}

/// <summary>Verfügbarkeit von Workstations und Notebooks je Kunde, Standort und Gerät zeigen oder ausblenden. Aufgezeichnet wird sie weiter.</summary>
public sealed class AvailabilityRules() : ScopedRules<AvailabilityRule>("availability")
{
    public bool Shows(string? type, Guid agent, Guid? site, Guid? customer)
        => type == "Server" || (Own(Device, agent) ?? (site is { } s ? Own(Site, s) : null) ?? (customer is { } c ? Own(Customer, c) : null) ?? Global).Show;
    public bool Shows(AgentEntity a) => Shows(a.EffectiveDeviceType, a.Id, a.SiteId, a.Site?.CustomerId);
}
