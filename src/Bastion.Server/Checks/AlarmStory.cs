using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Packages;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Etwas, das vor einem Alarm am Gerät passiert ist.</summary>
/// <param name="Kind">update, software, restart, offline, job, alarm, change oder action.</param>
/// <param name="Tone">bad, warn oder leer.</param>
/// <param name="Link">Seite mit mehr dazu.</param>
public sealed record StoryEvent(DateTimeOffset At, string Kind, string Title, [property: AsIs] string Name, string? Text, string Tone, [property: AsIs] string? By, string? Link);

/// <summary>
/// „Was war kurz vorher?“ am Alarm (ab 0.114.0): Updates, neue Programme, Neustarts, Jobs und andere Alarme aus den Stunden davor. Alles steht schon anderswo, hier kommt es
/// nur zusammen. Was der Benutzer dort nicht sehen darf, fehlt auch hier.
/// </summary>
public static class AlarmStory
{
    public static readonly IReadOnlyList<int> Spans = [6, 24, 72, 168];
    private const int MaxPerKind = 100;

    /// <param name="may">Recht beim Kunden des Geräts.</param>
    /// <param name="self">Der Check oder Job, um den es geht, ohne sich selbst.</param>
    /// <param name="audit">Darf den Activity Feed sehen.</param>
    /// <returns>Neuestes zuerst und die Bereiche, die der Benutzer nicht sehen darf.</returns>
    public static async Task<(List<StoryEvent> Events, List<string> Hidden)> LoadAsync(BastionDbContext db, Guid device, bool network, DateTimeOffset until, int hours, Func<string, bool> may, bool audit, Guid? self, CancellationToken ct)
    {
        // Eine Meldung kommt oft erst nach der nächsten Messung an, deshalb zählt die Minute danach noch mit.
        var (from, to) = (until.ToUniversalTime().AddHours(-hours), until.ToUniversalTime().AddMinutes(1));
        List<StoryEvent> list = [];
        List<string> hidden = [];
        string Tab(string tab) => $"/devices/{device}?tab={tab}";

        if (!network)
        {
            if (may(Permissions.UpdatesView))
                foreach (var u in await db.UpdateEvents.AsNoTracking().Where(u => u.AgentId == device && u.AtUtc >= from && u.AtUtc <= to && !u.Minor).OrderByDescending(u => u.AtUtc).Take(MaxPerKind).ToListAsync(ct))
                    list.Add(new(u.AtUtc, "update", u.Ok ? "Update installiert" : "Update fehlgeschlagen", u.Title, u.Reason, u.Ok ? "" : "warn", null, Tab("updates")));
            else hidden.Add("Updates");

            if (may(Permissions.SoftwareView))
                foreach (var p in await db.PackageJobs.AsNoTracking().Where(p => p.AgentId == device && p.AtUtc >= from && p.AtUtc <= to && (p.State == PackageJobEntity.Ok || p.State == PackageJobEntity.Reboot || p.State == PackageJobEntity.Failed)).OrderByDescending(p => p.AtUtc).Take(MaxPerKind).ToListAsync(ct))
                    list.Add(new(p.AtUtc, "software", (p.Action, p.State == PackageJobEntity.Failed) switch
                    {
                        (PackageRules.Uninstall, false) => "Programm entfernt", (PackageRules.Uninstall, true) => "Entfernen fehlgeschlagen", (PackageRules.Upgrade, false) => "Programm aktualisiert", (PackageRules.Upgrade, true) => "Aktualisieren fehlgeschlagen",
                        (_, false) => "Programm installiert", _ => "Installation fehlgeschlagen",
                    }, string.IsNullOrEmpty(p.Version) ? p.Name : $"{p.Name} {p.Version}", p.State == PackageJobEntity.Failed ? p.Cause ?? p.Message : null, p.State == PackageJobEntity.Failed ? "warn" : "", p.By, Tab("updates")));
            else hidden.Add("Programme");

            var without = new List<string>();
            if (!may(Permissions.SoftwareView)) without.Add(DeviceChanges.Software);
            if (!may(Permissions.LocalUsersView)) { without.Add(DeviceChanges.Users); hidden.Add("Benutzer"); }
            if (!may(Permissions.BitLockerViewList)) without.Add(DeviceChanges.BitLocker);
            foreach (var c in await db.DeviceChanges.AsNoTracking().Where(c => c.AgentId == device && c.AtUtc >= from && c.AtUtc <= to && !without.Contains(c.Area)).OrderByDescending(c => c.Id).Take(MaxPerKind).ToListAsync(ct))
            {
                // Was Bastion selbst installiert hat, steht schon da, das Inventar sieht es nur etwas später.
                if (c.Area == DeviceChanges.Software && list.Exists(e => e.Kind == "software" && e.Tone.Length == 0 && Same(e.Name, c.Name) && (c.AtUtc - e.At).Duration() < TimeSpan.FromHours(12))) continue;
                list.Add(new(c.AtUtc, c.Area == DeviceChanges.Software ? "software" : "change", DeviceChanges.Title(c.Area, c.Kind), DeviceChanges.Text(c), null, "", null, Tab(c.Area == DeviceChanges.Software ? "software" : "changes")));
            }

            await RestartsAsync(db, device, from, to, list, ct);

            if (may(Permissions.JobsView))
                foreach (var r in await db.JobRuns.AsNoTracking().Where(r => r.AgentId == device && r.JobId != self && r.StartedUtc >= from && r.StartedUtc <= to).OrderByDescending(r => r.StartedUtc).Take(MaxPerKind).Select(r => new { r.JobId, r.StartedUtc, r.State, r.Message, r.By, r.Job!.Name }).ToListAsync(ct))
                    list.Add(new(r.StartedUtc!.Value, "job", r.State switch { JobRunEntity.Failed => "Job fehlgeschlagen", JobRunEntity.Warning => "Job mit Warnung", JobRunEntity.Running => "Job läuft", _ => "Job gelaufen" }, r.Name, string.IsNullOrWhiteSpace(r.Message) ? null : r.Message,
                        r.State is JobRunEntity.Failed ? "bad" : r.State == JobRunEntity.Warning ? "warn" : "", r.By, $"/jobs?open={r.JobId}&view=runs"));
            else hidden.Add("Jobs");
        }

        if (may(Permissions.ChecksViewAlarms))
            foreach (var a in await db.CheckAlarms.AsNoTracking().Where(a => a.DeviceId == device && a.StartedUtc >= from && a.StartedUtc <= to && (self == null ? a.CheckId != null : a.CheckId != self)).OrderByDescending(a => a.StartedUtc).Take(MaxPerKind)
                         .Select(a => new { a.StartedUtc, a.EndedUtc, a.Status, Name = db.Checks.Where(c => c.Id == a.CheckId).Select(c => c.Name).FirstOrDefault(), Contact = a.CheckId == null }).ToListAsync(ct))
                list.Add(new(a.StartedUtc, "alarm", a.Contact ? "Gerät meldete sich nicht mehr" : "Anderer Alarm", a.Name ?? "", null, a.Status == (short)Bastion.Sensors.SensorStatus.Error ? "bad" : "warn", null, network ? $"/network-devices/{device}" : Tab("checks")));

        if (audit)
            foreach (var a in await db.AuditLog.AsNoTracking().Where(a => (network ? a.TargetId == device : a.AgentId == device) && a.TimeUtc >= from && a.TimeUtc <= to && !Quiet.Contains(a.Action)).OrderByDescending(a => a.Id).Take(MaxPerKind).ToListAsync(ct))
                list.Add(new(a.TimeUtc, "action", AuditActions.Describe(a.Action), a.Details ?? "", null, a.Success == false ? "warn" : "", a.UserName, null));
        else hidden.Add("Activity Feed");
        return ([.. list.OrderByDescending(e => e.At)], hidden);
    }

