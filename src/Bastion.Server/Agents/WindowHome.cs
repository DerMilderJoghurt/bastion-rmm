using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Server.Backups;
using Bastion.Server.Chat;
using Bastion.Server.Data;
using Bastion.Server.Dashboard;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Bereich „Übersicht“ im Agent-Fenster (ab 0.113.0): Ampel, Hinweise, Links, „Problem melden“ und Neustart. Das Fenster ist nicht vertrauenswürdig,
/// deshalb prüft der Server bei jeder Anfrage neu, was die Regel für dieses Gerät erlaubt.
/// </summary>
public sealed class WindowHome(InterfaceSettings interfaces, WindowPosts posts, ChatRules chats, ChatService chat, BackupBook backups, TimeProvider time)
{
    // Diese Sätze übersetzt Bastion Connect am Gerät (home.go).
    internal const string Past = "Der Zeitpunkt muss in der Zukunft liegen.", Far = "Höchstens 7 Tage im Voraus.", Taken = "Ihre IT hat schon einen Neustart geplant.", Wait = "Bitte warten Sie einen Moment.";
    private const string ByUser = "Benutzer am Gerät: ";
    private static readonly TimeSpan Ahead = TimeSpan.FromDays(7), Pause = TimeSpan.FromSeconds(20);
    private static readonly ConcurrentDictionary<Guid, DateTimeOffset> Reports = new();

    private async Task<(AgentEntity? Agent, InterfaceRule Rule)> OpenAsync(BastionDbContext db, Guid id, bool track, CancellationToken ct)
    {
        var agents = track ? db.Agents.AsTracking() : db.Agents.AsNoTracking();
        if (await agents.Include(a => a.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent || !InterfaceSettings.CanShow(agent)) return (null, new());
        var rule = (await interfaces.ResolveAsync(db, agent, ct)).Rule;
        return rule.AppliesTo(agent) && rule.Sections.Contains(InterfaceSections.Home) ? (agent, rule) : (null, rule);
    }

    /// <summary>Auf Servern startet hier niemand neu, dort arbeiten auch andere.</summary>
    private static bool MayRestart(AgentEntity agent, InterfaceRule rule) => rule.Shows(WindowParts.Restart) && !agent.ServerLike && HealthStore.Parse(agent.HealthJson)?.TerminalServer != true;

    public async Task<WindowHomeDto?> ForAsync(BastionDbContext db, Guid id, string account, CancellationToken ct)
    {
        var (agent, rule) = await OpenAsync(db, id, track: false, ct);
        if (agent is null) return null;
        var now = time.GetUtcNow();
        var customer = agent.Site?.CustomerId;
        var health = HealthStore.Parse(agent.HealthJson);
        var talk = rule.Shows(WindowParts.Report) ? (await chats.ForAsync(db, id, ct)).Rule : null;
        var report = talk is not null && talk.AppliesTo(agent) && talk.SelfWrite;
        return new(rule.Shows(WindowParts.Lights) ? await LightsAsync(db, agent, health, now, ct) : null,
            rule.Shows(WindowParts.Notes) ? [.. posts.For(WindowPost.Note, customer, now).OrderByDescending(p => p.Level == "warn").ThenByDescending(p => p.From).Take(20).Select(p => new WindowNoteDto(p.Id, p.Title, p.Text, p.Level, p.From))] : null,
            rule.Shows(WindowParts.Links) ? [.. posts.For(WindowPost.Link, customer, now).OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase).Take(30).Select(p => new WindowLinkDto(p.Id, p.Title, p.Text))] : null,
            report, report && talk!.UserFiles && rule.Shows(WindowParts.Photo),
            MayRestart(agent, rule) ? new(agent.ScheduledRestartUtc, agent.ScheduledRestartUtc is not null && agent.ScheduledRestartBy == By(account), Reboot(health, agent)) : null,
            rule.Shows(WindowParts.Quiet));
    }

    private static string By(string account) => ByUser + account is { Length: > 255 } by ? by[..255] : ByUser + account;
    private static bool Reboot(AgentHealthDto? health, AgentEntity agent) => health?.RebootPending == true && !(agent.BootTimeUtc > agent.LastInventoryUtc);

    // ---- Ampel ----

