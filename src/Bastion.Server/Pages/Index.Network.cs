using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

public sealed partial class IndexModel
{
    /// <summary>Netzwerkgeräte als Zeilen der Geräteliste (ab 0.66.0). Sie haben keinen Agent, Spalten dazu bleiben leer.</summary>
    private DeviceRow NetworkRow(NetworkDeviceEntity d, EffectiveAccess access, ExtraColumns extras, Remote.NetworkLocks locks)
    {
        var link = NetworkDeviceLink.For(d, access, tracker, locks);
        var state = NetworkDeviceState.For(d, link);
        var tags = extras.TagsOf(d.Id, d.Tags);
        return new DeviceRow(d.Id, d.Name, tags.Tags, d.Customer?.Name, d.CustomerId, d.Site?.Name, d.SiteId, null, NetworkDeviceKinds.Class,
            state.Key == "online", false, false, "", d.Ip ?? d.Host, null, "", false, 0, d.LastSeenUtc,
            Platform: NetworkDeviceKinds.Platform, Acts: link.Acts, X: extras.Values(d), State: state, Net: link, Look: NetworkDeviceKinds.Find(d.Kind).View, TagFrom: tags.From);
    }

    /// <summary>Vorgaben für „Netzwerkgerät hinzufügen“: Kunde und Standort, nach denen die Liste gerade gefiltert ist.</summary>
    public string NetworkDefaults => System.Text.Json.JsonSerializer.Serialize(Filter.Split(':') switch
    {
        ["c", var id] => new { customer = id, site = (string?)null },
        ["s", var id] => new { customer = SiteOptions.FirstOrDefault(s => s.SiteId.ToString() == id)?.CustomerId.ToString() ?? "", site = (string?)id },
        _ => new { customer = "", site = (string?)null },
    });

    private const string NoCustomer = "Netzwerkgeräte brauchen einen Kunden und lassen sich nicht auf „nicht zugeordnet“ setzen.";

    /// <summary>Tags, Verschieben und Entfernen für die markierten Netzwerkgeräte. Alles andere braucht einen Agent.</summary>
    /// <param name="devices">Schon gegen das Recht geprüft.</param>
    private async Task BulkNetworkAsync(string op, List<NetworkDeviceEntity> devices, IReadOnlyList<string> plus, IReadOnlyList<string> minus, Guid? customer, Guid? site, string target, CancellationToken ct)
    {
        switch (op)
        {
            case "tags":
                foreach (var d in devices) d.Tags = MergeTags(d.Tags, plus, minus);
                break;
            case "site":
                foreach (var d in devices) NetworkDeviceService.Move(d, customer!.Value, site);
                break;
            default:
                await networkDevices.RemoveAsync(devices, ct);
                return;
        }
        await db.SaveChangesAsync(ct);
        foreach (var d in devices) await audit.WriteAsync(op == "tags" ? "device.tags" : "device.site", d, op == "tags" ? TagChange(plus, minus) : target, ct);
    }

    internal static List<string> MergeTags(IEnumerable<string> tags, IReadOnlyList<string> plus, IReadOnlyList<string> minus)
    {
        var list = tags.Where(t => !minus.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var t in plus)
            if (list.Count < Pages.Devices.DetailsModel.MaxTags && !list.Contains(t, StringComparer.OrdinalIgnoreCase)) list.Add(t);
        return list;
    }

    internal static string TagChange(IReadOnlyList<string> plus, IReadOnlyList<string> minus) => string.Join(", ", plus.Select(t => "+" + t).Concat(minus.Select(t => "−" + t)));
}
