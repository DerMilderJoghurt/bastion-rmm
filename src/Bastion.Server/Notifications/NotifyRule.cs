using System.Globalization;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Notifications;

/// <param name="Graded">Kommt als Warnung oder kritisch vor, „Ab Zustand“ gilt also dafür.</param>
public sealed record NotifyEvent(string Key, string Label, bool Graded);

/// <summary>Meldungen ohne Check.</summary>
public static class NotifyEvents
{
    /// <summary>Alarm eines Checks. Steht nicht in der Auswahl, dort stehen die Sensoren.</summary>
    public const string Check = "check";
    public const string Offline = "offline", Site = "site", Backup = "backup", Job = "job", Update = "update", Certificate = "certificate", Vulnerability = "vulnerability", Device = "device", Activity = "activity", Baseline = "baseline", Credential = "credential";
    /// <summary>Jemand hat am Gerät „Problem melden“ gedrückt; eine VM, die kein Backup sichert (beide ab 0.114.0).</summary>
    public const string Report = "report", VmBackup = "vm-backup";

    public static readonly IReadOnlyList<NotifyEvent> All =
    [
        new(Report, "Benutzer meldet ein Problem", false), new(Offline, "Gerät offline", true), new(Site, "Standort nicht erreichbar", false), new(Backup, "Sicherung fehlgeschlagen", false), new(VmBackup, "VM ohne Backup", false), new(Job, "Job fehlgeschlagen", false), new(Update, "Update fehlgeschlagen", false),
        new(Certificate, "Zertifikat läuft ab", true), new(Vulnerability, "Neue kritische Schwachstelle", false), new(Device, "Neues Gerät", false), new(Activity, "Activity Feed verändert", false), new(Baseline, "Vorgabe weicht ab", false), new(Credential, "Gespeicherter Zugang läuft ab", true),
    ];
    public static bool Graded(string key) => key == Check || All.Any(e => e.Key == key && e.Graded);
}

/// <summary>Was eine Regel trifft und was dann passiert. Leere Listen heißen „alle“.</summary>
public sealed record NotifyRule
{
    public const string Server = "server", Workstation = "workstation", Network = "network", Cloud = "m365";
    public const string Windows = "windows", Mac = "mac", LinuxServer = "linux-server", LinuxClient = "linux-client";
    public static readonly IReadOnlyList<string> AllSystems = [Windows, Mac, LinuxServer, LinuxClient];
    public const string Reply = "reply", Fresh = "new", Never = "none";
    /// <summary>Kein Ersatzkanal, auch wenn einer eingestellt ist.</summary>
    public const string NoFallback = "none";

    public List<Guid> Customers { get; init; } = [];
    public List<string> Classes { get; init; } = [];
    /// <summary>Betriebssysteme, siehe <see cref="SystemOf"/>.</summary>
    public List<string> Systems { get; init; } = [];
    public List<string> Events { get; init; } = [];
    public List<string> Sensors { get; init; } = [];
    /// <summary>Ist der Check „Skript“ gewählt: nur Checks mit diesen Skripten aus der Bibliothek. Leer = alle.</summary>
    public List<Guid> Scripts { get; init; } = [];
    public List<string> CustomerTags { get; init; } = [];
    public List<string> DeviceTags { get; init; } = [];
    /// <summary>1 = ab Warnung, 2 = nur kritisch.</summary>
    public short Level { get; init; } = 1;

    /// <summary>false = „Nichts senden“: Regeln darunter bekommen die Meldung nicht mehr.</summary>
    public bool Send { get; init; } = true;
    public string Channel { get; init; } = "";
    /// <summary>Leer = wie im Kanal eingetragen.</summary>
    public string To { get; init; } = "";
    /// <summary>An den Hauptkontakt des Kunden, <see cref="To"/> nur, wenn es keinen gibt.</summary>
    public bool Contact { get; init; }
    /// <summary>Leer = wie eingestellt.</summary>
    public string Fallback { get; init; } = "";
    public string FallbackTo { get; init; } = "";
    public string Recovery { get; init; } = Reply;
    /// <summary>Stunden bis zur Erinnerung. null = wie eingestellt, 0 = keine.</summary>
    public int? Remind { get; init; }
    /// <summary>So viele Minuten nach der letzten Nachricht meldet sich dasselbe Problem frühestens wieder.</summary>
    public int Wait { get; init; } = 5;
    public bool Quiet { get; init; } = true;
    public string Subject { get; init; } = "";
    public string Text { get; init; } = "";

