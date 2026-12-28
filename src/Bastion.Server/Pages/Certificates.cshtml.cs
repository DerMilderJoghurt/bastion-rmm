using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Certificates;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Zertifikate aller Geräte (ab 0.104.0): was abläuft, wer es benutzt und ob es sich selbst erneuert. Gezeigt wird das Inventar, einzelne Geräte lassen sich live abfragen.</summary>
public sealed class CertificatesModel(BastionDbContext db, UserAccess userAccess, CertificateBoard board, CertificateSettings settings, AgentConnectionTracker tracker, AgentActionService actions, DeviceActions deviceActions, AuditLog audit, ILogger<CertificatesModel> log) : PageModel
{
    public const int MaxRows = 5000, MaxPick = 500, MaxLive = 25;

    /// <param name="Old">So viele Geräte haben einen Agent, der noch nicht weiß, wer ein Zertifikat benutzt.</param>
    /// <param name="Total">So viele sind es ohne die Grenze von <see cref="MaxRows"/>.</param>
    /// <param name="Rules">Ab wann gelb und rot, siehe set_certificate_rules.</param>
    /// <param name="CanRules">Der Benutzer darf die Schwellen ändern.</param>
    public sealed record View(IReadOnlyList<CertificateRow> Rows, int Total, int Devices, int Old, bool All, CertificateRules Rules, bool CanRules);

