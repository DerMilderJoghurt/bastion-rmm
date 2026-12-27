using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Customers.MaintenanceWindows;

namespace Bastion.Server.Customers;

/// <summary>
/// Wartungen (ab 0.97.2): Jede steht als Fenster in der Datenbank, auch die von Hand gesetzte und die nach einem Update-Neustart. Daraus schreibt dieser Dienst den Wartungsmodus an
/// Kunde, Standort und Gerät, den alle anderen Bereiche lesen. Das Ende steht dort mit, deshalb endet er auch, wenn Bastion gerade nicht läuft.
/// </summary>
public sealed class MaintenanceService(IServiceScopeFactory scopes, ScheduleZones zones, AgentConnectionTracker tracker, CheckService checks, TimeProvider time)
{
    internal static readonly TimeSpan Ahead = TimeSpan.FromMinutes(1);
    /// <summary>Name, wenn niemand einen Grund angibt.</summary>
    public const string Unnamed = "Wartungsmodus", UpdateName = "Update-Neustart";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DateTimeOffset _started = time.GetUtcNow();
    private volatile IReadOnlyList<MaintenanceWindowEntity> _rules = [];

    /// <summary>Fenster aus Zuweisungen, ohne ihre Geräte.</summary>
    public IReadOnlyList<MaintenanceWindowEntity> Rules => _rules;
    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default) => _rules = await db.MaintenanceWindows.AsNoTracking().Where(w => w.RuleId != null).ToListAsync(ct);

    // ---------- Geräte ----------

    public async Task<List<Device>> DevicesAsync(BastionDbContext db, IQueryable<AgentEntity> agents, IQueryable<NetworkDeviceEntity> networks, CancellationToken ct)
    {
        var own = await agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.Hostname, a.SiteId, Site = a.Site!.Name, Customer = (Guid?)a.Site.CustomerId, CustomerName = a.Site.Customer!.Name, a.TimeZone, a.LastSeenUtc, a.ShutdownKind }).ToListAsync(ct);
        var other = await networks.AsNoTracking().Select(d => new { d.Id, d.Name, d.SiteId, Site = d.Site!.Name, d.CustomerId, CustomerName = d.Customer!.Name, d.Online, d.LastSeenUtc }).ToListAsync(ct);
        return
        [
            .. own.Select(a => new Device(a.Id, false, a.Hostname, a.SiteId, a.Site, a.Customer, a.CustomerName, zones.For(a.Id, a.SiteId, null, a.Customer, null, a.TimeZone).Zone, tracker.IsConnected(a.Id), a.LastSeenUtc, a.ShutdownKind is null)),
            .. other.Select(d => new Device(d.Id, true, d.Name, d.SiteId, d.Site, d.CustomerId, d.CustomerName, zones.ForScope(d.SiteId, null, d.CustomerId, null).Zone, d.Online, d.LastSeenUtc)),
        ];
    }

    /// <summary>Alle Geräte, die eins dieser Fenster betreffen kann.</summary>
    public Task<List<Device>> DevicesAsync(BastionDbContext db, IReadOnlyCollection<MaintenanceWindowEntity> windows, CancellationToken ct)
    {
        List<Guid> customers = [.. windows.Select(w => w.CustomerId).OfType<Guid>().Distinct()], sites = [.. windows.Select(w => w.SiteId).OfType<Guid>().Distinct()];
        var rows = windows.Where(Selected).SelectMany(w => w.Devices).ToList();
        List<Guid> agents = [.. rows.Select(r => r.AgentId).OfType<Guid>().Distinct()], networks = [.. rows.Select(r => r.NetworkDeviceId).OfType<Guid>().Distinct()];
        return DevicesAsync(db, db.Agents.Where(a => agents.Contains(a.Id) || a.SiteId != null && (sites.Contains(a.SiteId.Value) || customers.Contains(a.Site!.CustomerId))),
            db.NetworkDevices.Where(d => networks.Contains(d.Id) || customers.Contains(d.CustomerId) || d.SiteId != null && sites.Contains(d.SiteId.Value)), ct);
    }

    /// <summary>Nach dieser Uhr richtet sich das Fenster als Ganzes. Bei einzelnen Geräten ist es ihre gemeinsame, sonst die des Kunden.</summary>
    public TimeZoneInfo ZoneOf(MaintenanceWindowEntity w, IReadOnlyCollection<Device> devices)
    {
        if (w.CustomerId is { } customer) return zones.ForScope(null, null, customer, null).Zone;
        var members = Members(w, devices).ToList();
        if (w.SiteId is { } site) return zones.ForScope(site, null, members.FirstOrDefault()?.Customer, null).Zone;
        if (members.Count == 0) return TimeZoneInfo.Local;
        if (members.TrueForAll(d => d.Zone.HasSameRules(members[0].Zone))) return members[0].Zone;
        return members.TrueForAll(d => d.Customer == members[0].Customer) ? zones.ForScope(null, null, members[0].Customer, null).Zone : TimeZoneInfo.Local;
    }

    // ---------- Umsetzen ----------

    private sealed record Held(Level Level, Guid Id, DateTimeOffset? Until, bool Paused, Guid? Window, string? Note, DateTimeOffset? Set);

    private static IQueryable<Held> HeldOf<T>(IQueryable<T> set, Level level, DateTimeOffset now) where T : class, IMaintainable
        => set.AsNoTracking().Where(x => x.MaintenanceUntilUtc > now || x.MaintenancePaused || x.MaintenanceWindowId != null).Select(x => new Held(level, x.Id, x.MaintenanceUntilUtc, x.MaintenancePaused, x.MaintenanceWindowId, x.MaintenanceNote, x.MaintenanceSetUtc));

    private static Task<int> WriteAsync<T>(IQueryable<T> set, Guid id, DateTimeOffset? until, bool paused, Guid? window, string? note, string? by, DateTimeOffset? at, CancellationToken ct) where T : class, IMaintainable
        => set.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.MaintenanceUntilUtc, until).SetProperty(x => x.MaintenancePaused, paused).SetProperty(x => x.MaintenanceWindowId, window)
            .SetProperty(x => x.MaintenanceNote, note).SetProperty(x => x.MaintenanceBy, by).SetProperty(x => x.MaintenanceSetUtc, at), ct);

    /// <summary>Bringt den Wartungsmodus auf den Stand der Fenster. Läuft alle paar Sekunden und sofort nach jeder Änderung.</summary>
    /// <param name="scheduled">Der regelmäßige Lauf schreibt in den Activity Feed, was von selbst beginnt. Nach einer Änderung steht es dort schon.</param>
    public async Task RunAsync(bool scheduled, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var now = time.GetUtcNow();
            var windows = await db.MaintenanceWindows.Include(w => w.Devices).Where(w => w.EndedUtc == null && (w.Kind != Once || w.EndUtc == null || w.EndUtc > now)).ToListAsync(ct);
            // Mit dem letzten Gerät ist auch sein Fenster weg.
            foreach (var w in windows.Where(w => Selected(w) && w.RuleId is null && w.Devices.Count == 0).ToList()) { windows.Remove(w); db.Remove(w); }
            windows.RemoveAll(w => !w.Enabled);
            List<Held> held =
            [
                .. await HeldOf(db.Customers, Level.Customer, now).ToListAsync(ct), .. await HeldOf(db.Sites, Level.Site, now).ToListAsync(ct),
                .. await HeldOf(db.Agents, Level.Agent, now).ToListAsync(ct), .. await HeldOf(db.NetworkDevices, Level.Network, now).ToListAsync(ct),
            ];
            if (windows.Count == 0 && held.Count == 0) { await db.SaveChangesAsync(ct); return; }
            var devices = await DevicesAsync(db, windows, ct);
            List<(string Action, AuditTarget Target, string Text)> says = [];

            foreach (var w in windows.Where(w => (w.Kind == Standby || w.UntilBack) && w.StartUtc <= now))
            {
                var rows = w.Devices.ToDictionary(r => r.Device);
                var members = Members(w, devices).ToList();
                foreach (var d in members)
                {
                    var row = rows.GetValueOrDefault(d.Id) ?? RowOf(w, d);
                    if (!Track(w, row, d, now, _started)) continue;
                    says.Add(("maintenance.window", AuditOf(d), $"Gerät wieder online, Wartung beendet: {w.Name}"));
                }
                if (members.Count > 0 && AllLeft(w, members)) w.EndedUtc = now;
            }
            foreach (var w in windows)
            {
                if (w.EndedUtc is not null || Current(w, ZoneOf(w, devices), now, Ahead) is not { } slot || w.LastStartUtc == slot.Start) continue;
                w.LastStartUtc = slot.Start;
                if (!scheduled || w.CreatedUtc > slot.Start - Ahead) continue;
                var text = $"an, {Maintenance.Text(slot.End)}, Wartungsfenster: {w.Name}";
                if (w.CustomerId is { } c && await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c, ct) is { } customer) says.Add(("customer.maintenance", customer, text));
                else if (w.SiteId is { } s && await db.Sites.AsNoTracking().FirstOrDefaultAsync(x => x.Id == s, ct) is { } site) says.Add(("site.maintenance", site, text));
                else foreach (var d in Members(w, devices).Where(d => w.Devices.Exists(r => r.Device == d.Id && r.LeftUtc is null)).Take(MaxSays)) says.Add((d.Network ? "network.maintenance" : "device.maintenance", AuditOf(d), text));
            }
            await db.SaveChangesAsync(ct);

            var plan = Plan(windows, devices, w => ZoneOf(w, devices), now, Ahead);
            var before = held.ToDictionary(h => new Target(h.Level, h.Id));
            var pausing = false;
            foreach (var target in before.Keys.Union(plan.Keys).ToList())
            {
                var (was, wanted) = (before.GetValueOrDefault(target), plan.GetValueOrDefault(target));
                var running = was?.Until > now;
                var note = wanted is null ? null : NoteOf(wanted.Window);
                if (was is not null && wanted is not null && running && was.Until == wanted.Until && was.Paused == wanted.Paused && was.Window == wanted.Window.Id && was.Note == note) continue;
                pausing |= was?.Paused == true != (wanted?.Paused == true);
                var at = wanted is null ? (DateTimeOffset?)null : running && was!.Window == wanted.Window.Id ? was.Set : now;
                Task<int> Write<T>(IQueryable<T> set) where T : class, IMaintainable => WriteAsync(set, target.Id, wanted?.Until, wanted?.Paused == true, wanted?.Window.Id, note, wanted?.Window.UpdatedBy, at, ct);
                await (target.Level switch { Level.Customer => Write(db.Customers), Level.Site => Write(db.Sites), Level.Agent => Write(db.Agents), _ => Write(db.NetworkDevices) });
                if (running || wanted is not null) if (!running || was!.Until != wanted?.Until) await MaintenanceLog.RecordAsync(db, target, wanted?.Until, now, ct);
            }
            await db.SaveChangesAsync(ct);
            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            foreach (var (action, target, text) in says) await audit.WriteAsAsync(null, AuditLog.SystemActor, action, target, text, ct);
            if (pausing) await checks.RefreshAsync(db, ct);
        }
        // Jemand hat im selben Moment ein Fenster geändert oder gelöscht. Der nächste Lauf sieht den neuen Stand.
        catch (DbUpdateException) when (!ct.IsCancellationRequested) { }
        finally { _gate.Release(); }
    }

    /// <summary>So viele Geräte eines Fensters stehen beim Beginn höchstens einzeln im Activity Feed.</summary>
    private const int MaxSays = 50;

    internal static string? NoteOf(MaintenanceWindowEntity w) => w.Name == Unnamed ? null : w.Name;
    internal static AuditTarget AuditOf(Device d) => d.Network ? new("network", d.Name) { Id = d.Id, SiteId = d.Site, CustomerId = d.Customer } : AuditTarget.Device(d.Id, d.Name, d.Site);

    public static bool AllLeft(MaintenanceWindowEntity w, IEnumerable<Device> members) => members.All(d => w.Devices.Exists(r => r.Device == d.Id && r.LeftUtc is not null));

    public static MaintenanceWindowDeviceEntity RowOf(MaintenanceWindowEntity w, Device d)
    {
        if (w.Devices.Find(r => r.Device == d.Id) is { } known) return known;
        MaintenanceWindowDeviceEntity row = new() { WindowId = w.Id, AgentId = d.Network ? null : d.Id, NetworkDeviceId = d.Network ? d.Id : null };
        w.Devices.Add(row);
        return row;
    }

    // ---------- Ändern ----------

    /// <summary>Wartungsmodus sofort, von Hand gesetzt. Was dort schon von Hand läuft, ersetzt er. Danach fehlt noch <see cref="RunAsync"/>.</summary>
    /// <param name="end">null = beenden. Von einem wiederkehrenden Fenster entfällt dann nur dieses eine Mal.</param>
    /// <returns>Text für das Protokoll.</returns>
    public async Task<string> SetAsync(BastionDbContext db, IReadOnlyCollection<Target> targets, DateTimeOffset? end, string? note, string by, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var windows = await db.MaintenanceWindows.Include(w => w.Devices).Where(w => w.Enabled && w.EndedUtc == null && (w.Kind != Once || w.EndUtc == null || w.EndUtc > now)).ToListAsync(ct);
        if (end is not null) windows.RemoveAll(w => w.Kind != Once || w.Origin != Manual || w.StartUtc > now);
        var devices = await DevicesAsync(db, windows, ct);
        foreach (var target in targets)
            foreach (var w in windows)
            {
                if (target.Level is Level.Customer or Level.Site)
                {
                    if ((target.Level == Level.Customer ? w.CustomerId : w.SiteId) != target.Id || Current(w, ZoneOf(w, devices), now, Ahead) is not { } slot) continue;
                    if (Repeats(w.Kind)) w.SkipUntilUtc = slot.End; else w.EndedUtc = now;
                    continue;
                }
                var members = Members(w, devices).ToList();
                // Was am Kunden oder Standort gesetzt ist, endet auch nur dort.
                if (members.Find(d => d.Id == target.Id) is { } device && !Whole(w, members, ZoneOf(w, devices), now)) Leave(w, device, members, now, by);
            }
        note = note?.Trim();
        if (end is not null)
        {
            MaintenanceWindowEntity fresh = new()
            {
                Id = Guid.CreateVersion7(), Kind = Once, Name = string.IsNullOrEmpty(note) ? Unnamed : note.Length > MaxName ? note[..(MaxName - 1)] + "…" : note, Description = note?.Length > MaxName ? note[..Math.Min(note.Length, MaxDescription)] : "",
                StartUtc = now, EndUtc = end == Forever ? null : end, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by,
            };
            if (targets.First() is { Level: Level.Customer } c) fresh.CustomerId = c.Id;
            else if (targets.First() is { Level: Level.Site } s) fresh.SiteId = s.Id;
            else fresh.Devices.AddRange(targets.Select(t => new MaintenanceWindowDeviceEntity { AgentId = t.Level == Level.Agent ? t.Id : null, NetworkDeviceId = t.Level == Level.Network ? t.Id : null }));
            db.MaintenanceWindows.Add(fresh);
        }
        await db.SaveChangesAsync(ct);
        return end is null ? "aus" : "an, " + Maintenance.Text(end.Value) + (string.IsNullOrEmpty(note) ? "" : $", Grund: {note}");
    }

    /// <summary>Wartungsmodus an einem Gerät, Standort oder Kunden setzen oder beenden, mit Eintrag im Activity Feed.</summary>
    /// <param name="hours">Siehe <see cref="Maintenance.End"/>.</param>
    /// <returns>Was daran nicht geht, sonst null.</returns>
    public async Task<string?> QuickAsync(BastionDbContext db, AuditLog audit, Target target, AuditTarget name, int hours, DateTime? until, string? note, string by, TimeZoneInfo zone, CancellationToken ct)
    {
        var (end, error) = Maintenance.End(hours, until, time.GetUtcNow(), zone);
        if (error is not null) return error;
        var text = await SetAsync(db, [target], end, note, by, ct);
        await RunAsync(false, CancellationToken.None);
        await audit.WriteAsync(ActionOf(target.Level), name, text, ct);
        return null;
    }

    public static string ActionOf(Level level) => level switch { Level.Customer => "customer.maintenance", Level.Site => "site.maintenance", Level.Network => "network.maintenance", _ => "device.maintenance" };

    /// <summary>Nimmt ein Gerät aus dem laufenden Fenster. Ein wiederkehrendes gilt beim nächsten Mal wieder.</summary>
    private static void Leave(MaintenanceWindowEntity w, Device device, List<Device> members, DateTimeOffset now, string by)
    {
        var row = w.Devices.Find(r => r.Device == device.Id);
        if (row?.LeftUtc is not null || Current(w, device.Zone, now, Ahead, row?.SkipUntilUtc) is not { } slot) return;
        row ??= RowOf(w, device);
        if (!Repeats(w.Kind)) { TakeOut(w, device, members, now, by); return; }
        row.SkipUntilUtc = slot.End;
        if (members.TrueForAll(d => w.Devices.Exists(r => r.Device == d.Id && (r.LeftUtc is not null || r.SkipUntilUtc >= slot.End)))) w.SkipUntilUtc = slot.End;
    }

    /// <summary>Das Gerät gehört ab jetzt nicht mehr dazu, bis es jemand wieder aufnimmt.</summary>
    public static void TakeOut(MaintenanceWindowEntity w, Device device, IEnumerable<Device> members, DateTimeOffset now, string by)
    {
        var row = RowOf(w, device);
        (row.LeftUtc, row.LeftBy) = (now, by);
        if (!Repeats(w.Kind) && AllLeft(w, members)) w.EndedUtc = now;
    }

    // ---------- Von selbst ----------

    private static readonly string[] FromUpdates = ["Windows-Update", "Windows-Komponenten", "Systemupdate"];

    /// <summary>Kündigt ein Gerät nach Updates seinen Neustart an, löst sein Fehlen keinen Alarm aus, solange der Neustart dauert.</summary>
    /// <param name="health">Letzter gemeldeter Zustand, darin steht, warum ein Neustart nötig war.</param>
    /// <returns>true = es gibt ein neues Fenster.</returns>
    public async Task<bool> RestartingAsync(BastionDbContext db, AgentEntity agent, CancellationToken ct)
    {
        if (!agent.Watched || HealthStore.Parse(agent.HealthJson)?.RebootReasons?.Any(FromUpdates.Contains) != true) return false;
        var now = time.GetUtcNow();
        await db.MaintenanceWindows.Where(w => w.Origin == Update && w.EndedUtc == null && w.EndUtc > now && w.Devices.Any(d => d.AgentId == agent.Id)).ExecuteUpdateAsync(s => s.SetProperty(w => w.EndedUtc, now), ct);
        db.MaintenanceWindows.Add(new()
        {
            Id = Guid.CreateVersion7(), Kind = Once, Origin = Update, UntilBack = true, Name = UpdateName, Description = UpdateText(agent.OsPlatform == "windows"), StartUtc = now, EndUtc = now + UpdateLimit,
            CreatedUtc = now, CreatedBy = AuditLog.SystemActor, UpdatedUtc = now, UpdatedBy = AuditLog.SystemActor, Devices = [new() { AgentId = agent.Id }],
        });
        await db.SaveChangesAsync(ct);
        await RunAsync(false, ct);
        return true;
    }

    internal static string UpdateText(bool windows) => windows ? "Windows startet nach Updates neu. Solange gibt es keinen Alarm, weil das Gerät fehlt. Endet, sobald es wieder da ist, spätestens nach 60 Minuten."
        : "Das System startet nach Updates neu. Solange gibt es keinen Alarm, weil das Gerät fehlt. Endet, sobald es wieder da ist, spätestens nach 60 Minuten.";

    /// <summary>Trägt in Fenster aus Zuweisungen ein, für welche Geräte sie gerade gelten.</summary>
    public async Task SyncAsync(BastionDbContext db, CancellationToken ct)
    {
        var windows = await db.MaintenanceWindows.Include(w => w.Devices).Where(w => w.RuleId != null).ToListAsync(ct);
        if (windows.Count > 0)
        {
            var (entities, evaluator, agents) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), ct);
            var networks = await AssignmentLoader.NetworkAsync(db, db.NetworkDevices, AssignmentLoader.UsedFields(entities).ToHashSet(), ct);
            var known = AssignmentTargets.Of(entities).DistinctBy(t => t.Id).ToDictionary(t => t.Id);
            var hits = AssignmentPick.Hits(agents.Concat(networks), entities, [.. windows.Select(w => (w.RuleId!.Value, w))], _ => 0, evaluator).SelectMany(h => h.Value.Select(x => (x.Rule.Id, Device: h.Key))).ToLookup(x => x.Id, x => x.Device);
            var network = networks.Select(d => d.Id).ToHashSet();
            foreach (var w in windows)
            {
                if (!known.TryGetValue(w.RuleId!.Value, out var target)) { db.Remove(w); continue; }
                // Ist die Zuweisung ausgeschaltet, steht das Fenster als ausgeschaltet in der Liste.
                w.Enabled = target.Active;
                var wanted = hits[w.Id].ToHashSet();
                w.Devices.RemoveAll(r => !wanted.Remove(r.Device));
                w.Devices.AddRange(wanted.Select(id => new MaintenanceWindowDeviceEntity { WindowId = w.Id, AgentId = network.Contains(id) ? null : id, NetworkDeviceId = network.Contains(id) ? id : null }));
            }
            await db.SaveChangesAsync(ct);
        }
        await LoadAsync(db, ct);
    }

    /// <summary>Fenster einer Regel anlegen, ändern oder mit null entfernen. Danach wertet <see cref="SyncAsync"/> aus, für wen es gilt.</summary>
    public async Task SaveRuleAsync(BastionDbContext db, Guid rule, MaintenanceRule? plan, CancellationToken ct)
    {
        var row = await db.MaintenanceWindows.FirstOrDefaultAsync(w => w.RuleId == rule, ct);
        if (plan is null) { if (row is not null) db.Remove(row); }
        else
        {
            var now = time.GetUtcNow();
            if (row is null) db.MaintenanceWindows.Add(row = new() { Id = Guid.CreateVersion7(), RuleId = rule, Origin = Rule, CreatedUtc = now, CreatedBy = AuditLog.SystemActor });
            else if (MaintenanceRule.Of(row) == plan) return;
            plan.Fill(row);
            (row.SkipUntilUtc, row.UpdatedUtc, row.UpdatedBy) = (null, now, AuditLog.SystemActor);
        }
        await db.SaveChangesAsync(ct);
        await LoadAsync(db, ct);
    }
}

