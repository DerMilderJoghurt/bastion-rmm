using System.Threading.Channels;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Übernimmt nach einer Neuinstallation des Agents den früheren Eintrag des Geräts von selbst (ab 0.91.0), wenn es daran keinen Zweifel gibt, siehe
/// <see cref="DeviceReturn.CertainAsync"/>. Sonst bleibt es beim Vorschlag auf der Geräteseite. Lässt sich unter „Inventar &amp; Aufträge“ abschalten.
/// </summary>
public sealed class AutomaticReturn(IServiceScopeFactory scopes, TimeProvider time, ILogger<AutomaticReturn> logger) : BackgroundService
{
    private const string Key = "device_return.automatic";
    /// <summary>Danach bleibt es beim Vorschlag: An einem Eintrag, der schon länger besteht, hat womöglich jemand gearbeitet.</summary>
    internal static readonly TimeSpan Fresh = TimeSpan.FromHours(24);

    private readonly Channel<Guid> _due = Channel.CreateBounded<Guid>(new BoundedChannelOptions(5000) { FullMode = BoundedChannelFullMode.DropOldest });
    private volatile bool _enabled = true;
    public bool Enabled => _enabled;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _enabled = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) != "false";

    public async Task SaveAsync(BastionDbContext db, bool enabled, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = enabled ? "true" : "false";
        await db.SaveChangesAsync(ct);
        _enabled = enabled;
    }

    /// <summary>Nach einem vollständigen Inventar: Erst dann kennt Bastion Seriennummer, Kennung und MAC-Adresse. Der Agent wartet hier nicht auf das Ergebnis.</summary>
    public void InventoryChanged(Guid agentId)
    {
        if (_enabled) _due.Writer.TryWrite(agentId);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var id in _due.Reader.ReadAllAsync(ct))
        {
            try { await CheckAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Früherer Eintrag von {AgentId} nicht übernommen", id); }
        }
    }

    private async Task CheckAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var since = time.GetUtcNow() - Fresh;
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.CreatedUtc > since, ct);
        if (agent is null || !_enabled) return;
        var returns = scope.ServiceProvider.GetRequiredService<DeviceReturn>();
        if (await returns.CertainAsync(agent, ct) is not { } found || await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == found.Id, ct) is not { } old) return;
        var result = await returns.AdoptAsync(agent, old.Id, AuditLog.SystemActor, ct);
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "device.adopt.auto", result.Ok ? old : agent,
            $"{old.Hostname}, zuletzt online {old.LastSeenUtc?.ToLocalTime():dd.MM.yyyy HH:mm}, {DeviceReturn.Proof(found.Reasons)}", CancellationToken.None, error: result.Ok ? null : result.Message);
        if (result.Ok) logger.LogInformation("Agent {AgentId} führt den früheren Eintrag {Previous} ({Hostname}) weiter", id, old.Id, old.Hostname);
        else logger.LogWarning("Früherer Eintrag {Previous} von {AgentId} nicht übernommen: {Reason}", old.Id, id, result.Message);
    }
}
