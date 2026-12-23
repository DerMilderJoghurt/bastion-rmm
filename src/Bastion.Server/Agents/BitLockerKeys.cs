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
        return Read(row.AgentId, row.KeyId, row.Secret);
    }

    public string? Reveal(BitLockerArchiveEntity row) => Read(row.AgentId, row.KeyId, row.Secret);

    private string? Read(Guid agentId, string keyId, string secret)
    {
        try { return For(agentId, keyId).Unprotect(secret); }
        catch (CryptographicException) { return null; }
    }

    // An Gerät und Schlüssel-ID gebunden: In eine andere Zeile kopiert, lässt sich der Wert nicht lesen.
    private IDataProtector For(BitLockerKeyEntity row) => For(row.AgentId, row.KeyId);
    private IDataProtector For(Guid agentId, string keyId) => _protector.CreateProtector(agentId.ToString("N"), keyId);

    public async Task SaveAsync(BastionDbContext db, Guid agentId, IReadOnlyList<BitLockerVolumeDto> volumes, DateTimeOffset now, CancellationToken ct = default)
    {
        var rows = await db.BitLockerKeys.Where(k => k.AgentId == agentId).ToListAsync(ct);
        var before = Snapshot(rows);
        var (added, removed) = Merge(rows, agentId, volumes, now);
        var all = rows.Except(removed).Concat(added).ToList();
        var returned = await ReturnAsync(db, agentId, all, ct);
        db.BitLockerKeys.AddRange(added);
        db.BitLockerKeys.AddRange(returned);
        db.BitLockerKeys.RemoveRange(removed);
        DeviceChanges.Queue(db, agentId, Compare(before, all), now);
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

    /// <summary>
    /// Ist ein Laufwerk eines entfernten Geräts wieder da, kommen alle archivierten Schlüssel dieses Geräts zurück. Maßgeblich sind
    /// Kennung und Schlüssel des Laufwerks, beides zusammen kennt nur, wer es entsperrt hat.
    /// </summary>
    private async Task<List<BitLockerKeyEntity>> ReturnAsync(BastionDbContext db, Guid agentId, List<BitLockerKeyEntity> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.Current && r.Secret is not null).Select(r => r.KeyId).ToList();
        if (ids.Count == 0) return [];
        var hits = await db.BitLockerArchive.AsNoTracking().Where(a => ids.Contains(a.KeyId)).ToListAsync(ct);
        var devices = hits.Where(h => Reveal(h) is { } key && rows.Any(r => r.Current && r.KeyId == h.KeyId && Reveal(r) == key)).Select(h => h.AgentId).Distinct().ToList();
        var returned = new List<BitLockerKeyEntity>();
        if (devices.Count == 0) return returned;
        foreach (var old in await db.BitLockerArchive.Where(a => devices.Contains(a.AgentId)).ToListAsync(ct))
        {
            // Was sich nicht lesen lässt, bleibt im Archiv.
            if (Reveal(old) is not { } key) continue;
            db.BitLockerArchive.Remove(old);
            if (rows.Concat(returned).FirstOrDefault(r => r.Drive == old.Drive && r.KeyId == old.KeyId) is { } known)
            {
                if (old.FirstSeenUtc < known.FirstSeenUtc) known.FirstSeenUtc = old.FirstSeenUtc;
                continue;
            }
            returned.Add(new BitLockerKeyEntity
            {
                Id = Guid.CreateVersion7(), AgentId = agentId, Drive = old.Drive, KeyId = old.KeyId, Label = old.Label, Secret = For(agentId, old.KeyId).Protect(key),
                FirstSeenUtc = old.FirstSeenUtc, LastSeenUtc = old.LastSeenUtc,
            });
        }
        return returned;
    }

    /// <summary>Nach dem Umzug von einem Eintrag zum anderen (siehe DeviceReturn): Die Schlüssel sind noch an das alte Gerät gebunden.</summary>
    public async Task RebindAsync(BastionDbContext db, Guid from, Guid to, CancellationToken ct = default)
    {
        foreach (var row in await db.BitLockerKeys.Where(k => k.AgentId == to && k.Secret != null).ToListAsync(ct))
            if (Reveal(row) is null && Read(from, row.KeyId, row.Secret!) is { } key) row.Secret = For(row).Protect(key);
        await db.SaveChangesAsync(ct);
    }

    // ---- Verlauf ----
    internal sealed record Seen(string Drive, string KeyId, bool Current, bool? Protected, string? State);

    internal static List<Seen> Snapshot(IEnumerable<BitLockerKeyEntity> rows) => rows.Select(r => new Seen(r.Drive, r.KeyId, r.Current, r.Protected, r.State)).ToList();

    /// <summary>
    /// Was sich an Schlüsseln und Schutz geändert hat (ab 0.68.8). Der erste Stand eines Geräts ist keine Änderung. Von einem gesperrten
    /// Laufwerk gibt Windows keine Schlüssel heraus, sie sind dann nicht weg.
    /// </summary>
    internal static List<DeviceChange> Compare(IReadOnlyList<Seen> before, IReadOnlyList<BitLockerKeyEntity> rows)
    {
        var changes = new List<DeviceChange>();
        if (before.Count == 0) return changes;
        foreach (var drive in rows.Where(r => r.Current).GroupBy(r => r.Drive).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var latest = drive.First();
            if (latest.State == BitLockerStates.Locked || latest.State is null && latest.Protected is null) continue;
            var old = before.Where(b => b.Drive == drive.Key).ToList();
            var known = old.Where(b => b.Current).ToList();
            var (had, has) = (known.Where(b => b.KeyId.Length > 0).Select(b => b.KeyId).ToList(), drive.Where(r => r.KeyId.Length > 0).Select(r => r.KeyId).ToList());
            // Nach „gesperrt“ sind dieselben Schlüssel wieder da.
            var wasLocked = known.Any(b => b.State == BitLockerStates.Locked);
            var come = has.Except(had).Where(k => !wasLocked || old.All(b => b.KeyId != k)).ToList();
            var gone = wasLocked ? [] : had.Except(has).ToList();
            var label = $"Laufwerk {drive.Key}, Schlüssel";
            for (var i = 0; i < Math.Max(come.Count, gone.Count); i++)
            {
                var (x, y) = (gone.ElementAtOrDefault(i), come.ElementAtOrDefault(i));
                changes.Add(new(DeviceChanges.BitLocker, x is null ? DeviceChanges.Added : y is null ? DeviceChanges.Removed : DeviceChanges.Changed, label, x, y));
            }
            if (known.FirstOrDefault() is { } last && Text(last.Protected, last.State) is { } a && Text(latest.Protected, latest.State) is { } b && a != b)
                changes.Add(new(DeviceChanges.BitLocker, DeviceChanges.Changed, $"Laufwerk {drive.Key}, Schutz", a, b));
        }
        return changes;
    }

    private static string? Text(bool? on, string? state) => state switch
    {
        BitLockerStates.Off => "Nicht verschlüsselt", BitLockerStates.On => "Schutz an", BitLockerStates.Suspended => "Schutz angehalten", BitLockerStates.Encrypting => "Wird verschlüsselt",
        BitLockerStates.Decrypting => "Wird entschlüsselt", BitLockerStates.EncryptPaused => "Verschlüsselung unterbrochen", BitLockerStates.DecryptPaused => "Entschlüsselung unterbrochen",
        BitLockerStates.Waiting => "Verschlüsselt, noch ohne Schutz", BitLockerStates.TestPending => "Startet nach Neustart", BitLockerStates.Locked => "Gesperrt",
        _ => on switch { true => "Schutz an", false => "Schutz aus", null => null },
    };

    /// <summary>Legt einen eben erzeugten Schlüssel ab, bevor die Verschlüsselung startet. True, wenn dafür eine neue Zeile entstand.</summary>
    public async Task<bool> StoreAsync(BastionDbContext db, Guid agentId, string drive, RecoveryKeyDto key, DateTimeOffset now, CancellationToken ct = default)
    {
        var rows = await db.BitLockerKeys.Where(k => k.AgentId == agentId && k.Drive == drive).ToListAsync(ct);
        var before = Snapshot(rows);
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
            rows.Add(row);
        }
        if (Reveal(row) != key.Key) row.Secret = For(row).Protect(key.Key);
        row.Current = true;
        row.LastSeenUtc = now;
        DeviceChanges.Queue(db, agentId, Compare(before, rows), now);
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
        var before = Snapshot(rows);
        foreach (var d in status.Drives)
            foreach (var row in rows.Where(r => r.Drive == d.Drive))
            {
                row.State = Known(d.State);
                row.Protected = d.State switch { BitLockerStates.On => true, BitLockerStates.Locked => null, _ => false };
                if (d.Method is not null) row.Method = Clip(d.Method, 32);
            }
        DeviceChanges.Queue(db, agentId, Compare(before, rows), DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
    }

    private static string? Known(string? state) => state is not null && BitLockerStates.All.Contains(state) ? state : null;

    private static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
