using System.Diagnostics.CodeAnalysis;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Bestätigt oder zurückgestellt.</summary>
/// <param name="Kind">ack oder snoozed</param>
public sealed record AlarmHandling(string Kind, string By, DateTimeOffset At, DateTimeOffset? Until, [property: AsIs] string? Note)
{
    /// <returns>null = noch niemand hat sich darum gekümmert.</returns>
    public static AlarmHandling? Of(CheckAlarmEntity? alarm, DateTimeOffset now) => alarm is null || !alarm.Handled(now) ? null : new(alarm.SnoozeUntilUtc is null ? "ack" : "snoozed", alarm.HandledBy ?? "", alarm.HandledUtc!.Value, alarm.SnoozeUntilUtc, alarm.HandledNote);
}

/// <summary>Ein Check an einem Gerät auf der Seite „Alarme“.</summary>
/// <param name="Severity">bad, warn, ok, silent (schlecht, aber ohne Alarm), never (noch kein Ergebnis) oder off</param>
/// <param name="Status">Kürzel wie am Gerät, siehe <see cref="CheckViews.Shown"/>.</param>
/// <param name="Reason">Bei „Ohne Alarm“: warum.</param>
/// <param name="Agent">Gerät oder Netzwerkgerät, zu dem der Check gehört.</param>
/// <param name="Since">Beginn der Störung, sonst seit wann der Status gilt.</param>
/// <param name="Net">Netzwerkgerät. <paramref name="Online"/> heißt dann: Das überwachende Gerät kann messen.</param>
/// <param name="Contact">Kein Check, sondern ein Gerät, das sich gerade nicht meldet.</param>
/// <param name="Times">So oft gab es in den letzten 30 Tagen einen Alarm.</param>
public sealed record AlarmRow(Guid Id, Guid Agent, string Name, string Sensor, string SensorTitle, string? Address, string Severity, string Status, string? Reason, string Measured, string Message, DateTimeOffset? At, DateTimeOffset? Since,
    [property: AsIs] string Device, string? Customer, Guid? CustomerId, string? Site, Guid? SiteId, string Kind, string KindTitle, bool Online, bool Net, bool Contact, bool Enabled, bool Silent, bool SilentInPackage, bool Edit, string? Problem, int Times, AlarmHandling? State)
{
    /// <summary>Takt des Checks, null bei „Letzter Kontakt“. <see cref="Rhythm"/> nennt alle Uhrzeiten, wenn es viele sind.</summary>
    public string? Every { get; init; }
    public string? Rhythm { get; init; }
    public bool Live { get; init; }
    /// <summary>Beim gleichen Alarm hat schon jemand notiert, was geholfen hat (ab 0.114.0).</summary>
    public bool Solved { get; init; }
    /// <summary>Gehört zu einem Microsoft 365 und nicht zu einem Gerät (ab 0.115.0). <see cref="Agent"/> ist dann dessen Kennung.</summary>
    public bool Cloud { get; init; }
    /// <summary>Seite des Geräts, des Netzwerkgeräts oder des Microsoft 365.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Page => $"{(Cloud ? "/m365" : Net ? "/network-devices" : "/devices")}/{Agent}";
    /// <summary>Öffnet dort gleich den Check.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Href => Contact ? Page : Net ? $"{Page}?check={Id}" : $"{Page}?tab=checks&check={Id}";
    /// <summary>Abstand in Sekunden zum Sortieren, „Live“ zuerst.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Interval { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> CustomerTags { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> DeviceTags { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore] public bool Bad => Severity is "bad" or "warn";
    /// <summary>open, ack oder snoozed. Leer = kein Alarm.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Situation => !Bad ? "" : State?.Kind ?? "open";
}

/// <summary>So viele Checks eines Geräts sind je Zustand, dazu ihre Namen für den Hinweis beim Darüberfahren. Deaktivierte zählen nicht.</summary>
/// <param name="Count">Schlüssel wie <see cref="AlarmRow.Severity"/>, dazu <see cref="Handled"/>: bestätigt oder zurückgestellt. Diese zählen weder als Alarm noch als OK.</param>
/// <param name="Names">Höchstens <see cref="MaxNames"/> je Zustand, zu allem außer „OK“.</param>
public sealed record CheckCounts(IReadOnlyDictionary<string, int> Count, IReadOnlyDictionary<string, IReadOnlyList<string>> Names)
{
    public const string Handled = "handled";
    public const int MaxNames = 8;

