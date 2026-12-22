using Bastion.Server.Agents;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>BitLocker-Wiederherstellungsschlüssel (ab 0.55.0): Liste ohne Schlüssel, jeder Schlüssel einzeln auf Klick und mit Eintrag im Activity Feed.</summary>
public sealed partial class DetailsModel
{
    public bool CanBitLocker { get; private set; }
    /// <summary>Für den Hinweis beim Entfernen: Mit dem Gerät verschwinden auch seine Schlüssel.</summary>
    public int StoredBitLockerKeys { get; private set; }

    public async Task<IActionResult> OnGetBitLockerAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.BitLockerView, track: false, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        var rows = await db.BitLockerKeys.AsNoTracking().Where(k => k.AgentId == id).ToListAsync(ct);
        return new JsonResult(new
        {
            minVersion = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.BitLockerMinVersion) ? null : AgentFeatures.BitLockerMinVersion,
            // Ein Schlüssel zählt als alt, sobald ihn das Laufwerk nicht mehr hat.
            volumes = rows.OrderByDescending(r => r.Current).ThenBy(r => r.Drive, StringComparer.OrdinalIgnoreCase).ThenByDescending(r => r.LastSeenUtc).Select(r => new
            {
                id = r.Id, drive = r.Drive, label = r.Label, @protected = r.Protected, method = r.Method, keyId = r.KeyId, hasKey = r.Secret is not null, current = r.Current, seen = r.LastSeenUtc,
            }),
        });
    }

    public async Task<IActionResult> OnPostBitLockerKeyAsync(Guid id, Guid key, bool copy, [FromServices] BitLockerKeys keys, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.BitLockerView, track: false, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        var row = await db.BitLockerKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Id == key && k.AgentId == id, ct);
        if (row is null) return new JsonResult(new { ok = false, message = "Den Schlüssel gibt es nicht mehr." });
        var plain = keys.Reveal(row);
        if (plain is null) return new JsonResult(new { ok = false, message = "Der Schlüssel lässt sich nicht lesen. Er kommt mit dem nächsten Inventar neu." });
        // Erst protokollieren, dann herausgeben.
        await audit.WriteAsync(copy ? "device.bitlocker.copy" : "device.bitlocker.reveal", agent, $"Laufwerk {row.Drive}, Schlüssel-ID {row.KeyId}", ct);
        return new JsonResult(new { ok = true, key = plain });
    }
}
