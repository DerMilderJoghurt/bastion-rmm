using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Chat;
using Bastion.Server.Data;
using Bastion.Server.Notices;
using Bastion.Server.Snmp;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>
/// Spielt den Agent eines erfundenen Geräts. Abfragen beantwortet der gespeicherte Stand oder <see cref="DemoLive"/>, Änderungen wirken nur in der Datenbank der Demo.
/// Was hier fehlt, meldet sich mit „Das geht in der Demo nicht“.
/// </summary>
internal sealed class DemoDevice(DemoWorld? world, Guid agent) : IAgentHubClient
{
    private static readonly HashSet<string> Stored = [AgentActions.Software, AgentActions.Services, AgentActions.LocalUsers, AgentActions.Roles, AgentActions.HyperVList, AgentActions.TerminalSessions, AgentActions.DockerList, AgentActions.ProxmoxList];
    private DemoMachine Machine => DemoMachine.All().First(m => m.Id == agent);
    private DemoWorld World => world!;
    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    // ---- Einstellungen vom Server: Ein erfundenes Gerät braucht keine. ----
    public Task ServerInfo(ServerInfoDto info) => Task.CompletedTask;
    public Task StartRemoteDesktop(RemoteDesktopRequest request) => Task.CompletedTask;
    public Task StartChannel(RemoteChannelRequest request) => Task.CompletedTask;
    public Task OfferUpdate(UpdateOfferDto offer) => Task.CompletedTask;
    public Task OfferTools(IReadOnlyList<ToolOfferDto> offers) => Task.CompletedTask;
    public Task FindPublicIp() => Task.CompletedTask;
    public Task ConfigureInterface(AgentInterfaceDto config) => Task.CompletedTask;
    public Task ConfigurePackages(PackageSetupDto setup) => Task.CompletedTask;
    public Task ConfigureChecks(CheckSetupDto setup) => Task.CompletedTask;
    public Task ConfigureChat(ChatConfigDto config) => Task.CompletedTask;
    public Task ChatTyping(ChatTypingDto typing) => Task.CompletedTask;

    public Task RequestInventory()
    {
        world?.Inventory(agent);
        return Task.CompletedTask;
    }

    /// <summary>Knopf an einer Karte: Auf den Laufwerken hat sich inzwischen etwas getan, sonst bleibt der Stand, wie er ist.</summary>
    private async Task<AgentActionResult> SectionAsync(string section)
    {
        await Task.Delay(600);
        if (section == LiveSections.Drives) await World.DrivesAsync(agent, list => [.. list.Select(d => d.TotalBytes < 4L << 30 ? d : d with { FreeBytes = Math.Clamp(d.FreeBytes + Random.Shared.NextInt64(-(900L << 20), 300L << 20), 1L << 30, d.TotalBytes) })]);
        return new(true, "Neu abgefragt.");
    }

    public Task Uninstall()
    {
        world?.Remove(agent);
        return Task.CompletedTask;
    }

    /// <summary>Wer RustDesk installiert oder entfernt, sieht das Ergebnis nach ein paar Sekunden.</summary>
    public Task ConfigureRustDesk(RustDeskConfigDto config)
    {
        if (world is null || config.Mode is not (RustDeskMode.Managed or RustDeskMode.Off or RustDeskMode.Remove)) return Task.CompletedTask;
        var status = config.Mode == RustDeskMode.Managed ? new RustDeskStatusDto(RustDeskState.Ready, (300_000_000 + Machine.Index * 7_654_321).ToString(CultureInfo.InvariantCulture), config.Version ?? "1.4.3", true) : new(RustDeskState.Off);
        World.Later(TimeSpan.FromSeconds(5), () => World.WithAsync(db => RustDesk.RustDeskService.ReportAsync(db, agent, status, default)));
        return Task.CompletedTask;
    }

    public Task RunFieldScripts(Guid run, IReadOnlyList<FieldScriptDto> scripts) => Task.CompletedTask;

