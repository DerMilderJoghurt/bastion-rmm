using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Patching;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>Automatische Sicherung von Bastion selbst (ab 0.108.0). Ab Werk ist alles aus. Zeiten gelten in der Zeitzone des Servers.</summary>
public sealed record BackupPlan : ITimetable
{
    public const int MaxTimes = 12, MaxKeep = 500, MaxOldDays = 90;

    public bool Enabled { get; init; }
    /// <summary>timed oder every, siehe <see cref="Timetable"/>.</summary>
    public string Schedule { get; init; } = Timetable.Timed;
    /// <summary>Nur mit timed: Minuten seit Mitternacht.</summary>
    public List<int> Times { get; init; } = [120];
    /// <summary>Nur mit every: Abstand in Minuten.</summary>
    public int Every { get; init; } = 360;
    /// <summary>Bit 0 = Montag.</summary>
    public int Days { get; init; } = MaintenanceWindows.EveryDay;
    /// <summary>Verschlüsselt. Aus der Oberfläche und über die API lässt es sich nicht lesen.</summary>
    public string? Password { get; init; }
    public DateTimeOffset? PasswordUtc { get; init; }
    /// <summary>Ältere automatische Sicherungen von selbst löschen, auf dem Server und an jedem Speicherort.</summary>
    public bool Cleanup { get; init; }
    public int Keep { get; init; } = 14;
    public bool AlarmFailed { get; init; }
    public bool AlarmOld { get; init; }
    public int OldDays { get; init; } = 2;
    /// <summary>Seit wann dieser Zeitplan gilt. Termine davor holt Bastion nicht nach.</summary>
    public DateTimeOffset SinceUtc { get; init; }
    /// <summary>Seit wann der Alarm „zu alt“ an ist. Ohne eine einzige Sicherung zählt die Zeit ab hier.</summary>
    public DateTimeOffset AlarmSinceUtc { get; init; }

    // War Bastion zur Uhrzeit aus, läuft die Sicherung nach dem Start.
    [JsonIgnore] string ITimetable.Missed => Timetable.UntilNext;
    [JsonIgnore] bool ITimetable.AtBoot => false;
    [JsonIgnore] bool ITimetable.FromBoot => false;
    [JsonIgnore] DateTime? ITimetable.OnceAt => null;
    [JsonIgnore] string ITimetable.Repeat => MaintenanceWindows.Weekly;
    [JsonIgnore] int ITimetable.MonthDay => 1;
    [JsonIgnore] int ITimetable.MonthWeek => 0;

    /// <summary>„Täglich um 02:00 Uhr“ oder „Alle 6 Stunden“.</summary>
    [JsonIgnore] public string Text => Timetable.Text(this);

    public string? Problem()
    {
        if (Schedule is not (Timetable.Timed or Timetable.Every)) return "Diesen Zeitplan gibt es nicht.";
        if (Timetable.Problem(this, MaxTimes, 0) is { } plan) return plan;
        if (Enabled && Password is null) return "Hinterleg zuerst ein Kennwort für die Sicherungen.";
        if (Keep is < 1 or > MaxKeep) return $"Behalten lassen sich die letzten 1 bis {MaxKeep} Sicherungen.";
        if (OldDays is < 1 or > MaxOldDays) return $"„Zu alt ab“ geht von 1 bis {MaxOldDays} Tagen.";
        // Sonst käme der Alarm, obwohl alles nach Plan läuft.
        return Enabled && AlarmOld && MaxGapDays is var gap && gap > OldDays ? $"Nach diesem Zeitplan liegen bis zu {gap} Tage zwischen zwei Sicherungen. Stell „Zu alt ab“ mindestens so hoch ein." : null;
    }

    /// <summary>Längster Abstand zwischen zwei Sicherungen in ganzen Tagen.</summary>
    [JsonIgnore] public int MaxGapDays
    {
        get
        {
            var days = Enumerable.Range(0, 7).Where(d => (Days & 1 << d) != 0).ToList();
            var week = days.Count == 0 ? 7 : days.Select((d, i) => i + 1 < days.Count ? days[i + 1] - d : days[0] + 7 - d).Max();
            return Schedule == Timetable.Every ? Math.Max(week, (Every + Timetable.Day - 1) / Timetable.Day) : week;
        }
    }
}

