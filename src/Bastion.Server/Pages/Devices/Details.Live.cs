using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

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
    public bool CanDocker { get; private set; }
    public bool CanInstallSoftware { get; private set; }
    public bool CanControlContainers { get; private set; }
    public bool CanProxmox { get; private set; }
    public bool CanControlGuests { get; private set; }
    public bool CanPveSnapshots { get; private set; }
    public bool CanPveConsole { get; private set; }
    public bool CanHyperVConsole { get; private set; }
    public bool CanControlVms { get; private set; }
    public bool CanCheckpoints { get; private set; }
    public bool CanLocalUsers { get; private set; }
    public bool CanUserPassword { get; private set; }
    public bool CanManageUsers { get; private set; }
    public bool CanUpdates { get; private set; }
    public bool CanInstallUpdates { get; private set; }

    /// <summary>Rollen gibt es nur auf Windows Servern, Hyper-V nur mit installierter Rolle (meldet der Agent im Inventar).</summary>
    public bool IsWindowsServer => Health?.Server == true;
    public bool HasHyperV => Health?.HyperV == true;
    public bool HasDocker => Health?.Docker == true;
    public bool HasProxmox => Health?.Proxmox == true;

    private static readonly string[] LiveTabs = ["processes", "services", "software", "roles", "hyperv", "docker", "proxmox", "users", "updates"];
    private bool UsersSupported => Device.OsPlatform is "windows" or "linux";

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
        if (CanProxmox && HasProxmox) yield return ("proxmox", "Proxmox");
        if (CanDocker && HasDocker) yield return ("docker", "Docker");
        if (CanUpdates && UsersSupported) yield return ("updates", "Updates");
        if (CanLocalUsers && UsersSupported) yield return ("users", "Benutzer");
        yield return ("custom", "Eigene Felder");
    }

    internal static string NormalizeTab(string? tab) => tab is "hardware" or "custom" || LiveTabs.Contains(tab) ? tab! : "overview";
    /// <summary>Reiter, aus dem eine Aktion kam (ab 0.44.0): dorthin geht es danach zurück. Null = Übersicht.</summary>
    private string? ReturnTab => NormalizeTab(Request.Query["tab"]) is var t && t != "overview" ? t : null;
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
        // Online live, offline der Stand der letzten Inventarisierung (ab 0.20.0).
        if (tracker.IsConnected(agent.Id)) return await LiveAsync(agent.Id, AgentActions.Services, [], ct);
        if (agent.ServicesJson is null) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        return Content(new JsonObject
        {
            ["ok"] = true, ["message"] = "gespeichert", ["data"] = JsonNode.Parse(agent.ServicesJson),
            ["at"] = agent.ServicesUtc?.ToString("O"), ["online"] = false,
        }.ToJsonString(), "application/json; charset=utf-8");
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
        // Gespeicherte Liste aus der Inventarisierung; live nur auf Wunsch oder wenn noch nichts da ist (ab 0.20.0).
        var refresh = Request.Query["refresh"] == "1";
        if ((refresh || agent.SoftwareJson is null) && tracker.IsConnected(agent.Id))
        {
            var live = await actions.RunAsync(agent.Id, AgentActions.Software, new Dictionary<string, string>(), CurrentUser, ct);
            if (live.Ok && !string.IsNullOrEmpty(live.Output))
                return await StoreSoftwareAsync(agent.Id, live.Output, ct);
            if (agent.SoftwareJson is null) return Json(live, null);
        }
        if (agent.SoftwareJson is null)
            return Json(new AgentActionResult(false, "Noch keine Software-Liste vorhanden. Sie kommt mit der nächsten Inventarisierung."), null);
        return SoftwareJson(agent.SoftwareJson, agent.SoftwareUtc, live: false);
    }

    private async Task<IActionResult> StoreSoftwareAsync(Guid id, string output, CancellationToken ct)
    {
        List<SoftwareDto>? list;
        try { list = JsonSerializer.Deserialize<List<SoftwareDto>>(output, JsonSerializerOptions.Web); }
        catch (JsonException) { return Json(new AgentActionResult(false, "Antwort des Geräts unlesbar."), null); }
        var json = Agents.SoftwareStore.Serialize(list ?? []);
        var now = DateTimeOffset.UtcNow;
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.SoftwareJson, json).SetProperty(a => a.SoftwareUtc, now), ct);
        return SoftwareJson(json, now, live: true);
    }

    private ContentResult SoftwareJson(string json, DateTimeOffset? at, bool live)
        => Content(new JsonObject
        {
            ["ok"] = true, ["message"] = live ? "live" : "gespeichert", ["data"] = JsonNode.Parse(json),
            ["at"] = at?.ToString("O"), ["online"] = tracker.IsConnected(Guid.Parse(RouteData.Values["id"]!.ToString()!)),
        }.ToJsonString(), "application/json; charset=utf-8");

    public async Task<IActionResult> OnPostUninstallAsync(Guid id, string? app, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareUninstall, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrWhiteSpace(app) || app.Length > 400) return BadRequest();
        var result = await actions.RunAsync(agent.Id, AgentActions.SoftwareUninstall, new Dictionary<string, string> { ["id"] = app }, CurrentUser, ct);
        await audit.WriteAsync("software.uninstall", agent.Hostname, Short(name) + (result.Ok ? "" : " – " + result.Message), ct);
        // Liste gleich neu holen und speichern, damit der Reiter den neuen Stand zeigt.
        if (tracker.IsConnected(agent.Id))
        {
            var live = await actions.RunAsync(agent.Id, AgentActions.Software, new Dictionary<string, string>(), CurrentUser, ct);
            if (live.Ok && !string.IsNullOrEmpty(live.Output)) await StoreSoftwareAsync(agent.Id, live.Output, ct);
        }
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetRolesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.RolesView, track: false, ct);
        if (agent is null) return denied!;
        // Online live, offline der Stand der letzten Inventarisierung (ab 0.29.0).
        if (tracker.IsConnected(agent.Id)) return await LiveAsync(agent.Id, AgentActions.Roles, [], ct);
        if (agent.RolesJson is null) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        return Content(new JsonObject
        {
            ["ok"] = true, ["message"] = "gespeichert", ["data"] = JsonNode.Parse(agent.RolesJson),
            ["at"] = agent.RolesUtc?.ToString("O"), ["online"] = false,
        }.ToJsonString(), "application/json; charset=utf-8");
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
        var permission = VmPowerOps.Contains(op) ? Permissions.HyperVControl : VmCheckpointOps.Contains(op) ? Permissions.HyperVCheckpoints
            : op == "console" ? Permissions.HyperVConsole : null;
        if (permission is null) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        if (op == "console")
        {
            var opened = await actions.RunAsync(agent.Id, AgentActions.HyperVConsole, new Dictionary<string, string> { ["id"] = vm.ToString() }, CurrentUser, ct);
            await audit.WriteAsync("hyperv.console", agent.Hostname, Short(vmName) + (opened.Ok ? "" : " – " + opened.Message), ct);
            return Json(opened, null);
        }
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

    // ---- Software installieren über winget/Chocolatey (ab 0.22.0) ----
    public async Task<IActionResult> OnGetAppsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.Updates, new() { ["apps"] = "1" }, ct, output => StoreUpdatesAsync(agent, output, ct));
    }

    public async Task<IActionResult> OnGetAppSearchAsync(Guid id, string? manager, string? q, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareInstall, track: false, ct);
        if (agent is null) return denied!;
        if (manager is not ("winget" or "choco" or "apt" or "dnf" or "zypper" or "pacman" or "brew" or "cask") || string.IsNullOrWhiteSpace(q) || q.Length > 64) return BadRequest();
        return await LiveAsync(agent.Id, AgentActions.AppSearch, new() { ["manager"] = manager, ["q"] = q.Trim() }, ct);
    }

    public async Task<IActionResult> OnPostAppsAsync(Guid id, string? op, string? package, string? name, string? version, string? runAs, string? job, CancellationToken ct)
    {
        var permission = op switch
        {
            "appscan" or "appdismiss" => Permissions.SoftwareView,
            "appinstall" or "appupgrade" or "chocoinstall" or "wingetinstall" or "brewinstall" => Permissions.SoftwareInstall,
            "appuninstall" => Permissions.SoftwareUninstall,
            _ => null,
        };
        if (permission is null || (package ?? "").Length > 140 || (version ?? "").Length > 64 || runAs is not (null or "" or "system" or "user")) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var args = new Dictionary<string, string> { ["op"] = op!, ["id"] = op == "appdismiss" ? job ?? "" : package ?? "", ["name"] = (name ?? "").Trim() };
        if (!string.IsNullOrWhiteSpace(version)) args["version"] = version.Trim();
        if (runAs == "user") args["runAs"] = "user";
        var result = await actions.RunAsync(agent.Id, AgentActions.UpdateAction, args, CurrentUser, ct);
        if (op is not ("appscan" or "appdismiss"))
        {
            var what = op switch
            {
                "chocoinstall" => "Chocolatey", "wingetinstall" => "winget", "brewinstall" => "Homebrew",
                _ => $"{Short(name)} ({Short(package)})" + (string.IsNullOrWhiteSpace(version) ? "" : $", Version {Short(version)}") + (runAs == "user" ? ", als angemeldeter Benutzer" : ""),
            };
            await audit.WriteAsync("apps." + op, agent.Hostname, what + (result.Ok ? "" : " – " + result.Message), ct);
        }
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetAppVersionsAsync(Guid id, string? manager, string? package, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareInstall, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrWhiteSpace(manager) || string.IsNullOrWhiteSpace(package) || package.Length > 128) return BadRequest();
        return await LiveAsync(agent.Id, AgentActions.AppVersions, new() { ["manager"] = manager, ["id"] = package }, ct);
    }

    // ---- Docker (ab 0.22.0) ----
    private static readonly string[] ContainerOps = ["start", "stop", "restart", "pause", "unpause"];

    public async Task<IActionResult> OnGetContainersAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DockerView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.DockerList, [], ct);
    }

    public async Task<IActionResult> OnGetContainerLogsAsync(Guid id, string? container, int tail, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DockerView, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrEmpty(container) || container.Length > 64) return BadRequest();
        return await LiveAsync(agent.Id, AgentActions.DockerLogs, new() { ["id"] = container, ["tail"] = Math.Clamp(tail, 10, 2000).ToString() }, ct);
    }

    public async Task<IActionResult> OnPostContainerAsync(Guid id, string? container, string? op, string? name, CancellationToken ct)
    {
        if (!ContainerOps.Contains(op) || string.IsNullOrEmpty(container) || container.Length > 64) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DockerControl, track: false, ct);
        if (agent is null) return denied!;
        var result = await actions.RunAsync(agent.Id, AgentActions.DockerAction, new Dictionary<string, string> { ["id"] = container, ["op"] = op! }, CurrentUser, ct);
        await audit.WriteAsync("docker." + op, agent.Hostname, Short(name) + (result.Ok ? "" : " – " + result.Message), ct);
        return Json(result, null);
    }

    // ---- Proxmox (ab 0.22.0) ----
    private static readonly string[] GuestPowerOps = ["start", "shutdown", "stop", "reboot", "suspend", "resume"];
    private static readonly string[] GuestSnapshotOps = ["snapshot", "rollback", "delsnapshot"];

    public async Task<IActionResult> OnGetGuestsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProxmoxView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.ProxmoxList, [], ct);
    }

    public async Task<IActionResult> OnGetSnapshotsAsync(Guid id, string? guest, string? node, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProxmoxView, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrEmpty(guest) || string.IsNullOrEmpty(node) || guest.Length > 20 || node.Length > 64) return BadRequest();
        return await LiveAsync(agent.Id, AgentActions.ProxmoxSnapshots, new() { ["id"] = guest, ["node"] = node }, ct);
    }

    public async Task<IActionResult> OnPostGuestAsync(Guid id, string? guest, string? node, string? op, string? guestName, string? name, string? description, CancellationToken ct)
    {
        var permission = GuestPowerOps.Contains(op) ? Permissions.ProxmoxControl : GuestSnapshotOps.Contains(op) ? Permissions.ProxmoxSnapshots : null;
        if (permission is null || string.IsNullOrEmpty(guest) || string.IsNullOrEmpty(node) || guest.Length > 20 || node.Length > 64) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var args = new Dictionary<string, string> { ["id"] = guest, ["node"] = node, ["op"] = op!, ["name"] = (name ?? "").Trim(), ["description"] = (description ?? "").Trim() };
        var result = await actions.RunAsync(agent.Id, AgentActions.ProxmoxAction, args, CurrentUser, ct);
        var detail = $"{Short(guestName)} ({guest})" + (GuestSnapshotOps.Contains(op) ? $": {Short(string.IsNullOrWhiteSpace(name) ? "(automatischer Name)" : name)}" : "");
        await audit.WriteAsync("proxmox." + op, agent.Hostname, detail + (result.Ok ? "" : " – " + result.Message), ct);
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetUsersAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.LocalUsersView, track: false, ct);
        if (agent is null) return denied!;
        // Online live, offline der Stand der letzten Inventarisierung (ab 0.26.0).
        if (tracker.IsConnected(agent.Id)) return await LiveAsync(agent.Id, AgentActions.LocalUsers, [], ct);
        if (agent.UsersJson is null) return Json(new AgentActionResult(false, "Das Gerät ist offline und hat noch keine Benutzerliste gemeldet (ab Agent 0.26.0)."), null);
        return Content(new JsonObject
        {
            ["ok"] = true, ["message"] = "gespeichert", ["data"] = JsonNode.Parse(agent.UsersJson),
            ["at"] = agent.UsersUtc?.ToString("O"), ["online"] = false,
        }.ToJsonString(), "application/json; charset=utf-8");
    }

    public async Task<IActionResult> OnPostUserAsync(Guid id, string? op, string? name, string? fullname, string? password, bool admin, bool mustchange, bool neverexpires, CancellationToken ct)
    {
        var permission = op switch
        {
            "password" or "unlock" => Permissions.LocalUsersPassword,
            "create" or "admin" or "enable" or "disable" or "delete" => Permissions.LocalUsersManage,
            _ => null,
        };
        if (permission is null || string.IsNullOrWhiteSpace(name)) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var args = new Dictionary<string, string> { ["op"] = op!, ["name"] = name.Trim(), ["admin"] = admin ? "1" : "0", ["mustchange"] = mustchange ? "1" : "0", ["neverexpires"] = neverexpires ? "1" : "0" };
        if (op is "create" or "password") args["password"] = password ?? "";
        if (op == "create") args["fullname"] = fullname ?? "";
        var result = await actions.RunAsync(agent.Id, AgentActions.LocalUserAction, args, CurrentUser, ct);
        // Kennwörter nie ins Protokoll.
        var detail = Short(name) + op switch
        {
            "create" => (admin ? " (mit Admin-Rechten)" : "") + (neverexpires ? " (Kennwort läuft nie ab)" : ""),
            "admin" => admin ? ": Admin-Rechte gegeben" : ": Admin-Rechte entzogen",
            "password" => neverexpires ? " (läuft nie ab)" : mustchange ? " (muss bei nächster Anmeldung ändern)" : "",
            _ => "",
        };
        await audit.WriteAsync("localuser." + op, agent.Hostname, detail + (result.Ok ? "" : " – " + result.Message), ct);
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetUpdatesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.UpdatesView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.Updates, [], ct, output => StoreUpdatesAsync(agent, output, ct));
    }

    public async Task<IActionResult> OnPostUpdatesAsync(Guid id, string? op, string? ids, int count, CancellationToken ct)
    {
        if (op is not ("scan" or "install")) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, op == "install" ? Permissions.UpdatesInstall : Permissions.UpdatesView, track: false, ct);
        if (agent is null) return denied!;
        if ((ids ?? "").Length > 20_000) return BadRequest();
        var result = await actions.RunAsync(agent.Id, AgentActions.UpdateAction, new Dictionary<string, string> { ["op"] = op, ["ids"] = ids ?? "" }, CurrentUser, ct);
        if (op == "install")
            await audit.WriteAsync("updates.install", agent.Hostname, (string.IsNullOrEmpty(ids) ? "alle verfügbaren" : $"{count} ausgewählte") + (result.Ok ? "" : " – " + result.Message), ct);
        return Json(result, null);
    }

    /// <summary>Live abgefragte Updates auch speichern, damit Cockpit und Übersichten dasselbe zeigen wie diese Seite (ab 0.44.0).</summary>
    private async Task StoreUpdatesAsync(AgentEntity agent, string output, CancellationToken ct)
    {
        UpdateStateDto? state;
        try { state = JsonSerializer.Deserialize<UpdateStateDto>(output, JsonSerializerOptions.Web); }
        catch (JsonException) { return; }
        if (state?.Available is null || PendingUpdates.Merge(HealthStore.Parse(agent.HealthJson), state, agent.OsPlatform == "windows") is not { } health) return;
        var json = HealthStore.Serialize(health);
        await db.Agents.Where(a => a.Id == agent.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.HealthJson, json), ct);
    }

    private async Task<IActionResult> LiveAsync(Guid id, string kind, Dictionary<string, string> args, CancellationToken ct, Func<string, Task>? store = null)
    {
        if (!tracker.IsConnected(id)) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        var result = await actions.RunAsync(id, kind, args, CurrentUser, ct);
        JsonNode? data = null;
        if (result.Ok && !string.IsNullOrEmpty(result.Output))
        {
            if (store is not null) await store(result.Output);
            try { data = JsonNode.Parse(result.Output); } catch (JsonException) { data = result.Output; }
        }
        return Json(result, data);
    }

    private ContentResult Json(AgentActionResult result, JsonNode? data)
        => Content(new JsonObject { ["ok"] = result.Ok, ["message"] = result.Message, ["data"] = data }.ToJsonString(), "application/json; charset=utf-8");

    private static string Short(string? s) => string.IsNullOrEmpty(s) ? "?" : s.Length > 120 ? s[..120] : s;
}