    public static NotifyRule Parse(string? json) { try { return JsonSerializer.Deserialize<NotifyRule>(json ?? "{}", JsonSerializerOptions.Web)?.Clean() ?? new(); } catch (JsonException) { return new(); } }
    public string Json() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <summary>Von außen kann überall null stehen.</summary>
    public NotifyRule Clean()
    {
        static List<string> List(List<string>? list) => [.. (list ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => Say(x, 200)).Distinct(StringComparer.OrdinalIgnoreCase).Take(500)];
        static string Say(string? text, int max) => Bastion.Server.Customers.Validation.Clean(text, max).Trim();
        return this with
        {
            Customers = [.. (Customers ?? []).Distinct().Take(5000)], Classes = List(Classes), Systems = List(Systems), Events = List(Events), Sensors = List(Sensors), Scripts = [.. (Scripts ?? []).Distinct().Take(500)], CustomerTags = List(CustomerTags), DeviceTags = List(DeviceTags),
            Channel = Say(Channel, 20), To = Say(To, 2000), Fallback = Say(Fallback, 20), FallbackTo = Say(FallbackTo, 2000), Recovery = Say(Recovery, 20), Subject = Say(Subject, 250), Text = (Text ?? "").Replace("\0", "", StringComparison.Ordinal) is var t && t.Length > 4000 ? t[..4000] : t,
        };
    }

    /// <summary>Alles, was entscheidet, welche Meldungen sie trifft.</summary>
    public string Scope() => JsonSerializer.Serialize(new { Customers, Classes, Systems, Events, Sensors, Scripts, CustomerTags, DeviceTags, Level, Send });

    public string? Problem(NotifySettings settings)
    {
        if (Events.Find(e => NotifyEvents.All.All(x => x.Key != e)) is { } unknown) return $"Die Meldung „{unknown}“ gibt es nicht.";
        if (Classes.Exists(c => c is not (Server or Workstation or Network or Cloud))) return "Geräteklassen sind Server, Workstation, Netzwerkgerät und Microsoft 365.";
        if (Systems.Exists(s => !AllSystems.Contains(s))) return "Systeme sind Windows, Mac, Linux-Server und Linux-Client.";
        if (Scripts.Count > 0 && !Sensors.Contains(ScriptChecks.SensorId, StringComparer.OrdinalIgnoreCase)) return "Einzelne Skripte gehen nur zusammen mit dem Check „Skript“.";
        if (Level is not (1 or 2)) return "Ab Zustand: Möglich sind Warnung und Kritisch.";
        if (!Send) return null;
        if (NotifyChannels.All.All(c => c.Key != Channel)) return "Bitte einen Kanal wählen.";
        if (Contact && !NotifyChannels.IsMail(Channel)) return "Den Hauptkontakt des Kunden erreicht Bastion nur per E-Mail oder Microsoft 365.";
        if (NotifyChannels.Problem(Channel, To, false) is { } to) return $"Empfänger: {to}";
        if (Fallback is not ("" or NoFallback) && (NotifyChannels.All.All(c => c.Key != Fallback) || NotifyChannels.Problem(Fallback, FallbackTo, false) is not null)) return $"Ersatzkanal: {NotifyChannels.Problem(Fallback, FallbackTo, false) ?? "Diesen Kanal gibt es nicht."}";
        if (Recovery is not (Reply or Fresh or Never)) return "Entwarnung: Möglich sind Antwort, neue Nachricht und nicht senden.";
        if (Remind is < 0 or > 720) return "Erinnerung: Möglich sind bis zu 30 Tage.";
        if (Wait is < 0 or > 10080) return "Gleiche Meldung: Möglich sind bis zu 7 Tage.";
        return settings.On(Channel) ? null : $"Der Kanal {NotifyChannels.NameOf(Channel)} ist noch nicht eingeschaltet.";
    }