    private async Task<List<WindowLightDto>> LightsAsync(BastionDbContext db, AgentEntity agent, AgentHealthDto? health, DateTimeOffset now, CancellationToken ct)
    {
        List<WindowLightDto> lights = [];
        if ((await backups.LoadAsync(db.Agents.AsNoTracking().Where(a => a.Id == agent.Id), ct)).FirstOrDefault() is { } device && BackupLight(BackupBook.Row(device, now.ToUnixTimeMilliseconds(), _ => false)) is { } backup) lights.Add(backup);
        lights.AddRange(Lights(health, agent.DrivesJson is null ? [] : JsonSerializer.Deserialize<List<DriveDto>>(agent.DrivesJson, JsonSerializerOptions.Web) ?? [], Reboot(health, agent)));
        return lights;
    }

    /// <summary>Ohne eingerichtete Sicherung fehlt die Zeile: Viele Arbeitsplätze speichern alles auf dem Server, ein „fehlt“ würde nur verunsichern.</summary>
    internal static WindowLightDto? BackupLight(BackupServer row)
    {
        DateTimeOffset? good = row.Good is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        return row.State switch
        {
            "off" => null,
            "bad" => new(WindowLights.Backup, WindowLights.Bad, WindowLights.Failed, At: good),
            "old" => new(WindowLights.Backup, WindowLights.Bad, WindowLights.Late, At: good),
            _ when row.Late => new(WindowLights.Backup, WindowLights.Bad, WindowLights.Late, At: good),
            "warn" => new(WindowLights.Backup, WindowLights.Warn, WindowLights.Partial, At: good),
            _ => new(WindowLights.Backup, WindowLights.Ok, WindowLights.Good, At: good),
        };
    }

    internal static List<WindowLightDto> Lights(AgentHealthDto? health, IReadOnlyList<DriveDto> drives, bool reboot)
    {
        List<WindowLightDto> lights = [];
        if (health?.Security?.Antivirus is { } list)
            lights.Add(list.FirstOrDefault(a => a is { Active: true, Outdated: not true }) is { } good ? new(WindowLights.Antivirus, WindowLights.Ok, WindowLights.Good, good.Name)
                : list.FirstOrDefault(a => a.Active) is { } old ? new(WindowLights.Antivirus, WindowLights.Warn, WindowLights.Outdated, old.Name) : new(WindowLights.Antivirus, WindowLights.Bad, WindowLights.Off));
        if (health is not null && (health.OsUpdates is not null || health.OsUpdateList is not null || reboot))
        {
            var open = health.OsUpdateList?.Count ?? health.OsUpdates ?? 0;
            lights.Add(reboot ? new(WindowLights.Updates, WindowLights.Warn, WindowLights.Reboot) : open == 0 ? new(WindowLights.Updates, WindowLights.Ok, WindowLights.Good)
                : new(WindowLights.Updates, WindowLights.Warn, WindowLights.Pending, open.ToString(CultureInfo.InvariantCulture)));
        }
        if (CockpitMetrics.SystemDrive(drives) is { TotalBytes: > 0 } drive)
        {
            // Bei großen Platten sind 10 % noch viel, deshalb zählt dazu, was wirklich übrig ist.
            var (share, free) = ((double)drive.FreeBytes / drive.TotalBytes, drive.FreeBytes);
            const long gib = 1L << 30;
            var state = share < .05 && free < 20 * gib || free < 2 * gib ? WindowLights.Bad : share < .1 && free < 40 * gib || free < 5 * gib ? WindowLights.Warn : WindowLights.Ok;
            lights.Add(new(WindowLights.Disk, state, state == WindowLights.Ok ? WindowLights.Good : WindowLights.Low, free.ToString(CultureInfo.InvariantCulture)));
        }
        return lights;
    }

    // ---- Problem melden ----

    /// <summary>Text und Bild kommen als normale Nachricht im Chat. Danach steht darunter, was Bastion gerade über das Gerät weiß.</summary>
    public async Task<string?> ReportAsync(BastionDbContext db, Guid id, string account, AuditLog audit, CancellationToken ct)
    {
        var (agent, rule) = await OpenAsync(db, id, track: false, ct);
        if (agent is null || !rule.Shows(WindowParts.Report)) return "denied";
        var now = time.GetUtcNow();
        if (Reports.TryGetValue(id, out var last) && now - last < Pause) return Wait;
        Reports[id] = now;
        if (!await chat.AddFactsAsync(db, agent, account, await FactsAsync(db, agent, now, ct), ct)) return "denied";
        await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.window.report", agent, By(account));
        return null;
    }

