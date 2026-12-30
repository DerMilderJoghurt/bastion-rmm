using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Patching;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Packages;

/// <summary>
/// Programmpakete im Patchmanagement (ab 0.99.0): verteilt sie nach Zeitplan, schickt Aufträge aus Katalog und Kiosk an die Geräte und führt die History.
/// Durchgänge und Aufträge stehen in der Datenbank, deshalb geht es nach einem Neustart des Servers weiter.
/// </summary>
public sealed class PackageService(IServiceScopeFactory scopes, ScheduleZones zones, AgentConnectionTracker tracker, AgentActionService actions, InstallQueues installs, PatchGuard guard, ExtensionCatalog extensions, OwnPackages.OwnOrders own, TimeProvider time, ILogger<PackageService> logger)
{
    /// <summary>Gleichzeitig angesprochene Geräte.</summary>
    private const int AtOnce = 16;
    /// <summary>So viele Aufträge liegen höchstens gleichzeitig in der Warteschlange eines Geräts, sie fasst hundert.</summary>
    internal const int MaxAtDevice = 20;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(30), Retry = TimeSpan.FromMinutes(1), ScanAge = TimeSpan.FromMinutes(10), ScanWait = TimeSpan.FromMinutes(20), JobLimit = TimeSpan.FromHours(6), JobMax = TimeSpan.FromHours(24);

    private readonly SemaphoreSlim _gate = new(1, 1), _syncing = new(1, 1), _places = new(AtOnce, AtOnce);
    private readonly DateTimeOffset _started = time.GetUtcNow();
    /// <summary>Geräte, an denen gerade ein Auftrag hängt.</summary>
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();
    /// <summary>Wann ein Gerät zuletzt mit der Suche fertig war und wann Bastion es zuletzt vergeblich versucht hat.</summary>
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _scanned = new(), _tried = new();
    private readonly ConcurrentDictionary<Guid, string> _names = new();
    /// <summary>Ergebnisse, die schneller da waren als die Nummer des Auftrags.</summary>
    private readonly ConcurrentDictionary<string, (JobResultDto Result, DateTimeOffset At)> _early = new();
    private readonly ConcurrentDictionary<string, (InstallReportDto Report, DateTimeOffset At)> _earlyReports = new();
    private volatile PackageBook _book = new();

    public PackageBook Book => _book;
    /// <summary>Wird nach einer Auswertung aufgerufen, damit die Agents erfahren, ob es bei ihnen einen Kiosk gibt.</summary>
    internal Func<BastionDbContext, CancellationToken, Task>? Synced { get; set; }

