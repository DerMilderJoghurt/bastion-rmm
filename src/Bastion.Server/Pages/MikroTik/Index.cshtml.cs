using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.MikroTik;

/// <summary>Alle MikroTik-Router auf einen Blick (ab 0.83.0): Updates in Wellen, Vorlagen, Funk und neue Geräte.</summary>
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, RosRuns runs, RosBackups backups, RosAdopt adopt, NetworkDeviceService service, AuditLog audit, TimeProvider time) : PageModel
{
    public bool CanManage { get; private set; }
    public bool CanCommand { get; private set; }
    public bool CanBackup { get; private set; }
    public bool CanAdopt { get; private set; }
    /// <summary>Für „Einrichten“: Kunden mit Standorten und überwachenden Geräten.</summary>
    public IReadOnlyList<NetworkDeviceService.CustomerOption> Customers { get; private set; } = [];

    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    private string Who => User.Identity?.Name ?? "Bastion";
    private const int MaxName = 100, MaxScript = 60_000;

    private async Task<EffectiveAccess?> AccessAsync(string permission, CancellationToken ct) => await userAccess.GetAsync(ct) is var a && a.HasAny(permission) ? a : null;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (await AccessAsync(Permissions.DevicesView, ct) is not { } access) return Forbid();
        (CanManage, CanCommand, CanBackup) = (access.HasAny(Permissions.MikroTikManage), access.HasAny(Permissions.MikroTikCommand), access.HasAny(Permissions.ConfigBackup));
        CanAdopt = CanCommand && access.HasAny(Permissions.DevicesEdit);
        if (CanAdopt) Customers = await service.OptionsAsync(access, ct);
        return Page();
    }

    private static readonly HashSet<string> Plain = ["telnet", "ftp", "www", "api"];

    public async Task<IActionResult> OnGetDataAsync(CancellationToken ct)
    {
        if (await AccessAsync(Permissions.DevicesView, ct) is not { } access) return Forbid();
        var rows = await db.MikroTiks.AsNoTracking().Where(m => m.DataJson != null && NetworkDeviceService.Filter(db.NetworkDevices, access, Permissions.DevicesView).Any(d => d.Id == m.DeviceId))
            .Select(m => new { m.DeviceId, m.DataJson, m.AtUtc, m.BackupCheckedUtc, m.BackupProblem, m.BackupOff, m.PendingJson, m.Device!.Name, m.Device.Host, m.Device.CustomerId, Customer = m.Device.Customer!.Name, Site = m.Device.Site!.Name, m.Device.MonitorId, m.Device.SiteId, Snap = m.Device.Online }).ToListAsync(ct);
        var all = rows.Select(r => (Row: r, State: MikroTikState.Parse(r.DataJson))).Where(r => r.State is not null).Select(r => (r.Row, State: r.State!)).OrderBy(r => r.Row.Name, StringComparer.OrdinalIgnoreCase).ToList();
        // Router, die schon in Bastion stehen, sind keine neuen Geräte.
        var known = all.SelectMany(r => r.State.Many("interfaces").Select(i => i.Get("mac-address"))).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hosts = await db.NetworkDevices.AsNoTracking().Select(d => new { d.Host, d.CustomerId }).ToListAsync(ct);
        return new JsonResult(new
        {
            routers = all.Select(r => new
            {
                id = r.Row.DeviceId, name = r.Row.Name, host = r.Row.Host, customer = r.Row.Customer, site = r.Row.Site, board = r.State.Board, version = r.State.Version?.Split(' ')[0], channel = r.State.One("update").Get("channel"), latest = r.State.Latest, outdated = r.State.Outdated, firmware = r.State.FirmwareBehind,
                online = r.Row.MonitorId is { } agent && tracker.IsConnected(agent) && r.Row.Snap != false, cpu = r.State.One("resource").Get("cpu-load"), uptime = r.State.One("resource").Get("uptime"), at = r.Row.AtUtc,
                backup = r.Row.BackupCheckedUtc, backupProblem = r.Row.BackupProblem, backupOff = r.Row.BackupOff, pending = PendingChange.Parse(r.Row.PendingJson)?.State,
                open = r.State.Many("services").Where(s => Plain.Contains(s.Get("name") ?? "") && s.Get("disabled") is not ("true" or "yes") && s.Get("dynamic") is not ("true" or "yes") && s.Get("address") is null).Select(s => s.Get("name")),
                manage = access.Has(Permissions.MikroTikManage, r.Row.CustomerId), command = access.Has(Permissions.MikroTikCommand, r.Row.CustomerId), save = access.Has(Permissions.ConfigBackup, r.Row.CustomerId),
            }),
            radios = all.SelectMany(r => r.State.Many("wifi").Concat(r.State.Many("wireless")).Select(w =>
            {
                var name = w.Get("name");
                var now = r.State.Many("wifi-monitor").Concat(r.State.Many("wireless-monitor")).FirstOrDefault(m => m.Get("name") == name) ?? [];
                return new
                {
                    id = r.Row.DeviceId, router = r.Row.Name, customer = r.Row.Customer, site = r.Row.SiteId, name, ssid = w.Get("configuration.ssid") ?? w.Get("ssid"), channel = now.Get("channel") ?? w.Get("channel.frequency") ?? w.Get("frequency"), width = w.Get("channel.width") ?? w.Get("channel-width"),
                    power = now.Get("tx-power") ?? w.Get("tx-power"), noise = now.Get("noise-floor"), off = w.Get("disabled") is "true" or "yes", clients = r.State.Many("wifi-clients").Concat(r.State.Many("wireless-clients")).Count(c => c.Get("interface") == name),
                };
            })),
            clients = all.SelectMany(r => r.State.Many("wifi-clients").Concat(r.State.Many("wireless-clients")).Select(c =>
            {
                var mac = c.Get("mac-address");
                var lease = r.State.Many("leases").FirstOrDefault(l => string.Equals(l.Get("mac-address"), mac, StringComparison.OrdinalIgnoreCase));
                return new { id = r.Row.DeviceId, router = r.Row.Name, customer = r.Row.Customer, radio = c.Get("interface"), mac, name = lease?.Get("host-name"), ip = lease?.Get("address") ?? c.Get("last-ip"), signal = (c.Get("signal") ?? c.Get("signal-strength"))?.Split('@')[0], down = c.Get("tx-rate"), up = c.Get("rx-rate"), since = c.Get("uptime") };
            })),
            found = all.SelectMany(r => r.State.Many("neighbors").Where(n => n.Get("platform") == "MikroTik" && n.Get("mac-address") is { } mac && !known.Contains(mac) && !hosts.Any(h => h.CustomerId == r.Row.CustomerId && h.Host == n.Get("address")))
                .Select(n => new { mac = n.Get("mac-address"), name = n.Get("identity"), address = n.Get("address"), board = n.Get("board"), version = n.Get("version")?.Split(' ')[0], over = r.Row.Name, id = r.Row.DeviceId, port = n.Get("interface"), customerId = r.Row.CustomerId, customer = r.Row.Customer, siteId = r.Row.SiteId, monitorId = r.Row.MonitorId })).DistinctBy(n => n.mac),
            templates = await db.MikroTikTemplates.AsNoTracking().OrderBy(t => t.Name).Select(t => new { t.Id, t.Name, t.Description, t.Script, t.UpdatedUtc, t.UpdatedBy }).ToListAsync(ct) is var list && access.HasAny(Permissions.MikroTikCommand) ? list.Select(t => new { id = t.Id, name = t.Name, description = t.Description, script = t.Script, at = t.UpdatedUtc, by = t.UpdatedBy, asked = RosRuns.Asked(t.Script) }) : [],
            samples = access.HasAny(Permissions.MikroTikCommand) ? RosSamples.All.Select(s => new { name = s.Name, description = s.Description, script = s.Script }) : [],
            holders = RosRuns.KnownHolders,
            runs = await RunsAsync(access, all.Select(r => r.Row.DeviceId).ToHashSet(), ct),
        });
    }

    /// <summary>Aufträge, von denen der Benutzer mindestens einen Router sehen darf. Die anderen darin zählen nur mit.</summary>
    private async Task<IEnumerable<object>> RunsAsync(EffectiveAccess access, HashSet<Guid> visible, CancellationToken ct)
        => (await db.MikroTikRuns.AsNoTracking().OrderByDescending(r => r.CreatedUtc).Take(100).ToListAsync(ct)).Select(r => (Run: r, Plan: RunPlan.Parse(r.PlanJson))).Where(r => r.Plan is not null && (access.IsFullAccess || r.Plan.Items.Any(i => visible.Contains(i.Id)))).Select(r => (object)new
        {
            id = r.Run.Id, title = r.Run.Title, kind = r.Run.Kind, state = r.Run.State, at = r.Run.CreatedUtc, by = r.Run.CreatedBy, start = r.Run.StartUtc, ended = r.Run.EndedUtc, next = r.Plan!.NextUtc, pause = r.Plan.PauseMinutes, waves = r.Plan.Items.Max(i => i.Wave),
            items = r.Plan.Items.Where(i => visible.Contains(i.Id)).Select(i => new { id = i.Id, name = i.Name, wave = i.Wave, state = i.State, message = i.Message, from = i.From, to = i.To, at = i.AtUtc, output = access.HasAny(Permissions.MikroTikCommand) ? i.Output : null }), hidden = r.Plan.Items.Count(i => !visible.Contains(i.Id)),
        });

    public sealed record TemplateInput(Guid? Id, string? Name, string? Description, string? Script);
    public async Task<IActionResult> OnPostTemplateAsync([FromBody] TemplateInput input, CancellationToken ct)
    {
        if (await AccessAsync(Permissions.MikroTikCommand, ct) is null) return Forbid();
        var (name, script) = (Validation.Clean(input.Name, MaxName), (input.Script ?? "").Replace("\0", "").Replace("\r", "").Trim());
        if (name.Length == 0) return Answer(false, "Bitte einen Namen angeben.");
        if (script.Length is 0 or > MaxScript) return Answer(false, "Bitte gib die Befehle ein, höchstens 60.000 Zeichen.");
        if (await db.MikroTikTemplates.AnyAsync(t => t.Id != input.Id && t.Name.ToLower() == name.ToLower(), ct)) return Answer(false, "Eine Vorlage mit diesem Namen gibt es schon.");
        var row = input.Id is { } id ? await db.MikroTikTemplates.FirstOrDefaultAsync(t => t.Id == id, ct) : null;
        if (input.Id is not null && row is null) return Answer(false, "Die Vorlage gibt es nicht mehr.");
        if (row is null) db.MikroTikTemplates.Add(row = new() { Id = Guid.CreateVersion7() });
        (row.Name, row.Description, row.Script, row.UpdatedUtc, row.UpdatedBy) = (name, Validation.Clean(input.Description, 500), script, time.GetUtcNow(), Who);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("mikrotik.template", null, $"„{name}“ gespeichert", ct);
        return Answer(true, "Gespeichert.");
    }

    public async Task<IActionResult> OnPostTemplateDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await AccessAsync(Permissions.MikroTikCommand, ct) is null) return Forbid();
        if (await db.MikroTikTemplates.FirstOrDefaultAsync(t => t.Id == id, ct) is not { } row) return Answer(false, "Die Vorlage gibt es nicht mehr.");
        db.MikroTikTemplates.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("mikrotik.template", null, $"„{row.Name}“ gelöscht", ct);
        return Answer(true, $"„{row.Name}“ gelöscht.");
    }

    public sealed record RunInput(string? Kind, Guid[]? Ids, Guid? Template, Dictionary<string, string>? Values, int First, int Pause, bool Stop, bool Guard, bool Firmware, DateTimeOffset? Start);
    public async Task<IActionResult> OnPostRunAsync([FromBody] RunInput input, CancellationToken ct)
    {
        var update = input.Kind == RosRuns.Update;
        var permission = update ? Permissions.MikroTikManage : Permissions.MikroTikCommand;
        if (input.Kind is not (RosRuns.Update or RosRuns.Script) || await AccessAsync(permission, ct) is not { } access) return Forbid();
        var ids = (input.Ids ?? []).Distinct().ToList();
        var devices = await NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access, permission).Where(d => ids.Contains(d.Id) && db.MikroTiks.Any(m => m.DeviceId == d.Id)).ToListAsync(ct);
        if (devices.Count != ids.Count) return Answer(false, "Für einige der gewählten Router fehlt dir das Recht.");
        var template = update ? null : await db.MikroTikTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == input.Template, ct);
        if (!update && template is null) return Answer(false, "Die Vorlage gibt es nicht mehr.");
        // In der Reihenfolge, in der sie gewählt sind: Der erste probiert es aus.
        devices = [.. devices.OrderBy(d => ids.IndexOf(d.Id))];
        var start = input.Start is { } at && at > time.GetUtcNow() ? at.ToUniversalTime() : (DateTimeOffset?)null;
        var plan = new RunPlan([], template?.Script, Guard: input.Guard, PauseMinutes: Math.Clamp(input.Pause, 0, 7 * 1440), StopOnError: input.Stop, Firmware: update && input.Firmware);
        var (run, problem) = await runs.CreateAsync(db, input.Kind, template?.Name ?? "RouterOS aktualisieren", devices, plan, input.Values, Math.Clamp(input.First, 1, 500), start, Who, ct);
        if (run is null) return Answer(false, problem!);
        foreach (var d in devices) await audit.WriteAsync(update ? "netdevice.mikrotik.action" : "netdevice.mikrotik.script", d, $"Auftrag „{run.Title}“ für {devices.Count} Router erstellt", ct);
        return Answer(true, start is null ? "Der Auftrag läuft." : "Der Auftrag ist geplant.");
    }

    public async Task<IActionResult> OnPostSwitchAsync(Guid id, string? state, CancellationToken ct)
    {
        if (state is not ("running" or "paused" or "stopped") || await MayRunAsync(id, ct) is not { } run) return Forbid();
        if (!await runs.SwitchAsync(db, id, state, ct)) return Answer(false, "Dieser Auftrag ist schon beendet.");
        await audit.WriteAsync("mikrotik.run", null, $"„{run.Title}“ {(state == "running" ? "fortgesetzt" : state == "paused" ? "angehalten" : "beendet")}", ct);
        return Answer(true, state == "running" ? "Der Auftrag läuft weiter." : state == "paused" ? "Der Auftrag ist angehalten." : "Der Auftrag ist beendet.");
    }

    public async Task<IActionResult> OnPostRunDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await MayRunAsync(id, ct) is not { } run) return Forbid();
        if (run.EndedUtc is null) return Answer(false, "Beende den Auftrag zuerst.");
        await db.MikroTikRuns.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        return Answer(true, "Gelöscht.");
    }

    /// <summary>Einen Auftrag steuern darf, wer das Recht an allen Routern darin hat.</summary>
    private async Task<MikroTikRunEntity?> MayRunAsync(Guid id, CancellationToken ct)
    {
        var run = await db.MikroTikRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || RunPlan.Parse(run.PlanJson) is not { } plan) return null;
        var permission = run.Kind == RosRuns.Update ? Permissions.MikroTikManage : Permissions.MikroTikCommand;
        if (await AccessAsync(permission, ct) is not { } access) return null;
        var ids = plan.Items.Select(i => i.Id).ToList();
        var customers = await db.NetworkDevices.Where(d => ids.Contains(d.Id)).Select(d => d.CustomerId).Distinct().ToListAsync(ct);
        return customers.All(c => access.Has(permission, c)) ? run : null;
    }

    public async Task<IActionResult> OnPostBackupAsync(Guid id, CancellationToken ct)
    {
        if (await AccessAsync(Permissions.ConfigBackup, ct) is not { } access || await NetworkDeviceService.Filter(db.NetworkDevices, access, Permissions.ConfigBackup).FirstOrDefaultAsync(d => d.Id == id, ct) is not { } device) return Forbid();
        var (_, fresh, error) = await backups.TakeAsync(db, device, "Von Hand", Who, true, ct);
        await audit.WriteAsync("netdevice.mikrotik.backup", device, "", ct, error);
        return error is not null ? Answer(false, error) : Answer(true, fresh ? "Gesichert." : "Seit der letzten Sicherung hat sich nichts geändert.");
    }

    /// <summary>Befehle für einen eigenen Benutzer, zum Einfügen am Router.</summary>
    public async Task<IActionResult> OnPostCommandsAsync(bool manage, bool harden, CancellationToken ct)
    {
        if (await AccessAsync(Permissions.DevicesEdit, ct) is null) return Forbid();
        var password = RosAdopt.NewPassword();
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new { ok = true, user = RosAdopt.Account, password, text = "{\n" + RosAdopt.Commands(password, manage, harden) + "\n}" });
    }

    public async Task<IActionResult> OnPostAdoptAsync([FromBody] AdoptInput input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesEdit, input.Customer) || !access.Has(Permissions.MikroTikCommand, input.Customer)) return Forbid();
        var (device, problem) = await adopt.RunAsync(input, access, Who, ct);
        if (device is null)
        {
            await audit.WriteAsync("mikrotik.adopt", new AuditTarget("network", input.Name) { CustomerId = input.Customer, SiteId = input.Site }, input.Host, CancellationToken.None, problem);
            return Answer(false, problem!);
        }
        await audit.WriteAsync("mikrotik.adopt", device, device.Host, CancellationToken.None);
        return Answer(true, $"„{device.Name}“ ist eingerichtet.", new { href = $"/network-devices/{device.Id}/mikrotik" });
    }
}