    private static async Task<string> FactsAsync(BastionDbContext db, AgentEntity agent, DateTimeOffset now, CancellationToken ct)
    {
        static string Short(string text, int max) => (CleanText.Of(text) ?? "").ReplaceLineEndings(" ").Trim() is { } t && t.Length > max ? t[..max].TrimEnd() + " …" : (CleanText.Of(text) ?? "").ReplaceLineEndings(" ").Trim();
        var text = new StringBuilder();
        var alarms = await db.CheckAlarms.AsNoTracking().Where(a => a.DeviceId == agent.Id && a.EndedUtc == null && a.CheckId != null)
            .Join(db.Checks, a => a.CheckId, c => c.Id, (a, c) => new { c.Name, a.StartedUtc, a.Status }).OrderByDescending(a => a.Status).ThenByDescending(a => a.StartedUtc).Take(8).ToListAsync(ct);
        var jobs = await db.JobAlarms.AsNoTracking().Where(a => a.AgentId == agent.Id && a.EndedUtc == null).Join(db.Jobs, a => a.JobId, j => j.Id, (a, j) => new { j.Name, a.StartedUtc }).OrderByDescending(a => a.StartedUtc).Take(5).ToListAsync(ct);
        var problems = HealthStore.Parse(agent.HealthJson)?.Problems ?? [];
        text.Append("Offene Warnungen:");
        if (alarms.Count + jobs.Count == 0) text.Append(" keine");
        foreach (var a in alarms) text.Append($"\n• {Short(a.Name, 100)}, seit {a.StartedUtc.ToLocalTime():dd.MM. HH:mm}");
        foreach (var j in jobs) text.Append($"\n• Job „{Short(j.Name, 100)}“, seit {j.StartedUtc.ToLocalTime():dd.MM. HH:mm}");
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && s.Kind == AgentActions.SystemEvents).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        List<SystemEventDto> events;
        try { events = string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<SystemEventDto>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { events = []; }
        var latest = events.Where(e => e.Level is "critical" or "error" && now - e.Last < TimeSpan.FromDays(3)).OrderByDescending(e => e.Last).Take(5).ToList();
        text.Append("\n\nLetzte Fehler im System:");
        if (latest.Count + problems.Count == 0) text.Append(" keine");
        foreach (var e in latest) text.Append($"\n• {e.Last.ToLocalTime():dd.MM. HH:mm} {Short(e.Source, 60)}: {Short(e.Message, 160)}");
        foreach (var p in problems.OrderByDescending(p => p.LastUtc).Take(Math.Max(0, 5 - latest.Count))) text.Append($"\n• {p.LastUtc.ToLocalTime():dd.MM. HH:mm} {Short(p.Source, 60)}: {Short(p.Message, 160)}");
        return text.Length > ChatLimits.Text ? text.ToString(0, ChatLimits.Text - 2) + " …" : text.ToString();
    }

    // ---- Neustart ----

    public async Task<string?> RestartAsync(BastionDbContext db, Guid id, string account, DateTimeOffset? at, AuditLog audit, CancellationToken ct)
    {
        var (agent, rule) = await OpenAsync(db, id, track: true, ct);
        if (agent is null || !MayRestart(agent, rule)) return "denied";
        var (now, by) = (time.GetUtcNow(), By(account));
        // Was die IT geplant hat, verschiebt oder löscht hier niemand.
        if (agent.ScheduledRestartUtc is not null && agent.ScheduledRestartBy != by) return Taken;
        if (at is { } when)
        {
            if (when < now.AddMinutes(1)) return Past;
            if (when > now + Ahead) return Far;
            (agent.ScheduledRestartUtc, agent.ScheduledRestartBy, agent.ScheduledRestartMessage) = (when.ToUniversalTime(), by, null);
        }
        else if (agent.ScheduledRestartUtc is null) return null;
        else agent.ScheduledRestartUtc = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsAsync(null, AuditLog.AgentActor, at is null ? "device.restart.cancel" : "device.restart.schedule", agent, $"{by}{(at is { } t ? $", {t.ToLocalTime():dd.MM.yyyy HH:mm}" : "")}");
        return null;
    }
}
