using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.ServerRoles;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <param name="At">Stand der Karte: ihre letzte Live-Abfrage oder das letzte Inventar.</param>
/// <param name="Blocked">Warum es gerade nicht geht, null = geht.</param>
public sealed record LiveSectionButton(string Section, bool Allowed, DateTimeOffset? At, string? Blocked);

/// <summary>Reiter mit Daten vom Agent, gespeichert aus der Inventarisierung oder live abgefragt. Die Seite holt sie per JSON.</summary>
public sealed partial class DetailsModel
{
    public bool CanProcesses { get; private set; }
    public bool CanKill { get; private set; }
    public bool CanServices { get; private set; }
    public bool CanControlServices { get; private set; }
    public bool CanDeleteServices { get; private set; }
    public bool CanFirewall { get; private set; }
    public bool CanVulnerabilities { get; private set; }
    public bool CanManageVulnerabilities { get; private set; }
    public bool CanHideEverywhere { get; private set; }
    public bool CanManageFirewall { get; private set; }
    public bool CanSoftware { get; private set; }
    public bool CanUninstallSoftware { get; private set; }
    public bool CanHyperV { get; private set; }
    public bool CanLogoff { get; private set; }
    public bool CanInstallSoftware { get; private set; }
    /// <summary>Sieht die Warteschlange der Installationen im Kopf des Geräts.</summary>
    public bool SeesInstalls { get; private set; }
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

    public bool HasFirewall => Health?.Firewall is not null;

    /// <summary>Einträge im Reiter „Serverrollen“, siehe <see cref="ServerRoleBook"/>. Leer = den Reiter gibt es hier nicht.</summary>
    public IReadOnlyList<ShownRole> ServerRoles { get; private set; } = [];
    public ShownRole? OpenRole => ServerRoles.FirstOrDefault(r => r.Role.Key == Tab);
    /// <summary>Auf PCs gibt es den Reiter „Serverrollen“ nicht, dort steht jeder Eintrag als eigener Reiter.</summary>
    public bool RolesAsTabs => !Device.ServerLike;
    public ShownRole? WorstRole => ServerRoleBook.Worst(ServerRoles);
    /// <summary>Ein Klick auf den Reiter führt zuerst dorthin, wo etwas nicht stimmt, sonst zum ersten Eintrag.</summary>
    public string RoleTab => (WorstRole ?? ServerRoles[0]).Role.Key;
    /// <summary>Kacheln auf der Übersicht. „Rollen & Features“ allein sagt dort nichts, was nicht schon im Reiter steht.</summary>
    public IEnumerable<ShownRole> RoleTiles => ServerRoles.Any(r => r.Role.Group != RoleGroups.Windows) ? ServerRoleBook.ByUrgency(ServerRoles) : [];

    private static readonly string[] LiveTabs = ["processes", "services", "system", "firewall", "software", "users", "updates", "antivirus", "changes"];
    /// <summary>Karte „Verwaltetes Admin-Konto“ (ab 0.70.0). Auf dem Mac steht im Reiter „Benutzer“ nur sie.</summary>
    public bool CanAdminAccount { get; private set; }
    /// <summary>Kann der Reiter „Benutzer“ die Konten des Geräts auflisten?</summary>
    public bool ShowUserList => CanLocalUsers && UsersSupported && !HasDirectory;
    private bool UsersSupported => Device.OsPlatform is "windows" or "linux" or "freebsd";

    /// <summary>Reiter, die es auf der Geräteseite gibt: Schlüssel, Titel, Recht.</summary>
    public IEnumerable<(string Key, string Title)> VisibleTabs()
    {
        yield return ("overview", "Übersicht");
        if (May(Permissions.DevicesViewHardware)) yield return ("hardware", "Hardware");
        if (CanChecks) yield return ("checks", "Checks");
        if (CanJobs) yield return ("jobs", "Jobs");
        if (CanProcesses) yield return ("processes", "Taskmanager");
        if (CanServices) yield return ("services", "Dienste");
        if (CanSystem && Bastion.Server.Infrastructure.SystemMenu.All.Any(a => May(Bastion.Server.Infrastructure.AreaRights.For(a.Kind)) && (a.Kind != AgentActions.SystemEvents || CanEvents))) yield return ("system", "System");
        if (CanFirewall && HasFirewall) yield return ("firewall", "Firewall");
        if (CanSoftware) yield return ("software", "Software");
        foreach (var tab in ServerRoleBook.Tabs(Device, ServerRoles)) yield return tab;
        if (CanUpdates && Device.OsPlatform is "windows" or "linux" or "macos" or "freebsd") yield return ("updates", "Updates");
        if (CanAntivirus) yield return ("antivirus", "Virenscanner");
        if (CanVulnerabilities) yield return ("vulnerabilities", "Schwachstellen");
        if (CanLocalUsers && UsersSupported || CanAdminAccount || CanLocalGroups) yield return ("users", CanLocalGroups ? "Benutzer / Gruppen" : "Benutzer");
        if (May(Permissions.DevicesViewMaintenance)) yield return ("maintenance", "Wartung");
        if (CanAssignments) yield return ("assignments", $"Zuweisungen ({AssignmentCount})");
        if (May(Permissions.DevicesViewActivity)) yield return ("changes", "Activity Feed");
        if (May(Permissions.DevicesViewFields)) yield return ("custom", "Eigene Felder");
        if (May(Permissions.CredentialsView)) yield return ("credentials", "Zugänge");
        yield return ("links", $"Verknüpfungen ({LinkCount})");
    }

