using System.Globalization;
using Bastion.Server.Assignments;
using Bastion.Server.Data;

namespace Bastion.Server.Customers;

/// <summary>Wann eine Wartung gilt (ab 0.83.0) und für wen (ab 0.97.2). Hier wird nur gerechnet, <see cref="MaintenanceService"/> setzt es um.</summary>
public static class MaintenanceWindows
{
    public const string Once = "once", Daily = "daily", Weekly = "weekly", Monthly = "monthly", Standby = "standby";
    public const string Manual = "manual", Rule = "rule", Update = "update", Job = "job";
    public const string Active = "active", Recurring = "recurring", Planned = "planned", Ended = "ended", Off = "off";

    public static readonly IReadOnlyList<(string Key, string Label)> Kinds = [(Once, "Einmalig"), (Daily, "Täglich"), (Weekly, "Wöchentlich"), (Monthly, "Monatlich"), (Standby, "Hot Standby")];
    public static readonly IReadOnlyList<(string Key, string Label)> Origins = [(Manual, "Manuell"), (Rule, "Regel"), (Update, "Update-Neustart"), (Job, "Job")];
    public static readonly IReadOnlyList<(string Key, string Label)> States = [(Active, "Aktiv"), (Standby, "Hot Standby"), (Recurring, "Wiederkehrend"), (Planned, "Geplant"), (Ended, "Beendet"), (Off, "Ausgeschaltet")];
    public static string Label(IEnumerable<(string Key, string Label)> of, string key) => of.FirstOrDefault(x => x.Key == key).Label ?? key;

    public const int EveryDay = 127, MinMinutes = 5, MaxMinutes = 24 * 60, MaxPerTarget = 50, MaxMonthDay = 28, MaxName = 100, MaxDescription = 1000;
    /// <summary>Ende einer Wartung ohne Ende. In der Datenbank bleibt der Wert genau so, auf Mikrosekunden gerundet wäre er jedes Mal ein anderer.</summary>
    public static readonly DateTimeOffset Forever = new(9998, 12, 31, 0, 0, 0, TimeSpan.Zero);
    /// <summary>So lange muss ein Gerät gefehlt haben, damit seine Rückkehr Hot Standby beendet. Ein Neustart ist kürzer.</summary>
    public static readonly TimeSpan Absence = TimeSpan.FromMinutes(15);
    /// <summary>So lange bleibt ein zurückgekehrtes Gerät noch in Wartung, bis seine Dienste laufen.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(5);
    /// <summary>Länger unterdrückt ein Update-Neustart keinen Alarm.</summary>
    public static readonly TimeSpan UpdateLimit = TimeSpan.FromMinutes(60);
    private static readonly string[] Names = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    public static bool Repeats(string kind) => kind is Daily or Weekly or Monthly;

    public static string DaysText(int days) => (days & EveryDay) switch { EveryDay => "Täglich", 31 => "Montag bis Freitag", 96 => "Am Wochenende", var d => string.Join(", ", Names.Where((_, i) => (d & 1 << i) != 0)) };
    public static string TimeText(int minute) => string.Create(CultureInfo.InvariantCulture, $"{minute / 60:00}:{minute % 60:00}");
    /// <summary>Wiederkehrende in Worten, zum Beispiel „Montag bis Freitag 22:00 bis 23:00“.</summary>
    public static string Text(MaintenanceWindowEntity w) => w.Kind switch
    {
        Once => w.EndUtc is null ? "Bis auf Weiteres" : "Einmalig",
        Standby => "Bis das Gerät wieder online ist",
        _ => $"{(w.Kind == Monthly ? $"Am {w.MonthDay}. im Monat" : DaysText(w.Kind == Daily ? EveryDay : w.Days))} {TimeText(w.StartMinute)} bis {TimeText((w.StartMinute + w.Minutes) % (24 * 60))}",
    };

    public static string? Problem(MaintenanceWindowEntity w)
        => string.IsNullOrWhiteSpace(w.Name) ? "Bitte einen Namen angeben." : w.Kind switch
        {
            Standby => null,
            Once => w.StartUtc is null ? "Bitte einen gültigen Beginn angeben." : w.EndUtc <= w.StartUtc ? "Das Ende muss nach dem Beginn liegen." : null,
            Weekly when (w.Days & EveryDay) == 0 || w.Days is < 0 or > EveryDay => "Bitte mindestens einen Wochentag wählen.",
            Monthly when w.MonthDay is < 1 or > MaxMonthDay => $"Der Tag im Monat liegt zwischen 1 und {MaxMonthDay}.",
            Daily or Weekly or Monthly => w.StartMinute is < 0 or >= 24 * 60 ? "Bitte einen gültigen Beginn angeben." : w.Minutes is < MinMinutes or > MaxMinutes ? $"Die Dauer liegt zwischen {MinMinutes} Minuten und 24 Stunden." : null,
            _ => "Diese Art von Wartung gibt es nicht.",
        };

