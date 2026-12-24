using System.Text.Json.Serialization;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Shared;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Wie oft Bastion ein Gerät von selbst auf Schwachstellen scannt (ab 0.70.1). Vorher gab es nur täglich oder gar nicht.</summary>
public sealed record ScanPlan : IScopedRule<ScanPlan>
{
    public const int DefaultHours = 24, MaxHours = 365 * 24;
    public static readonly int[] Choices = [0, 1, 2, 3, 6, 8, 12, 24, 72, 168, 720];

    /// <summary>Abstand in Stunden, 0 = nie von selbst.</summary>
    public int Hours { get; init; } = DefaultHours;
    /// <summary>Zeitfenster in vollen Stunden, nach der Zeitzone für Zeitpläne (ab 0.70.2, vorher nach der Uhr des Geräts). Beide gleich = jederzeit.</summary>
    public int From { get; init; }
    public int To { get; init; }

    /// <summary>Feste Uhrzeit als Minute des Tages statt eines Zeitfensters (ab 0.70.4), erst ab täglichem Abstand.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? At { get; init; }
    public bool CatchUp { get; init; } = true;

    [JsonIgnore] public bool Enabled => Hours > 0;
    [JsonIgnore] public bool Anytime => From == To;

    public ScanPlan Clean()
    {
        var hours = Math.Clamp(Hours, 0, MaxHours);
        if (At is >= 0 and < 1440 && hours >= FixedTime.MinHours) return new() { Hours = hours, At = At, CatchUp = CatchUp };
        var ok = hours > 0 && From is >= 0 and <= 23 && To is >= 0 and <= 23;
        return new() { Hours = hours, From = ok && From != To ? From : 0, To = ok && From != To ? To : 0 };
    }

    /// <summary>Aus den Feldern von _When.cshtml. null = ungültig.</summary>
    public static ScanPlan? Read(int hours, string? when, int from, int to, string? at, bool catchUp)
    {
        if (hours is < 0 or > MaxHours || from is < 0 or > 23 || to is < 0 or > 23 || when is not (null or "any" or "window" or "fixed")) return null;
        if (when == "fixed" && hours >= FixedTime.MinHours) return FixedTime.Parse(at) is { } minute ? new ScanPlan { Hours = hours, At = minute, CatchUp = catchUp } : null;
        return new ScanPlan { Hours = hours, From = when is "any" or "fixed" ? 0 : from, To = when is "any" or "fixed" ? 0 : to }.Clean();
    }

    public static string HoursText(int hours) => hours switch
    {
        0 => "Nie", 1 => "Stündlich", 24 => "Täglich", 168 => "Wöchentlich", 720 => "Monatlich", _ => hours % 24 == 0 ? $"Alle {hours / 24} Tage" : $"Alle {hours} Stunden",
    };
    [JsonIgnore] public string Text => HoursText(Hours) + (At is { } at ? $" um {FixedTime.Text(at)} Uhr{(CatchUp ? "" : ", ohne Nachholen")}" : Hours == 0 || Anytime ? "" : $", {From} bis {To} Uhr");

    private bool Inside(DateTime local) => Anytime || (From < To ? local.Hour >= From && local.Hour < To : local.Hour >= From || local.Hour < To);

    /// <summary>Wann der nächste Scan beginnt.</summary>
    /// <param name="last">Letzter Scan oder Abbruch, null = noch nie.</param>
    /// <param name="online">Seit wann das Gerät verbunden ist. War es im ganzen Zeitfenster aus, holt es den Scan sofort nach.</param>
    /// <param name="offset">Versatz bei fester Uhrzeit, siehe <see cref="FixedTime.Offset"/>.</param>
    /// <returns>null: nie. Ein Zeitpunkt, der nicht nach <paramref name="now"/> liegt, heißt: jetzt.</returns>
    public DateTimeOffset? Next(DateTimeOffset? last, DateTimeOffset now, DateTimeOffset? online, TimeZoneInfo zone, TimeSpan offset = default)
    {
        if (Hours == 0) return null;
        // Ein neues Gerät wartet nicht erst auf die Nacht, sonst stünde dort bis dahin nichts.
        if (last is null) return now;
        if (At is { } minute) return new FixedTime(minute, CatchUp).Next(last.Value, Hours, now, zone, offset);
        var due = last.Value.AddHours(Hours);
        if (Anytime) return due;
        var start = Opens(due, zone);
        if (start > now) return start;
        if (Inside(TimeZoneInfo.ConvertTime(now, zone).DateTime)) return now;
        var end = Closes(start, zone);
        return online > end ? now : Opens(now, zone);
    }