    /// <summary>Eigene Wahl unter „Mein Konto“ (ab 0.98.0): alle Reiter, notfalls in zwei Zeilen, oder der Rest unter „Mehr“, siehe tab-row.js.</summary>
    public bool OneRowTabs { get; private set; }
    private static readonly string[] MostUsed = ["overview", "checks", "jobs", "updates", ServerRoleBook.AnyKey, "antivirus", "vulnerabilities", "software", "hardware"];
    /// <summary>Vorn steht, was man am häufigsten braucht, der Rest in der gewohnten Reihenfolge.</summary>
    public IEnumerable<(string Key, string Title)> TabsByUse() => VisibleTabs().OrderBy(t => Array.IndexOf(MostUsed, ServerRoleBook.Find(t.Key) is null ? t.Key : ServerRoleBook.AnyKey) is >= 0 and var at ? at : MostUsed.Length);

    internal static string NormalizeTab(string? tab) => tab is "hardware" or "checks" or "jobs" or "maintenance" or "custom" or "links" or "credentials" or "assignments" or "vulnerabilities" or ServerRoleBook.AnyKey || LiveTabs.Contains(tab) || ServerRoleBook.Find(tab) is not null ? tab! : "overview";
    /// <summary>Reiter, aus dem eine Aktion kam (ab 0.44.0): dorthin geht es danach zurück. Null = Übersicht.</summary>
    private string? ReturnTab => NormalizeTab(Request.Query["tab"]) is var t && t != "overview" ? t : null;

