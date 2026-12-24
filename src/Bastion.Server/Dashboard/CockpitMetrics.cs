using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Pages;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Dashboard;

/// <param name="Tone">info, ok, bad, warn oder leer (ohne Wertung).</param>
/// <param name="Devices">Geräte hinter der Zahl. Ein Klick öffnet genau diese Liste.</param>
public sealed record TileValue(string Text, string Tone = "", string? Note = null, string? Href = null, IReadOnlyList<Guid>? Devices = null)
{
    /// <summary>Es gibt noch nichts zu zählen.</summary>
    public static TileValue None(string why) => new("–", "", why);
}

/// <summary>Gerät mit den Angaben, aus denen die Kacheln rechnen.</summary>
public sealed record CockpitDevice(Guid Id, string Name, Guid? CustomerId, string Platform, string? Type, bool Online, DeviceState State, bool Maintenance,
    DateTimeOffset? LastSeen, DateTimeOffset Created, AgentHealthDto? Health, int Problems, bool Outdated, string? Domain, string? Serial, bool Virtual, DateTimeOffset? Restart, bool ShowsAvailability = true)
{
    public bool IsServer => Type == "Server";
    public bool IsWindows => Platform == "windows";
}

/// <summary>Berechnet die Kacheln des Cockpits (ab 0.55.0), aber nur die, die jemand sehen will: Manche lesen die ganze Software-Liste.</summary>
public sealed partial class CockpitMetrics(BastionDbContext db, AgentConnectionTracker tracker, IOptions<BastionOptions> options, OfflineSettings offline, RebootRules reboots, Updates.AgentReleases releases, Assignments.AvailabilityRules availability)
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    private static readonly TimeSpan Month = TimeSpan.FromDays(30), Week = TimeSpan.FromDays(7);
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public async Task<IReadOnlyList<CockpitDevice>> DevicesAsync(EffectiveAccess access, CancellationToken ct)
    {
        var cutoff = _now - options.Value.OfflineAfter;
        var rows = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView)
            .Select(a => new
            {
                a.Id, a.Hostname, a.SiteId, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.LastSeenUtc, a.CreatedUtc,
                a.MaintenanceUntilUtc, a.HealthJson, a.AgentVersion, a.AgentUpdateJson, a.ShutdownKind, a.ShutdownUtc, a.RemovalRequestedUtc, a.OfflineMonitoring, a.Domain, a.SerialNumber, a.Manufacturer,
                a.Model, a.ScheduledRestartUtc, a.Architecture,
            }).ToListAsync(ct);
        var inherited = await Customers.Maintenance.SitesAsync(db, _now, ct);
        return rows.Select(a =>
        {
            var online = tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff;
            var maintenance = a.MaintenanceUntilUtc > _now || (a.SiteId is { } site && inherited.Contains(site));
            var entity = new AgentEntity
            {
                OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, LastSeenUtc = a.LastSeenUtc, ShutdownKind = a.ShutdownKind,
                ShutdownUtc = a.ShutdownUtc, RemovalRequestedUtc = a.RemovalRequestedUtc, OfflineMonitoring = a.OfflineMonitoring,
            };
            return new CockpitDevice(a.Id, a.Hostname, a.CustomerId, a.OsPlatform, entity.EffectiveDeviceType, online, DeviceState.For(entity, online, maintenance, _now, offline.Current), maintenance,
                a.LastSeenUtc, a.CreatedUtc, HealthStore.Parse(a.HealthJson), IndexModel.ProblemCount(a.HealthJson) + (online && AgentUpdateStatus.BlockedFor(a.AgentUpdateJson, a.AgentVersion, _now) is not null ? 1 : 0), releases.PendingFor(a.Id, a.AgentVersion, AgentPackageCatalog.RidOf(a.OsPlatform, a.Architecture)) is not null, a.Domain, a.SerialNumber,
                AssignmentEvaluator.LooksVirtual(a.Manufacturer, a.Model), a.ScheduledRestartUtc, availability.Shows(entity.EffectiveDeviceType, a.Id, a.SiteId, a.CustomerId));
        }).ToList();
    }

    public async Task<Dictionary<string, TileValue>> ComputeAsync(IReadOnlyList<CockpitDevice> devices, IEnumerable<string> keys, EffectiveAccess access, CancellationToken ct)
    {
        var data = new Sources(db, access, devices, _now);
        var result = new Dictionary<string, TileValue>();
        foreach (var key in keys)
            if (CockpitCatalog.Find(key) is { } tile && CockpitCatalog.Allowed(tile, access) && await ValueAsync(key, data, ct) is { } value)
                result[key] = value.Devices is null || value.Href is not null ? value : value with { Href = $"/?tile={key}" };
        return result;
    }

    private async Task<TileValue?> ValueAsync(string key, Sources s, CancellationToken ct)
    {
        var all = s.Devices;
        switch (key)
        {
            // ---- Überblick ----
            case "total": return new(N(all.Count), "info", Href: "/");
            case "online": return new(N(all.Count(d => d.Online)), "ok", "Jetzt verbunden", "/?quick=online");
            case "faults":
            {
                int faults = all.Count(d => d.State.Fault), warnings = all.Count(d => d.State.Warning);
                return new(N(faults), faults > 0 ? "bad" : warnings > 0 ? "warn" : "ok",
                    "Server, die ohne Ankündigung fehlen" + (warnings > 0 ? $" · dazu {warnings} {(warnings == 1 ? "Warnung" : "Warnungen")}" : ""),
                    faults == 0 && warnings > 0 ? "/?quick=warning" : "/?quick=fault");
            }
            case "servers":
            {
                int off = all.Count(d => d.IsServer && !d.Online), down = all.Count(d => d.IsServer && d.State.Key == "down"), removed = all.Count(d => d.IsServer && d.State.Key == "removed");
                return new(N(off), off > down + removed ? "bad" : off > 0 ? "" : "ok", down + removed > 0 ? "davon " + string.Join(", ", new[] { down > 0 ? $"{down} kontrolliert heruntergefahren" : null, removed > 0 ? $"{removed} ohne Agent (deinstalliert)" : null }.OfType<string>()) : "Klick öffnet die Server-Liste", "/?quick=server,offline");
            }
            case "clients": return new(N(all.Count(d => !d.IsServer && !d.Online)), "", "Notebooks und Desktops, Klick öffnet die Liste", "/?quick=workstation,offline");
            case "customers": return new(N(await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), s.Access, Permissions.CustomersView).CountAsync(ct)), "info", Href: "/customers");
            case "impaired":
            {
                int count = all.Count(d => d.Problems > 0), old = all.Count(d => d.Outdated);
                return new(N(count), count > 0 ? "warn" : "ok", "Wiederholte Fehler oder hängendes Update" + (old > 0 ? $" · {old} mit veraltetem Agent" : ""), "/?quick=problems");
            }

            // ---- Geräte & Verfügbarkeit ----
            case "offline-1d": return Offline(all, TimeSpan.FromDays(1));
            case "offline-7d": return Offline(all, Week);
            case "server-uptime":
            {
                var online = await s.PeriodsAsync(ct);
                var shares = all.Where(d => d.IsServer && d.LastSeen is not null).Select(d => Availability.Share(online[d.Id], Max(_now - Month, d.Created), _now)).OfType<double>().ToList();
                if (shares.Count == 0) return TileValue.None("Noch keine Server mit Verlauf");
                var mean = shares.Average();
                return new(Percent(mean), mean >= .99 ? "ok" : mean >= .95 ? "warn" : "bad", $"{Count(shares.Count, "Server", "Server")}, letzte 30 Tage");
            }
            case "contact-days":
            {
                var online = await s.PeriodsAsync(ct);
                int with = 0, total = 0;
                foreach (var d in all.Where(d => d.LastSeen is not null && d.ShowsAvailability))
                {
                    var (w, t) = Availability.Days(online[d.Id], Max(_now - Month, d.Created), _now);
                    with += w; total += t;
                }
                return total == 0 ? TileValue.None("Noch kein Verlauf") : new(Percent((double)with / total), "info", "Geräte-Tage mit mindestens einem Kontakt, letzte 30 Tage");
            }
            case "longest-gap":
            {
                var online = await s.PeriodsAsync(ct);
                var gap = all.Where(d => d.LastSeen is not null && d.ShowsAvailability).Select(d => (Device: d, Length: Availability.LongestGap(online[d.Id], Max(_now - Month, d.Created), _now)))
                    .Where(x => x.Length > TimeSpan.Zero).OrderByDescending(x => x.Length).FirstOrDefault();
                return gap.Device is null ? new("0", "ok", "Kein Gerät war in den letzten 30 Tagen weg")
                    : new(Span(gap.Length), "", $"{gap.Device.Name}, letzte 30 Tage", $"/devices/{gap.Device.Id}");
            }
            case "new": return Devices(all.Where(d => d.Created > _now - Month), "info");
            case "removed":
                return new(N(await db.AuditLog.AsNoTracking().CountAsync(e => e.TimeUtc > _now - Month && (e.Action == "device.remove" || e.Action == "device.uninstall"), ct)), "info", Href: "/audit");
            case "maintenance": { var n = all.Count(d => d.Maintenance); return new(N(n), n > 0 ? "warn" : "", Href: "/?quick=maintenance"); }
            case "maintenance-customers":
            {
                var list = all.Where(d => d.Maintenance && d.CustomerId is not null).ToList();
                var n = list.DistinctBy(d => d.CustomerId).Count();
                return new(N(n), n > 0 ? "warn" : "", Devices: Ids(list));
            }

            // ---- Updates ----
            case "patch-pending":
            {
                var list = all.Where(d => d is { IsWindows: true, Health.OsUpdates: > 0 }).ToList();
                var n = list.Sum(d => d.Health!.OsUpdates ?? 0);
                return new(N(n), n > 0 ? "warn" : "ok", list.Count > 0 ? $"auf {Count(list.Count, "Gerät", "Geräten")}" : "Alle Windows-Geräte sind aktuell", Devices: Ids(list));
            }
            case "patch-critical":
            {
                var list = all.Where(d => Important(d) > 0).ToList();
                var n = list.Sum(Important);
                return new(N(n), n > 0 ? "bad" : "ok", list.Count > 0 ? $"auf {Count(list.Count, "Gerät", "Geräten")}" : "Nichts Kritisches oder Wichtiges offen", Devices: Ids(list));
            }
            case "patch-ok": return PatchShare(all);
            case "patch-ok-servers": return PatchShare(all.Where(d => d.IsServer));
            case "patch-ok-clients": return PatchShare(all.Where(d => !d.IsServer));
            case "patch-oldest":
            {
                var oldest = all.Where(d => d.IsWindows).SelectMany(d => (d.Health?.OsUpdateList ?? []).Where(u => u.Date is not null).Select(u => (Device: d, Update: u))).OrderBy(x => x.Update.Date).FirstOrDefault();
                if (oldest.Device is null) return new("0", "ok", "Kein Windows-Update offen");
                var age = _now - oldest.Update.Date!.Value;
                return new(Span(age), age > Month ? "bad" : age > Week ? "warn" : "ok", $"{oldest.Update.Kb ?? "Update"} auf {oldest.Device.Name}", $"/devices/{oldest.Device.Id}?tab=updates");
            }
            case "reboot": return Devices(all.Where(d => reboots.Pending(d.Health) == true), "warn", "ok");
            case "patch-installed": return Events(await s.EventsAsync(ct), e => e is { Source: "windows", Ok: true } && e.AtUtc > _now - Week, "ok");
            case "patch-failed": return Events(await s.EventsAsync(ct), e => e is { Source: "windows", Ok: false } && e.AtUtc > _now - Week, "bad", "ok");
            case "patch-days":
            {
                var days = (await s.EventsAsync(ct)).Where(e => e is { Source: "windows", Ok: true, ReleasedUtc: not null }).Select(e => Math.Max(0, (e.AtUtc - e.ReleasedUtc!.Value).TotalDays)).ToList();
                return days.Count == 0 ? TileValue.None("Zählt ab der nächsten Installation eines Windows-Updates")
                    : new(days.Average().ToString("0.0", De), "info", $"Durchschnitt aus {Count(days.Count, "Installation", "Installationen")}, letzte 30 Tage");
            }
            case "patch-all":
            {
                var system = (await s.EventsAsync(ct)).Count(e => e is { Ok: true, NewPackage: false });
                var apps = (await s.AppJobsAsync(ct)).Count(j => j is { Success: true, Action: "apps.appupgrade" });
                return new(N(system + apps), "ok", $"{N(system)} vom System · {N(apps)} Programme über Bastion");
            }
            case "patch-devices":
            {
                var ids = (await s.EventsAsync(ct)).Where(e => e is { Ok: true, NewPackage: false }).Select(e => e.AgentId)
                    .Concat((await s.AppJobsAsync(ct)).Where(j => j is { Success: true, Action: "apps.appupgrade" }).Select(j => j.AgentId)).Distinct().ToList();
                return new(N(ids.Count), "ok", $"von {Count(all.Count, "Gerät", "Geräten")}", Devices: ids);
            }
            case "patch-closed": return Events(await s.EventsAsync(ct), e => e is { Source: "windows", Ok: true } && IsImportant(e.Severity), "ok", note: "Zählt ab dem Update auf Bastion 0.55.0");
            case "patch-sla":
            {
                var list = (await s.EventsAsync(ct)).Where(e => e is { Source: "windows", Ok: true, ReleasedUtc: not null } && IsImportant(e.Severity)).ToList();
                if (list.Count == 0) return TileValue.None("Zählt ab der nächsten Installation eines wichtigen Windows-Updates");
                return Share(list.Count(e => e.AtUtc - e.ReleasedUtc <= Week), list.Count, "Updates, letzte 30 Tage");
            }
            case "patch-windows": return Events(await s.EventsAsync(ct), e => e is { Source: "windows", Ok: true }, "ok");
            case "patch-macos": return Events(await s.EventsAsync(ct), e => e is { Source: "macos", Ok: true }, "ok");
            case "patch-dnf": return Events(await s.EventsAsync(ct), e => e is { Source: "dnf", Ok: true }, "ok");

            // ---- Programme & Pakete ----
            case "winget-ok" or "brew-ok": return Jobs(await s.AppJobsAsync(ct), key.Split('-')[0], true);
            case "winget-failed" or "brew-failed": return Jobs(await s.AppJobsAsync(ct), key.Split('-')[0], false);
            case "apt-ok": return Events(await s.EventsAsync(ct), e => e is { Source: "apt", Ok: true } && e.AtUtc > _now - Week, "ok");
            case "apt-failed": return Events(await s.EventsAsync(ct), e => e is { Source: "apt", Ok: false } && e.AtUtc > _now - Week, "bad", "ok");

            // ---- Virenschutz & Dienste ----
            case "av-active":
            {
                var known = all.Where(d => d.Health?.Security is not null).ToList();
                return known.Count == 0 ? NewAgent : new(N(known.Count(Protected)), "ok", $"von {Count(known.Count, "Windows-Gerät", "Windows-Geräten")}", Devices: Ids(known.Where(Protected)));
            }
            case "av-share": return AvShare(all);
            case "av-share-servers": return AvShare(all.Where(d => d.IsServer));
            case "av-share-clients": return AvShare(all.Where(d => !d.IsServer));
            case "av-old":
                return all.Any(d => d.Health?.Security is not null) ? Devices(all.Where(d => d.Health?.Security?.Antivirus?.Any(a => a is { Active: true, Outdated: true }) == true), "bad", "ok") : NewAgent;
            case "av-scan":
                return all.Any(d => d.Health?.Security is not null) ? Devices(all.Where(d => d.Health?.Security?.FullScanUtc > _now - Week), "info") : NewAgent;
            case "services-failed":
            {
                if (all.All(d => d.Health?.FailedServices is null)) return NewAgent;
                var list = all.Where(d => d.Health?.FailedServices is { Count: > 0 }).ToList();
                return new(N(list.Sum(d => d.Health!.FailedServices!.Count)), list.Count > 0 ? "bad" : "ok", list.Count > 0 ? $"auf {Count(list.Count, "Gerät", "Geräten")}" : "Alle Dienste laufen", Devices: Ids(list));
            }

            // ---- Speicher & Leistung ----
            case "disk-10": return await DisksAsync(s, .10, "bad", ct);
            case "disk-20": return await DisksAsync(s, .20, "warn", ct);
            case "ram":
            {
                var physical = all.Where(d => !d.Virtual).Select(d => d.Id).ToList();
                var sum = await db.Agents.AsNoTracking().Where(a => physical.Contains(a.Id)).SumAsync(a => a.TotalMemoryBytes, ct);
                return new(Bytes(sum), "info", Count(physical.Count, "physisches Gerät", "physische Geräte"));
            }
            case "storage":
            {
                var drives = await s.DrivesAsync(ct);
                var physical = all.Where(d => !d.Virtual && drives.ContainsKey(d.Id)).ToList();
                return new(Bytes(physical.Sum(d => StorageOf(drives[d.Id]))), "info", Count(physical.Count, "physisches Gerät", "physische Geräte"));
            }

            // ---- Sicherheit ----
            case "bitlocker":
            {
                var known = all.Where(d => d.Health?.Security?.BitLocker is not null).ToList();
                return known.Count == 0 ? NewAgent : new(N(known.Count(d => d.Health!.Security!.BitLocker == true)), "ok", $"von {Count(known.Count, "Windows-Gerät", "Windows-Geräten")}",
                    Devices: Ids(known.Where(d => d.Health!.Security!.BitLocker == true)));
            }
            case "bitlocker-share":
            {
                var known = all.Where(d => d.Health?.Security?.BitLocker is not null).ToList();
                return known.Count == 0 ? NewAgent : Missing(known, d => d.Health!.Security!.BitLocker == true, "ohne BitLocker");
            }
            case "login-failed": { var (failed, _) = await s.LoginsAsync(ct); return new(N(failed), failed > 0 ? "warn" : "ok", "Letzte 30 Tage", "/audit?q=login.failed"); }
            case "login-failed-share":
            {
                var (failed, ok) = await s.LoginsAsync(ct);
                return failed + ok == 0 ? TileValue.None("Noch keine Anmeldungen") : new(Percent((double)failed / (failed + ok)), failed > 0 ? "warn" : "ok", $"{N(failed)} von {N(failed + ok)}, letzte 30 Tage", "/audit?q=login.failed");
            }

            // ---- Fernwartung & Planung ----
            case "remote-count": return new(N((await s.RemoteAsync(ct)).Count), "info", "Letzte 7 Tage");
            case "remote-hours": return new((await s.RemoteAsync(ct)).Sum(t => t.TotalHours).ToString("0.0", De), "info", "Letzte 7 Tage");
            case "restarts": return Devices(all.Where(d => d.Restart > _now && d.Restart < _now + Week), "info", "");

            // ---- Inventar ----
            case "software-users":
            {
                var ids = await db.Database.SqlQuery<Guid>($"""
                    SELECT DISTINCT q.id AS "Value" FROM (
                        SELECT a.id FROM agents a, jsonb_path_query(a.software_json, '$[*]') p
                         WHERE a.id = ANY({s.SoftwareIds}) AND jsonb_typeof(p) = 'object' AND p->>'scope' = 'user' AND p->>'user' <> ''
                         GROUP BY a.id, lower(p->>'name') HAVING count(DISTINCT lower(p->>'user')) > 1) q
                    """).ToListAsync(ct);
                return new(N(ids.Count), "info", Devices: ids);
            }
            case "software-titles":
                return new(N(await db.Database.SqlQuery<int>($"""
                    SELECT count(DISTINCT lower(p->>'name'))::int AS "Value" FROM agents a, jsonb_path_query(a.software_json, '$[*]') p
                     WHERE a.id = ANY({s.SoftwareIds}) AND jsonb_typeof(p) = 'object'
                    """).SingleAsync(ct)), "info");
            case "no-serial": return Devices(all.Where(d => d.LastSeen is not null && string.IsNullOrWhiteSpace(d.Serial)), "");
            case "domain-share":
            {
                var known = all.Where(d => d.IsWindows && !string.IsNullOrWhiteSpace(d.Domain)).ToList();
                return known.Count == 0 ? TileValue.None("Noch keine Windows-Geräte") : Missing(known, d => !d.Domain!.EndsWith(" (Arbeitsgruppe)", StringComparison.Ordinal), "ohne Domäne") with { Tone = "info" };
            }
            case "nics":
                return new(N(await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM agents a, jsonb_path_query(a.hardware_json, '$.adapters[*]') p
                     WHERE a.id = ANY({s.Ids}) AND jsonb_typeof(p) = 'object' AND p->>'type' NOT IN ('loopback', 'tunnel')
                    """).SingleAsync(ct)), "info");
            case "monitors":
                return new(N(await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM agents a, jsonb_path_query(a.hardware_json, '$.monitors[*]') p
                     WHERE a.id = ANY({s.Ids}) AND jsonb_typeof(p) = 'object'
                    """).SingleAsync(ct)), "info");
            case "sites":
            {
                var customers = s.Access.CustomerIds(Permissions.CustomersView);
                return new(N(await db.Sites.AsNoTracking().CountAsync(x => customers == null || customers.Contains(x.CustomerId), ct)), "info", Href: "/customers");
            }
        }
        return null;
    }

    // ---- Bausteine ----
    private static TileValue NewAgent => TileValue.None("Kommt mit dem nächsten Inventar, braucht Agent 0.54.0");

    private static TileValue Devices(IEnumerable<CockpitDevice> list, string tone, string? toneIfNone = null)
    {
        var ids = Ids(list);
        return new(N(ids.Count), ids.Count > 0 ? tone : toneIfNone ?? tone, Devices: ids);
    }

    private TileValue Offline(IReadOnlyList<CockpitDevice> all, TimeSpan limit)
        => Devices(all.Where(d => !d.Online && d.LastSeen is { } seen && _now - seen > limit).OrderBy(d => d.LastSeen), "warn", "ok");

    private static TileValue Events(IReadOnlyList<UpdateEventEntity> events, Func<UpdateEventEntity, bool> match, string tone, string? toneIfNone = null, string? note = null)
    {
        var list = events.Where(match).ToList();
        var ids = list.Select(e => e.AgentId).Distinct().ToList();
        return new(N(list.Count), list.Count > 0 ? tone : toneIfNone ?? "", list.Count > 0 ? $"auf {Count(ids.Count, "Gerät", "Geräten")}" : note, Devices: ids);
    }

    private TileValue Jobs(IReadOnlyList<AppJob> jobs, string manager, bool ok)
    {
        var list = jobs.Where(j => j.At > _now - Week && j.Manager == manager && j.Success == ok).ToList();
        var ids = list.Select(j => j.AgentId).Distinct().ToList();
        return new(N(list.Count), list.Count == 0 ? ok ? "" : "ok" : ok ? "ok" : "bad", list.Count > 0 ? $"auf {Count(ids.Count, "Gerät", "Geräten")}" : null, Devices: ids);
    }

    internal static bool IsImportant(string? severity) => severity is "Critical" or "Important";
    internal static int Important(CockpitDevice d) => d.IsWindows ? d.Health?.OsUpdateList?.Count(u => IsImportant(u.Severity)) ?? 0 : 0;
    internal static bool Protected(CockpitDevice d) => d.Health?.Security?.Antivirus?.Any(a => a.Active) == true;

    private static TileValue PatchShare(IEnumerable<CockpitDevice> devices)
    {
        var known = devices.Where(d => d is { IsWindows: true, Health.OsUpdateList: not null }).ToList();
        return known.Count == 0 ? TileValue.None("Noch keine Suche nach Updates") : Missing(known, d => Important(d) == 0, "mit wichtigen offenen Updates");
    }

    private static TileValue AvShare(IEnumerable<CockpitDevice> devices)
    {
        var known = devices.Where(d => d.Health?.Security is not null).ToList();
        return known.Count == 0 ? NewAgent : Missing(known, Protected, "ohne laufenden Schutz");
    }

    /// <summary>Anteil, der passt. Ein Klick zeigt die Geräte, die nicht passen.</summary>
    internal static TileValue Missing(IReadOnlyList<CockpitDevice> known, Func<CockpitDevice, bool> fits, string label)
    {
        var missing = known.Where(d => !fits(d)).ToList();
        return Share(known.Count - missing.Count, known.Count, "Geräten") with { Note = missing.Count == 0 ? known.Count == 1 ? "1 Gerät geprüft" : $"Alle {N(known.Count)} Geräte" : $"{N(missing.Count)} von {N(known.Count)} {label}", Devices = Ids(missing) };
    }

    private static TileValue Share(int part, int total, string label)
    {
        var share = (double)part / total;
        return new(Percent(share), share >= .95 ? "ok" : share >= .8 ? "warn" : "bad", $"{N(part)} von {N(total)} {label}");
    }

    private static async Task<TileValue> DisksAsync(Sources s, double limit, string tone, CancellationToken ct)
    {
        var drives = await s.DrivesAsync(ct);
        return Devices(s.Devices.Where(d => drives.TryGetValue(d.Id, out var list) && SystemDrive(list) is { TotalBytes: > 0 } x && (double)x.FreeBytes / x.TotalBytes < limit), tone, "ok");
    }

    internal static DriveDto? SystemDrive(IReadOnlyList<DriveDto> drives) => drives.FirstOrDefault(d => d.Name == "/") ?? drives.FirstOrDefault(d => d.IsSystem && d.Name.Length > 0 && d.Kind is null);

    /// <summary>Volumes eines gemeinsamen Containers (APFS, Btrfs) melden alle dieselbe Größe mit demselben freien Platz und zählen einmal.</summary>
    internal static long StorageOf(IReadOnlyList<DriveDto> drives)
        => drives.Where(d => d.Kind is null or "volume").DistinctBy(d => d.Name.EndsWith(':') || d.Name.Length == 0 ? (object)d : (d.TotalBytes, d.FreeBytes)).Sum(d => d.TotalBytes);

    private static List<Guid> Ids(IEnumerable<CockpitDevice> list) => list.Select(d => d.Id).ToList();
    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    internal static string N(int n) => n.ToString("#,0", De);
    private static string Count(int n, string one, string many) => $"{N(n)} {(n == 1 ? one : many)}";
    /// <summary>Abgerundet, damit 100 % wirklich alle heißt.</summary>
    internal static string Percent(double share) => (Math.Floor(share * 1000 + 1e-9) / 10).ToString("0.#", De) + " %";
    internal static string Bytes(long b) => b >= 1L << 40 ? (b / (double)(1L << 40)).ToString("#,0.0", De) + " TB" : (b / (double)(1L << 30)).ToString("#,0", De) + " GB";
    internal static string Span(TimeSpan t) => t.TotalDays >= 2 ? $"{(int)t.TotalDays} Tage" : t.TotalHours >= 2 ? $"{(int)t.TotalHours} Std." : $"{Math.Max(1, (int)t.TotalMinutes)} Min.";

    // ---- Quellen, jede höchstens einmal gelesen ----
    private sealed record AppJob(Guid AgentId, string Action, DateTimeOffset At, bool? Success, string Manager);

    private sealed class Sources(BastionDbContext db, EffectiveAccess access, IReadOnlyList<CockpitDevice> devices, DateTimeOffset now)
    {
        public IReadOnlyList<CockpitDevice> Devices => devices;
        public EffectiveAccess Access => access;
        public Guid[] Ids { get; } = devices.Select(d => d.Id).ToArray();
        public Guid[] SoftwareIds => devices.Where(d => access.Has(Permissions.SoftwareView, d.CustomerId)).Select(d => d.Id).ToArray();

        private ILookup<Guid, Period>? _periods;
        public async Task<ILookup<Guid, Period>> PeriodsAsync(CancellationToken ct)
            => _periods ??= (await AvailabilityLog.Since(db, now - Month).Where(p => Ids.Contains(p.AgentId)).OrderBy(p => p.StartUtc)
                .Select(p => new { p.AgentId, p.StartUtc, p.EndUtc, p.EndKind }).ToListAsync(ct)).ToLookup(p => p.AgentId, p => new Period(p.StartUtc, p.EndUtc ?? now, p.EndUtc != null && AvailabilityReport.IsPlanned(p.EndKind)));

        private List<UpdateEventEntity>? _events;
        public async Task<List<UpdateEventEntity>> EventsAsync(CancellationToken ct)
            => _events ??= await db.UpdateEvents.AsNoTracking().Where(e => Ids.Contains(e.AgentId) && e.AtUtc > now - Month).ToListAsync(ct);

        private List<AppJob>? _jobs;
        public async Task<List<AppJob>> AppJobsAsync(CancellationToken ct)
            => _jobs ??= (await db.AuditLog.AsNoTracking().Where(e => e.TimeUtc > now - Month && (e.Action == "apps.appinstall" || e.Action == "apps.appupgrade") && e.AgentId != null && Ids.Contains(e.AgentId.Value))
                .Select(e => new { e.AgentId, e.Action, e.TimeUtc, e.Success, e.Details }).ToListAsync(ct))
                .Select(e => new AppJob(e.AgentId!.Value, e.Action, e.TimeUtc, e.Success, ManagerOf(e.Details))).ToList();

        private Dictionary<Guid, List<DriveDto>>? _drives;
        public async Task<Dictionary<Guid, List<DriveDto>>> DrivesAsync(CancellationToken ct)
            => _drives ??= (await db.Agents.AsNoTracking().Where(a => Ids.Contains(a.Id) && a.DrivesJson != null).Select(a => new { a.Id, a.DrivesJson }).ToListAsync(ct))
                .ToDictionary(a => a.Id, a => JsonSerializer.Deserialize<List<DriveDto>>(a.DrivesJson!, JsonSerializerOptions.Web) ?? []);

        private List<TimeSpan>? _remote;
        /// <summary>Dauer der zustande gekommenen Fernwartungen der letzten sieben Tage.</summary>
        public async Task<List<TimeSpan>> RemoteAsync(CancellationToken ct)
            => _remote ??= (await db.AuditLog.AsNoTracking().Where(e => e.TimeUtc > now - Week && e.Action == "remote.end" && e.Success == true && e.AgentId != null && Ids.Contains(e.AgentId.Value))
                .Select(e => e.Details).ToListAsync(ct)).Select(RelayEndpoints.ParseDuration).OfType<TimeSpan>().ToList();

        private (int, int)? _logins;
        public async Task<(int Failed, int Ok)> LoginsAsync(CancellationToken ct)
        {
            if (_logins is { } known) return known;
            var counts = await db.AuditLog.AsNoTracking().Where(e => e.TimeUtc > now - Month && (e.Action == "login" || e.Action == "login.recovery" || e.Action == "login.failed" || e.Action == "login.2fa.failed" || e.Action == "login.locked"))
                .GroupBy(e => e.Action).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            var ok = counts.Where(c => c.Key is "login" or "login.recovery").Sum(c => c.Count);
            return (_logins = (counts.Sum(c => c.Count) - ok, ok)).Value;
        }
    }

    /// <summary>Paketverwaltung aus „Name (winget:Paket)“ im Activity Feed.</summary>
    internal static string ManagerOf(string details) => Manager().Match(details) is { Success: true } m ? m.Groups[1].Value : "";
    [GeneratedRegex(@"\b(winget|brew):", RegexOptions.CultureInvariant)] private static partial Regex Manager();
}

