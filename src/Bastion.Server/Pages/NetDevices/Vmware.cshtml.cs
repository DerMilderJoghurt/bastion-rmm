using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Server.Agents;
using Bastion.Server.Languages;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.Vmware;
using Bastion.Server.Queue;
using Bastion.Server.Remote;
using Bastion.Server.ServerRoles.Services;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.NetDevices;

/// <summary>Ein ESXi-Host oder vCenter von innen (ab 0.105.0): VMs, Snapshots, Datenspeicher, Hardware und Alarme. Was es gibt, steht in <see cref="ServerServices.Vmware"/>.</summary>
public sealed class VmwareModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, VmwareService vmware, VmwareReports reports, RemoteGate gate, AuditLog audit) : PageModel
{
    public static ServerService Service => ServerServices.Vmware;
    public NetworkDeviceEntity Device { get; private set; } = new();
    public NetworkDeviceLink Link { get; private set; } = null!;
    public bool Online { get; private set; }
    public bool CanEdit { get; private set; }
    public bool CanChecks { get; private set; }
    public bool CanEditChecks { get; private set; }
    public string Definition { get; private set; } = "{}";
    public string Summary { get; private set; } = "";
    /// <summary>Anderes Zertifikat, das noch niemand angenommen hat.</summary>
    public bool Certificate { get; private set; }