    /// <returns>null = kein Check, der zählt.</returns>
    public static CheckCounts? Of(IEnumerable<(string Severity, string Name)> checks)
    {
        var groups = checks.Where(c => c.Severity != "off").ToLookup(c => c.Severity, c => c.Name);
        return groups.Count == 0 ? null : new(groups.ToDictionary(g => g.Key, g => g.Count()),
            groups.Where(g => g.Key != "ok").ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Order(StringComparer.CurrentCultureIgnoreCase).Take(MaxNames)]));
    }
}

/// <summary>
/// Stand aller Checks (ab 0.76.0). Welche Checks auf welchem Gerät laufen, hängt an Paketen und Zuweisungen und ist bei vielen Geräten teuer auszurechnen. Das merkt sich diese
/// Klasse, bis sich daran etwas ändert, höchstens aber eine Minute. Ergebnisse kommen immer frisch aus der Datenbank.
/// </summary>
public sealed class AlarmBoard(CheckService checks, AgentConnectionTracker tracker, OfflineSettings offline, TimeProvider time, Topology.Dependencies dependencies)
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);
    /// <summary>Steht in Zeilen „Letzter Kontakt“ an Stelle eines Checks.</summary>
    public static readonly Guid Contact = new("00000000-0000-0000-0000-0000000c0de0");
    public const string ContactSensor = "contact";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Known? _known;

    private sealed record Known(int Version, DateTimeOffset At, Dictionary<Guid, List<DeviceCheck>> Checks);

    private async Task<Dictionary<Guid, List<DeviceCheck>>> ChecksAsync(BastionDbContext db, CancellationToken ct)
    {
        bool Usable([NotNullWhen(true)] Known? k) => k is not null && k.Version == checks.Version && time.GetUtcNow() - k.At < Fresh;
        if (_known is var known && Usable(known)) return known.Checks;
        await _gate.WaitAsync(ct);
        try
        {
            if (_known is var again && Usable(again)) return again.Checks;
            var version = checks.Version;
            var all = await checks.ForAsync(db, db.Agents, ct);
            foreach (var id in all.Where(p => p.Value.Count == 0).Select(p => p.Key).ToList()) all.Remove(id);
            _known = new(version, time.GetUtcNow(), all);
            return all;
        }
        finally { _gate.Release(); }
    }

    /// <param name="edit">Darf der Benutzer die Checks dieses Kunden ändern?</param>
    /// <param name="clouds">Diese Microsoft 365 auch, null = keins.</param>
    public async Task<List<AlarmRow>> RowsAsync(BastionDbContext db, IQueryable<AgentEntity> agents, IQueryable<NetworkDeviceEntity> networks, Func<Guid?, bool> edit, CancellationToken ct, IQueryable<M365TenantEntity>? clouds = null)
    {
        var all = await ChecksAsync(db, ct);
        var now = time.GetUtcNow();
        var devices = await agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new
        {
            a.Id, a.Hostname, a.OsPlatform, Type = a.DeviceTypeOverride ?? a.DeviceType, a.Tags, a.SiteId, Site = a.Site == null ? null : a.Site.Name, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId,
            Customer = a.Site == null ? null : a.Site.Customer!.Name, CustomerTags = a.Site == null ? null : a.Site.Customer!.Tags,
            a.LastSeenUtc, a.ShutdownKind, a.ShutdownUtc, a.OfflineMonitoring, a.DeviceType, a.DeviceTypeOverride,
        }).ToListAsync(ct);
        // Über einzelne Geräte nur bei wenigen, sonst ist die ganze Tabelle schneller.
        networks = networks.Where(n => n.Online == false || db.Checks.Any(c => c.NetworkDeviceId == n.Id));
        var network = await networks.AsNoTracking().Select(n => new { n.Id, n.Name, n.Online, n.LastSeenUtc, Asked = n.Ping || n.Snmp || n.Tr064 || n.Ssh || n.Rest || n.Vmware, n.OfflineMonitoring, n.Tags, n.SiteId, Site = n.Site == null ? null : n.Site.Name, n.CustomerId, Customer = n.Customer!.Name, CustomerTags = n.Customer.Tags }).ToListAsync(ct);
        var tenants = clouds is null ? [] : await clouds.AsNoTracking().Select(t => new { t.Id, t.Name, t.CustomerId, Customer = t.Customer!.Name, CustomerTags = t.Customer.Tags }).ToListAsync(ct);
        var ids = devices.Select(d => d.Id).Concat(network.Select(n => n.Id)).Concat(tenants.Select(t => t.Id)).ToHashSet();
        var states = (await db.CheckStates.AsNoTracking().Select(s => new { s.CheckId, s.DeviceId, s.Status, s.Measured, s.Message, s.AtUtc, s.SinceUtc, s.Streak }).ToListAsync(ct))
            .Where(s => ids.Contains(s.DeviceId)).ToDictionary(s => (s.CheckId, s.DeviceId), s => new CheckStateEntity { CheckId = s.CheckId, DeviceId = s.DeviceId, Status = s.Status, Measured = s.Measured, Message = s.Message, AtUtc = s.AtUtc, SinceUtc = s.SinceUtc, Streak = s.Streak });
        var open = (await db.CheckAlarms.AsNoTracking().Where(a => a.EndedUtc == null).ToListAsync(ct)).ToDictionary(a => (a.CheckId ?? Contact, a.DeviceId));
        var maintained = await CheckService.MaintainedAsync(db, null, now, ct);
        var setup = await Customers.Commissioning.DevicesAsync(db, null, ct);
        var behind = (await dependencies.NowAsync(db, ct)).Behind;
        var since = now - Window;
        var times = (await db.CheckAlarms.AsNoTracking().Where(a => a.StartedUtc >= since).GroupBy(a => new { a.CheckId, a.DeviceId }).Select(g => new { g.Key, Count = g.Count(), Ended = g.Max(a => a.EndedUtc) }).ToListAsync(ct)).ToDictionary(g => (g.Key.CheckId ?? Contact, g.Key.DeviceId), g => (g.Count, g.Ended));
        var rows = new List<AlarmRow>();
        var zone = TimeZoneInfo.Local;
        foreach (var d in devices)
        {
            var (kind, online, may) = (CustomFieldRules.KindOf(d.OsPlatform, d.Type), tracker.IsConnected(d.Id), edit(d.CustomerId));
            if (!online && d.LastSeenUtc is { } seen)
            {
                var entity = new AgentEntity { OsPlatform = d.OsPlatform, DeviceType = d.DeviceType, DeviceTypeOverride = d.DeviceTypeOverride, LastSeenUtc = seen, ShutdownKind = d.ShutdownKind, ShutdownUtc = d.ShutdownUtc, OfflineMonitoring = d.OfflineMonitoring };
                // Arbeitsplätze dürfen aus sein, sie stünden sonst jeden Abend in der Liste. Es sei denn, jemand will es genau wissen.
                if (entity.Watched || entity.ServerLike) rows.Add(Missing(entity, seen));
            }
            if (!all.TryGetValue(d.Id, out var list)) continue;
            foreach (var c in list.Where(c => !c.Removed)) rows.Add(Row(c, d.Id, d.Hostname, d.Customer, d.CustomerId, d.Site, d.SiteId, kind, online, null, may, d.CustomerTags, d.Tags));

            AlarmRow Missing(AgentEntity entity, DateTimeOffset seen)
            {
                var (state, alarm) = (DeviceState.For(entity, false, maintained.Contains(d.Id) || setup.Contains(d.Id), now, offline.Current), open.GetValueOrDefault((Contact, d.Id)));
                var severity = alarm is null ? "silent" : alarm.Status == (short)SensorStatus.Error ? "bad" : "warn";
                return new(Contact, d.Id, "Letzter Kontakt", ContactSensor, "Letzter Kontakt", null, severity, alarm is null ? CheckViews.Quiet : severity, alarm is null ? ContactAlarms.Reason(entity, state, maintained.Contains(d.Id), setup.Contains(d.Id), behind.GetValueOrDefault(d.Id)?.Reason) : null, CheckViews.Quiet,
                    state.Level == OfflineLevel.None ? "Nicht verbunden" : "Meldet sich ohne Ankündigung nicht mehr", seen, alarm?.StartedUtc ?? state.Since ?? seen,
                    d.Hostname, d.Customer, d.CustomerId, d.Site, d.SiteId, kind, KindTitle(kind), false, false, true, true, false, false, may, null, times.GetValueOrDefault((Contact, d.Id)).Count, AlarmHandling.Of(alarm, now)) { CustomerTags = d.CustomerTags ?? [], DeviceTags = d.Tags };
            }
        }
        var measured = network.Count == 0 ? [] : await checks.ForNetworkAsync(db, networks, ct);
        foreach (var n in network)
        {
            if (!measured.TryGetValue(n.Id, out var list)) continue;
            var online = list.Monitor is { } monitor && tracker.IsConnected(monitor);
            var away = list.Monitor is null || online ? null : CheckViews.Away(list.MonitorName!, list.MonitorSeen, zone);
            // Ohne Ping-Check meldet „Letzter Kontakt“, dass es nicht mehr antwortet.
            var contact = open.GetValueOrDefault((Contact, n.Id));
            if (n is { Online: false, Asked: true } && list is { HasPing: false, Monitor: not null } && (online || contact is not null))
            {
                var status = !online ? CheckViews.Unchecked : contact is null ? CheckViews.Quiet : "bad";
                rows.Add(new(Contact, n.Id, "Letzter Kontakt", ContactSensor, "Letzter Kontakt", null, !online ? "never" : contact is null ? "silent" : "bad", status,
                    status != CheckViews.Quiet ? null : n.LastSeenUtc is null ? "Noch nie erreicht" : !n.OfflineMonitoring ? "Überwachung ausgeschaltet" : setup.Contains(n.Id) ? Customers.Commissioning.Label : maintained.Contains(n.Id) ? "In Wartung" : behind.GetValueOrDefault(n.Id)?.Reason ?? "Kein Alarm", status, away ?? "Antwortet nicht", n.LastSeenUtc, contact?.StartedUtc ?? n.LastSeenUtc,
                    n.Name, n.Customer, n.CustomerId, n.Site, n.SiteId, Network, KindTitle(Network), online, true, true, true, false, false, edit(n.CustomerId), null, times.GetValueOrDefault((Contact, n.Id)).Count, online ? AlarmHandling.Of(contact, now) : null) { CustomerTags = n.CustomerTags ?? [], DeviceTags = n.Tags });
            }
            foreach (var c in list.Checks) rows.Add(Row(c, n.Id, n.Name, n.Customer, n.CustomerId, n.Site, n.SiteId, Network, online, away, edit(n.CustomerId), n.CustomerTags, n.Tags));
        }
        var cloud = tenants.Count == 0 ? [] : await checks.ForTenantsAsync(db, clouds!, ct);
        foreach (var t in tenants)
            foreach (var c in cloud.GetValueOrDefault(t.Id) ?? []) rows.Add(Row(c, t.Id, t.Name, t.Customer, t.CustomerId, null, null, Cloud, true, null, edit(t.CustomerId), t.CustomerTags, []) with { Cloud = true });
        return rows;

        AlarmRow Row(DeviceCheck c, Guid device, string name, string? customer, Guid? customerId, string? site, Guid? siteId, string kind, bool online, string? away, bool may, IReadOnlyList<string>? customerTags, IReadOnlyList<string> tags)
        {
            var s = states.GetValueOrDefault((c.Check.Id, device));
            var sensor = checks.Sensors.Find(c.Check.Sensor);
            var (alarm, (count, ended)) = (open.GetValueOrDefault((c.Check.Id, device)), times.GetValueOrDefault((c.Check.Id, device)));
            var idle = away is not null && c is { Enabled: true, Setup: false, Held: false, After: null };
            var (severity, status, reason) = Judge(c, s, alarm is not null, maintained.Contains(device), ended, idle, kind == Network, behind.GetValueOrDefault(device)?.Reason);
            var alarmed = severity is "bad" or "warn";
            return new(c.Check.Id, device, c.Check.Name, c.Check.Sensor, sensor?.Name ?? c.Check.Sensor, checks.SubjectOf(sensor, c.Check), severity, status, reason, idle ? CheckViews.Unchecked : CheckViews.Status(s?.Measured ?? CheckStateEntity.Pending),
                idle ? away! : s?.Message ?? "", s?.AtUtc, alarmed && alarm is not null ? alarm.StartedUtc : s?.SinceUtc, name, customer, customerId, site, siteId, kind, KindTitle(kind), online, kind == Network, false, c.Enabled, c.Silent, c.Package is not null && c.Check.Silent, may, c.Problem, count, alarmed ? AlarmHandling.Of(alarm, now) : null)
            {
                CustomerTags = customerTags ?? [], DeviceTags = tags, Every = CheckService.Every(c.Check), Rhythm = c.Check.DailyAt?.Length > 2 ? CheckService.Every(c.Check, all: true) : null, Live = c.Check.Live,
                Interval = c.Check.Live ? 0 : c.Check.IntervalSeconds,
            };
        }
    }

    /// <param name="idle">Netzwerkgerät, das gerade niemand messen kann.</param>
    private static (string Severity, string Status, string? Reason) Judge(DeviceCheck c, CheckStateEntity? state, bool alarm, bool maintenance, DateTimeOffset? ended, bool idle, bool net, string? behind)
    {
        var (status, reason) = idle ? (CheckViews.Unchecked, null) : CheckViews.Shown(c, state, alarm, maintenance, ended, behind);
        var severity = status switch { CheckViews.Setup or CheckViews.Held or CheckViews.Starting => "off", "off" or "ok" or "bad" => status, CheckViews.Unchecked or "pending" => "never", CheckViews.Quiet => "silent", _ => "warn" };
        return (c.Problem is not null && net && c is { Enabled: true, Setup: false, Held: false, After: null } ? "never" : severity, status, reason);
    }

    /// <summary>Anzahl der Checks je Zustand für die Geräteliste (ab 0.79.0), gezählt wie auf der Seite „Alarme“. Geräte ohne Checks fehlen.</summary>
    public async Task<Dictionary<Guid, CheckCounts>> CountsAsync(BastionDbContext db, IReadOnlySet<Guid> agents, IQueryable<NetworkDeviceEntity> networks, CancellationToken ct)
    {
        var all = (await ChecksAsync(db, ct)).Where(d => agents.Contains(d.Key)).Select(d => (Device: d.Key, Checks: d.Value, Idle: false, Net: false)).ToList();
        all.AddRange((await checks.ForNetworkAsync(db, networks.Where(n => db.Checks.Any(c => c.NetworkDeviceId == n.Id)), ct)).Values
            .Select(n => (n.Device, n.Checks, n.Monitor is { } monitor && !tracker.IsConnected(monitor), true)));
        if (all.Count == 0) return [];
        var now = time.GetUtcNow();
        var states = (await db.CheckStates.AsNoTracking().Select(s => new { s.CheckId, s.DeviceId, s.Status, s.Measured, s.SinceUtc, s.Streak }).ToListAsync(ct))
            .ToDictionary(s => (s.CheckId, s.DeviceId), s => new CheckStateEntity { Status = s.Status, Measured = s.Measured, SinceUtc = s.SinceUtc, Streak = s.Streak });
        var open = (await db.CheckAlarms.AsNoTracking().Where(a => a.EndedUtc == null && a.CheckId != null).ToListAsync(ct)).ToDictionary(a => (a.CheckId!.Value, a.DeviceId));
        var result = new Dictionary<Guid, CheckCounts>();
        foreach (var (device, list, idle, net) in all)
        {
            var counts = CheckCounts.Of(list.Where(c => !c.Removed).Select(c =>
            {
                var alarm = open.GetValueOrDefault((c.Check.Id, device));
                var severity = Judge(c, states.GetValueOrDefault((c.Check.Id, device)), alarm is not null, false, null, idle && c is { Enabled: true, Setup: false, Held: false, After: null }, net, null).Severity;
                return (severity is "bad" or "warn" && alarm?.Handled(now) == true ? CheckCounts.Handled : severity, c.Check.Name);
            }));
            if (counts is not null) result[device] = counts;
        }
        return result;
    }

    public static readonly IReadOnlyList<string> Kinds = ["server", "client", Network, CustomFieldRules.AgentNetwork, "linux", "mac", Cloud];
    private const string Network = "network", Cloud = "m365";
    public static string KindTitle(string kind) => kind switch { "server" => "Server", "client" => "Workstation", "linux" => "Linux", "mac" => "Mac", Cloud => "Microsoft 365", CustomFieldRules.AgentNetwork => NetworkDevices.NetworkDeviceKinds.AgentClass, _ => "Netzwerkgerät" };
}
