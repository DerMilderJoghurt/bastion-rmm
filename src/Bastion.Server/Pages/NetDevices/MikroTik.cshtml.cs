using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.NetDevices;

/// <summary>Ein MikroTik-Router von innen (ab 0.83.0): alle Bereiche ansehen und ändern, Sicherungen, Befehle und Verkehr.</summary>
public sealed class MikroTikModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, RosChanges changes, RosBackups backups, RosFlows flows, NetworkDeviceMonitor monitor, RemoteGate gate, AuditLog audit) : PageModel
{
    public NetworkDeviceEntity Device { get; private set; } = new();
    public MikroTikState? State { get; private set; }
    public bool Online { get; private set; }
    public bool CanManage { get; private set; }
    public bool CanCommand { get; private set; }
    public bool CanBackup { get; private set; }
    /// <summary>Warum eine Regel das Steuern sperrt.</summary>
    public string? Locked { get; private set; }

    private const string Hidden = "••••••••";

    private Func<string, bool> _may = _ => false;

    private async Task<IActionResult?> AuthorizeAsync(Guid id, string permission, CancellationToken ct, bool changes = true)
    {
        var device = await NetworkDeviceLink.WithDetails(db.NetworkDevices).FirstOrDefaultAsync(d => d.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (device is null || !access.Has(Permissions.DevicesViewMikrotik, device.CustomerId)) return NotFound();
        if (!access.Has(permission, device.CustomerId)) return Forbid();
        Device = device;
        (CanManage, CanCommand, CanBackup) = (access.Has(Permissions.Any.MikroTikManage, device.CustomerId), access.Has(Permissions.Any.MikroTikCommand, device.CustomerId), access.Has(Permissions.Any.ConfigBackup, device.CustomerId));
        _may = right => access.Has(right, device.CustomerId);
        Online = device.MonitorId is { } agent && tracker.IsConnected(agent);
        if (permission == Permissions.DevicesViewMikrotik && !changes) return null;
        Locked = CanManage || CanCommand ? await gate.DenyAsync(device, ct, RemoteFunctions.Router) : null;
        return changes && Locked is not null && permission != Permissions.DevicesViewMikrotik ? Answer(ChangeResult.No(Locked)) : null;
    }

    private static JsonResult Answer(ChangeResult r) => new(new { state = r.State, message = r.Message, output = r.Output, id = r.NewId });
    private string Who => User.Identity?.Name ?? "Bastion";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewMikrotik, ct) is { } denied) return denied;
        State = await MikroTikState.LoadAsync(db, id, ct);
        return State is null ? Redirect($"/network-devices/{id}") : Page();
    }

    /// <summary>Beschreibung aller Bereiche für mikrotik.js.</summary>
    public string Definitions => Bastion.Server.Languages.Texts.JsonExact(new
    {
        areas = RosCatalog.All.Select(a => new
        {
            key = a.Key, group = a.Group, label = a.Label, hint = a.Hint, harmless = a.Harmless, move = a.Move, power = a.Power, add = a.Add && Allowed(a), change = a.Change && Allowed(a), toggle = a.Toggle && Allowed(a), remove = a.Remove && Allowed(a), keep = a.Keep,
            fields = a.Fields.Select(Field),
            actions = RosActions.All.Where(x => x.Area == a.Key && _may(RosRights.Of(x)) && Locked is null).Select(Action),
        }),
        forms = RosCatalog.Forms.Select(f => new { key = f.Key, label = f.Label, change = _may(RosRights.OfForm(f.Key)) && Locked is null, fields = f.Fields.Select(Field) }),
        actions = RosActions.All.Where(x => x.Area is null && _may(RosRights.Of(x)) && Locked is null).Select(Action),
        minutes = RosPlans.Minutes,
    });
    private bool Allowed(RosArea a) => Locked is null && _may(RosRights.Of(a));
    private static object Field(RosField f) => new { key = f.Key, label = f.Label, kind = f.Kind, options = f.Options, edit = f.Edit, show = f.Show, required = f.Required, onlyNew = f.OnlyNew, hint = f.Hint };
    private static object Action(RosAction a) => new { key = a.Key, label = a.Label, confirm = a.Confirm, shows = a.Shows, fields = a.Fields?.Select(Field) };

    /// <summary>Der gespeicherte Stand aller Bereiche.</summary>
    public async Task<IActionResult> OnGetStateAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewMikrotik, ct, false) is { } denied) return denied;
        if (await db.MikroTiks.AsNoTracking().FirstOrDefaultAsync(m => m.DeviceId == id, ct) is not { } row || MikroTikState.Parse(row.DataJson) is not { } state) return NotFound();
        return new JsonResult(new
        {
            at = row.AtUtc, via = row.Via, online = Online, areas = Shown(state), latest = row.Latest, outdated = state.Outdated, firmware = state.FirmwareBehind,
            pending = PendingChange.Parse(row.PendingJson) is { } p ? new { p.What, p.By, p.AtUtc, p.UntilUtc, p.Full, p.State } : null,
            backup = new { off = row.BackupOff, at = row.BackupCheckedUtc, problem = row.BackupProblem, count = await db.MikroTikBackups.CountAsync(b => b.DeviceId == id, ct), full = Device.Ssh },
            flow = new { on = row.Flow, at = row.FlowUtc, problem = row.FlowProblem },
            // Einträge, deren Tabelle leer bleibt, aber die es gibt.
            actions = RosActions.All.Where(a => a.Area is not null && a.For is not null).ToDictionary(a => a.Key, a => state.Many(a.Area!).Where(a.For!).Select(r => r.Get(".id"))),
        });
    }

    /// <summary>In Skripten stehen oft Kennwörter. Die sieht nur, wer am Router ohnehin alles darf.</summary>
    private Dictionary<string, List<Dictionary<string, string>>> Shown(MikroTikState state) => state.Areas.ToDictionary(a => a.Key, a => a.Key is ("scripts" or "schedulers") && !_may(Permissions.MikroTikCommandScripts)
        ? [.. a.Value.Select(r => r.ToDictionary(v => v.Key, v => v.Key is "source" or "on-event" ? Hidden : v.Value))] : a.Value);

    /// <summary>Einen Bereich oder alles live lesen.</summary>
    public async Task<IActionResult> OnPostReadAsync(Guid id, string? area, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewMikrotik, ct, false) is { } denied) return denied;
        var error = area is { Length: > 0 } ? await changes.RereadAsync(db, Device, area, ct) : await monitor.RefreshAsync(Device, ct);
        return new JsonResult(new { ok = error is null, message = error });
    }

    public async Task<IActionResult> OnPostEditAsync(Guid id, [FromBody] RosEdit edit, CancellationToken ct)
    {
        if (edit is not { Area: not null, Verb: not null }) return BadRequest();
        var area = RosCatalog.Find(edit.Area);
        if (await AuthorizeAsync(id, area is null ? Permissions.MikroTikManageNetwork : RosRights.Of(area), ct) is { } denied) return denied;
        return await LogAsync("netdevice.mikrotik", await changes.EditAsync(db, Device, edit, Who, ct));
    }

    public sealed record FormInput(string Key, Dictionary<string, string> Values);
    public async Task<IActionResult> OnPostFormAsync(Guid id, [FromBody] FormInput input, CancellationToken ct)
    {
        if (input is not { Key: not null, Values: not null }) return BadRequest();
        if (await AuthorizeAsync(id, RosRights.OfForm(input.Key), ct) is { } denied) return denied;
        return await LogAsync("netdevice.mikrotik", await changes.FormAsync(db, Device, input.Key, input.Values, Who, ct));
    }

    public sealed record ActInput(string Key, string? Entry, Dictionary<string, string>? Values);
    public async Task<IActionResult> OnPostActAsync(Guid id, [FromBody] ActInput input, CancellationToken ct)
    {
        if (RosActions.Find(input.Key) is not { } action) return NotFound();
        if (await AuthorizeAsync(id, RosRights.Of(action), ct) is { } denied) return denied;
        return await LogAsync("netdevice.mikrotik.action", await changes.ActAsync(db, Device, action, input.Entry, input.Values ?? [], Who, ct));
    }

    public sealed record ScriptInput(string Script, bool Guard);
    public async Task<IActionResult> OnPostScriptAsync(Guid id, [FromBody] ScriptInput input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.MikroTikCommandRun, ct) is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(input.Script) || input.Script.Length > RosPlans.MaxValue) return Answer(ChangeResult.No("Bitte gib die Befehle ein, höchstens 60.000 Zeichen."));
        var lines = input.Script.Split('\n').Count(l => l.Trim() is { Length: > 0 } t && t[0] != '#');
        // Der Text selbst kommt nicht ins Protokoll, darin können Kennwörter stehen.
        return await LogAsync("netdevice.mikrotik.script", await changes.ScriptAsync(db, Device, input.Script, $"Eigene Befehle ({lines} {(lines == 1 ? "Zeile" : "Zeilen")})", input.Guard, Who, ct));
    }

    public async Task<IActionResult> OnPostVouchersAsync(Guid id, [FromBody] RosChanges.VoucherInput input, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.MikroTikManageWifi, ct) is { } denied) return denied;
        return await LogAsync("netdevice.mikrotik", await changes.VouchersAsync(db, Device, input, Who, ct));
    }

    /// <summary>„Der Router hat die Änderung zurückgenommen“ gelesen.</summary>
    public async Task<IActionResult> OnPostDismissAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.Any.MikroTikManage, ct) is { } denied) return denied;
        var row = await db.MikroTiks.FirstOrDefaultAsync(m => m.DeviceId == id, ct);
        if (PendingChange.Parse(row?.PendingJson) is { State: PendingChange.Undone }) { row!.PendingJson = null; await db.SaveChangesAsync(ct); }
        return new JsonResult(new { ok = true });
    }

    private async Task<IActionResult> LogAsync(string action, ChangeResult r)
    {
        if (r.What is not null) await audit.WriteAsync(action, Device, r.What, CancellationToken.None, r.Error);
        return Answer(r);
    }

    // ---- Sicherungen ----
    public async Task<IActionResult> OnGetBackupsAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupView, ct, false) is { } denied) return denied;
        return new JsonResult(await db.MikroTikBackups.AsNoTracking().Where(b => b.DeviceId == id).OrderByDescending(b => b.AtUtc).Select(b => new { b.Id, at = b.AtUtc, b.Reason, by = b.CreatedBy, b.Version, b.Size, full = b.Binary != null }).ToListAsync(ct));
    }

    public async Task<IActionResult> OnPostBackupAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupCreate, ct) is { } denied) return denied;
        var (_, added, error) = await backups.TakeAsync(db, Device, "Von Hand", Who, true, ct);
        await audit.WriteAsync("netdevice.mikrotik.backup", Device, "", CancellationToken.None, error);
        return new JsonResult(new { ok = error is null, message = error ?? (added ? "Gesichert." : "Seit der letzten Sicherung hat sich nichts geändert.") });
    }

    public async Task<IActionResult> OnPostBackupAutoAsync(Guid id, bool on, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupAutomatic, ct) is { } denied) return denied;
        await db.MikroTiks.Where(m => m.DeviceId == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.BackupOff, !on), ct);
        await audit.WriteAsync("netdevice.mikrotik.backup", Device, on ? "Tägliche Sicherung eingeschaltet" : "Tägliche Sicherung ausgeschaltet", ct);
        return new JsonResult(new { ok = true, message = "Gespeichert." });
    }

    private Task<MikroTikBackupEntity?> BackupAsync(Guid id, Guid? backup, CancellationToken ct) => db.MikroTikBackups.AsNoTracking().FirstOrDefaultAsync(b => b.DeviceId == id && b.Id == backup, ct);
    private string Named(MikroTikBackupEntity row) => $"Stand vom {row.AtUtc.ToLocalTime():dd.MM.yyyy, HH:mm}";

    /// <summary>Unterschiede zum Stand davor oder zu einem gewählten.</summary>
    public async Task<IActionResult> OnPostCompareAsync(Guid id, Guid backup, Guid? with, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupDownload, ct, false) is { } denied) return denied;
        var row = await BackupAsync(id, backup, ct);
        if (row is null) return NotFound();
        var other = with is not null ? await BackupAsync(id, with, ct) : await db.MikroTikBackups.AsNoTracking().Where(b => b.DeviceId == id && b.AtUtc < row.AtUtc).OrderByDescending(b => b.AtUtc).FirstOrDefaultAsync(ct);
        if (backups.Text(row) is not { } now || other is not null && backups.Text(other) is null) return new JsonResult(new { ok = false, message = "Diese Sicherung ist nicht mehr lesbar." });
        if (other is { } o && o.AtUtc > row.AtUtc) (row, other, now) = (o, row, backups.Text(o)!);
        await audit.WriteAsync("netdevice.mikrotik.download", Device, Named(row) + " angesehen", ct);
        return new JsonResult(new { ok = true, at = row.AtUtc, against = other?.AtUtc, lines = RosDiff.Of(other is null ? null : backups.Text(other), now).Select(l => new { kind = l.Kind, text = l.Text }) });
    }

    /// <param name="full">Die vollständige Datei für den Router, sonst die lesbaren Befehle.</param>
    public async Task<IActionResult> OnPostBackupFileAsync(Guid id, Guid backup, bool full, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupDownload, ct, false) is { } denied) return denied;
        if (await BackupAsync(id, backup, ct) is not { } row) return NotFound();
        var content = full ? backups.Full(row) : backups.Text(row) is { } text ? System.Text.Encoding.UTF8.GetBytes(text) : null;
        await audit.WriteAsync("netdevice.mikrotik.download", Device, Named(row) + " heruntergeladen", ct, content is null ? "Nicht mehr lesbar" : null);
        if (content is null) return Content("Diese Sicherung ist nicht mehr lesbar.");
        Response.Headers.CacheControl = "no-store";
        var name = string.Concat(Device.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-'));
        return File(content, "application/octet-stream", $"{name}-{row.AtUtc.ToLocalTime():yyyy-MM-dd-HHmm}.{(full ? "backup" : "rsc")}");
    }

    public async Task<IActionResult> OnPostRestoreAsync(Guid id, Guid backup, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupRestore, ct) is { } denied) return denied;
        if (!CanManage) return Forbid();
        if (await BackupAsync(id, backup, ct) is not { Binary: not null } row) return NotFound();
        var (_, _, before) = await backups.TakeAsync(db, Device, "Vor: Sicherung zurückgespielt", Who, true, ct);
        var error = before is not null ? $"Nichts geändert, denn die Sicherung vorher ging nicht: {before}" : await backups.RestoreAsync(Device, row, Who, CancellationToken.None);
        await audit.WriteAsync("netdevice.mikrotik.restore", Device, Named(row), CancellationToken.None, error);
        return new JsonResult(new { ok = error is null, message = error ?? "Der Router lädt die Sicherung und startet neu. Das dauert ein bis zwei Minuten." });
    }

    public async Task<IActionResult> OnPostBackupDeleteAsync(Guid id, Guid backup, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ConfigBackupDelete, ct, false) is { } denied) return denied;
        if (await BackupAsync(id, backup, ct) is not { } row) return new JsonResult(new { ok = true });
        await db.MikroTikBackups.Where(b => b.Id == backup).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("netdevice.mikrotik.forget", Device, Named(row), ct);
        return new JsonResult(new { ok = true });
    }

    // ---- Verkehr ----
    public async Task<IActionResult> OnGetFlowAsync(Guid id, int hours, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewMikrotik, ct, false) is { } denied) return denied;
        return new JsonResult(await flows.SummaryAsync(db, Device, Math.Clamp(hours, 1, 168), ct));
    }

    public async Task<IActionResult> OnPostFlowAsync(Guid id, bool on, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.MikroTikManageNetwork, ct) is { } denied) return denied;
        return await LogAsync("netdevice.mikrotik", await flows.SwitchAsync(db, Device, on, Who, ct));
    }
}