    // ---------- Zeiten ----------

    public readonly record struct Slot(DateTimeOffset Start, DateTimeOffset End);

    /// <summary>Alle Fenster ab gestern, das früheste zuerst. Monatliche liegen bis zu einem Monat auseinander.</summary>
    private static IEnumerable<Slot> Around(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (!Repeats(w.Kind))
        {
            if (w.StartUtc is { } from) yield return new(from, w.Kind == Once ? w.EndUtc ?? Forever : Forever);
            yield break;
        }
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        for (var i = -1; i <= 62; i++)
        {
            var day = today.AddDays(i);
            if (w.Kind == Weekly && (w.Days & 1 << ((int)day.DayOfWeek + 6) % 7) == 0 || w.Kind == Monthly && day.Day != w.MonthDay) continue;
            var start = ScheduleZones.ToUtc(day.AddMinutes(w.StartMinute), zone);
            yield return new(start, start.AddMinutes(w.Minutes));
        }
    }

    /// <summary>Das laufende Fenster, ohne auf Schalter und vorzeitiges Ende zu achten. <paramref name="ahead"/> früher gilt es schon, sonst träfe der Neustart zur vollen Stunde noch auf wache Alarme.</summary>
    public static Slot? Running(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now, TimeSpan ahead = default)
        => Around(w, zone, now).Where(x => x.Start - ahead <= now && x.End > now).Select(x => (Slot?)x).FirstOrDefault();

    /// <summary>Was gerade wirklich gilt.</summary>
    /// <param name="skip">Vorzeitig beendet, siehe <see cref="MaintenanceWindowEntity.SkipUntilUtc"/>.</param>
    public static Slot? Current(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now, TimeSpan ahead = default, DateTimeOffset? skip = null)
    {
        if (!w.Enabled || w.EndedUtc is not null || Running(w, zone, now, ahead) is not { } slot) return null;
        return Repeats(w.Kind) && (w.SkipUntilUtc > slot.Start || skip > slot.Start) ? null : slot;
    }

    public static DateTimeOffset? Next(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now)
        => w.Enabled && w.EndedUtc is null ? Around(w, zone, now).Where(x => x.Start > now).Select(x => (DateTimeOffset?)x.Start).FirstOrDefault() : null;

    /// <summary>Wann es zu Ende ging, null = noch nicht.</summary>
    public static DateTimeOffset? Over(MaintenanceWindowEntity w, DateTimeOffset now) => w.EndedUtc ?? (w.Kind == Once && w.EndUtc <= now ? w.EndUtc : null);

    public static string State(MaintenanceWindowEntity w, TimeZoneInfo zone, DateTimeOffset now)
        => Over(w, now) is not null ? Ended : !w.Enabled ? Off : w.Kind == Standby ? Standby : Current(w, zone, now) is not null ? Active : Repeats(w.Kind) ? Recurring : Planned;

    // ---------- Für wen ----------

    /// <param name="Online">null = Bastion weiß es gerade nicht.</param>
    /// <param name="Rebooted">Nur Geräte mit Agent: Hat sich seit dem angekündigten Neustart wieder gemeldet.</param>
    public sealed record Device(Guid Id, bool Network, string Name, Guid? Site, string? SiteName, Guid? Customer, string? CustomerName, TimeZoneInfo Zone, bool? Online = null, DateTimeOffset? LastSeen = null, bool Rebooted = true)
    {
        public string Href => Network ? $"/network-devices/{Id}" : $"/devices/{Id}";
    }

    /// <summary>Gilt nicht für einen Kunden oder Standort, sondern nur für einzelne Geräte.</summary>
    public static bool Selected(MaintenanceWindowEntity w) => w.CustomerId is null && w.SiteId is null;

    /// <summary>Alle Geräte, für die das Fenster gedacht ist, auch schon herausgenommene.</summary>
    public static IEnumerable<Device> Members(MaintenanceWindowEntity w, IReadOnlyCollection<Device> all)
    {
        if (!Selected(w)) return all.Where(d => w.CustomerId is { } c ? d.Customer == c : d.Site == w.SiteId);
        var ids = w.Devices.Select(r => r.Device).ToHashSet();
        return all.Where(d => ids.Contains(d.Id));
    }

