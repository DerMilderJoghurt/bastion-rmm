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
                row.Current = true;
                row.LastSeenUtc = now;
            }
        }
        // Zeilen ohne Schlüssel sind nur für den aktuellen Stand da, Schlüssel bleiben für immer.
        return (added, rows.Where(r => !r.Current && r.KeyId.Length == 0).ToList());
    }

    private static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
