using System.Net;
using System.Net.Sockets;
using Bastion.Server.Agents;
using Bastion.Server.Credentials;
using Bastion.Server.Recent;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Menü „VPN“: SSH, RDP, VPN zum Gerät und ins Agent-Netzwerk (ab 0.49.0).</summary>
public sealed partial class DetailsModel
{
    public bool CanVpnDevice { get; private set; }
    public bool CanVpnNetwork { get; private set; }
    /// <summary>Letzte Wahl des Benutzers, siehe <see cref="RemotePrefs.VpnNames"/>.</summary>
    public bool VpnNames { get; private set; } = true;

    /// <summary>Stellt ein Ticket aus. Der Link damit öffnet auf dem PC den Agent oder „Bastion Connect“, je nachdem, was dort ist. Kennt der Browser den Agent schon, bekommt der es mit <paramref name="via"/> direkt.</summary>
    public async Task<IActionResult> OnPostConnectAsync(Guid id, string? mode, string? user, int? port, string? host, Guid? via, string? nets, Guid? credential, string? given, CancellationToken ct)
    {
        if (!ConnectModes.IsValid(mode)) return BadRequest();
        if (credential is { } saved) return mode == ConnectModes.Rdp ? await WithCredentialAsync(id, saved, given, via, ct) : BadRequest();
        // Ziel aus dem Netzwerkscan. Ob es wirklich im Netz des Geräts liegt, prüft der Agent.
        if (host is not null && (ConnectModes.IsVpn(mode!) || !IPAddress.TryParse(host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != host)) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, host is null ? ConnectModes.Permission(mode!) : Permissions.VpnNetworkTunnel, track: false, ct);
        if (agent is null) return denied!;
        var target = port ?? ConnectModes.DefaultPort(mode!);
        user = user?.Trim();
        var functions = RemoteFunctions.ForConnect(mode!, target, host is not null);
        if ((await Gate.DenyAsync(agent, ct, functions) ?? (host is null ? null : await Gate.DenyTargetAsync(agent, host, ct, functions))) is { } locked) return new JsonResult(new { ok = false, message = locked });
        var needed = host is null ? AgentFeatures.ConnectMinVersion : AgentFeatures.NetScanMinVersion;
        var error = target is < 1 or > 65535 ? "Bitte einen Port von 1 bis 65535 angeben."
            : mode == ConnectModes.Ssh && (string.IsNullOrEmpty(user) || !ConnectSession.IsValidUser(user)) ? "Bitte einen gültigen Benutzernamen angeben."
            : !tracker.IsConnected(id) ? "Das Gerät ist offline."
            : !AgentFeatures.Supports(agent.AgentVersion, needed)
                ? $"Dafür braucht das Gerät mindestens Agent {needed}, installiert ist {agent.AgentVersion}." : null;
        string? scope = null;
        if (error is null && (mode == ConnectModes.Network || host is not null) && ExtraNets.Supported(agent) && await ExtraNets.FindAsync(db, ExtraNets.Device, id, ct) is { } place)
        {
            var known = await ExtraNets.ForAsync(db, place, ct);
            if (host is null && SmallAgents.PicksNetworks(agent) && (nets is null || nets.Split(',').Contains(RemoteNetProtocol.Own.ToString()))) error = "Dieses Gerät trennt Netze voneinander. Wähle aus, welche das VPN einbinden soll.";
            else if (host is null) { if ((scope = ExtraNets.Scope(nets, known)) is null) error = "Eins der gewählten Netze gilt hier nicht mehr. Öffne das Fenster noch einmal."; }
            else if (ExtraNets.Containing(host, known) is { } net) scope = $"{ConnectModes.Scope(mode!, target, host)}:{net}";
        }
        if (error is not null || userAccess.UserId is not { } uid) return new JsonResult(new { ok = false, message = error ?? "Bitte neu anmelden." });

        if (await ViaProblemAsync(via, id, uid, ct) is { } away) return away;

        var store = HttpContext.RequestServices.GetRequiredService<ConnectStore>();
        var session = store.Create(mode!, target, mode == ConnectModes.Ssh ? user : null, id, agent.Site?.CustomerId, agent.Hostname, uid, CurrentUser, host, scope);
        await session.SwitchNamesAsync(await RemotePrefs.VpnNamesAsync(db, uid, ct));
        return Begin(session, via);
    }

    /// <summary>Remotedesktop mit einem gespeicherten Zugang (ab 0.113.0). SSH damit läuft im Browser, siehe <see cref="SshModel"/>.</summary>
    private async Task<IActionResult> WithCredentialAsync(Guid id, Guid credential, string? given, Guid? via, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.CredentialsUse, track: false, ct);
        if (agent is null || userAccess.UserId is not { } uid) return denied ?? Forbid();
        // Zuerst: Ein Code zur Bestätigung gilt nur einmal.
        if (await ViaProblemAsync(via, id, uid, ct) is { } away) return away;
        var (ready, problem, ask) = await HttpContext.RequestServices.GetRequiredService<CredentialOpener>().OpenAsync(agent, credential, ConnectModes.Rdp, given, HttpContext, ct);
        if (problem is not null) await audit.WriteAsync("connect.rdp", agent, "", ct, problem);
        if (ready is null) return new JsonResult(new { ok = false, message = Languages.Texts.Say(problem), ask });
        var (c, secret) = (ready.Credential, ready.Secrets);
        var session = HttpContext.RequestServices.GetRequiredService<ConnectStore>().Create(ConnectModes.Rdp, c.Port, null, id, agent.Site?.CustomerId, agent.Hostname, uid, CurrentUser, ready.Host, ready.Scope,
            secret.Password is { } password ? new(c.User, c.Domain, password) : null, ready.Details);
        await HttpContext.RequestServices.GetRequiredService<CredentialBook>().UsedAsync(c, agent, uid, CurrentUser, DateTimeOffset.UtcNow, ct);
        return Begin(session, via);
    }

    /// <summary>Kann der eigene Computer, von dem aus es losgehen soll, gerade?</summary>
    private async Task<IActionResult?> ViaProblemAsync(Guid? via, Guid id, Guid uid, CancellationToken ct)
    {
        if (via is { } computer)
        {
            var own = await db.UserComputers.AsNoTracking().Where(c => c.UserId == uid && c.AgentId == computer).Select(c => c.Agent.Hostname).FirstOrDefaultAsync(ct);
            if (own is null) return new JsonResult(new { ok = false, choose = true, message = "Dieser PC ist nicht mehr verknüpft." });
            if (computer == id) return new JsonResult(new { ok = false, message = "Das ist der PC, an dem du gerade sitzt." });
            if (!tracker.IsConnected(computer)) return new JsonResult(new { ok = false, choose = true, message = $"Der Agent auf {own} ist offline." });
        }
        return null;
    }

    private JsonResult Begin(ConnectSession session, Guid? via)
    {
        if (via is { } pc)
        {
            HttpContext.RequestServices.GetRequiredService<ConnectLauncher>().Start(session, pc);
            return new JsonResult(new { ok = true, id = session.Id });
        }
        var server = Uri.EscapeDataString(ConnectEndpoints.ServerUrl(HttpContext, options.Value));
        return new JsonResult(new { ok = true, id = session.Id, url = $"bastion-connect://open?server={server}&mode={session.Mode}&ticket={session.Ticket}" });
    }
}
