using Bastion.Server.Agents;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

// Warteschlange der Installationen am Gerät (ab 0.80.0), auf jedem Reiter gleich.
public sealed partial class DetailsModel
{
    /// <summary>Stand der Warteschlange. Ohne Ausgaben aus dem Speicher, mit Ausgaben live vom Gerät.</summary>
    public async Task<IActionResult> OnGetInstallsAsync(Guid id, bool output, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesView, track: false, ct);
        if (agent is null) return denied!;
        var access = await userAccess.GetAsync(ct);
        var customer = agent.Site?.CustomerId;
        if (!access.Has(Permissions.SoftwareView, customer) && !access.Has(Permissions.Any.SoftwareInstall, customer) && !access.Has(Permissions.UpdatesView, customer)) return Forbid();
        var jobs = installs.Of(id);
        if (output && jobs.Count > 0 && tracker.IsConnected(id))
        {
            var live = await actions.RunAsync(id, AgentActions.Updates, new Dictionary<string, string> { ["apps"] = "1", ["jobs"] = "1" }, CurrentUser, ct);
            if (live.Ok && !string.IsNullOrEmpty(live.Output) && System.Text.Json.JsonSerializer.Deserialize<UpdateStateDto>(live.Output, System.Text.Json.JsonSerializerOptions.Web)?.Installs is { } found) jobs = found;
        }
        return new JsonResult(new { queue = AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.InstallQueueMinVersion), online = tracker.IsConnected(id), jobs });
    }

    /// <summary>Nimmt einen wartenden Eintrag heraus oder einen fertigen aus der Liste. Dafür zählt dasselbe Recht wie zum Einreihen.</summary>
    public async Task<IActionResult> OnPostInstallRemoveAsync(Guid id, string? job, CancellationToken ct)
    {
        if (installs.Of(id).FirstOrDefault(j => j.Id == job) is not { } entry) return new JsonResult(new { ok = false, message = Texts.Say("Der Eintrag läuft schon oder ist nicht mehr da.") });
        var done = entry.Status is "ok" or "failed";
        var (agent, denied) = await AuthorizeAsync(id, done ? Permissions.SoftwareView : PermissionFor(entry), track: false, ct);
        if (agent is null) return denied!;
        var result = await actions.RunAsync(id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = done ? "appdismiss" : "appcancel", ["id"] = entry.Id }, CurrentUser, ct);
        if (!done) await audit.WriteAsync("apps.appcancel", agent, Short(entry.Name), ct, result.Failure());
        return Json(result, null);
    }

    internal static string PermissionFor(InstallJobDto job) => job.Op switch
    {
        "appuninstall" or "uninstall" => Permissions.SoftwareUninstall,
        "install" => Permissions.UpdatesInstallNow,
        "extra" => job.Items?.Any(i => i.StartsWith("takeover:", StringComparison.Ordinal)) == true ? Permissions.SoftwareInstallSource : Permissions.UpdatesInstallNow,
        _ => Permissions.SoftwareInstallNew,
    };
}