    public View Data { get; private set; } = new([], 0, 0, 0, false, new(), false);
    public bool CanChecks { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.ServicesViewCertificates)) return Forbid();
        CanChecks = access.HasAny(Permissions.AssignmentsView);
        // Nach „Zum Zertifikat“ aus der Suche steht das Gerät in der Adresse, das kann auch ein PC sein.
        Data = await LoadAsync(access, Request.Query["devices"] == "all", ct);
        return Page();
    }

    /// <param name="all">Auch PCs, sonst nur Server.</param>
    public async Task<IActionResult> OnGetDataAsync(bool all, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return access.HasAny(Permissions.ServicesViewCertificates) ? new JsonResult(await LoadAsync(access, all, ct)) : Forbid();
    }

    private async Task<View> LoadAsync(EffectiveAccess access, bool all, CancellationToken ct)
    {
        var rows = await board.RowsAsync(db, access, null, ct);
        if (!all) rows = rows.FindAll(r => r.Server);
        var old = rows.Where(r => r.Old).Select(r => r.Agent).Distinct().Count();
        // Was wegfällt, soll niemandem fehlen: zuerst, was unbenutzt im Speicher liegt.
        var shown = rows.Count <= MaxRows ? rows : [.. rows.OrderBy(r => r.Uses is { Count: 0 }).Take(MaxRows).OrderBy(r => r.To)];
        return new(shown, rows.Count, rows.Select(r => r.Agent).Distinct().Count(), old, all, settings.Current, access.HasGlobal(Permissions.CertificatesManageLimits));
    }

    // ---------- Live abfragen ----------

    /// <summary>Fragt die Geräte jetzt ab und ersetzt ihren Stand im Inventar.</summary>
    /// <param name="ids">Geräte, höchstens <see cref="MaxLive"/> auf einmal.</param>
    public async Task<IActionResult> OnPostRefreshAsync(string? ids, CancellationToken ct)
    {
        var wanted = Guids(ids);
        if (wanted.Count is 0 or > MaxLive) return BadRequest();
        var access = await userAccess.GetAsync(ct);
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.ServicesViewCertificateslive).Where(a => wanted.Contains(a.Id) && a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.Hostname, a.SiteId }).ToListAsync(ct);
        if (agents.Count == 0) return Forbid();
        var user = User.Identity?.Name ?? "";
        var answers = await Task.WhenAll(agents.Select(async a =>
        {
            if (!tracker.IsConnected(a.Id)) return (Agent: a, Result: new AgentActionResult(false, AgentActionService.Offline));
            try { return (Agent: a, Result: await actions.RunAsync(a.Id, AgentActions.SystemList, new Dictionary<string, string> { ["kind"] = AgentActions.SystemCertificates }, user, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return (Agent: a, Result: new AgentActionResult(false, "Agent hat nicht geantwortet.")); }
        }));
        var results = new List<object>();
        foreach (var (a, r) in answers)
        {
            // Konnte das Gerät nur einen Teil lesen, bleibt der vollständige Stand stehen.
            var keep = r.Partial?.Contains(AgentActions.SystemCertificates) == true && await InventoryGaps.HasAsync(db, a.Id, AgentActions.SystemCertificates);
            var stored = r.Ok && !keep && await SystemOps.StoreAsync(db, a.Id, AgentActions.SystemCertificates, r.Output, DateTimeOffset.UtcNow, ct) is not null;
            if (!stored) log.LogInformation("Zertifikate von {Device} nicht neu gelesen: {Message}", a.Hostname, r.Ok ? "Antwort unvollständig oder unlesbar" : r.Message);
            results.Add(new { a.Id, device = a.Hostname, ok = stored, message = Texts.Say(stored ? null : !r.Ok ? r.Message : keep ? "Das Gerät konnte nur einen Teil lesen. Der bisherige Stand bleibt stehen." : "Antwort des Geräts unlesbar.") });
        }
        return new JsonResult(new { results });
    }

    // ---------- Ausblenden ----------

    /// <param name="ids">Kennungen aus der Liste.</param>
    public async Task<IActionResult> OnPostHideAsync(string? ids, string? reason, CancellationToken ct)
    {
        reason = Clean(reason);
        if (reason.Length > 500) return BadRequest();
        if (reason.Length == 0) return new JsonResult(new { ok = false, message = "Bitte eine Begründung angeben." });
        var (rows, bad) = await PickAsync(ids, Permissions.CertificatesManageHide, r => r.Manage, ct);
        if (bad is not null) return bad;
        var agents = rows.Select(r => r.Agent).Distinct().ToList();
        var there = await db.HiddenCertificates.Where(h => agents.Contains(h.AgentId)).ToListAsync(ct);
        foreach (var r in rows)
        {
            var row = there.Find(h => h.AgentId == r.Agent && h.Thumbprint == r.Thumbprint);
            if (row is null) db.HiddenCertificates.Add(row = new() { AgentId = r.Agent, Thumbprint = r.Thumbprint });
            (row.Reason, row.CreatedBy, row.CreatedUtc) = (reason, audit.Actor is { Length: > 64 } long_ ? long_[..64] : audit.Actor, DateTimeOffset.UtcNow);
        }
        await db.SaveChangesAsync(ct);
        await WriteAsync("certificate.hide", rows, ". " + reason, ct);
        return new JsonResult(new { ok = true, message = rows.Count == 1 ? "Ausgeblendet. Es zählt nirgends mehr mit." : $"{rows.Count} Zertifikate ausgeblendet. Sie zählen nirgends mehr mit." });
    }

    public async Task<IActionResult> OnPostShowAsync(string? ids, CancellationToken ct)
    {
        var (rows, bad) = await PickAsync(ids, Permissions.CertificatesManageHide, r => r.Manage && r.Hidden is not null, ct);
        if (bad is not null) return bad;
        var agents = rows.Select(r => r.Agent).Distinct().ToList();
        var there = await db.HiddenCertificates.Where(h => agents.Contains(h.AgentId)).ToListAsync(ct);
        db.HiddenCertificates.RemoveRange(there.Where(h => rows.Exists(r => r.Agent == h.AgentId && r.Thumbprint == h.Thumbprint)));
        await db.SaveChangesAsync(ct);
        await WriteAsync("certificate.show", rows, "", ct);
        return new JsonResult(new { ok = true, message = "Zählt wieder mit." });
    }

    private async Task WriteAsync(string action, IEnumerable<CertificateRow> rows, string more, CancellationToken ct)
    {
        foreach (var g in rows.GroupBy(r => r.Agent))
            await audit.WriteAsync(action, AuditTarget.Device(g.Key, g.First().Device), string.Join(", ", g.Take(5).Select(r => r.Subject)) + (g.Count() > 5 ? $" und {g.Count() - 5} weitere" : "") + more, ct);
    }

    // ---------- Vom Gerät löschen ----------

    /// <summary>Löscht unbenutzte Zertifikate vom Gerät. Der Agent prüft selbst noch einmal, ob es jemand benutzt. Offline wird es vorgemerkt.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        var (rows, bad) = await PickAsync(ids, Permissions.CertificatesManageDelete, r => r.Delete, ct);
        if (bad is not null) return bad;
        var op = SystemOps.Find(AgentActions.SystemCertificates, "delete")!;
        var devices = rows.Select(r => r.Agent).Distinct().ToList();
        var agents = await db.Agents.AsNoTracking().Include(a => a.Site).Where(a => devices.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var results = new List<object>();
        foreach (var r in rows)
            foreach (var store in r.Stores)
            {
                var data = new JsonObject { ["thumbprint"] = r.Thumbprint, ["store"] = store, ["subject"] = r.Subject };
                AgentActionResult done;
                try { done = await deviceActions.RunAsync(agents[r.Agent], op.Permission, AgentActions.SystemAction, SystemOps.Args(op, data.ToJsonString()), op.Audit!, op.Text!(data), ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { done = new(false, "Agent hat nicht geantwortet."); }
                if (done.Ok && !done.Queued()) await SystemOps.StoreAsync(db, r.Agent, op.Area, done.Output, DateTimeOffset.UtcNow, ct);
                results.Add(new { r.Id, r.Device, r.Subject, store, done.Ok, message = Texts.Say(done.Message), queued = done.Queued() });
            }
        return new JsonResult(new { results });
    }

    // ---------- Ab wann gewarnt wird ----------

    public async Task<IActionResult> OnPostRulesAsync(int warn, int bad, int caWarn, bool renewOnly, bool unused, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.CertificatesManageLimits)) return Forbid();
        var rules = new CertificateRules(warn, bad, caWarn, renewOnly, unused);
        if (rules.Error is { } error) return new JsonResult(new { ok = false, message = Texts.Say(error) });
        if (rules != settings.Current)
        {
            await settings.SaveAsync(db, rules, ct);
            await audit.WriteAsync("certificate.rules", null, CertificateSettings.Describe(rules), ct);
        }
        return new JsonResult(new { ok = true, message = "Gespeichert." });
    }

    /// <summary>Die gewählten Zeilen, soweit der Benutzer sie sehen und so behandeln darf.</summary>
    private async Task<(List<CertificateRow> Rows, IActionResult? Bad)> PickAsync(string? ids, string right, Func<CertificateRow, bool> may, CancellationToken ct)
    {
        var wanted = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(CertificateBoard.Parse).Distinct().ToList();
        if (wanted.Count is 0 or > MaxPick || wanted.Contains(null)) return ([], BadRequest());
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(right)) return ([], Forbid());
        var keys = wanted.Select(w => CertificateBoard.IdOf(w!.Value.Agent, w.Value.Thumbprint)).ToHashSet();
        var found = (await board.RowsAsync(db, access, [.. wanted.Select(w => w!.Value.Agent).Distinct()], ct)).FindAll(r => keys.Contains(r.Id));
        if (found.Count == 0) return ([], new JsonResult(new { ok = false, message = "Dieses Zertifikat gibt es dort nicht mehr. Bitte die Seite neu laden." }));
        var good = found.FindAll(r => may(r));
        return good.Count > 0 ? (good, null) : ([], found.Exists(r => access.Has(right, r.CustomerId)) ? new JsonResult(new { ok = false, message = Texts.Say(found[0].Locked) ?? "Das geht bei diesem Zertifikat nicht." }) : Forbid());
    }

    private static string Clean(string? text) => string.Concat((text ?? "").Where(c => !char.IsControl(c) || c == '\n')).Trim();
    private static List<Guid> Guids(string? ids) => [.. (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct()];
}
