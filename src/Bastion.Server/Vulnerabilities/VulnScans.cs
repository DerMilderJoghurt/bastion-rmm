using Bastion.Server.Assignments;
using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Vulnerabilities;

/// <summary>
/// Führt Schwachstellen-Scans aus (ab 0.69.0): auf Anforderung, regelmäßig und nach neuen Daten. Offline-Geräte kommen dran, sobald sie sich
/// melden. Wer einen Scan auslösen will, ruft nur <see cref="RequestAsync"/> auf, später auch ein Job.
/// </summary>
public sealed class VulnScans(IServiceScopeFactory scopes, AgentActionService actions, AgentConnectionTracker tracker, VulnFeeds feeds, ScanPlans plans, ScanFolders folders, ScheduleZones zones, TimeProvider time, ILogger<VulnScans> logger) : BackgroundService
{
    private const string DailyKey = "vuln.daily", FilesKey = "vuln.files", ParallelKey = "vuln.parallel";
    public const int DefaultParallel = 10, MaxParallel = 100;
    public const string System = "Bastion";
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2), GiveUp = TimeSpan.FromMinutes(40), FixAge = TimeSpan.FromDays(14);

    private volatile bool _files = true;
    /// <summary>Scans aus Jobs mit eigener Vorgabe (ab 0.100.0).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> _own = new();
    /// <summary>Auch Programme ohne Installation und Setup-Dateien suchen.</summary>
    public bool Files => _files;

    private volatile int _parallel = DefaultParallel;
    /// <summary>So viele Geräte scannen höchstens gleichzeitig (ab 0.70.0 einstellbar, vorher fest 5).</summary>
    public int Parallel => _parallel;

    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Started, int Files)> _running = new();
    private readonly ConcurrentDictionary<Guid, byte> _check = new();
    /// <summary>Nach einem Scan prüft der Agent alle Treffer noch einmal nach, sonst nur neue.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _recheck = new();
    private readonly ConcurrentDictionary<Guid, int> _known = new();
    private volatile bool _all;

    /// <summary>Alle Plätze sind belegt, ein weiterer Scan muss warten.</summary>
    public bool Busy => _running.Count >= Parallel;
    public bool IsRunning(Guid agent) => _running.ContainsKey(agent);

    /// <summary>Stand eines Scans für die Anzeige (ab 0.70.1).</summary>
    /// <param name="Percent">null: ältere Agents melden keinen Fortschritt.</param>
    /// <param name="About">Der Anteil ist geschätzt, es gibt noch keinen früheren Scan.</param>
    public sealed record Progress(int? Percent, string Step, bool About = false);
    private readonly ConcurrentDictionary<Guid, Progress> _progress = new();
    /// <summary>null: Hier läuft gerade nichts.</summary>
    public Progress? ProgressOf(Guid agent) => _progress.GetValueOrDefault(agent);
    // So viel der Anzeige bekommt jeder Schritt, danach folgen Abgleich und Nachprüfung.
    private const int SoftwareEnd = 5, FoldersEnd = 88, CompareEnd = 92;

    /// <summary>Die Anzeige geht nie zurück. Fertig ist sie erst, wenn das Ergebnis gespeichert ist, dann verschwindet sie.</summary>
    private void Show(Guid agent, Progress next) => _progress.AddOrUpdate(agent, next, (_, old) => next with { Percent = next.Percent is null && old.Percent is null ? null : Math.Max(old.Percent ?? 0, next.Percent ?? 0) });

    internal static Progress Read(VulnScanDto state)
    {
        if (state.Progress is not { } p) return new(null, "");
        static string N(int n) => n.ToString("N0", global::System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
        var part = double.IsFinite(p.Part) ? Math.Clamp(p.Part, 0, 1) : 0;
        return p.Step == ScanProgressDto.Folders ? new(SoftwareEnd + (int)(part * (FoldersEnd - SoftwareEnd)), $"Durchsucht Laufwerk {(p.Drive is { Length: > 0 and < 100 } drive ? drive.TrimEnd('\\') : "")}, {N(p.FolderCount)} Ordner".Replace("Laufwerk ,", "die Laufwerke,"), p.About)
            : new(1, "Liest die installierte Software ein");
    }
    /// <summary>So viele Geräte warten noch auf den Vergleich mit neuen Daten.</summary>
    public int Waiting => _check.Count;

    public async Task LoadAsync(BastionDbContext db)
    {
        var values = await db.Settings.AsNoTracking().Where(s => s.Key == FilesKey || s.Key == ParallelKey).ToDictionaryAsync(s => s.Key, s => s.Value);
        _files = values.GetValueOrDefault(FilesKey) != "0";
        _parallel = int.TryParse(values.GetValueOrDefault(ParallelKey), out var n) && n is >= 1 and <= MaxParallel ? n : DefaultParallel;
        // Bis 0.70.0 gab es nur „täglich“ an oder aus.
        if (await db.Settings.FirstOrDefaultAsync(s => s.Key == DailyKey) is not { } daily) return;
        if (daily.Value == "0" && plans.Own(ScanPlans.GlobalScope, Guid.Empty) is null) await plans.SaveAsync(db, ScanPlans.GlobalScope, Guid.Empty, new ScanPlan { Hours = 0 }, CancellationToken.None);
        db.Settings.Remove(daily);
        await db.SaveChangesAsync();
    }

    public async Task SaveAsync(BastionDbContext db, bool files, int parallel, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (FilesKey, files ? "1" : "0"), (ParallelKey, parallel.ToString(global::System.Globalization.CultureInfo.InvariantCulture)) })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value;
        }
        await db.SaveChangesAsync(ct);
        (_files, _parallel) = (files, parallel);
    }

    /// <summary>Merkt den Scan für diese Geräte vor. Die Rechte prüft der Aufrufer.</summary>
    /// <param name="files">Nur für diesen Scan: auch Programme ohne Installation und Setup-Dateien suchen. null = wie in den Einstellungen.</param>
    public async Task RequestAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, string user, CancellationToken ct, bool? files = null)
    {
        foreach (var id in agents)
            if (files is { } own) _own[id] = own;
            else _own.TryRemove(id, out _);
        // Geräte ohne passende Quelle haben nichts zu vergleichen.
        var none = (await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id) && a.SmallJson != null).Select(a => new { a.Id, a.SmallJson, a.OsPlatform, a.OsDescription }).ToListAsync(ct))
            .Where(a => !VulnMatcher.Covers(a.SmallJson, a.OsPlatform, a.OsDescription)).Select(a => a.Id).ToHashSet();
        var (now, ids, by) = (time.GetUtcNow(), agents.Where(a => !none.Contains(a)).ToArray(), user.Length > 64 ? user[..64] : user);
        await db.Database.ExecuteSqlAsync($"""
            insert into vuln_scans (agent_id, requested_utc, requested_by) select id, {now}, {by} from agents where id = any({ids})
            on conflict (agent_id) do update set requested_utc = excluded.requested_utc, requested_by = excluded.requested_by, error = null, cancelled_utc = null
            """, ct);
    }

    /// <summary>Bricht laufende und vorgemerkte Scans ab (ab 0.70.0). Die Rechte prüft der Aufrufer. Liefert die Geräte, bei denen es etwas abzubrechen gab.</summary>
    public async Task<IReadOnlyList<Guid>> CancelAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, CancellationToken ct)
    {
        var (now, ids) = (time.GetUtcNow(), agents.ToArray());
        var open = await db.VulnScans.Where(s => ids.Contains(s.AgentId) && s.RequestedUtc != null).Select(s => s.AgentId).ToListAsync(ct);
        await db.VulnScans.Where(s => open.Contains(s.AgentId)).ExecuteUpdateAsync(s => s.SetProperty(x => x.RequestedUtc, (DateTimeOffset?)null).SetProperty(x => x.Error, (string?)null).SetProperty(x => x.CancelledUtc, now), ct);
        // Ältere Agents kennen das Abbrechen nicht: Sie suchen still zu Ende, das Ergebnis holt niemand mehr ab.
        foreach (var id in open) _progress.TryRemove(id, out _);
        await Task.WhenAll(open.Where(id => _running.TryRemove(id, out _) && tracker.IsConnected(id))
            .Select(id => actions.RunAsync(id, AgentActions.VulnScan, new Dictionary<string, string> { ["op"] = "cancel" }, System, ct)));
        return open;
    }

    /// <summary>Vergleicht diese Geräte neu, z. B. nach geänderten Ordnern. null = alle.</summary>
    public void Compare(IEnumerable<Guid>? agents)
    {
        if (agents is null) _all = true;
        else foreach (var id in agents) _check[id] = 0;
    }

    /// <summary>Neues Inventar: vergleicht nur neu, wenn sich an Software oder System etwas geändert hat.</summary>
    public void InventoryChanged(Guid agent, string system, string software)
    {
        var hash = HashCode.Combine(system, software);
        if (_known.TryGetValue(agent, out var old) && old == hash) return;
        _known[agent] = hash;
        _check[agent] = 0;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        feeds.Changed += () => _all = true;
        await Task.WhenAll(Loop(Tick, ScanRoundAsync, stoppingToken), Loop(TimeSpan.FromSeconds(2), CheckRoundAsync, stoppingToken), Loop(TimeSpan.FromSeconds(15), FixRoundAsync, stoppingToken));
    }

    private async Task Loop(TimeSpan every, Func<CancellationToken, Task> round, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(every, time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
                try { await round(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { logger.LogWarning(ex, "Schwachstellen-Prüfung unterbrochen"); }
        }
        catch (OperationCanceledException) { }
    }

    // ---- Vergleichen ----
    private async Task CheckRoundAsync(CancellationToken ct)
    {
        if (_all)
        {
            _all = false;
            await using var scope = scopes.CreateAsyncScope();
            foreach (var id in await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.Where(a => a.RemovalRequestedUtc == null).Select(a => a.Id).ToListAsync(ct)) _check[id] = 0;
        }
        foreach (var id in _check.Keys)
        {
            if (!_check.TryRemove(id, out _)) continue;
            await using var scope = scopes.CreateAsyncScope();
            var scanned = _progress.TryGetValue(id, out var shown) && !_running.ContainsKey(id);
            if (scanned) Show(id, new(shown!.Percent is null ? null : FoldersEnd, "Gleicht mit den bekannten Schwachstellen ab"));
            try { await CompareAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), id, ct, recheck: _recheck.TryRemove(id, out _)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Schwachstellen von {AgentId} nicht verglichen", id); }
            finally { if (scanned) _progress.TryRemove(id, out _); }
        }
    }

    private readonly SemaphoreSlim _comparing = new(1, 1);

    /// <summary>Nacheinander: Zwei Vergleiche desselben Geräts würden sich gegenseitig die Einträge überschreiben.</summary>
    private async Task CompareAsync(BastionDbContext db, Guid id, CancellationToken ct, bool recheck = false)
    {
        await _comparing.WaitAsync(ct);
        try { await VulnMatcher.CheckAsync(db, folders, id, time.GetUtcNow(), ct); }
        finally { _comparing.Release(); }
        await ConfirmAsync(db, id, recheck, ct);
    }

    /// <summary>Zweite Prüfung: Der Agent sieht zu jedem betroffenen Programm am Gerät nach, ob es wirklich da ist und in welcher Version.</summary>
    private async Task ConfirmAsync(BastionDbContext db, Guid id, bool all, CancellationToken ct)
    {
        if (!tracker.IsConnected(id) || await db.Agents.Where(a => a.Id == id).Select(a => new { a.AgentVersion, a.SmallJson }).FirstOrDefaultAsync(ct) is not { } agent
            || !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.VulnScanMinVersion) || !SmallAgents.Can(agent.SmallJson, AgentActions.VulnScan)) return;
        var open = await db.VulnPrograms.AsNoTracking().Where(p => p.AgentId == id && (all || p.CheckState == null)).OrderBy(p => p.Id).ToListAsync(ct);
        var checkedCount = 0;
        foreach (var part in open.Chunk(VulnCheckDto.Batch))
        {
            if (_progress.TryGetValue(id, out var shown) && !_running.ContainsKey(id)) Show(id, new(shown.Percent is null ? null : CompareEnd + (99 - CompareEnd) * checkedCount / open.Count, $"Prüft {open.Count} Treffer am Gerät nach"));
            checkedCount += part.Length;
            var items = part.Select(p => new VulnCheckRequestDto(p.Key, p.Kind, p.Name, p.Version, p.Path, p.Kind == "package" ? p.Packages : null)).ToList();
            var result = await actions.RunAsync(id, AgentActions.VulnScan, new Dictionary<string, string> { ["op"] = "check", ["items"] = JsonSerializer.Serialize(items, JsonSerializerOptions.Web) }, System, ct);
            if (!result.Ok || result.Output is not { } json) return;
            List<VulnCheckDto> checks;
            try { checks = JsonSerializer.Deserialize<List<VulnCheckDto>>(json, JsonSerializerOptions.Web) ?? []; }
            catch (JsonException) { return; }
            var now = time.GetUtcNow();
            foreach (var c in checks.Where(c => c.State is VulnCheckDto.Confirmed or VulnCheckDto.Differs or VulnCheckDto.Missing or VulnCheckDto.Unknown))
            {
                var steps = string.Join('\n', c.Steps.Take(12).Select(s => s.Length > 400 ? s[..400] : s));
                // Nach Schlüssel und Version: Ein Vergleich nebenher kann die Zeilen inzwischen neu angelegt haben.
                if (part.FirstOrDefault(p => p.Key == c.Key) is { } program)
                    await db.VulnPrograms.Where(p => p.AgentId == id && p.Key == c.Key && p.Version == program.Version)
                        .ExecuteUpdateAsync(s => s.SetProperty(p => p.CheckState, c.State).SetProperty(p => p.CheckSteps, steps).SetProperty(p => p.CheckedUtc, now), ct);
            }
        }
    }

    // ---- Scannen ----
    private DateTimeOffset _nextDaily;

    private async Task ScanRoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = time.GetUtcNow();
        if (now >= _nextDaily)
        {
            _nextDaily = now.AddMinutes(1);
            var due = await DueAsync(db, now, ct);
            if (due.Count > 0) await RequestAsync(db, due, System, ct);
            foreach (var id in due) _tried[id] = now;
        }
        await Task.WhenAll(_running.ToList().Select(r => FollowAsync(r.Key, r.Value.Started, now, ct)));
        if (_running.Count >= Parallel) return;
        // Von Hand angeforderte Scans zuerst.
        var open = await db.VulnScans.AsNoTracking().Where(s => s.RequestedUtc != null).OrderBy(s => s.RequestedBy == System).ThenBy(s => s.RequestedUtc).Select(s => s.AgentId).ToListAsync(ct);
        foreach (var id in open.Where(id => tracker.IsConnected(id) && !_running.ContainsKey(id)).Take(Parallel - _running.Count).ToList())
        {
            var agent = await db.Agents.Where(a => a.Id == id).Select(a => new { a.AgentVersion, a.SmallJson }).FirstOrDefaultAsync(ct);
            if (!SmallAgents.Can(agent?.SmallJson, AgentActions.VulnScan))
            {
                // Dateien durchsucht der kleine Agent dort nicht. Der Vergleich der Pakete aus dem Inventar ist schon der ganze Scan.
                _check[id] = 0;
                await FinishAsync(db, id, null, null, ct, scanned: true);
                continue;
            }
            if (!AgentFeatures.Supports(agent?.AgentVersion, AgentFeatures.VulnScanMinVersion))
            {
                _check[id] = 0;
                await FinishAsync(db, id, null, $"Für einen gründlichen Scan braucht das Gerät Agent {AgentFeatures.VulnScanMinVersion}. Verglichen wurde die Software-Liste aus dem Inventar.", ct);
                continue;
            }
            _running[id] = (now, 0);
            _progress[id] = new(null, "");
            var skip = (await folders.CollectAsync(db, id, ct)).Where(f => f.Folder.Skip).Select(f => f.Folder.Path).Distinct().ToList();
            var result = await actions.RunAsync(id, AgentActions.VulnScan, new Dictionary<string, string> { ["op"] = "start", ["files"] = (_own.TryRemove(id, out var own) ? own : _files) ? "1" : "0", ["skip"] = JsonSerializer.Serialize(skip, JsonSerializerOptions.Web) }, System, ct);
            if (result.Ok) continue;
            _running.TryRemove(id, out _);
            _progress.TryRemove(id, out _);
            if (tracker.IsConnected(id)) await FinishAsync(db, id, null, result.Message, ct);
        }
    }

    /// <summary>Geräte, deren nächster Scan laut Vorgabe fällig ist. Wo schon einer läuft oder wartet, kommt keiner dazu.</summary>
    private async Task<List<Guid>> DueAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        if (!plans.Any && plans.Global.Hours == 0) return [];
        var agents = db.Agents.Where(a => a.RemovalRequestedUtc == null && !db.VulnScans.Any(s => s.AgentId == a.Id && s.RequestedUtc != null));
        var rows = (await agents.Select(a => new { a.Id, a.AgentVersion, a.SmallJson, a.LastInventoryUtc, Scan = db.VulnScans.Where(s => s.AgentId == a.Id).Select(s => new { s.ScannedUtc, s.CancelledUtc }).FirstOrDefault() }).ToListAsync(ct))
            .Where(a => tracker.IsConnected(a.Id) && !_progress.ContainsKey(a.Id) && SmallAgents.Can(a.SmallJson, AgentActions.VulnScan) && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.VulnScanMinVersion)).ToList();
        if (rows.Count == 0) return [];
        var ids = rows.Select(a => a.Id).ToList();
        var rules = await plans.ResolveAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), ct);
        return rows.Where(a => rules.TryGetValue(a.Id, out var r) && r.Rule.Next(Last(a.Scan?.ScannedUtc, a.Scan?.CancelledUtc), now, tracker.ConnectedSince(a.Id), zones.Of(a.Id), Bastion.Server.Assignments.FixedTime.Offset(a.Id)) <= now)
            // Frisch installiert: erst das Inventar, beides zugleich bremst sich (ab 0.107.1).
            .Where(a => !WaitsForInventory(a.LastInventoryUtc, tracker.ConnectedSince(a.Id), now))
            // Ein Gerät, dessen Scan gerade gescheitert ist, kommt nicht jede Minute wieder dran.
            .Where(a => !_tried.TryGetValue(a.Id, out var tried) || now - tried > TimeSpan.FromMinutes(50)).Select(a => a.Id).ToList();
    }
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _tried = new();

    /// <summary>Kommt das erste Inventar nicht, wartet der Scan nicht ewig.</summary>
    internal static bool WaitsForInventory(DateTimeOffset? inventory, DateTimeOffset? connected, DateTimeOffset now) => inventory is null && !(now - connected > TimeSpan.FromMinutes(15));

    /// <summary>Ein abgebrochener Scan zählt wie ein fertiger, sonst begänne er gleich wieder.</summary>
    public static DateTimeOffset? Last(DateTimeOffset? scanned, DateTimeOffset? cancelled) => scanned is null || cancelled > scanned ? cancelled ?? scanned : scanned;

    /// <summary>Ein Fehler bei einem Gerät beendet nur dessen Scan (ab 0.70.0). Vorher brach er die ganze Runde ab, und kein weiterer Scan begann.</summary>
    private async Task FollowAsync(Guid id, DateTimeOffset started, DateTimeOffset now, CancellationToken ct)
    {
        try { await PollAsync(id, started, now, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Scan von {AgentId} abgebrochen", id);
            _running.TryRemove(id, out _);
            _progress.TryRemove(id, out _);
            await using var scope = scopes.CreateAsyncScope();
            try { await FinishAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), id, null, "Das Ergebnis des Scans ließ sich nicht speichern. Näheres steht im Log des Servers.", ct); }
            catch (Exception again) when (again is not OperationCanceledException) { logger.LogWarning(again, "Scan von {AgentId} nicht abgeschlossen", id); }
        }
    }

    private async Task PollAsync(Guid id, DateTimeOffset started, DateTimeOffset now, CancellationToken ct)
    {
        if (!tracker.IsConnected(id))
        {
            // Der Auftrag bleibt vorgemerkt und beginnt nach dem Verbinden neu.
            if (now - started > TimeSpan.FromMinutes(2)) { _running.TryRemove(id, out _); _progress.TryRemove(id, out _); }
            return;
        }
        var result = await actions.RunAsync(id, AgentActions.VulnScan, new Dictionary<string, string> { ["op"] = "state" }, System, ct);
        // Inzwischen abgebrochen.
        if (!_running.TryGetValue(id, out var before)) return;
        VulnScanDto? state = null;
        if (result.Ok && result.Output is { } json) try { state = JsonSerializer.Deserialize<VulnScanDto>(json, JsonSerializerOptions.Web); } catch (JsonException) { }
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (state is { FinishedUtc: not null })
        {
            if (state.Software is { } software) await SnapshotStore.SaveAsync(db, id, AgentActions.Software, SoftwareStore.Serialize(software), now, ct);
            await FinishAsync(db, id, state.Found is { } found ? SoftwareStore.Serialize(found) : null, state.Note, ct, scanned: true, state.Skipped);
            // Der Platz ist frei: Der Vergleich samt Nachprüfung am Gerät hält keine anderen Scans auf.
            _running.TryRemove(id, out _);
            _recheck[id] = 0;
            _check[id] = 0;
        }
        else if (now - started > GiveUp || state is { Running: false })
        {
            // Der Agent wurde mittendrin neu gestartet oder antwortet nicht mehr.
            _running.TryRemove(id, out _);
            _progress.TryRemove(id, out _);
            if (now - started > GiveUp) await FinishAsync(db, id, null, "Der Scan wurde nicht fertig.", ct);
        }
        else if (state is not null) { if (_running.TryUpdate(id, (started, state.Files), before)) Show(id, Read(state)); }
    }

    private async Task FinishAsync(BastionDbContext db, Guid id, string? files, string? note, CancellationToken ct, bool scanned = false, IReadOnlyList<string>? skipped = null)
    {
        var now = time.GetUtcNow();
        note = note is { Length: > 500 } ? note[..500] : note;
        var left = skipped is { Count: > 0 } ? CleanText.Of(string.Join('\n', skipped.Take(VulnScanDto.MaxSkipped))) : null;
        await db.VulnScans.Where(s => s.AgentId == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Skipped, x => scanned ? left : x.Skipped)
            .SetProperty(x => x.RequestedUtc, (DateTimeOffset?)null).SetProperty(x => x.Error, note)
            .SetProperty(x => x.ScannedUtc, x => scanned ? now : x.ScannedUtc).SetProperty(x => x.FilesJson, x => scanned ? files : x.FilesJson), ct);
    }

    // ---- Vorgemerkte Aktualisierungen ----
    private async Task FixRoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        var now = time.GetUtcNow();
        foreach (var fix in await db.VulnFixes.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct))
        {
            var expired = now - fix.CreatedUtc > FixAge;
            if (!expired && !tracker.IsConnected(fix.AgentId)) continue;
            // Erst streichen, dann starten: Lieber einmal zu wenig als zweimal installieren.
            if (await db.VulnFixes.Where(f => f.Id == fix.Id).ExecuteDeleteAsync(ct) == 0 || await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == fix.AgentId, ct) is not { } agent) continue;
            var args = JsonSerializer.Deserialize<Dictionary<string, string>>(fix.ArgsJson) ?? [];
            var result = expired ? new AgentActionResult(false, "Das Gerät war zwei Wochen lang offline.") : await actions.RunAsync(fix.AgentId, AgentActions.UpdateAction, args, fix.RequestedBy, ct);
            await audit.WriteAsAsync(null, System, "vuln.fix", agent, $"{fix.Name}, vorgemerkt von {fix.RequestedBy}", ct, result.Failure());
            await scope.ServiceProvider.GetRequiredService<Packages.PackageService>().RecordAsync(db, audit, agent.Id, AgentActions.UpdateAction, args, fix.RequestedBy, result.JobId(), ct);
        }
    }
}
