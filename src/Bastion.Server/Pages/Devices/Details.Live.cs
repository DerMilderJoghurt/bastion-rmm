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

    /// <summary>Reiter, die es auf der Geräteseite gibt: Schlüssel, Titel, Recht.</summary>
    public IEnumerable<(string Key, string Title)> VisibleTabs()
    {
        yield return ("overview", "Übersicht");
        yield return ("hardware", "Hardware");
        if (CanProcesses) yield return ("processes", "Taskmanager");
        if (CanServices) yield return ("services", "Dienste");
    }

    internal static string NormalizeTab(string? tab) => tab is "hardware" or "processes" or "services" ? tab : "overview";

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
