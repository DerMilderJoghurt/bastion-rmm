using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Microsoft365;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>
/// BitLocker (ab 0.55.0): Liste ohne Schlüssel, jeder Schlüssel einzeln auf Klick und mit Eintrag im Activity Feed. Ab 0.57.0 auch
/// verschlüsseln, anhalten, fortsetzen und entschlüsseln, mit eigenem Recht.
/// </summary>
public sealed partial class DetailsModel
{
    public bool CanBitLockerKeys { get; private set; }
    public bool CanBitLockerManage { get; private set; }
    public bool CanBitLocker => CanBitLockerKeys || CanBitLockerManage;
    /// <summary>Laufwerke, deren Schutz angehalten ist.</summary>
    public IReadOnlyList<string> SuspendedDrives { get; private set; } = [];
    /// <summary>Für den Hinweis beim Entfernen: Diese Schlüssel kommen ins Archiv.</summary>
    public int StoredBitLockerKeys { get; private set; }

    public async Task<IActionResult> OnGetBitLockerAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeBitLockerAsync(id, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        var rows = await db.BitLockerKeys.AsNoTracking().Where(k => k.AgentId == id).ToListAsync(ct);
        var history = await db.DeviceChanges.AsNoTracking().Where(c => c.AgentId == id && c.Area == DeviceChanges.BitLocker).OrderByDescending(c => c.Id).Take(200)
            .Select(c => new { at = c.AtUtc, kind = c.Kind, name = c.Name, before = c.Before, after = c.After }).ToListAsync(ct);
        return new JsonResult(new
        {
            history,
            // Ein Microsoft 365 des Kunden darf seine Schlüssel herausgeben, und Entra kennt dieses Gerät.
            entra = (await M365Links.VaultsAsync(db, agent, ct)).Count > 0,
            server = agent.EffectiveDeviceType == "Server",
            inventory = tracker.IsConnected(id) && (await userAccess.GetAsync(ct)).Has(Permissions.DevicesInventoryFull, agent.Site?.CustomerId),
            issue = BitLockerIssue.Read(agent.BitLockerIssueJson) is { } issue ? new { kind = issue.Kind, text = issue.Sentence, at = issue.At } : null,
            minVersion = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.BitLockerMinVersion) ? null : AgentFeatures.BitLockerMinVersion,
            controlMinVersion = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.BitLockerControlMinVersion) ? null : AgentFeatures.BitLockerControlMinVersion,
            // Ein Schlüssel zählt als alt, sobald ihn das Laufwerk nicht mehr hat.
            volumes = rows.OrderByDescending(r => r.Current).ThenBy(r => r.Drive, StringComparer.OrdinalIgnoreCase).ThenByDescending(r => r.LastSeenUtc).Select(r => new
            {
                id = r.Id, drive = r.Drive, label = r.Label, @protected = r.Protected, method = r.Method, state = r.State, keyId = r.KeyId, hasKey = r.Secret is not null, current = r.Current, seen = r.LastSeenUtc,
            }),
        });
    }

    /// <summary>Aktueller Stand vom Gerät, ohne Schlüssel.</summary>
    public async Task<IActionResult> OnGetBitLockerStatusAsync(Guid id, [FromServices] BitLockerControl control, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeBitLockerAsync(id, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        var (status, error) = await control.StatusAsync(id, CurrentUser, ct);
        return new JsonResult(new { ok = error is null, message = error, issue = status?.Issue, reason = status?.Reason, home = status?.Home == true, drives = status?.Drives });
    }

    public async Task<IActionResult> OnPostBitLockerActionAsync(Guid id, string op, string drive, bool full, bool test, int restarts, bool clear, [FromServices] BitLockerControl control, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, op switch { "encrypt" => Permissions.BitLockerManageEncrypt, "decrypt" => Permissions.BitLockerManageDecrypt, _ => Permissions.BitLockerManageSuspend }, track: false, ct);
        if (agent is null) return denied!;
        if (agent.OsPlatform != "windows" || op is not ("encrypt" or "suspend" or "resume" or "decrypt") || drive is not [>= 'A' and <= 'Z', ':'] || restarts is < 0 or > 15) return BadRequest();
        var details = $"Laufwerk {drive}";
        AgentActionResult result;
        if (op == "encrypt")
        {
            var outcome = await control.EncryptAsync(id, drive, full, test, CurrentUser, ct);
            result = outcome.Result;
            details += (full ? ", ganzes Laufwerk" : ", nur belegter Speicher") + (test ? ", nach Hardwaretest" : "") + (outcome.KeyId is null ? "" : $", Schlüssel-ID {outcome.KeyId}");
        }
        else
        {
            result = await control.RunAsync(id, op, drive, CurrentUser, ct, ("restarts", restarts.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("clear", clear ? "1" : "0"));
            if (op == "suspend") details += restarts switch { 0 => ", bis zum Fortsetzen", 1 => ", bis zum nächsten Neustart", _ => $", für {restarts} Neustarts" };
            if (op == "decrypt" && clear) details += ", übrige Entsperrschlüssel gelöscht";
        }
        // Der Auftrag ist auf dem Gerät gelaufen, sein Eintrag darf nicht am geschlossenen Tab scheitern.
        await audit.WriteAsync("device.bitlocker." + op, agent, details, CancellationToken.None, result.Failure());
        if (result.Ok) await hub.RequestInventoryAsync(tracker, id);
        return Json(result, null);
    }

    private async Task<(AgentEntity? Agent, IActionResult? Denied)> AuthorizeBitLockerAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesView, track: false, ct);
        if (agent is null) return (null, denied);
        var access = await userAccess.GetAsync(ct);
        return access.Has(Permissions.BitLockerViewList, agent.Site?.CustomerId) || access.Has(Permissions.Any.BitLockerManage, agent.Site?.CustomerId) ? (agent, null) : (null, Forbid());
    }

    public async Task<IActionResult> OnPostBitLockerKeyAsync(Guid id, Guid key, bool copy, [FromServices] BitLockerKeys keys, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.BitLockerViewKeys, track: false, ct);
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

    /// <summary>Löscht einen früheren Schlüssel, den kein Laufwerk mehr hat (ab 0.68.8). Aktuelle kämen mit dem nächsten Inventar zurück.</summary>
    public async Task<IActionResult> OnPostBitLockerForgetAsync(Guid id, Guid key, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.BitLockerViewList, track: false, ct);
        if (agent is null) return denied!;
        if (!(await userAccess.GetAsync(ct)).Has(Permissions.BitLockerManageForget, agent.Site?.CustomerId)) return Forbid();
        var row = await db.BitLockerKeys.FirstOrDefaultAsync(k => k.Id == key && k.AgentId == id, ct);
        if (row is null) return new JsonResult(new { ok = false, message = "Den Schlüssel gibt es nicht mehr." });
        if (row.Current) return new JsonResult(new { ok = false, message = "Das Laufwerk hat diesen Schlüssel noch, deshalb bleibt er gespeichert." });
        db.BitLockerKeys.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("device.bitlocker.delete", agent, $"Laufwerk {row.Drive}, Schlüssel-ID {row.KeyId}", ct);
        return new JsonResult(new { ok = true, message = "Schlüssel gelöscht." });
    }
}