/// <summary>Was bisher geschah. Steht getrennt, damit eine Sicherung nie eine Einstellung überschreibt.</summary>
/// <param name="SlotUtc">Zuletzt begonnener Termin.</param>
/// <param name="GoodUtc">Letzte Sicherung, die geprüft ist und an mindestens einem Speicherort liegt, falls es welche gibt.</param>
/// <param name="Error">Warum die letzte Sicherung gescheitert ist oder nicht überall liegt.</param>
/// <param name="ToldUtc">Wann Bastion zuletzt gemeldet hat, dass die letzte zu alt ist.</param>
public sealed record BackupHistory(DateTimeOffset? SlotUtc = null, DateTimeOffset? GoodUtc = null, DateTimeOffset? TriedUtc = null, string? Error = null, DateTimeOffset? ToldUtc = null);

/// <summary>Einstellungen und Stand der automatischen Sicherung im Speicher und in der Datenbank.</summary>
public sealed class BackupPlans(IDataProtectionProvider protection)
{
    private const string PlanKey = "upkeep.backup-plan", HistoryKey = "upkeep.backup-history";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile BackupPlan _plan = new();
    private volatile BackupHistory _history = new();
    private IDataProtector Protector => protection.CreateProtector("Bastion.BackupPassword.v1");

    public BackupPlan Plan => _plan;
    public BackupHistory History => _history;

    public string Seal(string password) => Protector.Protect(password);

    /// <summary>Das hinterlegte Kennwort, null = keins oder nicht mehr lesbar.</summary>
    public string? Open()
    {
        if (_plan.Password is not { } sealed_) return null;
        try { return Protector.Unprotect(sealed_); }
        catch (CryptographicException) { return null; }
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => (_plan, _history) = (await ReadAsync<BackupPlan>(db, PlanKey, ct) is { } p && p.Times is not null ? p : new(), await ReadAsync<BackupHistory>(db, HistoryKey, ct) ?? new());

    private static async Task<T?> ReadAsync<T>(BastionDbContext db, string key, CancellationToken ct) where T : class
    {
        try { return await db.Settings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json ? JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web) : null; }
        catch (JsonException) { return null; }
    }

    private static async Task WriteAsync<T>(BastionDbContext db, string key, T value, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
        row.Value = JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveAsync(BastionDbContext db, BackupPlan plan, CancellationToken ct) { await WriteAsync(db, PlanKey, plan, ct); _plan = plan; }

    /// <summary>Ändert den Stand. Der Zeitgeber und eine Sicherung von Hand können gleichzeitig schreiben.</summary>
    public async Task NoteAsync(BastionDbContext db, Func<BackupHistory, BackupHistory> change, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { var next = change(_history); await WriteAsync(db, HistoryKey, next, ct); _history = next; }
        finally { _gate.Release(); }
    }
}

/// <summary>Name der Datei einer Sicherung. Er verrät Zeitpunkt, Version und Anlass, damit Bastion am Speicherort nicht jede Datei öffnen muss.</summary>
public static partial class BackupNames
{
    private const string Automatic = "-auto";

    public static string Of(DateTimeOffset created, string version, string reason)
        => $"bastion-{TimeZoneInfo.ConvertTime(created, TimeZoneInfo.Local):yyyy-MM-dd-HHmmss}-v{version}{(reason == BackupReasons.Automatic ? Automatic : "")}{BackupFile.Extension}";

    /// <param name="At">Ortszeit des Servers, auf dem die Sicherung entstand.</param>
    public readonly record struct Parts(DateTime At, string Version, string Reason);

    /// <returns>null, wenn der Name nicht von Bastion stammt. Solche Dateien fasst Bastion an einem Speicherort nicht an.</returns>
    public static Parts? Read(string? name) => name is { Length: < 200 } && Pattern().Match(name) is { Success: true } m && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
        ? new(at, m.Groups[2].Value, m.Groups[3].Success ? BackupReasons.Automatic : BackupReasons.Manual) : null;

    [GeneratedRegex(@"\Abastion-([0-9]{4}-[0-9]{2}-[0-9]{2}-[0-9]{6})-v([0-9A-Za-z.+-]{1,40}?)(-auto)?\.bastion-backup\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
