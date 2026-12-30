using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;

namespace Bastion.Server.Jobs;

/// <summary>Ein Job, so wie ihn Formular und API schicken. Was fehlt, bleibt beim Ändern, wie es ist, und nimmt beim Anlegen die Vorgabe.</summary>
public sealed record JobInput
{
    /// <summary>Leer = neu anlegen.</summary>
    public Guid? Job { get; init; }
    [AsIs] public string? Name { get; init; }
    [AsIs] public string? Description { get; init; }
    public bool? Enabled { get; init; }
    public string? Kind { get; init; }
    /// <summary>Gilt immer im Ganzen.</summary>
    public JobOptions? Options { get; init; }
    public IReadOnlyList<Guid>? Assignments { get; init; }
    public IReadOnlyList<Guid>? Devices { get; init; }
    /// <summary>Gilt immer im Ganzen.</summary>
    public JobTime? Plan { get; init; }
    public string? Alarm { get; init; }
    /// <summary>Alarm, wenn der Lauf mit einer Warnung endet.</summary>
    public string? WarnAlarm { get; init; }
    public int? Retry { get; init; }
    /// <summary>An Feiertagen: leer = egal, skip = nicht, only = nur dann.</summary>
    public string? Holidays { get; init; }
    /// <summary>Vorher absichern: leer = nein, point = Wiederherstellungspunkt, snapshot = Snapshot der VM.</summary>
    public string? Secure { get; init; }
    /// <summary>false = alle Geräte auf einmal, auch wenn <see cref="Waves"/> gesetzt ist.</summary>
    public bool? InWaves { get; init; }
    public JobWaves? Waves { get; init; }

    public static JobInput Of(JobEntity j) => new()
    {
        Holidays = j.Holidays, Secure = j.Secure, InWaves = j.WavesJson is not null, Waves = JobWaves.Of(j), Job = j.Id, Name = j.Name, Description = j.Description, Enabled = j.Enabled, Kind = j.Kind, Options = ScriptJobs.Mask(JobRules.Options(j)), Assignments = j.Rules, Devices = j.Devices, Plan = JobTime.Of(j), Alarm = j.Alarm, WarnAlarm = j.WarnAlarm, Retry = j.RetryMinutes,
    };

    /// <summary>Überträgt die Angaben. Ob der Job danach gültig ist, prüft <see cref="JobRules.Problem"/>.</summary>
    /// <returns>Der Fehler, wenn eine Angabe nicht zu lesen ist.</returns>
    public string? Apply(JobEntity j, JobSettings settings)
    {
        j.Name = Clean(Name) ?? j.Name;
        j.Description = Clean(Description) ?? j.Description;
        j.Enabled = Enabled ?? j.Enabled;
        if (Kind is not null && Kind != j.Kind)
        {
            if (Options is null) j.OptionsJson = "{}";
            j.Kind = Kind;
        }
        if (Options is not null || j.OptionsJson == "{}") j.OptionsJson = JobRules.ToJson(JobRules.Clean(j.Kind, Options ?? new()));
        if (Assignments is not null) j.Rules = [.. Assignments.Distinct()];
        if (Devices is not null) j.Devices = [.. Devices.Distinct()];
        (j.Alarm, j.WarnAlarm, j.RetryMinutes) = (Alarm ?? j.Alarm, WarnAlarm ?? j.WarnAlarm, Retry ?? j.RetryMinutes);
        (j.Holidays, j.Secure) = (Holidays ?? j.Holidays, Secure ?? j.Secure);
        if (InWaves == false) j.WavesJson = null;
        else if (Waves is not null) j.WavesJson = System.Text.Json.JsonSerializer.Serialize(Waves with { Devices = [.. (Waves.Devices ?? []).Distinct()] }, System.Text.Json.JsonSerializerOptions.Web);
        else if (InWaves == true) j.WavesJson ??= System.Text.Json.JsonSerializer.Serialize(new JobWaves(), System.Text.Json.JsonSerializerOptions.Web);
        return Plan?.Apply(j, settings);
    }

    private static string? Clean(string? text) => text is null ? null : Bastion.Shared.Contracts.CleanText.Of(text)!.Trim();
}

