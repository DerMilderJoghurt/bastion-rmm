using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Microsoft365;
using Bastion.Server.Sensors;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Ein Check, der für ein Gerät gilt, samt dem, was dort davon abweicht.</summary>
/// <param name="Package">null = von Hand an diesem Gerät angelegt.</param>
/// <param name="Assignment">Zuweisung, über die das Paket kommt. null = das Paket gilt überall.</param>
/// <param name="Problem">Warum er auf diesem Gerät nicht laufen kann.</param>
/// <param name="Setup">Kunde oder Standort ist in Einrichtung, dort läuft kein Check (ab 0.80.0).</param>
/// <param name="Held">Eine Wartung lässt die Checks ruhen (ab 0.97.2). Offene Alarme bleiben dabei offen.</param>
public sealed record DeviceCheck(CheckEntity Check, CheckPackageEntity? Package, AssignmentTarget? Assignment, CheckOverrideEntity? Override, string? Problem, bool Setup = false, bool Held = false)
{
    /// <summary>Unter dieser Kennung misst der Agent. Für Netzwerkgeräte misst er denselben Check aus einem Paket womöglich mehrmals, dann hat jedes seine eigene (ab 0.83.0).</summary>
    public Guid Slot { get; init; } = Check.Id;
    /// <summary>Adresse des Geräts selbst, wenn der Check keine eigene nennt.</summary>
    public string Host { get; init; } = "localhost";
    /// <summary>Was Bastion sich vom Zertifikat der Fernwartungskarte gemerkt hat (ab 0.92.0).</summary>
    public CardCertificate? Certificate { get; init; }
    /// <summary>Am Gerät gelöscht oder abgekoppelt.</summary>
    public bool Removed => Override?.Removed == true;
    public bool Enabled => Check.Enabled && Override?.Paused != true;
    public bool Silent => Check.Silent || Override?.Silent == true;
    public bool Runs => Counts && !Held && After is null;
    /// <summary>Das Gerät ist gerade erst gestartet, bis dahin wartet der Check (ab 0.97.2), siehe <see cref="StartDelay"/>.</summary>
    public DateTimeOffset? After { get; init; }
    /// <summary>Er wartet, bleibt aber auf dem Gerät, weil er bis dahin sowieso nicht dran ist.</summary>
    public bool Stays { get; init; }
    /// <summary>Läuft nur wegen des Starts noch nicht. Von Hand geht es trotzdem.</summary>
    public bool Waits => Counts && !Held && After is not null;
    /// <summary>Gehört aufs Gerät, auch wenn er gerade ruht.</summary>
    public bool Counts => !Removed && Enabled && !Setup && Problem is null;
}