    public async Task<IActionResult> OnGetProcessesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProcessesView, track: false, ct);
        if (agent is null) return denied!;
        return await LiveAsync(agent.Id, AgentActions.Processes, [], ct);
    }

    /// <summary>Angemeldete Benutzer eines Terminalservers.</summary>
    public async Task<IActionResult> OnGetSessionsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.TerminalView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.TerminalSessions, ct);
    }

    public async Task<IActionResult> OnPostLogoffAsync(Guid id, uint session, string? user, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.TerminalLogoff, track: false, ct);
        if (agent is null) return denied!;
        if (session == 0 || string.IsNullOrWhiteSpace(user)) return BadRequest();
        var result = await actions.RunAsync(agent.Id, AgentActions.TerminalLogoff,
            new Dictionary<string, string> { ["id"] = session.ToString(System.Globalization.CultureInfo.InvariantCulture), ["user"] = user }, CurrentUser, ct);
        await audit.WriteAsync("terminal.logoff", agent, $"{Short(user)} (Sitzung {session})", ct, result.Failure());
        return Json(result, null);
    }

    public async Task<IActionResult> OnPostKillAsync(Guid id, int pid, string? name, bool tree, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProcessesKill, track: false, ct);
        if (agent is null) return denied!;
        var result = await actions.RunAsync(agent.Id, AgentActions.ProcessKill,
            new Dictionary<string, string> { ["pid"] = pid.ToString(), ["tree"] = tree ? "1" : "0" }, CurrentUser, ct);
        await audit.WriteAsync("process.kill", agent, $"{Short(name)} (PID {pid}){(tree ? " mit Unterprozessen" : "")}", ct, result.Failure());
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetServicesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.Services, ct);
    }

    /// <summary>Vor dem Löschen eines Dienstes (ab 0.71.0): Programm, abhängige Dienste und warum es vielleicht nicht geht.</summary>
    public async Task<IActionResult> OnGetServiceInfoAsync(Guid id, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesDeleteDelete, track: false, ct);
        if (agent is null) return denied!;
        return await ServiceAnswerAsync(agent, new() { ["op"] = "inspect", ["name"] = name ?? "" }, ct);
    }

    public async Task<IActionResult> OnGetDeletedServicesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesDeleteRestore, track: false, ct);
        if (agent is null) return denied!;
        return await ServiceAnswerAsync(agent, new() { ["op"] = "deleted" }, ct);
    }

    private async Task<IActionResult> ServiceAnswerAsync(AgentEntity agent, Dictionary<string, string> args, CancellationToken ct)
    {
        var result = await actions.RunAsync(agent.Id, AgentActions.ServiceControl, args, CurrentUser, ct);
        return Json(result, result.Ok ? System.Text.Json.Nodes.JsonNode.Parse(result.Output ?? "null") : null);
    }

    public async Task<IActionResult> OnPostServiceRestoreAsync(Guid id, string? backup, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ServicesDeleteRestore, track: false, ct);
        if (agent is null) return denied!;
        var result = await actions.RunAsync(agent.Id, AgentActions.ServiceControl, new Dictionary<string, string> { ["op"] = "restore", ["id"] = backup ?? "" }, CurrentUser, ct);
        await audit.WriteAsync("service.restore", agent, Short(name ?? ""), ct, result.Failure());
        return Json(result, null);
    }

    public async Task<IActionResult> OnPostServiceAsync(Guid id, string? name, string? op, string? type, CancellationToken ct)
    {
        var permission = op switch { "delete" => Permissions.ServicesDeleteDelete, "start" => Permissions.ServicesControlStart, "stop" => Permissions.ServicesControlStop, "starttype" => Permissions.ServicesControlStarttype, _ => Permissions.ServicesControlRestart };
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        if (op is not ("start" or "stop" or "restart" or "starttype" or "delete") || string.IsNullOrWhiteSpace(name)) return BadRequest();
        // Starttyp ändern (ab 0.46.0); unter Linux heißt auto/manual Autostart an/aus.
        var label = op != "starttype" ? null : (agent.OsPlatform, type) switch
        {
            ("windows", "auto") => "Automatisch", ("windows", "delayed") => "Automatisch (verzögert)", ("windows", "manual") => "Manuell", ("windows", "disabled") => "Deaktiviert",
            ("linux", "auto") => "Autostart an", ("linux", "manual") => "Autostart aus",
            ("macos", "auto") => "Aktiviert", ("macos", "disabled") => "Deaktiviert", _ => null,
        };
        if (op == "starttype" && label is null) return BadRequest();
        var args = new Dictionary<string, string> { ["name"] = name, ["op"] = op };
        if (label is not null) args["type"] = type!;
        var result = await deviceActions.RunAsync(agent, permission, AgentActions.ServiceControl, args, "service." + op, label is null ? Short(name) : $"{Short(name)}: {label}", ct);
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetSoftwareAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.Software, ct);
    }

    /// <summary>Der Browser schickt „1“, die API „true“.</summary>
    private bool Refresh => Request.Query["refresh"].ToString() is "1" or "true";

    /// <summary>
    /// Inhalt eines Reiters: der gespeicherte Stand der Inventarisierung, mit refresh=1 (Knopf „Live abfragen“) oder
    /// solange nichts gespeichert ist, direkt vom Gerät. Eine Live-Antwort wird gleich gespeichert (ab 0.46.0).
    /// </summary>
    private async Task<IActionResult> TabAsync(AgentEntity agent, string kind, CancellationToken ct)
    {
        var (json, at) = await SnapshotStore.LoadAsync(db, agent, kind, ct);
        if ((Refresh || json is null) && tracker.IsConnected(agent.Id))
        {
            var live = await actions.RunAsync(agent.Id, kind, new Dictionary<string, string>(), CurrentUser, ct);
            if (!live.Ok) return Json(live, null);
            // Hat am Gerät etwas nicht geantwortet, zeigt der Reiter die Antwort, der gespeicherte Stand bleibt.
            if (live.Partial is not null && json is not null && SnapshotStore.Normalize(kind, live.Output) is { } some) return StoredJson(some, DateTimeOffset.UtcNow, live: true, kind);
            return await StoreAsync(agent, kind, live.Output, ct) is { } stored ? StoredJson(stored, DateTimeOffset.UtcNow, live: true, kind)
                : Json(new AgentActionResult(false, "Antwort des Geräts unlesbar."), null);
        }
        return json is null
            ? Json(new AgentActionResult(false, "Noch nichts gespeichert, kommt mit der nächsten Inventarisierung"), null)
            : StoredJson(json, at, live: false, kind);
    }

    /// <summary>Knopf an einer Karte (ab 0.80.0): nur diesen Teil neu abfragen. Der Agent meldet ihn als Inventar, damit er denselben Weg nimmt wie sonst auch.</summary>
    public async Task<IActionResult> OnPostLiveSectionAsync(Guid id, string? section, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesInventoryLive, track: false, ct);
        if (agent is null) return denied!;
        if (section is null || !LiveSections.All.Contains(section)) return BadRequest();
        if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.LiveSectionVersion(section)))
            return Json(new(false, $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.LiveSectionVersion(section)}, installiert ist {agent.AgentVersion}."), null);
        var result = await actions.RunAsync(id, AgentActions.InventorySection, new Dictionary<string, string> { ["section"] = section }, CurrentUser, ct);
        if (result.Ok)
        {
            var times = LiveTimes(agent.LiveSectionsJson);
            times[section] = DateTimeOffset.UtcNow;
            var json = JsonSerializer.Serialize(times);
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LiveSectionsJson, json), CancellationToken.None);
        }
        return Json(result, null);
    }

    private static Dictionary<string, DateTimeOffset> LiveTimes(string? json)
    {
        try { return json is null ? [] : JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Knopf zum Live-Abfragen für eine Karte, siehe _LiveSection.cshtml.</summary>
    public LiveSectionButton LiveButton(string section)
    {
        var (at, whole) = (LiveTimes(Device.LiveSectionsJson).TryGetValue(section, out var t) ? t : (DateTimeOffset?)null, Device.LastInventoryUtc);
        return new(section, CanInventory, at is null || whole > at ? whole : at, !Online ? "Das Gerät ist offline, eine Live-Abfrage geht erst wieder, wenn es online ist."
            : !AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.LiveSectionVersion(section)) ? $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.LiveSectionVersion(section)}, installiert ist {Device.AgentVersion}." : null);
    }

    private async Task<string?> StoreAsync(AgentEntity agent, string kind, string? output, CancellationToken ct)
    {
        if (SnapshotStore.Normalize(kind, output) is not { } json) return null;
        if (SnapshotStore.StillSearching(kind, json)) return json;
        await SnapshotStore.SaveAsync(db, agent.Id, kind, json, DateTimeOffset.UtcNow, ct);
        if (kind == AgentActions.Updates) await StoreUpdatesAsync(agent, json, ct);
        return json;
    }

    private ContentResult StoredJson(string json, DateTimeOffset? at, bool live, string kind)
        => Content(new JsonObject
        {
            ["ok"] = true, ["live"] = live, ["data"] = Texts.Node(JsonNode.Parse(kind == AgentActions.Updates ? Enriched(json) : kind == AgentActions.Autostart ? AutostartSeen(json) : json)),
            ["at"] = at?.ToString("O"), ["online"] = tracker.IsConnected(Guid.Parse(RouteData.Values["id"]!.ToString()!)),
        }.ToJsonString(), "application/json; charset=utf-8");

    /// <summary>Office erst beim Anzeigen vergleichen: Ein gespeicherter Stand kann älter sein als die neueste Version.</summary>
    private string Enriched(string json)
        => JsonSerializer.Deserialize<UpdateStateDto>(json, JsonSerializerOptions.Web) is { Available: not null } state
            ? JsonSerializer.Serialize(FailedUpdates.Apply(office.Apply(extensions.Known(Updates.UpdateSizes.Known(state))), DateTimeOffset.UtcNow), JsonSerializerOptions.Web) : json;

    /// <summary>Live-Antwort ohne Paketquellen, die Bastion nicht kennt.</summary>
    private string WithoutUnknown(string json)
        => JsonSerializer.Deserialize<UpdateStateDto>(json, JsonSerializerOptions.Web) is { } state ? JsonSerializer.Serialize(extensions.Known(state), JsonSerializerOptions.Web) : json;

    public async Task<IActionResult> OnPostUninstallAsync(Guid id, string? app, string? name, string? with, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareUninstall, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrWhiteSpace(app) || app.Length > 400 || with?.Length > 4000) return BadRequest();
        var args = new Dictionary<string, string> { ["id"] = app };
        if (!string.IsNullOrEmpty(with)) args["with"] = with;
        var result = await deviceActions.RunAsync(agent, Permissions.SoftwareUninstall, AgentActions.SoftwareUninstall, args, "software.uninstall", Short(name) + (with is { Length: > 0 } ? $", dazu {with.Replace(",", ", ")}" : ""), ct);
        // Nichts passiert: Am Gerät hängen weitere Pakete daran, der Browser fragt erst nach.
        if (!result.Ok && !string.IsNullOrEmpty(result.Output) && result.ReportId() is null) return Json(result, JsonValue.Create(result.Output));
        // Liste gleich neu holen und speichern, damit der Reiter den neuen Stand zeigt.
        if (tracker.IsConnected(agent.Id))
        {
            var live = await actions.RunAsync(agent.Id, AgentActions.Software, new Dictionary<string, string>(), CurrentUser, ct);
            if (live.Ok && live.Partial is null) await StoreAsync(agent, AgentActions.Software, live.Output, ct);
        }
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetRolesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.RolesView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.Roles, ct);
    }

    public async Task<IActionResult> OnGetVmsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.HyperVView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.HyperVList, ct);
    }

    public async Task<IActionResult> OnGetVmAsync(Guid id, Guid vm, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.HyperVView, track: false, ct);
        if (agent is null) return denied!;
        return await DetailAsync(agent, AgentActions.HyperVDetails, vm.ToString(), AgentActions.HyperVDetail, new() { ["id"] = vm.ToString() }, ct);
    }

    public async Task<IActionResult> OnPostVmAsync(Guid id, Guid vm, string? op, string? vmName, string? name, Guid? checkpoint, string? checkpointName, CancellationToken ct)
    {
        var permission = op switch
        {
            "start" or "resume" => Permissions.HyperVControlStart,
            "stop" => Permissions.HyperVControlKill,
            "shutdown" or "pause" or "save" => Permissions.HyperVControlStop,
            "checkpoint" => Permissions.HyperVCheckpointsCreate,
            "restore" => Permissions.HyperVCheckpointsRestore,
            "deletecheckpoint" => Permissions.HyperVCheckpointsDelete,
            "console" => Permissions.HyperVConsole,
            _ => null,
        };
        if (permission is null) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        if (op == "console")
        {
            var opened = await actions.RunAsync(agent.Id, AgentActions.HyperVConsole, new Dictionary<string, string> { ["id"] = vm.ToString() }, CurrentUser, ct);
            await audit.WriteAsync("hyperv.console", agent, Short(vmName), ct, opened.Failure());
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
        await audit.WriteAsync("hyperv." + op, agent, detail, ct, result.Failure());
        return Json(result, null);
    }

    // ---- Software installieren über eine Paketverwaltung (ab 0.22.0) ----
    public async Task<IActionResult> OnGetAppsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareView, track: false, ct);
        if (agent is null) return denied!;
        if (!tracker.IsConnected(agent.Id)) return await TabAsync(agent, AgentActions.Updates, ct);
        return await LiveAsync(agent.Id, AgentActions.Updates, new() { ["apps"] = "1" }, ct, live => live.Partial is null ? StoreAsync(agent, AgentActions.Updates, live.Output, ct) : Task.CompletedTask);
    }

    public async Task<IActionResult> OnGetAppSearchAsync(Guid id, string? manager, string? q, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareInstallNew, track: false, ct);
        if (agent is null) return denied!;
        if (manager is not ("winget" or "apt" or "dnf" or "zypper" or "pacman" or "brew" or "cask" or "flatpak" or "snap" or "apk" or "opkg" or "pkg" or "opnsense") && (manager is null || !extensions.IsSource(manager)) || string.IsNullOrWhiteSpace(q) || q.Length > 64) return BadRequest();
        if (!tracker.IsConnected(agent.Id)) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        var key = await packageMemory.KeyAsync(db, agent.Id, manager, q, extensions.IsSource(manager), ct);
        if (packageMemory.Find(key) is { } known)
        {
            var stored = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && s.Kind == AgentActions.Updates).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
            UpdateStateDto? state = null;
            try { if (stored is not null) state = JsonSerializer.Deserialize<UpdateStateDto>(stored, JsonSerializerOptions.Web); } catch (JsonException) { }
            return Json(new AgentActionResult(true, ""), JsonSerializer.SerializeToNode(Packages.PackageMemory.For(known, manager, state), JsonSerializerOptions.Web));
        }
        return await LiveAsync(agent.Id, AgentActions.AppSearch, new() { ["manager"] = manager, ["q"] = q.Trim() }, ct, live =>
        {
            try { if (JsonSerializer.Deserialize<List<AppVersionDto>>(live.Output!, JsonSerializerOptions.Web) is { } hits) packageMemory.Remember(key, hits); } catch (JsonException) { }
            return Task.CompletedTask;
        });
    }

    public async Task<IActionResult> OnPostAppsAsync(Guid id, string? op, string? package, string? name, string? version, string? runAs, string? job, string? extra, string? from, bool classic, CancellationToken ct)
    {
        var permission = op switch
        {
            "appscan" or "appdismiss" => Permissions.SoftwareViewScan,
            "appinstall" => Permissions.SoftwareInstallNew,
            "appupgrade" => Permissions.SoftwareInstallUpgrade,
            "sourceinstall" or "wingetinstall" or "brewinstall" or "flathubinstall" => Permissions.SoftwareInstallManager,
            "appuninstall" => Permissions.SoftwareUninstall,
            _ => null,
        };
        if (permission is null || (package ?? "").Length > 140 || (version ?? "").Length > 64 || runAs is not (null or "" or "system" or "user")) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        if (op == "sourceinstall" && !extensions.IsSource(package)) return BadRequest();
        if (OwnPackages.OwnBook.IsOwn(package)) return await OwnAppAsync(agent, op!, package!, ct);
        var parameters = (extra ?? "").Trim();
        if (parameters.Length > 0)
        {
            // Über die Parameter lässt sich jedes Programm als SYSTEM starten, das ist so viel wie eine Remote-Shell.
            if (op != "appinstall" || parameters.Length > 300) return BadRequest();
            if ((await AuthorizeAsync(id, Permissions.RemoteShell, track: false, ct)).Denied is { } noShell) return noShell;
            if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.PackageArgsMinVersion))
                return new JsonResult(new { ok = false, message = $"Weitere Parameter brauchen am Gerät mindestens Agent {AgentFeatures.PackageArgsMinVersion}, installiert ist {agent.AgentVersion}." });
        }
        var args = new Dictionary<string, string> { ["op"] = op!, ["id"] = op == "appdismiss" ? job ?? "" : package ?? "", ["name"] = (name ?? "").Trim() };
        if (!string.IsNullOrWhiteSpace(version)) args["version"] = version.Trim();
        if (runAs == "user") args["runAs"] = "user";
        if (parameters.Length > 0) args["extra"] = parameters;
        else if (op == "appinstall" && !string.IsNullOrEmpty(from))
        {
            if (package?.StartsWith("flatpak:", StringComparison.Ordinal) != true || !System.Text.RegularExpressions.Regex.IsMatch(from, "^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")) return BadRequest();
            args["extra"] = "--from=" + from;
        }
        else if (op == "appinstall" && classic)
        {
            if (package?.StartsWith("snap:", StringComparison.Ordinal) != true) return BadRequest();
            args["extra"] = "--classic";
        }
        if (op == "appdismiss") return Json(await actions.RunAsync(agent.Id, AgentActions.UpdateAction, args, CurrentUser, ct), null);
        var what = op switch
        {
            "sourceinstall" => extensions.Label(package!), "wingetinstall" => "winget", "brewinstall" => "Homebrew", "flathubinstall" => "Flathub", "appscan" => "",
            _ => $"{Short(name)} ({Short(package)})" + (string.IsNullOrWhiteSpace(version) ? "" : $", Version {Short(version)}") + (runAs == "user" ? ", als angemeldeter Benutzer" : "")
                + (string.IsNullOrEmpty(from) ? "" : $", aus {from}") + (classic ? ", ohne Abschottung (classic)" : "") + (parameters.Length > 0 ? ", mit weiteren Parametern" : ""), // ohne die Werte, es könnten Lizenzschlüssel sein
        };
        return Json(await deviceActions.RunAsync(agent, permission, AgentActions.UpdateAction, args, "apps." + op, what, ct), null);
    }

    public async Task<IActionResult> OnGetAppVersionsAsync(Guid id, string? manager, string? package, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.SoftwareInstallNew, track: false, ct);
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
        return await TabAsync(agent, AgentActions.DockerList, ct);
    }

    public async Task<IActionResult> OnGetContainerLogsAsync(Guid id, string? container, int tail, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DockerViewLogs, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrEmpty(container) || container.Length > 64) return BadRequest();
        return await LiveAsync(agent.Id, AgentActions.DockerLogs, new() { ["id"] = container, ["tail"] = Math.Clamp(tail, 10, 2000).ToString() }, ct);
    }

    public async Task<IActionResult> OnGetContainerAsync(Guid id, string? container, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DockerView, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrEmpty(container) || container.Length > 64) return BadRequest();
        return await DetailAsync(agent, AgentActions.DockerDetails, container, AgentActions.DockerDetail, new() { ["id"] = container }, ct);
    }

    public async Task<IActionResult> OnPostContainerAsync(Guid id, string? container, string? op, string? name, CancellationToken ct)
    {
        if (!ContainerOps.Contains(op) || string.IsNullOrEmpty(container) || container.Length > 64) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, op is "start" or "unpause" ? Permissions.DockerControlStart : Permissions.DockerControlStop, track: false, ct);
        if (agent is null) return denied!;
        var result = await actions.RunAsync(agent.Id, AgentActions.DockerAction, new Dictionary<string, string> { ["id"] = container, ["op"] = op! }, CurrentUser, ct);
        await audit.WriteAsync("docker." + op, agent, Short(name), ct, result.Failure());
        return Json(result, null);
    }

    // ---- Proxmox (ab 0.22.0) ----
    private static readonly string[] GuestPowerOps = ["start", "shutdown", "stop", "reboot", "suspend", "resume"];
    private static readonly string[] GuestSnapshotOps = ["snapshot", "rollback", "delsnapshot"];

    public async Task<IActionResult> OnGetGuestsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProxmoxView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.ProxmoxList, ct);
    }

    public async Task<IActionResult> OnGetSnapshotsAsync(Guid id, string? guest, string? node, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProxmoxView, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrEmpty(guest) || string.IsNullOrEmpty(node) || guest.Length > 20 || node.Length > 64) return BadRequest();
        return await DetailAsync(agent, AgentActions.ProxmoxAllSnapshots, guest, AgentActions.ProxmoxSnapshots, new() { ["id"] = guest, ["node"] = node }, ct);
    }

    public async Task<IActionResult> OnGetGuestAsync(Guid id, string? guest, string? node, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ProxmoxView, track: false, ct);
        if (agent is null) return denied!;
        if (string.IsNullOrEmpty(guest) || string.IsNullOrEmpty(node) || guest.Length > 20 || node.Length > 64) return BadRequest();
        return await DetailAsync(agent, AgentActions.ProxmoxDetails, guest, AgentActions.ProxmoxDetail, new() { ["id"] = guest, ["node"] = node }, ct);
    }

    public async Task<IActionResult> OnPostGuestAsync(Guid id, string? guest, string? node, string? op, string? guestName, string? name, string? description, CancellationToken ct)
    {
        var permission = op switch
        {
            "start" or "resume" => Permissions.ProxmoxControlStart,
            "stop" => Permissions.ProxmoxControlKill,
            "shutdown" or "reboot" or "suspend" => Permissions.ProxmoxControlStop,
            "snapshot" => Permissions.ProxmoxSnapshotsCreate,
            "rollback" => Permissions.ProxmoxSnapshotsRestore,
            "delsnapshot" => Permissions.ProxmoxSnapshotsDelete,
            _ => null,
        };
        if (permission is null || string.IsNullOrEmpty(guest) || string.IsNullOrEmpty(node) || guest.Length > 20 || node.Length > 64) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var args = new Dictionary<string, string> { ["id"] = guest, ["node"] = node, ["op"] = op!, ["name"] = (name ?? "").Trim(), ["description"] = (description ?? "").Trim() };
        var result = await actions.RunAsync(agent.Id, AgentActions.ProxmoxAction, args, CurrentUser, ct);
        var detail = $"{Short(guestName)} ({guest})" + (GuestSnapshotOps.Contains(op) ? $": {Short(string.IsNullOrWhiteSpace(name) ? "(automatischer Name)" : name)}" : "");
        await audit.WriteAsync("proxmox." + op, agent, detail, ct, result.Failure());
        return Json(result, null);
    }

    public async Task<IActionResult> OnGetUsersAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.LocalUsersView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.LocalUsers, ct);
    }

    /// <summary>Gruppen zum Auswählen beim Anlegen eines Benutzers (ab 0.71.0). Ohne das Recht auf lokale Gruppen nur, was vorher schon ging: Benutzer und Administratoren.</summary>
    public async Task<IActionResult> OnGetUserGroupsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.LocalUsersManageCreate, track: false, ct);
        if (agent is null) return denied!;
        var (groups, all) = await UserGroupsAsync(agent, ct);
        var rule = LocalGroups.LocalGroupService.For(agent.OsPlatform, (await groupRules.ForAsync(db, id, ct)).Rule);
        return new JsonResult(new
        {
            all, old = !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ManageMinVersion),
            groups = groups.Select(g => new { id = g.Sid, name = LocalGroups.LocalGroupService.Title(g), g.Comment, admin = IsAdminGroup(g), standard = g.Sid == GroupPolicy.Users, ruled = rule.Aligns && rule.Wishes().Any(w => w.Group == g.Sid) })
                .OrderByDescending(g => g.standard).ThenByDescending(g => g.admin).ThenBy(g => g.name, StringComparer.CurrentCultureIgnoreCase),
        });
    }

    private static bool IsAdminGroup(LocalGroupDto g) => g.Sid == GroupPolicy.Admins || g.Sid.StartsWith("gid:", StringComparison.Ordinal) && g.Name is "sudo" or "wheel" or "admin";

    private async Task<(IReadOnlyList<LocalGroupDto> Groups, bool All)> UserGroupsAsync(AgentEntity agent, CancellationToken ct)
    {
        var known = LocalGroups.LocalGroupService.Groups(await db.LocalGroupStates.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == agent.Id, ct));
        var all = known.Count > 0 && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ManageMinVersion) && (await userAccess.GetAsync(ct)).Has(Permissions.LocalGroupsManageMembers, agent.Site?.CustomerId);
        if (all) return (known, true);
        return (agent.OsPlatform == "windows" ? [new(GroupPolicy.Users, "Benutzer", []), new(GroupPolicy.Admins, "Administratoren", [])] : known.Where(IsAdminGroup).Take(1).DefaultIfEmpty(new("gid:0", "sudo", [])).ToList(), false);
    }

    /// <param name="groups">Gewählte Gruppen beim Anlegen. Ohne <paramref name="picked"/> gilt wie bisher nur <paramref name="admin"/>.</param>
    public async Task<IActionResult> OnPostUserAsync(Guid id, string? op, string? name, string? fullname, string? password, bool admin, bool mustchange, bool neverexpires, bool picked, string? groups, CancellationToken ct)
    {
        var permission = op switch
        {
            "password" => Permissions.LocalUsersPasswordReset,
            "unlock" => Permissions.LocalUsersPasswordUnlock,
            "create" => Permissions.LocalUsersManageCreate,
            "admin" => Permissions.LocalUsersManageAdmin,
            "enable" or "disable" => Permissions.LocalUsersManageSwitch,
            "delete" => Permissions.LocalUsersManageDelete,
            _ => null,
        };
        if (permission is null || string.IsNullOrWhiteSpace(name)) return BadRequest();
        var (agent, denied) = await AuthorizeAsync(id, permission, track: false, ct);
        if (agent is null) return denied!;
        var args = new Dictionary<string, string> { ["op"] = op!, ["name"] = name.Trim(), ["admin"] = admin ? "1" : "0", ["mustchange"] = mustchange ? "1" : "0", ["neverexpires"] = neverexpires ? "1" : "0" };
        if (op is "create" or "password") args["password"] = password ?? "";
        if (op == "create") args["fullname"] = fullname ?? "";
        var joined = "";
        if (op == "create" && picked)
        {
            var (known, all) = await UserGroupsAsync(agent, ct);
            var wanted = (groups ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct().Select(g => known.FirstOrDefault(k => k.Sid == g)).ToList();
            if (wanted.Contains(null)) return new JsonResult(new { ok = false, message = "Eine der gewählten Gruppen gibt es auf dem Gerät nicht (mehr)." });
            admin = wanted.Any(g => IsAdminGroup(g!));
            args["admin"] = admin ? "1" : "0";
            // Ältere Agents nehmen neue Konten immer in „Benutzer“ auf und kennen sonst nur die Administratoren.
            if (all || AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ManageMinVersion) && known.All(g => g.Sid != "gid:0")) (args["picked"], args["groups"]) = ("1", string.Join(',', wanted.Select(g => g!.Sid)));
            joined = wanted.Count == 0 ? " (ohne Gruppe)" : $" ({string.Join(", ", wanted.Select(g => LocalGroups.LocalGroupService.Title(g!)))})";
        }
        // Kennwörter nie ins Protokoll.
        var detail = Short(name) + op switch
        {
            "create" => (joined.Length > 0 ? joined : admin ? " (mit Admin-Rechten)" : "") + (neverexpires ? " (Kennwort läuft nie ab)" : ""),
            "admin" => admin ? ": Admin-Rechte gegeben" : ": Admin-Rechte entzogen",
            "password" => neverexpires ? " (läuft nie ab)" : mustchange ? " (muss bei nächster Anmeldung ändern)" : "",
            _ => "",
        };
        return Json(await deviceActions.RunAsync(agent, permission, AgentActions.LocalUserAction, args, "localuser." + op, detail, ct), null);
    }

    public async Task<IActionResult> OnGetUpdatesAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.UpdatesView, track: false, ct);
        if (agent is null) return denied!;
        return await TabAsync(agent, AgentActions.Updates, ct);
    }

    /// <summary>
    /// Mehrere Einträge (ab Agent 0.75.0) stehen in ids, ein einzelner in extra. Getrennt und gekürzt wird genau wie im Agent, sonst sähe er in „ takeover:…“ eine Übernahme
    /// und die Prüfung der Rechte hier nicht.
    /// </summary>
    internal static string[] ExtraItems(string? ids, string? extra)
        => (string.IsNullOrEmpty(ids) ? extra ?? "" : ids).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task<IActionResult> OnPostUpdatesAsync(Guid id, string? op, string? ids, int count, string? extra, string? name, string? quit, CancellationToken ct)
    {
        if (op is not ("scan" or "install" or "extra")) return BadRequest();
        if (quit is not (null or "" or "ask" or "force") || (ids ?? "").Length > 60_000) return BadRequest();
        var extras = op != "extra" ? [] : ExtraItems(ids, extra);
        var takeover = extras.Any(e => e.StartsWith("takeover:", StringComparison.Ordinal));
        // Auch die Suche nach BIOS und Treibern startet Programme des Herstellers, deshalb dasselbe Recht wie zum Installieren.
        var (agent, denied) = await AuthorizeAsync(id, op == "scan" ? Permissions.UpdatesViewScan
            // Die Übernahme installiert ein Paket, wie der Dialog „Software installieren“.
            : takeover ? Permissions.SoftwareInstallSource : Permissions.UpdatesInstallNow, track: false, ct);
        if (agent is null) return denied!;
        if (op == "extra")
        {
            if (extras.Length is 0 or > 100 || extras.Any(e => e.Length > 200)) return BadRequest();
            // Gemischte Auswahl: Für die übrigen Einträge gilt das Recht auf Updates zusätzlich.
            if (takeover && !extras.All(e => e.StartsWith("takeover:", StringComparison.Ordinal)))
            {
                var (_, no) = await AuthorizeAsync(id, Permissions.UpdatesInstallNow, track: false, ct);
                if (no is not null) return no;
            }
            if ((extras.Length > 1 || !string.IsNullOrEmpty(quit)) && !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.UpdateBatchMinVersion))
                return new JsonResult(new { ok = false, message = $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.UpdateBatchMinVersion}, installiert ist {agent.AgentVersion}." });
            return Json(await deviceActions.RunAsync(agent, takeover ? Permissions.SoftwareInstallSource : Permissions.UpdatesInstallNow, AgentActions.UpdateAction, extras.Length == 1
                ? new Dictionary<string, string> { ["op"] = op, ["id"] = extras[0], ["quit"] = quit ?? "" }
                : new Dictionary<string, string> { ["op"] = op, ["ids"] = string.Join(',', extras), ["quit"] = quit ?? "" },
                "updates.extra", (extras.Length == 1 ? $"{Short(name)} ({Short(extras[0])})" : $"{extras.Length} Programme: {Short(name)}") + QuitText(quit), ct), null);
        }
        // Wo der kleine Agent keine Updates installieren kann, sucht er mit demselben Auftrag, der sie auflistet.
        if (op == "scan" && !SmallAgents.Can(agent, AgentActions.UpdateAction))
            return Json(await deviceActions.RunAsync(agent, Permissions.UpdatesViewScan, AgentActions.Updates, new Dictionary<string, string> { ["scan"] = "1" }, "updates.scan", "", ct), null);
        // Agent 0.67.0 lehnt Office ab, wenn sonst nichts offen ist, und sagt dann nur „keine Updates verfügbar“.
        if (op == "install" && ids == Updates.OfficeVersions.UpdateId && !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.UpdateFailuresMinVersion))
            return new JsonResult(new { ok = false, message = $"Dafür braucht das Gerät mindestens Agent {AgentFeatures.UpdateFailuresMinVersion}, installiert ist {agent.AgentVersion}." });
        return Json(await deviceActions.RunAsync(agent, op == "scan" ? Permissions.UpdatesViewScan : Permissions.UpdatesInstallNow, AgentActions.UpdateAction,
            new Dictionary<string, string> { ["op"] = op, ["ids"] = ids ?? "", ["quit"] = quit ?? "" }, "updates." + op,
            op == "scan" ? "" : string.IsNullOrEmpty(ids) ? "alle verfügbaren" + QuitText(quit) : $"{count} ausgewählte" + QuitText(quit), ct), null);
    }

    /// <summary>Eigene Pakete stehen nicht in einer Paketquelle. Deinstallieren geht hier trotzdem, der Auftrag läuft wie im Patchmanagement.</summary>
    private async Task<IActionResult> OwnAppAsync(AgentEntity agent, string op, string package, CancellationToken ct)
    {
        IActionResult Say(bool ok, string message) => new JsonResult(new { ok, message = Texts.Say(message) });
        if (op != "appuninstall") return Say(false, "Eigene Pakete installierst und aktualisierst du im Patchmanagement unter „Eigene Pakete“.");
        var programs = HttpContext.RequestServices.GetRequiredService<Packages.PackageService>();
        if ((await programs.StandsAsync(db, [agent.Id], ct))[agent.Id].Find(package) is not { } here) return Say(false, "Dieses eigene Paket ist auf dem Gerät nicht installiert.");
        var (jobs, already) = await programs.QueueAsync(db, [agent.Id], new(here.Id, here.Name), Packages.PackageRules.Uninstall, OwnPackaging.Manager, Packages.PackageRules.System, CurrentUser, ct);
        if (already > 0 || jobs.Count == 0) return Say(false, "Dasselbe Paket steht auf diesem Gerät schon an.");
        await audit.WriteAsync("package.own.uninstall", here.Name, $"{here.Id} auf {agent.Hostname}", ct);
        _ = Task.Run(() => programs.RunAsync(CancellationToken.None), CancellationToken.None);
        return Say(true, tracker.IsConnected(agent.Id) ? "Deinstallation gestartet." : "Das Gerät ist offline. Es geht los, sobald es wieder da ist.");
    }

    private static string QuitText(string? quit) => quit switch { "ask" => ", Programme beenden und wieder starten", "force" => ", Programme erzwungen beenden und wieder starten", _ => "" };

    /// <summary>Live abgefragte Updates auch speichern, damit Cockpit und Übersichten dasselbe zeigen wie diese Seite (ab 0.44.0).</summary>
    private async Task StoreUpdatesAsync(AgentEntity agent, string output, CancellationToken ct)
    {
        UpdateStateDto? state;
        try { state = JsonSerializer.Deserialize<UpdateStateDto>(output, JsonSerializerOptions.Web); }
        catch (JsonException) { return; }
        if (state?.Available is null || PendingUpdates.Merge(HealthStore.Parse(agent.HealthJson), office.Apply(extensions.Known(state)), agent.OsPlatform == "windows") is not { } health) return;
        var json = HealthStore.Serialize(health);
        await db.Agents.Where(a => a.Id == agent.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.HealthJson, json), ct);
    }

    private async Task<IActionResult> LiveAsync(Guid id, string kind, Dictionary<string, string> args, CancellationToken ct, Func<AgentActionResult, Task>? store = null)
    {
        if (!tracker.IsConnected(id)) return Json(new AgentActionResult(false, "Das Gerät ist offline."), null);
        var result = await actions.RunAsync(id, kind, args, CurrentUser, ct);
        JsonNode? data = null;
        if (result.Ok && !string.IsNullOrEmpty(result.Output))
        {
            if (store is not null) await store(result);
            try { data = JsonNode.Parse(kind == AgentActions.Updates ? WithoutUnknown(result.Output) : result.Output); } catch (JsonException) { data = result.Output; }
        }
        return Json(result, data);
    }

    private ContentResult Json(AgentActionResult result, JsonNode? data)
        => Content(new JsonObject { ["ok"] = result.Ok, ["message"] = Texts.Say(result.Message), ["queued"] = result.Queued(), ["output"] = result.JobId(), ["report"] = result.ReportId(), ["data"] = Texts.Node(data) }.ToJsonString(), "application/json; charset=utf-8");

    private static string Short(string? s) => string.IsNullOrEmpty(s) ? "?" : s.Length > 120 ? s[..120] : s;
}
