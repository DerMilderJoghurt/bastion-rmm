using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Jobs;

/// <summary>Vorgaben für Jobs aus Einstellungen → Überwachung → Jobs (ab 0.100.0). Wie lange der Verlauf bleibt, steht bei der Aufbewahrung.</summary>
public sealed class JobSettings
{
    private const string BootKey = "jobs.bootdelay", CatchUpKey = "jobs.catchup", AlarmKey = "jobs.alarm", WarnKey = "jobs.alarm.warning", RegionKey = "jobs.holidays", DaysKey = "jobs.holidays.own";
    public const int DefaultBootDelay = 120, DefaultCatchUp = 7 * JobPlan.Day;
    public static readonly IReadOnlyList<int> Delays = [0, 30, 60, 120, 300, 600, 900], CatchUps = [240, JobPlan.Day, 3 * JobPlan.Day, 7 * JobPlan.Day];

    /// <summary>Sekunden nach dem Start des Geräts, bis Jobs „beim Systemstart“ laufen. Gilt für alle ohne eigene Angabe.</summary>
    public int BootDelay { get; private set; } = DefaultBootDelay;
    /// <summary>Womit ein neuer Job vorbelegt ist: so viele Minuten nachholen und welcher Alarm.</summary>
    public int CatchUp { get; private set; } = DefaultCatchUp;
    public string Alarm { get; private set; } = JobRules.Warning;
    public string WarnAlarm { get; private set; } = JobRules.Warning;

    /// <summary>Feiertage: Region und eigene Tage (ab 0.113.0).</summary>
    public string Region { get; private set; } = JobHolidays.NoRegion;
    public string OwnDays { get; private set; } = "";
    /// <summary>Ohne Angaben gibt es keine Feiertage, dann wäre „Nur an Feiertagen“ nie.</summary>
    public bool Holidays => Region.Length > 0 || OwnDays.Length > 0;

    public static string? HolidayProblem(string region, string? own) => !JobHolidays.Regions.Any(r => r.Key == region) ? "Diese Region gibt es nicht." : JobHolidays.Read(own) is var (days, wrong) && wrong is not null ? $"„{wrong}“ ist kein Tag. Schreib ihn so: 24.12. oder 24.12.2026"
        : days.Count > JobHolidays.MaxOwn ? $"Es gehen höchstens {JobHolidays.MaxOwn} eigene Tage." : null;

    public async Task SaveHolidaysAsync(BastionDbContext db, string region, string own, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (RegionKey, region), (DaysKey, own) })
        {
            if (await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct) is not { } row) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value;
        }
        await db.SaveChangesAsync(ct);
        SetHolidays(region, own);
    }

    internal void SetHolidays(string region, string own)
    {
        if (HolidayProblem(region, own) is not null) return;
        (Region, OwnDays) = (region, own);
        JobHolidays.IsHoliday = JobHolidays.Calendar(region, own);
    }

    public static string DelayText(int seconds) => seconds switch { 0 => "Sofort", 1 => "1 Sekunde", 60 => "1 Minute", _ when seconds % 3600 == 0 => JobPlan.Span(seconds / 60), _ when seconds % 60 == 0 => $"{seconds / 60} Minuten", _ => $"{seconds} Sekunden" };

    public static string? Problem(int bootDelay, int catchUp, string alarm)
        => bootDelay is < 0 or > JobPlan.MaxBootDelay ? "Die Verzögerung nach dem Start darf höchstens 24 Stunden sein." : catchUp is < 5 or > JobPlan.MaxCatchUp ? "Nachholen geht zwischen 5 Minuten und 31 Tagen."
            : alarm is not (JobRules.NoAlarm or JobRules.Warning or JobRules.Critical) ? "Diesen Alarm gibt es nicht." : null;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var values = await db.Settings.AsNoTracking().Where(s => s.Key == BootKey || s.Key == CatchUpKey || s.Key == AlarmKey || s.Key == WarnKey || s.Key == RegionKey || s.Key == DaysKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        int Number(string key, int normal) => int.TryParse(values.GetValueOrDefault(key), CultureInfo.InvariantCulture, out var n) ? n : normal;
        Set(Number(BootKey, DefaultBootDelay), Number(CatchUpKey, DefaultCatchUp), values.GetValueOrDefault(AlarmKey) ?? JobRules.Warning, values.GetValueOrDefault(WarnKey) ?? JobRules.Warning);
        SetHolidays(values.GetValueOrDefault(RegionKey) ?? "", values.GetValueOrDefault(DaysKey) ?? "");
    }

    public async Task SaveAsync(BastionDbContext db, int bootDelay, int catchUp, string alarm, string warnAlarm, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (BootKey, bootDelay.ToString(CultureInfo.InvariantCulture)), (CatchUpKey, catchUp.ToString(CultureInfo.InvariantCulture)), (AlarmKey, alarm), (WarnKey, warnAlarm) })
        {
            if (await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct) is not { } row) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value;
        }
        await db.SaveChangesAsync(ct);
        Set(bootDelay, catchUp, alarm, warnAlarm);
    }

    internal void Set(int bootDelay, int catchUp, string alarm, string warnAlarm = JobRules.Warning)
    {
        if (Problem(bootDelay, catchUp, alarm) is null && Problem(bootDelay, catchUp, warnAlarm) is null) (BootDelay, CatchUp, Alarm, WarnAlarm) = (bootDelay, catchUp, alarm, warnAlarm);
    }
}
