using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Ereignisanzeige im eigenen Fenster. Die Daten holt die Seite per JSON vom Agent.</summary>
public sealed class EventsModel(BastionDbContext db, UserAccess userAccess, AgentActionService actions, AuditLog audit, WorkTimes times)
    : DeviceToolPage(db, userAccess, actions)
{
    /// <summary>Sitzung im Reiter „Zeiten“, das Fenster meldet sich dafür regelmäßig.</summary>
    public Guid WorkId { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.EventsView, ct) is { } denied) return denied;
        await audit.WriteAsync("events.view", Device, "", ct);
        if (Windows) WorkId = await times.OpenWindowAsync(WorkTypes.Events, Device, UserAccess.GetUserId(User), User.Identity?.Name ?? "");
        return Page();
    }

    public async Task<IActionResult> OnGetLogsAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.EventsView, ct) is { } denied) return denied;
        return (await RunAsync(AgentActions.EventLogs, [], ct)).Json;
    }

    public async Task<IActionResult> OnGetQueryAsync(Guid id, string? log, string? levels, long? before, int? max, string? search, int? eventId, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.EventsView, ct) is { } denied) return denied;
        var args = new Dictionary<string, string>
        {
            ["log"] = log ?? "System",
            ["levels"] = levels ?? "",
            ["max"] = Math.Clamp(max ?? 200, 1, 500).ToString(),
        };
        if (before is > 0) args["before"] = before.Value.ToString();
        if (!string.IsNullOrWhiteSpace(search)) args["search"] = search.Length > 200 ? search[..200] : search;
        if (eventId is >= 0) args["eventId"] = eventId.Value.ToString();
        return (await RunAsync(AgentActions.Events, args, ct)).Json;
    }
}
