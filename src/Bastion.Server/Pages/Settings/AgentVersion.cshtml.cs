using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Settings;

/// <summary>Agent-Versionen hochladen, an Testgeräte geben und für alle freigeben (ab 0.59.0).</summary>
[RequirePermission(Permissions.AgentsRelease, global: true)]
public sealed class AgentVersionModel(
    BastionDbContext db,
    AgentReleases releases,
    AgentUpdateOffers offers,
    AgentImport import,
    AgentSource source,
    AgentRollout rollout,
    AgentSchedule schedule,
    AgentConnectionTracker tracker,
    IOptions<BastionOptions> options,
    AuditLog audit,
    ILogger<AgentVersionModel> logger) : PageModel
{
    /// <summary>Ab dieser Version läuft beim Update die neue Version zur Probe neben der alten.</summary>
    public const string ParallelVersion = "0.57.0";

    public sealed record VersionRow(AgentReleaseEntity Release, string Style, string State, int Installed, int Tested, int TestFailed, int Waiting);
    public sealed record StageRow(AgentStage Stage, string Name, bool Active, int Devices);
    public sealed record DeviceRow(Guid Id, string Name, string? Customer, string Platform, string Installed, string? Target, bool Test, bool Online,
        string Style, string State, string? Hint, string? Planned = null);

    public IReadOnlyList<VersionRow> Versions { get; private set; } = [];
    public IReadOnlyList<DeviceRow> Devices { get; private set; } = [];
    public AgentSource Source => source;
    public AgentRolloutSettings Rollout => rollout.Settings;
    /// <summary>Version, die das Einschalten der automatischen Updates sofort verteilt.</summary>
    public string? NextAutomatic { get; private set; }
    public IReadOnlyList<StageRow> Stages { get; private set; } = [];
    public int OtherDevices { get; private set; }
    /// <summary>Zuweisungen, die für Agent-Updates gedacht sind (Typ „Agent-Updates“ oder „Alle“) oder schon verwendet werden.</summary>
    public IReadOnlyList<Bastion.Server.Assignments.AssignmentTarget> Rules { get; private set; } = [];
    public bool Ordered => schedule.IsActive;
    public bool AutoUpdate => options.Value.AgentAutoUpdate;
    public int Current => Devices.Count(d => d.Target is null);
    [TempData] public string? Message { get; set; }
    [TempData] public bool MessageBad { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        var rules = await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct);
        Rules = rules.Where(r => r.Type is "agent" or "all" || rollout.StageOf(r.Id) is not null).ToList();
        var hits = Devices.Select(d => schedule.RuleOf(d.Id)).ToList();
        Stages = (rollout.Settings.Stages ?? []).Select(s => (Stage: s, Rule: rules.FirstOrDefault(r => r.Id == s.RuleId))).Where(x => x.Rule is not null)
            .Select(x => new StageRow(x.Stage, x.Rule!.Name, x.Rule.Active, hits.Count(h => h == x.Stage.RuleId))).ToList();
        OtherDevices = hits.Count(h => h is null);
        NextAutomatic = (await rollout.NextAsync(db, ct))?.Version;
    }

    /// <summary>Stand für die Anzeige, solange Updates laufen.</summary>
    public async Task<IActionResult> OnGetStateAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        return Partial("_AgentVersionState", this);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var agents = await db.Agents.AsNoTracking().OrderBy(a => a.Hostname)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, a.OsPlatform, a.Architecture, a.AgentVersion, a.AgentUpdateJson }).ToListAsync(ct);
        var testing = releases.All.Where(r => !r.Released).SelectMany(r => r.TestAgents).ToHashSet();
        Devices = agents.Select(a =>
        {
            var rid = AgentPackageCatalog.RidOf(a.OsPlatform, a.Architecture);
            var target = releases.PendingFor(a.Id, a.AgentVersion, rid);
            var online = tracker.IsConnected(a.Id);
            var (style, state, hint) = AgentUpdateStatus.Show(target, AgentUpdateStatus.Parse(a.AgentUpdateJson), online, now, AgentUpdateStatus.StuckFor(a.AgentUpdateJson, a.AgentVersion, now) is not null);
            var platform = AgentPackageCatalog.FindPlatform(rid);
            string? planned = null;
            if (target is null && releases.PlannedFor(a.Id, a.AgentVersion, rid) is { } plan)
                (planned, style, state, hint) = (plan.Release.Version, plan.Wait.Reason == AgentWaitReason.Failed ? "warn" : "", plan.Wait.Reason == AgentWaitReason.Failed ? "Angehalten" : "Geplant", Explain(plan.Wait));
            return new DeviceRow(a.Id, a.Hostname, a.Customer, platform is null ? a.OsPlatform : $"{platform.Name} {platform.Architecture}", a.AgentVersion, target, testing.Contains(a.Id), online, style, state, hint, planned);
        }).OrderByDescending(d => d.Test).ThenByDescending(d => d.Target is not null).ThenByDescending(d => d.Planned is not null).ToList();

        var byId = Devices.ToDictionary(d => d.Id);
        var rows = (await db.AgentReleases.AsNoTracking().Where(r => r.Kind == AgentReleaseEntity.AgentKind).ToListAsync(ct)).Where(releases.IsAvailable);
        Versions = rows.OrderByDescending(r => r.Version, Comparer<string>.Create(UpdateSignature.CompareVersions)).Select(r =>
        {
            var superseded = releases.All.Any(x => x.Released && UpdateSignature.CompareVersions(x.Version, r.Version) > 0);
            var tests = r.TestAgents.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            var (style, state) = r.ReleasedUtc is not null ? ("ok", "Freigegeben") : r.WithdrawnUtc is not null ? ("", "Zurückgezogen") : superseded ? ("", "Überholt") : tests.Count > 0 ? ("info", "Im Test") : ("warn", "Wartet auf Freigabe");
            return new VersionRow(r, style, state, Devices.Count(d => d.Installed == r.Version), tests.Count(d => d.Installed == r.Version), tests.Count(d => d.Target == r.Version && d.Style == "bad"), Devices.Count(d => d.Planned == r.Version));
        }).ToList();
    }

    /// <summary>Paket als Rohdaten im Rumpf. So landet es direkt auf der Platte statt erst im Formularspeicher.</summary>
    public async Task<IActionResult> OnPostUploadAsync(string? sha256, CancellationToken ct)
    {
        if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = AgentPackageUpload.MaxBytes;
        if (AgentPackageUpload.NormalizeHash(sha256) is not { } expected) return Fail("Bitte die Prüfsumme (SHA-256, 64 Zeichen) einfügen.");
        try
        {
            var release = await import.RunAsync(db, Request.Body, expected, AgentReleaseEntity.FromUpload, User.Identity?.Name, ct);
            await audit.WriteAsync("agentversion.upload", release.Version, $"SHA-256 {expected}", ct);
            Message = $"Agent {release.Version} hochgeladen. Er geht erst an Geräte, wenn du Testgeräte auswählst oder ihn freigibst.";
            return new JsonResult(new { ok = true });
        }
        catch (AgentPackageException ex)
        {
            await audit.WriteAsync("agentversion.upload", "", $"SHA-256 {expected}", CancellationToken.None, ex.Message);
            return Fail(ex.Message);
        }
    }

    /// <summary>„Jetzt suchen“: Der Abruf darf dauern, das Paket hat rund 250 MB.</summary>
    public async Task<IActionResult> OnPostCheckAsync(CancellationToken ct)
    {
        try
        {
            return await source.CheckAsync(ct) is { } version
                ? Back(releases.All.Any(r => r.Version == version && r.Released) ? $"Agent {version} von GitHub geholt, geprüft und für alle freigegeben." : $"Agent {version} von GitHub geholt und geprüft. Er geht erst an Geräte, wenn du Testgeräte auswählst oder ihn freigibst.")
                : Back("Es gibt keine neuere Agent-Version.");
        }
        catch (AgentPackageException ex) { return Back(ex.Message, bad: true); }
    }

    public async Task<IActionResult> OnPostSourceAsync(bool enabled, string? repository, string? publicKey, int interval, CancellationToken ct)
    {
        if (AgentSource.NormalizeRepository(repository) is not { } repo) return Back("Die Paketquelle nicht gespeichert: Bitte das GitHub-Repository als „name/repository“ angeben.", bad: true);
        var key = publicKey?.Trim() ?? "";
        if (key.Length > 0 && AgentSourceSettings.TryKey(key) is null) return Back("Die Paketquelle nicht gespeichert: Der Schlüssel ist kein öffentlicher Ed25519-Schlüssel (44 Zeichen, Base64).", bad: true);
        if (!AgentSourceSettings.IsInterval(interval)) return Back("Die Paketquelle nicht gespeichert: Bitte ein Intervall aus der Liste wählen.", bad: true);
        var before = source.Settings;
        // Die Sperre für gelöschte Versionen gilt nur für die Quelle, aus der sie kamen.
        await source.SaveAsync(db, new AgentSourceSettings(enabled, repo, key, repo == before.Repository ? before.Skip : null, interval), ct);
        await audit.WriteAsync("agentversion.source", null, $"{(enabled ? "ein" : "aus")}, {repo}, {source.Settings.IntervalLabel}{(key == before.PublicKey ? "" : ", Schlüssel geändert: " + (key.Length == 0 ? "keiner" : key))}", ct);
        return Back("Paketquelle gespeichert.");
    }

    public async Task<IActionResult> OnPostAutomaticAsync(bool automatic, CancellationToken ct)
    {
        if (automatic == rollout.Settings.Automatic) return RedirectToPage();
        await rollout.SaveAsync(db, rollout.Settings with { Automatic = automatic }, ct);
        await audit.WriteAsync("agentversion.auto", null, automatic ? "ein" : "aus", ct);
        if (!automatic) return Back("Neue Agent-Versionen warten wieder auf deine Freigabe.");
        return Back(await rollout.ApplyAsync(db, audit, ct) is { } version
            ? $"Neue Agent-Versionen verteilen sich ab jetzt von selbst. Agent {version} ist damit freigegeben{(Ordered ? " und geht in der eingestellten Reihenfolge an die Geräte" : " und geht an alle Geräte")}."
            : "Neue Agent-Versionen verteilen sich ab jetzt von selbst.");
    }

    private static string Explain(AgentWait wait)
    {
        var text = wait.Reason switch
        {
            AgentWaitReason.Manual => "Nur von Hand",
            AgentWaitReason.Failed => "Die Version ist auf einem anderen Gerät gescheitert",
            AgentWaitReason.Time when wait.From is { } from => $"Ab {from.ToLocalTime():dd.MM.yyyy HH:mm}",
            _ => "Wird gleich zugeordnet",
        };
        return wait.Rule is null ? text : $"{text} ({wait.Rule})";
    }

    /// <summary>Reihenfolge speichern. Die Listen gehören zeilenweise zusammen, die letzte Zeile ohne Regel gilt für alle übrigen Geräte.</summary>
    public async Task<IActionResult> OnPostStagesAsync(string[]? rule, int[]? days, string[]? from, string[]? to, bool hold, CancellationToken ct)
    {
        if (rule is null || days is null || from is null || to is null || rule.Length != days.Length || rule.Length != from.Length || rule.Length != to.Length)
            return Back("Die Reihenfolge nicht gespeichert: Die Eingabe war unvollständig.", bad: true);
        var known = (await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct)).ToDictionary(r => r.Id, r => r.Name);
        List<AgentStage> stages = [];
        AgentStage? others = null;
        for (var i = 0; i < rule.Length; i++)
        {
            if (ParseStage(rule[i], days[i], from[i], to[i], out var problem) is not { } stage) return Back($"Die Reihenfolge nicht gespeichert: {problem}", bad: true);
            if (stage.RuleId is not { } id) { others = stage; continue; }
            if (!known.ContainsKey(id)) return Back("Die Reihenfolge nicht gespeichert: Eine der Zuweisungen gibt es nicht mehr.", bad: true);
            if (stages.Any(s => s.RuleId == id)) return Back($"Die Reihenfolge nicht gespeichert: „{known[id]}“ kommt doppelt vor.", bad: true);
            stages.Add(stage);
        }
        if (others == new AgentStage()) others = null;
        await rollout.SaveAsync(db, rollout.Settings with { Stages = stages.Count == 0 ? null : stages, Others = others, HoldOnFailure = hold }, ct);
        await audit.WriteAsync("agentversion.stages", null, string.Join("; ", stages.Select(s => $"{known[s.RuleId!.Value]}: {s.Label}").Append($"Alle übrigen: {(others ?? new()).Label}")) + (hold ? "" : "; bei Fehlern nicht anhalten"), ct);
        return Back("Reihenfolge gespeichert. Geräte, die jetzt dran sind, bekommen ihr Update innerhalb einer Minute.");
    }

    internal static AgentStage? ParseStage(string? rule, int days, string? from, string? to, out string? problem)
    {
        problem = null;
        Guid? id = null;
        if (!string.IsNullOrEmpty(rule))
        {
            if (!Guid.TryParse(rule, out var parsed)) { problem = "Bitte in jeder Zeile eine Zuweisung wählen."; return null; }
            id = parsed;
        }
        if (AgentStage.Choices.All(c => c.Days != days)) { problem = "Bitte eine Wartezeit aus der Liste wählen."; return null; }
        if (days == AgentStage.Manual || string.IsNullOrEmpty(from) && string.IsNullOrEmpty(to)) return new AgentStage(id, days);
        if (!AgentStage.TryTime(from, out _) || !AgentStage.TryTime(to, out _) || from == to) { problem = "Bitte zwei verschiedene Uhrzeiten angeben oder beide leer lassen."; return null; }
        return new AgentStage(id, days, from, to);
    }

    /// <summary>„Jetzt“: ein wartendes Gerät oder alle, die auf diese Version warten. „Nur von Hand“ bleibt bei „alle“ außen vor.</summary>
    public async Task<IActionResult> OnPostNowAsync(string? version, Guid? agent, CancellationToken ct)
    {
        var release = await db.AgentReleases.FirstOrDefaultAsync(r => r.Version == version && r.ReleasedUtc != null && r.Kind == AgentReleaseEntity.AgentKind, ct);
        if (release is null) return Back("Diese Version ist nicht mehr freigegeben.", bad: true);
        var agents = (await db.Agents.AsNoTracking().Where(a => agent == null || a.Id == agent).WithoutInventory().ToListAsync(ct))
            .Where(a => releases.PlannedFor(a.Id, a.AgentVersion, AgentPackageCatalog.RidOf(a)) is { } plan && plan.Release.Id == release.Id && (agent is not null || plan.Wait.Reason != AgentWaitReason.Manual)).ToList();
        if (agents.Count == 0) return Back($"Auf Agent {release.Version} wartet kein passendes Gerät mehr.");
        // Dieselbe Liste wie bei Testgeräten: Wer darauf steht, bekommt die Version unabhängig von der Reihenfolge.
        release.TestAgents = release.TestAgents.Union(agents.Select(a => a.Id)).ToList();
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        await audit.WriteAsync("agentversion.now", release.Version, string.Join(", ", agents.Select(a => a.Hostname)), ct);
        offers.PushInBackground(agents, logger);
        return Back(agents.Count == 1 ? $"„{agents[0].Hostname}“ bekommt Agent {release.Version} jetzt." : $"{agents.Count} Geräte bekommen Agent {release.Version} jetzt.");
    }

    private JsonResult Fail(string message) => new(new { ok = false, message }) { StatusCode = StatusCodes.Status400BadRequest };

    public async Task<IActionResult> OnPostTestAsync(Guid id, Guid[]? agents, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { ReleasedUtc: null } release) return Back("Diese Version gibt es nicht mehr oder sie ist schon freigegeben.", bad: true);
        var chosen = await db.Agents.AsNoTracking().Where(a => (agents ?? Array.Empty<Guid>()).Contains(a.Id)).WithoutInventory().ToListAsync(ct);
        var added = chosen.Where(a => !release.TestAgents.Contains(a.Id)).ToList();
        release.TestAgents = chosen.Select(a => a.Id).ToList();
        if (chosen.Count > 0) release.WithdrawnUtc = null;
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        await audit.WriteAsync("agentversion.test", release.Version, chosen.Count == 0 ? "keine Testgeräte mehr" : string.Join(", ", chosen.Select(a => a.Hostname)), ct);
        // Auch schon ausgewählte Geräte, damit ein gescheiterter Versuch so wiederholt werden kann.
        offers.PushInBackground(chosen, logger);
        return Back(chosen.Count == 0 ? $"Agent {release.Version} geht an keine Testgeräte mehr." : $"Agent {release.Version} geht an {Count(chosen.Count)}{(added.Count < chosen.Count && added.Count > 0 ? $", davon {added.Count} neu" : "")}.");
    }

    public async Task<IActionResult> OnPostReleaseAsync(Guid id, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { ReleasedUtc: null } release) return Back("Diese Version gibt es nicht mehr oder sie ist schon freigegeben.", bad: true);
        (release.ReleasedUtc, release.ReleasedBy, release.WithdrawnUtc) = (DateTimeOffset.UtcNow, User.Identity?.Name, null);
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        await audit.WriteAsync("agentversion.release", release.Version, "", ct);
        offers.PushInBackground(await db.Agents.AsNoTracking().WithoutInventory().ToListAsync(ct), logger);
        return Back(Ordered ? $"Agent {release.Version} ist freigegeben und geht in der eingestellten Reihenfolge an die Geräte." : $"Agent {release.Version} ist für alle Geräte freigegeben. Verbundene Geräte aktualisieren sich jetzt nacheinander, alle anderen nach dem nächsten Verbinden.");
    }

    public async Task<IActionResult> OnPostWithdrawAsync(Guid id, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { } release) return Back("Diese Version gibt es nicht mehr.", bad: true);
        (release.ReleasedUtc, release.ReleasedBy, release.WithdrawnUtc, release.TestAgents) = (null, null, DateTimeOffset.UtcNow, []);
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        await audit.WriteAsync("agentversion.withdraw", release.Version, "", ct);
        return Back($"Agent {release.Version} wird nicht mehr verteilt. Geräte, die ihn schon haben, behalten ihn.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { Stored: true } release) return Back("Die Version aus dem Image lässt sich nicht löschen.", bad: true);
        if (release.ReleasedUtc is not null) return Back("Bitte die Version zuerst zurückziehen.", bad: true);
        await import.DeleteAsync(db, release, ct);
        // Sonst holt die nächste Suche sie gleich wieder.
        if (release.Source == AgentReleaseEntity.FromGitHub) await source.SaveAsync(db, source.Settings with { Skip = release.Version }, ct);
        await audit.WriteAsync("agentversion.delete", release.Version, "", ct);
        return Back($"Agent {release.Version} gelöscht.");
    }

    private Task<AgentReleaseEntity?> FindAsync(Guid id, CancellationToken ct) => db.AgentReleases.FirstOrDefaultAsync(r => r.Id == id && r.Kind == AgentReleaseEntity.AgentKind, ct);

    private static string Count(int n) => n == 1 ? "1 Testgerät" : $"{n} Testgeräte";

    private RedirectToPageResult Back(string message, bool bad = false)
    {
        (Message, MessageBad) = (message, bad);
        return RedirectToPage();
    }
}
