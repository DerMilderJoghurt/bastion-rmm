using Bastion.Server.Data;
using Bastion.Server.NetworkDevices.Vmware;
using Bastion.Server.ServerRoles.Services;
using Bastion.Server.Virtual;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Backups;

/// <summary>Eine VM oder ein Container und ob etwas sie sichert.</summary>
/// <param name="Host">Host, bei Proxmox im Verbund der Knoten, auf dem sie liegt. Bei VMware das Netzwerkgerät.</param>
/// <param name="Type">„VM“ oder „Container“.</param>
/// <param name="State">gone, none, new, unknown oder ok, siehe <see cref="VmBackups.Judge"/>.</param>
/// <param name="Good">Letzte gute Sicherung.</param>
/// <param name="By">Womit sie gesichert wird, Programm und Job.</param>
/// <param name="Reason">Steht hier etwas, braucht sie kein Backup.</param>
/// <param name="FromDevice">Der Grund steht am Gerät in der VM, geändert wird er unter „Ohne Backup“.</param>
public sealed record VmBackup(string Kind, Guid HostId, string Host, string GuestId, string Name, string Type, bool Running, Guid CustomerId, string? Customer, Guid? DeviceId, string? Device, string State, string Why, long? Good, [property: AsIs] string? By,
    [property: AsIs] string? Reason, string? ReasonBy, DateTimeOffset? ReasonAt, bool FromDevice, IReadOnlyList<Guid> Hosts)
{
    /// <summary>Bleibt nach einem Umzug gleich.</summary>
    public string Key => $"vm-backup:{CustomerId:N}:{Kind}:{GuestId}:{Name}";
    /// <summary>Braucht jemanden, der nachsieht.</summary>
    public bool Open => Reason is null && State is ("none" or "gone");
}

/// <summary>
/// VMs und Container ohne Sicherung (ab 0.114.0). Bei Proxmox VE stehen die Aufträge samt Gästen fest. Bei Hyper-V und VMware zählt, ob ein Programm die VM in seinen
/// Läufen nennt. Weiß Bastion es nicht, heißt es „unbekannt“ und niemand wird gewarnt.
/// </summary>
public sealed class VmBackups(BastionDbContext db, BackupBook book, VmLinks links, TimeProvider time)
{
    public const string Vmware = "vmware";
    private const long Day = 86_400_000;
    /// <summary>So lange gilt eine Sicherung, wenn kein üblicher Abstand bekannt ist.</summary>
    private const long Single = 35 * Day;

    /// <summary>Was über eine VM bekannt ist.</summary>
    /// <param name="Own">Backup-Job, der im Gerät in der VM selbst läuft.</param>
    /// <param name="Known">Der Host kennt alle seine Backup-Jobs (Proxmox VE).</param>
    /// <param name="Job">Job des Hosts, in dem die VM steckt.</param>
    /// <param name="Seen">Letzter Lauf, der die VM nennt.</param>
    /// <param name="Others">Ein Programm nennt andere VMs desselben Hosts und zählt alle auf.</param>
    internal sealed record Facts(BackupJob? Own, bool Known, BackupJob? Job, BackupSeen? Seen, bool Others);

    private static bool Old(long good, long? usual, long now) => now - good > (usual is { } u ? Math.Max(2 * Day, (long)(2.5 * u)) : Single);

    /// <summary>
    /// ok = gesichert, new = steckt in einem Job, der noch nicht lief, gone = wurde gesichert und jetzt nicht mehr, none = noch nie, unknown = nicht zu erkennen.
    /// </summary>
    internal static (string State, string Why, long? Good, string? By) Judge(Facts f, long now)
    {
        string? Name(string product, string? title) => string.IsNullOrEmpty(title) || title == product ? product : $"{product}, {title}";
        if (f.Own is { Good: { } own } mine && !Old(own, mine.Usual, now)) return ("ok", "Sichert sich selbst", own, Name(mine.Product, mine.Title));
        var by = f.Seen is null ? null : Name(f.Seen.Product, f.Seen.Title);
        if (f.Job is { } job)
        {
            by = Name(job.Product, job.Title);
            return f.Seen switch
            {
                null => job.Good is null ? ("new", "Steckt in einem Job, der noch nicht gelaufen ist", null, by) : ("new", "Steckt in einem Job, war aber noch in keinem Lauf dabei", null, by),
                { Good: null } => ("gone", "Steckt in einem Job, aber jeder Lauf ist fehlgeschlagen", null, by),
                { Good: { } good } => Old(good, f.Seen.Usual ?? job.Usual, now) ? ("gone", "Steckt in einem Job, wird aber nicht mehr gesichert", good, by) : ("ok", "Steckt in einem Backup-Job", good, by),
            };
        }
        // Steht fest, dass kein Job des Hosts sie enthält, zählt nur noch ein anderes Programm.
        if (f.Seen is { Good: { } last } seen && !(f.Known && seen.Product == BackupAreas.ProxmoxVe) && !Old(last, seen.Usual, now)) return ("ok", "Wird vom Backup-Programm genannt", last, by);
        if (f.Seen is not null) return f.Known ? ("gone", "Steckt in keinem Backup-Job mehr", f.Seen.Good, by) : ("gone", f.Seen.Good is null ? "Jeder Lauf ist fehlgeschlagen" : "Wird nicht mehr gesichert", f.Seen.Good, by);
        if (f.Known) return ("none", "Steckt in keinem Backup-Job", f.Own?.Good, null);
        return f.Others ? ("none", "Andere VMs dieses Hosts werden gesichert, diese nicht", f.Own?.Good, null) : ("unknown", "Bastion kennt hier kein Backup-Programm, das seine VMs nennt", f.Own?.Good, null);
    }