    private void Say(Guid agent, string text) => logger.LogInformation("Programmpakete, {Device}: {Text}", _names.TryGetValue(agent, out var name) ? name : agent.ToString(), text.ReplaceLineEndings(" "));
    private static string At(DateTimeOffset at) => at.ToLocalTime().ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);
    private static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];

    // ---------- Stand ----------

    public async Task<List<PackageDevice>> DevicesAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
        => [.. (await agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null)
                .Select(a => new { a.Id, a.Hostname, a.OsPlatform, a.OsDescription, a.DeviceType, a.DeviceTypeOverride, a.SiteId, Customer = (Guid?)a.Site!.CustomerId, CustomerName = a.Site.Customer!.Name, a.TimeZone, a.AgentVersion, a.LastSeenUtc, a.StartedUtc, a.CreatedUtc }).ToListAsync(ct))
            .Select(a => new PackageDevice(a.Id, a.Hostname, a.OsPlatform ?? "", AgentEntity.TypeOf(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride) ?? "–", a.OsDescription, a.SiteId, a.Customer, a.CustomerName ?? "", zones.For(a.Id, a.SiteId, null, a.Customer, null, a.TimeZone).Zone, a.AgentVersion, a.LastSeenUtc, a.StartedUtc, a.CreatedUtc))];

    /// <summary>Liest Konfigurationen und Ausnahmen neu und wertet aus, für wen sie gelten.</summary>
    public async Task SyncAsync(BastionDbContext db, CancellationToken ct)
    {
        await _syncing.WaitAsync(ct);
        try
        {
            await own.LoadAsync(db, ct);
            var configs = await db.PackageConfigs.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
            var exceptions = await db.PackageExceptions.AsNoTracking().OrderBy(e => e.Name).ToListAsync(ct);
            var sets = await db.SoftwareSets.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
            foreach (var c in configs)
                if (PackageRules.Find(extensions, c.Source) is { } source) c.FromSets = SoftwareSets.For(c, source, sets);
            Dictionary<Guid, IReadOnlyList<PackageHit>> hits = [];
            Dictionary<Guid, HashSet<Guid>> exceptionDevices = [];
            List<PackageDevice> devices = [];
            if (configs.Count + exceptions.Count > 0)
            {
                devices = await DevicesAsync(db, db.Agents, ct);
                foreach (var d in devices) _names[d.Id] = d.Name;
            }
            var pairs = configs.SelectMany(c => c.Rules.Select(r => (Rule: r, Config: c))).ToLookup(x => x.Rule, x => x.Config);
            var scoped = exceptions.Where(e => e.RuleId is not null).ToList();
            if (pairs.Count + scoped.Count > 0)
            {
                var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), ct);
                var platforms = devices.ToDictionary(d => d.Id, d => d.Platform);
                // Anders als bei den Windows-Updates gewinnt hier niemand, alle zutreffenden gelten zusammen.
                hits = AssignmentPick.Hits(facts, entities, [.. pairs.Select(p => (p.Key, p.ToList()))], _ => 0, evaluator).ToDictionary(h => h.Key, h => (IReadOnlyList<PackageHit>)
                    [.. h.Value.SelectMany(x => x.Rule.Select(c => new PackageHit(c, x.Target.Name, x.Target.Href))).DistinctBy(x => x.Config.Id).Where(x => PackageRules.Find(extensions, x.Config.Source)?.Platform == platforms.GetValueOrDefault(h.Key)).OrderBy(x => x.Config.Name, StringComparer.CurrentCultureIgnoreCase)]);
                var targets = AssignmentTargets.Of(entities).Where(t => t.Active).DistinctBy(t => t.Id).ToDictionary(t => t.Id);
                foreach (var e in scoped)
                    if (targets.TryGetValue(e.RuleId!.Value, out var target)) exceptionDevices[e.Id] = facts.Where(f => evaluator.Matches(target, f)).Select(f => f.Id).ToHashSet();
            }
            PackageBook book = new() { Configs = configs, Sets = sets, Exceptions = exceptions, Hits = hits, ExceptionDevices = exceptionDevices };
            Changed(_book, book);
            _book = book;
            guard.Packages.Set(devices.Select(d => (d.Id, Excepted: (IReadOnlySet<string>)book.Excepted(d))).Where(x => x.Excepted.Count > 0).ToDictionary(x => x.Id, x => x.Excepted));
        }
        finally { _syncing.Release(); }
        if (Synced is { } told) await told(db, ct);
    }

    /// <summary>Hält fest, wenn an einem Gerät andere Konfigurationen gelten als bisher. Nach einem Start von Bastion gibt es noch kein Bisher.</summary>
    private void Changed(PackageBook before, PackageBook now)
    {
        if (before.Configs.Count == 0) return;
        foreach (var id in before.Hits.Keys.Union(now.Hits.Keys))
        {
            var (old, fresh) = (Names(before, id), Names(now, id));
            if (old != fresh) Say(id, $"Es gelten jetzt: {fresh}. Vorher: {old}");
        }
        static string Names(PackageBook b, Guid id) => string.Join(", ", b.Active(id).Select(h => $"„{h.Config.Name}“")) is { Length: > 0 } n ? n : "keine Konfiguration";
    }

    /// <summary>
    /// Die einzelnen Programme zu einer Auswahl. Ein Softwarepaket liefert nur, was auf dieses System passt, der Rest ist dort kein Fehler. null = das Softwarepaket gibt es nicht mehr.
    /// </summary>
    /// <param name="stand">Fehlt die Paketverwaltung am Gerät, fällt das Programm auch weg.</param>
    public IReadOnlyList<(ConfigPackage Package, PackageSource Source)>? Unfold(ConfigPackage chosen, string platform, PackageStand? stand = null)
    {
        var sources = PackageRules.Sources(extensions);
        if (SoftwareSets.Of(chosen.Id) is not { } id) return sources.FirstOrDefault(s => s.Has(chosen.Id)) is { } one ? [(chosen, one)] : [];
        if (_book.Sets.FirstOrDefault(s => s.Id == id) is not { } set) return null;
        return [.. SoftwareSets.Items(set).Select(p => (p, sources.FirstOrDefault(s => s.Has(p.Id))!)).Where(x => x.Item2 is { } s && s.Platform == platform && (stand is null || stand.Unknown || s.Own || stand.Managers.Contains(x.p.Id.Split(':')[0]) || stand.Setup.Contains(x.p.Id.Split(':')[0])))];
    }

    /// <summary>Installierte Pakete eines Geräts aus der Datenbank, ohne es zu fragen.</summary>
    public async Task<Dictionary<Guid, PackageStand>> StandsAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, CancellationToken ct)
    {
        var states = await db.AgentSnapshots.AsNoTracking().Where(s => agents.Contains(s.AgentId) && s.Kind == AgentActions.Updates).ToDictionaryAsync(s => s.AgentId, s => s.DataJson, ct);
        var software = await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).Select(a => new { a.Id, a.SoftwareJson, a.AgentVersion }).ToDictionaryAsync(a => a.Id, ct);
        var sides = await own.SidesAsync(db, agents, ct);
        return agents.Distinct().ToDictionary(id => id, id => PackageStand.Of(Read<UpdateStateDto>(states.GetValueOrDefault(id)), Read<List<SoftwareDto>>(software.GetValueOrDefault(id)?.SoftwareJson), software.GetValueOrDefault(id)?.AgentVersion, sides.GetValueOrDefault(id)));
    }

    private static T? Read<T>(string? json) where T : class
    {
        try { return json is null ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    // ---------- Durchgänge anlegen ----------

    /// <summary>
    /// Legt zu jedem laufenden Termin den Durchgang an, sobald das Gerät verbunden ist. War es zur Uhrzeit aus, sagt der Zeitplan selbst, wie lange sich der Termin nachholen lässt.
    /// </summary>
    private async Task PassesAsync(BastionDbContext db, PackageBook book, DateTimeOffset now, CancellationToken ct)
    {
        var ids = book.Hits.Keys.Where(id => tracker.IsConnected(id) && book.Active(id).Any(h => h.Config.Auto)).ToList();
        if (ids.Count == 0) return;
        List<(PackageDevice Device, PackageConfigEntity Config, DateTimeOffset Slot, DateTimeOffset Until, string Occasion)> due = [];
        foreach (var d in await DevicesAsync(db, db.Agents.Where(a => ids.Contains(a.Id)), ct))
            foreach (var c in book.Active(d.Id).Select(h => h.Config).Where(c => c.Auto))
            {
                // Wer die Konfiguration erst nach dem Termin geändert hat, meint den nächsten.
                if (Timetable.Current(c, d.Zone, now, _started, d.Boot) is { } slot && c.UpdatedUtc <= slot.Start && d.Created <= slot.Start)
                    due.Add((d, c, slot.Start, slot.Until, now >= slot.Start + Timetable.Window || d.Boot > slot.Start ? PatchRules.CaughtUp : PatchRules.AtSlot));
                if (c.AtBoot && d.Boot is { } boot && boot >= now - Timetable.BootLimit && boot <= now - Timetable.BootWait && c.UpdatedUtc <= boot) due.Add((d, c, boot, now + PackageRules.PassLimit, PatchRules.Booted));
            }
        if (due.Count == 0) return;
        var agents = due.Select(d => d.Device.Id).Distinct().ToList();
        var oldest = due.Min(d => d.Slot);
        var known = (await db.PackagePasses.AsNoTracking().Where(p => agents.Contains(p.AgentId) && p.SlotUtc >= oldest).Select(p => new { p.ConfigId, p.AgentId, p.SlotUtc }).ToListAsync(ct)).Select(p => (p.ConfigId, p.AgentId, p.SlotUtc)).ToHashSet();
        due.RemoveAll(d => known.Contains((d.Config.Id, d.Device.Id, d.Slot)));
        if (due.Count == 0) return;
        // Läuft vom letzten Mal noch etwas, wartet der nächste Durchgang.
        var open = (await db.PackagePasses.AsNoTracking().Where(p => agents.Contains(p.AgentId) && p.State != PackagePassEntity.Done && p.State != PackagePassEntity.Missed).Select(p => new { p.ConfigId, p.AgentId }).ToListAsync(ct)).Select(p => (Config: (Guid?)p.ConfigId, p.AgentId))
            .Concat((await db.PackageJobs.AsNoTracking().Where(j => agents.Contains(j.AgentId) && j.ConfigId != null && j.Occasion != PackageRules.Kiosk && (j.State == PackageJobEntity.Waiting || j.State == PackageJobEntity.Running)).Select(j => new { j.ConfigId, j.AgentId }).ToListAsync(ct)).Select(j => (Config: j.ConfigId, j.AgentId))).ToHashSet();
        due.RemoveAll(d => open.Contains((d.Config.Id, d.Device.Id)));
        var since = now - TimeSpan.FromHours(24);
        var boots = (await db.PackagePasses.AsNoTracking().Where(p => agents.Contains(p.AgentId) && p.Occasion == PatchRules.Booted && p.SlotUtc >= since).Select(p => new { p.ConfigId, p.AgentId }).ToListAsync(ct)).ToLookup(p => (p.ConfigId, p.AgentId));
        foreach (var (device, config, slot, until, occasion) in due)
        {
            PackagePassEntity pass = new() { Id = Guid.CreateVersion7(), ConfigId = config.Id, AgentId = device.Id, Occasion = occasion, SlotUtc = slot, UntilUtc = Max(until, now + ScanWait + ScanWait), CreatedUtc = now };
            db.PackagePasses.Add(pass);
            if (occasion == PatchRules.Booted && boots[(config.Id, device.Id)].Count() >= PatchRules.MaxBoots)
            {
                (pass.State, pass.Message) = (PackagePassEntity.Missed, $"Das Gerät ist in 24 Stunden schon mehr als {PatchRules.MaxBoots} Mal gestartet.");
                Say(device.Id, $"Die Konfiguration „{config.Name}“ läuft nach diesem Systemstart nicht: {pass.Message}");
                continue;
            }
            // Nachholen gilt nur, wenn das Gerät zur Uhrzeit wirklich fehlte. War es da, galt die Konfiguration dort noch nicht.
            var end = slot + Timetable.Window;
            if (occasion == PatchRules.CaughtUp && now >= slot + Timetable.Late && await db.Availability.AnyAsync(a => a.AgentId == device.Id && a.StartUtc < end && (a.EndUtc == null || a.EndUtc > slot), ct))
            {
                (pass.State, pass.Message) = (PackagePassEntity.Missed, "Das Gerät war zur Uhrzeit da, die Konfiguration galt dort aber noch nicht.");
                Say(device.Id, $"Der Termin der Konfiguration „{config.Name}“ vom {At(slot)} wird nicht nachgeholt: {pass.Message}");
                continue;
            }
            Say(device.Id, $"Die Konfiguration „{config.Name}“ beginnt ({(occasion == PatchRules.Booted ? $"Systemstart um {At(slot)}" : occasion == PatchRules.CaughtUp ? $"Termin vom {At(slot)}, nachgeholt" : $"Termin vom {At(slot)}")})");
        }
        await SaveAsync(db, ct);
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static async Task SaveAsync(BastionDbContext db, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); throw; }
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
            var now = time.GetUtcNow();
            await PassesAsync(db, _book, now, ct);
            await ExpireAsync(db, now, ct);
            var agents = await db.PackagePasses.AsNoTracking().Where(p => p.State != PackagePassEntity.Done && p.State != PackagePassEntity.Missed).Select(p => p.AgentId)
                .Union(db.PackageJobs.AsNoTracking().Where(j => j.State == PackageJobEntity.Waiting).Select(j => j.AgentId)).ToListAsync(ct);
            foreach (var agent in agents)
            {
                if (tracker.ConnectedSince(agent) is not { } since || now - since < Settle || _tried.TryGetValue(agent, out var tried) && now - tried < Retry) continue;
                Work(agent, async s =>
                {
                    await PrepareAsync(s, agent);
                    await SendAsync(s, agent);
                });
            }
            foreach (var old in _tried.Where(t => now - t.Value > TimeSpan.FromDays(1))) _tried.TryRemove(old.Key, out _);
            foreach (var old in _early.Where(e => now - e.Value.At > TimeSpan.FromMinutes(10))) _early.TryRemove(old.Key, out _);
            foreach (var old in _earlyReports.Where(e => now - e.Value.At > TimeSpan.FromMinutes(10))) _earlyReports.TryRemove(old.Key, out _);
        }
        catch (DbUpdateException ex) when (!ct.IsCancellationRequested) { logger.LogDebug(ex, "Programmpakete: Stand hat sich gerade geändert, nächster Versuch gleich"); }
        finally { _gate.Release(); }
    }

    /// <summary>Beendet, was zu lange dauert, und trägt nach, was ein Neustart fertiggestellt hat.</summary>
    private async Task ExpireAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var p in await db.PackagePasses.Where(p => p.State != PackagePassEntity.Done && p.State != PackagePassEntity.Missed && p.UntilUtc <= now).ToListAsync(ct))
        {
            if (_busy.ContainsKey(p.AgentId)) continue;
            (p.State, p.Message) = (PackagePassEntity.Missed, "Das Gerät hat nicht rechtzeitig geantwortet.");
            Say(p.AgentId, $"Der Durchgang vom {At(p.SlotUtc)} fällt aus: {p.Message}");
        }
        foreach (var j in await db.PackageJobs.Where(j => j.State == PackageJobEntity.Waiting && j.UntilUtc <= now || j.State == PackageJobEntity.Running && j.StartedUtc < now - JobLimit).ToListAsync(ct))
        {
            if (_busy.ContainsKey(j.AgentId)) continue;
            if (j.State == PackageJobEntity.Waiting) (j.State, j.Message, j.Parameters, j.AtUtc) = (PackageJobEntity.Undelivered, j.Message ?? "Das Gerät war in dieser Zeit nicht erreichbar.", null, now);
            else if (now - j.StartedUtc > JobMax || !installs.Pending(j.AgentId, j.JobId)) (j.State, j.Message, j.AtUtc) = (PackageJobEntity.Failed, "Keine Rückmeldung vom Gerät. Ob das Programm installiert ist, zeigt der Reiter „Software“ am Gerät.", now);
            else continue;
            Say(j.AgentId, $"{Text(j)} ohne Ergebnis beendet ({PackageRules.Why(j)}): {j.Message}");
        }
        await db.SaveChangesAsync(ct);
        await db.PackageJobs.Where(j => j.State == PackageJobEntity.Reboot && db.Agents.Any(a => a.Id == j.AgentId && a.BootTimeUtc > j.AtUtc))
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, PackageJobEntity.Ok).SetProperty(j => j.Message, "Seit dem Neustart fertig."), ct);
    }

    /// <summary>Räumt Durchgänge weg, zu deren Termin nichts mehr nachkommen kann. Die History bleibt, um sie kümmert sich die Aufbewahrung.</summary>
    internal async Task CleanAsync(BastionDbContext db, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (often, long_) = (now - TimeSpan.FromDays(3), now - TimeSpan.FromDays(70));
        await db.PackagePasses.Where(p => (p.State == PackagePassEntity.Done || p.State == PackagePassEntity.Missed)
            && (p.SlotUtc < long_ || p.SlotUtc < often && db.PackageConfigs.Any(c => c.Id == p.ConfigId && c.Schedule == Timetable.Every && c.Every <= Timetable.Day))).ExecuteDeleteAsync(ct);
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
            catch (Exception ex) { _tried[agent] = time.GetUtcNow(); logger.LogWarning(ex, "Programmpakete: Auftrag an {AgentId} fehlgeschlagen", agent); }
            finally { _places.Release(); _busy.TryRemove(agent, out _); }
        });
    }

    /// <summary>Lässt das Gerät nach Updates suchen und entscheidet dann für jedes Paket.</summary>
    private async Task PrepareAsync(AsyncServiceScope scope, Guid agent)
    {
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var ct = CancellationToken.None;
        var passes = await db.PackagePasses.Where(p => p.AgentId == agent && p.State != PackagePassEntity.Done && p.State != PackagePassEntity.Missed).OrderBy(p => p.SlotUtc).ToListAsync();
        if (passes.Count == 0) return;
        var now = time.GetUtcNow();
        // Für eigene Pakete reicht die Software-Liste, die Suche der Paketverwaltungen sagt dazu nichts.
        var ownOnly = passes.TrueForAll(p => _book.Configs.FirstOrDefault(c => c.Id == p.ConfigId)?.Source == OwnPackaging.Manager);
        var fresh = _scanned.TryGetValue(agent, out var last) && now - last < ScanAge || ownOnly;
        if (!fresh && passes.Exists(p => p.State != PackagePassEntity.Ready))
        {
            var asked = passes.Min(p => p.ScanUtc);
            if (asked is null || now - asked < ScanWait)
            {
                if (passes.Exists(p => p.State == PackagePassEntity.Scanning)) return;
                foreach (var p in passes) p.ScanUtc ??= now;
                var scan = await actions.RunAsync(agent, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = "appscan" }, AuditLog.SystemActor, ct);
                // Sucht das Gerät gerade von sich aus, ist die Suche beim nächsten Versuch vorbei.
                if (scan.JobId() is { } job) foreach (var p in passes) (p.State, p.ScanJobId) = (PackagePassEntity.Scanning, job);
                else { _tried[agent] = now; Say(agent, $"Die Suche nach Updates hat noch nicht begonnen: {scan.Message}"); }
                await db.SaveChangesAsync();
                if (scan.JobId() is not { } id || !_early.TryRemove(id, out var early)) return;
                await CompleteAsync(db, agent, early.Result, ct);
            }
            else Say(agent, "Die Suche nach Updates dauert zu lange, es geht mit dem letzten Stand weiter");
        }
        if (await FetchAsync(db, agent, ownOnly, ct) is not { } stand) { _tried[agent] = now; return; }
        var device = (await DevicesAsync(db, db.Agents.Where(a => a.Id == agent), ct)).SingleOrDefault();
        if (device is null) return;
        await DecideAsync(db, _book, device, stand, passes, now, ct);
        await SaveAsync(db, ct);
    }

    /// <summary>Holt den Stand vom Gerät. Er kommt auch in die Datenbank, dort lesen ihn Katalog und Kiosk.</summary>
    /// <param name="ownOnly">Es geht nur um eigene Pakete. Die stehen in der Software-Liste, eine kaputte Paketverwaltung soll sie nicht aufhalten.</param>
    private async Task<PackageStand?> FetchAsync(BastionDbContext db, Guid agent, bool ownOnly, CancellationToken ct)
    {
        async Task<string?> Ask(string kind)
        {
            var result = await actions.RunAsync(agent, kind, new Dictionary<string, string>(), AuditLog.SystemActor, ct);
            if (!result.Ok || SnapshotStore.Normalize(kind, result.Output) is not { } json) { Say(agent, $"Der Stand ließ sich nicht abfragen: {result.Message}"); return null; }
            if (result.Partial is not { Count: > 0 } && !SnapshotStore.StillSearching(kind, json)) await SnapshotStore.SaveAsync(db, agent, kind, json, time.GetUtcNow(), ct);
            return json;
        }
        var updates = ownOnly ? null : await Ask(AgentActions.Updates);
        if (updates is null && !ownOnly || await Ask(AgentActions.Software) is not { } software) return null;
        var version = await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.AgentVersion).FirstOrDefaultAsync(ct);
        return PackageStand.Of(Read<UpdateStateDto>(updates), Read<List<SoftwareDto>>(software), version, (await own.SidesAsync(db, [agent], ct)).GetValueOrDefault(agent));
    }

    /// <summary>Entscheidet für alle fälligen Konfigurationen eines Geräts und legt die Aufträge an.</summary>
    internal async Task DecideAsync(BastionDbContext db, PackageBook book, PackageDevice device, PackageStand stand, List<PackagePassEntity> passes, DateTimeOffset now, CancellationToken ct)
    {
        var active = book.Active(device.Id).Select(h => h.Config).ToDictionary(c => c.Id);
        var excepted = book.Excepted(device);
        var since = now - PackageRules.Again;
        var jobs = await db.PackageJobs.Where(j => j.AgentId == device.Id && j.State != PackageJobEntity.Skipped && (j.AtUtc >= since || j.State == PackageJobEntity.Waiting || j.State == PackageJobEntity.Running)).ToListAsync(ct);
        var busy = jobs.Where(j => j.State is PackageJobEntity.Waiting or PackageJobEntity.Running).Select(j => j.PackageId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Eine feste Version gilt auch für Konfigurationen, die nur „aktuell halten“, sonst zögen die beiden das Paket hin und her.
        var pins = active.Values.SelectMany(PackageRules.Packages).Where(p => p.Version is not null).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Id, p => p.Version, StringComparer.OrdinalIgnoreCase);
        // „Alle Pakete aktualisieren“ lässt Programme in Ruhe, um die sich eine Konfiguration für eigene Pakete kümmert. Sonst käme WinGet der festgelegten Version zuvor.
        var mine = active.Values.Where(c => c.Source == OwnPackaging.Manager).SelectMany(PackageRules.Packages).Select(stand.Find).OfType<InstalledPackage>().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var pass in passes)
        {
            pass.State = PackagePassEntity.Done;
            if (!active.TryGetValue(pass.ConfigId, out var config) || !config.Auto || PackageRules.Find(extensions, config.Source) is not { } source)
            {
                pass.Message = "Die Konfiguration ist aus oder gilt hier nicht mehr.";
                Say(device.Id, $"Der Durchgang vom {At(pass.SlotUtc)} entfällt: {pass.Message}");
                continue;
            }
            var often = config.Schedule == Timetable.Every || pass.Occasion == PatchRules.Booted;
            var wanted = config.What == PackageRules.All ? [.. stand.Packages.Values.Where(p => p.Available is not null && source.Has(p.Id) && !mine.Contains(p.Name)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => new ConfigPackage(p.Id, p.Name))] : PackageRules.Packages(config);
            var skipped = await db.PackageJobs.Where(j => j.ConfigId == config.Id && j.AgentId == device.Id && j.State == PackageJobEntity.Skipped).ToListAsync(ct);
            List<string> started = [], left = [];
            foreach (var p in wanted.Select(p => p.Version is null && pins.TryGetValue(p.Id, out var pin) ? p with { Version = pin } : p))
            {
                // Eine andere Konfiguration kümmert sich gerade darum.
                if (busy.Contains(p.Id)) continue;
                // Meldet winget einen Erfolg und bietet dasselbe Update danach wieder an, ginge es sonst bei jedem Durchgang von vorn los.
                bool Tried(string? version) => jobs.Exists(j => j.PackageId.Equals(p.Id, StringComparison.OrdinalIgnoreCase) && j.Action != PackageRules.Uninstall && (version is null || j.Version is null || PackageRules.Same(j.Version, version))
                    && (j.State is PackageJobEntity.Ok or PackageJobEntity.Reboot || often && j.State == PackageJobEntity.Failed && !PackageRules.Passing(j.Cause)));
                var verdict = PackageRules.Decide(p, config.What == PackageRules.All ? PackageRules.Update : config.What, stand, excepted.Contains(p.Id), Tried);
                var old = skipped.Find(j => j.PackageId.Equals(p.Id, StringComparison.OrdinalIgnoreCase));
                if (verdict.Action is null)
                {
                    if (old is null) db.PackageJobs.Add(old = JobOf(device.Id, config, p, pass.Occasion, now));
                    else skipped.Remove(old);
                    (old.State, old.Name, old.By, old.Occasion, old.Reason, old.FromVersion, old.Version, old.Message, old.AtUtc) = (PackageJobEntity.Skipped, p.Name, config.Name, pass.Occasion, verdict.Reason, ClipOrNull(verdict.From, 128), ClipOrNull(verdict.To, 128), ClipOrNull(verdict.Note, 1000), now);
                    if (verdict.Reason != PackageRules.Current) left.Add($"{p.Name} ({PackageRules.Label(PackageRules.Skips, verdict.Reason)})");
                    continue;
                }
                var job = JobOf(device.Id, config, p, pass.Occasion, now);
                (job.Action, job.FromVersion, job.Version, job.Pinned, job.Parameters, job.Custom) = (verdict.Action, ClipOrNull(verdict.From, 128), ClipOrNull(verdict.To, 128), p.Version is not null, PackageRules.ParametersFor(p.Id, verdict.Action, p.Parameters), PackageRules.ParametersFor(p.Id, verdict.Action, p.Parameters) is not null);
                db.PackageJobs.Add(job);
                busy.Add(p.Id);
                started.Add(Text(job));
            }
            // Was nicht mehr zur Konfiguration gehört oder jetzt an der Reihe ist, gilt nicht länger als übersprungen.
            db.PackageJobs.RemoveRange(skipped);
            Say(device.Id, $"Konfiguration „{config.Name}“: {(started.Count == 0 ? "nichts zu tun" : string.Join(", ", started.Take(20)) + (started.Count > 20 ? $" und {started.Count - 20} weitere" : ""))}{(left.Count == 0 ? "" : ". Ausgelassen: " + string.Join(", ", left.Take(10)) + (left.Count > 10 ? $" und {left.Count - 10} weitere" : ""))}");
        }
    }

    private static string? ClipOrNull(string? s, int max) => string.IsNullOrEmpty(s) ? null : Clip(s, max);

    private static PackageJobEntity JobOf(Guid agent, PackageConfigEntity config, ConfigPackage p, string occasion, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(), AgentId = agent, ConfigId = config.Id, By = config.Name, Occasion = occasion, Source = config.Source, PackageId = p.Id, Name = p.Name, RunAs = config.RunAs, CreatedUtc = now, AtUtc = now, UntilUtc = now + PackageRules.PassLimit,
    };

    /// <summary>„Update Mozilla Firefox 151.0.2 → 152.0“ für Log und Protokoll.</summary>
    internal static string Text(PackageJobEntity j) => $"{PackageRules.Label(PackageRules.Actions, j.Action)} {j.Name}" + (j.FromVersion is not null && j.Version is not null ? $" {j.FromVersion} → {j.Version}" : j.Version is not null ? $" {j.Version}" : "");

    // ---------- An das Gerät schicken ----------

    private async Task SendAsync(AsyncServiceScope scope, Guid agent)
    {
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        var ct = CancellationToken.None;
        var waiting = await db.PackageJobs.Where(j => j.AgentId == agent && j.State == PackageJobEntity.Waiting).OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).ToListAsync();
        if (waiting.Count == 0 || await db.Agents.FirstOrDefaultAsync(a => a.Id == agent) is not { } target) return;
        var running = await db.PackageJobs.CountAsync(j => j.AgentId == agent && j.State == PackageJobEntity.Running);
        foreach (var j in waiting)
        {
            if (running >= MaxAtDevice) return;
            if (j.ConfigId is { } config && j.Occasion != PackageRules.Kiosk && !_book.Active(agent).Any(h => h.Config.Id == config))
            {
                db.Remove(j);
                await db.SaveChangesAsync();
                Say(agent, $"{Text(j)} entfällt: Die Konfiguration „{j.By}“ ist aus oder gilt hier nicht mehr");
                continue;
            }
            if (OwnPackages.OwnBook.IsOwn(j.PackageId))
            {
                if (!await SendOwnAsync(db, audit, target, j, ct)) return;
                if (j.State == PackageJobEntity.Running) running++;
                continue;
            }
            var parameters = j.Parameters;
            // Ältere Agents nehmen Parameter nur beim Installieren unter Windows an und lehnen den ganzen Auftrag sonst ab.
            if (parameters is not null && (j.Action == PackageRules.Upgrade || target.OsPlatform != "windows") && !AgentFeatures.Supports(target.AgentVersion, AgentFeatures.PackagesMinVersion))
            {
                Say(agent, $"{Text(j)} ohne die weiteren Parameter, dafür braucht das Gerät mindestens Agent {AgentFeatures.PackagesMinVersion}");
                (parameters, j.Custom) = (null, false);
            }
            Dictionary<string, string> args = new() { ["op"] = j.Action switch { PackageRules.Upgrade => "appupgrade", PackageRules.Uninstall => "appuninstall", _ => "appinstall" }, ["id"] = j.PackageId, ["name"] = j.Name, ["why"] = PackageRules.Why(j) };
            if (j.Pinned && j.Version is not null) args["version"] = j.Version;
            if (j.RunAs == PackageRules.User) (args["runAs"], args["elevated"]) = ("user", "1");
            if (j is { RunAs: PackageRules.User, Session: { } session }) args["session"] = session.ToString(CultureInfo.InvariantCulture);
            if (parameters is not null && j.Action != PackageRules.Uninstall) args["extra"] = parameters;
            var (kind, what) = (AgentActions.UpdateAction, "apps." + args["op"]);
            // Von Hand am Gerät installiert: Die Paketverwaltung kennt das Programm nicht. Aktualisieren heißt dann darüber installieren, deinstallieren geht über den Eintrag des Programms.
            if (target.OsPlatform == "windows" && j.Action is PackageRules.Upgrade or PackageRules.Uninstall && await ForeignAsync(db, j, ct) is { } program)
            {
                if (j.Action == PackageRules.Upgrade) args["op"] = "appinstall";
                else (kind, args) = (AgentActions.SoftwareUninstall, new() { ["id"] = program.Id, ["name"] = program.Name });
                Say(agent, $"{Text(j)}: „{program.Name}“ {program.Version} ist nicht über die Paketverwaltung installiert, es geht {(j.Action == PackageRules.Upgrade ? "mit einer Installation darüber" : "über den Eintrag des Programms")}");
            }
            var result = await actions.RunAsync(agent, kind, args, j.ConfigId is null || j.Occasion == PackageRules.Kiosk ? j.By : AuditLog.SystemActor, ct);
            var now = time.GetUtcNow();
            if (result.JobId() is not { } job)
            {
                var later = Later(result);
                if (j.Message != Clip(result.Message, 1000)) Say(agent, $"{Text(j)} {(later ? "noch nicht angenommen" : "abgelehnt")} ({PackageRules.Why(j)}): {result.Message}");
                j.Message = Clip(result.Message, 1000);
                if (later) { _tried[agent] = now; await db.SaveChangesAsync(); return; }
                (j.State, j.AtUtc, j.Parameters, j.Cause) = (PackageJobEntity.Failed, now, null, InstallCauses.Unknown);
                await db.SaveChangesAsync();
                await audit.WriteAsAsync(null, Actor(j), what, target, Details(j), ct, result.Message);
                continue;
            }
            (j.State, j.JobId, j.StartedUtc, j.AtUtc, j.Message, j.Parameters) = (PackageJobEntity.Running, job, now, now, null, null);
            await db.SaveChangesAsync();
            running++;
            Say(agent, $"{Text(j)} beauftragt ({PackageRules.Why(j)}{(j.RunAs == PackageRules.User ? ", als angemeldeter Benutzer" : "")}{(j.Custom ? ", mit weiteren Parametern" : "")})");
            await audit.WriteAsAsync(null, Actor(j), what, target, Details(j), ct, jobId: job);
            await CatchUpAsync(db, audit, agent, job, ct);
        }
    }

    /// <summary>Schickt den Auftrag für ein eigenes Paket. Fehlt ein Wert für die Parameter, geht nichts an das Gerät.</summary>
    /// <returns>false = das Gerät nimmt gerade nichts an.</returns>
    private async Task<bool> SendOwnAsync(BastionDbContext db, AuditLog audit, AgentEntity target, PackageJobEntity j, CancellationToken ct)
    {
        var agent = j.AgentId;
        var wanted = _book.Configs.FirstOrDefault(c => c.Id == j.ConfigId) is { } config ? PackageRules.Packages(config).Find(p => p.Id.Equals(j.PackageId, StringComparison.OrdinalIgnoreCase)) : null;
        var here = (await StandsAsync(db, [agent], ct))[agent].Find(wanted ?? new(j.PackageId, j.Name));
        var built = await own.BuildAsync(db, j, here, wanted?.InstalledAs, ct);
        if (built.Args is null)
        {
            var text = built.Missing is [var one] ? $"Das Feld „{one}“ ist nicht ausgefüllt" : built.Missing.Count > 1 ? $"Diese Felder sind nicht ausgefüllt: {string.Join(", ", built.Missing)}" : built.Problem ?? "";
            await RefuseAsync(db, j, built.Missing.Count > 0 ? PackageJobEntity.Blocked : PackageJobEntity.Failed, text, ct);
            await audit.WriteAsAsync(null, Actor(j), "package.own." + j.Action, target, Details(j), ct, text);
            return true;
        }
        if (j.FromVersion is null && here is not null) j.FromVersion = ClipOrNull(here.Version, 128);
        // Das Gerät holt die Dateien sofort, dafür muss der Auftrag schon in der Datenbank stehen.
        await db.SaveChangesAsync(ct);
        var result = await actions.RunAsync(agent, AgentActions.OwnPackage, built.Args, Actor(j), ct);
        var now = time.GetUtcNow();
        if (result.JobId() is not { } job)
        {
            var later = Later(result);
            if (j.Message != Clip(result.Message, 1000)) Say(agent, $"{Text(j)} {(later ? "noch nicht angenommen" : "abgelehnt")} ({PackageRules.Why(j)}): {result.Message}");
            j.Message = Clip(result.Message, 1000);
            if (later) { _tried[agent] = now; await db.SaveChangesAsync(ct); return false; }
            await RefuseAsync(db, j, PackageJobEntity.Failed, result.Message, ct);
            await audit.WriteAsAsync(null, Actor(j), "package.own." + j.Action, target, Details(j), ct, result.Message);
            return true;
        }
        (j.State, j.JobId, j.StartedUtc, j.AtUtc, j.Message, j.Parameters) = (PackageJobEntity.Running, job, now, now, null, null);
        await db.SaveChangesAsync(ct);
        Say(agent, $"{Text(j)} beauftragt ({PackageRules.Why(j)}{(j.RunAs == PackageRules.User ? ", als angemeldeter Benutzer" : "")}{(j.Custom ? ", mit eigenen Parametern" : "")})");
        await audit.WriteAsAsync(null, Actor(j), "package.own." + j.Action, target, Details(j), ct, jobId: job);
        await CatchUpAsync(db, audit, agent, job, ct);
        return true;
    }

    /// <summary>Deinstalliert ein eigenes Paket sofort, für einen Job. Der Auftrag steht wie jeder andere in der History.</summary>
    public async Task<AgentActionResult> UninstallOwnAsync(BastionDbContext db, AuditLog audit, AgentEntity target, InstalledPackage installed, string by, CancellationToken ct)
    {
        if (await db.PackageJobs.AnyAsync(j => j.AgentId == target.Id && j.PackageId == installed.Id && (j.State == PackageJobEntity.Waiting || j.State == PackageJobEntity.Running), ct)) return new(false, "Dasselbe Paket steht auf diesem Gerät schon an.");
        var now = time.GetUtcNow();
        PackageJobEntity job = new()
        {
            // Gleich als laufend, damit der Hintergrunddienst denselben Auftrag nicht noch einmal schickt.
            Id = Guid.CreateVersion7(), AgentId = target.Id, By = Clip(by, 255), Occasion = PackageRules.Manual, Source = OwnPackaging.Manager, PackageId = installed.Id, Name = installed.Name, Action = PackageRules.Uninstall,
            FromVersion = ClipOrNull(installed.Version, 128), RunAs = PackageRules.System, State = PackageJobEntity.Running, CreatedUtc = now, StartedUtc = now, AtUtc = now, UntilUtc = now + PackageRules.ManualLimit,
        };
        db.PackageJobs.Add(job);
        _names[target.Id] = target.Hostname;
        if (await SendOwnAsync(db, audit, target, job, ct)) return job.JobId is { } id && job.State is not (PackageJobEntity.Blocked or PackageJobEntity.Failed) ? new(true, "", AgentActions.JobPrefix + id) : new(false, job.Message ?? "");
        var message = job.Message ?? "";
        db.Remove(job);
        await db.SaveChangesAsync(ct);
        return new(false, message);
    }

    /// <summary>Was das Gerät schon gemeldet hat, bevor die Nummer des Auftrags in der Datenbank stand.</summary>
    private async Task CatchUpAsync(BastionDbContext db, AuditLog audit, Guid agent, string job, CancellationToken ct)
    {
        if (_earlyReports.TryRemove(job, out var report)) await ReportAsync(db, agent, report.Report, ct);
        if (!_early.TryRemove(job, out var early)) return;
        await CompleteAsync(db, agent, early.Result, ct);
        await audit.CompleteJobAsync(agent, job, early.Result.Ok, early.Result.Message);
    }

    /// <summary>Ohne Verbindung, ohne Antwort oder mit voller Warteschlange geht es später weiter. Alles andere lehnt das Gerät auch beim nächsten Mal ab.</summary>
    internal static bool Later(AgentActionResult result) => result.Message is AgentActionService.Offline or AgentActionService.Lost || result.Message.Contains("nicht rechtzeitig geantwortet", StringComparison.Ordinal) || result.Message.Contains("In der Warteschlange des Geräts stehen", StringComparison.Ordinal);

    /// <summary>Beendet einen Auftrag für ein eigenes Paket, bevor am Gerät etwas passiert ist. Der Grund steht auch unter „Installationsfehler“.</summary>
    private async Task RefuseAsync(BastionDbContext db, PackageJobEntity j, string state, string text, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        InstallReportDto report = new(j.Action, j.PackageId, j.Name, OwnPackaging.Manager, false, now, j.Version ?? j.FromVersion, Message: text, JobId: j.Id.ToString("N"), AsUser: j.RunAs == PackageRules.User, Custom: j.Custom);
        (j.State, j.Message, j.AtUtc, j.Parameters, j.JobId, j.Cause) = (state, Clip(text, 1000), now, null, report.JobId, InstallCauses.Find(OwnPackaging.Manager, null, null, text, null));
        // Dieselbe Lücke meldet sich bei jedem Termin, in der Liste steht sie nur einmal.
        await db.PackageJobs.Where(o => o.AgentId == j.AgentId && o.ConfigId == j.ConfigId && o.PackageId == j.PackageId && o.State == PackageJobEntity.Blocked && o.Id != j.Id).ExecuteDeleteAsync(ct);
        await db.InstallFailures.Where(f => f.AgentId == j.AgentId && f.FixedUtc == null && f.Source == OwnPackaging.Manager && f.Key == j.PackageId && f.Code == null && f.Log == null && f.Message == text).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        await InstallErrors.SaveAsync(db, j.AgentId, report, now, ct);
        Say(j.AgentId, $"{Text(j)} {(state == PackageJobEntity.Blocked ? "nicht gestartet" : "abgelehnt")} ({PackageRules.Why(j)}): {text}");
    }

    /// <summary>Das Programm zu einem Auftrag, wenn es zwar installiert ist, die Paketverwaltung aber nichts davon weiß.</summary>
    private async Task<ForeignProgram?> ForeignAsync(BastionDbContext db, PackageJobEntity j, CancellationToken ct)
    {
        var stand = (await StandsAsync(db, [j.AgentId], ct))[j.AgentId];
        if (stand.Find(j.PackageId) is not null) return null;
        var wanted = _book.Configs.FirstOrDefault(c => c.Id == j.ConfigId) is { } config ? PackageRules.Packages(config).Find(p => p.Id.Equals(j.PackageId, StringComparison.OrdinalIgnoreCase)) : null;
        return stand.Elsewhere(wanted ?? new(j.PackageId, j.Name));
    }

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _refreshed = new();
    private static readonly TimeSpan RefreshAge = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Holt im Hintergrund, was gerade auf dem Gerät installiert ist. So steht im Kiosk auch, was jemand eben von Hand installiert oder entfernt hat. Das Fenster fragt von selbst wieder nach.
    /// </summary>
    /// <param name="now">Gerade hat sich etwas geändert, nicht erst nach drei Minuten.</param>
    public void Refresh(Guid agent, bool now = false)
    {
        var at = time.GetUtcNow();
        if (!now && _refreshed.TryGetValue(agent, out var last) && at - last < RefreshAge) return;
        _refreshed[agent] = at;
        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await FetchAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), agent, false, CancellationToken.None);
            }
            catch (Exception ex) { logger.LogWarning(ex, "Kiosk: Stand von {Agent} nicht geholt", agent); }
        }, CancellationToken.None);
    }

    /// <summary>Fragt Geräte jetzt und speichert die Antwort. Sagt, wie viele geantwortet haben.</summary>
    public async Task<int> LiveAsync(IReadOnlyCollection<Guid> agents, CancellationToken ct)
    {
        var answered = 0;
        await Parallel.ForEachAsync(agents, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct }, async (agent, stop) =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await FetchAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), agent, false, stop) is null) return;
                _refreshed[agent] = time.GetUtcNow();
                Interlocked.Increment(ref answered);
                Say(agent, "Stand live abgefragt und gespeichert");
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { logger.LogWarning(ex, "Stand von {Agent} nicht geholt", agent); }
        });
        return answered;
    }

    private static string Actor(PackageJobEntity j) => j.ConfigId is null || j.Occasion == PackageRules.Kiosk ? j.By : AuditLog.SystemActor;
    private static string Details(PackageJobEntity j) => $"{j.Name} ({j.PackageId})" + (j.Version is null ? "" : $", Version {j.Version}") + (j.ConfigId is not null && j.Occasion != PackageRules.Kiosk ? $", Konfiguration „{j.By}“" : "") + (j.RunAs == PackageRules.User ? ", als angemeldeter Benutzer" : "") + (j.Custom ? ", mit weiteren Parametern" : "");

    // ---------- Meldungen der Agents ----------

    /// <summary>Eine Suche oder ein Auftrag ist zu Ende.</summary>
    public async Task CompleteAsync(BastionDbContext db, Guid agent, JobResultDto result, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var scans = await db.PackagePasses.Where(p => p.AgentId == agent && p.ScanJobId == result.JobId && p.State == PackagePassEntity.Scanning).ToListAsync(ct);
        if (scans.Count > 0)
        {
            foreach (var p in scans) p.State = PackagePassEntity.Ready;
            _scanned[agent] = now;
            await db.SaveChangesAsync(ct);
            Say(agent, $"Suche nach Updates {(result.Ok ? "fertig" : $"mit Fehler beendet, {Clip(result.Message, 300)}")}");
            return;
        }
        var jobs = await db.PackageJobs.Where(j => j.AgentId == agent && j.JobId == result.JobId && j.State == PackageJobEntity.Running).ToListAsync(ct);
        if (jobs.Count == 0)
        {
            // Die Einzelheiten kommen sofort und haben den Auftrag schon beendet. Ob noch ein Neustart fehlt, steht manchmal erst hier.
            var ended = await db.PackageJobs.Where(j => j.AgentId == agent && j.JobId == result.JobId).ToListAsync(ct);
            if (ended.Count == 0) { _early[result.JobId] = (result, now); return; }
            foreach (var j in ended.Where(j => j.State == PackageJobEntity.Ok && result is { Ok: true, Reboot: true })) j.State = PackageJobEntity.Reboot;
            await db.SaveChangesAsync(ct);
            return;
        }
        foreach (var j in jobs) End(agent, j, result.Ok, result.Reboot == true, result.Message, now);
        await db.SaveChangesAsync(ct);
        if (jobs.Exists(j => OwnPackages.OwnBook.IsOwn(j.PackageId))) Refresh(agent, now: true);
    }

    private void End(Guid agent, PackageJobEntity j, bool ok, bool reboot, string message, DateTimeOffset now)
    {
        (j.State, j.AtUtc) = (ok ? reboot || PackageRules.NeedsReboot(j.Code) ? PackageJobEntity.Reboot : PackageJobEntity.Ok : PackageJobEntity.Failed, now);
        if (!ok) (j.Message, j.Cause) = (Clip(message, 1000), j.Cause ?? InstallCauses.Find(j.PackageId.Split(':')[0], j.Code, j.Inner, message, null));
        Say(agent, $"{Text(j)} {(j.State == PackageJobEntity.Reboot ? "fertig, es fehlt noch ein Neustart" : ok ? "fertig" : $"fehlgeschlagen{(j.Code is { } code ? $" ({InstallCauses.Show(code)})" : "")}, {(InstallCauses.All.GetValueOrDefault(j.Cause ?? "") is { Key: not InstallCauses.Unknown } cause ? cause.Text : j.Message)}")} ({PackageRules.Why(j)})");
    }

    /// <summary>Hält einen Auftrag in der History fest, der nicht über das Patchmanagement lief, sondern am Gerät, über API und MCP oder aus einem Job (ab 0.106.0).</summary>
    public async Task RecordAsync(BastionDbContext db, AuditLog audit, Guid agent, string kind, IReadOnlyDictionary<string, string> args, string by, string? job, CancellationToken ct)
    {
        if (kind != AgentActions.UpdateAction || job is null || args.GetValueOrDefault("id") is not { Length: > 0 } id) return;
        var action = args.GetValueOrDefault("op") switch { "appinstall" => PackageRules.Install, "appupgrade" => PackageRules.Upgrade, "appuninstall" => PackageRules.Uninstall, _ => null };
        if (action is null || PackageRules.SourceOf(extensions, id) is not { } source) return;
        // Steht dasselbe am Gerät schon an, nennt es den vorhandenen Auftrag.
        if (await db.PackageJobs.AnyAsync(j => j.AgentId == agent && j.JobId == job, ct)) return;
        var now = time.GetUtcNow();
        var version = args.GetValueOrDefault("version");
        PackageJobEntity j = new()
        {
            Id = Guid.CreateVersion7(), AgentId = agent, By = Clip(by, 255), Occasion = PackageRules.Manual, Source = source.Key, PackageId = Clip(id, 255), Name = Clip(args.GetValueOrDefault("name") is { Length: > 0 } name ? name : PackageRules.Bare(id), 255), Action = action,
            Version = ClipOrNull(version, 128), Pinned = !string.IsNullOrEmpty(version), FromVersion = ClipOrNull((await StandsAsync(db, [agent], ct))[agent].Find(id)?.Version, 128), RunAs = args.GetValueOrDefault("runAs") == "user" ? PackageRules.User : PackageRules.System,
            Custom = !string.IsNullOrEmpty(args.GetValueOrDefault("extra")), State = PackageJobEntity.Running, JobId = job, CreatedUtc = now, StartedUtc = now, AtUtc = now, UntilUtc = now + PackageRules.ManualLimit,
        };
        db.PackageJobs.Add(j);
        await db.SaveChangesAsync(ct);
        Say(agent, $"{Text(j)} beauftragt ({PackageRules.Why(j)}), steht jetzt auch in der History");
        await CatchUpAsync(db, audit, agent, job, ct);
    }

    /// <summary>Einzelheiten zu einem Ergebnis: Fehlercode, Ursache und installierte Version. Sie kommen kurz vor oder nach dem Ende des Auftrags.</summary>
    public async Task ReportAsync(BastionDbContext db, Guid agent, InstallReportDto report, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(report.JobId) || report.JobId.Length > 64 || string.IsNullOrEmpty(report.Key)) return;
        var jobs = await db.PackageJobs.Where(j => j.AgentId == agent && j.JobId == report.JobId).ToListAsync(ct);
        if (jobs.Count == 0) { if (!report.Key.Contains('|')) _earlyReports[report.JobId] = (report, time.GetUtcNow()); return; }
        var cause = report.Ok ? null : InstallCauses.Find(report.Source, report.Code, report.Inner, report.Message, report.Log is { } log ? InstallLog.Unpack(log) : null);
        var ended = false;
        // Eine Deinstallation über den Eintrag des Programms nennt dessen Kennung statt der des Pakets.
        foreach (var j in jobs.Where(j => j.Action == PackageRules.Uninstall || j.PackageId.Equals(report.Key, StringComparison.OrdinalIgnoreCase)))
        {
            (j.Code, j.Inner, j.Cause) = (report.Ok && report.Code == 0 ? null : report.Code, report.Inner, cause);
            if (!string.IsNullOrWhiteSpace(report.Version) && j.Action != PackageRules.Uninstall) j.Version = Clip(report.Version, 128);
            // Das Ende selbst meldet der Agent erst mit dem nächsten Lebenszeichen, bis zu 20 Sekunden später.
            if (j.State == PackageJobEntity.Running) { End(agent, j, report.Ok, false, report.Message ?? "", time.GetUtcNow()); ended = true; }
            else if (report.Ok && j.State == PackageJobEntity.Ok && PackageRules.NeedsReboot(report.Code)) j.State = PackageJobEntity.Reboot;
            if (OwnPackages.OwnBook.IsOwn(j.PackageId)) await own.LearnAsync(db, j, report, ct);
        }
        await db.SaveChangesAsync(ct);
        if (ended && jobs.Exists(j => OwnPackages.OwnBook.IsOwn(j.PackageId))) Refresh(agent, now: true);
    }

    // ---------- Von Hand ----------

    /// <summary>Reiht einen Auftrag für mehrere Geräte ein. Wer gerade offline ist, kommt dran, sobald er wieder da ist.</summary>
    /// <returns>Aufträge, die neu dazukamen, und Geräte, bei denen dasselbe schon ansteht.</returns>
    public async Task<(List<PackageJobEntity> Jobs, int Already)> QueueAsync(BastionDbContext db, IReadOnlyCollection<Guid> agents, ConfigPackage package, string action, string source, string runAs, string by, CancellationToken ct, string occasion = PackageRules.Manual, Guid? config = null, int? session = null)
    {
        var now = time.GetUtcNow();
        var open = (await db.PackageJobs.AsNoTracking().Where(j => agents.Contains(j.AgentId) && j.PackageId.ToLower() == package.Id.ToLower() && (j.State == PackageJobEntity.Waiting || j.State == PackageJobEntity.Running)).Select(j => j.AgentId).ToListAsync(ct)).ToHashSet();
        List<PackageJobEntity> jobs = [.. agents.Distinct().Where(a => !open.Contains(a)).Select(a => new PackageJobEntity
        {
            Id = Guid.CreateVersion7(), AgentId = a, ConfigId = config, By = Clip(by, 255), Occasion = occasion, Source = source, PackageId = package.Id, Name = package.Name, Action = action, Version = package.Version, Pinned = package.Version is not null,
            RunAs = runAs, Session = session, Parameters = action == PackageRules.Uninstall ? null : package.Parameters, Custom = action != PackageRules.Uninstall && package.Parameters is not null, CreatedUtc = now, AtUtc = now, UntilUtc = now + PackageRules.ManualLimit,
        })];
        db.PackageJobs.AddRange(jobs);
        await db.SaveChangesAsync(ct);
        foreach (var name in await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).Select(a => new { a.Id, a.Hostname }).ToListAsync(ct)) _names[name.Id] = name.Hostname;
        foreach (var j in jobs)
        {
            _tried.TryRemove(j.AgentId, out _);
            Say(j.AgentId, $"{Text(j)} eingereiht {PackageRules.Why(j)}, das Gerät ist {(tracker.IsConnected(j.AgentId) ? "verbunden" : "offline")}");
        }
        return (jobs, open.Count);
    }

    // ---------- Aus Zuweisungen ----------

    /// <summary>Welche Konfigurationen eine Regel verwendet. Danach wertet <see cref="SyncAsync"/> aus.</summary>
    public static async Task AssignAsync(BastionDbContext db, Guid rule, IReadOnlyCollection<Guid> configs, DateTimeOffset now, CancellationToken ct)
    {
        // Die Konfigurationen zu Softwarepaketen führt SoftwareSets.AssignAsync.
        foreach (var c in await db.PackageConfigs.Where(c => c.SetId == null).ToListAsync(ct))
        {
            var wanted = configs.Contains(c.Id);
            if (c.Rules.Contains(rule) == wanted) continue;
            c.Rules = wanted ? [.. c.Rules, rule] : [.. c.Rules.Where(r => r != rule)];
            c.UpdatedUtc = now;
        }
    }

    /// <summary>Nach einem Start von Bastion, bevor sich das erste Gerät meldet.</summary>
    public Task LoadAsync(BastionDbContext db) => SyncAsync(db, CancellationToken.None);

    /// <summary>Nach einer Änderung in der Oberfläche: auswerten und gleich loslegen.</summary>
    public async Task ChangedAsync(BastionDbContext db)
    {
        await SyncAsync(db, CancellationToken.None);
        await RunAsync(CancellationToken.None);
    }
}

/// <summary>Lässt <see cref="PackageService"/> regelmäßig laufen.</summary>
public sealed class PackageClock(IServiceScopeFactory scopes, PackageService packages, TimeProvider time, ILogger<PackageClock> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), time);
        var round = 0;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // Neue Geräte und geänderte Angaben: alle fünf Minuten, so wie bei den Windows-Updates.
                if (round % 15 == 0)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                    await packages.SyncAsync(db, stoppingToken);
                    if (round % 4320 == 0)
                    {
                        await packages.CleanAsync(db, stoppingToken);
                        await scope.ServiceProvider.GetRequiredService<OwnPackages.OwnPackageService>().PruneAsync(stoppingToken);
                    }
                }
                round++;
                await packages.RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Programmpakete nicht ausgewertet"); }
        }
    }
}