    /// <summary>Gehört zum Alarm selbst oder steht schon als eigene Zeile da.</summary>
    private static readonly string[] Quiet = ["check.confirmed", "check.snooze", "check.reopen", "check.solution", "check.run", "job.confirm", "job.snooze", "job.reopen"];

    private static bool Same(string a, string b) => a.StartsWith(b.Split(':')[0], StringComparison.OrdinalIgnoreCase) || b.StartsWith(a.Split(' ')[0], StringComparison.OrdinalIgnoreCase);

    /// <summary>Neustarts und Zeiten ohne Verbindung. Kurze Abbrüche der Leitung sind keiner Rede wert.</summary>
    private static async Task RestartsAsync(BastionDbContext db, Guid device, DateTimeOffset from, DateTimeOffset to, List<StoryEvent> list, CancellationToken ct)
    {
        var started = await db.Agents.AsNoTracking().Where(a => a.Id == device).Select(a => a.StartedUtc ?? a.BootTimeUtc).FirstOrDefaultAsync(ct);
        if (started is { } boot && boot >= from && boot <= to) list.Add(new(boot, "restart", "Gerät gestartet", "", null, "", null, $"/devices/{device}?tab=overview"));
        var periods = await db.Availability.AsNoTracking().Where(a => a.AgentId == device && a.EndUtc != null && a.EndUtc >= from && a.EndUtc <= to).OrderByDescending(a => a.EndUtc).Take(MaxPerKind).ToListAsync(ct);
        foreach (var p in periods)
        {
            var back = await db.Availability.AsNoTracking().Where(a => a.AgentId == device && a.StartUtc >= p.EndUtc).OrderBy(a => a.StartUtc).Select(a => (DateTimeOffset?)a.StartUtc).FirstOrDefaultAsync(ct);
            var gone = (back ?? to) - p.EndUtc!.Value;
            if (p.EndKind is null && gone < TimeSpan.FromMinutes(5)) continue;
            // Den letzten Start kennt Bastion schon genauer.
            if (p.EndKind == ShutdownKind.Restart && started is { } last && last > p.EndUtc && last - p.EndUtc < TimeSpan.FromHours(1) && list.Exists(e => e.Kind == "restart" && e.At == last)) { list.RemoveAll(e => e.Kind == "restart" && e.At == last); }
            var text = back is null || back > to ? null : gone.TotalMinutes < 1 ? "Weniger als eine Minute weg" : gone.TotalMinutes < 120 ? $"{(int)gone.TotalMinutes} Minuten weg" : $"{(int)gone.TotalHours} Stunden weg";
            list.Add(new(p.EndUtc.Value, p.EndKind is null ? "offline" : "restart", p.EndKind switch { ShutdownKind.Restart => "Neustart", null => "Verbindung weg", _ => "Heruntergefahren" }, "", text, "", null, $"/devices/{device}?tab=overview"));
        }
    }
}