    /// <summary>Gilt das Fenster für jedes Gerät dort gleich, reicht ein Eintrag am Kunden oder Standort. Sonst steht die Wartung an jedem Gerät einzeln.</summary>
    /// <param name="zone">Zeitzone des Kunden oder Standorts.</param>
    public static bool Whole(MaintenanceWindowEntity w, IEnumerable<Device> members, TimeZoneInfo zone, DateTimeOffset now)
        => !Selected(w) && !w.UntilBack && w.Kind != Standby && !w.Devices.Exists(d => d.LeftUtc is not null || d.SkipUntilUtc > now) && (!Repeats(w.Kind) || members.All(d => d.Zone.HasSameRules(zone)));

    public enum Level { Customer, Site, Agent, Network }
    public readonly record struct Target(Level Level, Guid Id);

    /// <summary>Was an einem Kunden, Standort oder Gerät stehen soll.</summary>
    /// <param name="From">Alle Fenster, die es gerade in Wartung halten.</param>
    public sealed record Wanted(DateTimeOffset Until, bool Paused, MaintenanceWindowEntity Window, IReadOnlyList<MaintenanceWindowEntity> From);

    /// <summary>Überschneiden sich mehrere, gilt das späteste Ende. Checks ruhen, sobald eines sie ruhen lässt.</summary>
    /// <param name="zoneOf">Zeitzone von Kunde und Standort.</param>
    public static Dictionary<Target, Wanted> Plan(IEnumerable<MaintenanceWindowEntity> windows, IReadOnlyCollection<Device> devices, Func<MaintenanceWindowEntity, TimeZoneInfo> zoneOf, DateTimeOffset now, TimeSpan ahead)
    {
        Dictionary<Target, List<(DateTimeOffset End, MaintenanceWindowEntity Window)>> hits = [];
        void Add(Target target, Slot? slot, MaintenanceWindowEntity w)
        {
            if (slot is { } s) (hits.TryGetValue(target, out var list) ? list : hits[target] = []).Add((s.End, w));
        }
        foreach (var w in windows.Where(w => w.Enabled && Over(w, now) is null))
        {
            var members = Members(w, devices).ToList();
            var zone = zoneOf(w);
            if (Whole(w, members, zone, now)) { Add(w.CustomerId is { } c ? new(Level.Customer, c) : new(Level.Site, w.SiteId!.Value), Current(w, zone, now, ahead), w); continue; }
            var rows = w.Devices.ToDictionary(r => r.Device);
            foreach (var d in members)
                if (rows.GetValueOrDefault(d.Id) is var row && row?.LeftUtc is null) Add(new(d.Network ? Level.Network : Level.Agent, d.Id), Current(w, d.Zone, now, ahead, row?.SkipUntilUtc), w);
        }
        return hits.ToDictionary(h => h.Key, h => h.Value.MaxBy(x => x.End) is var last ? new Wanted(last.End, h.Value.Exists(x => x.Window.PauseChecks), last.Window, [.. h.Value.Select(x => x.Window)]) : null!);
    }

    /// <summary>Schreibt mit, ob ein Gerät fehlt und wieder da ist. Nur für Fenster, die mit der Rückkehr enden.</summary>
    /// <param name="serverStart">Vorher weiß Bastion nicht, ob das Gerät da war.</param>
    /// <returns>true = das Gerät verlässt die Wartung jetzt.</returns>
    public static bool Track(MaintenanceWindowEntity w, MaintenanceWindowDeviceEntity row, Device d, DateTimeOffset now, DateTimeOffset serverStart)
    {
        if (row.LeftUtc is not null || d.Online is not { } online) return false;
        if (!online)
        {
            row.BackUtc = null;
            row.AwayUtc ??= new[] { d.LastSeen ?? now, w.StartUtc ?? now, serverStart }.Max();
            return false;
        }
        if (row.BackUtc is null)
        {
            // Ein angekündigter Neustart kann so schnell gehen, dass er zwischen zwei Durchläufen liegt.
            var back = w.UntilBack ? d.Rebooted : row.AwayUtc is { } away && now - away >= Absence;
            if (!back) { if (!w.UntilBack) row.AwayUtc = null; return false; }
            row.BackUtc = now;
        }
        if (now - row.BackUtc < Settle) return false;
        row.LeftUtc = now;
        return true;
    }
}
