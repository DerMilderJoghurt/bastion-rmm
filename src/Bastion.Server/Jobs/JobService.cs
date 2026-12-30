using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Notices;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Jobs;

/// <summary>
/// Führt Jobs aus (ab 0.100.0): legt zu jedem Termin je Gerät einen Lauf an, startet ihn, sobald das Gerät da ist, und wartet auf das Ergebnis.
/// Läufe stehen in der Datenbank, deshalb geht es nach einem Neustart des Servers weiter. Was je Art passiert, steht in JobService.Kinds.cs.
/// </summary>
public sealed partial class JobService(IServiceScopeFactory scopes, ScheduleZones zones, AgentConnectionTracker tracker, AgentActionService actions, InstallQueues installs, Bastion.Server.Packages.PackageService packages, RebootRules reboots, RemoteRules remote,
    IHubContext<AgentHub, IAgentHubClient> hub, VulnScans scans, NoticeService notices, MaintenanceService maintenance, JobSettings settings, Bastion.Server.Notifications.Notifier notifier, ScriptIndex scriptIndex, ScriptFlights flights, Blocks.BlockNeighbours neighbours, TimeProvider time, ILogger<JobService> logger)
{
    /// <summary>Gleichzeitig angesprochene Geräte.</summary>
    private const int AtOnce = 16;
    private const string TickKey = "jobs.tick";
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(30), BootSettle = TimeSpan.FromSeconds(5), Retry = TimeSpan.FromMinutes(1), Grace = TimeSpan.FromMinutes(30), PowerGrace = TimeSpan.FromMinutes(10), ServerGrace = TimeSpan.FromMinutes(60),
        Blink = TimeSpan.FromMinutes(10), ByHandLimit = TimeSpan.FromDays(1), LateAfter = TimeSpan.FromMinutes(30);

    private readonly SemaphoreSlim _gate = new(1, 1), _syncing = new(1, 1), _places = new(AtOnce, AtOnce);
    private readonly DateTimeOffset _started = time.GetUtcNow();
    /// <summary>Geräte, an denen gerade ein Auftrag hängt.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _tried = new();
    /// <summary>Ergebnisse, die schneller da waren als die Nummer des Auftrags.</summary>
    private readonly ConcurrentDictionary<string, (JobResultDto Result, DateTimeOffset At)> _early = new();
    /// <summary>Je Job und Standort das Gerät, das gerade als erstes die Dateien holt.</summary>
    private readonly ConcurrentDictionary<(Guid Job, Guid Site), (Guid Agent, DateTimeOffset Until)> _sharing = new();
    private volatile JobBook _book = new();
    /// <summary>Bis hierhin sind alle Termine angelegt. Steht auch in der Datenbank, damit nach einem Ausfall nichts fehlt und nichts doppelt läuft.</summary>
    private DateTimeOffset? _tick, _saved;

    /// <summary>Läufe, die beginnen könnten, aber auf einen anderen Job desselben Geräts warten.</summary>
    private volatile IReadOnlySet<Guid> _held = new HashSet<Guid>();

    public JobBook Book => _book;
    public bool Held(Guid run) => _held.Contains(run);

    private void Say(Guid agent, JobEntity? job, string text)
        => logger.LogInformation("Jobs, {Device}, {Job}: {Text}", _book.Devices.GetValueOrDefault(agent)?.Name ?? agent.ToString(), job?.Name ?? "gelöschter Job", text.ReplaceLineEndings(" "));
    private static string At(DateTimeOffset at) => at.ToLocalTime().ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);
    private static string Clip(string? s, int max) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max];
    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>Eine Zeile im Ablauf des Laufs. Dasselbe steht im Log des Servers.</summary>
    private void Note(JobRunEntity run, JobEntity? job, string text)
    {
        run.Log = Clip(run.Log + (run.Log.Length > 0 ? "\n" : "") + time.GetUtcNow().ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + CleanText.Of(text), JobRules.MaxOutput);
        Say(run.AgentId, job, text);
    }

    // ---------- Stand ----------

    /// <summary>Liest die Jobs neu und wertet aus, auf welchen Geräten sie laufen.</summary>
    public async Task SyncAsync(BastionDbContext db, CancellationToken ct)
    {
        await _syncing.WaitAsync(ct);
        try
        {
            var jobs = await db.Jobs.AsNoTracking().OrderBy(j => j.Name).ToListAsync(ct);
            var (before, book) = (_book, await JobBook.BuildAsync(db, zones, jobs, ct));
            _book = book;
            foreach (var job in jobs.Where(j => before.Jobs.ContainsKey(j.Id)))
            {
                var (old, now) = (before.Of(job.Id), book.Of(job.Id));
                var (added, gone) = (now.Keys.Count(id => !old.ContainsKey(id)), old.Keys.Count(id => !now.ContainsKey(id)));
                if (added + gone > 0) logger.LogInformation("Jobs, {Job}: läuft jetzt auf {Count} Geräten, {Added} neu, {Gone} nicht mehr dabei", job.Name, now.Count, added, gone);
            }
        }
        finally { _syncing.Release(); }
    }

    /// <summary>Nach einem Start von Bastion, bevor sich das erste Gerät meldet.</summary>
    public async Task LoadAsync(BastionDbContext db)
    {
        notices.Answered = NoticedAsync;
        var saved = await db.Settings.AsNoTracking().Where(s => s.Key == TickKey).Select(s => s.Value).FirstOrDefaultAsync();
        _tick = _saved = DateTimeOffset.TryParse(saved, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && at <= time.GetUtcNow() ? at.ToUniversalTime() : time.GetUtcNow();
        await SyncAsync(db, CancellationToken.None);
    }

    /// <summary>Nach einer Änderung in der Oberfläche: auswerten und gleich loslegen.</summary>
    public async Task ChangedAsync(BastionDbContext db)
    {
        await SyncAsync(db, CancellationToken.None);
        await RunAsync(CancellationToken.None);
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
            var (book, now) = (_book, time.GetUtcNow());
            var open = await db.JobRuns.Where(r => r.State == JobRunEntity.Waiting || r.State == JobRunEntity.Running).ToListAsync(ct);
            await DropAsync(db, book, open, now, ct);
            await PlanAsync(db, book, open, now, ct);
            await ExpireAsync(db, book, open, now, ct);
            await WavesAsync(db, book, open, now, ct);
            await WatchAsync(db, book, open, now, ct);
            await GroupsAsync(db, book, open, now, ct);
            await SaveTickAsync(db, now, ct);
            var held = new HashSet<Guid>();
            foreach (var device in open.Where(r => r.State == JobRunEntity.Waiting && r.DueUtc <= now && r.UntilUtc > now).GroupBy(r => r.AgentId))
            {
                // Je Gerät läuft ein Job nach dem anderen. Wer nur auf etwas wartet, etwa auf eine Antwort des Benutzers, hält die übrigen nicht auf.
                if (open.Exists(r => r.AgentId == device.Key && r.State == JobRunEntity.Running && Blocks(r, book)) || _busy.ContainsKey(device.Key))
                {
                    held.UnionWith(device.Where(r => Ready(r, book, now)).Select(r => r.Id));
                    continue;
                }
                var next = device.OrderBy(r => r.DueUtc).ThenBy(r => r.Id).FirstOrDefault(r => Ready(r, book, now)
                    && !(book.Jobs[r.JobId].Kind == JobKinds.Power && open.Exists(o => o.AgentId == r.AgentId && o.State == JobRunEntity.Running && book.Jobs.GetValueOrDefault(o.JobId)?.Kind == JobKinds.Power)));
                if (next is null) continue;
                held.UnionWith(device.Where(r => r != next && Ready(r, book, now)).Select(r => r.Id));
                Work(device.Key, s => StartAsync(s, next.Id));
            }
            foreach (var run in open.Where(r => held.Contains(r.Id) && !_held.Contains(r.Id))) Say(run.AgentId, book.Jobs.GetValueOrDefault(run.JobId), "wartet, auf dem Gerät läuft gerade ein anderer Job");
            _held = held;
            foreach (var old in _tried.Where(t => now - t.Value > TimeSpan.FromDays(1))) _tried.TryRemove(old.Key, out _);
            foreach (var old in _early.Where(e => now - e.Value.At > TimeSpan.FromMinutes(10))) _early.TryRemove(old.Key, out _);
        }
        catch (DbUpdateException ex) when (!ct.IsCancellationRequested) { logger.LogDebug(ex, "Jobs: Stand hat sich gerade geändert, nächster Versuch gleich"); }
        finally { _gate.Release(); }
    }

    private async Task SaveTickAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        _tick = now;
        if (_saved is { } saved && now - saved < TimeSpan.FromMinutes(1)) return;
        if (await db.Settings.FirstOrDefaultAsync(s => s.Key == TickKey, ct) is not { } row) db.Settings.Add(row = new SettingEntity { Key = TickKey });
        row.Value = now.ToString("O", CultureInfo.InvariantCulture);
        await db.SaveChangesAsync(ct);
        _saved = now;
    }

    /// <summary>
    /// So lange lässt Bastion ein Gerät nach dem Verbinden erst zur Ruhe kommen. Ein Job beim Systemstart hat seine eigene Verzögerung, „Sofort“ soll auch sofort heißen (ab 0.106.0).
    /// Aus- und Einschalten wartet immer, damit ein laufendes Installationsprogramm vorher gemeldet ist.
    /// </summary>
    internal static TimeSpan SettleOf(string occasion, string kind) => occasion == JobRunEntity.ByBoot && kind != JobKinds.Power ? BootSettle : Settle;

    private readonly SemaphoreSlim _wake = new(0, 1);
    private int _waking;

    /// <summary>Ein Gerät ist hochgefahren: Gibt es Jobs, die darauf warten, sieht Bastion gleich nach, statt bis zur nächsten Runde zu warten.</summary>
    public void Booted(Guid agent)
    {
        if (!_book.Jobs.Values.Any(j => j.Enabled && (j.AtBoot || j is { Schedule: JobPlan.Every, FromBoot: true }) && _book.Of(j.Id).ContainsKey(agent)) || Interlocked.Exchange(ref _waking, 1) == 1) return;
        logger.LogDebug("Jobs: {Device} ist hochgefahren, nächste Runde in {Seconds} Sekunden", _book.Devices.GetValueOrDefault(agent)?.Name ?? agent.ToString(), BootSettle.TotalSeconds + 1);
        _ = Task.Delay(BootSettle + TimeSpan.FromSeconds(1), time).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref _waking, 0);
            try { _wake.Release(); } catch (SemaphoreFullException) { }
        }, TaskScheduler.Default);
    }

    internal Task WokenAsync(CancellationToken ct) => _wake.WaitAsync(ct);

    /// <summary>Kann dieser Lauf jetzt beginnen?</summary>
    private bool Ready(JobRunEntity run, JobBook book, DateTimeOffset now)
    {
        if (book.Jobs.GetValueOrDefault(run.JobId) is not { } job || job.Kind is JobKinds.Notice or JobKinds.Maintenance) return false;
        // Geweckt wird, wer nicht da ist.
        if (job.Kind == JobKinds.Wol && JobRules.Options(job).Macs is null) return true;
        if (tracker.ConnectedSince(run.AgentId) is not { } since || now - since < SettleOf(run.Occasion, job.Kind) || _tried.TryGetValue(run.AgentId, out var tried) && now - tried < Retry) return false;
        // Im Standort weiterreichen: Erst lädt einer, dann holen die anderen die Dateien bei ihm.
        if (_sharing.TryGetValue((run.JobId, book.Devices.GetValueOrDefault(run.AgentId)?.Site ?? Guid.Empty), out var first) && first.Agent != run.AgentId && now < first.Until) return false;
        // Mitten in einer Installation startet kein Gerät neu.
        return job.Kind != JobKinds.Power || !installs.Of(run.AgentId).Any(j => j.Status is "queued" or "running");
    }

    /// <summary>Bricht ab, was nicht mehr gewollt ist: Der Job ist aus, oder das Gerät gehört nicht mehr dazu.</summary>
    private async Task DropAsync(BastionDbContext db, JobBook book, List<JobRunEntity> open, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var run in open.Where(r => r.State == JobRunEntity.Waiting && !_busy.ContainsKey(r.AgentId)))
        {
            if (!book.Jobs.TryGetValue(run.JobId, out var job)) continue;
            var why = !job.Enabled && run.Occasion != JobRunEntity.ByHand ? "Der Job ist ausgeschaltet." : run.Occasion != JobRunEntity.ByHand && !book.Of(job.Id).ContainsKey(run.AgentId) ? "Das Gerät gehört nicht mehr zu diesem Job." : null;
            if (why is not null) Close(run, job, JobRunEntity.Cancelled, why, now);
        }
        await db.SaveChangesAsync(ct);
        // Ein Alarm gehört zu einem Job, der dort noch läuft.
        foreach (var alarm in await db.JobAlarms.Where(a => a.EndedUtc == null).ToListAsync(ct))
            if (book.Jobs.TryGetValue(alarm.JobId, out var job) && (!job.Enabled ? "Der Job ist ausgeschaltet." : job.Alarm == JobRules.NoAlarm && job.WarnAlarm == JobRules.NoAlarm ? "Der Job löst keinen Alarm mehr aus." : !book.Of(job.Id).ContainsKey(alarm.AgentId) ? "Das Gerät gehört nicht mehr zu diesem Job." : null) is { } reason)
                (alarm.EndedUtc, alarm.EndReason) = (now, reason);
        await db.SaveChangesAsync(ct);
    }

    private void Close(JobRunEntity run, JobEntity? job, string state, string message, DateTimeOffset now)
    {
        foreach (var mine in _sharing.Where(s => s.Value.Agent == run.AgentId && s.Key.Job == run.JobId)) _sharing.TryRemove(mine);
        (run.State, run.Message, run.FinishedUtc) = (state, Clip(message, 1000), now);
        Note(run, job, message);
    }

    // ---------- Termine ----------

    private sealed record Due(JobEntity Job, JobDevice Device, DateTimeOffset Slot, DateTimeOffset At, DateTimeOffset Until, string Occasion);

    private async Task PlanAsync(BastionDbContext db, JobBook book, List<JobRunEntity> open, DateTimeOffset now, CancellationToken ct)
    {
        var tick = _tick ?? now;
        List<Due> due = [];
        var active = book.Jobs.Values.Where(j => j.Enabled).ToList();
        if (active.Count == 0) return;
        // Der Stand der Geräte ist bis zu fünf Minuten alt, der Zeitpunkt des Starts muss stimmen.
        var boots = active.Exists(j => j.AtBoot || j is { Schedule: JobPlan.Every, FromBoot: true })
            ? await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.Id, Boot = a.StartedUtc ?? a.BootTimeUtc }).ToDictionaryAsync(a => a.Id, a => a.Boot, ct) : [];
        Dictionary<(Guid Job, string Zone), DateTimeOffset?> shared = [];
        foreach (var job in active)
        {
            var from = Max(tick, job.PlanUtc);
            foreach (var device in book.Of(job.Id).Keys.Select(id => book.Devices[id]))
            {
                var boot = boots.GetValueOrDefault(device.Id) ?? device.Boot;
                if (job.Schedule is JobPlan.Timed or JobPlan.Once or JobPlan.Every)
                {
                    DateTimeOffset? slot;
                    if (job.Schedule == JobPlan.Every && job.FromBoot) slot = tracker.IsConnected(device.Id) ? JobPlan.Last(job, device.Zone, from, now, boot) : null;
                    else if (!shared.TryGetValue((job.Id, device.Zone.Id), out slot)) shared[(job.Id, device.Zone.Id)] = slot = JobPlan.Last(job, device.Zone, from, now, null);
                    // Ein Abstand kommt bald wieder. Wer länger aus ist, sammelt keine Läufe an.
                    if (slot is { } start && !(job.Schedule == JobPlan.Every && job.CatchUp == 0 && !tracker.IsConnected(device.Id) && now - device.LastSeen > Blink))
                    {
                        var until = JobPlan.Until(job, start, job.Kind == JobKinds.Power ? PowerGrace : Grace);
                        // Lief Bastion zur Uhrzeit selbst nicht, zählt die Verspätung ein Stück weit nicht mit.
                        if (start < _started && until < start + ServerGrace) until = start + ServerGrace;
                        due.Add(new(job, device, start, start, until, JobRunEntity.BySlot));
                    }
                }
                if (job.AtBoot && boot is { } up && up > job.PlanUtc && now - up < JobPlan.BootLimit && tracker.IsConnected(device.Id))
                {
                    var delay = TimeSpan.FromSeconds(job.BootDelay ?? settings.BootDelay);
                    due.Add(new(job, device, up, up + delay, up + delay + JobPlan.BootLimit, JobRunEntity.ByBoot));
                }
                if (job.Schedule == JobPlan.Device && tracker.IsConnected(device.Id) && JobPlan.DeviceTime(job, device.Zone, now)) due.Add(new(job, device, now, now, now + TimeSpan.FromHours(2), JobRunEntity.ByDevice));
            }
        }
        if (due.Count == 0) return;
        await KnownAsync(db, due, now, ct);
        var waves = due.Where(d => d.Occasion == JobRunEntity.BySlot).GroupBy(d => (d.Job.Id, d.Slot)).ToDictionary(g => g.Key, g => JobWaves.Of(g.First().Job)?.Split([.. g.Select(d => d.Device.Id)], tracker.IsConnected));
        foreach (var d in due)
        {
            var before = open.Find(r => r.JobId == d.Job.Id && r.AgentId == d.Device.Id && r.Open);
            if (before is not null && (before.State == JobRunEntity.Running || _busy.ContainsKey(d.Device.Id) || d.Occasion == JobRunEntity.ByDevice || before.Occasion is JobRunEntity.ByHand or JobRunEntity.ByBoot && d.Occasion != JobRunEntity.ByBoot))
            {
                Say(d.Device.Id, d.Job, $"Der Termin vom {At(d.Slot)} fällt aus, der Lauf davor ist noch nicht fertig");
                continue;
            }
            if (before is not null)
            {
                Close(before, d.Job, JobRunEntity.Expired, "Der nächste Termin war schon dran.", now);
                await db.SaveChangesAsync(ct);
            }
            var run = Create(d.Job, d.Device.Id, d.Occasion, d.Slot, d.At, d.Until, now);
            if (d.Occasion == JobRunEntity.BySlot) Hold(run, d.Job, waves[(d.Job.Id, d.Slot)]);
            db.JobRuns.Add(run);
            open.Add(run);
            Note(run, d.Job, d.Occasion switch
            {
                JobRunEntity.ByBoot => $"Systemstart um {At(d.Slot)}, der Job beginnt um {At(d.At)}", JobRunEntity.ByDevice => "Einmal je Gerät, dieses Gerät ist jetzt dran", _ => $"Termin vom {At(d.Slot)}",
            } + (tracker.IsConnected(d.Device.Id) ? "" : ", das Gerät ist offline"));
        }
        await db.SaveChangesAsync(ct);
    }

    // ---------- Wellen ----------

    /// <summary>So lange dürfen spätere Wellen warten.</summary>
    private static readonly TimeSpan WaveLimit = TimeSpan.FromDays(90);

    /// <summary>Ordnet den Lauf in eine Welle ein. Ab der zweiten wartet er, bis <see cref="WavesAsync"/> ihn freigibt.</summary>
    private void Hold(JobRunEntity run, JobEntity job, Dictionary<Guid, int>? waves)
    {
        if (waves?.GetValueOrDefault(run.AgentId) is not (> 0 and var wave)) return;
        run.Wave = wave;
        if (wave == waves.Values.Min()) { Note(run, job, "Welle 1, dieses Gerät ist gleich dran"); return; }
        run.DueUtc = run.UntilUtc = run.CreatedUtc + WaveLimit;
        Note(run, job, $"Welle {wave}, wartet auf die Geräte davor");
    }

    /// <summary>Gibt die nächste Welle frei oder hält den Rest an.</summary>
    private async Task WavesAsync(BastionDbContext db, JobBook book, List<JobRunEntity> open, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var group in open.Where(r => r is { State: JobRunEntity.Waiting, Wave: > 1 } && r.DueUtc > now && r.UntilUtc == r.DueUtc).GroupBy(r => (r.JobId, r.SlotUtc)).ToList())
        {
            if (book.Jobs.GetValueOrDefault(group.Key.JobId) is not { } job) continue;
            var next = group.Min(r => r.Wave);
            var before = await Everything(db).Where(r => r.JobId == group.Key.JobId && r.SlotUtc == group.Key.SlotUtc && r.Wave > 0 && r.Wave < next).ToListAsync(ct);
            var last = before.Count == 0 ? 0 : before.Max(r => r.Wave);
            var (go, halt) = (JobWaves.Of(job) ?? new() { Pause = 0, Stop = 100 }).Judge([.. before.Where(r => r.Wave == last)], tracker.IsConnected, now);
            if (halt is not null)
            {
                foreach (var run in group) Close(run, job, JobRunEntity.Cancelled, halt, now);
                await db.SaveChangesAsync(ct);
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "job.waves", new AuditTarget("job", job.Name) { Id = job.Id }, $"{halt} {group.Count()} Geräte kommen nicht mehr dran", ct);
                try { await notifier.SendNowAsync(new("job", $"Job „{job.Name}“ angehalten", $"{halt} Die übrigen {group.Count()} Geräte bleiben, wie sie sind.") { Level = 2 }, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Jobs: Meldung zur angehaltenen Welle ging nicht hinaus ({Message})", ex.GetType().Name); }
            }
            else if (go)
            {
                foreach (var run in group.Where(r => r.Wave == next))
                {
                    (run.DueUtc, run.UntilUtc) = (now, run.Occasion == JobRunEntity.ByHand ? now + ByHandLimit : JobPlan.Until(job, now, job.Kind == JobKinds.Power ? PowerGrace : Grace));
                    Note(run, job, $"Welle {next} beginnt");
                }
                await db.SaveChangesAsync(ct);
            }
        }
    }

    private static JobRunEntity Create(JobEntity job, Guid agent, string occasion, DateTimeOffset slot, DateTimeOffset due, DateTimeOffset until, DateTimeOffset now)
        => new() { Id = Guid.CreateVersion7(), JobId = job.Id, AgentId = agent, Occasion = occasion, SlotUtc = slot, DueUtc = due, UntilUtc = until, CreatedUtc = now };

    /// <summary>Nimmt heraus, wozu es schon einen Lauf gibt.</summary>
    private async Task KnownAsync(BastionDbContext db, List<Due> due, DateTimeOffset now, CancellationToken ct)
    {
        var (jobs, agents) = (due.Select(d => d.Job.Id).Distinct().ToList(), due.Select(d => d.Device.Id).Distinct().ToList());
        var runs = Everything(db).AsNoTracking().Where(r => jobs.Contains(r.JobId) && agents.Contains(r.AgentId));
        if (due.Exists(d => d.Occasion != JobRunEntity.ByDevice))
        {
            var oldest = due.Where(d => d.Occasion != JobRunEntity.ByDevice).Min(d => d.Slot);
            if (due.Exists(d => d.Occasion == JobRunEntity.ByBoot) && now.AddDays(-1) < oldest) oldest = now.AddDays(-1);
            var known = (await runs.Where(r => r.SlotUtc >= oldest.AddMinutes(-5)).Select(r => new { r.JobId, r.AgentId, r.SlotUtc, r.Occasion, r.CreatedUtc }).ToListAsync(ct)).ToLookup(r => (r.JobId, r.AgentId));
            due.RemoveAll(d => known[(d.Job.Id, d.Device.Id)] is var mine && d.Occasion switch
            {
                JobRunEntity.BySlot => mine.Any(r => r.SlotUtc == d.Slot),
                // Die Uhrzeit des Starts schwankt je nach Meldung um ein paar Sekunden. Beim Verbinden gilt erst dieser Moment, den echten Start nennt das Gerät etwas später.
                JobRunEntity.ByBoot => mine.Any(r => r.Occasion == JobRunEntity.ByBoot && ((r.SlotUtc - d.Slot).Duration() < TimeSpan.FromMinutes(2) || r.CreatedUtc >= d.Slot)) || mine.Count(r => r.Occasion == JobRunEntity.ByBoot && r.SlotUtc > now.AddDays(-1)) >= JobPlan.MaxBoots,
                _ => false,
            });
        }
        if (due.Exists(d => d.Occasion == JobRunEntity.ByDevice))
        {
            var known = (await runs.Where(r => r.Occasion == JobRunEntity.ByDevice).Select(r => new { r.JobId, r.AgentId, r.State, At = r.FinishedUtc ?? r.CreatedUtc }).ToListAsync(ct)).ToLookup(r => (r.JobId, r.AgentId));
            due.RemoveAll(d => d.Occasion == JobRunEntity.ByDevice && known[(d.Job.Id, d.Device.Id)].ToList() is { Count: > 0 } mine
                && (mine.Exists(r => r.State is not (JobRunEntity.Failed or JobRunEntity.Expired)) || mine.Count >= JobRules.MaxDeviceTries || now - mine.Max(r => r.At) < TimeSpan.FromHours(24)));
        }
    }

    private async Task ExpireAsync(BastionDbContext db, JobBook book, List<JobRunEntity> open, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var run in open.Where(r => r.State == JobRunEntity.Waiting && r.UntilUtc <= now && !_busy.ContainsKey(r.AgentId)).ToList())
        {
            var job = book.Jobs.GetValueOrDefault(run.JobId);
            var span = JobPlan.Span(Math.Max(1, (int)(run.UntilUtc - run.SlotUtc).TotalMinutes));
            Close(run, job, JobRunEntity.Expired, run.CreatedUtc > run.UntilUtc ? "Bastion lief zu diesem Termin nicht."
                : tracker.IsConnected(run.AgentId) ? "Das Gerät war in dieser Zeit mit etwas anderem beschäftigt." : job is { CatchUp: 0 } || run.Occasion != JobRunEntity.BySlot ? "Das Gerät war nicht erreichbar." : $"Das Gerät war länger als {span} nicht erreichbar.", now);
            await db.SaveChangesAsync(ct);
            // War der Job schon einmal gescheitert, hätte der neue Versuch den Alarm gebracht.
            if (run.Attempt > 1 && job is not null) await AlarmAsync(db, run, job, JobRunEntity.Failed, now, ct);
        }
    }

    // ---------- Ergebnis ----------

    /// <summary>Schließt einen Lauf ab: Alarm, neuer Versuch und Protokoll.</summary>
    private async Task FinishAsync(BastionDbContext db, JobRunEntity run, string state, string message, CancellationToken ct)
    {
        var (now, job) = (time.GetUtcNow(), _book.Jobs.GetValueOrDefault(run.JobId));
        run.StartedUtc ??= now;
        Close(run, job, state, CleanText.Of(message)!.Trim(), now);
        (run.Output, run.Errors) = (Clip(CleanText.Of(run.Output), JobRules.MaxOutput), Clip(CleanText.Of(run.Errors), JobRules.MaxOutput));
        var again = state == JobRunEntity.Failed && job is { RetryMinutes: > 0 } && run is { Attempt: 1, Occasion: not (JobRunEntity.ByDevice or JobRunEntity.ByHand) };
        if (again) Note(run, job, $"Neuer Versuch in {JobPlan.Span(job!.RetryMinutes)}");
        await db.SaveChangesAsync(ct);
        if (job is null) return;
        // Dienste und Programme sind jetzt andere. Das Inventar soll nicht bis zum nächsten regelmäßigen Lauf warten.
        if (state is not JobRunEntity.Cancelled && job.Kind is JobKinds.Service or JobKinds.Uninstall && tracker.IsConnected(run.AgentId)) await hub.RequestInventoryAsync(tracker, run.AgentId);
        if (again)
        {
            var due = now.AddMinutes(job.RetryMinutes);
            var next = Create(job, run.AgentId, JobRunEntity.ByRetry, due, due, due + Grace, now);
            next.Attempt = 2;
            Note(next, job, $"Neuer Versuch, der Lauf vom {At(run.SlotUtc)} ist fehlgeschlagen");
            db.JobRuns.Add(next);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) { db.Entry(next).State = EntityState.Detached; logger.LogDebug(ex, "Jobs: kein neuer Versuch, es steht schon ein Lauf an"); }
        }
        else await AlarmAsync(db, run, job, state, now, ct);
        if (state != JobRunEntity.Failed && !(state is JobRunEntity.Ok or JobRunEntity.Warning && job.Kind is JobKinds.Power or JobKinds.Uninstall)) return;
        // Geplante Läufe stehen im Verlauf. In den Activity Feed kommt, was schiefging oder das Gerät verändert hat.
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == run.AgentId, ct) is not { } agent) return;
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, run.By.Length > 0 ? run.By : AuditLog.SystemActor, state == JobRunEntity.Failed ? "job.failed" : "job.done", agent, $"{job.Name}: {(state == JobRunEntity.Failed ? "" : run.Message)}".TrimEnd(' ', ':'), ct, state == JobRunEntity.Failed ? run.Message : null);
    }

    private async Task AlarmAsync(BastionDbContext db, JobRunEntity run, JobEntity job, string state, DateTimeOffset now, CancellationToken ct)
    {
        var alarm = await db.JobAlarms.FirstOrDefaultAsync(a => a.JobId == run.JobId && a.AgentId == run.AgentId && a.EndedUtc == null, ct);
        if (state == JobRunEntity.Ok)
        {
            if (alarm is null) return;
            (alarm.EndedUtc, alarm.EndReason) = (now, "Der Job lief wieder erfolgreich.");
            Note(run, job, "Alarm geschlossen, der Job lief wieder erfolgreich");
        }
        else if (state is JobRunEntity.Failed or JobRunEntity.Warning)
        {
            var level = state == JobRunEntity.Warning ? job.WarnAlarm : job.Alarm;
            if (level == JobRules.NoAlarm)
            {
                // Aus dem Fehler ist eine Warnung geworden, und die soll keinen Alarm auslösen.
                if (alarm is null || state == JobRunEntity.Failed) return;
                (alarm.EndedUtc, alarm.EndReason) = (now, "Der Job lief wieder, aber mit einer Warnung.");
                Note(run, job, "Alarm geschlossen, der Job lief wieder, aber mit einer Warnung");
                await db.SaveChangesAsync(ct);
                return;
            }
            if (alarm is not null) { if (level == JobRules.Critical) alarm.Level = level; }
            else if ((await CheckService.MaintainedAsync(db, [run.AgentId], now, ct)).Count > 0) Note(run, job, "Kein Alarm, das Gerät ist in Wartung");
            else if ((await Commissioning.DevicesAsync(db, null, ct)).Contains(run.AgentId)) Note(run, job, "Kein Alarm, der Kunde oder Standort wird gerade eingerichtet");
            else
            {
                db.JobAlarms.Add(new() { JobId = run.JobId, AgentId = run.AgentId, Level = level, StartedUtc = now });
                Note(run, job, level == JobRules.Critical ? "Alarm als kritisch geöffnet" : "Alarm als Warnung geöffnet");
            }
        }
        await db.SaveChangesAsync(ct);
    }

    // ---------- Aus der Oberfläche ----------

    /// <summary>Startet einen Job sofort. Wer offline ist, kommt innerhalb eines Tages dran, sobald er wieder da ist, ein Neustart nur zehn Minuten lang.</summary>
    /// <returns>Neue Läufe und Geräte, auf denen der Job gerade läuft.</returns>
    public async Task<(int Started, int Running)> QueueAsync(BastionDbContext db, JobEntity job, IReadOnlyCollection<Guid> agents, string by, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var open = await db.JobRuns.Where(r => r.JobId == job.Id && agents.Contains(r.AgentId) && (r.State == JobRunEntity.Waiting || r.State == JobRunEntity.Running)).ToListAsync(ct);
        var running = open.Where(r => r.State == JobRunEntity.Running).Select(r => r.AgentId).ToHashSet();
        foreach (var old in open.Where(r => r.State == JobRunEntity.Waiting)) Close(old, job, JobRunEntity.Cancelled, $"{by} hat den Job von Hand gestartet.", now);
        await db.SaveChangesAsync(ct);
        var started = 0;
        var waves = agents.Count > 1 ? JobWaves.Of(job)?.Split([.. agents.Where(a => !running.Contains(a))], tracker.IsConnected) : null;
        foreach (var agent in agents.Distinct().Where(a => !running.Contains(a)))
        {
            var run = Create(job, agent, JobRunEntity.ByHand, now, now, now + (job.Kind == JobKinds.Power ? PowerGrace : ByHandLimit), now);
            run.By = Clip(by, 255);
            Note(run, job, $"Von Hand gestartet von {by}" + (tracker.IsConnected(agent) ? "" : ", das Gerät ist offline"));
            Hold(run, job, waves);
            db.JobRuns.Add(run);
            _tried.TryRemove(agent, out _);
            started++;
        }
        await db.SaveChangesAsync(ct);
        return (started, running.Count);
    }

    /// <summary>Bricht einen offenen Lauf ab. Was das Gerät schon tut, lässt sich meist nicht zurückholen.</summary>
    /// <returns>null = abgebrochen, sonst der Grund.</returns>
    public async Task<string?> CancelAsync(BastionDbContext db, JobRunEntity run, string by, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var job = _book.Jobs.GetValueOrDefault(run.JobId);
        if (!run.Open) return "Der Lauf ist schon fertig.";
        if (run.State == JobRunEntity.Running)
        {
            var step = Step(run);
            if (step.Phase == JobStep.Asked)
            {
                var result = await actions.RunAsync(run.AgentId, AgentActions.PatchRestart, new Dictionary<string, string> { ["op"] = "cancel", ["purpose"] = "job" }, by, ct);
                if (!result.Ok) return result.Message;
            }
            else if (step.Phase != JobStep.Waking) return "Der Lauf hat schon begonnen und lässt sich nicht mehr abbrechen.";
        }
        Close(run, job, JobRunEntity.Cancelled, $"Abgebrochen von {by}.", now);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { db.Entry(run).State = EntityState.Detached; return "Der Lauf hat gerade begonnen. Bitte noch einmal ansehen."; }
        return null;
    }

    /// <summary>„Erledigt“: Jemand hat sich um den Fehler gekümmert. Der Lauf bleibt fehlgeschlagen, der Alarm endet.</summary>
    /// <param name="older">Auch die Fehler davor.</param>
    public async Task<int> AcknowledgeAsync(BastionDbContext db, Guid jobId, Guid agent, Guid? runId, bool older, string? note, string by, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        note = Clip(CleanText.Of(note ?? "")!.Trim(), 500) is { Length: > 0 } text ? text : null;
        var runs = await db.JobRuns.Where(r => r.JobId == jobId && r.AgentId == agent && (r.State == JobRunEntity.Failed || r.State == JobRunEntity.Warning)).OrderByDescending(r => r.SlotUtc).ToListAsync(ct);
        var first = runId is { } wanted ? runs.FindIndex(r => r.Id == wanted) : 0;
        if (first < 0 || runs.Count == 0) return 0;
        var chosen = (older ? runs.Skip(first) : runs.Skip(first).Take(1)).Where(r => r.AckUtc is null).ToList();
        foreach (var r in chosen) (r.AckUtc, r.AckBy, r.AckNote) = (now, Clip(by, 255), note);
        // Den Alarm hält der letzte Fehler offen.
        if (first == 0 && await db.JobAlarms.FirstOrDefaultAsync(a => a.JobId == jobId && a.AgentId == agent && a.EndedUtc == null, ct) is { } alarm) (alarm.EndedUtc, alarm.EndReason) = (now, Clip($"Als erledigt markiert von {by}.", 200));
        await db.SaveChangesAsync(ct);
        if (chosen.Count > 0) Say(agent, _book.Jobs.GetValueOrDefault(jobId), $"{(chosen.Count == 1 ? "Ein Fehler" : $"{chosen.Count} Fehler")} als erledigt markiert von {by}");
        return chosen.Count;
    }

    // ---------- Aus Zuweisungen ----------

    /// <summary>Welche Jobs eine Regel verwendet. Danach wertet <see cref="SyncAsync"/> aus.</summary>
    public static async Task AssignAsync(BastionDbContext db, Guid rule, IReadOnlyCollection<Guid> jobs, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var j in await db.Jobs.ToListAsync(ct))
        {
            var wanted = jobs.Contains(j.Id);
            if (j.Rules.Contains(rule) == wanted) continue;
            j.Rules = wanted ? [.. j.Rules, rule] : [.. j.Rules.Where(r => r != rule)];
            j.UpdatedUtc = now;
        }
    }

    /// <summary>Nimmt Geräte heraus, die es nicht mehr gibt. Der Job selbst bleibt, auch ohne Gerät: Löschen soll ihn nur ein Mensch, bis 0.105.0 verschwand er von selbst.</summary>
    /// <returns>Jobs, die dadurch kein Gerät mehr haben.</returns>
    public static async Task<List<JobEntity>> ForgetDevicesAsync(BastionDbContext db, CancellationToken ct)
    {
        var known = (await DeviceArchive.All(db).AsNoTracking().Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        List<JobEntity> empty = [];
        foreach (var j in (await db.Jobs.Where(j => j.Devices.Any()).ToListAsync(ct)).Where(j => !j.Devices.All(known.Contains)))
        {
            j.Devices = [.. j.Devices.Where(known.Contains)];
            if (j.Devices.Count == 0 && j.Rules.Count == 0) empty.Add(j);
        }
        await db.SaveChangesAsync(ct);
        return empty;
    }

    /// <summary>Je Gerät hängt nur eins. Abgewartet wird es nicht, ein Gerät antwortet manchmal erst nach einer Minute.</summary>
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
            catch (Exception ex) { _tried[agent] = time.GetUtcNow(); logger.LogWarning(ex, "Jobs: Auftrag an {AgentId} fehlgeschlagen", agent); }
            finally { _places.Release(); _busy.TryRemove(agent, out _); }
        });
    }

    /// <summary>Ist auf diesem Gerät der letzte Lauf eines eingeschalteten Jobs gescheitert, ohne dass sich jemand darum gekümmert hat? Der rote Punkt am Reiter „Jobs“.</summary>
    public async Task<bool> FailedOnAsync(BastionDbContext db, Guid agent, CancellationToken ct)
    {
        var last = await db.JobRuns.AsNoTracking().Where(r => r.AgentId == agent).GroupBy(r => r.JobId).Select(g => g.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => new { r.JobId, r.State, r.AckUtc }).First()).ToListAsync(ct);
        return last.Exists(r => r.State == JobRunEntity.Failed && r.AckUtc is null && Book.Jobs.TryGetValue(r.JobId, out var j) && j.Enabled);
    }

    /// <summary>Offene Alarme eingeschalteter Jobs, um die sich noch niemand gekümmert hat.</summary>
    /// <param name="sees">Geräte, die der Benutzer sehen darf.</param>
    public async Task<int> OpenAlarmsAsync(BastionDbContext db, Func<JobDevice, bool> sees, CancellationToken ct)
    {
        var (book, now) = (Book, time.GetUtcNow());
        return (await db.JobAlarms.AsNoTracking().Where(a => a.EndedUtc == null).ToListAsync(ct)).Count(a => !a.Handled(now) && book.Jobs.TryGetValue(a.JobId, out var j) && j.Enabled && book.Of(j.Id).ContainsKey(a.AgentId) && sees(book.Devices[a.AgentId]));
    }

    /// <summary>Auch Läufe, die jemand aus dem Verlauf gelöscht hat.</summary>
    internal static IQueryable<JobRunEntity> Everything(BastionDbContext db) => db.JobRuns.IgnoreQueryFilters();

    /// <summary>Löscht Läufe aus dem Verlauf. Was noch wartet oder läuft, bleibt. Der Alarm zu einem Job endet, wenn sein letzter Lauf mit verschwindet.</summary>
    /// <param name="ids">null = alle dieses Geräts.</param>
    public async Task<int> ForgetRunsAsync(BastionDbContext db, Guid agent, IReadOnlyCollection<Guid>? ids, string by, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var all = await db.Database.BeginTransactionAsync(ct);
        var last = await db.JobRuns.AsNoTracking().Where(r => r.AgentId == agent).GroupBy(r => r.JobId).Select(g => g.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => new { r.JobId, r.Id }).First()).ToListAsync(ct);
        var count = await db.JobRuns.Where(r => r.AgentId == agent && (ids == null || ids.Contains(r.Id)) && r.State != JobRunEntity.Waiting && r.State != JobRunEntity.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Removed, true).SetProperty(r => r.Message, "").SetProperty(r => r.Log, "").SetProperty(r => r.Output, "").SetProperty(r => r.Errors, "").SetProperty(r => r.By, "")
                .SetProperty(r => r.AckBy, (string?)null).SetProperty(r => r.AckNote, (string?)null).SetProperty(r => r.StepJson, (string?)null), ct);
        if (count > 0)
        {
            var left = await db.JobRuns.AsNoTracking().Where(r => r.AgentId == agent).Select(r => r.Id).ToListAsync(ct);
            var gone = last.Where(l => !left.Contains(l.Id)).Select(l => l.JobId).ToList();
            var reason = Clip($"Verlauf gelöscht von {by}.", 200);
            if (gone.Count > 0) await db.JobAlarms.Where(a => a.AgentId == agent && gone.Contains(a.JobId) && a.EndedUtc == null).ExecuteUpdateAsync(s => s.SetProperty(a => a.EndedUtc, now).SetProperty(a => a.EndReason, reason), ct);
        }
        await all.CommitAsync(ct);
        return count;
    }

    /// <summary>Alte Läufe, ohne den letzten je Gerät und ohne „einmal je Gerät“, sonst liefe der Job dort noch einmal.</summary>
    public static IQueryable<JobRunEntity> Old(BastionDbContext db, DateTimeOffset before)
        => Everything(db).Where(r => r.SlotUtc < before && r.State != JobRunEntity.Waiting && r.State != JobRunEntity.Running && r.Occasion != JobRunEntity.ByDevice
            && db.JobRuns.IgnoreQueryFilters().Any(n => n.JobId == r.JobId && n.AgentId == r.AgentId && n.SlotUtc > r.SlotUtc));

    // ---------- Schritte ----------

    internal static JobStep StepOf(JobRunEntity run) => Step(run);

    private static JobStep Step(JobRunEntity run)
    {
        try { return run.StepJson is null ? new() : JsonSerializer.Deserialize<JobStep>(run.StepJson, JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static void Set(JobRunEntity run, JobStep step) => run.StepJson = JsonSerializer.Serialize(step, JsonSerializerOptions.Web);
}

/// <summary>Worauf ein Lauf gerade wartet.</summary>
public sealed record JobStep
{
    /// <summary>asked: Der Benutzer wird gefragt oder vorgewarnt. restart: Das Gerät ist dabei, neu zu starten. waking: Das Weckpaket ist unterwegs.</summary>
    public const string Asked = "asked", Restarting = "restart", Waking = "waking", Removing = "remove", Telling = "notice", Scanning = "scan", Script = "script", Working = "work", Securing = "secure", Installing = "install";
    public string Phase { get; init; } = Working;
    public DateTimeOffset Since { get; init; }
    public DateTimeOffset? Until { get; init; }
    public string? Job { get; init; }
    public DateTimeOffset? Boot { get; init; }
    public Guid? Notice { get; init; }
    public IReadOnlyList<JobStepItem>? Items { get; init; }
}

/// <summary>Ein Programm, das der Job deinstalliert.</summary>
/// <param name="Ok">null = läuft noch.</param>
public sealed record JobStepItem(string Name, string? Job, bool? Ok = null, string? Message = null, string? Cause = null, int? Code = null);

/// <summary>Lässt <see cref="JobService"/> regelmäßig laufen.</summary>
public sealed class JobClock(IServiceScopeFactory scopes, JobService jobs, TimeProvider time, ILogger<JobClock> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), time);
        var round = 0;
        var (tick, woken) = (timer.WaitForNextTickAsync(stoppingToken).AsTask(), jobs.WokenAsync(stoppingToken));
        while (true)
        {
            var next = await Task.WhenAny(tick, woken);
            await next;
            var early = next == woken;
            if (early) woken = jobs.WokenAsync(stoppingToken);
            else if (await tick) tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
            else return;
            try
            {
                // Neue Geräte und geänderte Angaben alle fünf Minuten.
                if (!early && round++ % 15 == 0)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await jobs.SyncAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), stoppingToken);
                }
                await jobs.RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Jobs nicht ausgewertet"); }
        }
    }
}
