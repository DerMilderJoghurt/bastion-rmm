using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>
/// Fehlgeschlagene Installationen, Aktualisierungen und Deinstallationen samt Protokoll (ab 0.76.1). Klappt derselbe Schritt später am selben Gerät,
/// gilt der Fehler als behoben.
/// </summary>
public static class InstallErrors
{
    /// <summary>So viele offene und behobene Fälle bleiben je Gerät, damit ein Gerät mit Dauerfehler nicht die Datenbank füllt.</summary>
    public const int MaxPerDevice = 200;
    private const int MaxLog = 2 * 1024 * 1024;

    public static async Task SaveAsync(BastionDbContext db, Guid agent, InstallReportDto report, DateTimeOffset now, CancellationToken ct = default)
    {
        if (!InstallActions.All.Contains(report.Action) || string.IsNullOrWhiteSpace(report.Key) || report.Key.Length > 400) return;
        // Eine falsch gehende Uhr am Gerät soll nichts in die Zukunft legen.
        var at = report.AtUtc > now || report.AtUtc < now.AddDays(-30) ? now : report.AtUtc.ToUniversalTime();
        var key = report.Key.ToLowerInvariant();
        if (report.Ok)
        {
            // Eine geglückte Neuinstallation erledigt auch eine gescheiterte Aktualisierung und umgekehrt.
            var uninstall = report.Action == InstallActions.Uninstall;
            await db.InstallFailures.Where(f => f.AgentId == agent && f.FixedUtc == null && f.AtUtc <= at && f.Key.ToLower() == key && f.Action == InstallActions.Uninstall == uninstall)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.FixedUtc, at), ct);
            return;
        }
        var log = report.Log is { Length: <= MaxLog } data ? InstallLog.Unpack(data) : null;
        var health = report.Action == InstallActions.Upgrade ? HealthStore.Parse(await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.HealthJson).FirstOrDefaultAsync(ct)) : null;
        var source = AgentHub.Clip(report.Source, 16);
        var row = new InstallFailureEntity
        {
            Id = Guid.CreateVersion7(), AgentId = agent, AtUtc = at, Action = report.Action, Key = report.Key, Title = AgentHub.Clip(string.IsNullOrWhiteSpace(report.Title) ? report.Key : report.Title.Trim(), 300), Source = source,
            Version = Optional(report.Version, 128), Code = report.Code, Inner = report.Inner, Message = Optional(report.Message, 1000), Cause = InstallCauses.Find(source, report.Code, report.Inner, report.Message, log),
            Detail = Optional(InstallCauses.Detail(source, log), 400), Log = log is null ? null : InstallLog.Pack(log), JobId = Optional(report.JobId, 64), AsUser = report.AsUser, Custom = report.Custom, Listed = Pending(health, key),
        };
        db.InstallFailures.Add(row);
        await db.SaveChangesAsync(ct);
        db.Entry(row).State = EntityState.Detached;
        var old = await db.InstallFailures.Where(f => f.AgentId == agent).OrderByDescending(f => f.AtUtc).Skip(MaxPerDevice).Select(f => f.Id).ToListAsync(ct);
        if (old.Count > 0) await db.InstallFailures.Where(f => old.Contains(f.Id)).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Ein Update, das inzwischen nicht mehr aussteht, hat jemand auf anderem Weg eingespielt oder das Programm ist weg. Findet winget selbst kein Update, sagt die Liste darüber nichts.
    /// </summary>
    public static async Task CloseGoneAsync(BastionDbContext db, Guid agent, AgentHealthDto health, DateTimeOffset now, CancellationToken ct = default)
    {
        var open = await db.InstallFailures.AsNoTracking().Where(f => f.AgentId == agent && f.FixedUtc == null && f.Listed && f.Cause != "noupdate").Select(f => new { f.Id, f.Key }).ToListAsync(ct);
        var gone = open.Where(f => !Pending(health, f.Key.ToLowerInvariant())).Select(f => f.Id).ToList();
        if (gone.Count > 0) await db.InstallFailures.Where(f => gone.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.FixedUtc, now), ct);
    }

    private static bool Pending(AgentHealthDto? health, string key)
        => (health?.AppUpdateList ?? []).Any(a => $"{a.Source}:{a.Id}".Equals(key, StringComparison.OrdinalIgnoreCase)) || (health?.OsUpdateList ?? []).Concat(health?.OptionalUpdates ?? []).Any(u => u.Id.Equals(key, StringComparison.OrdinalIgnoreCase));

    private static string? Optional(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : AgentHub.Clip(value.Trim(), max);
}
