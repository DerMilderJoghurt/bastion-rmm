using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <param name="Table">Tabelle in der Datenbank, für die Anzeige der Größe.</param>
public sealed record LogArea(string Key, string Label, string Description, string Table, int Default, IReadOnlyList<int> Choices)
{
    public const int MaxDays = 3650;
    public int Min { get; } = Choices.Where(c => c > 0).Min();
    /// <summary>Auch eine eigene Zahl geht (ab 0.70.1), nur nicht kürzer als die kleinste Auswahl.</summary>
    public bool Allows(int days) => Choices.Contains(days) || days >= Min && days <= MaxDays;
}

/// <summary>Wie lange Verläufe aufbewahrt werden (ab 0.69.0, vorher fest). 0 = unbegrenzt.</summary>
public sealed class LogRetention(Users.AuditChain? chain = null)
{
    public const string Activity = "activity", Changes = "changes", Speed = "speedtests", Availability = "availability", Updates = "updates", InstallErrors = "installerrors", Commands = "commands", Traffic = "traffic", Logins = "logins", Vulnerabilities = "vulnerabilities", Chat = "chat", Notices = "notices", Checks = "checks", AgentLogs = "agentlogs", Jobs = "jobs";
    // Cockpit und Geräteseite rechnen mit 30 Tagen, kürzer geht es deshalb nicht.
    private static readonly int[] Common = [30, 60, 90, 180, 365, 730, 1825, 0];

    public static readonly IReadOnlyList<LogArea> Areas =
    [
        new(Activity, "Activity Feed", "Wer wann was getan hat, samt Anmeldungen und Zeiten", "audit_log", 365, Common),
        new(Logins, "Anmeldeverlauf", "Anmeldungen und Fehlversuche mit Adresse, Land und Browser", "login_attempts", 365, Common),
        new(Changes, "Änderungen", "Änderungen an Software, Hardware und System. Einträge zu BitLocker bleiben immer erhalten.", "device_changes", 365, Common),
        new(Speed, "Speedtests", "Ergebnisse der Speedtests", "speed_tests", 365, Common),
        new(Availability, "Verfügbarkeit", "Wann Geräte online und offline waren", "agent_availability", 90, Common),
        new(Updates, "Update-Verlauf", "Installierte und fehlgeschlagene Updates, dazu die History der Programmpakete", "update_events", 90, Common),
        new(InstallErrors, "Installationsfehler", "Fehlgeschlagene Installationen, Updates und Deinstallationen samt Protokoll", "install_failures", 90, Common),
        new(Commands, "KI-Befehle", "Ausgeführte KI-Befehle und Skripte mit ihrer Ausgabe", "ai_command_runs", 90, Common),
        new(Vulnerabilities, "Behobene Schwachstellen", "Schwachstellen, die ein Gerät einmal hatte", "vuln_history", 365, Common),
        new(Chat, "Chats", "Nachrichten mit den Benutzern am Gerät samt Bildern und Dateien. Kunden mit eigener Chat-Regel haben ihre eigene Frist.", "chat_messages", 90, Common),
        new(Notices, "Nachrichten an Benutzer", "Gesendete Nachrichten und wer sie bestätigt hat", "notices", 90, Common),
        new(Checks, "Messwerte der Checks", "Alle einzelnen Messungen. Wie es zuletzt aussah, bleibt immer erhalten.", "check_results", 90, [7, 14, 30, 60, 90, 180, 365, 730, 0]),
        new(Jobs, "Jobs", "Läufe der Jobs samt Ausgabe. Der letzte je Job und Gerät bleibt immer erhalten.", "job_runs", 90, Common),
        new(AgentLogs, "Agent-Logs", "Logs der Agents auf dem Server, auch lesbar, wenn das Gerät aus ist", "agent_logs", 30, [7, 14, 30, 60, 90, 180, 365]),
        new(Traffic, "Netzwerkverkehr", "Verkehr an den Schnittstellen der Netzwerkgeräte", "network_device_samples", 30, [7, 14, 30, 60, 90, 180, 365]),
    ];

    private volatile IReadOnlyDictionary<string, int> _days = Areas.ToDictionary(a => a.Key, a => a.Default);

    public int Days(string area) => _days[area];
    /// <summary>Älteres wird gelöscht; null = nichts löschen.</summary>
    public DateTimeOffset? Limit(string area, DateTimeOffset now) => _days[area] is > 0 and var days ? now.AddDays(-days) : null;

    public static string Text(int days) => days switch
    {
        0 => "Unbegrenzt", 365 => "1 Jahr", > 365 when days % 365 == 0 => $"{days / 365} Jahre", _ => $"{days} Tage",
    };

    /// <summary>Kürzer als bisher heißt: Vorhandenes wird gelöscht.</summary>
    public static bool Shorter(int from, int to) => to > 0 && (from == 0 || to < from);

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var values = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith("retention.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        Set(Areas.ToDictionary(a => a.Key, a => int.TryParse(values.GetValueOrDefault("retention." + a.Key), out var days) ? days : a.Default));
    }