    /// <summary>Schreibt ein Techniker, liest der erfundene Benutzer mit und antwortet einmal.</summary>
    public Task ChatChanged(ChatRoomDto room)
    {
        if (world is null || room.LastStaffId <= room.ReadId || !World.FirstTime($"chat:{agent}:{room.Account}:{room.LastStaffId}")) return Task.CompletedTask;
        string[] answers = ["Vielen Dank, ich probiere es gleich aus.", "Alles klar, das passt gut.", "Ja, das geht. Ich bin noch bis 16 Uhr da.", "Super, danke für die schnelle Hilfe!"];
        var text = answers[room.LastStaffId % answers.Length];
        World.Later(TimeSpan.FromSeconds(3), () => World.WithServicesAsync(async s =>
        {
            var (chats, db) = (s.GetRequiredService<ChatService>(), s.GetRequiredService<BastionDbContext>());
            await chats.SeenAsync(db, agent, room.Account, room.LastStaffId, true, default);
            await chats.UserTypesAsync(db, agent, room.Account, default);
        }));
        World.Later(TimeSpan.FromSeconds(8), () => World.WithServicesAsync(async s =>
        {
            var db = s.GetRequiredService<BastionDbContext>();
            if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agent) is { } device) await s.GetRequiredService<ChatService>().UserWritesAsync(db, device, room.Account, $"{Machine.User.First} {Machine.User.Last}", Guid.CreateVersion7(), text, default);
        }));
        return Task.CompletedTask;
    }

    // ---- Aufträge ----
    private async Task<AgentActionResult> ChecksAsync(string op, IReadOnlyDictionary<string, string> args)
    {
        List<CheckResultDto> results = [];
        await World.WithServicesAsync(async s =>
        {
            var (db, checks) = (s.GetRequiredService<BastionDbContext>(), s.GetRequiredService<Checks.CheckService>());
            var ids = args.GetValueOrDefault("ids") is { Length: > 0 } text ? text.Split(',').Select(Guid.Parse).ToHashSet() : null;
            var wanted = op == "test" ? JsonSerializer.Deserialize<CheckDto>(args["check"]) is { } test ? [test] : []
                : checks.Setup(agent, (await checks.ForAsync(db, agent, default)).Where(c => ids is null || ids.Contains(c.Check.Id))).Checks;
            results.AddRange(wanted.Select(c => DemoChecks.Measure(checks.Sensors, c, agent, Now, manual: true)));
        });
        return new(true, "", JsonSerializer.Serialize(results));
    }

    private static AgentActionResult Ok<T>(T output) => new(true, "", JsonSerializer.Serialize(output, JsonSerializerOptions.Web));
    private static AgentActionResult Played(string message, string? output = null) => new(true, message + " (in der Demo nur nachgespielt)", output);
    private static AgentActionResult Missing(string message = "Das geht in der Demo nicht.") => new(false, message);

    public async Task<AgentActionResult> RunAction(AgentActionRequest request)
    {
        if (world is null) return new(false, AgentActionService.Offline);
        // Ein echtes Gerät antwortet auch nicht sofort.
        await Task.Delay(Random.Shared.Next(60, 260));
        var args = request.Args;
        string Arg(string key) => args.GetValueOrDefault(key) ?? "";
        var kind = request.Kind;
        if (Stored.Contains(kind)) return await World.ReadAsync(agent, kind) is { } json ? new(true, "", json) : Missing("Das Gerät meldet hierzu nichts.");
        return kind switch
        {
            AgentActions.Updates => await UpdatesAsync(),
            AgentActions.UpdateAction => await UpdateAsync(Arg("op"), args),
            AgentActions.SoftwareUninstall => await UninstallAsync(Arg("id")),
            AgentActions.OwnPackage => OwnPackage(args),
            AgentActions.Autostart => AutostartDto.Parse(await World.ReadAsync(agent, kind)) is { } auto ? new(true, "", auto.Pack()) : Missing(),
            AgentActions.AutostartAction => await AutostartAsync(Arg("op"), args),
            AgentActions.Firewall => FirewallDto.Parse(await World.ReadAsync(agent, kind)) is { } wall ? new(true, "", wall.Pack()) : Missing(),
            AgentActions.FirewallAction => await FirewallAsync(Arg("op"), args),
            AgentActions.SystemList => await SystemAsync(Arg("kind")),
            AgentActions.SystemAction => await SystemActionAsync(Arg("area"), Arg("op"), JsonNode.Parse(Arg("data") is { Length: > 0 } data ? data : "{}") as JsonObject ?? []),
            AgentActions.RoleList => await World.ReadAsync(agent, ServerServices.Prefix + Arg("service")) is { } role ? new(true, "", role) : Missing("Diesen Dienst gibt es auf dem Gerät nicht."),
            AgentActions.RoleAction => await ServiceActAsync(args),
            AgentActions.HyperVDetail => await DetailAsync(AgentActions.HyperVDetails, Arg("id")),
            AgentActions.DockerDetail => await DetailAsync(AgentActions.DockerDetails, Arg("id")),
            AgentActions.ProxmoxDetail => await DetailAsync(AgentActions.ProxmoxDetails, Arg("id")),
            AgentActions.ProxmoxSnapshots => await DetailAsync(AgentActions.ProxmoxAllSnapshots, Arg("id")),
            AgentActions.HyperVAction => await HyperVAsync(Arg("id"), Arg("op"), args),
            AgentActions.DockerAction => await DockerAsync(Arg("id"), Arg("op")),
            AgentActions.ProxmoxAction => await ProxmoxAsync(Arg("id"), Arg("op"), args),
            AgentActions.DockerLogs => new(true, "", DemoLive.ContainerLog(Now)),
            AgentActions.ServiceControl => await ServiceAsync(Arg("name"), Arg("op"), args),
            AgentActions.LocalUserAction => await UserAsync(Arg("name"), Arg("op"), args),
            AgentActions.AdRead => await DirectoryAsync(args),
            AgentActions.AdAction => await DirectoryAsync(Arg("op"), args),
            AgentActions.GpoRefresh => await PoliciesAsync(),
            AgentActions.EntraAction => await EntraAsync(Arg("op")),
            AgentActions.LocalGroups => await GroupsAsync(Arg("op"), args),
            AgentActions.TerminalLogoff => await EditAsync<List<TerminalSessionDto>>(AgentActions.TerminalSessions, l => [.. l.Where(s => s.Id.ToString(CultureInfo.InvariantCulture) != Arg("id"))], "Benutzer abgemeldet"),
            AgentActions.AdminAccount => await AdminAccountAsync(Arg("op"), Arg("account"), Arg("id")),
            AgentActions.Check => await ChecksAsync(Arg("op"), args),
            AgentActions.Restart or AgentActions.Shutdown => Power(kind == AgentActions.Restart, Arg("delay")),
            AgentActions.PatchState => await PatchStateAsync(Arg("hold") == "1"),
            AgentActions.PatchRestart => PatchRestart(Arg("op") == "cancel", Arg("off") == "1"),
            AgentActions.AgentRestart => Played("Der Agent startet neu"),
            AgentActions.GuardPause => Played(Arg("minutes") == "0" ? "Der Wächter passt wieder auf" : "Der Wächter ist pausiert"),
            AgentActions.FirewallConfig => DemoFirewall.Backup(Machine, Now),
            AgentActions.Message => Played("Nachricht angezeigt"),
            AgentActions.Notice => Notice(Arg("notice")),
            AgentActions.TimeZone => await TimeZoneAsync(Arg("timezone")),
            AgentActions.ComputerName => await ComputerNameAsync(Arg("name")),
            AgentActions.WakeOnLan => WakeOnLan(Arg("macs")),
            AgentActions.ChatPeople => Ok(DemoLive.People(Machine)),
            AgentActions.Processes => Ok(DemoLive.Processes(Machine, Now, World.Killed(agent))),
            AgentActions.ProcessKill => Kill(Arg("pid")),
            AgentActions.EventLogs => Ok(DemoLive.EventLogs(Machine)),
            AgentActions.Events => Ok(DemoLive.Events(Machine, Now, args)),
            AgentActions.RegistryList => Ok(DemoRegistry.List(Machine, Arg("path"))),
            AgentActions.RegistryTool => DemoRegistry.Tool(Machine, args, Now),
            AgentActions.RegistrySet => Played("Wert gespeichert"),
            AgentActions.RegistryDelete => Played("Gelöscht"),
            AgentActions.RegistryCreateKey => Played("Schlüssel angelegt"),
            AgentActions.Folders => Ok(DemoLive.Folders(Machine, Arg("path"))),
            AgentActions.Log => DemoLive.Log(Machine, Now, args),
            AgentActions.LogVerbose => new(true, "", Arg("on") == "1" ? Now.AddHours(1).ToString("O") : ""),
            AgentActions.BitLockerStatus => Ok(await BitLockerAsync()),
            AgentActions.BitLockerAction => Arg("op") == "prepare" ? Missing("BitLocker lässt sich in der Demo nur ansehen.") : Played("BitLocker geändert"),
            AgentActions.NetScan => NetScan(Arg("op")),
            AgentActions.InventorySection => await SectionAsync(Arg("section")),
            AgentActions.NetCheck => DemoLive.NetCheck(Machine, Arg("nets")),
            AgentActions.SpeedTest => SpeedTest(Arg("op"), args),
            AgentActions.NetPorts => new(true, "", JsonSerializer.Serialize(DemoFirewall.ReadPorts(Machine, Now))),
            AgentActions.NetDevice => new(true, "", JsonSerializer.Serialize((JsonSerializer.Deserialize<List<NetDeviceTarget>>(Arg("targets")) ?? []).Select(t => DemoNetworkDevices.Answer(t, Now)))),
            AgentActions.NetControl => new(true, "", JsonSerializer.Serialize(Control(JsonSerializer.Deserialize<Tr064Command>(Arg("command"))))),
            AgentActions.Rest when Arg("op") == NetworkDevices.Vmware.VimClient.Mark => new(true, "", Zipped.Pack(DemoVsphere.Answer(JsonSerializer.Deserialize<RestOrder>(Arg("order"))!, Now))),
            AgentActions.Rest => new(true, "", Zipped.Pack(DemoMikroTik.Answer(JsonSerializer.Deserialize<RestOrder>(Arg("order"))!, Now))),
            AgentActions.Flow => new(true, "", Zipped.Pack(Machine.Firewall ? DemoMikroTik.Flows("127.0.0.1", Machine.Site, Now) : DemoMikroTik.Flows(Arg("sources"), Now))),
            AgentActions.SnmpTraps => new(true, "", Zipped.Pack(DemoNetworkDevices.Traps(Arg("sources"), Now))),
            AgentActions.OpnRead or AgentActions.OpnCall => DemoOpnSense.Read(Machine, Arg("plan"), Now),
            AgentActions.OpnChange => DemoOpnSense.Edit(Machine, Arg("plan"), request.RequestedBy ?? "Bastion", Now),
            AgentActions.OpnGuard => DemoOpnSense.Guard(Machine, Arg("op"), Arg("id"), Now),
            AgentActions.Ssh => new(true, "", DemoNetworkDevices.Answer(JsonSerializer.Deserialize<SshOrder>(Arg("order"))!, Now).Pack()),
            AgentActions.SnmpWalk => Walk(args),
            AgentActions.VulnScan => await VulnScanAsync(Arg("op"), args),
            AgentActions.AppSearch => Ok(DemoInventory.Search(Arg("manager"), Arg("q"))),
            AgentActions.AppVersions => new(true, "", JsonSerializer.Serialize(DemoInventory.Versions(Arg("id")))),
            AgentActions.PackageTest => Missing("Paketquellen lassen sich in der Demo nicht testen."),
            AgentActions.HyperVConsole => Missing("Die Konsole einer VM gibt es in der Demo nicht."),
            AgentActions.ConnectOpen or AgentActions.ConnectUnlink => Missing("Verbindungen zum eigenen Rechner gibt es in der Demo nicht."),
            AgentActions.ScriptRun => await ScriptAsync(Guid.Parse(Arg("id")), Arg("script")),
            _ => Missing(),
        };
    }

    private async Task<AgentActionResult> ScriptAsync(Guid run, string script)
    {
        var drives = await World.WithAsync(db => db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.DrivesJson).FirstOrDefaultAsync());
        var result = DemoCommands.Play(Machine, drives is null ? [] : JsonSerializer.Deserialize<List<DriveDto>>(drives) ?? [], run, script, Now);
        World.Later(TimeSpan.FromSeconds(1.2), () => World.WithServicesAsync(async s =>
        {
            var db = s.GetRequiredService<BastionDbContext>();
            if (!await s.GetRequiredService<Jobs.JobService>().FinishScriptAsync(db, agent, result, CancellationToken.None) && !await s.GetRequiredService<Library.ScriptLauncher>().FinishAsync(agent, result, CancellationToken.None)) await Commands.AiCommandService.FinishAsync(db, s.GetRequiredService<AuditLog>(), s.GetRequiredService<Commands.CommandSignals>(), agent, result, Now);
        }));
        return new(true, "");
    }

    // ---- Gespeicherten Stand ändern ----
    private async Task<AgentActionResult> EditAsync<T>(string kind, Func<T, T?> change, string message) where T : class
        => await World.EditAsync(agent, kind, change) is null ? Missing("Diesen Eintrag gibt es am Gerät nicht mehr.") : Played(message);

    private async Task<AgentActionResult> DetailAsync(string kind, string id)
        => await World.ReadAsync(agent, kind) is { } json && JsonNode.Parse(json)?[id] is { } one ? new(true, "", one.ToJsonString()) : Missing("Das Gerät meldet hierzu nichts.");

    // ---- Active Directory ----
    private static AgentActionResult Unreadable => Missing("Das Gerät meldet hierzu nichts.");

    private async Task<T?> StoredAsync<T>(string kind) where T : class => await World.ReadAsync(agent, kind) is { } json ? JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web) : null;

    private async Task<AgentActionResult> DirectoryAsync(IReadOnlyDictionary<string, string> args)
    {
        var id = args.GetValueOrDefault("id") ?? "";
        switch (args.GetValueOrDefault("op"))
        {
            case "detail":
                return await StoredAsync<AdObjectsDto>(AdKinds.Objects) is { } all && DemoDirectory.Detail(all, id, Now) is { } detail ? Ok(detail) : Missing("Das Objekt gibt es nicht mehr.");
            case "policy":
                return (await StoredAsync<AdPoliciesDto>(AdKinds.Policies))?.Items.FirstOrDefault(p => p.Id == id) is { } policy ? Ok(DemoDirectory.Content(policy.Name)) : Missing("Die Richtlinie gibt es nicht mehr.");
            default:
                var kind = args.GetValueOrDefault("kind") ?? "";
                if (kind == AdKinds.Objects) return await StoredAsync<AdObjectsDto>(kind) is { } objects ? new(true, "", Packed.Write(objects)) : Unreadable;
                return AdKinds.All.Contains(kind) && await World.ReadAsync(agent, kind) is { } json ? new(true, "", json) : Unreadable;
        }
    }

    private async Task<AgentActionResult> DirectoryAsync(string op, IReadOnlyDictionary<string, string> args)
    {
        var change = JsonSerializer.Deserialize<AdChangeDto>(args.GetValueOrDefault("data") ?? "{}", JsonSerializerOptions.Web) ?? new();
        var ids = (args.GetValueOrDefault("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        AgentActionResult Done(string message, params AdChangedDto[] items) => new(true, message + " (in der Demo nur nachgespielt)", JsonSerializer.Serialize(items, JsonSerializerOptions.Web));
        switch (op)
        {
            case AdOps.Sync: return Done("Der Abgleich zwischen den Domänencontrollern ist angestoßen.", new AdChangedDto("", ""));
            case AdOps.Roles: return Missing("Betriebsmasterrollen lassen sich in der Demo nicht verschieben: Der andere Domänencontroller ist nicht erreichbar.");
            case AdOps.Bin:
                await World.EditAsync<AdBaseDto>(agent, AdKinds.Base, b => b with { Bin = true, KeepDays = 180 });
                return Done("Der Papierkorb ist eingeschaltet.", new AdChangedDto("", ""));
            case AdOps.RuleSave or AdOps.RuleDelete:
                var names = await StoredAsync<AdObjectsDto>(AdKinds.Objects) is { } known ? known.Items.GroupBy(o => o.Id).ToDictionary(g => g.Key, g => g.First().Name) : [];
                await World.EditAsync<AdBaseDto>(agent, AdKinds.Base, b =>
                {
                    var rules = b.Rules.ToList();
                    if (op == AdOps.RuleDelete) rules.RemoveAll(r => ids.Any(i => i.Equals(r.Id, StringComparison.OrdinalIgnoreCase)));
                    else if (change.Rule is { } rule)
                    {
                        rule = rule with { Id = rule.Id == "new" ? Guid.NewGuid().ToString() : rule.Id, ForNames = [.. (rule.For ?? []).Select(f => names.GetValueOrDefault(ActiveDirectory.AdTree.Key(f)) ?? f)] };
                        if (rules.FindIndex(r => r.Id == rule.Id) is >= 0 and var i) rules[i] = rule; else rules.Add(rule);
                    }
                    return b with { Rules = rules };
                });
                return Done(op == AdOps.RuleSave ? $"Kennwortregel „{change.Rule?.Name}“ gespeichert." : "Kennwortregel gelöscht.", new AdChangedDto("", ""));
        }
        var bin = World.Deleted(agent);
        List<AdChangedDto> items = [];
        await World.EditAsync<AdObjectsDto>(agent, AdKinds.Objects, objects =>
        {
            var draft = DemoDirectory.Draft.From(objects);
            // Was schon beim Start im Papierkorb liegt, kennt die Demo nur mit Namen.
            if (op == AdOps.Restore && World.ReadAsync(agent, AdKinds.Deleted).GetAwaiter().GetResult() is { } json && JsonSerializer.Deserialize<AdDeletedDto>(json, JsonSerializerOptions.Web) is { } gone)
                foreach (var x in gone.Items.Where(x => ids.Any(i => ActiveDirectory.AdTree.Key(i) == x.Id) && !bin.Exists(n => n.Data.Id == x.Id)))
                    if (x.From is { } from && new ActiveDirectory.AdTree(objects) is var tree && tree.FindFolder(DistinguishedName.Path(from)) is >= 0 and var folder) bin.Add(new(new(x.Id, x.Kind, 0, x.Name, x.Sam, Created: Now.AddDays(-400).ToUnixTimeSeconds()), tree[folder].Id));
                    else bin.Add(new(new(x.Id, x.Kind, 0, x.Name, x.Sam, Created: Now.AddDays(-400).ToUnixTimeSeconds()), objects.Items[0].Id));
            items = DemoDirectory.Change(draft, bin, op, ids, change, Now);
            return items.TrueForAll(i => i.Error is not null) ? null : draft.Build();
        });
        if (op is AdOps.Delete or AdOps.Restore)
            await World.EditAsync<AdDeletedDto>(agent, AdKinds.Deleted, d =>
            {
                var rest = d.Items.Where(x => !items.Exists(i => ActiveDirectory.AdTree.Key(i.Id) == x.Id)).ToList();
                if (op == AdOps.Delete) rest.InsertRange(0, bin.Where(n => !rest.Exists(x => x.Id == n.Data.Id)).Select(n => new AdDeletedItemDto(n.Data.Id, n.Data.Kind, n.Data.Name, n.Data.Sam, Now, "", false)));
                return new(rest, rest.Count);
            });
        if (op is AdOps.Unlock or AdOps.Password) await World.EditAsync<AdBaseDto>(agent, AdKinds.Base, b => b);
        if (items.Count == 0) return Unreadable;
        var failed = items.FirstOrDefault(i => i.Error is not null);
        return new(failed is null, failed is null ? (items.Count == 1 ? $"„{items[0].Name}“: erledigt." : $"{items.Count} Objekte: erledigt.") + " (in der Demo nur nachgespielt)" : $"{failed.Name}: {failed.Error}", JsonSerializer.Serialize(items, JsonSerializerOptions.Web));
    }

    /// <summary>Rechnet neu aus, was ankommt: Wer das Gerät vorher in die richtige Gruppe aufgenommen hat, sieht hier den Erfolg.</summary>
    private async Task<AgentActionResult> PoliciesAsync()
    {
        if (!Machine.Joined) return Missing("Das Gerät ist in keiner Domäne.");
        await Task.Delay(1500);
        var dc = DemoMachine.All().First(x => x.Has("dc") && DemoData.DomainOf(x.Site) == DemoData.DomainOf(Machine.Site)).Id;
        if (await World.ReadAsync(dc, AdKinds.Objects) is not { } a || await World.ReadAsync(dc, AdKinds.Policies) is not { } b) return Unreadable;
        var (objects, policies) = (JsonSerializer.Deserialize<AdObjectsDto>(a, JsonSerializerOptions.Web)!, JsonSerializer.Deserialize<AdPoliciesDto>(b, JsonSerializerOptions.Web)!);
        return await EditAsync<GpoResultDto>(AdKinds.GpoResult, _ => DemoDirectory.Result(Machine, objects, policies, Now), "Gruppenrichtlinien neu geladen");
    }

    private async Task<AgentActionResult> EntraAsync(string op)
    {
        await Task.Delay(800);
        return await EditAsync<EntraSyncDto>(AdKinds.Entra, s => op switch
        {
            EntraOps.On => s with { Enabled = true, NextUtc = Now.AddMinutes(s.EveryMinutes ?? 30) },
            EntraOps.Off => s with { Enabled = false, NextUtc = null },
            EntraOps.Stop => s with { Running = false },
            _ => s with { NextUtc = Now.AddMinutes(s.EveryMinutes ?? 30), Runs = [DemoDirectory.Run(Now, op == EntraOps.Full ? 380 : 42, op == EntraOps.Full, 0, 2, s.Errors is { Count: > 0 } ? "errors" : "ok", s.Errors?.Count ?? 0, s.Errors is { Count: > 0 } ? "completed-export-errors" : "success"), .. s.Runs ?? []] },
        }, op switch { EntraOps.On => "Der Abgleich läuft wieder nach Zeitplan", EntraOps.Off => "Der Abgleich ist angehalten", EntraOps.Stop => "Der laufende Abgleich ist beendet", _ => "Der Abgleich ist gestartet" });
    }

    private Task<AgentActionResult> ServiceAsync(string name, string op, IReadOnlyDictionary<string, string> args) => op switch
    {
        "inspect" => InspectServiceAsync(name),
        "deleted" => Task.FromResult(Ok(Array.Empty<DeletedServiceDto>())),
        "restore" => Task.FromResult(Missing()),
        _ => EditAsync<List<ServiceDto>>(AgentActions.Services, list =>
        {
            var i = list.FindIndex(s => s.Name == name);
            if (i < 0) return null;
            if (op == "delete") list.RemoveAt(i);
            else list[i] = op switch
            {
                "stop" => list[i] with { Status = "stopped", Pid = 0 },
                "starttype" => list[i] with { StartType = args.GetValueOrDefault("type") ?? "auto" },
                _ => list[i] with { Status = "running", Pid = Random.Shared.Next(2000, 9000) },
            };
            return list;
        }, op switch { "stop" => "Dienst beendet", "starttype" => "Starttyp geändert", "delete" => "Dienst gelöscht", "restart" => "Dienst neu gestartet", _ => "Dienst gestartet" }),
    };

    private async Task<AgentActionResult> InspectServiceAsync(string name)
    {
        var service = JsonSerializer.Deserialize<List<ServiceDto>>(await World.ReadAsync(agent, AgentActions.Services) ?? "[]", JsonSerializerOptions.Web)!.FirstOrDefault(s => s.Name == name);
        return service is null ? Missing("Diesen Dienst gibt es am Gerät nicht mehr.")
            : Ok(new ServiceInfoDto(service.Name, service.DisplayName, Machine.Windows ? $@"C:\Program Files\Beispiel\{service.Name}.exe" : $"/usr/bin/{service.Name}", true, "LocalSystem", service.Status == "running", [], service.Own == true ? null : "Der Dienst gehört zum Betriebssystem."));
    }

    private Task<AgentActionResult> UserAsync(string name, string op, IReadOnlyDictionary<string, string> args) => EditAsync<LocalUsersDto>(AgentActions.LocalUsers, d =>
    {
        var list = d.Users.ToList();
        var i = list.FindIndex(u => u.Name == name);
        if (op == "create")
        {
            if (i >= 0) return null;
            list.Add(new(name, args.GetValueOrDefault("fullname"), true, args.GetValueOrDefault("admin") == "1", false, Now, null, null));
            return d with { Users = list };
        }
        if (i < 0) return null;
        if (op == "delete") list.RemoveAt(i);
        else list[i] = op switch
        {
            "enable" => list[i] with { Enabled = true }, "disable" => list[i] with { Enabled = false }, "unlock" => list[i] with { Locked = false }, "password" => list[i] with { PasswordChanged = Now },
            "admin" => list[i] with { Admin = args.GetValueOrDefault("admin") == "1" }, _ => list[i],
        };
        return d with { Users = list };
    }, op == "create" ? "Benutzer angelegt" : "Benutzer geändert");

    private Task<AgentActionResult> DockerAsync(string id, string op) => EditAsync<List<ContainerDto>>(AgentActions.DockerList, list =>
    {
        var i = list.FindIndex(c => c.Id == id);
        if (i < 0) return null;
        list[i] = op switch { "stop" => list[i] with { State = "exited", Status = "Exited (0) 1 second ago" }, "pause" => list[i] with { State = "paused", Status = "Up 12 days (Paused)" }, "unpause" => list[i] with { State = "running", Status = "Up 12 days" }, _ => list[i] with { State = "running", Status = "Up 1 second" } };
        return list;
    }, "Container geändert");

    private async Task<AgentActionResult> HyperVAsync(string id, string op, IReadOnlyDictionary<string, string> args)
    {
        if (op is "checkpoint" or "deletecheckpoint" or "restore")
            await World.EditAsync<Dictionary<string, VmDetailDto>>(agent, AgentActions.HyperVDetails, d =>
            {
                if (!d.TryGetValue(id, out var vm)) return null;
                var (all, here, aim) = (vm.Checkpoints, vm.Checkpoints.FirstOrDefault(c => c.Current == true), vm.Checkpoints.FirstOrDefault(c => c.Id == args.GetValueOrDefault("checkpoint")));
                d[id] = vm with { Checkpoints = op switch
                {
                    "checkpoint" => [.. all.Select(c => c with { Current = false }), new(Guid.NewGuid().ToString(), args.GetValueOrDefault("name") is { Length: > 0 } n ? n : $"{vm.Vm.Name} ({Now.ToLocalTime():dd.MM.yyyy HH:mm})", Now, here?.Name, here?.Id, true)],
                    "restore" => [.. all.Select(c => c with { Current = c.Id == aim?.Id })],
                    _ => [.. all.Where(c => c.Id != aim?.Id).Select(c => (c.ParentId == aim?.Id ? c with { Parent = aim?.Parent, ParentId = aim?.ParentId } : c) with { Current = c.Current == true || aim?.Current == true && c.Id == aim.ParentId })],
                } };
                return d;
            });
        return await EditAsync<List<VmDto>>(AgentActions.HyperVList, list =>
        {
            var i = list.FindIndex(v => v.Id == id);
            if (i < 0) return null;
            list[i] = op switch
            {
                "stop" or "shutdown" => list[i] with { State = "off", Cpu = 0, MemoryAssigned = 0, MemoryDemand = 0, Uptime = 0 }, "save" => list[i] with { State = "saved", Cpu = 0, MemoryAssigned = 0, MemoryDemand = 0 }, "pause" => list[i] with { State = "paused" },
                "start" or "resume" => list[i] with { State = "running", Cpu = 4, MemoryAssigned = Math.Max(list[i].MemoryAssigned, 4 * DemoInventory.GB), MemoryDemand = 3 * DemoInventory.GB, Uptime = Math.Max(list[i].Uptime, 1) },
                "checkpoint" => list[i] with { Checkpoints = list[i].Checkpoints + 1 }, "deletecheckpoint" => list[i] with { Checkpoints = Math.Max(0, list[i].Checkpoints - 1) }, _ => list[i],
            };
            return list;
        }, "VM geändert");
    }

    private async Task<AgentActionResult> ProxmoxAsync(string id, string op, IReadOnlyDictionary<string, string> args)
    {
        var count = 0;
        if (op is "snapshot" or "delsnapshot" or "rollback")
        {
            var done = await EditAsync<Dictionary<string, List<PveSnapshotDto>>>(AgentActions.ProxmoxAllSnapshots, d =>
            {
                var list = d.GetValueOrDefault(id) ?? [];
                var name = args.GetValueOrDefault("name") is { Length: > 0 } n ? n : "bastion_" + Now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);
                var (here, aim) = (list.Find(s => s.Current == true), list.Find(s => s.Name == name));
                d[id] = op switch
                {
                    "snapshot" => [.. list.Select(s => s with { Current = false }), new(name, args.GetValueOrDefault("description"), Now, here?.Name, false, true)],
                    "rollback" => [.. list.Select(s => s with { Current = s.Name == name })],
                    _ => [.. list.Where(s => s.Name != name).Select(s => (s.Parent == name ? s with { Parent = aim?.Parent } : s) with { Current = s.Current == true || aim?.Current == true && s.Name == aim.Parent })],
                };
                count = d[id].Count;
                return d;
            }, op == "snapshot" ? "Snapshot angelegt" : op == "rollback" ? "Snapshot wiederhergestellt" : "Snapshot gelöscht");
            await World.EditAsync<List<PveGuestDto>>(agent, AgentActions.ProxmoxList, list => { var i = list.FindIndex(g => g.Id == id); if (i < 0) return null; list[i] = list[i] with { Snapshots = count }; return list; });
            return done;
        }
        return await EditAsync<List<PveGuestDto>>(AgentActions.ProxmoxList, list =>
        {
            var i = list.FindIndex(g => g.Id == id);
            if (i < 0) return null;
            var off = op is "stop" or "shutdown";
            list[i] = list[i] with { Status = off ? "stopped" : op == "suspend" ? "paused" : "running" };
            return list;
        }, "Gast geändert");
    }

    private async Task<AgentActionResult> AutostartAsync(string op, IReadOnlyDictionary<string, string> args)
    {
        var id = args.GetValueOrDefault("id") ?? "";
        if (AutostartDto.Parse(await World.ReadAsync(agent, AgentActions.Autostart)) is not { } auto) return Missing();
        var entry = auto.Items.FirstOrDefault(i => i.Id == id);
        if (op == "plan") return entry is null ? Missing() : new(true, "", new TaskPlanDto(entry.Name, TaskKinds.Daily, entry.Command, null, null, TaskUsers.System, "03:00").ToJson());
        var plan = TaskPlanDto.Parse(args.GetValueOrDefault("plan"));
        var items = op switch
        {
            "toggle" => auto.Items.Select(i => i.Id == id ? i with { Enabled = args.GetValueOrDefault("on") == "1" } : i),
            "run" => auto.Items.Select(i => i.Id == id ? i with { Last = Now, Result = "Erfolgreich", Failed = false } : i),
            "delete" => auto.Items.Where(i => i.Id != id),
            "create" when plan is not null => auto.Items.Append(new("demo:" + Guid.NewGuid().ToString("N"), true, "task", plan.Name, true, $"{plan.Command} {plan.Arguments}".Trim(), "SYSTEM", null, plan.Time is null ? "Von Hand" : $"Um {plan.Time} Uhr", Next: Now.AddHours(9), CanToggle: true, CanRun: true, CanDelete: true, CanEdit: true)),
            "edit" when plan is not null => auto.Items.Select(i => i.Id == id ? i with { Command = $"{plan.Command} {plan.Arguments}".Trim(), Schedule = plan.Time is null ? i.Schedule : $"Um {plan.Time} Uhr" } : i),
            _ => auto.Items,
        };
        return Played("Gespeichert", (auto with { Items = items.ToList() }).Pack());
    }

    private async Task<AgentActionResult> FirewallAsync(string op, IReadOnlyDictionary<string, string> args)
    {
        if (FirewallDto.Parse(await World.ReadAsync(agent, AgentActions.Firewall)) is not { } wall) return Missing();
        string? Arg(string key) => args.GetValueOrDefault(key) is { Length: > 0 } v ? v : null;
        var (id, on) = (Arg("id"), Arg("on") == "1");
        FirewallRuleDto Rule(string rule) => new(rule, Arg("name") ?? "Neue Regel", Arg("dir") != "out", Arg("action") != "block", true, Arg("scopes")?.Split(','), Arg("protocol"), Arg("dir") != "out" ? Arg("port") : null, Arg("dir") == "out" ? Arg("port") : null, Arg("remote"), Arg("program"));
        wall = op switch
        {
            "profile" => wall with { Profiles = [.. wall.Profiles.Select(p => p.Key == Arg("profile") ? p with { Enabled = on } : p)] },
            "rule" => wall with { Rules = [.. wall.Rules.Select(r => r.Id == id ? r with { Enabled = on } : r)] },
            "delete" => wall with { Rules = [.. wall.Rules.Where(r => r.Id != id)] },
            "add" => wall with { Rules = [Rule("demo-" + Guid.NewGuid().ToString("N")), .. wall.Rules] },
            "edit" => wall with { Rules = [.. wall.Rules.Select(r => r.Id == id ? Rule(id!) : r)] },
            _ => wall,
        };
        return Played("Firewall geändert", wall.Pack());
    }

    // ---- Reiter „System“ ----
    private async Task<AgentActionResult> SystemAsync(string kind)
        => new(true, "", new JsonObject { [kind] = JsonNode.Parse(await World.ReadAsync(agent, kind) ?? "[]") }.ToJsonString());

    private async Task<AgentActionResult> SystemActionAsync(string area, string op, JsonObject data)
    {
        string Of(string key) => data[key]?.ToString() ?? "";
        if (op is "log") return Ok(new { text = DemoHomeAssistant.Log(Of("ident"), Now) });
        if (op is "backups") return Ok(Array.Empty<ShareBackupDto>());
        if (area == AvArea.Area) return await AntivirusAsync(op, data);
        var rows = JsonNode.Parse(await World.ReadAsync(agent, area) ?? "[]") as JsonArray ?? [];
        if (area == BackupAreas.Jobs)
        {
            if (op == "progress") return Ok(DemoBackups.Progress(rows, Now));
            if (op == "preview") return Ok(DemoBackups.Preview(Now));
            if (op == "login") return Played(Of("user").Length > 0 ? "Anmeldung gespeichert" : "Anmeldung entfernt", "{}");
            if (op == "stop" ? !DemoBackups.Stop(rows, data) : !DemoBackups.Start(rows, data, Now)) return Missing(op == "stop" ? "Der Auftrag läuft nicht mehr." : "Den Auftrag gibt es nicht mehr, oder er läuft schon.");
            await World.EditAsync<JsonArray>(agent, area, _ => rows);
            return Played(op switch { "stop" => "Der Lauf wird abgebrochen", "prune" => "Aufräumen gestartet", _ => "Sicherung gestartet" }, "{}");
        }
        JsonObject? Row(string column, string value) => rows.OfType<JsonObject>().FirstOrDefault(r => r[column]?.ToString() == value);
        if (op == "inspect")
            return (area, Row("name", Of("name"))) switch
            {
                (AgentActions.SystemShares, var row) => Ok(DemoLive.Share(row?.Deserialize<ShareDto>(JsonSerializerOptions.Web), Of("path"))),
                (AgentActions.SystemPrinters, { } row) => Ok(DemoLive.Printer(row.Deserialize<PrinterDto>(JsonSerializerOptions.Web)!)),
                _ => Missing("Das lässt sich in der Demo nur ansehen."),
            };
        switch (area, op)
        {
            case (AgentActions.SystemShares or AgentActions.SystemPrinters, "delete"): if (Row("name", Of("name")) is { } gone) rows.Remove(gone); break;
            case (AgentActions.SystemCertificates, "delete"): if (Row("thumbprint", Of("thumbprint")) is { } cert) rows.Remove(cert); break;
            case (AgentActions.SystemShares, "save"):
                if (Row("name", Of("old")) is { } old) rows.Remove(old);
                rows.Add(JsonSerializer.SerializeToNode(new ShareDto(Of("name"), Of("path"), "Ordner", Of("description"), Of("hidden") == "true"), JsonSerializerOptions.Web));
                break;
            case (AgentActions.SystemPrinters, "save"):
                if (Row("name", Of("old")) is { } printer) (printer["name"], printer["shared"], printer["shareName"], printer["location"], printer["comment"]) = (Of("name"), Of("shared") == "true", Of("shareName"), Of("location"), Of("comment"));
                break;
            case (AgentActions.SystemPrinters, "default"): foreach (var r in rows.OfType<JsonObject>()) r["default"] = r["name"]?.ToString() == Of("name"); break;
            case (AgentActions.SystemPrinters, "pause" or "resume"): if (Row("name", Of("name")) is { } p) p["paused"] = op == "pause"; break;
            case (AgentActions.SystemPrinters, "purge"): if (Row("name", Of("name")) is { } q) q["jobs"] = 0; break;
            case (SystemAreas.HomeAssistantBackups, "create"): rows.Insert(0, DemoHomeAssistant.Backup(Of("name"), data, Now)); break;
            case (SystemAreas.HomeAssistantApps, _): if (Row("ident", Of("ident")) is { } app) (app["state"], app["tone"]) = op == "stop" ? ("Gestoppt", "") : ("Läuft", "ok"); break;
            case ("sys.profiles", "delete"): if (Row("path", Of("path")) is { } profile) rows.Remove(profile); break;
            case (PowerRules.Area, "save") when data.Deserialize<PowerOrder>(JsonSerializerOptions.Web) is { } order: rows = DemoAreas.PowerAfter(Machine, rows, order); break;
            case (BackupAreas.Space, "save") when data.Deserialize<VeeamSpaceOrder>(JsonSerializerOptions.Web) is { Error: null } order: rows = DemoAreas.SpaceAfter(rows, order); break;
            case (DefenderExclusions.Area, "save") when DefenderExclusions.Clean(Of("kind"), Of("value")) is var added && DefenderExclusions.Error(Of("kind"), added) is null:
                if (Row("title", added) is null) rows.Add(DemoAreas.Exclusion(Of("kind"), added));
                break;
            case (DefenderExclusions.Area, "delete"): if (Row("title", Of("value")) is { } exclusion) rows.Remove(exclusion); break;
        }
        return Played("Gespeichert", new JsonObject { [area] = rows }.ToJsonString());
    }

    // ---- Reiter „Serverrollen“ ----
    private async Task<AgentActionResult> ServiceActAsync(IReadOnlyDictionary<string, string> args)
    {
        if (ServerServices.Find(args.GetValueOrDefault("service")) is not { } service || service.Op(args.GetValueOrDefault("op")) is not { } op || !ServiceRules.TryRead(args.GetValueOrDefault("ids"), args.GetValueOrDefault("values"), out var ids, out var values)) return Missing();
        if (JsonNode.Parse(await World.ReadAsync(agent, service.Kind) ?? "{}") is not JsonObject state) return Missing();
        var (message, reply) = DemoServices.Act(service, op, ids, values, state, Now);
        return op.Query ? new(true, message, reply.ToJsonString()) : Played(message, reply.ToJsonString());
    }

    private async Task<AgentActionResult> AntivirusAsync(string op, JsonObject data)
    {
        if (op == AvArea.Offline)
        {
            World.PowerOff(agent, true);
            var asked = Now;
            World.Later(TimeSpan.FromSeconds(60), () => World.EditAsync<AntivirusStateDto>(agent, AvArea.Area, s => s with { Scan = new("Microsoft Defender", AvArea.Offline, asked, null, Now, "Fertig, nichts gefunden.") }));
            return Played("Das Gerät startet jetzt neu und prüft vor dem Start von Windows. Das dauert bis zu 15 Minuten.");
        }
        (List<DefenderResultDto>? Results, string Message, bool Ok) said = (null, "", false);
        var json = await World.EditAsync<AntivirusStateDto>(agent, AvArea.Area, state =>
        {
            (var next, said.Results, said.Message, said.Ok) = DemoAntivirus.After(state, op, data, Now, (delay, change) => World.Later(delay, () => World.EditAsync(agent, AvArea.Area, change)));
            return next;
        });
        if (json is null) return Missing();
        if (!said.Ok) return Missing(said.Message);
        var output = new JsonObject { [AvArea.Area] = JsonNode.Parse(json) };
        if (said.Results is { } results)
        {
            output[AvArea.Results] = JsonSerializer.SerializeToNode(results, JsonSerializerOptions.Web);
            output[DefenderExclusions.Area] = DemoAntivirus.Exclusions(JsonSerializer.Deserialize<AntivirusStateDto>(json, JsonSerializerOptions.Web)!, JsonNode.Parse(await World.ReadAsync(agent, DefenderExclusions.Area) ?? "[]") as JsonArray ?? []);
        }
        return Played(said.Message, output.ToJsonString());
    }

    // ---- Updates und Software ----
    private async Task<UpdateStateDto?> StateAsync() => await World.ReadAsync(agent, AgentActions.Updates) is { } json ? JsonSerializer.Deserialize<UpdateStateDto>(json, JsonSerializerOptions.Web) : null;
    private async Task<AgentActionResult> UpdatesAsync() => await StateAsync() is { } state ? Ok(state with { Queue = true, Installs = World.Installs(agent) }) : Missing();

    private async Task<AgentActionResult> UpdateAsync(string op, IReadOnlyDictionary<string, string> args)
    {
        if (await StateAsync() is not { } state) return Missing();
        var id = args.GetValueOrDefault("id") ?? "";
        if (op is "appdismiss" or "appcancel") return World.RemoveInstall(agent, id) ? new(true, "Entfernt") : Missing("Der Eintrag läuft schon oder ist nicht mehr da.");
        var job = InstallId();
        AgentActionResult Started(string message) => Played(message, AgentActions.JobPrefix + job);
        InstallJobDto Entry(string title, string package, string manager, IReadOnlyList<string>? items) => new(job, op, title, package, manager, args.GetValueOrDefault("version"), args.GetValueOrDefault("runAs") ?? "system", "queued", "", Now, null, null, null, Items: items);
        AgentActionResult Queued(InstallJobDto entry, Func<Task> finish) { var (number, text) = World.Enqueue(agent, entry, finish); return Played(text, AgentActions.JobPrefix + number); }
        switch (op)
        {
            case "scan" or "appscan" when state.Job is not null: return Missing("Es wird gerade nach Updates gesucht.");
            case "scan" or "appscan":
                await World.EditAsync<UpdateStateDto>(agent, AgentActions.Updates, s => s with { Job = "scan", Progress = 30, JobMessage = "Suche läuft" });
                World.Later(TimeSpan.FromSeconds(4), async () =>
                {
                    await World.EditAsync<UpdateStateDto>(agent, AgentActions.Updates, s => s with { Job = null, Progress = 0, JobMessage = null, ScannedUtc = Now });
                    await World.JobDoneAsync(agent, job, "Suche beendet");
                });
                return Started("Suche gestartet");
            case "install" or "extra":
                var wanted = (args.GetValueOrDefault("ids") is { Length: > 0 } ids ? ids : id).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                var titles = state.Available.Where(u => wanted.Contains(u.Id)).Select(u => u.Title).Concat((state.Extras ?? []).Where(x => wanted.Contains(x.Id)).Select(x => x.Name)).ToList();
                return Queued(Entry(titles is [var only] ? only : wanted.Count == 0 ? "Alle verfügbaren Updates" : $"{wanted.Count} Updates", "", "", wanted.Count == 0 ? null : [.. wanted]), async () =>
                {
                    await InstalledAsync(u => wanted.Count == 0 || wanted.Contains(u), op == "extra" ? wanted : new HashSet<string>());
                    await World.InstalledAsync(agent, InstallActions.Upgrade, wanted);
                });
            case "appinstall" or "appupgrade" or "appuninstall" or Reinstall.Op:
                var name = args.GetValueOrDefault("name") is { Length: > 0 } n ? n : id;
                var package = id[(id.IndexOf(':') + 1)..];
                return Queued(Entry(name, package, id.Split(':')[0], [id]), async () =>
                {
                    if (op is "appupgrade" or Reinstall.Op) await InstalledAsync(u => u == id || u == package, new HashSet<string>());
                    else await SoftwareAsync(list => op == "appuninstall" ? [.. list.Where(s => !DemoInventory.IsApp(s, package))] : list.Any(s => DemoInventory.IsApp(s, package)) ? list : [.. list, DemoInventory.NewApp(package, name, Now)]);
                    await World.InstalledAsync(agent, op == Reinstall.Op ? InstallActions.Upgrade : op[3..], [id]);
                });
            default: return Missing();
        }
    }

    /// <summary>Verschiebt Updates in den Verlauf und hebt die Programme auf ihre neue Version.</summary>
    private async Task InstalledAsync(Func<string, bool> chosen, IReadOnlySet<string> extras)
    {
        var raised = new Dictionary<string, string>();
        await World.EditAsync<UpdateStateDto>(agent, AgentActions.Updates, s =>
        {
            var apps = s.Apps?.Select(a =>
            {
                if (a.Available is null || !(chosen(a.Id) || chosen($"{a.Source}:{a.Id}"))) return a;
                raised[a.Id] = a.Available;
                return a with { Version = a.Available, Available = null };
            }).ToList();
            var done = s.Available.Where(u => chosen(u.Id) || raised.ContainsKey(u.Id[(u.Id.IndexOf(':') + 1)..])).ToList();
            return s with
            {
                Job = null, Progress = 0, JobMessage = null, Output = "Wird heruntergeladen …\nWird installiert …\nFertig\n", Apps = apps, Available = [.. s.Available.Except(done)], RebootPending = s.RebootPending || done.Any(u => u.RebootRequired),
                History = [.. done.Select(u => u with { Status = "installed", Date = Now }), .. s.History], Extras = s.Extras?.Where(e => !extras.Contains(e.Id)).ToList(),
            };
        });
        if (raised.Count > 0) await SoftwareAsync(list => [.. list.Select(p => raised.FirstOrDefault(r => DemoInventory.IsApp(p, r.Key)) is { Key: not null } r ? p with { Version = r.Value } : p)]);
    }

    private async Task SoftwareAsync(Func<List<SoftwareDto>, List<SoftwareDto>> change)
    {
        if (await World.EditAsync(agent, AgentActions.Software, change) is not { } json) return;
        // Erledigte Schwachstellen verschwinden damit von selbst.
        await World.WithServicesAsync(async s =>
        {
            var system = await s.GetRequiredService<BastionDbContext>().Agents.Where(a => a.Id == agent).Select(a => a.OsDescription + a.OsVersion).FirstOrDefaultAsync();
            s.GetRequiredService<Vulnerabilities.VulnScans>().InventoryChanged(agent, system ?? "", json);
        });
    }

    private static string InstallId() => Guid.NewGuid().ToString("N")[..12];

    private async Task<AgentActionResult> UninstallAsync(string id)
    {
        var list = await World.ReadAsync(agent, AgentActions.Software) is { } json ? JsonSerializer.Deserialize<List<SoftwareDto>>(json, JsonSerializerOptions.Web) : null;
        var name = list?.FirstOrDefault(s => s.Id == id)?.Name ?? id;
        var (job, text) = World.Enqueue(agent, new(InstallId(), "uninstall", name, id, "", null, "system", "queued", "", Now, null, null, null, Items: [id]), async () =>
        {
            await SoftwareAsync(list => [.. list.Where(s => s.Id != id)]);
            await World.InstalledAsync(agent, InstallActions.Uninstall, [id]);
        });
        return Played(text, AgentActions.JobPrefix + job);
    }

    /// <summary>Eigenes Paket: Danach steht das Programm mit seiner neuen Version in der Liste, oder es ist weg.</summary>
    private AgentActionResult OwnPackage(IReadOnlyDictionary<string, string> args)
    {
        if (JsonSerializer.Deserialize<OwnPackageOrder>(args.GetValueOrDefault(OwnPackaging.OrderArg) ?? "null", OwnPackaging.Json) is not { } order) return Missing();
        var uninstall = order.Action == InstallActions.Uninstall;
        var (job, text) = World.Enqueue(agent, new(InstallId(), uninstall ? "appuninstall" : order.Action == InstallActions.Upgrade ? "appupgrade" : "appinstall", order.Name, order.Package, OwnPackaging.Manager, uninstall ? null : order.Version,
            args.GetValueOrDefault("runAs") ?? "system", "queued", "", Now, null, null, null, Items: [order.Package]), async id =>
        {
            SoftwareDto? program = null;
            if (!order.Unlisted)
                await SoftwareAsync(list =>
                {
                    var there = ProgramMatch.Find(list, order.Match);
                    if (uninstall) return [.. list.Where(s => s.Id != there?.Id)];
                    program = there is null ? DemoInventory.OwnApp(order.Name, order.Version, Now) : there with { Version = order.Version };
                    return [.. list.Where(s => s.Id != there?.Id), program];
                });
            InstallReportDto report = new(order.Action, order.Package, order.Name, OwnPackaging.Manager, true, Now, uninstall ? null : order.Version, 0, JobId: id, Program: program);
            await World.WithServicesAsync(async s =>
            {
                var db = s.GetRequiredService<BastionDbContext>();
                await Updates.InstallErrors.SaveAsync(db, agent, report, Now);
                await s.GetRequiredService<Packages.PackageService>().ReportAsync(db, agent, report, CancellationToken.None);
            });
        });
        return Played(text, AgentActions.JobPrefix + job);
    }

    // ---- Benutzer, Gruppen, Admin-Konto ----
    internal static GroupReply Groups(DemoMachine m)
    {
        if (m.Has("dc")) return new(GroupStates.DomainController);
        if (!m.Windows)
            return new(GroupStates.Ok, [new("gid:0", m.Mac ? "wheel" : "root", [new("uid:0", "root", "user", GroupSources.Local)]), new(m.Mac ? "gid:80" : "gid:27", m.Mac ? "admin" : "sudo", [new("uid:1000", m.Mac ? DemoInventory.UserOf(m) : "technik", "user", GroupSources.Local)]),
                new("gid:1001", "beispiel", [], "Zugriff auf die Beispieldaten")], []);
        var person = DemoInventory.UserOf(m);
        GroupMemberDto Own(string name, int rid, bool enabled = true) => new(DemoAreas.Sid(m, rid)[..DemoAreas.Sid(m, rid).LastIndexOf('-')] + "-" + rid, $@"{m.Name}\{name}", "user", GroupSources.Local, enabled);
        var user = m.IsServer ? null : new GroupMemberDto(DemoAreas.Sid(m), person, "user", m.Joined ? GroupSources.Domain : GroupSources.Local);
        List<GroupMemberDto> admins = [Own("Administrator", 500, false), Own("bastion-admin", 1005)];
        if (m.Joined) admins.Add(new($"S-1-5-21-{1000000000 + m.Site * 7919}-1-1-512", $@"{m.Authority}\Domänen-Admins", "group", GroupSources.Domain));
        var extra = user is not null && m.Index % 5 == 0;
        if (extra) admins.Add(user!);
        return new(GroupStates.Ok,
            [new(GroupPolicy.Admins, "Administratoren", admins, "Administratoren haben uneingeschränkten Vollzugriff auf den Computer."), new(GroupPolicy.Users, "Benutzer", [new("S-1-5-4", @"NT-AUTORITÄT\INTERAKTIV", "group", GroupSources.System), new("S-1-5-11", @"NT-AUTORITÄT\Authentifizierte Benutzer", "group", GroupSources.System), .. user is null ? Array.Empty<GroupMemberDto>() : [user]]),
                new("S-1-5-32-555", "Remotedesktopbenutzer", m.Has("terminal") ? [new(DemoAreas.Sid(m, 7), $@"{m.Authority}\Terminalserver-Benutzer", "group", GroupSources.Domain)] : []), new(DemoAreas.Sid(m, 0)[..DemoAreas.Sid(m, 0).LastIndexOf('-')] + "-1009", "Beispielgruppe", user is null ? [] : [user], "Zugriff auf die Beispieldaten")],
            extra ? [new(GroupPolicy.Admins, user!.Sid, user.Name!, GroupVerdicts.Extra)] : []);
    }

    private async Task<AgentActionResult> GroupsAsync(string op, IReadOnlyDictionary<string, string> args)
    {
        string Arg(string key) => args.GetValueOrDefault(key) ?? "";
        var start = Groups(Machine);
        var stored = await World.WithAsync(db => db.LocalGroupStates.AsNoTracking().Where(s => s.AgentId == agent).Select(s => s.GroupsJson).FirstOrDefaultAsync());
        var groups = stored is null ? [.. start.Groups ?? []] : JsonSerializer.Deserialize<List<LocalGroupDto>>(stored, JsonSerializerOptions.Web)!;
        if (op is "read" or "check" or "apply")
        {
            if (start.State != GroupStates.Ok) return Ok(start);
            var order = Arg("order") is { Length: > 0 } json ? JsonSerializer.Deserialize<GroupOrder>(json, JsonSerializerOptions.Web) : null;
            var steps = (order?.Wishes ?? []).SelectMany(w => groups.FirstOrDefault(g => g.Sid == w.Group) is { } g ? GroupPolicy.Plan(g, w.Allowed, order!.Managed, null) : []).ToList();
            if (op == "apply")
            {
                groups = [.. groups.Select(g => g with { Members = [.. g.Members.Where(m => !steps.Any(s => s.Group == g.Sid && s.Sid == m.Sid && s.Verdict == GroupVerdicts.Extra))] })];
                steps = [.. steps.Select(s => s.Verdict == GroupVerdicts.Extra ? s with { Done = true } : s)];
            }
            return Ok(new GroupReply(GroupStates.Ok, groups, steps));
        }
        var i = groups.FindIndex(g => g.Sid == Arg("group"));
        var name = Arg("name");
        switch (op)
        {
            case "member" when i >= 0:
                var sid = Arg("sid") is { Length: > 0 } known ? known : DemoAreas.Sid(Machine, 1 + Math.Abs(name.GetHashCode() % 8));
                groups[i] = groups[i] with { Members = Arg("add") == "1" ? [.. groups[i].Members, new(sid, name.Contains('\\') ? name : $@"{Machine.Name}\{name}", "user", GroupSources.Local)] : [.. groups[i].Members.Where(m => m.Sid != sid && m.Name != name)] };
                break;
            case "delete" when i >= 0: groups.RemoveAt(i); break;
            case "edit" when i >= 0: groups[i] = groups[i] with { Name = name.Length > 0 ? name : groups[i].Name, Comment = Arg("comment") }; break;
            case "create": groups.Add(new(Machine.Windows ? $"S-1-5-21-1-1-1-{1100 + groups.Count}" : $"gid:{1100 + groups.Count}", name, [], Arg("comment"))); break;
            default: return Missing();
        }
        return Ok(new GroupReply(GroupStates.Ok, groups));
    }

    private async Task<AgentActionResult> AdminAccountAsync(string op, string account, string id)
    {
        if (Machine.Has("dc")) return Ok(new AdminAccountReply(AdminAccountStates.DomainController));
        // Bekannt ist dem Gerät immer das Kennwort, das der Server für gültig hält.
        var stamp = op == "set" ? id : await World.WithAsync(db => db.AdminPasswords.Where(p => p.AgentId == agent && p.RemovedUtc == null && p.State == AdminPasswords.PasswordStates.Current).Select(p => p.Id.ToString()).FirstOrDefaultAsync());
        return Ok(new AdminAccountReply(AdminAccountStates.Ok, op == "set", false, stamp, null, account, DemoAreas.Sid(Machine, 5), new(true, false)));
    }

    // ---- Übriges ----
    private AgentActionResult Power(bool restart, string delay)
    {
        World.PowerOff(agent, restart);
        return Played(delay is "" or "0" ? restart ? "Neustart ausgelöst" : "Herunterfahren ausgelöst" : restart ? "Neustart angekündigt" : "Herunterfahren angekündigt");
    }

    private async Task<AgentActionResult> PatchStateAsync(bool hold)
    {
        await World.HealthAsync(agent, h => h with { UpdatesHeld = hold, WindowsUpdate = hold ? "blocked" : h.UpdatesHeld == true ? "ok" : h.WindowsUpdate });
        return new(true, hold ? "Automatische Updates von Windows sind aus." : "Automatische Updates von Windows sind wie vorher.");
    }

    /// <summary>In der Demo stimmt der Benutzer dem Neustart nach kurzer Zeit zu.</summary>
    private AgentActionResult PatchRestart(bool cancel, bool off)
    {
        if (cancel) { World.Unask(agent); return new(true, "Die Rückfrage ist abgesagt."); }
        var job = InstallId();
        var (alone, going) = (DemoLive.People(Machine).Count == 0, off ? "fährt herunter" : "startet neu");
        World.Ask(agent, job);
        World.Later(TimeSpan.FromSeconds(alone ? 5 : 20), async () =>
        {
            if (!World.Unask(agent, job)) return;
            await World.JobDoneAsync(agent, job, alone ? $"Niemand war angemeldet, das Gerät {going}." : off ? "Der Benutzer hat das Herunterfahren bestätigt." : "Der Benutzer hat neu gestartet.");
            World.PowerOff(agent, !off);
        });
        return new(true, alone ? $"Niemand ist angemeldet, das Gerät {going}." : "Der Benutzer wird gefragt.", AgentActions.JobPrefix + job);
    }

    private AgentActionResult Notice(string json)
    {
        if (JsonSerializer.Deserialize<NoticeDto>(json, JsonSerializerOptions.Web) is not { } notice) return Missing();
        var people = DemoLive.People(Machine).Where(p => p.State == SessionStates.Active && (notice.Accounts.Count == 0 || notice.Accounts.Contains(p.Account, StringComparer.OrdinalIgnoreCase))).ToList();
        List<NoticeStateDto> States(string state) => [.. people.Select(p => new NoticeStateDto(notice.Id, p.Account, p.Name, state, Now, Now))];
        World.Later(TimeSpan.FromSeconds(9), () => World.WithServicesAsync(async s =>
        {
            var db = s.GetRequiredService<BastionDbContext>();
            if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agent) is { } device) await s.GetRequiredService<NoticeService>().ReportAsync(db, device, States(NoticeStates.Confirmed), s.GetRequiredService<AuditLog>());
        }));
        return Ok(States(NoticeStates.Shown));
    }

    private async Task<AgentActionResult> TimeZoneAsync(string zone)
    {
        await World.WithAsync(db => db.Agents.Where(a => a.Id == agent).ExecuteUpdateAsync(s => s.SetProperty(a => a.TimeZone, zone)));
        return Played("Zeitzone geändert");
    }

    private async Task<AgentActionResult> ComputerNameAsync(string name)
    {
        await World.WithAsync(db => db.Agents.Where(a => a.Id == agent).ExecuteUpdateAsync(s => s.SetProperty(a => a.Hostname, a => a.SystemHostname == null ? name : a.Hostname).SetProperty(a => a.SystemHostname, a => a.SystemHostname == null ? null : name)));
        return Played($"Der Computer heißt jetzt „{name}“");
    }

    private AgentActionResult WakeOnLan(string macs)
    {
        foreach (var m in DemoMachine.All().Where(m => macs.Split(',').Any(x => x.Trim().Replace('-', ':').Equals(m.MacAddress, StringComparison.OrdinalIgnoreCase)))) World.Wake(m.Id);
        return Played("Weckruf gesendet");
    }

    private AgentActionResult Kill(string pid)
    {
        if (int.TryParse(pid, out var number)) World.Kill(agent, number);
        return Played("Prozess beendet");
    }

    private async Task<BitLockerStatusDto> BitLockerAsync()
    {
        if (!Machine.Windows || Machine.IsServer) return new("BitLocker ist auf diesem Gerät nicht installiert.", []);
        var on = await World.WithAsync(db => db.BitLockerKeys.AnyAsync(k => k.AgentId == agent && k.State == BitLockerStates.On));
        return new(null, [new("C:", "System", "system", on ? BitLockerStates.On : BitLockerStates.Off, on ? 100 : 0, on ? "XTS-AES 256" : null, EncryptIssue: on ? null : "In der Demo lässt sich BitLocker nur ansehen.")]);
    }

    private AgentActionResult NetScan(string op)
    {
        if (op == "start") World.Begin(agent, "scan", "");
        if (World.Current(agent, "scan") is not { } run) return new(true, "");
        var part = (Now - run.Started).TotalSeconds / 9;
        var scan = DemoNetworkDevices.Scan(Machine, run.Started, part >= 1 ? run.Started.AddSeconds(9) : null, run.Id);
        // Wie am echten Gerät: NetScanDto geht ohne Web-Schreibweise über die Leitung.
        return new(true, "", JsonSerializer.Serialize(part >= 1 ? scan : scan with { Percent = (int)(part * 100), Hosts = [.. scan.Hosts.Take((int)(scan.Hosts.Count * part))] }));
    }

    private AgentActionResult SpeedTest(string op, IReadOnlyDictionary<string, string> args)
    {
        if (op == "start") World.Begin(agent, "speed", $"{args.GetValueOrDefault("target")}|{args.GetValueOrDefault("single")}");
        if (World.Current(agent, "speed") is not { } run) return new(true, "");
        var (target, streams) = (run.Data.Split('|')[0], run.Data.EndsWith("|1", StringComparison.Ordinal) ? 1 : SpeedTestTargets.Streams);
        if (op == "stop") World.End(agent, "speed");
        var part = (Now - run.Started).TotalSeconds / 10;
        var down = (long)((Machine.IsServer ? 870 : 215) * 1_000_000L * (streams == 1 ? .7 : 1) * (.96 + run.Id[0] % 8 / 100.0));
        var test = new SpeedTestDto(run.Id, target, run.Started, null, part < .5 ? "download" : "upload", (int)Math.Min(99, part * 100), down, part < .5 ? null : down / 4, 11.4, down, down / 4, target == SpeedTestTargets.MLab ? "Frankfurt, DE" : null, null, streams, op == "stop");
        if (op == "stop") test = test with { FinishedUtc = Now, Down = null, Up = null };
        else if (part >= 1) test = test with { FinishedUtc = run.Started.AddSeconds(10), Percent = 100 };
        return new(true, "", DemoLive.Speed(test));
    }

    private static Tr064Answer Control(Tr064Command? command)
    {
        if (command?.Action != Tr064Actions.Backup) return new(Tr064Answer.Done, "Erledigt (in der Demo nur nachgespielt)");
        using var file = new MemoryStream();
        using (var zip = new GZipStream(file, CompressionLevel.Fastest)) zip.Write("**** Beispielsicherung aus der Demo ****\n"u8);
        return new(Tr064Answer.Done, "Sicherung erstellt", File: Convert.ToBase64String(file.ToArray()));
    }

    private AgentActionResult Walk(IReadOnlyDictionary<string, string> args)
    {
        if (args.GetValueOrDefault("op") != "start" || JsonSerializer.Deserialize<SnmpWalkOrder>(args.GetValueOrDefault("order") ?? "null") is not { } order) return new(true, "");
        World.Later(TimeSpan.FromSeconds(3), () => World.WithServicesAsync(async s => await s.GetRequiredService<SnmpWalks>().ReceiveAsync(agent, new(order.Id, order.Device, DemoNetworkDevices.Walk(order.Device, Now, order.Host), true), default)));
        return new(true, "Lesen gestartet");
    }

    private async Task<AgentActionResult> VulnScanAsync(string op, IReadOnlyDictionary<string, string> args)
    {
        if (op == "check")
            return Ok((JsonSerializer.Deserialize<List<VulnCheckRequestDto>>(args.GetValueOrDefault("items") ?? "[]", JsonSerializerOptions.Web) ?? []).Select(i => new VulnCheckDto(i.Key, VulnCheckDto.Confirmed, ["Eintrag am Gerät gefunden", $"Version {i.Version} stimmt überein"])).ToList());
        if (op == "start") World.Begin(agent, "vuln", "");
        if (op == "cancel") World.End(agent, "vuln");
        if (World.Current(agent, "vuln") is not { } run) return Ok(new VulnScanDto(false, 0));
        var part = (Now - run.Started).TotalSeconds / 12;
        if (part < 1) return Ok(new VulnScanDto(true, (int)(part * 210_000), Progress: part < .2 ? new(ScanProgressDto.Software, part * 5) : new(ScanProgressDto.Folders, (part - .2) / .8, Drive: "C:", FolderCount: (int)(part * 41_000))));
        World.End(agent, "vuln");
        var (software, files) = await World.WithAsync(async db => (await db.Agents.Where(a => a.Id == agent).Select(a => a.SoftwareJson).FirstOrDefaultAsync(), await db.VulnScans.Where(v => v.AgentId == agent).Select(v => v.FilesJson).FirstOrDefaultAsync()));
        return Ok(new VulnScanDto(false, 214_000, Now, JsonSerializer.Deserialize<List<SoftwareDto>>(software ?? "[]", JsonSerializerOptions.Web), JsonSerializer.Deserialize<List<FoundProgramDto>>(files ?? "[]", JsonSerializerOptions.Web)));
    }
}
