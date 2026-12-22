using System.Security.Cryptography;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Speichert BitLocker-Wiederherstellungsschlüssel verschlüsselt und gibt sie einzeln heraus (ab 0.55.0).</summary>
public sealed class BitLockerKeys(IDataProtectionProvider dataProtection)
{
    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.BitLocker.RecoveryKey.v1");

    public string? Reveal(BitLockerKeyEntity row)
    {
        if (row.Secret is null) return null;
        try { return For(row).Unprotect(row.Secret); }
        catch (CryptographicException) { return null; }
    }

    // An Gerät und Schlüssel-ID gebunden: In eine andere Zeile kopiert, lässt sich der Wert nicht lesen.
    private IDataProtector For(BitLockerKeyEntity row) => _protector.CreateProtector(row.AgentId.ToString("N"), row.KeyId);

    public async Task SaveAsync(BastionDbContext db, Guid agentId, IReadOnlyList<BitLockerVolumeDto> volumes, DateTimeOffset now, CancellationToken ct = default)
    {
        var rows = await db.BitLockerKeys.Where(k => k.AgentId == agentId).ToListAsync(ct);
        var (added, removed) = Merge(rows, agentId, volumes, now);
        db.BitLockerKeys.AddRange(added);
        db.BitLockerKeys.RemoveRange(removed);
        await db.SaveChangesAsync(ct);
    }

    internal (List<BitLockerKeyEntity> Added, List<BitLockerKeyEntity> Removed) Merge(List<BitLockerKeyEntity> rows, Guid agentId, IReadOnlyList<BitLockerVolumeDto> volumes, DateTimeOffset now)
    {
        var added = new List<BitLockerKeyEntity>();
        foreach (var r in rows) r.Current = false;
        foreach (var v in volumes.Where(v => v.Drive is { Length: > 0 and <= 8 }).DistinctBy(v => v.Drive).Take(32))
        {
            var keys = (v.Keys ?? []).Where(k => RecoveryKeyDto.IsValid(k.Id, k.Key)).DistinctBy(k => k.Id).Take(8).Select(k => (k.Id, (string?)k.Key)).ToList();
            foreach (var (id, key) in keys.Count > 0 ? keys : [("", null)])
            {
                var row = rows.Concat(added).FirstOrDefault(r => r.Drive == v.Drive && r.KeyId == id);
                if (row is null) added.Add(row = new BitLockerKeyEntity { Id = Guid.CreateVersion7(), AgentId = agentId, Drive = v.Drive, KeyId = id, FirstSeenUtc = now });
                if (key is not null && Reveal(row) != key) row.Secret = For(row).Protect(key);
                row.Label = Clip(v.Label, 64);
                row.Protected = v.Protected;
                row.Method = Clip(v.Method, 32);
                row.State = Known(v.State);
                row.Current = true;
                row.LastSeenUtc = now;
            }
        }
        // Zeilen ohne Schlüssel sind nur für den aktuellen Stand da, Schlüssel bleiben für immer.
        return (added, rows.Where(r => !r.Current && r.KeyId.Length == 0).ToList());
    }

    /// <summary>Legt einen eben erzeugten Schlüssel ab, bevor die Verschlüsselung startet. True, wenn dafür eine neue Zeile entstand.</summary>
    public async Task<bool> StoreAsync(BastionDbContext db, Guid agentId, string drive, RecoveryKeyDto key, DateTimeOffset now, CancellationToken ct = default)
    {
        var rows = await db.BitLockerKeys.Where(k => k.AgentId == agentId && k.Drive == drive).ToListAsync(ct);
        var row = rows.FirstOrDefault(r => r.KeyId == key.Id);
        var added = row is null;
        if (row is null)
        {
            var known = rows.Where(r => r.Current).MaxBy(r => r.LastSeenUtc);
            db.BitLockerKeys.Add(row = new BitLockerKeyEntity
            {
                Id = Guid.CreateVersion7(), AgentId = agentId, Drive = drive, KeyId = key.Id, FirstSeenUtc = now,
                Label = known?.Label, Protected = known?.Protected, Method = known?.Method, State = known?.State,
            });
        }
        if (Reveal(row) != key.Key) row.Secret = For(row).Protect(key.Key);
        row.Current = true;
        row.LastSeenUtc = now;
        await db.SaveChangesAsync(ct);
        return added;
    }

    /// <summary>Liest den Schlüssel aus der Datenbank zurück und vergleicht ihn.</summary>
    public async Task<bool> IsStoredAsync(BastionDbContext db, Guid agentId, string drive, RecoveryKeyDto key, CancellationToken ct = default)
        => await db.BitLockerKeys.AsNoTracking().FirstOrDefaultAsync(k => k.AgentId == agentId && k.Drive == drive && k.KeyId == key.Id, ct) is { } row && Reveal(row) == key.Key;

    /// <summary>Übernimmt den eben abgefragten Stand, damit Geräteseite und Infrastruktur nicht bis zum nächsten Inventar warten.</summary>
    public static async Task ApplyAsync(BastionDbContext db, Guid agentId, BitLockerStatusDto status, CancellationToken ct = default)
    {
        var rows = await db.BitLockerKeys.Where(k => k.AgentId == agentId && k.Current).ToListAsync(ct);
        foreach (var d in status.Drives)
            foreach (var row in rows.Where(r => r.Drive == d.Drive))
            {
                row.State = Known(d.State);
                row.Protected = d.State switch { BitLockerStates.On => true, BitLockerStates.Locked => null, _ => false };
                if (d.Method is not null) row.Method = Clip(d.Method, 32);
            }
        await db.SaveChangesAsync(ct);
    }

    private static string? Known(string? state) => state is not null && BitLockerStates.All.Contains(state) ? state : null;

    private static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
