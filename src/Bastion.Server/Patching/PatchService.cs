using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Chat;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Patching;

/// <summary>
/// Patchmanagement für Windows (ab 0.98.0): installiert Updates nach Richtlinie und nach Plan, startet danach neu und sagt den Agents, ob Windows selbst noch installieren darf.
/// Was läuft, steht als Durchgang in der Datenbank, deshalb geht es nach einem Neustart des Servers weiter.
/// </summary>
public sealed class PatchService(IServiceScopeFactory scopes, ScheduleZones zones, AgentConnectionTracker tracker, AgentActionService actions, InstallQueues installs, PatchGuard guard, OfficeVersions office, ExtensionCatalog extensions,
    TimeProvider time, ILogger<PatchService> logger)
{
    /// <summary>So viele Geräte bekommen gleichzeitig einen Auftrag. Jedes lädt danach seine Updates.</summary>
    private const int AtOnce = 16;
    /// <summary>So lange vor dem Termin sucht das Gerät noch einmal nach Updates.</summary>
    private static readonly TimeSpan ScanAhead = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ScanAge = TimeSpan.FromHours(6), ScanWait = TimeSpan.FromMinutes(20), Settle = TimeSpan.FromSeconds(30), Retry = TimeSpan.FromMinutes(1), JobLimit = TimeSpan.FromHours(6), JobMax = TimeSpan.FromHours(24), Again = TimeSpan.FromHours(24);

    private readonly SemaphoreSlim _gate = new(1, 1), _syncing = new(1, 1), _places = new(AtOnce, AtOnce);
    private readonly DateTimeOffset _started = time.GetUtcNow();
    /// <summary>Geräte, an denen gerade ein Auftrag hängt.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();
    /// <summary>Wann zuletzt gesucht, gesendet oder erfolglos versucht wurde.</summary>
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _scans = new(), _tried = new();
    /// <summary>Was ein Agent zuletzt vorgegeben bekam, damit ein Fehlschlag nicht alle paar Sekunden wiederholt wird.</summary>
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, string Wanted)> _states = new();
    /// <summary>Verpasste Termine, zu denen das Gerät in Wirklichkeit da war.</summary>
    private readonly ConcurrentDictionary<(Guid Agent, DateTimeOffset Slot), byte> _there = new();
    /// <summary>Ergebnisse, die schneller da waren als die Nummer des Auftrags.</summary>
    private static readonly ConcurrentDictionary<string, (JobResultDto Result, DateTimeOffset At)> Early = new();
    private volatile PatchBook _book = new();

    public PatchBook Book => _book;

    // ---------- Stand ----------

    public async Task<List<PatchDevice>> DevicesAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
        => (await agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null)
                .Select(a => new { a.Id, a.Hostname, a.DeviceType, a.DeviceTypeOverride, a.SiteId, Customer = (Guid?)a.Site!.CustomerId, CustomerName = a.Site.Customer!.Name, a.TimeZone, a.AgentVersion, a.LastSeenUtc, a.HealthJson, a.PatchState, a.StartedUtc }).ToListAsync(ct))
            .Select(a => new PatchDevice(a.Id, a.Hostname, AgentEntity.TypeOf("windows", a.DeviceType, a.DeviceTypeOverride) ?? "–", a.SiteId, a.Customer, a.CustomerName ?? "", zones.For(a.Id, a.SiteId, null, a.Customer, null, a.TimeZone).Zone, a.AgentVersion, a.LastSeenUtc, HealthStore.Parse(a.HealthJson), a.PatchState, a.StartedUtc)).ToList();

    /// <summary>Liest Richtlinien, Sperr-Regeln und Kategorien neu und wertet aus, für wen sie gelten. Danach erfahren es die Agents.</summary>
    public async Task SyncAsync(BastionDbContext db, CancellationToken ct)
    {
        await _syncing.WaitAsync(ct);
        try
        {
            var devices = await DevicesAsync(db, db.Agents, ct);
            foreach (var d in devices) _names[d.Id] = d.Name;
            await LearnAsync(db, PatchRules.Standing.Concat(devices.SelectMany(d => d.Updates).Where(u => string.IsNullOrEmpty(u.Categories) && !string.IsNullOrEmpty(u.Category)).Select(u => u.Category!).Distinct().Select(n => new UpdateCategoryDto("", n, null, null))), ct);
            var policies = await db.PatchPolicies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
            var blocks = await db.PatchBlocks.AsNoTracking().OrderBy(b => b.Name).ToListAsync(ct);
            var pairs = policies.SelectMany(p => p.Rules.Select(r => (r, p))).DistinctBy(x => x.r).ToList();
            var scoped = blocks.Where(b => b.RuleId is not null).ToList();
            Dictionary<Guid, IReadOnlyList<PatchHit>> hits = [];
            Dictionary<Guid, HashSet<Guid>> blockDevices = [];
            if (pairs.Count + scoped.Count > 0)
            {
                var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null && a.OsPlatform == "windows"), ct);
                hits = AssignmentPick.Hits(facts, entities, pairs, _ => 0, evaluator).ToDictionary(h => h.Key, h => (IReadOnlyList<PatchHit>)[.. h.Value.Select(x => new PatchHit(x.Rule, x.Target.Name, x.Target.Href, x.Target.Priority)).OrderByDescending(x => x.Policy.Enabled).ThenByDescending(x => x.Policy.Priority)]);
                var targets = AssignmentTargets.Of(entities).Where(t => t.Active).DistinctBy(t => t.Id).ToDictionary(t => t.Id);
                foreach (var b in scoped)
                    if (targets.TryGetValue(b.RuleId!.Value, out var target)) blockDevices[b.Id] = facts.Where(f => evaluator.Matches(target, f)).Select(f => f.Id).ToHashSet();
            }
            PatchBook book = new() { Categories = await db.PatchCategories.AsNoTracking().ToListAsync(ct), Policies = policies, Blocks = blocks, Hits = hits, BlockDevices = blockDevices };
            _book = book;
            guard.Set(devices.Select(d => (d.Id, Blocked: (IReadOnlySet<string>)book.Blocked(d))).Where(x => x.Blocked.Count > 0).ToDictionary(x => x.Id, x => x.Blocked));
            Changed(book, devices);
            Tell(book, devices);
            await NowAsync(db, book, devices, ct);
        }
        finally { _syncing.Release(); }
    }

    /// <summary>Nimmt neue Kategorien auf. Gibt es eine schon, bleibt die eigene Bewertung.</summary>
    public async Task LearnAsync(BastionDbContext db, IEnumerable<UpdateCategoryDto> reported, CancellationToken ct)
    {
        var list = reported.ToList();
        if (list.Count == 0) return;
        var known = await db.PatchCategories.ToListAsync(ct);
        var fresh = PatchRules.Unknown(list, known, time.GetUtcNow()).ToList();
        db.PatchCategories.AddRange(fresh);
        try
        {
            await db.SaveChangesAsync(ct);
            foreach (var c in fresh) logger.LogInformation("Patchmanagement: Neue Update-Kategorie „{Category}“ aufgenommen", c.Name.ReplaceLineEndings(" "));
        }
        // Zwei Geräte haben dieselbe neue Kategorie gleichzeitig gemeldet.
        catch (DbUpdateException) { foreach (var e in db.ChangeTracker.Entries<PatchCategoryEntity>().ToList()) e.State = EntityState.Detached; }
    }

    /// <summary>Aus der Meldung eines Geräts: Kategorien seiner ausstehenden Updates.</summary>
    public Task LearnAsync(BastionDbContext db, string updatesJson, CancellationToken ct)
        => JsonSerializer.Deserialize<UpdateStateDto>(updatesJson, JsonSerializerOptions.Web)?.Categories is { Count: > 0 } found ? LearnAsync(db, found, ct) : Task.CompletedTask;

    // ---------- Nach dem Neustart ----------

    internal const string AgainText = "Windows meldete Erfolg, bietet das Update nach dem Neustart aber wieder an.";
    /// <summary>So lange nach dem Durchgang schaut Bastion nach. Eine Rückfrage beim Benutzer kann den Neustart fast sieben Tage hinausschieben.</summary>
    private static readonly TimeSpan AgainLimit = TimeSpan.FromDays(8);

    /// <summary>
    /// Steht ein Update nach dem Neustart wieder aus, obwohl Windows Erfolg gemeldet hat? Es zählt nur eine Suche vom ersten Tag nach dem Start: Später kann Microsoft
    /// dieselbe Kennung neu herausgegeben haben.
    /// </summary>
    /// <param name="offered">Was Windows laut dieser Suche anbietet, auch optionale Updates.</param>
    /// <param name="later">Updates, die nach dem Start noch einmal installiert wurden. Fehlen sie jetzt im Angebot, liegt das daran.</param>
    /// <returns>Was sich geändert hat.</returns>
    internal static List<PatchItemEntity> OfferedAgain(IEnumerable<PatchRunEntity> runs, DateTimeOffset? boot, DateTimeOffset? scanned, IReadOnlySet<string> offered, IReadOnlySet<string> later)
    {
        List<PatchItemEntity> changed = [];
        if (boot is not { } start || scanned is not { } at || at <= start || at - start > TimeSpan.FromDays(1)) return changed;
        foreach (var i in runs.Where(r => r.FinishedUtc < start && start - r.FinishedUtc < AgainLimit).SelectMany(r => r.Items).Where(i => !UpdateEvents.IsSignature(i.Kb, i.Title)))
        {
            var open = offered.Contains(i.UpdateId);
            if (open && i.State is PatchRunEntity.Ok or PatchRunEntity.Partial) (i.State, i.Message) = (PatchItemEntity.Again, AgainText);
            // Direkt nach dem Start räumt Windows manchmal noch auf. Verschwindet das Update von selbst aus dem Angebot, hat es doch geklappt.
            else if (!open && i.State == PatchItemEntity.Again && !later.Contains(i.UpdateId)) (i.State, i.Message) = i.Code is null ? (PatchRunEntity.Ok, null) : (PatchRunEntity.Partial, PartialText);
            else continue;
            changed.Add(i);
        }
        return changed;
    }

    /// <summary>Aus der Meldung eines Geräts: Was laut History installiert ist, aber nach dem Neustart wieder aussteht.</summary>
    public async Task OfferedAgainAsync(BastionDbContext db, Guid agent, string updatesJson, CancellationToken ct)
    {
        if (JsonSerializer.Deserialize<UpdateStateDto>(updatesJson, JsonSerializerOptions.Web) is not { ScannedUtc: { } scanned, Available: not null } state) return;
        if (await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.BootTimeUtc).FirstOrDefaultAsync(ct) is not { } boot) return;
        var oldest = boot - AgainLimit;
        var runs = await db.PatchRuns.Include(r => r.Items).Where(r => r.AgentId == agent && r.FinishedUtc > oldest && r.FinishedUtc < boot
            && r.Items.Any(i => i.State == PatchRunEntity.Ok || i.State == PatchRunEntity.Partial || i.State == PatchItemEntity.Again)).ToListAsync(ct);
        if (runs.Count == 0) return;
        var offered = state.Available.Concat(state.Optional ?? []).Select(u => u.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var later = (await db.UpdateEvents.AsNoTracking().Where(e => e.AgentId == agent && e.Ok && e.AtUtc > boot).Select(e => e.UpdateId).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = OfferedAgain(runs, boot, scanned, offered, later);
        if (changed.Count == 0) return;
        await db.SaveChangesAsync(ct);
        foreach (var i in changed)
            if (i.State == PatchItemEntity.Again) logger.LogWarning("Patchmanagement, {Device}: {Text}", DeviceName(agent), $"{i.Title} steht nach dem Neustart vom {At(boot)} wieder aus, obwohl Windows Erfolg gemeldet hat (Suche vom {At(scanned)})".ReplaceLineEndings(" "));
            else Say(agent, $"{i.Title} steht doch nicht mehr aus und gilt wieder als installiert (Suche vom {At(scanned)})");
    }

    // ---------- Agents ----------

    /// <summary>Namen der Geräte für das Log.</summary>
    private readonly ConcurrentDictionary<Guid, string> _names = new();

    private string DeviceName(Guid agent) => _names.TryGetValue(agent, out var name) ? name : agent.ToString();

    /// <summary>Schreibt ins Log des Servers, was an einem Gerät geschieht und warum.</summary>
    private void Say(Guid agent, string text) => logger.LogInformation("Patchmanagement, {Device}: {Text}", DeviceName(agent), text.ReplaceLineEndings(" "));

    /// <summary>Welche Richtlinie zuletzt an einem Gerät galt.</summary>
    private readonly ConcurrentDictionary<Guid, string> _policies = new();

    /// <summary>Hält fest, wenn an einem Gerät eine andere Richtlinie gilt als bisher. Nach einem Start von Bastion gibt es noch kein Bisher.</summary>
    private void Changed(PatchBook book, IEnumerable<PatchDevice> devices)
    {
        foreach (var d in devices)
        {
            var now = PatchRules.Why(book.Winner(d.Id)?.Policy);
            if (_policies.TryGetValue(d.Id, out var before) && before != now) Say(d.Id, $"Es gilt jetzt: {now}. Vorher: {before}");
            _policies[d.Id] = now;
        }
    }

    private static string At(DateTimeOffset at) => at.ToLocalTime().ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);
    private static string Count(int n) => n == 1 ? "1 Update" : $"{n} Updates";

    /// <summary>Was am Gerät aussteht, aber nicht mitkommt, mit dem Grund. Leer, wenn alles dabei ist.</summary>
    internal static string LeftOut(PatchBook book, PatchDevice d, IReadOnlyCollection<PatchItemEntity> chosen, DateTimeOffset now)
    {
        var rest = d.Updates.Where(u => !chosen.Any(i => i.UpdateId.Equals(u.Id, StringComparison.OrdinalIgnoreCase))).Select(u => (Update: u, Verdict: book.Decide(d, u)))
            .Select(x => (Name: x.Update.Kb ?? x.Update.Title, Why: (x.Update.Optional == true ? "optional, " : "") + x.Verdict.Effect switch { PatchRules.Blocked => "gesperrt", PatchRules.Ignore => "ignoriert", PatchRules.Allow => x.Verdict.Due(now) ? "vor Kurzem schon versucht" : "noch verzögert", _ => "nur von Hand" })).ToList();
        return rest.Count == 0 ? "" : ". Nicht dabei: " + string.Join(", ", rest.Take(10).Select(x => $"{x.Name} ({x.Why})")) + (rest.Count > 10 ? $" und {rest.Count - 10} weitere" : "");
    }

    /// <summary>Schickt den Agents, ob Windows selbst installieren darf und was gesperrt ist, wo sich etwas geändert hat.</summary>
    private void Tell(PatchBook book, IEnumerable<PatchDevice> devices)
    {
        var now = time.GetUtcNow();
        foreach (var d in devices.Where(d => d.Capable && tracker.IsConnected(d.Id)))
        {
            var wanted = book.StateFor(d);
            var hold = wanted[0] == '1';
            var policy = book.Winner(d.Id)?.Policy;
            var same = (d.Sent ?? "0|") == wanted;
            // Eine Gruppenrichtlinie hat den Wert zurückgedreht, oder der Agent wurde neu installiert.
            if (same && (d.Health?.UpdatesHeld ?? hold) == hold) continue;
            if (_states.TryGetValue(d.Id, out var last) && last.Wanted == wanted && now - last.At < (same ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(5))) continue;
            _states[d.Id] = (now, wanted);
            _ = Task.Run(async () =>
            {
                await _places.WaitAsync();
                try
                {
                    var result = await actions.RunAsync(d.Id, AgentActions.PatchState, new Dictionary<string, string> { ["hold"] = hold ? "1" : "0", ["blocked"] = wanted[2..], ["why"] = PatchRules.Why(policy) }, AuditLog.SystemActor, CancellationToken.None);
                    if (!result.Ok) { Say(d.Id, $"Vorgaben nicht übernommen ({PatchRules.Why(policy)}): {result.Message}"); return; }
                    var blocked = wanted.Length > 2 ? wanted[2..].Split(',').Length : 0;
                    Say(d.Id, $"Vorgaben {(same ? "noch einmal " : "")}geschickt ({PatchRules.Why(policy)}): {(hold ? "Bastion installiert, die automatischen Updates von Windows sind aus" : "Windows installiert selbst")}, {blocked} gesperrt");
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.Where(a => a.Id == d.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.PatchState, wanted));
                }
                catch (Exception ex) { logger.LogWarning(ex, "Update-Vorgaben für {AgentId} fehlgeschlagen", d.Id); }
                finally { _places.Release(); }
            });
        }
    }

    /// <summary>Beendet Pausen, deren Zeit um ist. Die Richtlinie gilt damit als gerade geändert, Termine aus der Pause holt sie also nicht nach.</summary>
    private async Task ResumeAsync(BastionDbContext db, AuditLog audit, DateTimeOffset now, CancellationToken ct)
    {
        var over = await db.PatchPolicies.Where(p => p.Mode == PatchRules.Pause && p.PausedUntilUtc <= now).ToListAsync(ct);
        if (over.Count == 0) return;
        foreach (var p in over) (p.Mode, p.PausedUntilUtc, p.UpdatedUtc, p.UpdatedBy) = (PatchRules.Patch, null, now, AuditLog.SystemActor);
        await db.SaveChangesAsync(ct);
        foreach (var p in over)
        {
            logger.LogInformation("Patchmanagement: Die Pause der Richtlinie „{Policy}“ ist zu Ende, sie installiert wieder", p.Name);
            await audit.WriteAsAsync(null, AuditLog.SystemActor, "patch.policy.resume", p.Name, PatchRules.Text(p), ct);
        }
        await SyncAsync(db, ct);
    }

    // ---------- Durchgänge anlegen ----------

    /// <summary>Freigegebene Updates eines Geräts samt denen, die jemand für den nächsten Termin eingeplant hat.</summary>
    private static List<PatchItemEntity> Wanted(PatchBook book, PatchDevice d, PatchPolicyEntity policy, IReadOnlyCollection<PatchPlanEntity> plans, DateTimeOffset now)
    {
        var list = d.Updates.Where(u => book.Decide(d, u) is var v && (v.Due(now) || v.Effect != PatchRules.Blocked && plans.Any(p => p.AgentId == d.Id && p.UpdateId == u.Id)))
            .Select(u => new PatchItemEntity { UpdateId = u.Id, Title = u.Title, Kb = u.Kb, AtUtc = now }).DistinctBy(i => i.UpdateId, StringComparer.OrdinalIgnoreCase).ToList();
        if (policy.Office && d.Office is { } o) list.Add(new() { UpdateId = PatchBook.OfficeId, Title = $"Microsoft 365 / Office {o.Available}".Trim(), AtUtc = now });
        return list;
    }

    private static Task<List<PatchPlanEntity>> PolicyPlansAsync(BastionDbContext db, CancellationToken ct)
        => db.PatchPlans.AsNoTracking().Where(p => p.State == PatchPlanEntity.Planned && p.Mode == PatchRules.Policy && p.DueUtc == null).ToListAsync(ct);

    /// <summary>Richtlinien ohne feste Uhrzeit: Was freigegeben ist, kommt gleich dran. Was gescheitert ist, erst am nächsten Tag wieder.</summary>
    private async Task NowAsync(BastionDbContext db, PatchBook book, List<PatchDevice> devices, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var mine = devices.Where(d => tracker.IsConnected(d.Id) && book.Winner(d.Id)?.Policy is { Mode: PatchRules.Patch, Schedule: PatchRules.Now }).ToList();
        if (mine.Count == 0) return;
        var since = now - Again;
        var recent = (await db.PatchRuns.AsNoTracking().Where(r => r.State == PatchRunEntity.Sending || r.State == PatchRunEntity.Running || r.StartedUtc > since).Select(r => new { r.AgentId, r.State, Items = r.Items.Select(i => i.UpdateId).ToList() }).ToListAsync(ct)).ToLookup(r => r.AgentId);
        var plans = await PolicyPlansAsync(db, ct);
        foreach (var d in mine)
        {
            if (recent[d.Id].Any(r => r.State is PatchRunEntity.Sending or PatchRunEntity.Running)) continue;
            var tried = recent[d.Id].SelectMany(r => r.Items).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var policy = book.Winner(d.Id)!.Policy;
            var items = Wanted(book, d, policy, plans, now).Where(i => !tried.Contains(i.UpdateId)).ToList();
            if (items.Count == 0) continue;
            db.PatchRuns.Add(RunOf(d, policy, now, now + PatchRules.Late, items, now));
            Say(d.Id, $"Die Richtlinie „{policy.Name}“ installiert sofort, was freigegeben ist: {Names(items)}");
        }
        await SaveAsync(db, ct);
    }

    private static PatchRunEntity RunOf(PatchDevice d, PatchPolicyEntity policy, DateTimeOffset slot, DateTimeOffset until, List<PatchItemEntity> items, DateTimeOffset now)
        => new() { Id = Guid.CreateVersion7(), AgentId = d.Id, PolicyId = policy.Id, By = policy.Name, SlotUtc = slot, UntilUtc = until, StartedUtc = now, Restart = policy.Restart, Items = items };

    /// <summary>Was in den letzten 24 Stunden schon am Gerät war. Nach einem Neustart kommt es nicht noch einmal dran, sonst ginge es mit einem Update, das immer scheitert, im Kreis.</summary>
    private static async Task<HashSet<string>> TriedAsync(BastionDbContext db, Guid agent, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - Again;
        return (await db.PatchRuns.AsNoTracking().Where(r => r.AgentId == agent && r.JobId != null && r.StartedUtc > since).SelectMany(r => r.Items.Select(i => i.UpdateId)).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Richtlinien, die auch nach einem Neustart des Geräts installieren.</summary>
    private async Task BootsAsync(BastionDbContext db, PatchBook book, DateTimeOffset now, CancellationToken ct)
    {
        var wanted = book.Hits.Keys.Where(id => tracker.IsConnected(id) && book.Winner(id)?.Policy is { Mode: PatchRules.Patch, Schedule: PatchRules.Timed or PatchRules.Every, AtBoot: true }).ToList();
        if (wanted.Count == 0) return;
        var (oldest, newest, since) = (now - PatchRules.BootLimit, now - PatchRules.BootWait, now - Again);
        var booted = (await db.Agents.AsNoTracking().Where(a => wanted.Contains(a.Id) && a.StartedUtc >= oldest && a.StartedUtc <= newest).Select(a => new { a.Id, Started = a.StartedUtc!.Value }).ToListAsync(ct))
            // Wer die Richtlinie erst nach dem Neustart geändert hat, meint den nächsten.
            .Where(a => book.Winner(a.Id)!.Policy.UpdatedUtc <= a.Started).ToDictionary(a => a.Id, a => a.Started);
        if (booted.Count == 0) return;
        var ids = booted.Keys.ToList();
        var runs = (await db.PatchRuns.AsNoTracking().Where(r => ids.Contains(r.AgentId) && (r.State == PatchRunEntity.Sending || r.State == PatchRunEntity.Running || r.PolicyId != null && r.SlotUtc >= since)).Select(r => new { r.AgentId, r.State, r.SlotUtc, r.Occasion, r.JobId, r.PolicyId }).ToListAsync(ct)).ToLookup(r => r.AgentId);
        foreach (var (id, started) in booted.ToList())
            if (runs[id].Any(r => r.State is PatchRunEntity.Sending or PatchRunEntity.Running || r.PolicyId is not null && r.SlotUtc == started) || runs[id].Count(r => r.Occasion == PatchRules.Booted && r.JobId is not null) >= PatchRules.MaxBoots) booted.Remove(id);
        if (booted.Count == 0) return;
        ids = [.. booted.Keys];
        foreach (var d in await DevicesAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), ct))
        {
            var policy = book.Winner(d.Id)!.Policy;
            var tried = await TriedAsync(db, d.Id, now, ct);
            var run = RunOf(d, policy, booted[d.Id], now + PatchRules.Late, [.. Wanted(book, d, policy, [], now).Where(i => !tried.Contains(i.UpdateId))], now);
            (run.Occasion, run.Restart) = (PatchRules.Booted, PatchRules.Gentle(run.Restart));
            db.PatchRuns.Add(run);
            Say(d.Id, $"Neustart um {At(booted[d.Id])} erkannt, die Richtlinie „{policy.Name}“ installiert danach. Freigegeben sind {Count(run.Items.Count)}");
        }
        await SaveAsync(db, ct);
    }

    private static async Task SaveAsync(BastionDbContext db, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); throw; }
    }

    /// <summary>Legt zu jedem laufenden Termin den Durchgang an und sucht kurz vor einem Termin noch einmal nach Updates.</summary>
    private async Task SlotsAsync(BastionDbContext db, PatchBook book, DateTimeOffset now, CancellationToken ct)
    {
        var timed = book.Hits.Keys.Where(id => book.Winner(id)?.Policy is { Mode: PatchRules.Patch, Schedule: PatchRules.Timed or PatchRules.Every }).ToList();
        if (timed.Count == 0) return;
        List<(Guid Id, PatchPolicyEntity Policy, Timetable.Slot Slot)> due = [];
        foreach (var a in await db.Agents.AsNoTracking().Where(a => timed.Contains(a.Id)).Select(a => new { a.Id, a.SiteId, Customer = (Guid?)a.Site!.CustomerId, a.TimeZone, a.CreatedUtc, a.StartedUtc }).ToListAsync(ct))
        {
            var policy = book.Winner(a.Id)!.Policy;
            var zone = zones.For(a.Id, a.SiteId, null, a.Customer, null, a.TimeZone).Zone;
            if (Timetable.Next(policy, zone, now, a.StartedUtc) is { } next && next - now <= ScanAhead && tracker.IsConnected(a.Id)) Scan(a.Id, now);
            // Wer die Richtlinie erst nach dem Termin geändert hat, meint den nächsten.
            if (Timetable.Current(policy, zone, now, _started, a.StartedUtc) is { } slot && policy.UpdatedUtc <= slot.Start && a.CreatedUtc <= slot.Start && !_there.ContainsKey((a.Id, slot.Start)) && (now < slot.Start + PatchRules.Late || tracker.IsConnected(a.Id))) due.Add((a.Id, policy, slot));
        }
        foreach (var old in _there.Keys.Where(k => now - k.Slot > TimeSpan.FromDays(40))) _there.TryRemove(old, out _);
        if (due.Count == 0) return;
        var oldest = due.Min(d => d.Slot.Start);
        var known = (await db.PatchRuns.AsNoTracking().Where(r => r.PolicyId != null && r.SlotUtc >= oldest).Select(r => new { r.AgentId, r.SlotUtc }).ToListAsync(ct)).Select(r => (r.AgentId, r.SlotUtc)).ToHashSet();
        due.RemoveAll(d => known.Contains((d.Id, d.Slot.Start)));
        // Läuft vom letzten Mal noch etwas, wartet der nächste Durchgang. Ist es bis zum Ende seiner Frist nicht fertig, kommt der übernächste dran.
        if (due.Exists(d => d.Policy.Schedule == PatchRules.Every))
        {
            var open = (await db.PatchRuns.AsNoTracking().Where(r => r.State == PatchRunEntity.Sending || r.State == PatchRunEntity.Running).Select(r => r.AgentId).ToListAsync(ct)).ToHashSet();
            due.RemoveAll(d => d.Policy.Schedule == PatchRules.Every && open.Contains(d.Id));
        }
        // Nachholen gilt nur, wenn das Gerät zur Uhrzeit wirklich fehlte. War es da, hatte die Richtlinie damals nichts zu tun oder galt dort noch nicht.
        foreach (var d in due.Where(d => now >= d.Slot.Start + PatchRules.Late).ToList())
        {
            var end = d.Slot.Start + PatchRules.Window;
            if (await db.Availability.AnyAsync(a => a.AgentId == d.Id && a.StartUtc < end && (a.EndUtc == null || a.EndUtc > d.Slot.Start), ct) && due.Remove(d))
            {
                _there[(d.Id, d.Slot.Start)] = 0;
                Say(d.Id, $"Der Termin der Richtlinie „{d.Policy.Name}“ vom {At(d.Slot.Start)} wird nicht nachgeholt: Das Gerät war zur Uhrzeit da, hatte aber nichts zu tun oder die Richtlinie galt dort noch nicht");
            }
        }
        if (due.Count == 0) return;
        var plans = await PolicyPlansAsync(db, ct);
        var ids = due.Select(d => d.Id).ToList();
        var devices = (await DevicesAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), ct)).ToDictionary(d => d.Id);
        foreach (var (id, policy, slot) in due)
        {
            if (!devices.TryGetValue(id, out var d)) continue;
            var items = Wanted(book, d, policy, plans, now);
            if (policy.Schedule == PatchRules.Every)
            {
                // Dasselbe Update kommt nur einmal in 24 Stunden dran, sonst ginge es mit einem, das immer scheitert, im Kreis. Leere Durchgänge legt Bastion bei einem Abstand nicht an.
                var tried = await TriedAsync(db, id, now, ct);
                items.RemoveAll(i => tried.Contains(i.UpdateId));
                if (items.Count == 0) continue;
            }
            // Ist es verbunden, sucht es vor dem Installieren noch einmal. Findet es nichts, ist der Termin damit erledigt.
            if (items.Count == 0 && !tracker.IsConnected(id) && policy.Restart is not (PatchRules.Always or PatchRules.AlwaysOff)) continue;
            db.PatchRuns.Add(RunOf(d, policy, slot.Start, slot.Until, items, now));
            Say(id, $"Termin der Richtlinie „{policy.Name}“ vom {At(slot.Start)}, möglich bis {At(slot.Until)}. Freigegeben sind {Count(items.Count)}, das Gerät ist {(tracker.IsConnected(id) ? "verbunden" : "nicht verbunden")}");
        }
        await SaveAsync(db, ct);
    }

    private void Scan(Guid agent, DateTimeOffset now)
    {
        if (_scans.TryGetValue(agent, out var last) && now - last < ScanAhead + ScanAhead) return;
        _scans[agent] = now;
        Say(agent, "Bald ist ein Termin, das Gerät sucht vorher nach Updates");
        Work(agent, _ => actions.RunAsync(agent, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "scan" }, AuditLog.SystemActor, CancellationToken.None));
    }

    /// <summary>Von Hand eingeplante Updates, deren Zeit gekommen ist.</summary>
    private async Task PlansAsync(BastionDbContext db, AuditLog audit, PatchBook book, DateTimeOffset now, CancellationToken ct)
    {
        var due = await db.PatchPlans.Where(p => p.State == PatchPlanEntity.Planned && p.DueUtc != null && p.DueUtc <= now).ToListAsync(ct);
        if (due.Count == 0) return;
        foreach (var group in due.GroupBy(p => (p.AgentId, p.Restart, p.DueUtc, p.CreatedBy)))
        {
            var (agent, restart, slot, by) = group.Key;
            var expired = now - slot > PatchRules.PlanLimit;
            if (!expired && !tracker.IsConnected(agent)) continue;
            var blocked = guard.Of(agent);
            PatchRunEntity run = new()
            {
                Id = Guid.CreateVersion7(), AgentId = agent, By = by, SlotUtc = slot!.Value, UntilUtc = slot.Value + PatchRules.PlanLimit, StartedUtc = now, Restart = restart ?? PatchRules.Never,
                Items = [.. group.Select(p => new PatchItemEntity { UpdateId = p.UpdateId, Title = p.Title, Kb = p.Kb, AtUtc = now, State = blocked.Contains(p.UpdateId) ? PatchRunEntity.Failed : PatchRunEntity.Running, Message = blocked.Contains(p.UpdateId) ? "Das Update ist inzwischen gesperrt." : null })],
            };
            db.PatchRuns.Add(run);
            foreach (var p in group) (p.State, p.RunId) = (PatchPlanEntity.Sent, run.Id);
            if (!expired && run.Items.Exists(i => i.State == PatchRunEntity.Running))
            {
                Say(agent, $"Von {by} für {At(slot.Value)} eingeplant: {Names(run.Items)}");
                continue;
            }
            Close(run, expired ? PatchRunEntity.Undelivered : PatchRunEntity.Failed, expired ? "Das Gerät war 24 Stunden lang nicht erreichbar." : "Alle Updates sind inzwischen gesperrt.", now);
            Say(agent, $"Von {by} für {At(slot.Value)} eingeplant und entfallen, {run.Message} {Names(run.Items)}");
            foreach (var p in group) p.State = expired ? PatchPlanEntity.Expired : PatchPlanEntity.Failed;
            if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agent, ct) is { } target)
                await audit.WriteAsAsync(null, AuditLog.SystemActor, expired ? "updates.plan.expired" : "updates.install", target, Names(run.Items), ct, run.Message);
        }
        await db.SaveChangesAsync(ct);
    }

    internal static string Names(IReadOnlyCollection<PatchItemEntity> items) => string.Join(", ", items.Take(10).Select(i => i.Kb ?? i.Title)) + (items.Count > 10 ? $" und {items.Count - 10} weitere" : "");

    private static void Close(PatchRunEntity run, string state, string? message, DateTimeOffset now)
    {
        (run.State, run.Message, run.FinishedUtc) = (state, message, now);
        foreach (var i in run.Items.Where(i => i.State == PatchRunEntity.Running)) (i.State, i.Message, i.AtUtc) = (state, state == PatchRunEntity.Ok ? null : message, now);
    }

    // ---------- Ablauf ----------

    /// <summary>Läuft alle paar Sekunden und gleich nach jeder Änderung.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            var now = time.GetUtcNow();
            await ResumeAsync(db, audit, now, ct);
            var book = _book;
            await PlansAsync(db, audit, book, now, ct);
            await SlotsAsync(db, book, now, ct);
            await BootsAsync(db, book, now, ct);

            var late = now - TimeSpan.FromDays(3);
            var open = await db.PatchRuns.Include(r => r.Items).Where(r => r.State == PatchRunEntity.Sending || r.State == PatchRunEntity.Running || r.RestartState == PatchRunEntity.RestartDue || r.RestartState == PatchRunEntity.RestartAsked
                || r.FinishedUtc > late && r.Items.Any(i => i.State == PatchRunEntity.Running)).ToListAsync(ct);
            var asked = open.Where(r => r.RestartState == PatchRunEntity.RestartAsked).Select(r => r.AgentId).ToList();
            var boots = asked.Count == 0 ? new Dictionary<Guid, DateTimeOffset?>() : await db.Agents.AsNoTracking().Where(a => asked.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.BootTimeUtc, ct);
            foreach (var run in open)
            {
                if (Answered(run, boots.GetValueOrDefault(run.AgentId))) Say(run.AgentId, "Neustart nach Updates erledigt: Das Gerät ist seit der Rückfrage neu gestartet, die Antwort des Benutzers kam nicht mehr an");
                var ready = tracker.ConnectedSince(run.AgentId) is { } since && now - since >= Settle && !(_tried.TryGetValue(run.Id, out var tried) && now - tried < Retry);
                switch (run.State)
                {
                    case PatchRunEntity.Sending when now >= run.UntilUtc && !_busy.ContainsKey(run.AgentId):
                        if (run.Items.Count == 0 && run.Message is null)
                        {
                            db.Remove(run);
                            Say(run.AgentId, $"Der Termin vom {At(run.SlotUtc)} ({PatchRules.Why(run, null)}) ist vorbei, das Gerät war nicht erreichbar und es war nichts freigegeben");
                            break;
                        }
                        Close(run, PatchRunEntity.Undelivered, run.Message ?? "Das Gerät war zum Termin nicht erreichbar.", now);
                        Say(run.AgentId, $"Der Termin vom {At(run.SlotUtc)} ({PatchRules.Why(run, null)}) ist ausgefallen: {run.Message}");
                        break;
                    case PatchRunEntity.Sending when ready:
                        _tried[run.Id] = now;
                        Work(run.AgentId, s => SendAsync(s, run.Id, s.ServiceProvider.GetRequiredService<AuditLog>()));
                        break;
                    case PatchRunEntity.Running when now - run.StartedUtc > JobLimit && !installs.Pending(run.AgentId, run.JobId) || now - run.StartedUtc > JobMax:
                        Close(run, PatchRunEntity.Failed, "Keine Rückmeldung vom Gerät. Ob die Updates installiert sind, zeigt der Reiter „Updates“ am Gerät.", now);
                        Say(run.AgentId, $"Installation ohne Ergebnis beendet ({PatchRules.Why(run, null)}): {run.Message}");
                        break;
                    case PatchRunEntity.Running or PatchRunEntity.Sending: break;
                    default:
                        // Die Ergebnisse der einzelnen Updates kommen getrennt. Was nach zwei Minuten fehlt, ist so ausgegangen wie der ganze Auftrag.
                        if (now - run.FinishedUtc > TimeSpan.FromMinutes(2))
                            foreach (var i in run.Items.Where(i => i.State == PatchRunEntity.Running)) (i.State, i.Message) = run.State switch
                            {
                                PatchRunEntity.Ok => (PatchRunEntity.Ok, null), PatchRunEntity.Partial => (PatchRunEntity.Failed, "Zu diesem Update kam kein Ergebnis, der Durchgang ist teilweise fehlgeschlagen."), _ => (run.State, run.Message),
                            };
                        // Läuft am Gerät noch ein anderer Durchgang, wartet der Neustart auf ihn.
                        if (run.RestartState is PatchRunEntity.RestartDue or PatchRunEntity.RestartAsked) Restarting(run, now, ready && !open.Exists(r => r.Id != run.Id && r.AgentId == run.AgentId && (r.State is PatchRunEntity.Sending or PatchRunEntity.Running)));
                        break;
                }
            }
            await db.SaveChangesAsync(ct);
            await db.PatchPlans.Where(p => p.State == PatchPlanEntity.Sent && db.PatchRuns.Any(r => r.Id == p.RunId && r.FinishedUtc != null)).ExecuteUpdateAsync(s => s.SetProperty(p => p.State, PatchPlanEntity.Ended), ct);
            foreach (var old in _tried.Where(t => now - t.Value > TimeSpan.FromDays(1))) _tried.TryRemove(old.Key, out _);
            foreach (var old in Early.Where(e => now - e.Value.At > TimeSpan.FromMinutes(10))) Early.TryRemove(old.Key, out _);
        }
        catch (DbUpdateException ex) when (!ct.IsCancellationRequested) { logger.LogDebug(ex, "Patchmanagement: Stand hat sich gerade geändert, nächster Versuch gleich"); }
        finally { _gate.Release(); }
    }

    /// <summary>Je Gerät läuft nur eins. Abgewartet wird es nicht, ein Gerät antwortet manchmal erst nach einer Minute.</summary>
    private void Work(Guid agent, Func<AsyncServiceScope, Task> work)
    {
        if (!_busy.TryAdd(agent, 0)) return;
        _ = Task.Run(async () =>
        {
            await _places.WaitAsync();
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await work(scope);
            }
            catch (Exception ex) { logger.LogWarning(ex, "Patchmanagement: Auftrag an {AgentId} fehlgeschlagen", agent); }
            finally { _places.Release(); _busy.TryRemove(agent, out _); }
        });
    }

    /// <summary>Holt den aktuellen Stand vom Gerät, sucht wenn nötig vorher neu, und schickt dann die Installation los.</summary>
    private async Task SendAsync(AsyncServiceScope scope, Guid id, AuditLog audit)
    {
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var ct = CancellationToken.None;
        if (await db.PatchRuns.Include(r => r.Items).FirstOrDefaultAsync(r => r.Id == id && r.State == PatchRunEntity.Sending) is not { } run || await db.Agents.FirstOrDefaultAsync(a => a.Id == run.AgentId) is not { } agent) return;
        var now = time.GetUtcNow();
        var book = _book;
        var policy = run.PolicyId is { } p ? book.Policies.FirstOrDefault(x => x.Id == p) : null;
        var left = "";
        if (run.PolicyId is not null)
        {
            if (policy is not { Enabled: true, Mode: PatchRules.Patch } || book.Winner(agent.Id)?.Policy.Id != policy.Id)
            {
                db.Remove(run);
                await db.SaveChangesAsync();
                Say(agent.Id, $"Der Termin vom {At(run.SlotUtc)} entfällt: Die Richtlinie „{run.By}“ ist aus, pausiert oder gilt hier nicht mehr");
                return;
            }
            if (!await FreshAsync(db, agent, now, ct)) return;
            var device = (await DevicesAsync(db, db.Agents.Where(a => a.Id == agent.Id), ct)).Single();
            if (run.Occasion == PatchRules.AtSlot && policy.Schedule is PatchRules.Timed or PatchRules.Every && (agent.StartedUtc > run.SlotUtc || now >= run.SlotUtc + PatchRules.Late))
            {
                // Wer den Zeitplan inzwischen geändert hat, will den alten Termin nicht mehr nachholen.
                if (Timetable.Current(policy, device.Zone, now, _started, device.Boot)?.Start != run.SlotUtc)
                {
                    db.Remove(run);
                    await db.SaveChangesAsync();
                    Say(agent.Id, $"Der Termin vom {At(run.SlotUtc)} entfällt: Der Zeitplan der Richtlinie „{run.By}“ sieht ihn nicht mehr vor oder holt ihn nicht nach");
                    return;
                }
                (run.Occasion, run.Restart) = (PatchRules.CaughtUp, PatchRules.Gentle(run.Restart));
                Say(agent.Id, $"Der Termin der Richtlinie „{run.By}“ vom {At(run.SlotUtc)} wird nachgeholt, das Gerät fehlte zur Uhrzeit");
            }
            var boot = run.Occasion == PatchRules.Booted;
            var wanted = Wanted(book, device, policy, boot ? [] : await PolicyPlansAsync(db, ct), now);
            if ((boot || policy.Schedule == PatchRules.Every) && await TriedAsync(db, agent.Id, now, ct) is var tried) wanted.RemoveAll(w => tried.Contains(w.UpdateId));
            if (policy.Schedule == PatchRules.Now) wanted.RemoveAll(w => !run.Items.Exists(i => i.UpdateId == w.UpdateId));
            db.RemoveRange(run.Items.Where(i => !wanted.Exists(w => w.UpdateId == i.UpdateId)));
            run.Items.RemoveAll(i => !wanted.Exists(w => w.UpdateId == i.UpdateId));
            foreach (var w in wanted.Where(w => !run.Items.Exists(i => i.UpdateId == w.UpdateId))) { w.RunId = run.Id; db.PatchItems.Add(w); }
            left = LeftOut(book, device, wanted, now);
            if (wanted.Count == 0)
            {
                // Der leere Durchgang bleibt stehen, damit der Termin auch nach einem Neustart von Bastion als erledigt gilt.
                (run.State, run.StartedUtc, run.FinishedUtc, run.RestartState) = (PatchRunEntity.Ok, now, now, PatchRules.RestartAfter(run.Restart, null, false) is null ? null : PatchRunEntity.RestartDue);
                await db.SaveChangesAsync();
                Say(agent.Id, $"Nichts zu installieren ({PatchRules.Why(run, policy.Schedule)}){left}");
                return;
            }
        }
        var items = run.Items.Where(i => i.State == PatchRunEntity.Running).ToList();
        await db.SaveChangesAsync();
        var result = await actions.RunAsync(agent.Id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "install", ["ids"] = string.Join(',', items.Select(i => i.UpdateId)), ["why"] = PatchRules.Why(run, policy?.Schedule) }, run.PolicyId is null ? run.By : AuditLog.SystemActor, ct);
        now = time.GetUtcNow();
        if (result.JobId() is not { } job)
        {
            // Solange der Termin läuft, versucht Bastion es weiter. Ins Log kommt derselbe Grund nur einmal.
            if (run.Message != Clip(result.Message, 1000)) Say(agent.Id, $"Installation noch nicht gestartet ({PatchRules.Why(run, policy?.Schedule)}), nächster Versuch bis {At(run.UntilUtc)}: {result.Message}");
            run.Message = Clip(result.Message, 1000);
            await db.SaveChangesAsync();
            return;
        }
        (run.State, run.JobId, run.StartedUtc, run.Message) = (PatchRunEntity.Running, job, now, null);
        Say(agent.Id, $"Installation gestartet ({PatchRules.Why(run, policy?.Schedule)}): {Names(items)}{left}");
        await db.SaveChangesAsync();
        if (policy is not null)
        {
            var ids = items.Select(i => i.UpdateId).ToList();
            await db.PatchPlans.Where(x => x.AgentId == agent.Id && x.State == PatchPlanEntity.Planned && x.Mode == PatchRules.Policy && x.DueUtc == null && ids.Contains(x.UpdateId)).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, PatchPlanEntity.Sent).SetProperty(x => x.RunId, run.Id));
        }
        await audit.WriteAsAsync(null, run.PolicyId is null ? run.By : AuditLog.SystemActor, "updates.install", agent, run.PolicyId is null ? $"Eingeplant: {Names(items)}" : $"Richtlinie „{run.By}“: {Names(items)}", ct, jobId: job);
        if (Early.TryRemove(job, out var early))
        {
            await CompleteAsync(db, agent.Id, early.Result, ct);
            await audit.CompleteJobAsync(agent.Id, job, early.Result.Ok, early.Result.Message);
        }
    }

    /// <summary>Hat das Gerät lange nicht gesucht, stößt es das an und wartet höchstens eine Weile darauf. Der Stand kommt auch in die Datenbank.</summary>
    private async Task<bool> FreshAsync(BastionDbContext db, AgentEntity agent, DateTimeOffset now, CancellationToken ct)
    {
        var result = await actions.RunAsync(agent.Id, AgentActions.Updates, new Dictionary<string, string>(), AuditLog.SystemActor, ct);
        UpdateStateDto? state = null;
        try { if (result.Ok && result.Output is { } json) state = JsonSerializer.Deserialize<UpdateStateDto>(json, JsonSerializerOptions.Web); } catch (JsonException) { }
        if (state?.Available is null) return false;
        var asked = _scans.TryGetValue(agent.Id, out var last) ? last : (DateTimeOffset?)null;
        if (!(state.ScannedUtc > now - ScanAge))
        {
            if (!(asked > now - ScanAge))
            {
                _scans[agent.Id] = now;
                Say(agent.Id, state.ScannedUtc is { } at ? $"Zuletzt am {At(at)} gesucht, das Gerät sucht vor dem Installieren neu" : "Noch nie gesucht, das Gerät sucht vor dem Installieren");
                await actions.RunAsync(agent.Id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "scan" }, AuditLog.SystemActor, ct);
                return false;
            }
            if (now - asked < ScanWait) return false;
        }
        if (state.Categories is { Count: > 0 } found) await LearnAsync(db, found, ct);
        if (PendingUpdates.Merge(HealthStore.Parse(agent.HealthJson), office.Apply(extensions.Known(state with { Job = null })), true) is { } health)
        {
            var text = HealthStore.Serialize(health);
            await db.Agents.Where(a => a.Id == agent.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.HealthJson, text), ct);
        }
        return true;
    }

    // ---------- Neustart ----------

    /// <summary>Beim Neustart geht das Ergebnis der Rückfrage oft verloren, weil das Gerät vorher aus ist. Dann zählt, wann es gestartet ist.</summary>
    internal static bool Answered(PatchRunEntity run, DateTimeOffset? boot)
    {
        if (run.RestartState != PatchRunEntity.RestartAsked || !(boot > run.FinishedUtc)) return false;
        (run.RestartState, run.RestartMessage) = (PatchRunEntity.RestartDone, "Das Gerät wurde neu gestartet.");
        return true;
    }

    private void Restarting(PatchRunEntity run, DateTimeOffset now, bool ready)
    {
        if (run.RestartState == PatchRunEntity.RestartAsked)
        {
            // Der Agent fragt allein weiter, bis zu zwanzigmal im Abstand von acht Stunden, dazu die Vorwarnung.
            if (now - run.FinishedUtc > TimeSpan.FromDays(8)) (run.RestartState, run.RestartMessage) = (PatchRunEntity.RestartFailed, "Keine Rückmeldung vom Gerät.");
            if (run.RestartState == PatchRunEntity.RestartFailed) Say(run.AgentId, "Neustart nach Updates: Seit acht Tagen keine Rückmeldung vom Gerät");
            return;
        }
        if (now > run.StartedUtc + PatchRules.RestartLimit) { (run.RestartState, run.RestartMessage) = (PatchRunEntity.RestartLate, "Sechs Stunden nach dem Termin startet Bastion kein Gerät mehr neu."); Say(run.AgentId, $"Neustart nach Updates entfällt: {run.RestartMessage}"); return; }
        if (!ready) return;
        _tried[run.Id] = now;
        Work(run.AgentId, s => RestartAsync(s, run.Id, s.ServiceProvider.GetRequiredService<AuditLog>()));
    }

    private async Task RestartAsync(AsyncServiceScope scope, Guid id, AuditLog audit)
    {
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await db.PatchRuns.FirstOrDefaultAsync(r => r.Id == id && r.RestartState == PatchRunEntity.RestartDue) is not { } run || await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == run.AgentId) is not { } agent) return;
        if (agent.BootTimeUtc > run.FinishedUtc)
        {
            (run.RestartState, run.RestartMessage) = (PatchRunEntity.RestartDone, "Das Gerät wurde inzwischen neu gestartet.");
            await db.SaveChangesAsync();
            Say(agent.Id, "Neustart nach Updates nicht mehr nötig, das Gerät wurde inzwischen neu gestartet");
            return;
        }
        var policy = _book.Policies.FirstOrDefault(p => p.Id == run.PolicyId);
        var ask = run.Restart == PatchRules.Ask;
        var off = run.Restart is PatchRules.NeededOff or PatchRules.AlwaysOff;
        // Steht im Log des Agents, sonst sähe ein Neustart dort wie einer von Hand aus.
        var why = "nach Updates, " + PatchRules.Why(run, null);
        Dictionary<string, string> question = new() { ["postpone"] = policy?.Postpone ?? true ? "1" : "0", ["asks"] = (policy?.Asks ?? 3).ToString(CultureInfo.InvariantCulture), ["every"] = (policy?.AskEvery ?? 60).ToString(CultureInfo.InvariantCulture), ["warnings"] = string.Join(',', policy?.Warnings ?? PatchRules.Warnings), ["why"] = why };
        if (ask)
        {
            var customer = await db.Agents.AsNoTracking().Where(a => a.Id == agent.Id).Select(a => a.Site!.Customer).FirstOrDefaultAsync();
            (question["company"], question["color"], var logo) = await scope.ServiceProvider.GetRequiredService<ChatService>().LookAsync(db, customer, CancellationToken.None);
            if (logo is not null) question["logo"] = logo;
            // Das Fenster gehört zu Bastion Connect. Fehlt es, holt der Agent es gleich, und ohne fragt Windows selbst.
            if (AgentPackageCatalog.RidOf(agent) is { } rid && scope.ServiceProvider.GetRequiredService<AgentToolCatalog>().Offer(AgentToolCatalog.Connect, rid) is { } offer)
                await scope.ServiceProvider.GetRequiredService<IHubContext<AgentHub, IAgentHubClient>>().Clients.Group(AgentHub.GroupFor(agent.Id)).OfferTools([offer]);
        }
        var result = ask
            ? await actions.RunAsync(agent.Id, AgentActions.PatchRestart, question, AuditLog.SystemActor, CancellationToken.None)
            : await actions.RunAsync(agent.Id, off ? AgentActions.Shutdown : AgentActions.Restart, new Dictionary<string, string>
            {
                ["delay"] = ScheduledRestartService.WarningSeconds.ToString(CultureInfo.InvariantCulture), ["message"] = off ? "Die Updates sind fertig, das Gerät fährt in zwei Minuten herunter. Bitte speichern Sie Ihre Arbeit." : "Die Updates sind fertig, das Gerät startet in zwei Minuten neu. Bitte speichern Sie Ihre Arbeit.",
                ["why"] = why,
            }, AuditLog.SystemActor, CancellationToken.None);
        Say(agent.Id, $"{(ask ? "Neustart mit Rückfrage beim Benutzer" : off ? "Herunterfahren" : "Neustart")} {why}: {(result.Ok ? "beauftragt" : $"nicht angenommen, {result.Message}")}");
        run.RestartMessage = Clip(result.Message, 1000);
        if (result.Ok) (run.RestartState, run.RestartJobId) = (ask ? PatchRunEntity.RestartAsked : PatchRunEntity.RestartDone, result.JobId());
        await db.SaveChangesAsync();
        if (result.Ok) await audit.WriteAsAsync(null, AuditLog.SystemActor, off ? "device.shutdown" : "device.restart", agent, (ask ? "Nach Updates, mit Rückfrage beim Benutzer" : "Nach Updates") + (run.PolicyId is null ? "" : $", Richtlinie „{run.By}“"), CancellationToken.None, jobId: ask ? result.JobId() : null);
        if (run.RestartJobId is { } job && Early.TryRemove(job, out var early)) await CompleteAsync(db, agent.Id, early.Result, CancellationToken.None);
    }

    // ---------- Meldungen der Agents ----------

    /// <summary>Ein Auftrag ist zu Ende: die Installation oder die Rückfrage zum Neustart.</summary>
    public async Task CompleteAsync(BastionDbContext db, Guid agent, JobResultDto result, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var message = Clip(result.Message, 1000);
        if (await db.PatchRuns.Include(r => r.Items).FirstOrDefaultAsync(r => r.AgentId == agent && (r.JobId == result.JobId && r.State == PatchRunEntity.Running || r.RestartJobId == result.JobId && r.RestartState == PatchRunEntity.RestartAsked), ct) is not { } run)
        {
            Early[result.JobId] = (result, now);
            return;
        }
        if (run.RestartJobId == result.JobId)
        {
            (run.RestartState, run.RestartMessage) = (result.Ok ? PatchRunEntity.RestartDone : PatchRunEntity.RestartFailed, message);
            Say(agent, $"Neustart nach Updates {(result.Ok ? "erledigt" : "fehlgeschlagen")}: {message}");
        }
        else
        {
            (run.State, run.Message, run.FinishedUtc) = (RunState(result.Ok, result.Partial, run.Items.Select(i => i.State)), message, now);
            // Ältere Agents melden den Neustart nur mit dem Zustand.
            var reboot = result.Reboot ?? HealthStore.Parse(await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.HealthJson).FirstOrDefaultAsync(ct))?.RebootPending;
            // Eine neue Virensignatur braucht nie einen Neustart. Steht einer von früher aus, ist sie kein Anlass dafür.
            if (reboot == true && run.Items.Exists(i => i.State is PatchRunEntity.Ok or PatchRunEntity.Partial) && run.Items.TrueForAll(i => i.State is not (PatchRunEntity.Ok or PatchRunEntity.Partial) || UpdateEvents.IsSignature(i.Kb, i.Title))) reboot = false;
            var nothing = run.Items.Count > 0 && run.Items.TrueForAll(i => i.State == PatchItemEntity.Gone);
            if (PatchRules.RestartAfter(run.Restart, reboot, (result.Ok || result.Partial) && !nothing || run.Items.Exists(i => i.State is PatchRunEntity.Ok or PatchRunEntity.Partial)) is not null) run.RestartState = PatchRunEntity.RestartDue;
            Say(agent, $"Installation {(run.State == PatchRunEntity.Partial ? $"teilweise fehlgeschlagen: {Counts(run.Items)}" : result.Ok ? "fertig" : $"fehlgeschlagen, {message}")} ({PatchRules.Why(run, null)}). Windows {(reboot == true ? "braucht einen Neustart" : reboot == false ? "braucht keinen Neustart" : "sagt nichts zum Neustart")}, {(run.RestartState == PatchRunEntity.RestartDue ? "er folgt" : "Bastion startet nicht neu")} (Einstellung „{PatchRules.RestartName(run.Restart)}“)");
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ergebnis eines einzelnen Updates.</summary>
    public async Task ReportAsync(BastionDbContext db, Guid agent, InstallReportDto report, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(report.JobId) || report.JobId.Length > 64 || string.IsNullOrEmpty(report.Key)) return;
        var key = report.Key.ToLowerInvariant();
        var ((state, message, code), now) = (Result(report), time.GetUtcNow());
        var found = await db.PatchItems.Where(i => i.UpdateId.ToLower() == key && db.PatchRuns.Any(r => r.Id == i.RunId && r.AgentId == agent && r.JobId == report.JobId))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.State, state).SetProperty(i => i.Message, message).SetProperty(i => i.Code, code).SetProperty(i => i.AtUtc, now), ct);
        // Die Ergebnisse der einzelnen Updates können nach dem Ende des Auftrags kommen, dann steht erst jetzt fest, dass nur ein Teil geklappt hat.
        if (found > 0 && await db.PatchRuns.Include(r => r.Items).FirstOrDefaultAsync(r => r.AgentId == agent && r.JobId == report.JobId && (r.State == PatchRunEntity.Ok || r.State == PatchRunEntity.Failed), ct) is { } done
            && RunState(done.State == PatchRunEntity.Ok, false, done.Items.Select(i => i.State)) is PatchRunEntity.Partial)
        {
            done.State = PatchRunEntity.Partial;
            await db.SaveChangesAsync(ct);
            Say(agent, $"Der Durchgang ist teilweise fehlgeschlagen: {Counts(done.Items)}");
        }
        if (found > 0) Say(agent, $"{Clip(report.Title, 300)}: {(state == PatchItemEntity.Gone ? $"nicht mehr nötig, {message}" : report.Partial ? $"mit Fehlern installiert{(code is { } hint ? $" ({InstallCauses.Show(hint)})" : "")}" : report.Ok ? "installiert" : $"fehlgeschlagen{(code is { } n ? $" ({InstallCauses.Show(n)})" : "")}, {message}")}");
    }

    internal const string PartialText = "Windows hat das Update installiert, dabei aber Fehler gemeldet.";

    /// <summary>
    /// Wie der ganze Durchgang ausging. Klappt nur ein Teil, ist er weder gelungen noch gescheitert, auch wenn ein Agent vor 0.94.5 nur Erfolg oder Fehler meldet.
    /// </summary>
    /// <param name="partial">Windows Update hat selbst „teilweise“ gemeldet.</param>
    internal static string RunState(bool ok, bool partial, IEnumerable<string> items)
    {
        var states = items.ToHashSet();
        var good = states.Contains(PatchRunEntity.Ok);
        return partial || states.Contains(PatchRunEntity.Partial) || good && states.Contains(PatchRunEntity.Failed) || ok && states.Contains(PatchRunEntity.Failed) || good && !ok ? PatchRunEntity.Partial
            : ok ? PatchRunEntity.Ok : PatchRunEntity.Failed;
    }

    /// <summary>„2 installiert, 1 fehlgeschlagen“ für das Log.</summary>
    internal static string Counts(IReadOnlyCollection<PatchItemEntity> items)
        => string.Join(", ", new[] { (PatchRunEntity.Ok, "installiert"), (PatchRunEntity.Partial, "mit Fehlern installiert"), (PatchRunEntity.Failed, "fehlgeschlagen"), (PatchItemEntity.Gone, "nicht mehr nötig"), (PatchItemEntity.Again, "wieder ausstehend"), (PatchRunEntity.Running, "noch ohne Ergebnis") }
            .Select(x => (Count: items.Count(i => i.State == x.Item1), x.Item2)).Where(x => x.Count > 0).Select(x => $"{x.Count} {x.Item2}"));

    /// <summary>Was in der History steht. Ein Update, das schon da war, hat Bastion nicht installiert.</summary>
    internal static (string State, string? Message, int? Code) Result(InstallReportDto report)
        => report.Gone is { } gone ? (PatchItemEntity.Gone, gone == GoneUpdates.Installed ? "Das Update war schon installiert, bevor Bastion an der Reihe war." : "Windows bietet dieses Update nicht mehr an, meist hat ein neueres es ersetzt.", null)
            : report.Ok && report.Partial ? (PatchRunEntity.Partial, PartialText, report.Code)
            : report.Ok ? (PatchRunEntity.Ok, null, null) : (PatchRunEntity.Failed, Clip(report.Message, 1000), report.Code);

    private static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];

    // ---------- Aus Zuweisungen ----------

    /// <summary>Welche Richtlinie eine Regel verwendet, null = keine. Danach wertet <see cref="SyncAsync"/> aus.</summary>
    public static async Task AssignAsync(BastionDbContext db, Guid rule, Guid? policy, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var p in await db.PatchPolicies.ToListAsync(ct))
        {
            var wanted = p.Id == policy;
            if (wanted == p.Rules.Contains(rule)) continue;
            p.Rules = wanted ? [.. p.Rules, rule] : [.. p.Rules.Where(r => r != rule)];
            p.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Liest nur die Einträge neu. Für welche Geräte sie gelten, bleibt bis zum nächsten <see cref="SyncAsync"/>.</summary>
    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _book = new() { Hits = _book.Hits, BlockDevices = _book.BlockDevices, Categories = await db.PatchCategories.AsNoTracking().ToListAsync(ct), Policies = await db.PatchPolicies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct), Blocks = await db.PatchBlocks.AsNoTracking().ToListAsync(ct) };

    /// <summary>Nach einer Änderung in der Oberfläche: auswerten und gleich loslegen.</summary>
    public async Task ChangedAsync(BastionDbContext db)
    {
        await SyncAsync(db, CancellationToken.None);
        await RunAsync(CancellationToken.None);
    }
}

/// <summary>Lässt <see cref="PatchService"/> regelmäßig laufen.</summary>
public sealed class PatchClock(IServiceScopeFactory scopes, PatchService patching, TimeProvider time, ILogger<PatchClock> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), time);
        var round = 0;
        do
        {
            try
            {
                // Neue Geräte, neue Updates und geänderte Angaben: alle fünf Minuten, so wie bei den Wartungen.
                if (round++ % 15 == 0)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await patching.SyncAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), stoppingToken);
                }
                await patching.RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Patchmanagement nicht ausgewertet"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