/// <summary>Zeitplan eines Jobs in lesbarer Form. Alle Zeiten gelten in der Ortszeit des Geräts.</summary>
public sealed record JobTime
{
    /// <summary>timed, every, once, device oder none.</summary>
    public string Schedule { get; init; } = JobPlan.Timed;
    /// <summary>„03:00“, mehrere sind möglich.</summary>
    public IReadOnlyList<string>? Times { get; init; }
    /// <summary>daily, weekly, monthly, quarterly oder yearly.</summary>
    public string? Repeat { get; init; }
    /// <summary>Wochentage als Summe: Montag 1, Dienstag 2, Mittwoch 4, Donnerstag 8, Freitag 16, Samstag 32, Sonntag 64.</summary>
    public int? Days { get; init; }
    /// <summary>1 bis 31. Gibt es den Tag nicht, zählt der letzte des Monats.</summary>
    public int? Day { get; init; }
    /// <summary>0 = am Tag <see cref="Day"/>, 1 bis 4 = der wievielte Wochentag im Monat, 5 = der letzte.</summary>
    public int? Week { get; init; }
    /// <summary>Vierteljährlich 1 bis 3, jährlich 1 bis 12.</summary>
    public int? Month { get; init; }
    /// <summary>Abstand in Minuten.</summary>
    public int? Every { get; init; }
    public bool? FromBoot { get; init; }
    /// <summary>Einmalig: Datum und Uhrzeit.</summary>
    public DateTime? At { get; init; }
    /// <summary>Einmal je Gerät: frühestens ab.</summary>
    public DateTime? First { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public bool? AtBoot { get; init; }
    /// <summary>Sekunden nach dem Start, leer = wie in den Einstellungen.</summary>
    public int? BootDelay { get; init; }
    /// <summary>So viele Minuten nachholen, 0 = nicht.</summary>
    public int? CatchUp { get; init; }

    private static string? Clock(int? minutes) => minutes is { } m ? MaintenanceWindows.TimeText(m) : null;

    public static JobTime Of(JobEntity j) => new()
    {
        Schedule = j.Schedule, Times = [.. j.Times.Order().Select(MaintenanceWindows.TimeText)], Repeat = j.Repeat, Days = j.Days, Day = j.MonthDay, Week = j.MonthWeek, Month = j.Month, Every = j.Every, FromBoot = j.FromBoot, At = j.OnceAt, First = j.FirstAt,
        From = Clock(j.WindowFrom), To = Clock(j.WindowTo), AtBoot = j.AtBoot, BootDelay = j.BootDelay, CatchUp = j.CatchUp,
    };

    internal string? Apply(JobEntity j, JobSettings settings)
    {
        var times = (Times ?? []).Select(t => FixedTime.Parse(t)).ToList();
        if (Schedule == JobPlan.Timed && times.Contains(null)) return "Bitte die Uhrzeiten so angeben: 03:00.";
        var (from, to) = (FixedTime.Parse(From), FixedTime.Parse(To));
        if (From is { Length: > 0 } && from is null || To is { Length: > 0 } && to is null) return "Bitte die Uhrzeiten so angeben: 03:00.";
        j.Schedule = Schedule;
        j.Times = Schedule == JobPlan.Timed ? [.. times.OfType<int>().Order()] : [];
        (j.Repeat, j.MonthDay, j.MonthWeek, j.Month) = (Repeat ?? JobPlan.Weekly, Day ?? 1, Week ?? 0, Month ?? 1);
        j.Days = Days ?? (Schedule == JobPlan.Every ? MaintenanceWindows.EveryDay : 0);
        (j.Every, j.FromBoot) = (Every ?? 240, Schedule == JobPlan.Every && FromBoot == true);
        j.OnceAt = Schedule == JobPlan.Once ? Bare(At) : null;
        var each = Schedule == JobPlan.Device;
        (j.FirstAt, j.WindowFrom, j.WindowTo) = (each ? Bare(First) : null, each ? from : null, each ? to : null);
        // „Einmal je Gerät“ wartet ohnehin, bis das Gerät da ist.
        j.AtBoot = !each && AtBoot == true;
        j.BootDelay = j.AtBoot ? BootDelay : null;
        j.CatchUp = Schedule is JobPlan.None or JobPlan.Device ? 0 : CatchUp ?? (j.Kind == JobKinds.Power ? 0 : settings.CatchUp);
        return null;
    }

    private static DateTime? Bare(DateTime? at) => at is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : null;
}
