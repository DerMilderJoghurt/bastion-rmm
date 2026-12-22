using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Reiter mit Live-Abfragen beim Agent: Taskmanager und Dienste. Die Seite holt die Daten per JSON.</summary>
public sealed partial class DetailsModel
{
    public bool CanProcesses { get; private set; }
    public bool CanKill { get; private set; }
    public bool CanServices { get; private set; }
    public bool CanControlServices { get; private set; }
    public bool CanSoftware { get; private set; }
    public bool CanUninstallSoftware { get; private set; }
    public bool CanRoles { get; private set; }
    public bool CanHyperV { get; private set; }
    public bool CanControlVms { get; private set; }
    public bool CanCheckpoints { get; private set; }

    /// <summary>Rollen gibt es nur auf Windows Servern, Hyper-V nur mit installierter Rolle (meldet der Agent im Inventar).</summary>
    public bool IsWindowsServer => Health?.Server == true;
    public bool HasHyperV => Health?.HyperV == true;

    private static readonly string[] LiveTabs = ["processes", "services", "software", "roles", "hyperv"];

    /// <summary>Reiter, die es auf der Geräteseite gibt: Schlüssel, Titel, Recht.</summary>
    public IEnumerable<(string Key, string Title)> VisibleTabs()
    {
        yield return ("overview", "Übersicht");
        yield return ("hardware", "Hardware");
        if (CanProcesses) yield return ("processes", "Taskmanager");
        if (CanServices) yield return ("services", "Dienste");
        if (CanSoftware) yield return ("software", "Software");
        if (CanRoles && IsWindowsServer) yield return ("roles", "Rollen");
        if (CanHyperV && HasHyperV) yield return ("hyperv", "Hyper-V");
    }

    internal static string NormalizeTab(string? tab) => tab == "hardware" || LiveTabs.Contains(tab) ? tab! : "overview";
    public bool IsLiveTab => LiveTabs.Contains(Tab);

    public async Task<IActionResult> OnGetProcessesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProcessesView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.Processes, [], ct);
    }

    public async Task<IActionResult> OnPostKillAsync(Guid id, int pid, string? name, bool tree, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProcessesKill, track: false, ct);
        if (agent is null) return denied!;
        var result = await actions.RunAsync(agent.Id, AgentActions.ProcessKill,
            new Dictionary<string, string> { ["pid"] = pid.ToString(), ["tree"] = tree ? "1" : "0" }, CurrentUser, ct);
        await audit.WriteAsync("process.kill", agent.Hostname, $"{Short(name)} (PID {pid}){(tree ? " mit Unterprozessen" : "")}{(result.Ok ? "" : " – " + result.Message)}", ct);
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetServicesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.Services, [], ct);
    }

    public async Task<IActionResult> OnPostServiceAsync(Guid id, string? name, string? op, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesControl, track: false, ct);
        if (agent is null) return denied!;
        if (op is not ("start" or "stop" or "restart") || string.IsNullOrWhiteSpace(name)) return BadRequest();
        var result = await actions.RunAsync(agent.Id, AgentActions.ServiceControl,
            new Dictionary<string, string> { ["name"] = name, ["op"] = op }, CurrentUser, ct);
        await audit.WriteAsync("service." + op, agent.Hostname, Short(name) + (result.Ok ? "" : " – " + result.Message), ct);
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetSoftwareAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.Software, [], ct);
    }

    public async Task<IActionResult> OnPostUninstallAsync(Guid id, string? app, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareUninstall, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrWhiteSpace(app) || app.Length > 400) return BadRequest();
        var result = await actions.RunAsync(agent.Id, AgentActions.SoftwareUninstall, new Dictionary<string, string> { ["id"] = app }, CurrentUser, ct);
        await audit.WriteAsync("software.uninstall", agent.Hostname, Short(name) + (result.Ok ? "" : " – " + result.Message), ct);
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetRolesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.RolesView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.Roles, [], ct);
    }

    public async Task<IActionResult> OnGetVmsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.HyperVView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.HyperVList, [], ct);
    }

    public async Task<IActionResult> OnGetVmAsync(Guid id, Guid vm, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.HyperVView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.HyperVDetail, new() { ["id"] = vm.ToString() }, ct);
    }

    private static readonly string[] VmPowerOps = ["start", "stop", "shutdown", "pause", "resume", "save"];
    private static readonly string[] VmCheckpointOps = ["checkpoint", "restore", "deletecheckpoint"];

    public async Task<IActionResult> OnPostVmAsync(Guid id, Guid vm, string? op, string? vmName, string? name, Guid? checkpoint, string? checkpointName, CancellationToken ct)
    {
        var permission = VmPowerOps.Contains(op) ? Permissions.HyperVControl : VmCheckpointOps.Contains(op) ? Permissions.HyperVCheckpoints : null;
        if (permission is null) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var args = new Dictionary<string, string> { ["id"] = vm.ToString(), ["op"] = op! };
        if (op == "checkpoint") args["name"] = (name ?? "").Trim();
        if (op is "restore" or "deletecheckpoint")
        {
            if (checkpoint is null) return BadRequest();
            args["checkpoint"] = checkpoint.Value.ToString();
        }
        var result = await actions.RunAsync(agent.Id, AgentActions.HyperVAction, args, CurrentUser, ct);
        var detail = Short(vmName) + op switch
        {
            "checkpoint" => $": {Short(string.IsNullOrWhiteSpace(name) ? "(automatischer Name)" : name)}",
            "restore" or "deletecheckpoint" => $": {Short(checkpointName)}",
            _ => "",
        };
        await audit.WriteAsync("hyperv." + op, agent.Hostname, detail + (result.Ok ? "" : " – " + result.Message), ct);
        return Json(result, null);
    }

    private async Task<IActionResult> LiveAsync(Guid id, string kind, Dictionary<string, string> args, CancellationToken ct)
    {
        if (!tracker.IsConnected(id)) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        var result = await actions.RunAsync(id, kind, args, CurrentUser, ct);
        JsonNode? data = null;
        if (result.Ok && !string.IsNullOrEmpty(result.Output))
        {
            try { data = JsonNode.Parse(result.Output); } catch (JsonException) { data = result.Output; }
        }
        return Json(result, data);
    }

    private ContentResult Json(AgentActionResult result, JsonNode? data)
        => Content(new JsonObject { ["ok"] = result.Ok, ["message"] = result.Message, ["data"] = data }.ToJsonString(), "application/json; charset=utf-8");

    private static string Short(string? s) => string.IsNullOrEmpty(s) ? "?" : s.Length > 120 ? s[..120] : s;
}