/// <summary>Wiederkehrendes Fenster aus einer Zuweisung.</summary>
public sealed record MaintenanceRule(string Name, string Kind, int Days, int MonthDay, int Start, int Minutes, bool PauseChecks)
{
    public static readonly MaintenanceRule Fresh = new("", Weekly, 31, 1, 22 * 60, 60, false);
    public static MaintenanceRule Of(MaintenanceWindowEntity w) => new(w.Name, w.Kind, w.Days, w.MonthDay, w.StartMinute, w.Minutes, w.PauseChecks);

    public MaintenanceWindowEntity Fill(MaintenanceWindowEntity w)
    {
        (w.Name, w.Kind, w.Days, w.MonthDay, w.StartMinute, w.Minutes, w.PauseChecks) = (Name, Kind, Days, MonthDay, Start, Minutes, PauseChecks);
        return w;
    }

    public string Text => $"{Name}: {MaintenanceWindows.Text(Fill(new()))}";
    public string? Problem => MaintenanceWindows.Problem(Fill(new())) ?? (Repeats(Kind) ? null : "Aus einer Zuweisung kommen nur wiederkehrende Wartungen.");

    public MaintenanceRule Clean()
    {
        var name = (Name ?? "").Trim();
        return this with { Name = name[..Math.Min(name.Length, MaxName)], Days = Kind == Weekly ? Days : 0, MonthDay = Kind == Monthly ? MonthDay : 0 };
    }
}

/// <summary>Lässt <see cref="MaintenanceService"/> regelmäßig laufen.</summary>
public sealed class MaintenanceClock(IServiceScopeFactory scopes, MaintenanceService maintenance, TimeProvider time, ILogger<MaintenanceClock> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), time);
        var round = 0;
        do
        {
            try
            {
                // Neue Geräte und geänderte Angaben: alle fünf Minuten, so wie bei den Checks.
                if (round++ % 15 == 0 && maintenance.Rules.Count > 0)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await maintenance.SyncAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), stoppingToken);
                }
                await maintenance.RunAsync(true, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Wartungsfenster nicht ausgewertet"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
