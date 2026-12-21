using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Registrierungs-Editor im eigenen Fenster. Lesen braucht registry.view, Ändern registry.edit (mit Protokoll).</summary>
public sealed class RegistryModel(BastionDbContext db, UserAccess userAccess, AgentActionService actions, AuditLog audit)
    : DeviceToolPage(db, userAccess, actions)
{
    public bool CanEdit { get; private set; }
    public static readonly string[] Types = ["REG_SZ", "REG_EXPAND_SZ", "REG_DWORD", "REG_QWORD", "REG_MULTI_SZ", "REG_BINARY"];

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryView, ct) is { } denied) return denied;
        CanEdit = await HasAsync(Permissions.RegistryEdit, ct);
        await audit.WriteAsync("registry.view", Device.Hostname, "", ct);
        return Page();
    }

    public async Task<IActionResult> OnGetListAsync(Guid id, string? path, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryView, ct) is { } denied) return denied;
        return (await RunAsync(AgentActions.RegistryList, new() { ["path"] = path ?? "" }, ct)).Json;
    }

    public async Task<IActionResult> OnPostSetAsync(Guid id, string? path, string? name, string? type, string? data, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEdit, ct) is { } denied) return denied;
        type = Types.Contains(type) ? type! : "REG_SZ";
        var (result, json) = await RunAsync(AgentActions.RegistrySet,
            new() { ["path"] = path ?? "", ["name"] = name ?? "", ["type"] = type, ["data"] = data ?? "" }, ct);
        if (result.Ok) await audit.WriteAsync("registry.set", Device.Hostname, $"{path}\\{(string.IsNullOrEmpty(name) ? "(Standard)" : name)} ({type})", ct);
        return json;
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, string? path, string? name, bool key, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEdit, ct) is { } denied) return denied;
        var args = new Dictionary<string, string> { ["path"] = path ?? "" };
        if (!key) args["name"] = name ?? "";
        var (result, json) = await RunAsync(AgentActions.RegistryDelete, args, ct);
        if (result.Ok) await audit.WriteAsync("registry.delete", Device.Hostname, key ? $"Schlüssel {path}" : $"{path}\\{(string.IsNullOrEmpty(name) ? "(Standard)" : name)}", ct);
        return json;
    }

    public async Task<IActionResult> OnPostCreateKeyAsync(Guid id, string? path, string? name, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RegistryEdit, ct) is { } denied) return denied;
        var (result, json) = await RunAsync(AgentActions.RegistryCreateKey, new() { ["path"] = path ?? "", ["name"] = name ?? "" }, ct);
        if (result.Ok) await audit.WriteAsync("registry.createkey", Device.Hostname, $"{path}\\{name}", ct);
        return json;
    }
}