    private sealed record Guest(string Kind, Guid HostId, string Host, IReadOnlyList<Guid> Hosts, string Id, string Name, bool Container, bool Running, Guid? Device, string? System);

    /// <summary>Alle VMs der Kunden. Wer nicht alles sehen darf, bekommt vom Aufrufer nur die Hosts aus <see cref="VmBackup.Hosts"/>, die er sehen darf.</summary>
    /// <param name="customers">Null = alle Kunden.</param>
    public async Task<List<VmBackup>> LoadAsync(IReadOnlyCollection<Guid>? customers, CancellationToken ct)
    {
        var agents = db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.SiteId != null);
        var kinds = new[] { AgentActions.HyperVList, AgentActions.ProxmoxList };
        var wanted = await agents.Where(a => db.AgentSnapshots.Any(s => s.AgentId == a.Id && kinds.Contains(s.Kind))).Select(a => a.Site!.CustomerId).Distinct().ToListAsync(ct);
        var ware = await db.Vmwares.AsNoTracking().Where(v => v.DataJson != null && (customers == null || customers.Contains(v.Device!.CustomerId))).Select(v => new { v.DeviceId, v.VCenter, v.Device!.Name, v.Device.CustomerId }).ToListAsync(ct);
        var all = wanted.Concat(ware.Select(w => w.CustomerId)).Distinct().Where(c => customers is null || customers.Contains(c)).ToList();
        if (all.Count == 0) return [];