/// <summary>
/// Checks (ab 0.76.0): was auf welchem Gerät läuft, wie es dorthin kommt und was mit den Ergebnissen passiert. Ein Gerät hat seine eigenen Checks und die aus allen
/// Paketen, deren Zuweisung auf es zutrifft.
/// </summary>
public sealed class CheckService(SensorCatalog sensors, ScriptIndex scripts, SnmpTemplates templates, AgentConnectionTracker tracker, IHubContext<AgentHub, IAgentHubClient> hub, IServiceScopeFactory scopes, LogRetention retention, ScheduleZones zones, TimeProvider time, ILogger<CheckService> logger, Topology.Dependencies dependencies, CheckSecrets secrets, StartDelay delay)
{
    /// <summary>Was jedes Gerät zuletzt bekommen hat, als Prüfsumme.</summary>
    private readonly ConcurrentDictionary<Guid, string> _sent = new();
    /// <summary>Ergebnisse eines Geräts nacheinander: Dieselbe Messung kann über zwei Wege zugleich kommen.</summary>
    private readonly SemaphoreSlim[] _storing = [.. Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1))];
    private volatile IReadOnlyList<CheckPackageEntity> _packages = [];
    private int _version;

    /// <summary>Steigt mit jeder Änderung daran, was auf welchem Gerät läuft.</summary>
    public int Version => Volatile.Read(ref _version);
    /// <summary>Für Änderungen, von denen die Geräte nichts wissen müssen.</summary>
    public void Touch() => Interlocked.Increment(ref _version);

    /// <summary>Alle Pakete nach Name, ohne ihre Checks.</summary>
    public IReadOnlyList<CheckPackageEntity> Packages => _packages;
    public SensorCatalog Sensors => sensors;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        sensors.Changed = RefreshAsync;
        _packages = [.. (await db.CheckPackages.AsNoTracking().ToListAsync(ct)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Nach jeder Änderung an Checks oder Paketen.</summary>
    public async Task ChangedAsync(BastionDbContext db, CancellationToken ct)
    {
        await LoadAsync(db, ct);
        await RefreshAsync(db, ct);
    }

    // ---------- Was für welches Gerät gilt ----------

    public static bool Supports(string? version) => AgentFeatures.Supports(version, AgentFeatures.ChecksMinVersion);

    public async Task<IReadOnlyList<DeviceCheck>> ForAsync(BastionDbContext db, Guid agent, CancellationToken ct)
        => (await ForAsync(db, db.Agents.Where(a => a.Id == agent), ct)).GetValueOrDefault(agent) ?? [];

    /// <summary>Checks je Gerät, auch ausgeschaltete und ausgelassene. Geräte ohne Checks haben eine leere Liste.</summary>
    public async Task<Dictionary<Guid, List<DeviceCheck>>> ForAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var devices = await agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new
        {
            a.Id, a.OsPlatform, a.AgentVersion, a.SmallJson, a.StartedUtc, Setup = a.Site != null && (a.Site.InSetup || a.Site.Customer!.InSetup),
            Held = a.MaintenancePaused && a.MaintenanceUntilUtc > now || a.Site != null && (a.Site.MaintenancePaused && a.Site.MaintenanceUntilUtc > now || a.Site.Customer!.MaintenancePaused && a.Site.Customer.MaintenanceUntilUtc > now),
        }).ToListAsync(ct);
        var result = devices.ToDictionary(d => d.Id, _ => new List<DeviceCheck>());
        var ids = agents.Select(a => a.Id);
        var own = await db.Checks.AsNoTracking().Where(c => c.AgentId != null && ids.Contains(c.AgentId.Value)).ToListAsync(ct);
        var packages = (await db.CheckPackages.AsNoTracking().Where(p => p.Enabled).ToListAsync(ct)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var inside = packages.Count == 0 ? null : (await db.Checks.AsNoTracking().Where(c => c.PackageId != null && c.Rollout).ToListAsync(ct)).OrderBy(c => c.Position).ToLookup(c => c.PackageId!.Value);
        packages.RemoveAll(p => !inside!.Contains(p.Id));

        var cards = await CardsAsync(db, own.Concat(packages.SelectMany(p => inside![p.Id])), ids, ct);
        var given = await PlaceAsync(db, agents, packages, ct);
        var overrides = given.Count == 0 ? [] : (await db.CheckOverrides.AsNoTracking().Where(o => ids.Contains(o.AgentId)).ToListAsync(ct)).ToDictionary(o => (o.CheckId, o.AgentId));
        foreach (var device in devices)
        {
            string? Problem(CheckEntity c) => ProblemOf(c, device.OsPlatform, device.AgentVersion, device.SmallJson, null);
            var list = result[device.Id];
            foreach (var place in given.GetValueOrDefault(device.Id) ?? [])
                foreach (var c in inside![place.Package.Id].Where(c => c.BranchId is null || c.BranchId == place.Branch))
                    list.Add(new(c, place.Package, place.Assignment, overrides.GetValueOrDefault((c.Id, device.Id)), Problem(c), device.Setup, device.Held) { Certificate = cards.GetValueOrDefault((c.Id, device.Id)) });
            list.AddRange(own.Where(c => c.AgentId == device.Id).Select(c => new DeviceCheck(c, null, null, null, Problem(c), device.Setup, device.Held) { Certificate = cards.GetValueOrDefault((c.Id, device.Id)) }));
            list.Sort((a, b) => string.Compare(a.Check.Name, b.Check.Name, StringComparison.CurrentCultureIgnoreCase));
            if (delay.Until(device.StartedUtc, now) is { } end) result[device.Id] = await WaitAsync(db, device.Id, list, device.StartedUtc!.Value, end, ct);
        }
        return result;
    }

    /// <summary>Lässt die Checks eines gerade gestarteten Geräts warten.</summary>
    private async Task<List<DeviceCheck>> WaitAsync(BastionDbContext db, Guid device, List<DeviceCheck> checks, DateTimeOffset started, DateTimeOffset end, CancellationToken ct)
    {
        if (!checks.Exists(c => c.Check.DailyAt is not null)) return [.. checks.Select(c => c with { After = end })];
        var last = await db.CheckStates.AsNoTracking().Where(s => s.DeviceId == device).ToDictionaryAsync(s => s.CheckId, s => s.AtUtc, ct);
        var offsets = DailyClock.Offsets(zones.Of(device), end);
        return [.. checks.Select(c => c with { After = end, Stays = !StartDelay.Due(c.Check, last.TryGetValue(c.Check.Id, out var at) ? at : null, started, end, offsets) })];
    }

    /// <summary>Gemerkte Zertifikate zu den Checks, die überhaupt eins haben können.</summary>
    private async Task<Dictionary<(Guid Check, Guid Device), CardCertificate>> CardsAsync(BastionDbContext db, IEnumerable<CheckEntity> checks, IQueryable<Guid> devices, CancellationToken ct)
    {
        var ids = checks.Where(c => CardCertificate.Uses(sensors.Find(c.Sensor))).Select(c => c.Id).Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await db.CheckMemories.AsNoTracking().Where(m => ids.Contains(m.CheckId) && devices.Contains(m.DeviceId)).ToListAsync(ct);
        return rows.Select(m => (m.CheckId, m.DeviceId, Card: CardCertificate.Read(m.Json))).Where(m => m.Card is not null).ToDictionary(m => (m.CheckId, m.DeviceId), m => m.Card!);
    }

    /// <param name="monitor">Name des überwachenden Geräts, wenn der Check zu einem Netzwerkgerät gehört.</param>
    private string? ProblemOf(CheckEntity c, string? platform, string? version, string? small, string? monitor)
    {
        if (M365Sensor.Is(c.Sensor)) return M365Sensor.WrongPlace;
        if (c.Sensor == ScriptChecks.SensorId)
        {
            var script = scripts.Find(c.Settings.GetValueOrDefault(ScriptChecks.ScriptField));
            return ScriptIndex.Unusable(script, check: true) ?? ScriptLauncher.Unable(script!.Definition!, script.Name, new() { OsPlatform = platform ?? "", AgentVersion = version ?? "", SmallJson = small });
        }
        if (c.Sensor == SnmpTemplateSensor.SensorId) return templates.ProblemOf(c.Settings.GetValueOrDefault(SnmpTemplateSensor.TemplateField));
        if (sensors.Find(c.Sensor) is { Server: true }) return null;
        if (!SmallAgents.Measures(small)) return monitor is null ? "Der kleine Agent auf diesem Gerät misst Checks erst ab Version 0.86.0." : $"Der kleine Agent auf „{monitor}“ misst Checks erst ab Version 0.86.0. Wähle ein anderes Gerät zum Überwachen.";
        if (sensors.Find(c.Sensor) is not { } sensor) return $"Der Sensor „{c.Sensor}“ fehlt.";
        if (!sensor.Runs(platform)) return monitor is null ? $"Der Sensor „{sensor.Name}“ läuft auf diesem Betriebssystem nicht." : $"Der Sensor „{sensor.Name}“ läuft auf dem Betriebssystem von „{monitor}“ nicht.";
        var min = UpdateSignature.CompareVersions(sensor.MinAgent, AgentFeatures.ChecksMinVersion) > 0 ? sensor.MinAgent : AgentFeatures.ChecksMinVersion;
        return AgentFeatures.Supports(version, min) ? null : monitor is null ? $"Dafür braucht das Gerät mindestens Agent {min}." : $"Dafür braucht „{monitor}“ mindestens Agent {min}.";
    }

    /// <summary>Checks der verbundenen Microsoft 365 (ab 0.115.0). Sie gehören immer nur einem, Pakete gibt es dafür nicht.</summary>
    public async Task<Dictionary<Guid, List<DeviceCheck>>> ForTenantsAsync(BastionDbContext db, IQueryable<M365TenantEntity> tenants, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var places = await tenants.AsNoTracking().Select(t => new { t.Id, Setup = t.Customer!.InSetup, Held = t.Customer.MaintenancePaused && t.Customer.MaintenanceUntilUtc > now }).ToListAsync(ct);
        if (places.Count == 0) return [];
        var ids = places.ConvertAll(p => p.Id);
        var own = (await db.Checks.AsNoTracking().Where(c => c.M365TenantId != null && ids.Contains(c.M365TenantId.Value)).ToListAsync(ct)).ToLookup(c => c.M365TenantId!.Value);
        return places.ToDictionary(p => p.Id, p => own[p.Id].OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new DeviceCheck(c, null, null, null, sensors.Find(c.Sensor) is null ? $"Der Sensor „{c.Sensor}“ fehlt." : M365Sensor.Is(c.Sensor) ? null : M365Sensor.OnlyHere, p.Setup, p.Held)).ToList());
    }

    // ---------- Netzwerkgeräte ----------

    /// <summary>Netzwerkgerät mit seinen Checks und dem Gerät, das für es misst.</summary>
    /// <param name="Monitor">null = keins ausgewählt, oder es gehört inzwischen zu einem anderen Kunden.</param>
    public sealed record NetworkChecks(Guid Device, string Host, Guid? Monitor, string? MonitorName, DateTimeOffset? MonitorSeen, List<DeviceCheck> Checks)
    {
        /// <summary>Ein Ping-Check auf das Gerät selbst meldet schon, wenn es ausfällt. Auch ein ausgeschalteter zählt: Dann soll es eben niemand melden.</summary>
        public bool HasPing => Checks.Any(c => c.Problem is null && c.Check.Sensor == PingSensor && (c.Check.Auto || string.Equals(c.Check.Settings.GetValueOrDefault("address"), Host, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Checks je Netzwerkgerät. Geräte ohne Checks haben eine leere Liste.</summary>
    public async Task<Dictionary<Guid, NetworkChecks>> ForNetworkAsync(BastionDbContext db, IQueryable<NetworkDeviceEntity> devices, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var list = await devices.AsNoTracking().Select(d => new
        {
            d.Id, d.Host, Setup = d.Customer!.InSetup || d.Site != null && d.Site.InSetup,
            Held = d.MaintenancePaused && d.MaintenanceUntilUtc > now || d.Customer.MaintenancePaused && d.Customer.MaintenanceUntilUtc > now || d.Site != null && d.Site.MaintenancePaused && d.Site.MaintenanceUntilUtc > now,
            Monitor = d.Monitor != null && d.Monitor.Site != null && d.Monitor.Site.CustomerId == d.CustomerId && d.Monitor.RemovalRequestedUtc == null ? new { d.Monitor.Id, d.Monitor.Hostname, d.Monitor.OsPlatform, d.Monitor.AgentVersion, d.Monitor.SmallJson, d.Monitor.LastSeenUtc } : null,
        }).ToListAsync(ct);
        var ids = devices.Select(d => d.Id);
        var checks = (await db.Checks.AsNoTracking().Where(c => c.NetworkDeviceId != null && ids.Contains(c.NetworkDeviceId.Value)).ToListAsync(ct)).ToLookup(c => c.NetworkDeviceId!.Value);
        // Aus Paketen kommen nur Checks, deren Sensor für Netzwerkgeräte gedacht ist. Ein Ping auf eine feste Adresse hätte hier keinen Sinn.
        var packages = _packages.Where(p => p.Enabled).ToList();
        var inside = packages.Count == 0 ? null : (await db.Checks.AsNoTracking().Where(c => c.PackageId != null && c.Rollout).ToListAsync(ct)).Where(ForNetwork).OrderBy(c => c.Position).ToLookup(c => c.PackageId!.Value);
        packages.RemoveAll(p => !inside!.Contains(p.Id));
        var cards = await CardsAsync(db, checks.SelectMany(c => c).Concat(packages.SelectMany(p => inside![p.Id])), ids, ct);
        var given = await PlaceNetworkAsync(db, devices, packages, ct);
        var overrides = given.Count == 0 ? [] : (await db.CheckOverrides.AsNoTracking().Where(o => ids.Contains(o.AgentId)).ToListAsync(ct)).ToDictionary(o => (o.CheckId, o.AgentId));
        return list.ToDictionary(d => d.Id, d =>
        {
            string? Problem(CheckEntity c) => d.Monitor is null ? "Es ist kein Gerät ausgewählt, das dieses hier überwacht." : ProblemOf(c, d.Monitor.OsPlatform, d.Monitor.AgentVersion, d.Monitor.SmallJson, d.Monitor.Hostname);
            var all = checks[d.Id].Select(c => new DeviceCheck(c, null, null, null, Problem(c), d.Setup, d.Held) { Host = d.Host, Certificate = cards.GetValueOrDefault((c.Id, d.Id)) })
                .Concat((given.GetValueOrDefault(d.Id) ?? []).SelectMany(p => inside![p.Package.Id].Where(c => c.BranchId is null || c.BranchId == p.Branch)
                    .Select(c => new DeviceCheck(c, p.Package, p.Assignment, overrides.GetValueOrDefault((c.Id, d.Id)), Problem(c), d.Setup, d.Held) { Host = d.Host, Slot = SlotOf(c.Id, d.Id), Certificate = cards.GetValueOrDefault((c.Id, d.Id)) })));
            return new NetworkChecks(d.Id, d.Host, d.Monitor?.Id, d.Monitor?.Hostname, d.Monitor?.LastSeenUtc, [.. all.OrderByDescending(c => c.Check.Auto).ThenBy(c => c.Check.Name, StringComparer.CurrentCultureIgnoreCase)]);
        });
    }

    /// <summary>Läuft der Check aus einem Paket auch auf Netzwerkgeräten ohne Agent?</summary>
    public bool ForNetwork(CheckEntity c) => sensors.Find(c.Sensor)?.Network == true;

    /// <summary>Eigene Kennung je Paar aus Check und Netzwerkgerät, immer dieselbe.</summary>
    internal static Guid SlotOf(Guid check, Guid device)
    {
        Span<byte> both = stackalloc byte[32];
        check.TryWriteBytes(both);
        device.TryWriteBytes(both[16..]);
        return new(SHA256.HashData(both).AsSpan(0, 16));
    }

    /// <summary>Was die Geräte wirklich messen: die eigenen Checks und die der Netzwerkgeräte, die sie überwachen.</summary>
    private async Task<Dictionary<Guid, List<DeviceCheck>>> MeasuredAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var result = await ForAsync(db, agents, ct);
        var ids = agents.Select(a => (Guid?)a.Id);
        foreach (var network in (await ForNetworkAsync(db, db.NetworkDevices.Where(d => ids.Contains(d.MonitorId)), ct)).Values)
            if (network.Monitor is { } monitor && result.TryGetValue(monitor, out var list)) list.AddRange(network.Checks);
        return result;
    }

    /// <summary>Sensoren, mit denen jedes Gerät gerade misst.</summary>
    public async Task<Dictionary<Guid, List<string>>> SensorsAsync(BastionDbContext db, CancellationToken ct)
        => (await MeasuredAsync(db, db.Agents, ct)).ToDictionary(d => d.Key, d => d.Value.Where(c => c.Runs || c.Waits).Select(c => c.Check.Sensor).Distinct().ToList());

    /// <summary>
    /// Haken „Ping“ und automatischer Ping-Check gehören zusammen: Er kommt mit dem Haken, folgt der Adresse des Geräts und geht wieder mit ihm. Netzwerkgeräte aus älteren
    /// Versionen bekommen ihn beim Start. Ohne den Haken liegt er im Papierkorb und kommt mit seinen Einstellungen wieder, sobald der Haken zurück ist.
    /// </summary>
    /// <returns>So viele Checks haben sich geändert.</returns>
    public async Task<int> SyncPingAsync(BastionDbContext db, IQueryable<NetworkDeviceEntity> devices, string by, CancellationToken ct)
    {
        if (sensors.Find(PingSensor) is not { } ping) return 0;
        var ids = devices.Select(d => (Guid?)d.Id);
        var known = await db.Checks.IgnoreQueryFilters().Where(c => c.Auto && ids.Contains(c.NetworkDeviceId)).ToDictionaryAsync(c => c.NetworkDeviceId!.Value, ct);
        var (n, now) = (0, time.GetUtcNow());
        foreach (var d in await devices.AsNoTracking().Select(d => new { d.Id, d.Host, d.Ping, d.OfflineMonitoring }).ToListAsync(ct))
        {
            var check = known.GetValueOrDefault(d.Id);
            if (!d.Ping) { if (check is { DeletedUtc: null }) { (check.DeletedUtc, check.DeletedBy) = (now, by); n++; } continue; }
            if (check is null)
            {
                check = new() { Id = Guid.CreateVersion7(), NetworkDeviceId = d.Id, Auto = true, Sensor = ping.Id, Name = "Ping", CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by };
                sensors.Starts.For(ping).Apply(check);
                // Ohne eigene Standardwerte jede Minute, so wie Bastion ein Netzwerkgerät schon immer geprüft hat.
                if (sensors.Starts.Own(ping.Id) is null) check.IntervalSeconds = CheckDto.MinInterval;
                if (!d.OfflineMonitoring) check.Silent = true;
                check.Settings = PingSettings(ping, check.Settings, d.Host);
                db.Checks.Add(check);
            }
            else if (check.DeletedUtc is not null) (check.DeletedUtc, check.DeletedBy, check.Settings, check.Silent) = (null, null, PingSettings(ping, check.Settings, d.Host), check.Silent || !d.OfflineMonitoring);
            else if (check.Settings.GetValueOrDefault("address") != d.Host) (check.Settings, check.UpdatedUtc, check.UpdatedBy) = (PingSettings(ping, check.Settings, d.Host), now, by);
            else continue;
            n++;
        }
        if (n > 0) await db.SaveChangesAsync(ct);
        return n;
    }

    public const string PingSensor = "ping";
    private static Dictionary<string, string> PingSettings(SensorManifest ping, Dictionary<string, string> settings, string host)
    {
        settings["address"] = host;
        return SensorRules.Settings(ping, settings) is { Problem: null } good ? good.Settings : settings;
    }

    /// <summary>Netzwerkgeräte, deren Erreichbarkeit gerade der automatische Ping-Check misst. Bastion pingt sie dann nicht noch einmal selbst an.</summary>
    /// <remarks>In Einrichtung und in einer Wartung ohne Checks läuft er nicht. Ob das Gerät da ist, zeigt Bastion trotzdem.</remarks>
    public async Task<HashSet<Guid>> PingedAsync(BastionDbContext db, CancellationToken ct)
        => sensors.Find(PingSensor) is null ? [] : [.. (await db.Checks.AsNoTracking().Where(c => c.Auto && c.Enabled).Join(db.NetworkDevices.Where(d => !d.Customer!.InSetup && !d.MaintenancePaused && !d.Customer.MaintenancePaused && (d.Site == null || !d.Site.InSetup && !d.Site.MaintenancePaused)), c => c.NetworkDeviceId, d => d.Id, (c, d) => new { d.Id, Version = d.Monitor == null ? null : d.Monitor.AgentVersion }).ToListAsync(ct)).Where(d => Supports(d.Version)).Select(d => d.Id)];

    /// <summary>Paket auf einem Gerät.</summary>
    /// <param name="Branch">Zweig, der dort gilt, null = keiner.</param>
    public sealed record Place(CheckPackageEntity Package, AssignmentTarget? Assignment, Guid? Branch, bool Network = false);

    /// <summary>Auf welche Geräte die Pakete kommen und welcher Zweig dort gilt. Ausgenommene Geräte fehlen, ausgeschaltete Pakete werden wie eingeschaltete ausgewertet.</summary>
    /// <param name="globals">Zum Ausprobieren andere globale Ausnahmen als die gespeicherten.</param>
    public async Task<Dictionary<Guid, List<Place>>> PlaceAsync(BastionDbContext db, IQueryable<AgentEntity> agents, IReadOnlyList<CheckPackageEntity> packages, CancellationToken ct, IReadOnlyList<AssignmentException>? globals = null)
    {
        return await PlaceAsync(db, packages, async (evaluator, fields) => await AssignmentLoader.DevicesAsync(db, agents, fields, ct), ct, globals);
    }

    /// <summary>Dasselbe für Netzwerkgeräte ohne Agent (ab 0.83.0).</summary>
    public Task<Dictionary<Guid, List<Place>>> PlaceNetworkAsync(BastionDbContext db, IQueryable<NetworkDeviceEntity> devices, IReadOnlyList<CheckPackageEntity> packages, CancellationToken ct, IReadOnlyList<AssignmentException>? globals = null)
        => PlaceAsync(db, packages, async (evaluator, fields) => await AssignmentLoader.NetworkAsync(db, devices, fields, ct), ct, globals);

    /// <summary>Alle Geräte und die Netzwerkgeräte, auf denen aus dem Paket wirklich etwas läuft.</summary>
    /// <param name="network">Pakete mit mindestens einem Check für Netzwerkgeräte. null = nachsehen.</param>
    public async Task<Dictionary<Guid, List<Place>>> PlaceAllAsync(BastionDbContext db, IReadOnlyList<CheckPackageEntity> packages, CancellationToken ct, IReadOnlyList<AssignmentException>? globals = null, IReadOnlyCollection<Guid>? network = null)
    {
        var result = await PlaceAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), packages, ct, globals);
        network ??= (await db.Checks.AsNoTracking().Where(c => c.PackageId != null && c.Rollout).Select(c => new CheckEntity { PackageId = c.PackageId, Sensor = c.Sensor }).ToListAsync(ct)).Where(ForNetwork).Select(c => c.PackageId!.Value).ToHashSet();
        foreach (var (device, places) in await PlaceNetworkAsync(db, db.NetworkDevices, [.. packages.Where(p => network.Contains(p.Id))], ct, globals)) result[device] = [.. places.Select(p => p with { Network = true })];
        return result;
    }

    private static async Task<Dictionary<Guid, List<Place>>> PlaceAsync(BastionDbContext db, IReadOnlyList<CheckPackageEntity> packages, Func<AssignmentEvaluator, ISet<string>, Task<List<DeviceFacts>>> load, CancellationToken ct, IReadOnlyList<AssignmentException>? globals)
    {
        Dictionary<Guid, List<Place>> result = [];
        packages = packages.Where(p => p.Everywhere || p.Rules.Count > 0).ToList();
        if (packages.Count == 0) return result;
        var branches = packages.ToDictionary(p => p.Id, p => p.Branches);
        var (entities, evaluator) = await AssignmentPick.LoadAsync(db, ct, globals);
        var facts = await load(evaluator, AssignmentLoader.UsedFields(entities).Union(branches.Values.SelectMany(b => b.Nodes).Select(n => n.Field).OfType<string>()).ToHashSet());
        var targets = AssignmentTargets.Of(entities.Where(r => r.Active)).OrderByDescending(t => t.Priority).ThenBy(t => t.Entity.Name, StringComparer.Ordinal).ToList();
        var scopes = packages.ToDictionary(p => p.Id, p => new RuleDefinition(p.Id, "", AllCustomers: true, new HashSet<Guid>(), new HashSet<Guid>(), AssignmentBranches.Nothing, AssignmentException.Parse(p.ExceptionsJson), SkipGlobals: p.SkipGlobals, Package: true));
        foreach (var device in facts)
            foreach (var package in packages)
            {
                if (evaluator.Exempt(scopes[package.Id], device) is not null) continue;
                var by = package.Everywhere ? null : targets.FirstOrDefault(t => package.Rules.Contains(t.Id) && evaluator.Matches(t, device));
                if (package.Everywhere || by is not null) (result.TryGetValue(device.Id, out var list) ? list : result[device.Id] = []).Add(new(package, by, Choose(branches[package.Id], evaluator, device)));
            }
        return result;
    }

    /// <summary>Auf so vielen Geräten kommt der Check aus dem Paket, auch wenn er dort gerade ausgeschaltet ist.</summary>
    public async Task<int> DevicesOfAsync(BastionDbContext db, CheckEntity check, CheckPackageEntity package, CancellationToken ct)
    {
        var without = (await db.CheckOverrides.AsNoTracking().Where(o => o.CheckId == check.Id && o.Removed).Select(o => o.AgentId).ToListAsync(ct)).ToHashSet();
        return (await PlaceAllAsync(db, [package], ct, network: ForNetwork(check) ? [package.Id] : [])).Count(d => !without.Contains(d.Key) && d.Value.Any(p => check.BranchId is null || p.Branch == check.BranchId));
    }

    /// <summary>Was ein Paket bewirkt: auf wie vielen Geräten mindestens ein Check daraus liegt und wie viele Ergebnisse am Tag dabei etwa entstehen.</summary>
    /// <param name="places">Je Gerät, wie das Paket dorthin kommt.</param>
    /// <param name="overrides">Abweichungen einzelner Geräte bei diesen Checks.</param>
    public (int Devices, long PerDay) Reach(IEnumerable<(Guid Device, Place At)> places, IReadOnlyCollection<CheckEntity> checks, ILookup<Guid, CheckOverrideEntity> overrides) => Reach(places, checks, ForNetwork, overrides);

    internal static (int Devices, long PerDay) Reach(IEnumerable<(Guid Device, Place At)> places, IReadOnlyCollection<CheckEntity> checks, Func<CheckEntity, bool> forNetwork, ILookup<Guid, CheckOverrideEntity> overrides)
    {
        var (devices, perDay) = (0, 0L);
        foreach (var (device, at) in places)
        {
            var own = overrides[device].ToDictionary(o => o.CheckId);
            var there = checks.Where(c => c.Rollout && (!at.Network || forNetwork(c)) && (c.BranchId is null || c.BranchId == at.Branch) && own.GetValueOrDefault(c.Id)?.Removed != true).ToList();
            if (there.Count > 0) devices++;
            perDay += there.Where(c => c.Enabled && own.GetValueOrDefault(c.Id)?.Paused != true).Sum(RunsPerDay);
        }
        return (devices, perDay);
    }

    /// <summary>So viele Ergebnisse kommen am Tag in den Verlauf. Live schreibt eins je Minute.</summary>
    public static long RunsPerDay(CheckEntity c) => c.Live ? 24 * 60 : c.DailyAt?.Length ?? (long)Math.Round(86400.0 / Math.Max(c.IntervalSeconds, CheckDto.MinInterval));

    /// <summary>Der erste Zweig, dessen Bedingungen zutreffen, sonst „Sonst“. null, solange Angaben zum Gerät fehlen, mit denen noch ein oberer zutreffen könnte.</summary>
    internal static Guid? Choose(AssignmentBranches branches, AssignmentEvaluator evaluator, DeviceFacts device)
    {
        foreach (var branch in branches.Rules.Where(b => b.Counts(AssignmentBranches.Today)))
        {
            var rule = new RuleDefinition(branch.Id, "", AllCustomers: true, new HashSet<Guid>(), new HashSet<Guid>(), branch.Filter, SkipGlobals: true);
            if (evaluator.Matches(rule, device)) return branch.Id;
            if (evaluator.Undecided(rule, device)) return null;
        }
        return branches.Else;
    }

    // ---------- Zum Gerät ----------

    public CheckSetupDto Setup(Guid agent, IEnumerable<DeviceCheck> checks)
    {
        var mine = checks.Where(c => (c.Runs || c.Waits) && sensors.Find(c.Check.Sensor)?.Server == false).Take(CheckDto.MaxPerAgent).ToList();
        var running = mine.Where(c => c.Runs || c.Stays).ToList();
        // Auch die Sensoren der wartenden Checks, sonst löscht der Agent sie nach jedem Start und lädt sie gleich wieder.
        var offers = mine.Select(c => c.Check.Sensor).Distinct().Select(id => sensors.Offer(id, agent)).OfType<SensorOfferDto>().OrderBy(o => o.Id, StringComparer.Ordinal).ToList();
        return new([.. running.Select(Describe).OrderBy(c => c.Id)], offers, running.Any(c => c.Check.DailyAt is not null) ? DailyClock.Offsets(zones.Of(agent), time.GetUtcNow()) : null);
    }

    /// <summary>Was der Agent für diesen Check an diesem Gerät bekommt. Nennt ein Check für Netzwerkgeräte keine Adresse, ist das Gerät selbst gemeint.</summary>
    public CheckDto Describe(DeviceCheck c)
    {
        var (sensor, dto) = (sensors.Find(c.Check.Sensor), Describe(c.Check));
        if (sensor is { Network: true, Subject: { } subject } && string.IsNullOrEmpty(dto.Settings.GetValueOrDefault(subject))) dto = dto with { Settings = new Dictionary<string, string>(dto.Settings) { [subject] = c.Host } };
        if (c.Certificate is { Known: { } known } card && CardCertificate.Uses(sensor) && CardCertificate.Fixed(dto.Settings) is null && card.At == CardCertificate.Place(sensor!, dto.Settings, c.Host))
            dto = dto with { Settings = new Dictionary<string, string>(dto.Settings) { [CardCertificate.Field] = known } };
        return dto with { Id = c.Slot };
    }

    /// <summary>Mit lesbaren Kennwörtern, denn der Agent braucht sie. Das gehört in keine Antwort an den Browser und in kein Protokoll.</summary>
    public CheckDto Describe(CheckEntity c)
    {
        var sensor = sensors.Find(c.Sensor);
        var dto = Describe(c, sensor);
        return dto with { Settings = secrets.Reveal(sensor, dto.Settings) };
    }

    public static CheckDto Describe(CheckEntity c, SensorManifest? sensor)
    {
        var (settings, live) = (c.Settings, c.Live ? sensor?.LiveSeconds ?? 15 : (int?)null);
        if (live is not null) foreach (var (key, value) in sensor?.LiveSettings ?? new Dictionary<string, string>()) settings[key] = value;
        if (sensor?.UsesLimits == true) foreach (var (key, value) in c.Limits) settings[SensorManifest.LimitPrefix + key] = SensorRules.Number(value);
        return new(c.Id, c.Sensor, c.Name, Math.Clamp(c.IntervalSeconds, CheckDto.MinInterval, CheckDto.MaxInterval), settings, c.Limits, c.DailyAt, c.CatchUp, live, c.Live ? c.Confirm : 1);
    }

    // ---------- Live ----------

    /// <summary>So weit reichen die einzelnen Messungen im Live-Betrieb zurück. Sie stehen nur im Arbeitsspeicher.</summary>
    public static readonly TimeSpan LiveSpan = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<Guid, Dictionary<Guid, List<CheckResultEntity>>> _live = new();

    public void Show(Guid agent, CheckResultDto result)
    {
        var (now, mine) = (time.GetUtcNow(), _live.GetOrAdd(agent, _ => []));
        lock (mine)
        {
            foreach (var old in mine.Where(m => m.Value[^1].AtUtc < now - LiveSpan).Select(m => m.Key).ToList()) mine.Remove(old);
            if (!mine.TryGetValue(result.CheckId, out var list))
            {
                if (mine.Count >= CheckDto.MaxPerAgent) return;
                mine[result.CheckId] = list = [];
            }
            list.Add(Clean(agent, result, now));
            list.RemoveAll(r => r.AtUtc < now - LiveSpan);
            if (list.Count > 700) list.RemoveAt(0);
            if (list.Count == 0) mine.Remove(result.CheckId);
        }
    }

    /// <summary>Älteste zuerst.</summary>
    /// <param name="agent">Gerät, das misst.</param>
    public IReadOnlyList<CheckResultEntity> Recent(Guid check, Guid agent, Guid? slot = null)
    {
        if (!_live.TryGetValue(agent, out var mine)) return [];
        lock (mine) return mine.TryGetValue(slot ?? check, out var list) ? [.. list.Where(r => r.AtUtc >= time.GetUtcNow() - LiveSpan)] : [];
    }

    /// <summary>Schickt verbundenen Geräten ihre Checks, wenn sich daran etwas geändert hat. Alle anderen bekommen sie beim nächsten Verbinden.</summary>
    public Task RefreshAsync(BastionDbContext db, CancellationToken ct) => RefreshAsync(db, db.Agents, ct);

    public async Task RefreshAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        Touch();
        await SettleAsync(db, ct);
        var versions = await agents.AsNoTracking().Select(a => new { a.Id, a.AgentVersion, a.SmallJson }).ToListAsync(ct);
        var connected = versions.Where(a => tracker.IsConnected(a.Id) && Supports(a.AgentVersion) && SmallAgents.Measures(a.SmallJson)).Select(a => a.Id).ToList();
        if (connected.Count == 0) return;
        foreach (var (id, checks) in await MeasuredAsync(db, db.Agents.Where(a => connected.Contains(a.Id)), ct))
        {
            var setup = Setup(id, checks);
            if (_sent.TryGetValue(id, out var last) ? last == Fingerprint(setup) : setup.Checks.Count == 0) continue;
            try { await SendAsync(hub.Clients.Group(AgentHub.GroupFor(id)), id, setup); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Checks nicht an {AgentId} geschickt: {Message}", id, ex.Message); }
        }
    }

    /// <summary>Nach jedem Inventar, damit das Gerät auch nach einer Pause den richtigen Stand hat.</summary>
    public async Task SendAsync(BastionDbContext db, IAgentHubClient client, Guid agent, CancellationToken ct) => await SendAsync(client, agent, Setup(agent, (await MeasuredAsync(db, db.Agents.Where(a => a.Id == agent), ct)).GetValueOrDefault(agent) ?? []));

    private async Task SendAsync(IAgentHubClient client, Guid id, CheckSetupDto setup)
    {
        await client.ConfigureChecks(setup);
        _sent[id] = Fingerprint(setup);
    }

    private static string Fingerprint(CheckSetupDto setup) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(setup))));

    // ---------- Ergebnisse ----------

    /// <summary>Speichert Messungen eines Geräts. Schon bekannte, fremde und zu alte fallen weg.</summary>
    /// <param name="agent">Gerät, das gemessen hat.</param>
    /// <param name="server">Bastion hat selbst gemessen. <paramref name="agent"/> ist dann das Gerät oder Netzwerkgerät, um das es geht.</param>
    /// <param name="hold">Eine Selbstheilung läuft: Ein neuer Alarm wartet, bis die nächste Messung zeigt, ob sie geholfen hat.</param>
    /// <returns>So viele sind neu.</returns>
    public async Task<int> StoreAsync(Guid agent, IReadOnlyList<CheckResultDto> results, CancellationToken ct, bool server = false, bool hold = false)
    {
        var now = time.GetUtcNow();
        var limit = retention.Limit(LogRetention.Checks, now);
        var fresh = results.Take(2000).Select(r => Clean(agent, r, now)).Where(r => limit is null || r.AtUtc >= limit).DistinctBy(r => (r.CheckId, r.AtUtc)).OrderBy(r => r.AtUtc).ToList();
        if (fresh.Count == 0) return 0;
        var learned = false;
        var gate = _storing[(uint)agent.GetHashCode() % (uint)_storing.Length];
        await gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            // Checks eines Netzwerkgeräts nimmt nur sein überwachendes Gerät, das Ergebnis gehört aber dem Netzwerkgerät. Bei einem Check aus einem Paket sagt die Kennung, welchem.
            if (!server && fresh.Select(r => r.CheckId).Distinct().ToList() is var given && await db.Checks.CountAsync(c => given.Contains(c.Id), ct) < given.Count)
            {
                var mine = await db.NetworkDevices.Where(d => d.MonitorId == agent).Select(d => d.Id).ToListAsync(ct);
                var packed = mine.Count == 0 ? [] : (await db.Checks.AsNoTracking().Where(c => c.PackageId != null && c.Rollout).Select(c => new CheckEntity { Id = c.Id, Sensor = c.Sensor }).ToListAsync(ct)).Where(ForNetwork).Select(c => c.Id).ToList();
                var slots = packed.SelectMany(c => mine.Select(d => (c, d))).ToDictionary(p => SlotOf(p.c, p.d));
                foreach (var r in fresh) if (slots.TryGetValue(r.CheckId, out var slot)) (r.CheckId, r.DeviceId) = slot;
            }
            var ids = fresh.Select(r => r.CheckId).Distinct().ToList();
            var known = (await db.Checks.AsNoTracking().Where(c => ids.Contains(c.Id) && (c.AgentId == agent || c.PackageId != null && c.Rollout || server && c.M365TenantId == agent || c.NetworkDeviceId != null && (server ? c.NetworkDeviceId == agent : db.NetworkDevices.Any(d => d.Id == c.NetworkDeviceId && d.MonitorId == agent))))
                .Select(c => new { c.Id, Confirm = c.Live ? 1 : c.Confirm, c.Auto, c.NetworkDeviceId, c.Sensor, c.SettingsJson, c.UpdatedUtc, Quiet = c.Silent || !c.Enabled }).ToListAsync(ct)).ToDictionary(c => c.Id);
            fresh.RemoveAll(r => !known.ContainsKey(r.CheckId));
            foreach (var r in fresh) r.DeviceId = known[r.CheckId].NetworkDeviceId ?? r.DeviceId;
            var places = fresh.Select(r => r.DeviceId).Distinct().ToList();
            // Gerade gestartet: Nur von Hand gemessene zählen, einen Alarm lösen auch sie nicht aus.
            var started = delay.Minutes == 0 ? [] : await db.Agents.AsNoTracking().Where(a => places.Contains(a.Id) && a.StartedUtc != null).ToDictionaryAsync(a => a.Id, a => a.StartedUtc!.Value, ct);
            fresh.RemoveAll(r => !r.Manual && started.TryGetValue(r.DeviceId, out var at) && delay.Covers(at, r.AtUtc));
            var maintained = started.Where(d => delay.Until(d.Value, now) is not null).Select(d => d.Key).ToHashSet();
            var differs = (await db.CheckOverrides.AsNoTracking().Where(o => ids.Contains(o.CheckId) && places.Contains(o.AgentId)).ToListAsync(ct)).ToDictionary(o => (o.CheckId, o.AgentId));
            fresh.RemoveAll(r => differs.GetValueOrDefault((r.CheckId, r.DeviceId))?.Removed == true);
            if (fresh.Count == 0) return 0;
            var devices = fresh.Select(r => r.DeviceId).Distinct().ToList();
            var (first, last) = (fresh[0].AtUtc, fresh[^1].AtUtc);
            var there = (await db.CheckResults.AsNoTracking().Where(r => devices.Contains(r.DeviceId) && ids.Contains(r.CheckId) && r.AtUtc >= first && r.AtUtc <= last).Select(r => new { r.CheckId, r.AtUtc }).ToListAsync(ct)).Select(r => (r.CheckId, r.AtUtc)).ToHashSet();
            fresh.RemoveAll(r => there.Contains((r.CheckId, r.AtUtc)));
            if (fresh.Count == 0) return 0;
            var states = await db.CheckStates.Where(s => devices.Contains(s.DeviceId) && ids.Contains(s.CheckId)).ToDictionaryAsync(s => (s.CheckId, s.DeviceId), ct);
            var pinged = fresh.Where(r => known[r.CheckId].Auto).Select(r => r.DeviceId).ToHashSet();
            var network = pinged.Count == 0 ? [] : await db.NetworkDevices.Where(d => pinged.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
            maintained.UnionWith(await MaintainedAsync(db, devices, now, ct));
            // Eine Messung kann noch unterwegs gewesen sein, als jemand stillgelegt hat.
            maintained.UnionWith(await Customers.Commissioning.DevicesAsync(db, devices, ct));
            // Fehlt der Router davor, meldet nur er sich.
            if (fresh.Exists(r => CheckStateEntity.Problem(r.Status))) maintained.UnionWith((await dependencies.NowAsync(db, ct)).Behind.Keys);
            var open = (await db.CheckAlarms.Where(a => a.EndedUtc == null && a.CheckId != null && devices.Contains(a.DeviceId) && ids.Contains(a.CheckId.Value)).ToListAsync(ct)).ToDictionary(a => (a.CheckId!.Value, a.DeviceId));
            var shown = fresh.Where(r => CardCertificate.Shown(r.Detail) is not null && CardCertificate.Uses(sensors.Find(known[r.CheckId].Sensor))).ToList();
            var hosts = shown.Count == 0 ? [] : await db.NetworkDevices.AsNoTracking().Where(d => devices.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Host, ct);
            var cards = shown.Count == 0 ? [] : await db.CheckMemories.Where(m => devices.Contains(m.DeviceId) && ids.Contains(m.CheckId)).ToDictionaryAsync(m => (m.CheckId, m.DeviceId), ct);
            // Merkt sich das Zertifikat der Karte. Nachgereichtes und Messungen von vor der letzten Änderung am Check können noch eine andere Karte meinen.
            CardCertificate? Remember(CheckResultEntity r)
            {
                var check = known[r.CheckId];
                if (r.Late || r.AtUtc < check.UpdatedUtc || !shown.Contains(r)) return null;
                var (settings, row) = (new CheckEntity { SettingsJson = check.SettingsJson }.Settings, cards.GetValueOrDefault((r.CheckId, r.DeviceId)));
                var (before, pinned) = (CardCertificate.Read(row?.Json), CardCertificate.Fixed(settings));
                var after = CardCertificate.After(before, CardCertificate.Place(sensors.Find(check.Sensor)!, settings, hosts.GetValueOrDefault(r.DeviceId) ?? "localhost"), CardCertificate.Shown(r.Detail)!, pinned, r.AtUtc);
                if (after == before) return after;
                if (row is null) db.CheckMemories.Add(cards[(r.CheckId, r.DeviceId)] = row = new() { CheckId = r.CheckId, DeviceId = r.DeviceId });
                row.Json = after.Write();
                learned |= pinned is null && (after.Known != before?.Known || after.At != before?.At);
                return after;
            }
            foreach (var result in fresh)
            {
                db.CheckResults.Add(result);
                var (check, key) = (known[result.CheckId], (result.CheckId, result.DeviceId));
                if (!states.TryGetValue(key, out var state)) db.CheckStates.Add(states[key] = state = new() { CheckId = result.CheckId, DeviceId = result.DeviceId, Status = CheckStateEntity.Pending, SinceUtc = result.AtUtc });
                var before = state.Measured;
                // Ein anderes Zertifikat muss jemand bestätigen. Darauf wartet niemand eine zweite Messung lang.
                var other = result.AtUtc >= state.AtUtc && Remember(result) is { Offered: not null } card ? card : null;
                if (!Apply(state, result, other is null ? check.Confirm : 1)) continue;
                var alarm = open.GetValueOrDefault(key);
                // Bestätigt hat jemand höchstens das, was vorher war.
                if (other?.OfferedUtc == result.AtUtc) alarm?.Reopen();
                if (Judge(alarm, state, before, result, hold || check.Quiet || differs.GetValueOrDefault(key) is { } own && (own.Silent || own.Paused) || maintained.Contains(result.DeviceId)) is { } raised) db.CheckAlarms.Add(open[key] = raised);
                else if (alarm?.EndedUtc is not null) open.Remove(key);
                if (check.Auto && network.TryGetValue(result.DeviceId, out var target)) NetworkDevices.NetworkDeviceMonitor.Pinged(target, state, result);
            }
            await db.SaveChangesAsync(ct);
        }
        finally { gate.Release(); }
        // Ab jetzt meldet sich das Gerät nur noch an, wenn die Karte dasselbe zeigt.
        if (learned)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            await RefreshAsync(db, db.Agents.Where(a => a.Id == agent), ct);
        }
        return fresh.Count;
    }

    private static CheckResultEntity Clean(Guid agent, CheckResultDto r, DateTimeOffset now)
    {
        // Geht die Uhr des Geräts vor, stünde die Messung sonst für immer als neueste da. Auf Millisekunden, so genau speichert auch die Datenbank verlässlich.
        var at = r.AtUtc > now ? now : r.AtUtc.ToUniversalTime();
        var message = (CleanText.Of(r.Message) ?? "").Trim();
        return new()
        {
            CheckId = r.CheckId, DeviceId = agent, AtUtc = new DateTimeOffset(at.Ticks - at.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero),
            Status = (short)(r.Status is >= 0 and <= 4 ? r.Status : (int)SensorStatus.Unknown), Message = message.Length > CheckDto.MaxMessage ? message[..CheckDto.MaxMessage] : message,
            ValuesJson = CheckEntity.Write((r.Values ?? new Dictionary<string, double>()).Where(v => v.Key.Length <= 32 && double.IsFinite(v.Value)).Take(20).ToDictionary(v => v.Key, v => v.Value)),
            DurationMs = Math.Max(0, r.DurationMs), Manual = r.Manual, Late = now - at > LateAfter, Detail = CheckDto.CutDetail(CleanText.Of(r.Detail)),
        };
    }

    /// <summary>Was erst so lange nach der Messung ankommt, ist nachgereicht.</summary>
    internal static readonly TimeSpan LateAfter = TimeSpan.FromMinutes(15);

    /// <summary>Übernimmt eine Messung in den letzten Stand. Ein schlechter Status gilt erst nach so vielen Messungen in Folge, wie eingestellt ist, ein guter sofort.</summary>
    /// <returns>false = es gibt schon eine neuere, diese gehört nur in den Verlauf.</returns>
    internal static bool Apply(CheckStateEntity state, CheckResultEntity result, int confirm)
    {
        if (result.AtUtc < state.AtUtc) return false;
        var good = result.Status == (int)SensorStatus.Ok;
        state.Streak = good ? 0 : state.Streak + 1;
        var status = good || state.Streak >= confirm ? result.Status : state.Status;
        if (status != state.Status) state.SinceUtc = result.AtUtc;
        (state.Status, state.Measured, state.Message, state.ValuesJson, state.DurationMs, state.AtUtc) = (status, result.Status, result.Message, result.ValuesJson, result.DurationMs, result.AtUtc);
        return true;
    }

    /// <summary>
    /// Was die neueste Messung für den Alarm heißt. Ein echter Befund (Warnung, Kritisch) öffnet ihn sofort. Ließ sich der Check nur nicht bewerten, zum Beispiel wegen einer
    /// Zeitüberschreitung, erst beim zweiten Mal in Folge. Das erste gute Ergebnis schließt ihn.
    /// </summary>
    /// <param name="alarm">Offener Alarm oder null. Er wird geändert.</param>
    /// <param name="state">Stand nach dieser Messung, siehe <see cref="Apply"/>.</param>
    /// <param name="before">Status der Messung davor.</param>
    /// <param name="quiet">Der Check löst gerade nichts aus: Alarm ausgeschaltet oder Gerät in Wartung.</param>
    /// <returns>Neuer Alarm oder null.</returns>
    internal static CheckAlarmEntity? Judge(CheckAlarmEntity? alarm, CheckStateEntity state, short before, CheckResultEntity result, bool quiet)
    {
        var unclear = result.Status == (short)SensorStatus.Unknown;
        if (!CheckStateEntity.Problem(result.Status))
        {
            if (alarm is not null && result.AtUtc >= alarm.StartedUtc) alarm.EndedUtc = result.AtUtc;
            return null;
        }
        // Nachgereichtes sagt, was damals war. Ob es noch so ist, zeigt erst die nächste Messung.
        if (result.Late || !CheckStateEntity.Problem(state.Status)) return null;
        if (alarm is null)
            return quiet || unclear && state.Streak < 2 ? null : new() { CheckId = result.CheckId, DeviceId = result.DeviceId, Status = state.Status, Unclear = unclear, StartedUtc = state.SinceUtc };
        var changed = false;
        if (Rank(state.Status) > Rank(alarm.Status)) (alarm.Status, changed) = (state.Status, true);
        // Auch hier zählt ein einzelner Aussetzer nicht.
        if (unclear != alarm.Unclear && (!unclear || before == result.Status)) (alarm.Unclear, changed) = (unclear, true);
        if (changed) alarm.Reopen();
        return null;
        static int Rank(short s) => s switch { (short)SensorStatus.Error => 2, (short)SensorStatus.Warning => 1, _ => 0 };
    }

    /// <summary>Geräte und Netzwerkgeräte, die selbst oder über Standort oder Kunde in Wartung sind.</summary>
    public static async Task<HashSet<Guid>> MaintainedAsync(BastionDbContext db, IReadOnlyCollection<Guid>? devices, DateTimeOffset now, CancellationToken ct)
    {
        var agents = db.Agents.Where(a => a.MaintenanceUntilUtc > now || a.Site!.MaintenanceUntilUtc > now || a.Site.Customer!.MaintenanceUntilUtc > now).Select(a => a.Id);
        var networks = db.NetworkDevices.Where(d => d.MaintenanceUntilUtc > now || d.Site!.MaintenanceUntilUtc > now || d.Customer!.MaintenanceUntilUtc > now).Select(d => d.Id);
        var tenants = db.M365Tenants.Where(t => t.Customer!.MaintenanceUntilUtc > now).Select(t => t.Id);
        if (devices is not null) (agents, networks, tenants) = (agents.Where(id => devices.Contains(id)), networks.Where(id => devices.Contains(id)), tenants.Where(id => devices.Contains(id)));
        return [.. await agents.ToListAsync(ct), .. await networks.ToListAsync(ct), .. await tenants.ToListAsync(ct)];
    }

    /// <summary>Schließt Alarme von Checks, die es am Gerät nicht mehr gibt, die ausgeschaltet sind oder keinen Alarm mehr auslösen sollen. Eine Wartung ändert daran nichts.</summary>
    /// <returns>So viele wurden geschlossen.</returns>
    public async Task<int> SettleAsync(BastionDbContext db, CancellationToken ct)
    {
        var open = await db.CheckAlarms.AsNoTracking().Where(a => a.EndedUtc == null && a.CheckId != null).Select(a => new { a.Id, Check = a.CheckId!.Value, a.DeviceId }).ToListAsync(ct);
        if (open.Count == 0) return 0;
        var devices = open.Select(a => a.DeviceId).Distinct().ToList();
        var alive = (await ForAsync(db, db.Agents.Where(a => devices.Contains(a.Id)), ct)).Select(d => (d.Key, d.Value))
            .Concat((await ForNetworkAsync(db, db.NetworkDevices.Where(d => devices.Contains(d.Id)), ct)).Select(d => (d.Key, Value: d.Value.Checks)))
            .Concat((await ForTenantsAsync(db, db.M365Tenants.Where(t => devices.Contains(t.Id)), ct)).Select(d => (d.Key, d.Value)))
            .SelectMany(d => d.Value.Where(c => c is { Counts: true, Silent: false }).Select(c => (c.Check.Id, d.Key))).ToHashSet();
        var over = open.Where(a => !alive.Contains((a.Check, a.DeviceId))).Select(a => a.Id).ToList();
        var now = time.GetUtcNow();
        return over.Count == 0 ? 0 : await db.CheckAlarms.Where(a => over.Contains(a.Id) && a.EndedUtc == null).ExecuteUpdateAsync(s => s.SetProperty(a => a.EndedUtc, now), ct);
    }

    /// <summary>Was die Anzeige außer dem letzten Stand noch braucht, um Alarm und „Ohne Alarm“ zu unterscheiden.</summary>
    /// <param name="Open">Offener Alarm je Check.</param>
    /// <param name="Closed">Wann der letzte zu Ende ging.</param>
    /// <param name="Behind">Das Gerät davor fehlt gerade, deshalb meldet dieses nichts.</param>
    public sealed record AlarmFacts(IReadOnlyDictionary<Guid, CheckAlarmEntity> Open, IReadOnlyDictionary<Guid, DateTimeOffset> Closed, bool Maintenance, string? Behind = null);

    public async Task<AlarmFacts> AlarmsAsync(BastionDbContext db, Guid device, CancellationToken ct) => new(
        await db.CheckAlarms.AsNoTracking().Where(a => a.DeviceId == device && a.EndedUtc == null && a.CheckId != null).ToDictionaryAsync(a => a.CheckId!.Value, ct),
        await db.CheckAlarms.AsNoTracking().Where(a => a.DeviceId == device && a.EndedUtc != null && a.CheckId != null).GroupBy(a => a.CheckId!.Value).Select(g => new { g.Key, At = g.Max(a => a.EndedUtc!.Value) }).ToDictionaryAsync(g => g.Key, g => g.At, ct),
        (await MaintainedAsync(db, [device], time.GetUtcNow(), ct)).Count > 0, (await dependencies.NowAsync(db, ct)).Behind.GetValueOrDefault(device)?.Reason);

    /// <summary>Schlimmster Stand aller Checks mit einem Alarm für den Punkt am Reiter: bad, warn oder null. Bestätigte und zurückgestellte zählen nicht (ab 0.79.0).</summary>
    public static string? DotOf(IEnumerable<DeviceCheck> checks, IReadOnlyDictionary<Guid, CheckStateEntity> states, AlarmFacts alarms, DateTimeOffset now)
    {
        var worst = checks.Where(c => c is { Counts: true, Silent: false, Waits: false } && alarms.Open.TryGetValue(c.Check.Id, out var alarm) && !alarm.Handled(now)).Select(c => states.GetValueOrDefault(c.Check.Id)?.Status ?? 0).ToList();
        return worst.Contains((int)SensorStatus.Error) ? "bad" : worst.Any(CheckStateEntity.Problem) ? "warn" : null;
    }

    public static async Task<Dictionary<Guid, CheckStateEntity>> StatesAsync(BastionDbContext db, Guid device, CancellationToken ct)
        => await db.CheckStates.AsNoTracking().Where(s => s.DeviceId == device).ToDictionaryAsync(s => s.CheckId, ct);

    // ---------- Ändern ----------

    /// <summary>Was die Einzelansicht zum Zertifikat der Karte zeigt.</summary>
    /// <param name="Fixed">Im Check fest eingetragen, dort ändert man es auch.</param>
    /// <param name="Offered">Die Karte zeigt dieses andere, bestätigt hat es noch niemand.</param>
    public sealed record CertificateView([property: AsIs] string Known, DateTimeOffset? Since, [property: AsIs] string? By, bool Fixed, [property: AsIs] string? Offered, DateTimeOffset? OfferedAt);

    public CertificateView? CertificateOf(DeviceCheck c)
    {
        if (sensors.Find(c.Check.Sensor) is not { } sensor || !CardCertificate.Uses(sensor)) return null;
        var (settings, card) = (c.Check.Settings, c.Certificate);
        if (card?.At != CardCertificate.Place(sensor, settings, c.Host)) card = null;
        var pinned = CardCertificate.Fixed(settings) is { } text ? CardCertificate.Clean(text) ?? text : null;
        if ((pinned ?? card?.Known) is not { } known) return null;
        var offered = card?.Offered == known ? null : card?.Offered;
        return new(known, pinned is null ? card?.SinceUtc : null, pinned is null ? card?.By : null, pinned is not null, offered, offered is null ? null : card!.OfferedUtc);
    }

    /// <summary>Für „Jetzt testen“ mit den Angaben im Dialog. Passt die Adresse nicht mehr, zählt es dort nicht.</summary>
    public static async Task<CardCertificate?> CardAsync(BastionDbContext db, Guid? check, Guid device, CancellationToken ct)
        => check is null ? null : CardCertificate.Read(await db.CheckMemories.AsNoTracking().Where(m => m.CheckId == check && m.DeviceId == device).Select(m => m.Json).FirstOrDefaultAsync(ct));

    /// <param name="certificate">Genau das, das die Karte zuletzt gezeigt hat, oder null: Bastion vergisst das gemerkte und nimmt das nächste.</param>
    /// <returns>false = inzwischen ist es ein anderes oder gar keins mehr.</returns>
    public async Task<bool> SetCertificateAsync(BastionDbContext db, DeviceCheck c, Guid device, string? certificate, string by, CancellationToken ct)
    {
        if (CertificateOf(c) is not { Fixed: false } shown || certificate is not null && shown.Offered != certificate) return false;
        if (await db.CheckMemories.FirstOrDefaultAsync(m => m.CheckId == c.Check.Id && m.DeviceId == device, ct) is not { } row || CardCertificate.Read(row.Json) is not { } card) return false;
        if (certificate is null) db.CheckMemories.Remove(row);
        else if (card.Offered != certificate) return false;
        else row.Json = new CardCertificate(card.At, certificate, time.GetUtcNow(), by).Write();
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Angaben aus dem Dialog.</summary>
    /// <param name="Limits">Nur eingeschaltete Grenzwerte.</param>
    /// <param name="Detach">Der Check kommt aus einem Paket und wird mit diesen Angaben davon abgekoppelt (ab 0.79.0).</param>
    public sealed record Input(Guid? Id, string? Sensor, string? Name, int IntervalSeconds, Dictionary<string, string>? Settings, Dictionary<string, double>? Limits, int Confirm = 1, bool Enabled = true, Guid? Branch = null, bool Silent = false, int[]? DailyAt = null, bool CatchUp = true, bool Live = false, bool Rollout = true, bool Detach = false);

    /// <summary>Prüft die Angaben und schreibt sie in den Check.</summary>
    /// <returns>Problem in Worten oder null.</returns>
    public string? Fill(CheckEntity check, Input input)
    {
        if (sensors.Find(input.Sensor ?? check.Sensor) is not { } sensor) return "Diesen Sensor gibt es nicht.";
        if (M365Sensor.Is(sensor.Id) != (check.M365TenantId is not null)) return check.M365TenantId is null ? M365Sensor.WrongPlace : M365Sensor.OnlyHere;
        if (!CheckSecrets.Any(sensor)) return Fill(sensor, check, input);
        // Ein ausgeschalteter Check darf auf ein Skript warten, das noch niemand freigegeben hat, zum Beispiel aus der Community.
        var waits = !input.Enabled && sensor.Id == ScriptChecks.SensorId && scripts.Find(input.Settings?.GetValueOrDefault(ScriptChecks.ScriptField)) is { Definition: null };
        var (hidden, problem) = waits ? ([], null) : Hide(sensor, input.Settings ?? []);
        if ((problem ?? Fill(CheckSecrets.Open(sensor), check, input)) is { } wrong) return wrong;
        check.Settings = check.Settings.Concat(hidden).ToDictionary(s => s.Key, s => s.Value);
        return null;
    }

    /// <summary>Was der Check prüft: die Adresse, bei Checks mit einem Skript oder einer SNMP-Vorlage deren Name.</summary>
    public string? SubjectOf(SensorManifest? sensor, CheckEntity c) => c.Sensor == ScriptChecks.SensorId ? scripts.Find(c.Settings.GetValueOrDefault(ScriptChecks.ScriptField))?.Name
        : c.Sensor == SnmpTemplateSensor.SensorId ? templates.Find(c.Settings.GetValueOrDefault(SnmpTemplateSensor.TemplateField))?.Name : CheckViews.Subject(sensor, c);

    private (Dictionary<string, string> Hidden, string? Problem) Hide(SensorManifest sensor, IReadOnlyDictionary<string, string> settings) => sensor.Id == ScriptChecks.SensorId ? scripts.SealCheck(settings) : secrets.Seal(sensor, settings);

    /// <summary>Verschlüsselt die Kennwörter, bevor die Angaben im Editor eines Pakets auf das Speichern warten.</summary>
    public (Dictionary<string, string>? Settings, string? Problem) Seal(Input input)
    {
        if (sensors.Find(input.Sensor) is not { } sensor) return (null, "Diesen Sensor gibt es nicht.");
        var (hidden, problem) = Hide(sensor, input.Settings ?? []);
        return problem is null ? ((CheckSecrets.Strip(sensor, input.Settings) ?? []).Concat(hidden).ToDictionary(s => s.Key, s => s.Value), null) : (null, problem);
    }

    internal static string? Fill(SensorManifest sensor, CheckEntity check, Input input)
    {
        var name = (CleanText.Of(input.Name) ?? "").Trim();
        if (name.Length is 0 or > 100) return name.Length == 0 ? "Bitte einen Namen angeben." : "Der Name darf höchstens 100 Zeichen haben.";
        if (input.IntervalSeconds is < CheckDto.MinInterval or > CheckDto.MaxInterval) return "Das Intervall muss zwischen einer Minute und 7 Tagen liegen.";
        var times = input.DailyAt?.Distinct().Order().ToArray();
        if (times is { Length: 0 } || times?.Any(t => t is < 0 or >= 24 * 60) == true) return "Bitte eine gültige Uhrzeit angeben.";
        if (times?.Length > CheckDto.MaxTimes) return $"Möglich sind höchstens {CheckDto.MaxTimes} Uhrzeiten am Tag.";
        if (input.Confirm is < 1 or > 20) return "Gemeldet wird nach 1 bis 20 Messungen in Folge.";
        var (settings, problem) = SensorRules.Settings(sensor, input.Settings ?? []);
        if (problem is not null) return problem;
        (var limits, problem) = SensorRules.Limits(sensor, input.Limits ?? []);
        if (problem is not null) return problem;
        (check.Sensor, check.Name, check.IntervalSeconds, check.Confirm, check.Enabled, check.Silent, check.Settings, check.Limits) = (sensor.Id, name, input.IntervalSeconds, input.Confirm, input.Enabled, input.Silent, settings, limits);
        (check.DailyAt, check.CatchUp) = (times, times is null || input.CatchUp);
        check.Live = input.Live;
        check.Rollout = input.Rollout || check.PackageId is null;
        if (check.Live) (check.DailyAt, check.IntervalSeconds) = (null, 60);
        else if (times is not null) check.IntervalSeconds = 60 * times.Select((t, i) => (i == 0 ? times[^1] - 24 * 60 : times[i - 1]) is var before ? t - before : 0).Max();
        return null;
    }

    public async Task<CheckOverrideEntity> OverrideAsync(BastionDbContext db, Guid check, Guid agent, string by, CancellationToken ct)
    {
        if (await db.CheckOverrides.FirstOrDefaultAsync(o => o.CheckId == check && o.AgentId == agent, ct) is not { } row) db.CheckOverrides.Add(row = new() { CheckId = check, AgentId = agent });
        (row.AtUtc, row.By) = (time.GetUtcNow(), by);
        return row;
    }

    /// <summary>Macht aus dem Check eines Pakets einen eigenen des Geräts, samt seinem Verlauf. Das Paket lässt dieses Gerät dafür aus.</summary>
    /// <param name="input">Gleich mit neuen Angaben. Passt daran etwas nicht, bleibt alles, wie es ist.</param>
    /// <returns>Der eigene Check oder das Problem in Worten.</returns>
    public async Task<(CheckEntity? Own, string? Problem)> DetachAsync(BastionDbContext db, DeviceCheck source, Guid agent, string by, CancellationToken ct, Input? input = null, bool network = false)
    {
        var (old, now) = (source.Check, time.GetUtcNow());
        var own = new CheckEntity
        {
            Id = Guid.CreateVersion7(), AgentId = network ? null : agent, NetworkDeviceId = network ? agent : null, Sensor = old.Sensor, Name = old.Name, IntervalSeconds = old.IntervalSeconds, Live = old.Live, DailyAt = old.DailyAt, CatchUp = old.CatchUp, SettingsJson = old.SettingsJson, LimitsJson = old.LimitsJson, Confirm = old.Confirm,
            Enabled = source.Enabled, Silent = source.Silent, DetachedFrom = source.Package!.Name, DetachedCheckId = old.Id, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by,
        };
        if (input is not null && Fill(own, input) is { } problem) return (null, problem);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Checks.Add(own);
        (await OverrideAsync(db, old.Id, agent, by, ct)).Removed = true;
        await db.SaveChangesAsync(ct);
        await MoveAsync(db, agent, old.Id, own.Id, ct);
        await transaction.CommitAsync(ct);
        return (own, null);
    }

    /// <summary>Ersetzt einen abgekoppelten Check wieder durch den aus dem Paket. Der Verlauf geht mit.</summary>
    public static async Task AttachAsync(BastionDbContext db, Guid own, Guid package, Guid agent, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await MoveAsync(db, agent, own, package, ct);
        await db.CheckOverrides.Where(o => o.CheckId == package && o.AgentId == agent).ExecuteDeleteAsync(ct);
        await db.Checks.Where(c => c.Id == own && (c.AgentId == agent || c.NetworkDeviceId == agent)).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task MoveAsync(BastionDbContext db, Guid agent, Guid from, Guid to, CancellationToken ct)
    {
        // Am Ziel kann noch etwas liegen, wenn eine Messung unterwegs war.
        await db.CheckResults.Where(r => r.CheckId == to && r.DeviceId == agent && db.CheckResults.Any(x => x.CheckId == from && x.DeviceId == agent && x.AtUtc == r.AtUtc)).ExecuteDeleteAsync(ct);
        if (await db.CheckStates.AnyAsync(s => s.CheckId == from && s.DeviceId == agent, ct)) await db.CheckStates.Where(s => s.CheckId == to && s.DeviceId == agent).ExecuteDeleteAsync(ct);
        await db.CheckResults.Where(r => r.CheckId == from && r.DeviceId == agent).ExecuteUpdateAsync(s => s.SetProperty(r => r.CheckId, to), ct);
        await db.CheckAlarms.Where(a => a.CheckId == from && a.DeviceId == agent).ExecuteUpdateAsync(s => s.SetProperty(a => a.CheckId, to), ct);
        await db.CheckStates.Where(r => r.CheckId == from && r.DeviceId == agent).ExecuteUpdateAsync(s => s.SetProperty(r => r.CheckId, to), ct);
        // Das gemerkte Zertifikat gehört zur Karte, nicht zum Paket. Welche Adresse gemeint ist, steht dabei.
        if (!await db.CheckMemories.AnyAsync(m => m.CheckId == from && m.DeviceId == agent, ct)) return;
        await db.CheckMemories.Where(m => m.CheckId == to && m.DeviceId == agent).ExecuteDeleteAsync(ct);
        await db.CheckMemories.Where(m => m.CheckId == from && m.DeviceId == agent).ExecuteUpdateAsync(s => s.SetProperty(m => m.CheckId, to), ct);
    }

    /// <summary>Unterschiede zweier Checks in Worten, für die Vorschau und den Activity Feed.</summary>
    public IReadOnlyList<(string What, string From, string To)> Compare(CheckEntity from, CheckEntity to)
    {
        List<(string, string, string)> list = [];
        void Add(string what, string a, string b) { if (a != b) list.Add((what, a.Length == 0 ? "–" : a, b.Length == 0 ? "–" : b)); }
        Add("Name", from.Name, to.Name);
        Add("Ausführungs-Takt", Every(from, all: true), Every(to, all: true));
        if (from.DailyAt is not null && to.DailyAt is not null) Add("Verpasstes nachholen", from.CatchUp ? "an" : "aus", to.CatchUp ? "an" : "aus");
        if (sensors.Find(to.Sensor) is { } sensor)
        {
            string Value(SensorField f, CheckEntity c) => c.Settings.GetValueOrDefault(f.Key) is not { Length: > 0 } v ? "" : sensor.Id == ScriptChecks.SensorId ? scripts.Find(v)?.Name ?? v : f.Key == SnmpTemplateSensor.TemplateField && sensor.Id == SnmpTemplateSensor.SensorId ? templates.Find(v)?.Name ?? v : f.Type switch { "switch" => v == "true" ? "an" : "aus", "choice" => f.Choices?.FirstOrDefault(x => x.Value == v)?.Label ?? v, _ => f.Unit is { } unit ? $"{v} {unit}" : v };
            foreach (var f in sensor.Fields)
                if (!f.Secret) Add(f.Label, Value(f, from), Value(f, to));
                else if (Value(f, from) is var a && Value(f, to) is var b && a != b) list.Add(CheckSecrets.Changes(f, a, b));
            string Limit(SensorLimit l, CheckEntity c) => c.Limits.TryGetValue(l.Key, out var v) ? $"{SensorRules.Number(v)} {sensor.Values.FirstOrDefault(x => x.Key == l.Value)?.Unit}".Trim() : "aus";
            foreach (var l in sensor.Limits) Add(l.Label, Limit(l, from), Limit(l, to));
        }
        Add("Melden nach", Times(from.Confirm), Times(to.Confirm));
        Add("Alarm", from.Silent ? "aus" : "an", to.Silent ? "aus" : "an");
        return list;
        static string Times(int n) => n == 1 ? "1 Messung" : $"{n} Messungen in Folge";
    }

    /// <summary>„alle 15 min“</summary>
    public static string Every(CheckEntity c, bool all = false) => c.Live ? "Live" : c.DailyAt is not { } at ? Every(c.IntervalSeconds)
        : at.Length > 2 && !all ? $"{at.Length}× täglich" : $"täglich um {string.Join(", ", at.Select(m => $"{m / 60:00}:{m % 60:00}"))}";
    private static string Every(int seconds) => seconds % 86400 == 0 ? seconds == 86400 ? "alle 24 h" : $"alle {seconds / 86400} Tage" : seconds % 3600 == 0 ? seconds == 3600 ? "stündlich" : $"alle {seconds / 3600} h" : seconds % 60 == 0 ? $"alle {seconds / 60} min" : $"alle {seconds} s";
}

/// <summary>Zuweisungen können sich ändern, ohne dass jemand die Checks anfasst, zum Beispiel weil ein Gerät ein Tag bekommt oder ein Zeitfenster beginnt. Ebenso das überwachende Gerät eines Netzwerkgeräts.</summary>
public sealed class CheckRefreshService(IServiceScopeFactory scopes, CheckService checks, StartDelay delay, TimeProvider time, ILogger<CheckRefreshService> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) => Task.WhenAll(RefreshAsync(ct), WaitedAsync(ct));

    /// <summary>Ist die Wartezeit nach dem Start eines Geräts vorbei, bekommt es seine Checks.</summary>
    private async Task WaitedAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), time);
        var last = time.GetUtcNow();
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                var (from, to) = (last - delay.Wait, time.GetUtcNow() is var now ? now - delay.Wait : default);
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                var ready = await db.Agents.AsNoTracking().Where(a => a.StartedUtc > from && a.StartedUtc <= to).Select(a => a.Id).ToListAsync(ct);
                if (ready.Count > 0) await checks.RefreshAsync(db, db.Agents.Where(a => ready.Contains(a.Id)), ct);
                last = now;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Checks nach dem Gerätestart nicht verteilt"); }
        }
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), time);
        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await checks.RefreshAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Checks nicht ausgewertet"); }
        }
    }
}
