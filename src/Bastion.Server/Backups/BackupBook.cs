using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Virtual;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Backups;

/// <summary>Gelesene Sicherungen je Gerät. Der Verlauf eines Servers kann einige Megabyte groß sein, neu gelesen wird deshalb erst, wenn ein neuer Stand vorliegt.</summary>
public static class BackupCache
{
    private static readonly ConcurrentDictionary<Guid, Known> Devices = new();
    internal static readonly string[] Kinds = [BackupAreas.Jobs, BackupAreas.Runs];

    /// <param name="Jobs">Stand der Aufträge.</param>
    public readonly record struct Known(DateTimeOffset? Jobs, DateTimeOffset? Runs, BackupState? State);

    /// <summary>Geräte ohne gespeicherte Aufträge fehlen in der Antwort.</summary>
    public static async Task<Dictionary<Guid, Known>> ReadAsync(BastionDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var stands = (await db.AgentSnapshots.AsNoTracking().Where(s => ids.Contains(s.AgentId) && Kinds.Contains(s.Kind)).Select(s => new { s.AgentId, s.Kind, s.AtUtc }).ToListAsync(ct))
            .GroupBy(s => s.AgentId).ToDictionary(g => g.Key, g => (Jobs: g.FirstOrDefault(s => s.Kind == BackupAreas.Jobs)?.AtUtc, Runs: g.FirstOrDefault(s => s.Kind == BackupAreas.Runs)?.AtUtc)).Where(s => s.Value.Jobs is not null).ToDictionary();
        var now = DateTimeOffset.UtcNow;
        foreach (var part in stands.Where(s => !Devices.TryGetValue(s.Key, out var known) || (known.Jobs, known.Runs) != s.Value).Select(s => s.Key).Chunk(20))
            foreach (var device in (await db.AgentSnapshots.AsNoTracking().Where(s => part.Contains(s.AgentId) && Kinds.Contains(s.Kind)).Select(s => new { s.AgentId, s.Kind, s.AtUtc, s.DataJson }).ToListAsync(ct)).GroupBy(s => s.AgentId))
            {
                var (jobs, runs) = (device.FirstOrDefault(s => s.Kind == BackupAreas.Jobs), device.FirstOrDefault(s => s.Kind == BackupAreas.Runs));
                BackupState state;
                try { state = BackupReading.Read(jobs?.DataJson, runs?.DataJson, now); } catch (JsonException) { state = BackupState.None; }
                Devices[device.Key] = new(jobs?.AtUtc, runs?.AtUtc, state);
            }
        return stands.Keys.Where(Devices.ContainsKey).ToDictionary(id => id, id => Devices[id]);
    }
}

/// <summary>Ein Gerät mit seinen Sicherungen.</summary>
/// <param name="At">Stand der Aufträge.</param>
public sealed record BackupDevice(Guid Id, string Name, string? System, string Platform, string? Type, bool Online, DateTimeOffset? LastSeen, Guid? CustomerId, string? Customer, string? Site, DateTimeOffset? At, BackupState Data);

/// <summary>Eine Zeile in der Liste „Server“ auf der Seite „Backups“.</summary>
/// <param name="Programs">Programme mit Hauptversion.</param>
/// <param name="Counts">Aufträge je Zustand.</param>
/// <param name="Why">Was los ist, mit dem Auftrag davor.</param>
/// <param name="Late">Die letzte gute Sicherung ist zu lange her.</param>
/// <param name="Days">Je Tag der schlimmste Lauf, der heutige Tag zuletzt.</param>
public sealed record BackupServer(Guid Id, string Name, bool Online, string? Customer, Guid? CustomerId, string? Site, bool IsServer, string State, [property: AsIs] IReadOnlyList<string> Programs, IReadOnlyDictionary<string, int> Counts,
    [property: AsIs] string? Job, string? Why, long? Good, bool Late, IReadOnlyList<BackupMark?> Days, IReadOnlyList<BackupJob> Jobs, DateTimeOffset? At, DateTimeOffset? LastSeen, bool Start, bool Stop, bool Prune);

/// <summary>Ein Server, von dem Bastion keine Sicherung kennt.</summary>
/// <param name="Reason">Steht hier etwas, braucht er keins.</param>
public sealed record BackupMissing(Guid Id, string Name, bool Online, string? Customer, Guid? CustomerId, string? Site, string Why, string? System, DateTimeOffset? LastSeen, [property: AsIs] string? Reason, string? By, DateTimeOffset? AtUtc, bool Change);