    /// <summary>Alles, was angegeben ist, muss zugleich passen. Bei Meldungen und Checks reicht ein Treffer.</summary>
    public bool Matches(NotifyIncident i)
    {
        if (NotifyEvents.Graded(i.Event) && i.Level < Level) return false;
        if (Events.Count + Sensors.Count > 0 && !(i.Event == NotifyEvents.Check ? Sensors.Contains(i.Sensor, StringComparer.OrdinalIgnoreCase) && (Scripts.Count == 0 || i.Sensor != ScriptChecks.SensorId || i.Script is { } script && Scripts.Contains(script))
            // Wer Ausfälle bestellt hat, soll auch wissen, wenn der ganze Standort fehlt.
            : Events.Contains(i.Event) || Send && i.Event == NotifyEvents.Site && Events.Contains(NotifyEvents.Offline))) return false;
        if (Customers.Count > 0 && (i.CustomerId is not { } customer || !Customers.Contains(customer))) return false;
        if (CustomerTags.Count > 0 && !CustomerTags.Exists(t => i.CustomerTags.Contains(t, StringComparer.OrdinalIgnoreCase))) return false;
        if (Classes.Count + Systems.Count + DeviceTags.Count == 0) return true;
        // Beim Standort reicht zum Senden ein Gerät. Still bleibt er nur, wenn alle dazu passen.
        return i.Members.Count > 0 && (Send ? i.Members.Any(Fits) : i.Members.All(Fits));
        // Linux mit Desktop steht sonst überall als Server da. Wer „Workstation“ und „Linux-Client“ wählt, meint es trotzdem.
        bool Fits(NotifyMember m) => (Classes.Count == 0 || Classes.Contains(m.Class) || m.System == LinuxClient && Systems.Contains(LinuxClient) && Classes.Contains(Workstation)) && (Systems.Count == 0 || Systems.Contains(m.System)) && (DeviceTags.Count == 0 || DeviceTags.Exists(t => m.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// System eines Geräts mit Agent. Linux ist ein Client, wenn es eine grafische Oberfläche hat, außer jemand hat den Gerätetyp von Hand gesetzt, dann zählt der. Firewalls und NAS sind keins davon.
    /// </summary>
    public static string SystemOf(string? platform, string? type, string? chosen, bool desktop) => platform switch
    {
        "windows" => Windows, "macos" => Mac,
        "linux" or "freebsd" => AgentEntity.TypeOf(platform, type, chosen) switch { NetworkDevices.NetworkDeviceKinds.AgentClass => "", "Server" when !(desktop && string.IsNullOrEmpty(chosen)) => LinuxServer, _ => LinuxClient },
        _ => "",
    };

    /// <summary>Welche Regeln senden: von oben nach unten, bis eine „Nichts senden“ sagt.</summary>
    /// <param name="rules">Nur eingeschaltete, in ihrer Reihenfolge.</param>
    public static IEnumerable<T> Walk<T>(IEnumerable<(T Entity, NotifyRule Rule)> rules, NotifyIncident incident)
    {
        foreach (var (entity, rule) in rules)
        {
            if (!rule.Matches(incident)) continue;
            if (!rule.Send) yield break;
            yield return entity;
        }
    }
}

/// <param name="Class">Siehe <see cref="NotifyRule.Classes"/>.</param>
/// <param name="System">Siehe <see cref="NotifyRule.SystemOf"/>. Leer = keins davon, etwa ein Switch.</param>
public sealed record NotifyMember(string Class, IReadOnlyCollection<string> Tags, string System = "");

/// <summary>Ein Vorfall, auf den Regeln passen können.</summary>
/// <param name="Key">Dieser eine Vorfall.</param>
/// <param name="Source">Dasselbe Problem am selben Gerät, auch wenn es wiederkommt.</param>
/// <param name="Lasting">Hält an, bis er vorbei ist. Sonst ein einmaliges Ereignis.</param>
public sealed record NotifyIncident(string Event, string Key, string Source, short Level, string Title, string Detail, DateTimeOffset At, bool Lasting)
{
    public string Check { get; init; } = "";
    public string Sensor { get; init; } = "";
    /// <summary>Beim Check „Skript“ das Skript aus der Bibliothek.</summary>
    public Guid? Script { get; init; }
    /// <summary>Jemand hat den Alarm übernommen oder zurückgestellt.</summary>
    public bool Handled { get; init; }
    /// <summary>Gerät oder alle Geräte des Standorts sind in Wartung.</summary>
    public bool Maintained { get; init; }
    /// <summary>Gehört zum Ausfall dieses Standorts und meldet sich nicht einzeln.</summary>
    public string? Behind { get; init; }
    /// <summary>So viele Stunden liegen mindestens zwischen zwei Erinnerungen, 0 = keine.</summary>
    public int RemindFrom { get; init; }
    public Guid? DeviceId { get; init; }
    public bool Network { get; init; }
    public bool Cloud { get; init; }
    public Guid? SiteId { get; init; }
    public Guid? CustomerId { get; init; }
    public string Device { get; init; } = "";
    public string Site { get; init; } = "";
    public string Customer { get; init; } = "";
    public IReadOnlyCollection<string> CustomerTags { get; init; } = [];
    /// <summary>Das Gerät, beim Standort alle seine Geräte.</summary>
    public IReadOnlyList<NotifyMember> Members { get; init; } = [];
}

/// <summary>Zusammenfassen, Ruhezeiten, Standort, Wartung und Erinnerung (ab 0.112.0). Eine Regel kann bei Ruhezeit und Erinnerung abweichen.</summary>
public sealed record NotifyTiming
{
    private const string Key = "notifications.timing";
    public static readonly IReadOnlyList<int> SecondChoices = [30, 60, 120, 300], RemindChoices = [1, 2, 4, 8, 24];

    public bool Collect { get; init; } = true;
    /// <summary>Ab so vielen Meldungen entsteht eine gemeinsame Nachricht.</summary>
    public int CollectFrom { get; init; } = 3;
    public int CollectSeconds { get; init; } = 60;

    /// <summary>Ab Werk aus: Wer sie nicht kennt, wartet sonst nachts vergeblich auf Warnungen.</summary>
    public bool Quiet { get; init; }
    public TimeOnly QuietFrom { get; init; } = new(22, 0);
    public TimeOnly QuietTo { get; init; } = new(7, 0);
    /// <summary>Ganze Tage, 0 = Sonntag.</summary>
    public List<int> QuietDays { get; init; } = [6, 0];
    /// <summary>Was bis zum Ende schon vorbei ist, steht kurz in der Sammelnachricht.</summary>
    public bool QuietSolved { get; init; } = true;

    public bool Site { get; init; } = true;
    public int SiteFrom { get; init; } = 2;
    public bool Maintenance { get; init; } = true;
    public bool Remind { get; init; } = true;
    public int RemindHours { get; init; } = 4;

    public string? Problem() => CollectFrom is < 2 or > 1000 ? "Zusammenfassen: Möglich sind 2 bis 1000 Meldungen." : CollectSeconds is < 10 or > 3600 ? "Zusammenfassen: Möglich sind 10 Sekunden bis 1 Stunde."
        : QuietDays.Exists(d => d is < 0 or > 6) || QuietDays.Distinct().Count() > 6 ? "Ruhezeiten: Mindestens ein Tag muss frei bleiben, sonst käme die Sammelnachricht nie."
        : SiteFrom is < 2 or > 1000 ? "Standort: Möglich sind 2 bis 1000 Geräte." : RemindHours is < 1 or > 720 ? "Erinnerung: Möglich sind 1 Stunde bis 30 Tage." : null;

    /// <returns>Ende der Ruhezeit, null = gerade ist keine.</returns>
    public DateTimeOffset? QuietUntil(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!Quiet) return null;
        var start = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var at = start;
        // Auf die Nacht folgt vielleicht ein ganzer Tag und danach wieder eine Nacht.
        for (var i = 0; i < 20; i++)
        {
            var time = TimeOnly.FromDateTime(at);
            if (QuietDays.Contains((int)at.DayOfWeek)) at = at.Date.AddDays(1);
            else if (QuietFrom < QuietTo ? time >= QuietFrom && time < QuietTo : QuietFrom != QuietTo && time < QuietTo) at = at.Date + QuietTo.ToTimeSpan();
            else if (QuietFrom > QuietTo && time >= QuietFrom) at = at.Date.AddDays(1);
            else break;
        }
        if (at == start) return null;
        // Diese Uhrzeit kann bei der Umstellung auf Sommerzeit fehlen.
        while (zone.IsInvalidTime(at)) at = at.AddMinutes(30);
        return new DateTimeOffset(at, zone.GetUtcOffset(at)).ToUniversalTime();
    }

    public static async Task<NotifyTiming> LoadAsync(BastionDbContext db, CancellationToken ct)
    {
        try { return await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json ? JsonSerializer.Deserialize<NotifyTiming>(json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    public async Task SaveAsync(BastionDbContext db, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(this);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Für den Activity Feed.</summary>
    public string Summary()
    {
        static string On(bool on, string more) => on ? more : "aus";
        var days = CultureInfo.GetCultureInfo("de-DE").DateTimeFormat;
        return $"Zusammenfassen {On(Collect, $"ab {CollectFrom}")}, Ruhezeiten {On(Quiet, $"{QuietFrom:HH\\:mm} bis {QuietTo:HH\\:mm}{string.Concat(QuietDays.Select(d => $" {days.GetAbbreviatedDayName((DayOfWeek)d)}"))}")}, Standort {On(Site, $"ab {SiteFrom}")}, Wartung {On(Maintenance, "still")}, Erinnerung {On(Remind, $"alle {RemindHours} h")}";
    }
}
