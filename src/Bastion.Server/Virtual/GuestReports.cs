using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Virtual;

/// <summary>Änderungen an VMs und Containern, die ein Host zwischen zwei Inventaren meldet (ab 0.80.0). Die Zuordnung zu den Geräten liest denselben Stand.</summary>
public static class GuestReports
{
    public static async Task SaveAsync(BastionDbContext db, Guid agent, GuestChangesDto changes, DateTimeOffset now, CancellationToken ct)
    {
        if (changes is not { Kind: AgentActions.HyperVList or AgentActions.ProxmoxList, List.Length: > 0 and <= SnapshotStore.MaxChars }) return;
        if (SnapshotStore.Normalize(changes.Kind, changes.List) is not { } list) return;
        var proxmox = changes.Kind == AgentActions.ProxmoxList;
        var present = VmGuests.Ids(changes.Kind, list);
        await MergeAsync(db, agent, proxmox ? AgentActions.ProxmoxDetails : AgentActions.HyperVDetails, changes.Details, present, now, ct);
        if (proxmox) await MergeAsync(db, agent, AgentActions.ProxmoxAllSnapshots, changes.Snapshots, present, now, ct);
        await SnapshotStore.SaveAsync(db, agent, changes.Kind, list, now, ct);
    }

    private static async Task MergeAsync(BastionDbContext db, Guid agent, string kind, IReadOnlyDictionary<string, string>? changed, HashSet<string> present, DateTimeOffset now, CancellationToken ct)
    {
        var known = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent && s.Kind == kind).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        // Ohne neue Einzelheiten bleibt der Stand mit seinem Zeitpunkt, wie er ist. Was es nicht mehr gibt, räumt die nächste Änderung oder das Inventar weg.
        if (changed is not { Count: > 0 } || changed.Values.Sum(v => (long)v.Length) > SnapshotStore.MaxChars) return;
        if (SnapshotStore.Normalize(kind, GuestDetails.Merge(known, changed, present)) is { Length: <= SnapshotStore.MaxChars } merged) await SnapshotStore.SaveAsync(db, agent, kind, merged, now, ct);
    }
}
