using Bastion.Server.Data;
using Bastion.Server.Topology;

namespace Bastion.Server.Pages.Shared;

/// <summary>„Hängt ab von“ auf der Karte „Überwachung“ (ab 0.83.0), siehe <see cref="Dependencies"/>.</summary>
public sealed record DependsOnBox(string Action, Guid? Wish, string? Found, IReadOnlyList<(Guid Id, string Name)> Options, bool CanEdit, Dependencies.Blocked? Blocked, IReadOnlyList<Dependencies.Node> Children)
{
    public static async Task<DependsOnBox> ForAsync(Dependencies dependencies, BastionDbContext db, Guid device, Guid? wish, string action, bool canEdit, CancellationToken ct)
    {
        var map = await dependencies.MapAsync(ct);
        var self = map.GetValueOrDefault(device);
        // Was selbst an diesem Gerät hängt, kann nicht davor stehen.
        var options = self?.Customer is null ? [] : map.Values.Where(n => n.Id != device && n.Customer == self.Customer && Dependencies.Above(map, n.Id).All(a => a.Id != device)).OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).Select(n => (n.Id, n.Name)).ToList();
        if (wish is { } w && w != Dependencies.Nothing && options.TrueForAll(o => o.Id != w) && map.TryGetValue(w, out var chosen)) options.Insert(0, (w, chosen.Name));
        return new(action, wish, self?.Found is { } found ? map.GetValueOrDefault(found)?.Name : null, options, canEdit, (await dependencies.NowAsync(db, ct)).Behind.GetValueOrDefault(device), [.. map.Values.Where(n => n.Parent == device).OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }
}