    private async Task<IActionResult?> AuthorizeAsync(Guid id, string permission, CancellationToken ct)
    {
        var device = await NetworkDeviceLink.WithDetails(db.NetworkDevices.AsNoTracking()).FirstOrDefaultAsync(d => d.Id == id, ct);
        var access = await userAccess.GetAsync(ct);
        if (device is null || !access.Has(Permissions.DevicesViewNetdevices, device.CustomerId)) return NotFound();
        ViewData[RightsView.Customer] = device.CustomerId;
        if (!access.Has(ServiceRights.View(Service.Key), device.CustomerId) || !access.Has(permission, device.CustomerId)) return Forbid();
        (Device, Online) = (device, vmware.Reachable(device));
        (CanEdit, CanChecks, CanEditChecks) = (access.Has(Permissions.DevicesEditNettrust, device.CustomerId), access.Has(Permissions.ChecksView, device.CustomerId), access.Has(Permissions.ChecksEditChange, device.CustomerId));
        return null;
    }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.DevicesViewNetdevices, ct) is { } denied) return denied;
        if (!Device.Vmware) return Redirect($"/network-devices/{id}");
        var access = await userAccess.GetAsync(ct);
        Link = NetworkDeviceLink.For(Device, access, tracker, (await gate.NetworkLocksAsync([Device], ct))[id]);
        Definition = ServiceDefs.Json(Service, op => access.Has(ServiceRights.For(Service, op), Device.CustomerId));
        Certificate = HttpContext.RequestServices.GetRequiredService<VimClient>().Offered(id) is not null;
        if (await VmwareService.LoadAsync(db, id, ct) is (var state, _))
            Summary = string.Join(" · ", new[] { InsightBuilder.Text(state.Facts, "model"), $"{InsightBuilder.Text(state.Facts, "product")} {InsightBuilder.Text(state.Facts, "version")}".Trim() }.Where(t => t.Length > 0));
        return Page();
    }

    /// <summary>Gespeicherter Stand oder mit refresh=1 live. Die Live-Antwort ersetzt den gespeicherten.</summary>
    public async Task<IActionResult> OnGetServerServiceAsync(Guid id, bool refresh, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, ServiceRights.View(Service.Key), ct) is { } denied) return denied;
        if (refresh)
        {
            if (!Online) return Answer(false, Away);
            if (await vmware.RefreshAsync(db, Device, ct) is { } problem) return Answer(false, problem);
        }
        return await vmware.ViewAsync(db, Device, refresh, ct) is (var node, _) ? Answer(true, null, node) : Answer(false, Device.Problem ?? "Noch nichts gelesen. Frag das Gerät live ab.");
    }

    /// <summary>Aktion an VMs, Snapshots, Hosts oder Alarmen. Angaben stehen einzeln im Formular oder zusammen als JSON in <paramref name="values"/>.</summary>
    /// <param name="rows">Kennungen der Zeilen, je Zeile eine.</param>
    public async Task<IActionResult> OnPostServerServiceAsync(Guid id, string op, string? rows, string? values, CancellationToken ct)
    {
        if (Service.Op(op) is not { } action || action is { Inner: true, Query: false } || values is { Length: > SystemOps.MaxData }) return NotFound();
        if (await AuthorizeAsync(id, ServiceRights.For(Service, action), ct) is { } denied) return denied;
        if (!ServiceRules.TryRead(null, values, out _, out var given)) return Answer(false, "Die Angaben sind unlesbar.");
        if (Request.HasFormContentType) foreach (var f in action.Fields) if (Request.Form.TryGetValue(f.Key, out var one)) given[f.Key] = one.ToString();
        var ids = (rows ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.TrimEnd('\r')).Distinct().ToList();
        if (ServiceRules.Check(action, ids, given, out var clean) is { } wrong) return Answer(false, wrong);
        if (await VmwareService.LoadAsync(db, id, ct) is not (var state, _)) return Answer(false, "Der Host wurde noch nicht gelesen. Frag ihn zuerst live ab.");
        await vmware.JoinAsync(db, Device, state, ct);
        if (ServiceOrders.Refuse(action, ids, state) is { } refused) return Answer(false, refused);
        // Ohne vCenter führt nur Bastion die Alarme, dafür muss niemand erreichbar sein.
        var own = action.Key == "alarm.ack" && state.Facts.GetValueOrDefault("vcenter") is not true && state.Facts.GetValueOrDefault("center") is null;
        if (!Online && !own) return Answer(false, Away);
        var user = User.Identity?.Name ?? "Bastion";
        var result = await vmware.RunAsync(db, Device, action, ids, clean, state, user, ct);
        await audit.WriteAsync(ServiceOrders.Audit(Service, action), Device, ServiceOrders.Describe(Service, action, ids, clean, state), CancellationToken.None, result.Ok ? null : result.Message);
        var answer = Node(result.Ok, result.Message, (await vmware.ViewAsync(db, Device, true, ct))?.Node);
        if (result.Failed is { } failed) answer["failed"] = ServiceStore.ToNode(failed.ToDictionary(f => f.Key, f => Texts.Say(f.Value)));
        return Content(answer.ToJsonString(), "application/json; charset=utf-8");
    }

    private async Task<NetworkDeviceEntity?> CenterAsync(CancellationToken ct)
        => await VmwareService.LoadAsync(db, Device.Id, ct) is (var state, _) && await VmwareService.ManagerAsync(db, Device, state, ct) is (var center, _) ? center : null;

    /// <summary>„In Bastion melden …“: wie es gerade eingestellt ist.</summary>
    public async Task<IActionResult> OnGetReportAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksView, ct) is { } denied) return denied;
        var center = await CenterAsync(ct);
        var s = await reports.ReadAsync(db, Device, center, ct);
        return new JsonResult(new { ok = true, on = s.On, level = s.Level, minutes = s.Minutes, skip = s.Skip, all = s.All, center = center?.Name });
    }

    /// <param name="level">„red“ oder „both“.</param>
    /// <param name="all">Für alles unter dem vCenter statt nur für diesen Host.</param>
    public async Task<IActionResult> OnPostReportAsync(Guid id, bool on, string? level, int? minutes, bool skip, bool all, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.ChecksEditChange, ct) is { } denied) return denied;
        if (level is not (null or "red" or "both") || minutes is < 0 or > 1440) return BadRequest();
        var problem = await reports.SaveAsync(db, Device, await CenterAsync(ct), new(on, level ?? "red", minutes ?? 5, skip, all), User.Identity?.Name ?? "Bastion", ct);
        return new JsonResult(new { ok = problem is null, message = problem ?? (on ? "Gespeichert. Die Alarme stehen jetzt auch unter „Alarme“." : "Gespeichert. Bastion meldet diese Alarme nicht.") });
    }

    /// <summary>Wer den Host abfragt und warum das gerade nicht geht.</summary>
    public string Away => Device.Monitor is { } m ? $"Dafür muss „{m.Hostname}“ online sein, darüber fragt Bastion dieses Gerät ab." : "Es ist kein Gerät ausgewählt, das dieses hier überwacht.";

    private JsonObject Node(bool ok, string? message, JsonObject? state) => new() { ["ok"] = ok, ["message"] = Texts.Say(message), ["online"] = Online, ["state"] = state };
    private ContentResult Answer(bool ok, string? message, JsonObject? state = null) => Content(Node(ok, message, state).ToJsonString(), "application/json; charset=utf-8");
}
