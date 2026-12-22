using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Dürfen Agents ihre öffentliche IP bei einem Dienst im Internet erfragen, wenn Bastion sie nicht sieht? (ab 0.51.0)</summary>
public sealed class PublicIpSettings
{
    private const string Key = "public_ip.lookup";
    private volatile bool _enabled = true;
    public bool Enabled => _enabled;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _enabled = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) != "false";

    /// <summary>Beim Ausschalten verschwinden auch die gemerkten Adressen, sie würden sonst veralten.</summary>
    public async Task SaveAsync(BastionDbContext db, bool enabled, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = enabled ? "true" : "false";
        await db.SaveChangesAsync(ct);
        _enabled = enabled;
        if (!enabled) await db.Agents.Where(a => a.PublicIp != null).ExecuteUpdateAsync(s => s.SetProperty(a => a.PublicIp, (string?)null), ct);
    }
}
