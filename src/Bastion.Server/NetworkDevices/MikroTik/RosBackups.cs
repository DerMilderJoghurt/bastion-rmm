using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>
/// Sichert die Einstellungen von MikroTik-Routern (ab 0.83.0): als lesbare Befehle zum Vergleichen und, wenn SSH eingeschaltet ist, dazu als vollständige Datei zum Zurückspielen.
/// Beides enthält Kennwörter und Schlüssel. Es liegt verschlüsselt in der Datenbank und kommt nie ins Log.
/// </summary>
public sealed class RosBackups(RosClient routers, SshRunner ssh, SshFiles files, IDataProtectionProvider dataProtection, TimeProvider time)
{
    /// <summary>So viele Stände behält Bastion je Router, von den vollständigen nur die neuesten.</summary>
    public const int Keep = 100, KeepBinary = 15;
    private const int MaxSize = 64 * 1024 * 1024;
    private const string File = "bastion-sicherung";
    /// <summary>Bei mehreren Änderungen hintereinander muss die große Datei nicht jedes Mal mit.</summary>
    private static readonly TimeSpan BinaryEvery = TimeSpan.FromHours(1);

    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.MikroTikBackup.v1");

    /// <summary>Holt den jetzigen Stand. Hat sich nichts geändert, bleibt es beim letzten.</summary>
    /// <param name="reason">Wofür, etwa „vor: Filterregel gelöscht“.</param>
    /// <param name="user">null = von selbst.</param>
    /// <param name="full">Die vollständige Datei auf jeden Fall mitnehmen.</param>
    public async Task<(MikroTikBackupEntity? Row, bool New, string? Error)> TakeAsync(BastionDbContext db, NetworkDeviceEntity device, string reason, string? user, bool full, CancellationToken ct)
    {
        var state = await db.MikroTiks.FirstOrDefaultAsync(m => m.DeviceId == device.Id, ct);
        if (state is null) return (null, false, "Bastion hat diesen Router noch nicht gelesen.");
        var major = Ros.Version(state.Version)?.Major ?? 7;
        var answer = await routers.RunAsync(device, [new RosCommand(major >= 7 ? "/export show-sensitive" : "/export", 120)], ct, user ?? "Bastion");
        var now = time.GetUtcNow();
        var text = Normal(answer.Results.FirstOrDefault()?.Output);
        if (answer.FirstProblem is { } problem || text.Length < 20)
        {
            state.BackupProblem = Clip(answer.FirstProblem ?? "Der Router hat keine Einstellungen geliefert. Dem Benutzer fehlen dort vermutlich die Rechte „read“ und „sensitive“.", 500);
            await db.SaveChangesAsync(ct);
            return (null, false, state.BackupProblem);
        }
        (state.BackupCheckedUtc, state.BackupProblem) = (now, null);
        var sum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Body(text))));
        var last = await db.MikroTikBackups.Where(b => b.DeviceId == device.Id).OrderByDescending(b => b.AtUtc).FirstOrDefaultAsync(ct);
        var known = last?.Sha256 == sum;
        if (known && (last!.Binary is not null || !device.Ssh) && !full) { await db.SaveChangesAsync(ct); return (last, false, null); }
        var binary = device.Ssh && (full || !await db.MikroTikBackups.AnyAsync(b => b.DeviceId == device.Id && b.Binary != null && b.AtUtc > now - BinaryEvery, ct)) ? await FullAsync(device, user, ct) : null;
        if (known && binary is null) { await db.SaveChangesAsync(ct); return (last, false, null); }
        var row = known ? last! : new MikroTikBackupEntity { Id = Guid.CreateVersion7(), DeviceId = device.Id, AtUtc = now, Sha256 = sum, Version = Clip(state.Version, 64), Reason = Clip(reason, 300)!, CreatedBy = Clip(user, 64) };
        if (!known)
        {
            row.Export = Seal(row, Encoding.UTF8.GetBytes(text));
            db.MikroTikBackups.Add(row);
        }
        if (binary is not null) row.Binary = Seal(row, binary);
        row.Size = text.Length + (binary?.LongLength ?? 0);
        await db.SaveChangesAsync(ct);
        await db.MikroTikBackups.Where(b => b.DeviceId == device.Id).OrderByDescending(b => b.AtUtc).Skip(Keep).ExecuteDeleteAsync(ct);
        var old = await db.MikroTikBackups.Where(b => b.DeviceId == device.Id && b.Binary != null).OrderByDescending(b => b.AtUtc).Skip(KeepBinary).Select(b => b.Id).ToListAsync(ct);
        if (old.Count > 0) await db.MikroTikBackups.Where(b => old.Contains(b.Id)).ExecuteUpdateAsync(s => s.SetProperty(b => b.Binary, (byte[]?)null), ct);
        return (row, true, null);
    }

    /// <summary>Die vollständige Datei. Am Router liegt sie nur, bis sie abgeholt ist.</summary>
    private async Task<byte[]?> FullAsync(NetworkDeviceEntity device, string? user, CancellationToken ct)
    {
        if (device.MonitorId is not { } agent) return null;
        var get = files.Get(agent, File + ".backup");
        var answer = await ssh.RunAsync(device, [SshStep.Run($"/system backup save name={File} dont-encrypt=yes", 60), get, SshStep.Run($"/file remove [find name=\"{File}.backup\"]")], ct, user: user ?? "Bastion");
        return files.Take(get, answer.Results.ElementAtOrDefault(1));
    }

    /// <summary>Spielt eine vollständige Sicherung zurück. Der Router startet dabei neu.</summary>
    public async Task<string?> RestoreAsync(NetworkDeviceEntity device, MikroTikBackupEntity row, string user, CancellationToken ct)
    {
        if (!device.Ssh || device.MonitorId is not { } agent) return "Zum Zurückspielen muss SSH an diesem Gerät eingeschaltet sein.";
        if (Full(row) is not { } content) return "Diese Sicherung ist nicht mehr lesbar.";
        var put = files.Put(agent, File + ".backup", content);
        // Erst nach dem Abmelden, sonst bricht der Neustart den Befehl ab.
        var answer = await ssh.RunAsync(device, [put, SshStep.Run($":delay 1s; /system backup load name={File} password=\"\"", 30, mayDrop: true)], ct, user: user);
        files.Take(put, null);
        return answer.State != SshStates.Ok && answer.Results.Count < 2 ? answer.Message ?? "Der Router hat die Sicherung nicht angenommen." : answer.Results.Take(2).FirstOrDefault(r => r.Error is not null)?.Error ?? Ros.Problem(answer.Results.ElementAtOrDefault(1)?.Output ?? "");
    }

    /// <summary>Die Befehle, null = nicht mehr lesbar, zum Beispiel nach dem Einspielen einer Datenbanksicherung ohne Schlüssel.</summary>
    public string? Text(MikroTikBackupEntity row) => Open(row, row.Export) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;
    public byte[]? Full(MikroTikBackupEntity row) => row.Binary is { } binary ? Open(row, binary) : null;

    /// <summary>Fertige Sicherung für die Demo.</summary>
    internal MikroTikBackupEntity Make(Guid device, DateTimeOffset at, string text, string? version, string reason, string? user, int binary)
    {
        var row = new MikroTikBackupEntity { Id = Guid.CreateVersion7(at), DeviceId = device, AtUtc = at, Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Body(text)))), Version = version, Reason = reason, CreatedBy = user, Size = text.Length + binary };
        (row.Export, row.Binary) = (Seal(row, Encoding.UTF8.GetBytes(text)), Seal(row, new byte[binary]));
        return row;
    }

    private IDataProtector For(MikroTikBackupEntity row) => _protector.CreateProtector(row.DeviceId.ToString("N"), row.Id.ToString("N"));

    private byte[] Seal(MikroTikBackupEntity row, byte[] plain)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal)) gzip.Write(plain);
        return For(row).Protect(packed.ToArray());
    }

    private byte[]? Open(MikroTikBackupEntity row, byte[] sealedBytes)
    {
        try
        {
            using var gzip = new GZipStream(new MemoryStream(For(row).Unprotect(sealedBytes)), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = gzip.Read(buffer)) > 0;)
            {
                if (plain.Length + n > MaxSize) return null;
                plain.Write(buffer, 0, n);
            }
            return plain.ToArray();
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException) { return null; }
    }

    private static string Normal(string? text) => string.Join('\n', (text ?? "").Replace("\0", "").Replace("\r", "").Split('\n').Select(l => l.TrimEnd())).Trim('\n');
    /// <summary>Ohne die Kopfzeilen, darin steht die Uhrzeit.</summary>
    internal static string Body(string text) => string.Join('\n', Normal(text).Split('\n').SkipWhile(l => l.StartsWith('#')));
    private static string? Clip(string? text, int max) => text is { } t && t.Length > max ? t[..max] : text;
}