        var names = await db.Customers.AsNoTracking().Where(c => all.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var saved = (await book.LoadAsync(agents.Where(a => all.Contains(a.Site!.CustomerId)), ct)).ToLookup(d => d.CustomerId!.Value);
        var exempt = (await db.VmBackupExempts.AsNoTracking().ToListAsync(ct)).ToLookup(x => (x.CustomerId, x.Kind, x.GuestId));
        var devices = (await agents.Where(a => all.Contains(a.Site!.CustomerId)).Select(a => new { a.Id, Customer = a.Site!.CustomerId, a.Hostname, a.SystemHostname, a.BackupExempt, a.BackupExemptBy, a.BackupExemptUtc }).ToListAsync(ct)).ToLookup(a => a.Customer);
        var now = time.GetUtcNow().ToUnixTimeMilliseconds();
        List<VmBackup> result = [];
        foreach (var customer in all)
        {
            var known = await links.ForAsync(customer, ct);
            var owner = known.ByDevice.GroupBy(d => d.Value.Best).ToDictionary(g => g.Key, g => g.First().Key);
            var guests = known.Groups.Select(g => new Guest(g.Best.Kind, g.Best.HostId, g.Best.Host, [.. g.All.Select(x => x.HostId).Distinct()], g.Best.Id, g.Best.Name, g.Best.IsContainer, g.Best.Running, owner.TryGetValue(g.Best, out var device) ? device : null, null)).ToList();
            var byName = devices[customer].GroupBy(d => BackupReading.Plain(d.SystemHostname ?? d.Hostname)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Id);
            // Ein vCenter nennt auch die VMs seiner Hosts, deshalb zuerst.
            foreach (var host in ware.Where(w => w.CustomerId == customer).OrderByDescending(w => w.VCenter))
            {
                if (await VmwareService.LoadAsync(db, host.DeviceId, ct) is not (var state, _)) continue;
                foreach (var row in state.Tables.GetValueOrDefault("vms") ?? [])
                {
                    var (id, name, system) = (InsightBuilder.Text(row, "id"), InsightBuilder.Text(row, "title"), InsightBuilder.Text(row, "name"));
                    var running = InsightBuilder.Text(row, "state") is not ("Aus" or "Angehalten");
                    if (id.Length == 0 || name.Length == 0 || guests.Exists(g => g.Kind == Vmware && g.HostId != host.DeviceId && g.Name == name && g.Running == running)) continue;
                    guests.Add(new(Vmware, host.DeviceId, host.Name, [host.DeviceId], id, name, false, running, new[] { system, name }.Where(n => n.Length > 0).Select(n => byName.TryGetValue(BackupReading.Plain(n), out var found) ? found : (Guid?)null).FirstOrDefault(d => d is not null), system));
                }
            }

            var programs = saved[customer].ToList();
            var facts = guests.ConvertAll(g => (Guest: g, Facts: FactsOf(g, programs, devices[customer].FirstOrDefault(d => d.Id == g.Device) is { } own ? [own.Hostname, own.SystemHostname] : [])));
            var cut = programs.Exists(p => p.Data.Cut);
            var named = facts.Where(f => f.Facts.Seen is not null).SelectMany(f => f.Guest.Hosts).ToHashSet();
            foreach (var (g, f) in facts)
            {
                var (state, why, good, by) = Judge(f with { Others = !cut && g.Hosts.Any(named.Contains) }, now);
                var own = devices[customer].FirstOrDefault(d => d.Id == g.Device);
                var skip = exempt[(customer, g.Kind, g.Id)].FirstOrDefault(x => g.Hosts.Contains(x.HostId) || x.Name == g.Name);
                var text = skip?.Reason ?? own?.BackupExempt;
                result.Add(new(g.Kind, g.HostId, g.Host, g.Id, g.Name, g.Container ? "Container" : "VM", g.Running, customer, names.GetValueOrDefault(customer), own?.Id, own?.Hostname, state, why, good, by,
                    text, skip?.By ?? own?.BackupExemptBy, skip?.AtUtc ?? own?.BackupExemptUtc, skip is null && text is not null, g.Hosts));
            }
        }
        return [.. result.OrderBy(v => Array.IndexOf(Order, v.State)).ThenBy(v => v.Running ? 0 : 1).ThenBy(v => v.Customer).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static readonly string[] Order = ["gone", "none", "new", "unknown", "ok"];

    private static Facts FactsOf(Guest g, List<BackupDevice> programs, string?[] device)
    {
        var own = programs.FirstOrDefault(p => p.Id == g.Device)?.Data.Jobs.Where(j => !j.IsManual && !j.IsTask && j.Guests.Count == 0 && j.Product is not (BackupAreas.ProxmoxVe or BackupAreas.ProxmoxBackup) && j.Good is not null).MaxBy(j => j.Good);
        var (sure, job, seen) = (false, (BackupJob?)null, (BackupSeen?)null);
        if (g.Kind == VmGuests.Proxmox)
        {
            var number = g.Id.Split('/')[^1];
            var hosts = programs.Where(p => g.Hosts.Contains(p.Id)).ToList();
            var jobs = hosts.SelectMany(h => h.Data.Jobs).Where(j => j.Product == BackupAreas.ProxmoxVe).ToList();
            sure = hosts.Count > 0 && !jobs.Exists(j => j.Fault is not null);
            job = jobs.Where(j => !j.IsManual && j.Guests.Contains(number) && BackupReading.State(j, 0) != "off").MaxBy(j => j.Good ?? 0);
            seen = Newest(hosts.Select(h => h.Data.Seen.GetValueOrDefault("#" + number)));
            // Von Hand oder von woanders auf einen Proxmox Backup Server gesichert, der auch zu Bastion gehört.
            var kind = g.Container ? "ct" : "vm";
            if (programs.SelectMany(p => p.Data.Jobs).Where(j => j.Type == BackupAreas.Guest && j.Id?.EndsWith($":{kind}/{number}", StringComparison.Ordinal) == true && j.Title.Contains($"„{g.Name}“", StringComparison.OrdinalIgnoreCase)).MaxBy(j => j.Good ?? 0) is { Good: not null } stored)
                seen = Newest([seen, new(stored.Good, stored.Usual, sure ? BackupAreas.ProxmoxVe : stored.Product, null)]);
        }
        var words = new[] { g.Name, g.System }.Concat(device).OfType<string>().Where(n => n.Length > 0).Select(BackupReading.Plain).Distinct().ToList();
        // Was ein Proxmox VE sichert, gilt nur für dessen eigene Gäste, die stehen oben.
        var other = Newest(programs.SelectMany(p => words.Select(w => p.Data.Seen.GetValueOrDefault(w))).Where(s => s?.Product is not (null or BackupAreas.ProxmoxVe)));
        return new(own, sure, job, job is null ? Newest([seen, other]) : seen ?? other, false);
    }

    private static BackupSeen? Newest(IEnumerable<BackupSeen?> all) => all.OfType<BackupSeen>().MaxBy(s => s.Good ?? 0);
}
