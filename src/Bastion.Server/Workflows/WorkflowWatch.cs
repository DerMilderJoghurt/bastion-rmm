using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Etwas ist passiert, worauf ein Workflow hören kann.</summary>
/// <param name="Key">Eindeutig je Ereignis, damit keins zweimal zählt.</param>
/// <param name="Marks">Wonach die Felder des Auslösers filtern, zum Beispiel „op“ oder „level“.</param>
/// <param name="Values">Platzhalter für die Schritte.</param>
public sealed record WorkflowEvent(string Kind, Guid Device, DateTimeOffset At, string Key, string Reason, IReadOnlyDictionary<string, string> Marks, IReadOnlyDictionary<string, string> Values, IReadOnlyList<string>? Alarms = null, string? Group = null);

/// <summary>Findet heraus, was seit dem letzten Mal passiert ist: Bastion vergleicht dafür den Stand der Datenbank, so bleibt der übrige Code unberührt und nichts geht bei einem Neustart verloren.</summary>
public sealed class WorkflowWatch(IServiceScopeFactory scopes, WorkflowEngine engine, WorkflowSettings settings, WorkflowButtons buttons, AgentConnectionTracker tracker, RebootRules reboots, TimeProvider time, ILogger<WorkflowWatch> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    /// <summary>Nach einem Neustart von Bastion verbinden sich erst alle Geräte wieder.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMinutes(4), Overlap = TimeSpan.FromMinutes(1), Gone = TimeSpan.FromMinutes(2);
    private const int MaxEvents = 5000;
    private readonly DateTimeOffset _start = time.GetUtcNow();

    /// <summary>Auslöser, die sich aus gespeicherten Ereignissen ergeben. Nur für sie gibt es die Rückschau.</summary>
    public static readonly string[] Recorded = [WorkflowCatalog.Alarm, WorkflowCatalog.AlarmEnd, WorkflowCatalog.Check, WorkflowCatalog.Job, WorkflowCatalog.Field, WorkflowCatalog.Inventory, WorkflowCatalog.Admin, WorkflowCatalog.Vuln, WorkflowCatalog.UpdateFail, WorkflowCatalog.New];
    private static readonly string[] Cursors = [WorkflowCatalog.Alarm, WorkflowCatalog.AlarmEnd, WorkflowCatalog.Check, WorkflowCatalog.Job, WorkflowCatalog.Field, WorkflowCatalog.Inventory, WorkflowCatalog.Admin, WorkflowCatalog.Vuln, WorkflowCatalog.UpdateFail, WorkflowCatalog.Found];
    private static readonly string[] Snapshots = [WorkflowCatalog.New, WorkflowCatalog.Online, WorkflowCatalog.Offline, WorkflowCatalog.Tag, WorkflowCatalog.Role, WorkflowCatalog.Login, WorkflowCatalog.Restart, WorkflowCatalog.Maintenance];

    /// <summary>Was die Zeile „cursor“ behält.</summary>
    private sealed record Cursor(DateTimeOffset At, Dictionary<string, DateTimeOffset> Seen);
    /// <summary>Ein Ereignis, das erst zählt, wenn es nach einer Weile noch so ist.</summary>
    private sealed record Late(Guid Workflow, string Trigger, DateTimeOffset Due, WorkflowEvent Event);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), time, ct);
            using var timer = new PeriodicTimer(Every, time);
            do
            {
                try { if (settings.Stopped is null) await PassAsync(ct); await DigestAsync(ct); await buttons.RefreshAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Workflows: Auslöser nicht geprüft"); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    internal async Task PassAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        Texts.Current = Texts.Plain;
        var now = time.GetUtcNow();
        var all = (await db.Workflows.Where(w => w.Enabled && w.Kind == WorkflowEntity.Whole).ToListAsync(ct)).Select(w => (Entity: w, Definition: WorkflowDefinition.Parse(w.DefinitionJson))).ToList();
        var marks = await db.WorkflowMarks.ToDictionaryAsync(m => m.Key, ct);
        var used = all.SelectMany(w => w.Definition.Triggers).Select(t => t.Kind).ToHashSet();

        T? Read<T>(string key) where T : class { try { return marks.TryGetValue(key, out var m) ? JsonSerializer.Deserialize<T>(m.Json) : null; } catch (JsonException) { return null; } }
        void Write(string key, object value)
        {
            var json = JsonSerializer.Serialize(value);
            if (!marks.TryGetValue(key, out var m)) { m = new() { Key = key }; marks[key] = m; db.WorkflowMarks.Add(m); }
            if (m.Json != json) m.Json = json;
        }

        List<WorkflowEvent> events = [];
        HashSet<string> keep = [];
        foreach (var kind in Cursors.Where(used.Contains))
        {
            keep.Add(kind);
            if (Read<Cursor>(kind) is not { } cursor) { Write(kind, new Cursor(now, [])); continue; }
            var found = (await RecordedAsync(db, kind, cursor.At - Overlap, now, ct)).Where(e => !cursor.Seen.ContainsKey(e.Key) && e.At > cursor.At - Overlap).ToList();
            events.AddRange(found);
            var seen = cursor.Seen.Where(s => s.Value > now - 5 * Overlap).ToDictionary();
            foreach (var e in found) seen[e.Key] = now;
            Write(kind, new Cursor(now, seen));
        }
        foreach (var kind in Snapshots.Where(used.Contains))
        {
            // Online und offline teilen sich einen Stand.
            var key = kind == WorkflowCatalog.Online ? WorkflowCatalog.Offline : kind;
            if (!keep.Add(key)) continue;
            if (key == WorkflowCatalog.Offline && now - _start < Settle) continue;
            if (await SnapshotAsync(db, key, now, ct) is not { } state) continue;
            if (Read<Dictionary<Guid, string>>(key) is { } before) events.AddRange(await CompareAsync(db, key, before, state, now, ct));
            Write(key, state);
        }

        // ---- Verteilen ----
        var late = (Read<List<Late>>("late") ?? []).Where(l => all.Exists(w => w.Entity.Id == l.Workflow && w.Definition.Triggers.Exists(t => t.Id == l.Trigger))).ToList();
        Dictionary<WorkflowEntity, List<WorkflowTarget>> targets = [];
        Dictionary<Guid, WorkflowTogether> pairs = [];
        void Give(WorkflowEntity w, WorkflowDefinition d, WorkflowTrigger t, WorkflowEvent e)
        {
            if (WorkflowTogether.Counts(d, t))
            {
                if (!pairs.TryGetValue(w.Id, out var pair)) pairs[w.Id] = pair = Read<WorkflowTogether>($"together:{w.Id:N}") ?? new();
                if (pair.Add(d, t, e, now) is not { } whole) return;
                e = whole;
            }
            Start(w, e);
        }
        void Start(WorkflowEntity w, WorkflowEvent e) => (targets.TryGetValue(w, out var list) ? list : targets[w] = []).Add(new(e.Device, e.Kind, e.Reason, e.Values, e.Alarms, e.Group, engine.ChainOf(e.Device, e.Kind)));
        foreach (var (w, d) in all)
            foreach (var t in d.Triggers)
                foreach (var e in events.Where(e => e.Kind == t.Kind && Fits(t, e)))
                    if (int.TryParse(t.With.GetValueOrDefault("delay"), out var minutes) && minutes > 0) late.Add(new(w.Id, t.Id, now.AddMinutes(minutes), e));
                    else Give(w, d, t, e);
        foreach (var l in late.Where(l => l.Due <= now).ToList())
        {
            late.Remove(l);
            var (w, d) = all.First(x => x.Entity.Id == l.Workflow);
            if (await StillAsync(db, l.Event, ct)) Give(w, d, d.Triggers.First(t => t.Id == l.Trigger), l.Event);
        }
        if (late.Count > 0 || marks.ContainsKey("late")) { keep.Add("late"); Write("late", late.TakeLast(MaxEvents)); }

        foreach (var (w, d) in all)
        {
            foreach (var t in d.Triggers.Where(t => t.Kind is WorkflowCatalog.Unseen or WorkflowCatalog.Date))
            {
                var key = $"{t.Kind}:{w.Id:N}:{t.Id}:{string.Join('|', t.With.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Value))}";
                if (key.Length > 200) key = key[..200];
                keep.Add(key);
                var hits = t.Kind == WorkflowCatalog.Unseen ? await UnseenAsync(db, t, now, ct) : await DatesAsync(db, t, ct);
                if (Read<HashSet<string>>(key) is { } known) foreach (var e in hits.Where(e => !known.Contains(e.Key))) Give(w, d, t, e);
                Write(key, hits.Select(e => e.Key).Order(StringComparer.Ordinal));
            }
            if (d.Triggers.FindAll(t => t.Kind == WorkflowCatalog.Schedule) is { Count: > 0 } plans)
            {
                var key = $"schedule:{w.Id:N}";
                keep.Add(key);
                Write(key, await ScheduleAsync(db, w, plans, Read<Dictionary<string, DateTimeOffset>>(key), now, x => (targets.TryGetValue(w, out var list) ? list : targets[w] = []).Add(x), ct));
            }
            else w.NextUtc = null;
            if (d.Together > 0 && $"together:{w.Id:N}" is var both && (pairs.ContainsKey(w.Id) || marks.ContainsKey(both)))
            {
                var pair = pairs.GetValueOrDefault(w.Id) ?? Read<WorkflowTogether>(both) ?? new();
                pair.Trim(d, now);
                if (pair.Open.Count > 0) { keep.Add(both); Write(both, pair); }
            }
        }

        var started = false;
        foreach (var (w, list) in targets) started |= await StartAsync(db, w, list, now, ct);
        // Was niemand mehr braucht, fängt beim nächsten Mal von vorn an.
        foreach (var (key, mark) in marks) if (!keep.Contains(key)) db.WorkflowMarks.Remove(mark);
        await db.SaveChangesAsync(ct);
        if (started) engine.Signal();
    }

    /// <summary>Prüft Rechte, Pausen, Schleifen und die Obergrenze und legt die Läufe an.</summary>
    private async Task<bool> StartAsync(BastionDbContext db, WorkflowEntity w, List<WorkflowTarget> targets, DateTimeOffset now, CancellationToken ct)
    {
        if (w.OwnerId is not { } owner) return false;
        var d = WorkflowDefinition.Parse(w.DefinitionJson);
        var timed = targets.TrueForAll(t => t.Trigger == WorkflowCatalog.Schedule);
        var access = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, owner, ct));
        var ids = targets.Select(t => t.Device).OfType<Guid>().Distinct().ToList();
        var devices = await WorkflowDevice.LoadAsync(db, ids, ct);
        var recent = d.PauseMinutes == 0 || timed ? [] : (await db.WorkflowRuns.Where(r => r.WorkflowId == w.Id && r.DeviceId != null && ids.Contains(r.DeviceId.Value) && r.State != WorkflowRunEntity.Nothing && r.StartedUtc > now.AddMinutes(-d.PauseMinutes)).Select(r => r.DeviceId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        List<WorkflowTarget> list = [], loops = [];
        foreach (var t in targets.DistinctBy(t => t.Device ?? Guid.Empty))
        {
            // Nur Geräte von Kunden, die der Besitzer sehen darf.
            if (t.Device is { } id && (devices.GetValueOrDefault(id) is not { } device || !device.Seen(access) || recent.Contains(id))) continue;
            if (t.Chain is { Count: > 0 } chain && (chain.Contains(w.Id) || chain.Count >= WorkflowEngine.MaxChain)) loops.Add(t); else list.Add(t);
        }
        var before = db.ChangeTracker.Entries<WorkflowRunEntity>().Count();
        var full = await db.WorkflowRuns.CountAsync(r => r.WorkflowId == w.Id && r.State == WorkflowRunEntity.Nothing && r.StartedUtc > now.AddDays(-1), ct) >= 200;
        var runs = await engine.AddAsync(db, w, list, "", !timed && !full, ct);
        var open = runs.Where(r => r.FinishedUtc is null && r.DeviceId is not null).ToList();
        // Viele kleine Schübe zählen zusammen, sonst greift die Grenze bei einem Ausfall nicht.
        var lately = timed ? 0 : await db.WorkflowRuns.CountAsync(r => r.WorkflowId == w.Id && r.ParentId == null && r.By == "" && r.DeviceId != null && r.State != WorkflowRunEntity.Nothing && r.StartedUtc > now.AddMinutes(-5), ct);
        if (open.Count + lately > d.MaxDevices && open.Count > 0)
        {
            db.WorkflowRuns.RemoveRange(open);
            foreach (var r in open) db.Entry(r).State = EntityState.Detached;
            var first = open[0];
            if (!await db.WorkflowRuns.AnyAsync(r => r.WorkflowId == w.Id && r.DeviceId == null && r.State == WorkflowRunEntity.Failed && r.StartedUtc > now.AddMinutes(-30), ct))
                // Als Lauf ohne Plan: Der Ablauf meldet ihn wie jeden anderen Fehler.
                db.WorkflowRuns.Add(new() { Id = Guid.NewGuid(), WorkflowId = w.Id, Name = w.Name, Number = w.Number, OwnerId = w.OwnerId, Trigger = first.Trigger, Reason = first.Reason, BatchId = Guid.NewGuid(), StartedUtc = now, PlanJson = JsonSerializer.Serialize(new[] { new PlanItem(PlanItem.Do, "1", new WorkflowStep { Kind = WorkflowCatalog.End, With = new() { ["as"] = "failed", ["message"] = $"Nichts ausgeführt: {open.Count + lately} Geräte in kurzer Zeit, erlaubt sind {d.MaxDevices}. Erhöhe die Grenze, wenn das so gewollt ist." } }) }, WorkflowDefinition.Options) });
            return true;
        }
        foreach (var t in loops)
            if (t.Device is { } id && !await db.WorkflowRuns.AnyAsync(r => r.WorkflowId == w.Id && r.DeviceId == id && r.State == WorkflowRunEntity.Nothing && r.StartedUtc > now.AddMinutes(-15), ct))
                db.WorkflowRuns.Add(new() { Id = Guid.NewGuid(), WorkflowId = w.Id, Name = w.Name, Number = w.Number, OwnerId = w.OwnerId, DeviceId = id, Cloud = devices[id].Cloud, Device = devices[id].Name, Place = devices[id].Place, CustomerId = devices[id].CustomerId, Trigger = t.Trigger, Reason = t.Reason, BatchId = Guid.NewGuid(), StartedUtc = now, FinishedUtc = now, State = WorkflowRunEntity.Nothing, Message = "Nicht gestartet, denn der Workflow hat das selbst ausgelöst (Schutz vor Endlosschleifen)." });
        return runs.Count > 0;
    }

    /// <param name="known">Nächster Termin je Zeitplan, null = der Workflow ist gerade erst eingeschaltet.</param>
    private static async Task<Dictionary<string, DateTimeOffset>> ScheduleAsync(BastionDbContext db, WorkflowEntity w, List<WorkflowTrigger> triggers, Dictionary<string, DateTimeOffset>? known, DateTimeOffset now, Action<WorkflowTarget> give, CancellationToken ct)
    {
        Dictionary<string, DateTimeOffset> times = [];
        foreach (var t in triggers)
        {
            if (WorkflowSchedule.Parse(t.With.GetValueOrDefault("plan")) is not { Problem: null } plan) continue;
            var key = $"{t.Id} {plan.Json()}";
            var due = known?.TryGetValue(key, out var at) == true ? at : (DateTimeOffset?)null;
            if ((due is { } still && still > now ? due : plan.Next(now, TimeZoneInfo.Local)) is { } next) times[key] = next;
            // War Bastion länger aus, fällt der Termin aus.
            if (due is not { } was || was > now || now - was > TimeSpan.FromHours(1)) continue;
            if (t.With.GetValueOrDefault("for") == "none") { give(new(null, WorkflowCatalog.Schedule, plan.Text)); continue; }
            foreach (var id in await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => a.Id).ToListAsync(ct)) give(new(id, WorkflowCatalog.Schedule, plan.Text));
        }
        w.NextUtc = times.Count == 0 ? null : times.Values.Min();
        return times;
    }

    // ---- Passt das Ereignis zum Auslöser? ----

    public static bool Fits(WorkflowTrigger t, WorkflowEvent e)
    {
        string W(string key) => t.With.GetValueOrDefault(key) ?? "";
        string M(string key) => e.Marks.GetValueOrDefault(key) ?? "";
        bool Like() => W("name").Length == 0 || M("name").Contains(W("name"), StringComparison.OrdinalIgnoreCase);
        bool Is(string key) => W(key) is "" or "any" || W(key).Equals(M(key), StringComparison.OrdinalIgnoreCase);
        if (t.Kind is WorkflowCatalog.Alarm or WorkflowCatalog.AlarmEnd or WorkflowCatalog.Check && W(WorkflowCatalog.Source) != "any" && (W(WorkflowCatalog.Source) == WorkflowCatalog.Cloud) != (M(WorkflowCatalog.Source) == WorkflowCatalog.Cloud)) return false;
        return t.Kind switch
        {
            WorkflowCatalog.Alarm => (W("level") != "critical" || M("level") == "critical") && Like(), WorkflowCatalog.Check => Is("to") && Like(),
            WorkflowCatalog.Job => Is("job") && Is("result"), WorkflowCatalog.Tag => Is("tag") && Is("op"), WorkflowCatalog.Field => Is("field") && (W("value").Length == 0 || W("value").Equals(M("value"), StringComparison.OrdinalIgnoreCase)),
            WorkflowCatalog.Inventory => Is("area") && Is("op") && Like(), WorkflowCatalog.Role or WorkflowCatalog.Maintenance => Is("op") && Like(),
            WorkflowCatalog.Offline => W("ignore") == "false" || M("planned") != "true",
            WorkflowCatalog.Vuln => short.TryParse(M("level"), out var level) && level >= (short.TryParse(W("level"), out var least) ? least : (short)4) && (W("exploited") != "true" || M("exploited") == "true"),
            _ => Like(),
        };
    }

    // ---- Gespeicherte Ereignisse ----

    private static Dictionary<string, string> Of(params (string, string?)[] values) => values.Where(v => v.Item2 is not null).ToDictionary(v => v.Item1, v => v.Item2!);

    /// <summary>Alles, was zwischen zwei Zeitpunkten passiert ist. Auslöser und Rückschau lesen dasselbe.</summary>
    public static async Task<List<WorkflowEvent>> RecordedAsync(BastionDbContext db, string kind, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        static string Level(int status) => status >= 2 ? "Kritisch" : status == 1 ? "Warnung" : "OK";
        switch (kind)
        {
            case WorkflowCatalog.Alarm:
            case WorkflowCatalog.AlarmEnd:
            {
                var end = kind == WorkflowCatalog.AlarmEnd;
                var rows = await db.CheckAlarms.AsNoTracking().Where(a => a.CheckId != null && (end ? a.EndedUtc > from && a.EndedUtc <= to : a.StartedUtc > from && a.StartedUtc <= to)).OrderByDescending(a => a.Id).Take(MaxEvents)
                    .Join(db.Checks, a => a.CheckId, c => c.Id, (a, c) => new { a.Id, a.CheckId, a.DeviceId, a.Status, At = end ? a.EndedUtc!.Value : a.StartedUtc, c.Name, Cloud = c.M365TenantId != null }).ToListAsync(ct);
                var ids = rows.Select(r => r.CheckId).Distinct().ToList();
                var said = rows.Count == 0 ? [] : await db.CheckStates.AsNoTracking().Where(s => ids.Contains(s.CheckId)).Select(s => new { s.CheckId, s.DeviceId, s.Message }).ToDictionaryAsync(s => (s.CheckId, s.DeviceId), s => s.Message, ct);
                return [.. rows.Select(r => new WorkflowEvent(kind, r.DeviceId, r.At, $"{kind}:{r.Id}", end ? $"Alarm geschlossen: {r.Name}" : $"Alarm: {r.Name} ({Level(r.Status)})", Of(("level", r.Status >= 2 ? "critical" : "warning"), ("name", r.Name), (WorkflowCatalog.Source, r.Cloud ? WorkflowCatalog.Cloud : null)),
                    Of(("Check", r.Name), ("Meldung", said.GetValueOrDefault((r.CheckId!.Value, r.DeviceId)) ?? ""), ("Status", Level(r.Status))), [$"{r.CheckId}:{r.DeviceId}"]))];
            }
            case WorkflowCatalog.Check:
            {
                // Für die Rückschau reicht der heutige Stand, der Verlauf jedes einzelnen Checks wäre zu groß.
                var rows = await db.CheckStates.AsNoTracking().Where(s => s.SinceUtc > from && s.SinceUtc <= to).OrderByDescending(s => s.SinceUtc).Take(MaxEvents).Join(db.Checks, s => s.CheckId, c => c.Id, (s, c) => new { s.CheckId, s.DeviceId, s.Status, s.Message, s.SinceUtc, c.Name, Cloud = c.M365TenantId != null }).ToListAsync(ct);
                return [.. rows.Select(r => new WorkflowEvent(kind, r.DeviceId, r.SinceUtc, $"{r.CheckId:N}{r.DeviceId:N}{r.SinceUtc.UtcTicks}", $"{r.Name}: {Level(r.Status)}", Of(("to", Math.Min((int)r.Status, 2).ToString(CultureInfo.InvariantCulture)), ("name", r.Name), (WorkflowCatalog.Source, r.Cloud ? WorkflowCatalog.Cloud : null)), Of(("Check", r.Name), ("Meldung", r.Message), ("Status", Level(r.Status))), [$"{r.CheckId}:{r.DeviceId}"]))];
            }
            case WorkflowCatalog.Job:
            {
                var rows = await db.JobRuns.AsNoTracking().Where(r => r.FinishedUtc > from && r.FinishedUtc <= to && (r.State == JobRunEntity.Ok || r.State == JobRunEntity.Warning || r.State == JobRunEntity.Failed || r.State == JobRunEntity.Expired)).OrderByDescending(r => r.FinishedUtc).Take(MaxEvents)
                    .Select(r => new { r.Id, r.JobId, r.AgentId, r.State, r.Message, At = r.FinishedUtc!.Value, r.Job!.Name }).ToListAsync(ct);
                return [.. rows.Select(r => (Row: r, Ok: r.State is JobRunEntity.Ok or JobRunEntity.Warning)).Select(x => new WorkflowEvent(kind, x.Row.AgentId, x.Row.At, x.Row.Id.ToString("N"), $"Job „{x.Row.Name}“ {(x.Ok ? "erfolgreich" : "fehlgeschlagen")}", Of(("job", x.Row.JobId.ToString()), ("result", x.Ok ? "ok" : "failed")), Of(("Job", x.Row.Name), ("Name", x.Row.Name), ("Meldung", x.Row.Message))))];
            }
            case WorkflowCatalog.Field:
            {
                var rows = await db.CustomFieldChanges.AsNoTracking().Where(c => c.AtUtc > from && c.AtUtc <= to).OrderByDescending(c => c.Id).Take(MaxEvents).Join(db.CustomFields.Where(f => f.Type != "password"), c => c.FieldId, f => f.Id, (c, f) => new { c.Id, c.FieldId, c.TargetId, c.AtUtc, c.Before, c.After, f.Name }).ToListAsync(ct);
                var places = rows.Select(r => r.TargetId).Distinct().ToList();
                // Ein Wert am Kunden oder Standort gilt für alle Geräte dort.
                var devices = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && (places.Contains(a.Id) || places.Contains(a.SiteId!.Value) || places.Contains(a.Site!.CustomerId))).Select(a => new { a.Id, a.SiteId, Customer = (Guid?)a.Site!.CustomerId }).ToListAsync(ct);
                var other = await db.NetworkDevices.AsNoTracking().Where(d => places.Contains(d.Id)).Select(d => d.Id).ToListAsync(ct);
                return [.. rows.SelectMany(r => devices.Where(d => d.Id == r.TargetId || d.SiteId == r.TargetId || d.Customer == r.TargetId).Select(d => d.Id).Concat(other.Where(o => o == r.TargetId)).Select(device => new WorkflowEvent(kind, device, r.AtUtc, $"{r.Id}:{device:N}", $"{r.Name} = {(string.IsNullOrEmpty(r.After) ? "leer" : $"„{r.After}“")}", Of(("field", r.FieldId.ToString()), ("value", r.After ?? "")), Of(("Name", r.Name), ("Vorher", r.Before ?? ""), ("Nachher", r.After ?? "")))))];
            }
            case WorkflowCatalog.Inventory:
            case WorkflowCatalog.Admin:
            {
                var admin = kind == WorkflowCatalog.Admin;
                var rows = await db.DeviceChanges.AsNoTracking().Where(c => c.AtUtc > from && c.AtUtc <= to && (!admin || c.Area == "users" && c.After == "Administrator")).OrderByDescending(c => c.Id).Take(MaxEvents).ToListAsync(ct);
                return [.. rows.Select(c => new WorkflowEvent(kind, c.AgentId, c.AtUtc, c.Id.ToString(CultureInfo.InvariantCulture), admin ? $"Neuer Administrator: {c.Name}" : $"{c.Name}: {c.Kind switch { "add" => $"neu{(c.After is { Length: > 0 } v ? $" ({v})" : "")}", "remove" => "entfernt", _ => $"{c.Before} → {c.After}" }}",
                    Of(("area", c.Area), ("op", c.Kind), ("name", c.Name)), Of(("Name", c.Name), ("Vorher", c.Before ?? ""), ("Nachher", c.After ?? ""))))];
            }
            case WorkflowCatalog.Vuln:
            {
                var rows = await db.VulnFindings.AsNoTracking().Where(f => f.FirstSeenUtc > from && f.FirstSeenUtc <= to).Join(db.VulnPrograms.Where(p => p.IgnoredBy == null), f => f.ProgramId, p => p.Id, (f, p) => new { f.Cve, f.FirstSeenUtc, p.AgentId, p.Name, p.Group, p.Version })
                    .Join(db.VulnCves, x => x.Cve, c => c.Id, (x, c) => new { x.Cve, x.FirstSeenUtc, x.AgentId, x.Name, x.Group, x.Version, c.Severity, Exploited = db.VulnExploited.Any(e => e.Cve == c.Id) }).OrderByDescending(x => x.FirstSeenUtc).Take(MaxEvents * 4).ToListAsync(ct);
                // Je Gerät und Programm ein Ereignis, mit der schwersten Schwachstelle.
                return [.. rows.GroupBy(r => (r.AgentId, r.Group)).Select(g => (Group: g, Worst: g.MaxBy(x => (x.Exploited, x.Severity))!)).Select(x => new WorkflowEvent(kind, x.Worst.AgentId, x.Group.Max(y => y.FirstSeenUtc), $"{x.Worst.AgentId:N}{x.Worst.Group}{x.Worst.Cve}", $"{Vulnerabilities.CveId.Text(x.Worst.Cve)} in {x.Worst.Name}{(x.Group.Count() > 1 ? $" und {x.Group.Count() - 1} weitere" : "")}",
                    Of(("level", x.Group.Max(y => y.Severity).ToString(CultureInfo.InvariantCulture)), ("exploited", x.Group.Any(y => y.Exploited) ? "true" : "false"), ("name", x.Worst.Name)), Of(("Name", x.Worst.Name), ("CVE", Vulnerabilities.CveId.Text(x.Worst.Cve)), ("Vorher", x.Worst.Version)), Group: x.Worst.Group))];
            }
            case WorkflowCatalog.UpdateFail:
            {
                var rows = await db.InstallFailures.AsNoTracking().Where(f => f.AtUtc > from && f.AtUtc <= to).OrderByDescending(f => f.AtUtc).Take(MaxEvents).Select(f => new { f.Id, f.AgentId, f.AtUtc, f.Title, f.Cause, f.Message }).ToListAsync(ct);
                var items = await db.PatchRuns.AsNoTracking().Where(r => r.FinishedUtc > from && r.FinishedUtc <= to).SelectMany(r => r.Items.Where(i => i.State == "failed").Select(i => new { r.Id, r.AgentId, At = r.FinishedUtc!.Value, i.UpdateId, i.Title, i.Message })).Take(MaxEvents).ToListAsync(ct);
                return [.. rows.Select(f => new WorkflowEvent(kind, f.AgentId, f.AtUtc, f.Id.ToString("N"), $"Fehlgeschlagen: {f.Title}", Of(("name", f.Title)), Of(("Name", f.Title), ("Meldung", f.Cause.Length > 0 ? f.Cause : f.Message ?? "")))),
                    .. items.Select(i => new WorkflowEvent(kind, i.AgentId, i.At, $"{i.Id:N}{i.UpdateId}", $"Fehlgeschlagen: {i.Title}", Of(("name", i.Title)), Of(("Name", i.Title), ("Meldung", i.Message ?? ""))))];
            }
            case WorkflowCatalog.New:
                return [.. (await db.Agents.AsNoTracking().Where(a => a.CreatedUtc > from && a.CreatedUtc <= to && a.LastInventoryUtc != null && a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.CreatedUtc, a.Hostname }).ToListAsync(ct)).Select(a => new WorkflowEvent(kind, a.Id, a.CreatedUtc, a.Id.ToString("N"), "Neues Gerät", Of(("name", a.Hostname)), Of()))];
            case WorkflowCatalog.Found:
            {
                var rows = await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == Shared.Contracts.AgentActions.NetScan && s.AtUtc > from && s.AtUtc <= to).ToListAsync(ct);
                List<WorkflowEvent> list = [];
                foreach (var row in rows)
                {
                    StoredScan? stored;
                    try { stored = JsonSerializer.Deserialize<StoredScan>(row.DataJson); } catch (JsonException) { continue; }
                    foreach (var host in stored?.Scan.Hosts.Where(h => !h.Self && stored.New.Contains(NetworkScans.Key(h))) ?? [])
                    {
                        var vendor = MacVendors.Find(host.Mac) ?? "";
                        var name = host.Name is { Length: > 0 } n ? n : vendor.Length > 0 ? vendor : host.Ip;
                        list.Add(new(kind, row.AgentId, row.AtUtc, $"{row.AgentId:N}{NetworkScans.Key(host)}", $"Neu im Netz: {name} ({host.Ip})", Of(("name", $"{host.Name} {vendor} {host.Ip} {host.Mac}")), Of(("Name", name), ("Gefunden.IP", host.Ip), ("Gefunden.MAC", host.Mac ?? ""), ("Gefunden.Hersteller", vendor))));
                    }
                }
                return list;
            }
            default: return [];
        }
    }

    // ---- Stand vergleichen ----

    /// <returns>Je Gerät ein Text. null = gerade nicht feststellbar.</returns>
    private async Task<Dictionary<Guid, string>?> SnapshotAsync(BastionDbContext db, string kind, DateTimeOffset now, CancellationToken ct)
    {
        var agents = db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null);
        switch (kind)
        {
            case WorkflowCatalog.New: return await agents.Where(a => a.LastInventoryUtc != null).ToDictionaryAsync(a => a.Id, _ => "", ct);
            case WorkflowCatalog.Offline:
            {
                var own = await agents.Where(a => a.LastSeenUtc != null).Select(a => new { a.Id, a.LastSeenUtc }).ToListAsync(ct);
                var net = await db.NetworkDevices.AsNoTracking().Where(d => d.Online != null).Select(d => new { d.Id, d.Online }).ToListAsync(ct);
                // Kurze Unterbrechungen wie beim Update des Agents zählen nicht.
                return own.Select(a => (a.Id, On: tracker.IsConnected(a.Id) ? "1" : a.LastSeenUtc < now - Gone ? "0" : "")).Where(x => x.On.Length > 0).Concat(net.Select(d => (d.Id, On: d.Online == true ? "1" : "0"))).ToDictionary(x => x.Id, x => x.On);
            }
            case WorkflowCatalog.Tag:
            {
                var rows = await agents.Select(a => new { a.Id, a.Tags, Site = a.Site!.InheritedTags, Customer = a.Site.Customer!.InheritedTags }).ToListAsync(ct);
                var net = await db.NetworkDevices.AsNoTracking().Select(d => new { d.Id, d.Tags, Site = d.Site!.InheritedTags, Customer = d.Customer!.InheritedTags }).ToListAsync(ct);
                return rows.Concat(net).ToDictionary(a => a.Id, a => string.Join('\n', TagInheritance.Join(a.Tags, a.Site, a.Customer).Order(StringComparer.OrdinalIgnoreCase)));
            }
            case WorkflowCatalog.Role: return (await agents.Where(a => a.RolesJson != null).Select(a => new { a.Id, a.RolesJson }).ToListAsync(ct)).ToDictionary(a => a.Id, a => string.Join('\n', RolesOf(a.RolesJson)));
            case WorkflowCatalog.Login: return (await agents.Where(a => a.SessionsJson != null).Select(a => new { a.Id, a.SessionsJson }).ToListAsync(ct)).ToDictionary(a => a.Id, a => string.Join('\n', (DeviceSessions.Parse(a.SessionsJson)?.Users ?? []).Select(u => u.User).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)));
            case WorkflowCatalog.Restart: return (await agents.Where(a => a.HealthJson != null).Select(a => new { a.Id, a.HealthJson }).ToListAsync(ct)).ToDictionary(a => a.Id, a => reboots.Pending(HealthStore.Parse(a.HealthJson)) == true ? "1" : "0");
            case WorkflowCatalog.Maintenance:
            {
                var sites = await Maintenance.SitesAsync(db, now, ct);
                var own = await agents.Select(a => new { a.Id, a.SiteId, a.MaintenanceUntilUtc }).ToListAsync(ct);
                var net = await db.NetworkDevices.AsNoTracking().Select(d => new { d.Id, d.SiteId, d.MaintenanceUntilUtc }).ToListAsync(ct);
                return own.Concat(net).ToDictionary(a => a.Id, a => a.MaintenanceUntilUtc > now || a.SiteId is { } s && sites.Contains(s) ? "1" : "0");
            }
            default: return null;
        }
    }

    private static IEnumerable<string> RolesOf(string? json) => AssignmentLoader.ParseRoles(json).Order(StringComparer.OrdinalIgnoreCase);

    private static async Task<List<WorkflowEvent>> CompareAsync(BastionDbContext db, string kind, Dictionary<Guid, string> before, Dictionary<Guid, string> after, DateTimeOffset now, CancellationToken ct)
    {
        List<WorkflowEvent> list = [];
        string Key(Guid id, string what) => $"{kind}:{id:N}:{what}:{now.UtcTicks}";
        if (kind == WorkflowCatalog.New) return [.. after.Keys.Where(id => !before.ContainsKey(id)).Select(id => new WorkflowEvent(kind, id, now, Key(id, ""), "Neues Gerät", Of(), Of()))];
        foreach (var (id, value) in after)
        {
            // Ein Gerät, das vorher nicht dabei war, ist neu und hat nichts geändert.
            if (!before.TryGetValue(id, out var old) || old == value) continue;
            if (kind == WorkflowCatalog.Offline)
            {
                var on = value == "1";
                var planned = !on && await db.Agents.AnyAsync(a => a.Id == id && (a.ShutdownKind != null || a.MaintenanceUntilUtc > now || a.Site!.MaintenanceUntilUtc > now || a.Site.Customer!.MaintenanceUntilUtc > now), ct);
                list.Add(new(on ? WorkflowCatalog.Online : WorkflowCatalog.Offline, id, now, Key(id, value), on ? "Wieder online" : "Offline", Of(("planned", planned ? "true" : "false")), Of()));
            }
            else if (kind == WorkflowCatalog.Restart) { if (value == "1") list.Add(new(kind, id, now, Key(id, ""), "Neustart nötig", Of(), Of())); }
            else if (kind == WorkflowCatalog.Maintenance) list.Add(new(kind, id, now, Key(id, value), value == "1" ? "Wartung beginnt" : "Wartung endet", Of(("op", value == "1" ? "start" : "end")), Of()));
            else
            {
                var (was, now2) = (old.Split('\n', StringSplitOptions.RemoveEmptyEntries), value.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                foreach (var name in now2.Except(was, StringComparer.OrdinalIgnoreCase))
                    list.Add(new(kind, id, now, Key(id, "+" + name), kind switch { WorkflowCatalog.Tag => $"Tag „{name}“ gesetzt", WorkflowCatalog.Role => $"Neue Rolle: {name}", _ => $"{name} hat sich angemeldet" }, Of(("op", "add"), ("tag", name), ("name", name)), Of(("Name", name))));
                if (kind != WorkflowCatalog.Login)
                    foreach (var name in was.Except(now2, StringComparer.OrdinalIgnoreCase))
                        list.Add(new(kind, id, now, Key(id, "-" + name), kind == WorkflowCatalog.Tag ? $"Tag „{name}“ entfernt" : $"Rolle entfernt: {name}", Of(("op", "remove"), ("tag", name), ("name", name)), Of(("Name", name))));
            }
        }
        return list;
    }

    /// <summary>Ist es nach der Wartezeit noch so?</summary>
    private async Task<bool> StillAsync(BastionDbContext db, WorkflowEvent e, CancellationToken ct) => e.Kind switch
    {
        WorkflowCatalog.Offline => !tracker.IsConnected(e.Device) && !await db.NetworkDevices.AnyAsync(d => d.Id == e.Device && d.Online == true, ct),
        WorkflowCatalog.Online => tracker.IsConnected(e.Device) || await db.NetworkDevices.AnyAsync(d => d.Id == e.Device && d.Online == true, ct),
        WorkflowCatalog.Alarm => long.TryParse(e.Key.Split(':')[^1], out var id) && await db.CheckAlarms.AnyAsync(a => a.Id == id && a.EndedUtc == null, ct),
        WorkflowCatalog.Restart => reboots.Pending(HealthStore.Parse(await db.Agents.AsNoTracking().Where(a => a.Id == e.Device).Select(a => a.HealthJson).FirstOrDefaultAsync(ct))) == true,
        _ => true,
    };

    private async Task<List<WorkflowEvent>> UnseenAsync(BastionDbContext db, WorkflowTrigger t, DateTimeOffset now, CancellationToken ct)
    {
        var days = int.TryParse(t.With.GetValueOrDefault("days"), out var n) ? Math.Max(1, n) : 30;
        var limit = now.AddDays(-days);
        return [.. (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.LastSeenUtc != null && a.LastSeenUtc < limit).Select(a => a.Id).ToListAsync(ct)).Where(id => !tracker.IsConnected(id)).Select(id => new WorkflowEvent(t.Kind, id, now, id.ToString("N"), $"Seit {days} Tagen nicht gesehen", Of(), Of()))];
    }

    private async Task<List<WorkflowEvent>> DatesAsync(BastionDbContext db, WorkflowTrigger t, CancellationToken ct)
    {
        if (!Guid.TryParse(t.With.GetValueOrDefault("field"), out var id) || await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct) is not { } field) return [];
        var (days, today) = (int.TryParse(t.With.GetValueOrDefault("days"), out var n) ? n : 14, DateOnly.FromDateTime(time.GetLocalNow().Date));
        var values = await db.CustomFieldValues.AsNoTracking().Where(v => v.FieldId == id).Select(v => new { v.TargetId, v.Value }).ToListAsync(ct);
        List<WorkflowEvent> list = [];
        foreach (var v in values)
        {
            if (!DateOnly.TryParse(v.Value, CultureInfo.InvariantCulture, out var date) || today < date.AddDays(-days) || today > date.AddDays(1)) continue;
            var devices = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && (a.Id == v.TargetId || a.SiteId == v.TargetId || a.Site!.CustomerId == v.TargetId)).Select(a => a.Id).ToListAsync(ct);
            devices.AddRange(await db.NetworkDevices.AsNoTracking().Where(d => d.Id == v.TargetId).Select(d => d.Id).ToListAsync(ct));
            var text = date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            list.AddRange(devices.Select(d => new WorkflowEvent(t.Kind, d, DateTimeOffset.UtcNow, $"{d:N}{date:yyyyMMdd}", $"{field.Name}: {text}", Of(), Of(("Name", field.Name), ("Nachher", text)))));
        }
        return list;
    }

    // ---- Sammelmeldungen ----

    private async Task DigestAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var (db, now) = (scope.ServiceProvider.GetRequiredService<BastionDbContext>(), time.GetUtcNow());
        if (!await db.WorkflowDigests.AnyAsync(d => d.DueUtc <= now, ct)) return;
        Texts.Current = Texts.Plain;
        var steps = scope.ServiceProvider.GetRequiredService<WorkflowSteps>();
        foreach (var group in (await db.WorkflowDigests.Where(d => d.DueUtc <= now).OrderBy(d => d.AtUtc).ToListAsync(ct)).GroupBy(d => d.To))
        {
            var rows = group.ToList();
            var text = string.Join("\n", rows.GroupBy(r => r.Name).Select(g => $"{g.Key}\n{string.Join("\n", g.Take(30).Select(r => $"• {TimeZoneInfo.ConvertTime(r.AtUtc, TimeZoneInfo.Local):HH:mm} {r.Text}"))}{(g.Count() > 30 ? $"\n… und {g.Count() - 30} weitere" : "")}"));
            db.WorkflowDigests.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            if (await steps.SendAsync(db, group.Key, rows.Count == 1 ? "1 Meldung aus Workflows" : $"{rows.Count} Meldungen aus Workflows", text, "/workflows?tab=runs", null, ct) is { } problem) logger.LogWarning("Sammelmeldung nicht geschickt: {Problem}", problem);
        }
    }
}