/// <summary>Zeitraum mit Verbindung.</summary>
/// <param name="Planned">Danach war das Gerät kontrolliert aus.</param>
public readonly record struct Period(DateTimeOffset Start, DateTimeOffset End, bool Planned = false);

/// <summary>Rechnet mit den Verbindungszeiträumen eines Geräts, die nach Beginn sortiert sind.</summary>
public static class Availability
{
    /// <summary>Anteil der Zeit mit Verbindung. Zeit nach kontrolliertem Herunterfahren zählt nicht mit; null, wenn nichts übrig bleibt.</summary>
    public static double? Share(IEnumerable<Period> periods, DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from) return null;
        var list = Merge(periods, from, to);
        // Was auf ein kontrolliertes Herunterfahren folgt, bis das Gerät wiederkommt.
        var off = list.Select((p, i) => p.Planned ? ((i + 1 < list.Count ? list[i + 1].Start : to) - p.End).TotalSeconds : 0).Sum();
        var total = (to - from).TotalSeconds - off;
        return total <= 0 ? null : list.Sum(p => (p.End - p.Start).TotalSeconds) / total;
    }

    /// <summary>Kalendertage (Zeitzone des Servers) mit Verbindung und alle Tage.</summary>
    public static (int With, int Total) Days(IEnumerable<Period> periods, DateTimeOffset from, DateTimeOffset to)
    {
        if (to < from) return (0, 0);
        static DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(t.LocalDateTime);
        var days = new HashSet<DateOnly>();
        foreach (var p in Merge(periods, from, to).Where(p => p.End > p.Start))
            for (var d = Day(p.Start); d <= Day(p.End); d = d.AddDays(1)) days.Add(d);
        return (days.Count, Day(to).DayNumber - Day(from).DayNumber + 1);
    }

    /// <summary>Längste Zeit ohne Verbindung, auch eine, die noch andauert. Kontrolliert heruntergefahrene Geräte fehlen nicht.</summary>
    public static TimeSpan LongestGap(IEnumerable<Period> periods, DateTimeOffset from, DateTimeOffset to)
    {
        var (longest, last, planned) = (TimeSpan.Zero, from, false);
        foreach (var p in Merge(periods, from, to).Append(new Period(to, to)))
        {
            if (!planned && p.Start - last > longest) longest = p.Start - last;
            (last, planned) = (p.End, p.Planned);
        }
        return longest;
    }

    /// <summary>Auf den Zeitraum gekürzt und ohne Überschneidungen.</summary>
    private static List<Period> Merge(IEnumerable<Period> periods, DateTimeOffset from, DateTimeOffset to)
    {
        var (list, before) = (new List<Period>(), false);
        foreach (var p in periods)
        {
            var (start, end) = (p.Start < from ? from : p.Start, p.End > to ? to : p.End);
            // War das Gerät schon davor aus, beginnt der Zeitraum damit.
            if (end <= start) { if (p.End <= from) (list, before) = ([], p.Planned); continue; }
            if (list.Count > 0 && start <= list[^1].End) { if (end >= list[^1].End) list[^1] = new(list[^1].Start, end, p.Planned); }
            else list.Add(new(start, end, p.Planned));
        }
        if (before) list.Insert(0, new(from, from, true));
        return list;
    }
}
