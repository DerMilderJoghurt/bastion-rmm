using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Settings;

/// <summary>PowerShell 7 und ffmpeg auf den Windows-Geräten: suchen, ausprobieren, freigeben (ab 0.80.0). Aufbau wie „Agent-Version“ und „Sensoren“.</summary>
[RequirePermission(Permissions.AgentsReleaseView, global: true, Change = Permissions.AgentsReleaseAll)]
[HandlerPermission(Permissions.AgentsReleaseCheck, "Check")]
[HandlerPermission(Permissions.AgentsReleaseTest, "Test")]
[HandlerPermission(Permissions.AgentsReleasePlan, "Automatic", "Stages")]
[HandlerPermission(Permissions.AgentsReleaseWithdraw, "Withdraw", "Delete")]
[HandlerPermission(Permissions.AgentsReleaseUpload, "Source", "Internet")]
public sealed class AgentToolsModel(BastionDbContext db, ToolReleases releases, ToolUpdates updates, ToolFetcher fetcher, AgentSource agents, AgentConnectionTracker tracker, IOptions<BastionOptions> options, AuditLog audit) : PageModel
{
    /// <param name="Row">null = aus dem Image.</param>
    public sealed record VersionRow(ToolRelease Release, ToolReleaseEntity? Row, string Style, string State, int Installed, int Tested, int TestFailed, int Waiting, long Size);
    public sealed record DeviceRow(Guid Id, string Name, string? Customer, string Platform, bool Online, string Tool, string? Installed, string From, string? Target, bool Test, string Style, string State, string? Hint, string? Planned, Guid? PlannedId);

