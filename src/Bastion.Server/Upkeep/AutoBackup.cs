using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Notifications;
using Bastion.Server.Patching;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>Zeitgeber der automatischen Sicherung und der Alarm, wenn die letzte gute zu alt ist (ab 0.108.0).</summary>
public sealed class AutoBackup(BackupService backups, BackupPlans plans, IServiceScopeFactory scopes, Notifier notifier, DemoMode demo, TimeProvider time, ILogger<AutoBackup> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(20);
    private readonly DateTimeOffset _started = time.GetUtcNow();
    /// <summary>Der Termin, dessen Kennwort fehlt. Das meldet Bastion je Termin nur einmal.</summary>
    private DateTimeOffset? _refused;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (demo.Enabled) return;
        using var timer = new PeriodicTimer(Tick, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Automatische Sicherung: Zeitgeber"); }
        }
    }

    /// <summary>Der Termin, der jetzt dran ist, sonst null.</summary>
    internal static DateTimeOffset? Due(BackupPlan plan, BackupHistory history, TimeZoneInfo zone, DateTimeOffset now, DateTimeOffset started)
        => plan.Enabled && Timetable.Current(plan, zone, now, started, null) is { } slot && slot.Start >= plan.SinceUtc && (history.SlotUtc is not { } last || slot.Start > last) ? slot.Start : null;

    /// <summary>Ist die letzte gute Sicherung zu alt und heute noch nicht gemeldet?</summary>
    internal static bool TooOld(BackupPlan plan, BackupHistory history, DateTimeOffset now)
        => plan.AlarmOld && now - Later(history.GoodUtc ?? default, history.GoodUtc is null ? plan.AlarmSinceUtc : default) > TimeSpan.FromDays(plan.OldDays) && (history.ToldUtc is not { } told || now - told >= TimeSpan.FromDays(1));
    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    internal async Task RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (Due(plans.Plan, plans.History, TimeZoneInfo.Local, now, _started) is { } slot && _refused != slot && !backups.Busy)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            // Ohne Benutzer steckt Bastion noch in der Ersteinrichtung, da gibt es nichts zu sichern.
            if (!await db.Users.AnyAsync(ct)) return;
            if (plans.Open() is not { } password)
            {
                _refused = slot;
                await plans.NoteAsync(db, h => h with { SlotUtc = slot }, ct);
                await backups.FinishedAsync(new(null, AuditLog.SystemActor, ""), BackupReasons.Automatic, null, "Das hinterlegte Kennwort ist nicht mehr lesbar. Gib es unter Einstellungen, Wartung neu ein.", [], []);
            }
            else if (backups.Create(password, BackupReasons.Automatic, new(null, AuditLog.SystemActor, ""), null) is not null)
            {
                logger.LogInformation("Automatische Sicherung beginnt, Termin {Slot:u}", slot);
                await plans.NoteAsync(db, h => h with { SlotUtc = slot }, ct);
            }
        }
        // Läuft gerade eine, wartet der Alarm auf ihr Ergebnis.
        if (!backups.Busy && TooOld(plans.Plan, plans.History, now))
        {
            await using var scope = scopes.CreateAsyncScope();
            await plans.NoteAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), h => h with { ToldUtc = now }, ct);
            var last = plans.History.GoodUtc is { } good ? $"Letzte gute Sicherung: {TimeZoneInfo.ConvertTime(good, TimeZoneInfo.Local):dd.MM.yyyy, HH:mm}" : "Es gibt noch keine gute Sicherung.";
            logger.LogWarning("Die letzte gute Sicherung ist zu alt, Grenze {Days} Tage. {Last}", plans.Plan.OldDays, last);
            await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "system.backup.old", "", last);
            notifier.Send(new("backup.old", "Die letzte Sicherung ist zu alt", $"{last}\n{(plans.History.Error is { } error ? error + "\n" : "")}Sieh unter Einstellungen, Wartung, Sicherungen nach."));
        }
    }
}