    public async Task SaveAsync(BastionDbContext db, IReadOnlyDictionary<string, int> days, CancellationToken ct)
    {
        foreach (var area in Areas)
        {
            var key = "retention." + area.Key;
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = days[area.Key].ToString(CultureInfo.InvariantCulture);
        }
        await db.SaveChangesAsync(ct);
        Set(days);
    }

    internal void Set(IReadOnlyDictionary<string, int> days)
        => _days = Areas.ToDictionary(a => a.Key, a => days.TryGetValue(a.Key, out var n) && a.Allows(n) ? n : a.Default);

    /// <summary>Löscht, was über der Frist liegt. Das BitLocker-Archiv und der Verlauf der Schlüssel sind nie dabei.</summary>
    public async Task<int> PruneAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        var n = 0;
        foreach (var area in Areas) if (Limit(area.Key, now) is { } limit)
        {
            // Der Activity Feed ist versiegelt, seine Kette muss wissen, was hier wegfällt.
            if (area.Key == Activity && chain is not null) n += await chain.PruneAsync(db, limit, ct);
            n += await OlderAsync(db, area.Key, limit, delete: true, ct);
        }
        // Die Seite „Alarme“ zählt über 30 Tage, auch wenn die Messwerte kürzer bleiben.
        if (Limit(Checks, now) is { } old) n += await db.CheckAlarms.Where(a => a.EndedUtc != null && a.EndedUtc < (old < now.AddDays(-31) ? old : now.AddDays(-31))).ExecuteDeleteAsync(ct);
        await Server.Notices.NoticeService.PruneAsync(db, now, ct);
        return n + await Server.Chat.ChatService.PruneAsync(db, now, ct);
    }

    /// <summary>Zählt oder löscht alles, was in einem Bereich älter ist als <paramref name="limit"/>.</summary>
    public static Task<int> OlderAsync(BastionDbContext db, string area, DateTimeOffset limit, bool delete, CancellationToken ct)
    {
        Task<int> Run<T>(IQueryable<T> old) where T : class => delete ? old.ExecuteDeleteAsync(ct) : old.CountAsync(ct);
        static async Task<int> Both(Task<int> first, Func<Task<int>> second) => await first + await second();
        return area switch
        {
            // Der letzte Zeitraum eines Geräts bleibt: Daran hängt, ob es seitdem heruntergefahren ist oder fehlt.
            Availability => Both(Run(db.Availability.Where(x => x.EndUtc != null && x.EndUtc < limit && db.Availability.Any(o => o.AgentId == x.AgentId && o.StartUtc > x.StartUtc))),
                () => Both(Run(db.MaintenancePeriods.Where(x => x.EndUtc < limit)), () => Run(db.MaintenanceWindows.Where(w => w.EndedUtc < limit || w.Kind == Customers.MaintenanceWindows.Once && w.EndUtc < limit)))),
            Activity => Both(Run(db.AuditLog.Where(x => x.TimeUtc < limit)), () => Run(db.WorkTimes.Where(x => x.StartUtc < limit && (x.EndUtc != null || x.Unknown)))),
            Logins => Run(db.LoginAttempts.Where(x => x.AtUtc < limit)),
            Updates => Both(Run(db.UpdateEvents.Where(x => x.AtUtc < limit)), () => Both(Run(db.PatchRuns.Where(x => x.FinishedUtc < limit)), () => Both(Run(db.PatchPlans.Where(x => x.State != PatchPlanEntity.Planned && x.CreatedUtc < limit)), () => Run(db.PackageJobs.Where(x => x.State != PackageJobEntity.Waiting && x.State != PackageJobEntity.Running && x.AtUtc < limit))))),
            InstallErrors => Run(db.InstallFailures.Where(x => x.AtUtc < limit)),
            Commands => Both(Run(db.AiCommandRuns.Where(x => x.StartedUtc < limit)), () => Both(Run(db.ScriptRuns.Where(x => x.StartedUtc < limit && x.CheckId == null)), () => Run(db.ScriptBatches.Where(x => x.CreatedUtc < limit)))),
            Changes => Run(db.DeviceChanges.Where(x => x.AtUtc < limit && x.Area != DeviceChanges.BitLocker)),
            Speed => Run(db.SpeedTests.Where(x => x.AtUtc < limit)),
            Checks => Both(Run(db.CheckResults.Where(x => x.AtUtc < limit)), () => Run(db.ScriptRuns.Where(x => x.StartedUtc < limit && x.CheckId != null))),
            Jobs => Both(Run(Server.Jobs.JobService.Old(db, limit)), () => Run(db.JobAlarms.Where(x => x.EndedUtc < limit))),
            AgentLogs => Run(db.AgentLogs.Where(x => x.AtUtc < limit)),
            Traffic => Both(Run(db.NetworkDeviceSamples.Where(x => x.AtUtc < limit)), () => Run(db.AgentTraffic.Where(x => x.AtUtc < limit))),
            Vulnerabilities => Run(db.VulnHistory.Where(x => x.GoneUtc < limit)),
            Chat => Run(Server.Chat.ChatService.Inheriting(db).Where(x => x.AtUtc < limit)),
            Notices => Run(db.Notices.Where(x => x.SentUtc < limit)),
            _ => throw new ArgumentOutOfRangeException(nameof(area)),
        };
    }
}
