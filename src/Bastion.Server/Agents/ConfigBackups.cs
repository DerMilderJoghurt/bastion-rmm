using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Sicherung der Einstellungen von OPNsense und pfSense (ab 0.81.0). Mit jedem Inventar nennt das Gerät die Prüfsumme seiner config.xml. Kennt
/// Bastion sie noch nicht, holt es die Datei, sofern das am Gerät nicht abgeschaltet ist. Sie enthält Kennwörter und private Schlüssel, liegt deshalb
/// verschlüsselt in der Datenbank und kommt nie ins Log.
/// </summary>
public sealed class ConfigBackups(IServiceScopeFactory scopes, AgentActionService actions, IDataProtectionProvider dataProtection, TimeProvider time, ILogger<ConfigBackups> logger) : BackgroundService
{
    /// <summary>So viele Stände behält Bastion je Gerät, der älteste fällt zuerst weg.</summary>
    public const int Keep = 50;
    private const int MaxSize = 30_000_000;

    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.ConfigBackup.v1");
    private readonly Channel<Guid> _due = Channel.CreateBounded<Guid>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
    // Von Hand und von selbst zugleich ergäbe denselben Stand doppelt.
    private readonly SemaphoreSlim _one = new(1);

    private sealed record Answer(string? Title, string? Account, DateTimeOffset? Changed, string? Version, string? Sha256, string? Data);

    /// <summary>Nach einem Inventar: Im Hintergrund nachsehen, ob sich etwas geändert hat.</summary>
    public void InventoryChanged(Guid agentId) => _due.Writer.TryWrite(agentId);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var id in _due.Reader.ReadAllAsync(ct))
        {
            try { await CheckAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Einstellungen von {AgentId} nicht gesichert", id); }
        }
    }

    private async Task CheckAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && !a.ConfigBackupOff, ct);
        if (agent is null || !Supports(agent)) return;
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind == SystemAreas.FirewallHistory).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        if (AreaRows.Read(json).FirstOrDefault(r => r.GetValueOrDefault("state") as string == "Aktuell")?.GetValueOrDefault("sha256") is not string sum || await db.ConfigBackups.AnyAsync(b => b.AgentId == id && b.Sha256 == sum, ct)) return;
        var (result, row) = await TakeAsync(db, id, null, ct);
        if (row is null) { logger.LogWarning("Einstellungen von {Host} nicht gesichert: {Reason}", agent.Hostname, result.Message); return; }
        logger.LogInformation("Einstellungen von {Host} gesichert, {Size} Bytes", agent.Hostname, row.Size);
    }

    public static bool Supports(AgentEntity agent) => agent.SmallJson is not null && SmallAgents.Can(agent, AgentActions.FirewallConfig);

    /// <summary>Holt den jetzigen Stand. Ist er schon gesichert, bleibt es bei dem einen.</summary>
    public async Task<(AgentActionResult Result, ConfigBackupEntity? Row)> TakeAsync(BastionDbContext db, Guid agentId, string? user, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            var result = await actions.RunAsync(agentId, AgentActions.FirewallConfig, new Dictionary<string, string>(), user ?? "Bastion", ct);
            if (!result.Ok) return (result with { Output = null }, null);
            if (Read(result.Output) is not { } found) return (new(false, "Die Antwort des Geräts ist unvollständig, bitte noch einmal versuchen."), null);
            var (answer, packed, size) = found;
            if (await db.ConfigBackups.AsNoTracking().Where(b => b.AgentId == agentId && b.Sha256 == answer.Sha256).FirstOrDefaultAsync(ct) is { } known)
                return (new(true, "Seit der letzten Sicherung hat sich nichts geändert."), known);
            var row = Make(agentId, time.GetUtcNow(), answer, packed, size, user);
            db.ConfigBackups.Add(row);
            await db.SaveChangesAsync(ct);
            var old = await db.ConfigBackups.Where(b => b.AgentId == agentId).OrderByDescending(b => b.AtUtc).Skip(Keep).Select(b => b.Id).ToListAsync(ct);
            if (old.Count > 0) await db.ConfigBackups.Where(b => old.Contains(b.Id)).ExecuteDeleteAsync(ct);
            return (new(true, "Einstellungen gesichert."), row);
        }
        finally { _one.Release(); }
    }

    private ConfigBackupEntity Make(Guid agentId, DateTimeOffset at, Answer answer, byte[] packed, long size, string? user)
    {
        var row = new ConfigBackupEntity
        {
            Id = Guid.CreateVersion7(at), AgentId = agentId, AtUtc = at, ChangedUtc = answer.Changed?.ToUniversalTime(), Title = Clip(answer.Title, 300) ?? "", Account = Clip(answer.Account, 200),
            Version = Clip(answer.Version, 255), Size = size, Sha256 = answer.Sha256!, CreatedBy = Clip(user, 64),
        };
        row.Secret = For(row).Protect(packed);
        return row;
    }

    /// <summary>Für die Demo: ein Stand aus der Antwort eines Geräts, wie sie <see cref="TakeAsync"/> bekommt.</summary>
    internal ConfigBackupEntity Make(Guid agentId, DateTimeOffset at, string output) => Read(output) is { } f ? Make(agentId, at, f.Answer, f.Packed, f.Size, null) : throw new ArgumentException("unvollständig", nameof(output));

    /// <summary>Die config.xml im Klartext, null = nicht mehr lesbar, zum Beispiel nach dem Einspielen einer Sicherung ohne Schlüssel.</summary>
    public byte[]? Reveal(ConfigBackupEntity row)
    {
        try { return Unpack(For(row).Unprotect(row.Secret)); }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException) { return null; }
    }

    private IDataProtector For(ConfigBackupEntity row) => _protector.CreateProtector(row.AgentId.ToString("N"), row.Id.ToString("N"));

    /// <summary>Nur vollständig und mit passender Prüfsumme, sonst null.</summary>
    private static (Answer Answer, byte[] Packed, long Size)? Read(string? output)
    {
        try
        {
            if (JsonSerializer.Deserialize<Answer>(output ?? "", JsonSerializerOptions.Web) is not { Data: { } data, Sha256: { } sum } answer) return null;
            var packed = Convert.FromBase64String(data);
            var plain = Unpack(packed);
            return Convert.ToHexStringLower(SHA256.HashData(plain)) == sum ? (answer, packed, plain.LongLength) : null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidDataException) { return null; }
    }

    private static byte[] Unpack(byte[] packed)
    {
        using var gzip = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress);
        using var plain = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = gzip.Read(buffer)) > 0;)
        {
            if (plain.Length + n > MaxSize) throw new InvalidDataException("zu groß");
            plain.Write(buffer, 0, n);
        }
        return plain.ToArray();
    }

    private static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length > max ? t[..max] : t;
}
