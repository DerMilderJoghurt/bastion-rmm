using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Autostart und geplante Aufgaben in eigenen Fenstern (ab 0.68.8, vorher ein Reiter). Die Daten liefert die Geräteseite, siehe Details.Autostart.cs.</summary>
public sealed class AutostartModel(BastionDbContext db, UserAccess userAccess, AgentActionService actions, AgentConnectionTracker tracker) : DeviceToolPage(db, userAccess, actions)
{
    public bool Tasks { get; private set; }
    public bool CanManage { get; private set; }
    public bool CanEdit { get; private set; }
    public bool Online => tracker.IsConnected(Device.Id);
    /// <summary>Der Agent kann Aufgaben schon anlegen und bearbeiten.</summary>
    public bool Supported => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.TaskEditMinVersion);

    public async Task<IActionResult> OnGetAsync(Guid id, string view, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.Any.AutostartView, ct) is { } denied) return denied;
        Tasks = view == "tasks";
        CanManage = await HasAsync(Permissions.Any.AutostartManage, ct);
        CanEdit = await HasAsync(Permissions.Any.AutostartEdit, ct);
        return Page();
    }
}