/// <summary>Sicherungen aller Geräte, für den Eintrag „Backup“ am Gerät und die Seite „Backups“ (ab 0.102.0). Alles aus dem gespeicherten Stand.</summary>
public sealed class BackupBook(BastionDbContext db, AgentConnectionTracker tracker, VmLinks vms, IOptions<BastionOptions> options)
{
    /// <summary>Alle Geräte aus der Abfrage, zu denen Sicherungen gespeichert sind.</summary>
    public async Task<List<BackupDevice>> LoadAsync(IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var ids = await agents.Where(a => db.AgentSnapshots.Any(s => s.AgentId == a.Id && s.Kind == BackupAreas.Jobs)).Select(a => a.Id).ToListAsync(ct);
        if (ids.Count == 0) return [];
        var states = await BackupCache.ReadAsync(db, ids, ct);
        var rows = await agents.Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.OsPlatform, Type = a.DeviceTypeOverride ?? a.DeviceType, a.LastSeenUtc, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name, Site = a.Site == null ? null : a.Site.Name }).ToListAsync(ct);
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        return rows.ConvertAll(a => new BackupDevice(a.Id, a.Hostname, a.SystemHostname, a.OsPlatform, a.Type, tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff, a.LastSeenUtc, a.CustomerId, a.Customer, a.Site, states.GetValueOrDefault(a.Id).Jobs, states.GetValueOrDefault(a.Id).State ?? BackupState.None));
    }

    // ---- Proxmox VE sichert auf einen Proxmox Backup Server ----

    /// <summary>Adressen und Namen, unter denen Proxmox VE diesen Server kennen kann.</summary>
    private async Task<Dictionary<Guid, HashSet<string>>> NamesAsync(IReadOnlyCollection<BackupDevice> servers, CancellationToken ct)
    {
        var ids = servers.Select(s => s.Id).ToList();
        var net = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.NetworkJson, a.Domain }).ToListAsync(ct);
        return net.ToDictionary(n => n.Id, n =>
        {
            var server = servers.First(s => s.Id == n.Id);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { server.Name };
            if (server.System is { Length: > 0 } own) names.Add(own);
            if (n.Domain is { Length: > 0 } domain) foreach (var name in names.ToList()) names.Add($"{name}.{domain}");
            try { foreach (var ip in JsonSerializer.Deserialize<List<NetworkAdapterDto>>(n.NetworkJson ?? "[]", JsonSerializerOptions.Default)?.SelectMany(a => a.IPv4 ?? []) ?? []) names.Add(ip.Split('/')[0]); } catch (JsonException) { }
            return names;
        });
    }

    /// <summary>
    /// Zeigt am Backup Server die Aufträge der Proxmox VE, die dorthin sichern, und blendet deren Gäste als einzelne Zeilen aus. Zusammen gehören sie, wenn Adresse oder Name,
    /// Datenspeicher und Kunde passen.
    /// </summary>
    public async Task<List<BackupDevice>> JoinAsync(IReadOnlyList<BackupDevice> devices, CancellationToken ct)
    {
        var servers = devices.Where(d => d.Data.Jobs.Any(j => j.Product == BackupAreas.ProxmoxBackup)).ToList();
        if (servers.Count == 0) return [.. devices];
        var names = await NamesAsync(servers, ct);
        return [.. devices.Select(d => names.TryGetValue(d.Id, out var mine) ? d with { Data = Join(d, mine, devices.Where(v => v.Id != d.Id && v.CustomerId == d.CustomerId)) } : d)];
    }

    internal static BackupState Join(BackupDevice server, HashSet<string> names, IEnumerable<BackupDevice> hosts)
    {
        var (sent, spaces) = (new List<BackupJob>(), new List<(string Store, IReadOnlyList<string> Guests)>());
        foreach (var host in hosts)
            foreach (var job in host.Data.Jobs.Where(j => j.Product == BackupAreas.ProxmoxVe && j.Store is not null))
            {
                var parts = job.Store!.Split('|');
                if (parts.Length < 2 || !names.Contains(parts[0]) && !names.Contains(parts[0].Split('.')[0])) continue;
                spaces.Add((parts.Length > 2 && parts[2].Length > 0 ? $"{parts[1]}|{parts[2]}" : parts[1], job.Guests));
                sent.Add(job with { On = new(host.Id, host.Name, host.Online), Target = parts[1] });
            }
        if (sent.Count == 0) return server.Data;
        var own = new List<BackupJob>();
        foreach (var job in server.Data.Jobs)
        {
            if (job.Type != BackupAreas.Guest || job.Id?.Split(':').LastOrDefault()?.StartsWith("host/", StringComparison.Ordinal) == true) { own.Add(job); continue; }
            var known = spaces.Where(s => s.Store == job.Store).ToList();
            if (known.Any(s => s.Guests.Contains(job.Guests.FirstOrDefault() ?? ""))) continue;
            own.Add(known.Count == 0 ? job : job with { Kind = "Gehört zu keinem Job in Proxmox VE", Locked = "Diesen Gast sichert kein Job in Proxmox VE. Jemand hat ihn von Hand gesichert, oder der Job ist gelöscht." });
        }
        return server.Data with { Jobs = [.. sent, .. own] };
    }

    /// <summary>Die Aufträge eines Geräts, am Proxmox Backup Server samt denen, die dorthin sichern.</summary>
    /// <param name="visible">Geräte, die der Benutzer sehen darf.</param>
    public async Task<BackupDevice?> ForAsync(AgentEntity agent, IQueryable<AgentEntity> visible, CancellationToken ct)
    {
        var customer = agent.Site?.CustomerId;
        var found = await LoadAsync(db.Agents.AsNoTracking().Where(a => a.Id == agent.Id), ct);
        if (found.Count == 0 || customer is null || !found[0].Data.Jobs.Any(j => j.Product == BackupAreas.ProxmoxBackup)) return found.FirstOrDefault();
        var hosts = await LoadAsync(visible.Where(a => a.Site!.CustomerId == customer && a.Id != agent.Id && a.OsPlatform == "linux"), ct);
        return (await JoinAsync([found[0], .. hosts], ct))[0];
    }

    // ---- Seite „Backups“ ----

    /// <summary>Aufräumen und Prüfen zählen beim Zustand mit, von Hand Gestartetes und Ausgeschaltetes nicht.</summary>
    public static BackupServer Row(BackupDevice d, long now, Func<string, bool> may)
    {
        var jobs = d.Data.Jobs.Select(j => BackupReading.At(j, now)).OrderBy(j => BackupReading.Rank(j.State)).ToList();
        var counted = jobs.Where(j => !j.IsManual && j.State != "off").ToList();
        var worst = counted.FirstOrDefault();
        var backups = counted.Where(j => !j.IsTask).ToList();
        var good = backups.Max(j => j.Good);
        var state = worst?.State switch { null => "off", "new" => "warn", "unknown" => "ok", var s => s };
        var why = worst?.State switch
        {
            "bad" or "warn" => worst.Why ?? (worst.State == "bad" ? "Der letzte Lauf ist fehlgeschlagen." : "Der letzte Lauf endete mit einer Warnung."),
            "old" => !d.Online && d.LastSeen is { } seen && Ago(now, seen) is { } days ? $"Gerät seit {days} offline, seitdem ist keine Sicherung bekannt." : "Seit Tagen keine neue Sicherung.",
            "new" => "Noch kein Lauf.",
            _ => null,
        };
        return new(d.Id, d.Name, d.Online, d.Customer, d.CustomerId, d.Site, AgentEntity.IsServerLike(AgentEntity.Normalize(d.Type)), state,
            [.. d.Data.Jobs.GroupBy(j => j.Product).Select(p => p.Any(j => j.On is null) ? BackupReading.Program(p.Key, p.FirstOrDefault(j => j.On is null && j.Version is not null)?.Version) : null).OfType<string>()],
            jobs.GroupBy(j => j.State).ToDictionary(g => g.Key, g => g.Count()), why is null || worst?.Fault is not null ? null : worst?.Title, why, good, backups.Any(j => BackupReading.IsOld(j, now)), BackupReading.Days(counted, now), jobs, d.At, d.LastSeen,
            may(Users.Permissions.BackupStart), may(Users.Permissions.BackupStop), may(Users.Permissions.BackupPrune));
    }

    private static string? Ago(long now, DateTimeOffset seen) => TimeSpan.FromMilliseconds(now - seen.ToUnixTimeMilliseconds()) switch { { TotalDays: >= 2 } t => $"{(int)t.TotalDays} Tagen", { TotalDays: >= 1 } => "1 Tag", _ => null };

    /// <summary>
    /// Server ohne bekannte Sicherung. Nicht dabei sind VMs, die ihr Host sichert: Ihr Name steht in den Läufen eines Programms beim selben Kunden,
    /// oder die VM gehört zu einem Auftrag ihres Proxmox VE.
    /// </summary>
    public async Task<List<BackupMissing>> MissingAsync(IQueryable<AgentEntity> agents, IReadOnlyList<BackupDevice> devices, Func<Guid?, bool> change, CancellationToken ct)
    {
        var saved = devices.Where(d => d.Data.Jobs.Any(j => !j.IsManual && !j.IsTask)).Select(d => d.Id).ToHashSet();
        var named = devices.GroupBy(d => d.CustomerId ?? Guid.Empty).ToDictionary(g => g.Key, g => g.SelectMany(d => d.Data.Machines).ToHashSet(StringComparer.Ordinal));
        var special = new[] { SystemAreas.HomeAssistantBackups };
        var rows = (await agents.Select(a => new
        {
            a.Id, a.Hostname, a.SystemHostname, a.OsDescription, Type = a.DeviceTypeOverride ?? a.DeviceType, a.LastSeenUtc, a.AgentVersion, a.InventoryErrorsJson, a.LastInventoryUtc, a.BackupExempt, a.BackupExemptBy, a.BackupExemptUtc,
            CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId, Customer = a.Site == null ? null : a.Site.Customer!.Name, Site = a.Site == null ? null : a.Site.Name,
            Own = db.AgentSnapshots.Any(s => s.AgentId == a.Id && special.Contains(s.Kind)), Empty = db.AgentSnapshots.Any(s => s.AgentId == a.Id && s.Kind == BackupAreas.Jobs),
        }).ToListAsync(ct)).Where(a => AgentEntity.IsServerLike(AgentEntity.Normalize(a.Type)) && !saved.Contains(a.Id) && !a.Own && a.Type != DeviceTypes.Firewall && a.Type != DeviceTypes.Router).ToList();
        rows.RemoveAll(a => named.GetValueOrDefault(a.CustomerId ?? Guid.Empty) is { } known && (known.Contains(BackupReading.Plain(a.Hostname)) || a.SystemHostname is { Length: > 0 } own && known.Contains(BackupReading.Plain(own))));
        var guests = await GuestsAsync(rows.Where(a => a.CustomerId is not null).Select(a => (a.Id, a.CustomerId!.Value)), devices, ct);
        rows.RemoveAll(a => guests.Contains(a.Id));
        var cutoff = DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        return [.. rows.OrderBy(a => a.Customer).ThenBy(a => a.Hostname, StringComparer.OrdinalIgnoreCase).Select(a => new BackupMissing(a.Id, a.Hostname, tracker.IsConnected(a.Id) && a.LastSeenUtc >= cutoff, a.Customer, a.CustomerId, a.Site,
            SnapshotStore.ParseErrors(a.InventoryErrorsJson).GetValueOrDefault(BackupAreas.Jobs) is { Length: > 0 } error ? $"Nicht lesbar: {error}"
                : a.Empty ? "Ein Backup-Programm ist da, aber kein Auftrag eingerichtet"
                : !AgentFeatures.Supports(a.AgentVersion, AgentFeatures.ManageMinVersion) ? $"Agent {a.AgentVersion} ist zu alt, nötig ist {AgentFeatures.ManageMinVersion}"
                : a.LastInventoryUtc is null ? "Noch keine Inventarisierung" : "Kein bekanntes Backup-Programm gefunden",
            a.OsDescription, a.LastSeenUtc, a.BackupExempt, a.BackupExemptBy, a.BackupExemptUtc, change(a.CustomerId)))];
    }

    /// <summary>Geräte, deren VM zu einem Auftrag ihres Proxmox VE gehört, auch wenn sie im letzten Lauf noch nicht dabei war.</summary>
    private async Task<HashSet<Guid>> GuestsAsync(IEnumerable<(Guid Id, Guid Customer)> open, IReadOnlyList<BackupDevice> devices, CancellationToken ct)
    {
        var covered = new HashSet<Guid>();
        var hosts = devices.Where(d => d.CustomerId is not null).Select(d => (d.CustomerId, d.Id, Guests: d.Data.Jobs.Where(j => j.Product == BackupAreas.ProxmoxVe && BackupReading.State(j, 0) != "off").SelectMany(j => j.Guests).ToHashSet())).Where(d => d.Guests.Count > 0).ToLookup(d => d.CustomerId!.Value);
        foreach (var customer in open.GroupBy(o => o.Customer).Where(c => hosts.Contains(c.Key)))
        {
            var links = await vms.ForAsync(customer.Key, ct);
            foreach (var (id, _) in customer)
                if (links.ByDevice.GetValueOrDefault(id)?.All.Any(g => g.Kind == VmGuests.Proxmox && hosts[customer.Key].Any(h => h.Id == g.HostId && h.Guests.Contains(g.Id.Split('/')[^1]))) == true) covered.Add(id);
        }
        return covered;
    }
}