    /// <summary>Der Zeitpunkt selbst, wenn er im Fenster liegt, sonst der nächste Beginn.</summary>
    private DateTimeOffset Opens(DateTimeOffset time, TimeZoneInfo zone) => Inside(TimeZoneInfo.ConvertTime(time, zone).DateTime) ? time : Upcoming(time, From, zone);
    private DateTimeOffset Closes(DateTimeOffset time, TimeZoneInfo zone) => Upcoming(time, To, zone);

    private static DateTimeOffset Upcoming(DateTimeOffset after, int hour, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(after, zone).DateTime;
        var at = local.Date.AddHours(hour);
        if (at <= local) at = at.AddDays(1);
        return ScheduleZones.ToUtc(at, zone);
    }
}

public sealed class ScanPlans() : ScopedRules<ScanPlan>("vuln.plan");

/// <summary>Ein Ordner, dessen Funde nicht zählen (ab 0.70.1).</summary>
/// <param name="Skip">true: gar nicht erst durchsuchen. false: durchsuchen, Funde stehen unter „Ausgeblendet“.</param>
public sealed record ScanFolder(string Path, bool Skip = false, string By = "", DateTimeOffset At = default);

public sealed record ScanFolderList : IScopedRule<ScanFolderList>
{
    public const int Max = 200;
    public IReadOnlyList<ScanFolder> Folders { get; init; } = [];
    [JsonIgnore] public bool Enabled => Folders.Count > 0;
    public ScanFolderList Clean() => new() { Folders = [.. (Folders ?? []).Select(f => FolderPattern.Read(f.Path, out _, out _) is { } path ? f with { Path = path } : null).OfType<ScanFolder>().DistinctBy(f => f.Path, StringComparer.Ordinal).Take(Max)] };
}

/// <summary>Ein Ordner mit der Ebene, auf der er eingetragen ist.</summary>
public sealed record ScopedFolder(string Scope, Guid Target, ScanFolder Folder)
{
    /// <summary>So steht die Ebene am Fund, z. B. „customer:…“.</summary>
    public string Key => $"{Scope}:{Target}";
}

/// <summary>Die Listen der Ebenen ergänzen sich: Am Gerät gelten alle zusammen.</summary>
public sealed class ScanFolders() : ScopedRules<ScanFolderList>("vuln.folders")
{
    public async Task<IReadOnlyList<ScopedFolder>> CollectAsync(BastionDbContext db, Guid agent, CancellationToken ct)
    {
        if (!Any) return [];
        var place = await db.Agents.Where(a => a.Id == agent).Select(a => new { a.SiteId, Customer = a.Site != null ? (Guid?)a.Site.CustomerId : null }).FirstOrDefaultAsync(ct);
        if (place is null) return [];
        var levels = new List<(string Scope, Guid Target)> { (Device, agent) };
        levels.AddRange((await AssignmentPick.MatchingAsync(db, agent, Assignments.Select(a => a.RuleId).ToList(), ct)).Select(id => (Assignment, id)));
        if (place.SiteId is { } site) levels.Add((Site, site));
        if (place.Customer is { } customer) levels.Add((Customer, customer));
        levels.Add((GlobalScope, Guid.Empty));
        return levels.SelectMany(l => (Own(l.Scope, l.Target)?.Folders ?? []).Select(f => new ScopedFolder(l.Scope, l.Target, f))).ToList();
    }
}

/// <summary>Prüft Fundorte gegen die Ordner eines Geräts.</summary>
internal sealed class FolderFilter(IReadOnlyList<ScopedFolder> folders, string platform)
{
    private readonly List<(ScopedFolder Rule, FolderPattern Pattern)> _rules = folders.Select(f => (f, new FolderPattern(f.Folder.Path, platform != "linux"))).ToList();
    public bool Any => _rules.Count > 0;
    public ScopedFolder? Find(string? path) => path is null ? null : _rules.FirstOrDefault(r => r.Pattern.Contains(path)).Rule;
}
