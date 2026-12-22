using Bastion.Server.Agents;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Menü „VPN“: SSH, RDP, VPN zum Gerät und ins Agent-Netzwerk (ab 0.49.0).</summary>
public sealed partial class DetailsModel
{
    public bool CanVpnDevice { get; private set; }
    public bool CanVpnNetwork { get; private set; }

    /// <summary>Stellt ein Ticket aus. Der Link damit öffnet auf dem PC den Agent oder „Bastion Connect“, je nachdem, was dort ist. Kennt der Browser den Agent schon, bekommt der es mit <paramref name="via"/> direkt.</summary>
    public async Task<IActionResult> OnPostConnectAsync(Guid id, string? mode, string? user, int? port, Guid? via, CancellationToken ct)
    {
        if (!ConnectModes.IsValid(mode)) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, ConnectModes.Permission(mode!), track: false, ct);
        if (agent is null) return denied!;
        var target = port ?? ConnectModes.DefaultPort(mode!);
        user = user?.Trim();
        var error = target is < 1 or > 65535 ? "Bitte einen Port von 1 bis 65535 angeben."
            : mode == ConnectModes.Ssh && (string.IsNullOrEmpty(user) || !ConnectSession.IsValidUser(user)) ? "Bitte einen gültigen Benutzernamen angeben."
            : !tracker.IsConnected(id) ? "Das Gerät ist offline."
            : !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ConnectMinVersion)
                ? $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.ConnectMinVersion}, installiert ist {agent.AgentVersion}." : null;
        if (error is not null || userAccess.UserId is not { } uid) return new JsonResult(new { ok = false, message = error ?? "Bitte neu anmelden." });

        if (via is { } computer)
        {
            var own = await db.UserComputers.AsNoTracking().Where(c => c.UserId == uid && c.AgentId == computer).Select(c => c.Agent.Hostname).FirstOrDefaultAsync(ct);
            if (own is null) return new JsonResult(new { ok = false, choose = true, message = "Dieser PC ist nicht mehr verknüpft." });
            if (computer == id) return new JsonResult(new { ok = false, message = "Das ist der PC, an dem du gerade sitzt." });
            if (!tracker.IsConnected(computer)) return new JsonResult(new { ok = false, choose = true, message = $"Der Agent auf {own} ist offline." });
        }

        var store = HttpContext.RequestServices.GetRequiredService<ConnectStore>();
        var session = store.Create(mode!, target, mode == ConnectModes.Ssh ? user : null, id, agent.Site?.CustomerId, agent.Hostname, uid, CurrentUser);
        if (via is { } pc)
        {
            HttpContext.RequestServices.GetRequiredService<ConnectLauncher>().Start(session, pc);
            return new JsonResult(new { ok = true, id = session.Id });
        }
        var server = Uri.EscapeDataString(ConnectEndpoints.ServerUrl(HttpContext, options.Value));
        return new JsonResult(new { ok = true, id = session.Id, url = $"bastion-connect://open?server={server}&mode={mode}&ticket={session.Ticket}" });
    }
}
