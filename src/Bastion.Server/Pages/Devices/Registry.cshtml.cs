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

    /// <summary>Zusatz fürs Protokoll: Bei HKEY_CURRENT_USER sagt erst die SID, wessen Eintrag es war.</summary>
    private string Of(string? path, string? user)
        => path?.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase) != true && path?.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase) != true ? ""
            : Users && System.Text.RegularExpressions.Regex.IsMatch(user ?? "", @"^S-1-[\d-]{1,100}$") ? $" · Benutzer {user}" : " · Benutzer SYSTEM";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryView, ct) is { } denied) return denied;
        CanEdit = await HasAsync(Permissions.RegistryEdit, ct);
        await audit.WriteAsync("registry.view", Device, "", ct);
        if (Windows) WorkId = await times.OpenWindowAsync(WorkTypes.Registry, Device, UserAccess.GetUserId(User), User.Identity?.Name ?? "");
        return Page();
    }

    public async Task<IActionResult> OnGetListAsync(Guid id, string? path, string? user, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryView, ct) is { } denied) return denied;
        return (await RunAsync(AgentActions.RegistryList, new() { ["path"] = path ?? "", ["user"] = user ?? "" }, ct)).Json;
    }

    public async Task<IActionResult> OnPostSetAsync(Guid id, string? path, string? user, string? name, string? type, string? data, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEdit, ct) is { } denied) return denied;
        type = Types.Contains(type) ? type! : "REG_SZ";
        var (result, json) = await RunAsync(AgentActions.RegistrySet,
            new() { ["path"] = path ?? "", ["user"] = user ?? "", ["name"] = name ?? "", ["type"] = type, ["data"] = data ?? "" }, ct);
        await audit.WriteAsync("registry.set", Device, $"{path}\\{(string.IsNullOrEmpty(name) ? "(Standard)" : name)} ({type}){Of(path, user)}", ct, result.Failure());
        return json;
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, string? path, string? user, string? name, bool key, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEdit, ct) is { } denied) return denied;
        var args = new Dictionary<string, string> { ["path"] = path ?? "", ["user"] = user ?? "" };
        if (!key) args["name"] = name ?? "";
        var (result, json) = await RunAsync(AgentActions.RegistryDelete, args, ct);
        await audit.WriteAsync("registry.delete", Device, (key ? $"Schlüssel {path}" : $"{path}\\{(string.IsNullOrEmpty(name) ? "(Standard)" : name)}") + Of(path, user), ct, result.Failure());
        return json;
    }

    public async Task<IActionResult> OnPostCreateKeyAsync(Guid id, string? path, string? user, string? name, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEdit, ct) is { } denied) return denied;
        var (result, json) = await RunAsync(AgentActions.RegistryCreateKey, new() { ["path"] = path ?? "", ["user"] = user ?? "", ["name"] = name ?? "" }, ct);
        await audit.WriteAsync("registry.createkey", Device, $"{path}\\{name}{Of(path, user)}", ct, result.Failure());
        return json;
    }
}
