using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Grundlage für die Viewer-Fenster (Ereignisanzeige, Registrierung): Rechteprüfung und Agent-Aufträge als JSON.</summary>
public abstract class DeviceToolPage(BastionDbContext db, UserAccess userAccess, AgentActionService actions) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public bool Windows => Device.OsPlatform.Contains("Windows", StringComparison.OrdinalIgnoreCase);
    protected UserAccess Access => userAccess;
    protected BastionDbContext Db => db;
    protected AgentActionService Actions => actions;

    /// <summary>Lädt das Gerät und prüft das Recht. Null = erlaubt, sonst die Fehlerantwort.</summary>
    protected async Task<IActionResult?> AuthorizeAsync(Guid id, string permission, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return NotFound();
        if (!access.Has(permission, agent.Site?.CustomerId)) return Forbid();
        Device = agent;
        ViewData[RightsView.Customer] = agent.Site?.CustomerId;
        return await Gate.RefuseAsync(this, agent, permission, ct);
    }

    protected RemoteGate Gate => HttpContext.RequestServices.GetRequiredService<RemoteGate>();

    /// <summary>Recht vorhanden und nicht durch eine Regel gesperrt.</summary>
    protected async Task<bool> HasAsync(string permission, CancellationToken ct)
        => (await userAccess.GetAsync(ct)).Has(permission, Device.Site?.CustomerId) && (RemoteFunctions.For(permission) is not { } function || await Gate.LockAsync(Device, function, ct) is null);

    /// <summary>Auftrag an den Agent; Antwort als JSON { ok, message, data }.</summary>
    protected async Task<(AgentActionResult Result, IActionResult Json)> RunAsync(string kind, Dictionary<string, string> args, CancellationToken ct)
    {
        var result = await actions.RunAsync(Device.Id, kind, args, User.Identity?.Name ?? "", ct);
        JsonNode? data = null;
        if (result.Ok && !string.IsNullOrEmpty(result.Output))
        {
            try { data = JsonNode.Parse(result.Output); } catch (JsonException) { data = result.Output; }
        }
        var body = new JsonObject { ["ok"] = result.Ok, ["message"] = Texts.Say(result.Message), ["data"] = Texts.Node(data) };
        return (result, Content(body.ToJsonString(), "application/json; charset=utf-8"));
    }
}
