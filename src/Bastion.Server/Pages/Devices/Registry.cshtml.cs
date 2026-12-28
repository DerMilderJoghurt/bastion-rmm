using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Registrierungs-Editor im eigenen Fenster. Lesen braucht registry.view, Ändern registry.edit (mit Protokoll).</summary>
public sealed class RegistryModel(BastionDbContext db, UserAccess userAccess, AgentActionService actions, AuditLog audit, WorkTimes times)
    : DeviceToolPage(db, userAccess, actions)
{
    /// <summary>Sitzung im Reiter „Zeiten“, das Fenster meldet sich dafür regelmäßig.</summary>
    public Guid WorkId { get; private set; }
    public bool CanEdit { get; private set; }
    public static readonly string[] Types = ["REG_SZ", "REG_EXPAND_SZ", "REG_DWORD", "REG_QWORD", "REG_MULTI_SZ", "REG_BINARY"];
    /// <summary>Wessen Einträge unter HKEY_CURRENT_USER stehen. Ältere Agents zeigen dort immer die von SYSTEM.</summary>
    public bool Users => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.RegistryUsersMinVersion);

    /// <summary>Suchen, Umbenennen, Exportieren und Berechtigungen (ab Agent 0.79.0).</summary>
    public bool Tools => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.ManageMinVersion);

    /// <summary>Zusatz fürs Protokoll: Bei HKEY_CURRENT_USER sagt erst die SID, wessen Eintrag es war.</summary>
    private string Of(string? path, string? user)
        => path?.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase) != true && path?.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase) != true ? ""
            : Users && System.Text.RegularExpressions.Regex.IsMatch(user ?? "", @"^S-1-[\d-]{1,100}$") ? $" · Benutzer {user}" : " · Benutzer SYSTEM";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryView, ct) is { } denied) return denied;
        CanEdit = await HasAsync(Permissions.Any.RegistryEdit, ct);
        await audit.WriteAsync("registry.view", Device, "", ct);
        if (Windows) WorkId = await times.OpenWindowAsync(WorkTypes.Registry, Device, UserAccess.GetUserId(User), User.Identity?.Name ?? "");
        return Page();
    }

    public async Task<IActionResult> OnGetListAsync(Guid id, string? path, string? user, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryView, ct) is { } denied) return denied;
        return (await RunAsync(AgentActions.RegistryList, new() { ["path"] = path ?? "", ["user"] = user ?? "" }, ct)).Json;
    }

    public async Task<IActionResult> OnPostSetAsync(Guid id, string? path, string? user, string? name, string? type, string? data, bool fresh, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEditChange, ct) is { } denied) return denied;
        type = Types.Contains(type) ? type! : "REG_SZ";
        var args = new Dictionary<string, string> { ["path"] = path ?? "", ["user"] = user ?? "", ["name"] = name ?? "", ["type"] = type, ["data"] = data ?? "" };
        // Ein neuer Wert darf keinen vorhandenen überschreiben (ab Agent 0.79.0).
        if (fresh) args["new"] = "1";
        var (result, json) = await RunAsync(AgentActions.RegistrySet, args, ct);
        await audit.WriteAsync("registry.set", Device, $"{path}\\{(string.IsNullOrEmpty(name) ? "(Standard)" : name)} ({type}){Of(path, user)}", ct, result.Failure());
        return json;
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, string? path, string? user, string? name, bool key, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEditDelete, ct) is { } denied) return denied;
        var args = new Dictionary<string, string> { ["path"] = path ?? "", ["user"] = user ?? "" };
        if (!key) args["name"] = name ?? "";
        var (result, json) = await RunAsync(AgentActions.RegistryDelete, args, ct);
        await audit.WriteAsync("registry.delete", Device, (key ? $"Schlüssel {path}" : $"{path}\\{(string.IsNullOrEmpty(name) ? "(Standard)" : name)}") + Of(path, user), ct, result.Failure());
        return json;
    }

    public async Task<IActionResult> OnPostCreateKeyAsync(Guid id, string? path, string? user, string? name, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEditCreate, ct) is { } denied) return denied;
        var (result, json) = await RunAsync(AgentActions.RegistryCreateKey, new() { ["path"] = path ?? "", ["user"] = user ?? "", ["name"] = name ?? "" }, ct);
        await audit.WriteAsync("registry.createkey", Device, $"{path}\\{name}{Of(path, user)}", ct, result.Failure());
        return json;
    }

    // ---- Werkzeuge (ab Agent 0.79.0) ----
    private Dictionary<string, string> Tool(string op, string? path, string? user) => new() { ["op"] = op, ["path"] = path ?? "", ["user"] = user ?? "" };

    public async Task<IActionResult> OnPostRenameAsync(Guid id, string? path, string? user, string? name, string? to, bool key, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEditChange, ct) is { } denied) return denied;
        var args = Tool("rename", path, user); args["to"] = to ?? "";
        if (!key) args["name"] = name ?? "";
        var (result, json) = await RunAsync(AgentActions.RegistryTool, args, ct);
        await audit.WriteAsync("registry.rename", Device, $"{(key ? $"Schlüssel {path}" : $"{path}\\{name}")} in {to}{Of(path, user)}", ct, result.Failure());
        return json;
    }

    public async Task<IActionResult> OnGetPermissionsAsync(Guid id, string? path, string? user, CancellationToken ct)
        => await AuthorizeAsync(id, Permissions.RegistryView, ct) ?? (await RunAsync(AgentActions.RegistryTool, Tool("permissions", path, user), ct)).Json;

    public async Task<IActionResult> OnPostSearchAsync(Guid id, string? query, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryView, ct) is { } denied) return denied;
        RegistryQuery? order;
        try { order = System.Text.Json.JsonSerializer.Deserialize<RegistryQuery>(query ?? "", System.Text.Json.JsonSerializerOptions.Web); } catch (System.Text.Json.JsonException) { order = null; }
        if ((order is null ? "Die Suche ist unvollständig." : order.Error()) is { } wrong) return new JsonResult(new { ok = false, message = wrong });
        var (result, json) = await RunAsync(AgentActions.RegistryTool, new() { ["op"] = "search", ["query"] = query! }, ct);
        // Der Suchtext fehlt hier mit Absicht, er kann ein Kennwort sein.
        await audit.WriteAsync("registry.search", Device, string.Join(", ", order!.Roots) + Of(order.Roots.FirstOrDefault(r => r.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase)), order.User), ct, result.Failure());
        return json;
    }

    /// <summary>Ein Schlüssel samt Unterschlüsseln (path) oder die Treffer einer Suche (search) als .reg-Datei.</summary>
    public async Task<IActionResult> OnPostExportAsync(Guid id, string? path, string? user, string? search, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryViewExport, ct) is { } denied) return denied;
        var args = Tool("export", path, user);
        if (!string.IsNullOrEmpty(search)) args["id"] = search;
        var (result, json) = await RunAsync(AgentActions.RegistryTool, args, ct);
        await audit.WriteAsync("registry.export", Device, string.IsNullOrEmpty(search) ? path + Of(path, user) : "Treffer einer Suche", ct, result.Failure());
        return json;
    }

    public async Task<IActionResult> OnGetJobAsync(Guid id, string? job, int from, CancellationToken ct)
        => await AuthorizeAsync(id, Permissions.RegistryView, ct) ?? (await RunAsync(AgentActions.RegistryTool, new() { ["op"] = "state", ["id"] = job ?? "", ["from"] = from.ToString() }, ct)).Json;

    public async Task<IActionResult> OnPostStopAsync(Guid id, string? job, CancellationToken ct)
        => await AuthorizeAsync(id, Permissions.RegistryView, ct) ?? (await RunAsync(AgentActions.RegistryTool, new() { ["op"] = "stop", ["id"] = job ?? "" }, ct)).Json;
}