    public IReadOnlyList<VersionRow> Versions { get; private set; } = [];
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public UpdateCards Cards { get; private set; } = null!;
    public bool Ordered => updates.Schedule.IsActive;
    public bool Automatic => updates.Settings.Order.Automatic;
    public DateTimeOffset? LastCheck => fetcher.LastCheckUtc;
    public bool AutoUpdate => options.Value.AgentAutoUpdate;
    public int Current => Devices.Count(d => d.Target is null);
    [TempData] public string? Message { get; set; }
    [TempData] public bool MessageBad { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        var order = updates.Settings.Order;
        var (stages, others, rules) = await UpdateCards.StagesAsync(db, order, UpdateCards.Tools, [.. Devices.Select(d => d.Id).Distinct().Select(updates.Schedule.RuleOf)], ct);
        var next = string.Join(", ", (await updates.NextAsync(db, ct)).Select(ToolUpdates.LabelOf));
        Cards = new(UpdateCards.Tools, true, order, Ordered, next.Length == 0 ? null : next, stages, others, rules, updates.Settings.Enabled, updates.Settings.IntervalHours, agents.Settings, fetcher.LastError, fetcher.LastCheckUtc, updates.Settings.Internet);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var states = (await db.DeviceTools.AsNoTracking().ToListAsync(ct)).ToDictionary(t => (t.AgentId, t.Tool));
        var devices = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, a.OsPlatform, a.Architecture, a.AgentRid, a.AgentVersion }).ToListAsync(ct);
        Devices = [.. devices.SelectMany(d => ToolReleases.Tools.Select(tool =>
        {
            var platform = AgentPackageCatalog.FindPlatform(AgentPackageCatalog.RidOf(d.OsPlatform, d.Architecture, d.AgentRid));
            var wanted = releases.For(d.Id, platform?.Rid, tool);
            var planned = releases.PlannedFor(d.Id, platform?.Rid, tool);
            var (state, online) = (states.GetValueOrDefault((d.Id, tool)), tracker.IsConnected(d.Id));
            // Beim eigenen PowerShell 7 gibt es für Bastion nichts zu tun.
            var target = wanted is null || state?.Own is not null || state?.Version == wanted.Version ? null : wanted.Version;
            var (style, text, hint) = Show(state, wanted, planned?.Wait, d.AgentVersion, online);
            if (state?.Own is not null) planned = null;
            return new DeviceRow(d.Id, d.Hostname, d.Customer, platform is null ? d.OsPlatform : $"{platform.Name} {platform.Architecture}", online, tool, state?.Own ?? state?.Version,
                state switch { null => "–", { Own: not null } => "Selbst installiert", { LoadedFrom: ToolStateDto.Internet } => "Aus dem Internet", { LoadedFrom: ToolStateDto.Server } => "Vom Webservice", _ => "–" },
                target, wanted is { Released: false }, style, text, hint, planned?.Release.Version, planned?.Release.Id);
        })).OrderByDescending(d => d.Test).ThenByDescending(d => d.Style == "bad").ThenByDescending(d => d.Planned is not null)];

        var rows = await db.ToolReleases.AsNoTracking().ToDictionaryAsync(r => r.Id, ct);
        Versions = [.. releases.All.Select(r =>
        {
            var row = r.Id is { } id ? rows.GetValueOrDefault(id) : null;
            var mine = Devices.Where(d => d.Tool == r.Tool).ToList();
            var superseded = releases.All.Any(x => x.Tool == r.Tool && x.Released && ToolReleases.Order.Compare(x.Version, r.Version) > 0);
            var tests = mine.Where(d => r.TestAgents.Contains(d.Id)).ToList();
            var (style, state) = r.Files.Count == 0 ? ("warn", "Datei fehlt") : r.Released ? superseded && r.Id is null ? ("", "Überholt") : ("ok", r.Id is null ? "Mitgeliefert" : "Freigegeben")
                : row?.WithdrawnUtc is not null ? ("", "Zurückgezogen") : superseded ? ("", "Überholt") : tests.Count > 0 ? ("info", "Im Test") : ("warn", "Wartet auf Freigabe");
            return new VersionRow(r, row, style, state, mine.Count(d => d.Installed == r.Version && d.From != "Selbst installiert"), tests.Count(d => d.Installed == r.Version), tests.Count(d => d.Target == r.Version && d.Style == "bad"),
                mine.Count(d => d.Planned == r.Version), r.Files.Values.Select(f => f.Source?.SizeBytes ?? f.SizeBytes).DefaultIfEmpty().Max());
        })];
    }

    private static (string Style, string State, string? Hint) Show(DeviceToolEntity? state, ToolRelease? wanted, AgentWait? wait, string? agent, bool online)
    {
        if (state?.Own is not null) return ("", "Eigene Installation", "PowerShell 7 ist auf dem Gerät selbst installiert. Bastion benutzt es und fasst es nicht an.");
        if (wanted is null) return ("", "Nicht verfügbar", "Für dieses Gerät gibt es noch kein Paket.");
        if (state?.FailedVersion == wanted.Version) return ("bad", "Fehlgeschlagen", state.Error);
        if (wait is not null) return (wait.Reason == AgentWaitReason.Failed ? "warn" : "", wait.Reason == AgentWaitReason.Failed ? "Angehalten" : "Geplant", UpdateCards.Explain(wait));
        if (state?.Version == wanted.Version) return ("ok", "Aktuell", null);
        if (!AgentFeatures.Supports(agent, AgentFeatures.ToolSourceMinVersion)) return ("", "Unbekannt", $"Ihren Stand melden Geräte ab Agent {AgentFeatures.ToolSourceMinVersion}.");
        return online ? ("info", "Wird verteilt", "Läuft auf dem Gerät eine Fernwartung, wartet das Update auf ihr Ende.") : ("", "Wartet auf Verbindung", null);
    }

    public async Task<IActionResult> OnPostCheckAsync(CancellationToken ct)
    {
        try
        {
            var r = await fetcher.CheckAsync(ct);
            return Back(!r.Devices ? "Es gibt noch kein Windows-Gerät, das PowerShell 7 oder ffmpeg braucht." : r.Added.Count == 0 && r.Released.Count == 0 ? "Es gibt keine neueren Versionen."
                : r.Released.Count > 0 ? $"Geholt, geprüft und freigegeben: {string.Join(", ", r.Released)}." : $"Geholt und geprüft: {string.Join(", ", r.Added)}. Die Geräte bekommen das erst nach deiner Freigabe.");
        }
        catch (AgentPackageException ex) { return Back(ex.Message, bad: true); }
    }

    public async Task<IActionResult> OnPostSourceAsync(bool enabled, int interval, CancellationToken ct)
    {
        if (!AgentSourceSettings.IsInterval(interval)) return Back("Nicht gespeichert: Bitte einen Abstand zwischen 1 Stunde und 30 Tagen wählen.", bad: true);
        await updates.SaveAsync(db, updates.Settings with { Enabled = enabled, IntervalHours = interval }, ct);
        await audit.WriteAsync("tools.source", null, $"{(enabled ? "ein" : "aus")}, {AgentSourceSettings.Label(interval)}", ct);
        return Back("Suche gespeichert.");
    }

    public async Task<IActionResult> OnPostInternetAsync(bool internet, CancellationToken ct)
    {
        if (internet == updates.Settings.Internet) return RedirectToPage();
        await updates.SaveAsync(db, updates.Settings with { Internet = internet }, ct);
        await audit.WriteAsync("tools.internet", null, internet ? "aus dem Internet, sonst vom Webservice" : "nur vom Webservice", ct);
        return Back(internet ? "Die Geräte laden ab jetzt zuerst aus dem Internet." : "Die Geräte laden ab jetzt nur noch vom Webservice.");
    }

    public async Task<IActionResult> OnPostAutomaticAsync(bool automatic, CancellationToken ct)
    {
        var order = updates.Settings.Order;
        if (automatic == order.Automatic) return RedirectToPage();
        await updates.SaveAsync(db, updates.Settings with { Rollout = order with { Automatic = automatic, Decided = true } }, ct);
        await audit.WriteAsync("tools.auto", null, automatic ? "ein" : "aus", ct);
        if (!automatic) return Back("Neue Versionen warten wieder auf deine Freigabe.");
        var released = await updates.ApplyAsync(db, audit, ct);
        return Back("Neue Versionen verteilen sich ab jetzt von selbst." + (released.Count == 0 ? "" : $" Damit freigegeben: {string.Join(", ", released)}."));
    }

    public async Task<IActionResult> OnPostStagesAsync(string[]? rule, int[]? days, string[]? from, string[]? to, bool hold, CancellationToken ct)
    {
        var (order, text, problem) = await UpdateCards.ReadStagesAsync(db, updates.Settings.Order, rule, days, from, to, hold, ct);
        if (order is null) return Back(problem!, bad: true);
        await updates.SaveAsync(db, updates.Settings with { Rollout = order }, ct);
        await audit.WriteAsync("tools.stages", null, text, ct);
        return Back("Reihenfolge gespeichert. Geräte, die jetzt dran sind, bekommen ihr Update innerhalb einer Minute.");
    }

    /// <summary>„Jetzt“: ein wartendes Gerät oder alle, die auf diese Version warten. „Nur von Hand“ bleibt bei „alle“ außen vor. Ohne Version versucht ein Gerät es nach einem Fehler noch einmal.</summary>
    public async Task<IActionResult> OnPostNowAsync(Guid? id, Guid? agent, CancellationToken ct)
    {
        var devices = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && (agent == null || a.Id == agent)).OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, a.OsPlatform, a.Architecture, a.AgentRid }).ToListAsync(ct);
        if (id is null)
        {
            if (agent is null || devices.Count == 0) return Back("Dieses Gerät gibt es nicht mehr.", bad: true);
            if (!tracker.IsConnected(agent.Value)) return Back($"„{devices[0].Hostname}“ ist gerade nicht verbunden.", bad: true);
            updates.PushInBackground([agent.Value], now: true);
            return Back($"„{devices[0].Hostname}“ versucht es noch einmal.");
        }
        if (await FindAsync(id.Value, ct) is not { ReleasedUtc: not null } release) return Back("Diese Version ist nicht mehr freigegeben.", bad: true);
        var due = devices.Where(d => releases.PlannedFor(d.Id, AgentPackageCatalog.RidOf(d.OsPlatform, d.Architecture, d.AgentRid), release.Tool) is { } plan && plan.Release.Id == release.Id && (agent is not null || plan.Wait.Reason != AgentWaitReason.Manual)).ToList();
        var label = ToolUpdates.LabelOf(release);
        if (due.Count == 0) return Back($"Auf {label} wartet kein passendes Gerät mehr.");
        // Dieselbe Liste wie bei Testgeräten: Wer darauf steht, bekommt die Version unabhängig von der Reihenfolge.
        release.TestAgents = [.. release.TestAgents.Union(due.Select(d => d.Id))];
        await ChangedAsync("tools.now", release, string.Join(", ", due.Select(d => d.Hostname)), ct);
        updates.PushInBackground([.. due.Select(d => d.Id)], now: true);
        return Back(due.Count == 1 ? $"„{due[0].Hostname}“ bekommt {label} jetzt." : $"{due.Count} Geräte bekommen {label} jetzt.");
    }

    public async Task<IActionResult> OnPostTestAsync(Guid id, Guid[]? agents, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { ReleasedUtc: null } release) return Back("Diese Version gibt es nicht mehr oder sie ist schon freigegeben.", bad: true);
        var chosen = await db.Agents.AsNoTracking().Where(a => (agents ?? Array.Empty<Guid>()).Contains(a.Id) && a.OsPlatform == "windows").OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname }).ToListAsync(ct);
        release.TestAgents = [.. chosen.Select(a => a.Id)];
        if (chosen.Count > 0) release.WithdrawnUtc = null;
        await ChangedAsync("tools.test", release, chosen.Count == 0 ? "keine Testgeräte mehr" : string.Join(", ", chosen.Select(a => a.Hostname)), ct);
        updates.PushInBackground(now: true);
        var label = ToolUpdates.LabelOf(release);
        return Back(chosen.Count == 0 ? $"{label} geht an keine Testgeräte mehr." : chosen.Count == 1 ? $"{label} geht jetzt an 1 Testgerät." : $"{label} geht jetzt an {chosen.Count} Testgeräte.");
    }

    public async Task<IActionResult> OnPostReleaseAsync(Guid id, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { ReleasedUtc: null } release) return Back("Diese Version gibt es nicht mehr oder sie ist schon freigegeben.", bad: true);
        (release.ReleasedUtc, release.ReleasedBy, release.WithdrawnUtc) = (DateTimeOffset.UtcNow, User.Identity?.Name, null);
        await ChangedAsync("tools.release", release, "", ct);
        updates.PushInBackground();
        var label = ToolUpdates.LabelOf(release);
        return Back(Ordered ? $"{label} ist freigegeben und geht in der eingestellten Reihenfolge an die Geräte." : $"{label} ist für alle Geräte freigegeben. Verbundene Geräte aktualisieren sich jetzt nacheinander, alle anderen nach dem nächsten Verbinden.");
    }

    public async Task<IActionResult> OnPostWithdrawAsync(Guid id, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { } release) return Back("Diese Version gibt es nicht mehr.", bad: true);
        (release.ReleasedUtc, release.ReleasedBy, release.WithdrawnUtc, release.TestAgents) = (null, null, DateTimeOffset.UtcNow, []);
        await ChangedAsync("tools.withdraw", release, "", ct);
        updates.PushInBackground();
        return Back($"{ToolUpdates.LabelOf(release)} wird nicht mehr verteilt. Es gilt wieder die Version davor.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { } release) return Back("Diese Version gibt es nicht mehr.", bad: true);
        if (release.ReleasedUtc is not null) return Back("Bitte die Version zuerst zurückziehen.", bad: true);
        await fetcher.DeleteAsync(db, release, ct);
        // Sonst holt die nächste Suche sie gleich wieder.
        await updates.SaveAsync(db, updates.Settings with { Skip = [.. (updates.Settings.Skip ?? []).Append(ToolSchedule.Key(release.Tool, release.Version)).Distinct().TakeLast(100)] }, ct);
        await audit.WriteAsync("tools.delete", ToolUpdates.LabelOf(release), "", ct);
        updates.PushInBackground();
        return Back($"{ToolUpdates.LabelOf(release)} gelöscht.");
    }

    private Task<ToolReleaseEntity?> FindAsync(Guid id, CancellationToken ct) => db.ToolReleases.FirstOrDefaultAsync(r => r.Id == id, ct);

    private async Task ChangedAsync(string action, ToolReleaseEntity release, string details, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        await updates.Schedule.ReloadFailedAsync(db, ct);
        await audit.WriteAsync(action, ToolUpdates.LabelOf(release), details, ct);
    }

    private RedirectToPageResult Back(string message, bool bad = false)
    {
        (Message, MessageBad) = (message, bad);
        return RedirectToPage();
    }
}
