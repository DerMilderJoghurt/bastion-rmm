using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Hub, zu dem jeder Agent eine dauerhafte ausgehende Verbindung hält.</summary>
[Authorize(AuthenticationSchemes = AgentAuthenticationHandler.SchemeName)]
public sealed class AgentHub(
    BastionDbContext db,
    AgentConnectionTracker tracker,
    AgentUpdateOffers updateOffers,
    AgentToolCatalog toolCatalog,
    ToolReleases toolReleases,
    ScreenPackages screens,
    AgentSwitches switches,
    InstallQueues installs,
    Uninstalls uninstalls,
    DeviceArchive archive,
    OwnPackages.OwnOrders ownPackages,
    AuditLog audit,
    ConnectLauncher connect,
    PublicIpSettings publicIp,
    InterfaceSettings interfaces,
    RustDesk.RustDeskService rustDesk,
    Bastion.Server.Remote.RemoteRules remoteRules,
    Bastion.Server.Remote.RemoteSessionStore remoteSessions,
    BitLockerKeys bitLocker,
    OfficeVersions office,
    ExtensionCatalog extensions,
    PackageRepositories packages,
    Checks.CheckService checks,
    SpeedTests speedTests,
    LogRetention retention,
    ConfigBackups configBackups,
    Bastion.Server.Firewalls.OpnReader opnReader,
    AgentLogs agentLogs,
    Vulnerabilities.VulnScans vulnScans,
    Chat.ChatService chats,
    Notices.NoticeService notices,
    CustomFields.FieldScripts fieldScripts,
    Library.ScriptLauncher scriptLauncher,
    Commands.CommandSignals commandSignals,
    InventorySync sync,
    AutomaticReturn returns,
    Snmp.SnmpWalks snmpWalks,
    Customers.MaintenanceService maintenance,
    Patching.PatchService patching,
    RemovedAgents removed,
    Customers.PlaceDeletion places,
    Packages.PackageService programs,
    Packages.PackageKiosk kiosk,
    Workflows.WorkflowButtons buttons,
    WindowHome home,
    Jobs.JobService jobs,
    IHostApplicationLifetime lifetime,
    ILogger<AgentHub> logger) : Hub<IAgentHubClient>, IAgentHubServer
{
    private const int MaxText = 255;

    /// <summary>Sein Kunde oder Standort ist gelöscht, siehe <see cref="RemovedAgents"/>.</summary>
    private bool Removed => Context.User!.HasClaim(c => c.Type == RemovedAgents.Claim);
    private Guid AgentId => Guid.Parse(Context.User!.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value);

    /// <summary>Gruppenname, über den der Server später gezielt einen Agent anspricht.</summary>
    public static string GroupFor(Guid agentId) => $"agent:{agentId:N}";

    public override async Task OnConnectedAsync()
    {
        var id = AgentId;
        if (Removed)
        {
            // Erweiterungen und alles Weitere braucht er nicht mehr.
            await Clients.Caller.ServerInfo(extensions.ServerInfo with { Extensions = [] });
            if (await removed.ConnectedAsync(id)) await Clients.Caller.Uninstall();
            await base.OnConnectedAsync();
            return;
        }
        await archive.ConnectedAsync(id);
        tracker.Connected(id, Context);
        tracker.InventoryStarted(id, DateTimeOffset.UtcNow); // Nach dem Verbinden inventarisiert der Agent von sich aus.
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(id));
        await AvailabilityLog.OpenAsync(db, id, DateTimeOffset.UtcNow);

        var ip = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();
        var host = Context.GetHttpContext()?.Request is { } request ? Clip(ServerAddresses.HostOf(request), 300) : null;
        var now = DateTimeOffset.UtcNow;
        var back = await db.Agents.AsNoTracking().AnyAsync(a => a.Id == id && (a.ShutdownKind == ShutdownKind.Shutdown || a.ShutdownKind == ShutdownKind.Restart));
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            // Gleich danach meldet das Gerät den genauen Zeitpunkt, beim Schnellstart von Windows aber nicht.
            .SetProperty(a => a.StartedUtc, a => a.ShutdownKind == ShutdownKind.Shutdown || a.ShutdownKind == ShutdownKind.Restart ? now : a.StartedUtc)
            .SetProperty(a => a.LastSeenUtc, DateTimeOffset.UtcNow)
            .SetProperty(a => a.LastRemoteIp, ip)
            .SetProperty(a => a.ServerHost, host)
            .SetProperty(a => a.ShutdownKind, (string?)null)
            .SetProperty(a => a.ShutdownUtc, (DateTimeOffset?)null));

        logger.LogInformation("Agent {AgentId} verbunden von {Ip}{Boot}", id, ip, back ? ", das Gerät ist neu hochgefahren" : "");
        if (back) jobs.Booted(id);
        await Clients.Caller.ServerInfo(extensions.ServerInfo);

        // Gerät wurde zum Entfernen vorgemerkt, während es offline war: jetzt deinstallieren.
        if (await uninstalls.ConnectedAsync(id)) await Clients.Caller.Uninstall();
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var id = AgentId;
        if (Removed) { await base.OnDisconnectedAsync(exception); return; }
        tracker.Disconnected(id, Context.ConnectionId);
        // Nur schließen, wenn keine zweite Verbindung (z. B. beim schnellen Wiederverbinden) offen ist.
        // Beendet sich Bastion, bleibt der Zeitraum offen. Beim nächsten Start gilt er dann nicht als Ausfall des Geräts.
        if (!tracker.IsConnected(id) && !lifetime.ApplicationStopping.IsCancellationRequested)
            await AvailabilityLog.CloseAsync(db, id, DateTimeOffset.UtcNow);
        try { await StoreEarlyAsync(id); }
        catch (Exception ex) { logger.LogWarning(ex, "Agent {AgentId}: Ergebnisse von Checks nicht gespeichert", id); }
        logger.LogInformation("Agent {AgentId} getrennt", id);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task Heartbeat(HeartbeatDto heartbeat)
    {
        var id = AgentId;
        await db.Agents.Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenUtc, DateTimeOffset.UtcNow));
    }

    public Task ReportInventoryStarted()
    {
        tracker.InventoryStarted(AgentId, DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> CompareInventory(InventorySyncDto sums) => sync.CompareAsync(db, AgentId, sums, Context.ConnectionAborted);

    public async Task ReportInventory(InventoryDto inventory)
    {
        var id = AgentId;
        var now = DateTimeOffset.UtcNow;
        // Jeder Teil für sich: Lässt sich einer nicht speichern, bleiben die übrigen und die Verbindung erhalten (ab 0.52.1).
        // Eine Ausnahme von hier würde der Agent als Verbindungsfehler werten und sich alle paar Sekunden neu verbinden.
        var failed = new List<string>();
        var stored = new HashSet<string>();
        async Task Part(string name, Func<Task> save, string? section = null)
        {
            try
            {
                await save();
                if (section is not null) stored.Add(section);
            }
            catch (Exception ex) when (!Context.ConnectionAborted.IsCancellationRequested)
            {
                logger.LogError(ex, "Agent {AgentId}: Inventar-Teil {Part} nicht gespeichert", id, name);
                db.ChangeTracker.Clear();
                failed.Add(name);
            }
        }

        // Für den Änderungsverlauf: der Stand vor diesem Inventar.
        var facts = await FactsAsync(id);
        var version = Clip(inventory.AgentVersion, 64);
        var known = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.AgentVersion, a.InventorySumsJson }).FirstOrDefaultAsync();
        // Nur ein Teil für eine Karte am Gerät (ab 0.80.0): speichern und fertig, Angebote und Einstellungen kommen mit dem nächsten Inventar.
        var section = inventory.Sync?.Reason == InventoryReasons.Section;
        // Gleich nach dem Verbinden und beim Herunterfahren kommt nur ein Teil, was fehlt, bleibt dann stehen (Agent ab 0.78.0).
        var partial = inventory.Sync is { Sums.Count: 0 };
        // Nach einem Agent-Update meldet erst das vollständige Inventar, was der neue Agent anders ausliest.
        var agentUpdated = known?.AgentVersion != version || inventory.Sync is not null && InventorySync.Parse(known.InventorySumsJson).GetValueOrDefault(InventorySync.AgentMark) != version;

        var gaps = InventoryGaps.Of(inventory, partial);
        // Der gespeicherte Stand bleibt, wenn das Gerät nicht alles beantwortet hat und es schon einen gibt (ab 0.75.1).
        async Task<bool> KeptAsync(string section) => gaps.Contains(section) && await InventoryGaps.HasAsync(db, id, section);

        await Part("Grunddaten", async () =>
        {
            if (gaps.Contains(InventorySections.Details) && await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.OsDescription, a.CpuModel, a.TotalMemoryBytes }).FirstOrDefaultAsync() is { } was)
                inventory = InventoryGaps.Fill(inventory, was.OsDescription, was.CpuModel, was.TotalMemoryBytes);
            var before = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.Hostname, a.SystemHostname, a.AgentVersion, a.SiteId }).FirstOrDefaultAsync();
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
                // Ein eigener Name bleibt stehen, dann merkt sich Bastion den Computernamen daneben.
                .SetProperty(a => a.Hostname, a => a.SystemHostname == null ? Clip(inventory.Hostname) : a.Hostname)
                .SetProperty(a => a.SystemHostname, a => a.SystemHostname == null ? null : Clip(inventory.Hostname))
                .SetProperty(a => a.OsPlatform, Clip(inventory.OsPlatform, 32))
                .SetProperty(a => a.OsDescription, Clip(inventory.OsDescription))
                .SetProperty(a => a.OsVersion, Clip(inventory.OsVersion, 64))
                .SetProperty(a => a.Architecture, Clip(inventory.Architecture, 32))
                .SetProperty(a => a.CpuModel, Clip(inventory.CpuModel))
                .SetProperty(a => a.CpuCores, Math.Max(0, inventory.CpuCores))
                .SetProperty(a => a.TotalMemoryBytes, Math.Max(0, inventory.TotalMemoryBytes))
                .SetProperty(a => a.AgentVersion, Clip(inventory.AgentVersion, 64))
                .SetProperty(a => a.AgentRid, ClipOrNull(inventory.RuntimeIdentifier, 32))
                .SetProperty(a => a.SmallJson, SmallAgents.Write(inventory.Small))
                .SetProperty(a => a.OldAgentVersion, a => partial || section ? a.OldAgentVersion : ClipOrNull(inventory.OldAgent, 64))
                .SetProperty(a => a.LastSeenUtc, now));
            if (before is not null)
            {
                var target = AuditTarget.Device(id, before.SystemHostname is null ? Clip(inventory.Hostname) : before.Hostname, before.SiteId);
                if (before.AgentVersion.Length > 0 && before.AgentVersion != Clip(inventory.AgentVersion, 64))
                    await audit.WriteAsAsync(null, AuditLog.AgentActor, "agent.updated", target, $"{before.AgentVersion} → {Clip(inventory.AgentVersion, 64)}");
                if ((before.SystemHostname ?? before.Hostname) is { Length: > 0 } old && old != Clip(inventory.Hostname))
                    await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.rename", target, before.SystemHostname is null ? $"vorher {old}" : $"Computername {old} → {Clip(inventory.Hostname)}, eigener Name bleibt");
            }
        });

        if (inventory.Details is { } d) await Part("Systemangaben", async () =>
        {
            if (gaps.Contains(InventorySections.Details) && await db.Agents.AsNoTracking().Where(a => a.Id == id)
                .Select(a => new SystemDetailsDto(a.Manufacturer, a.Model, a.SerialNumber, a.Domain, a.DeviceType, null, a.BootTimeUtc, a.OsBuild, a.OsDisplayVersion, a.TimeZone, a.IsLaptop, a.AdOu, a.Virtualization)).FirstOrDefaultAsync() is { } was)
                d = InventoryGaps.Fill(d, was);
            if (DeviceTypes.Of(inventory.OsPlatform, inventory.Small?.System, d) is { } type) d = d with { DeviceType = type, IsLaptop = false };
            var start = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.StartedUtc, a.BootTimeUtc }).FirstOrDefaultAsync();
            var started = Checks.StartDelay.Started(start?.StartedUtc, start?.BootTimeUtc, d.BootTimeUtc, now);
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.StartedUtc, started)
                .SetProperty(a => a.Manufacturer, ClipOrNull(d.Manufacturer, 128))
                .SetProperty(a => a.Model, ClipOrNull(d.Model, 128))
                .SetProperty(a => a.SerialNumber, ClipOrNull(d.SerialNumber, 128))
                .SetProperty(a => a.Domain, ClipOrNull(d.Domain, 128))
                .SetProperty(a => a.DeviceType, DeviceTypes.IsNetwork(d.DeviceType) ? d.DeviceType : AgentEntity.Normalize(d.DeviceType))
                .SetProperty(a => a.BootTimeUtc, d.BootTimeUtc)
                .SetProperty(a => a.OsBuild, ClipOrNull(d.OsBuild, 64))
                .SetProperty(a => a.OsDisplayVersion, ClipOrNull(d.OsDisplayVersion, 64))
                .SetProperty(a => a.TimeZone, ClipOrNull(Assignments.ZoneNames.Of(d.TimeZone), 128))
                .SetProperty(a => a.IsLaptop, d.IsLaptop)
                .SetProperty(a => a.Virtualization, VirtualKinds.IsKnown(d.Virtualization) ? d.Virtualization : null)
                .SetProperty(a => a.AdOu, ClipOrNull(d.AdOu, 500)));
            // Letzter Benutzer bleibt stehen, wenn gerade niemand angemeldet ist.
            if (!string.IsNullOrWhiteSpace(d.LastUser))
                await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.LastUser, ClipOrNull(d.LastUser, 255))
                    .SetProperty(a => a.LastUserSeenUtc, now));
            if (started != start?.StartedUtc) { checks.Touch(); jobs.Booted(id); }
        });
        await Part("Ergebnisse von Checks", () => StoreEarlyAsync(id));
        if (inventory.Drives is { } drives && !await KeptAsync(InventorySections.Drives)) await Part("Laufwerke", async () =>
        {
            var list = drives.Take(32).Select(x => x with
            {
                Name = Clip(x.Name, 128), Label = ClipOrNull(x.Label, 128), Format = ClipOrNull(x.Format, 32),
            }).ToList();
            var json = System.Text.Json.JsonSerializer.Serialize(list);
            await DeviceChanges.ReplaceAsync(db, id, "drives_json", () => db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.DrivesJson, json)), list, DeviceChanges.CompareDrives, agentUpdated, now, default);
        }, InventorySections.Drives);

        if (inventory.Network is { } network) await Part("Netzwerkkarten", async () =>
        {
            if (DeviceTypes.IsRouter(inventory.Small?.System))
                network = [.. DeviceOverview.LanFirst(network, (inventory.Hardware ?? (await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.HardwareJson).FirstOrDefaultAsync() is { } hardware
                    ? System.Text.Json.JsonSerializer.Deserialize<HardwareDto>(hardware, System.Text.Json.JsonSerializerOptions.Web) : null))?.Adapters)];
            var json = System.Text.Json.JsonSerializer.Serialize(network.Take(16).Select(n => n with
            {
                Name = Clip(n.Name, 128), Mac = Clip(n.Mac, 17), IPv4 = n.IPv4.Take(8).Select(ip => Clip(ip, 15)).ToList(),
            }));
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.NetworkJson, json));
        }, InventorySections.Network);

        await Part("Änderungsverlauf", async () =>
        {
            if (facts is not null && await FactsAsync(id) is { } current) await DeviceChanges.AddAsync(db, id, DeviceChanges.CompareSystem(facts, current), agentUpdated: false, now, default);
            var last = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new { a.PublicIp, a.NetworkJson }).FirstOrDefaultAsync();
            await DeviceChanges.AddressesAsync(db, id, inventory.Network ?? (inventory.Sync is null || last?.NetworkJson is not { } cards ? [] : System.Text.Json.JsonSerializer.Deserialize<List<NetworkAdapterDto>>(cards) ?? []),
                DeviceOverview.PublicIpOf(Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString()) ?? last?.PublicIp, now, default);
        });

        if (inventory.Software is { } software && !await KeptAsync(AgentActions.Software)) await Part("Software", async () =>
        {
            var json = SoftwareStore.Serialize(software);
            await SnapshotStore.SaveAsync(db, id, AgentActions.Software, json, DateTimeOffset.UtcNow, agentUpdated: agentUpdated);
            if (inventory.Small is null) vulnScans.InventoryChanged(id, inventory.OsDescription + inventory.OsVersion, json);
        }, AgentActions.Software);
        // Neues Funktionsupdate bei unveränderter Software: Die Schwachstellen hängen trotzdem daran.
        else if (inventory.Small is null && facts is not null && (facts.Description != Clip(inventory.OsDescription) || facts.Version != Clip(inventory.OsVersion, 64)))
            await Part("Schwachstellen", async () =>
            {
                if (await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.SoftwareJson).FirstOrDefaultAsync() is { } json) vulnScans.InventoryChanged(id, inventory.OsDescription + inventory.OsVersion, json);
            });
        if (inventory.Services is { } services && !await KeptAsync(AgentActions.Services)) await Part("Dienste", async () =>
        {
            var json = SoftwareStore.Serialize(services);
            var at = DateTimeOffset.UtcNow;
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ServicesJson, json).SetProperty(a => a.ServicesUtc, at));
        }, AgentActions.Services);

        if (inventory.Users is { } localUsers && !await KeptAsync(AgentActions.LocalUsers)) await Part("Benutzer", async () =>
        {
            await SnapshotStore.SaveAsync(db, id, AgentActions.LocalUsers, SoftwareStore.Serialize(localUsers), DateTimeOffset.UtcNow, agentUpdated: agentUpdated);
        }, AgentActions.LocalUsers);

        if (inventory.Roles is { } roles) await Part("Rollen", async () =>
        {
            var json = SoftwareStore.Serialize(roles);
            var at = DateTimeOffset.UtcNow;
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.RolesJson, json).SetProperty(a => a.RolesUtc, at));
        }, AgentActions.Roles);

        // Stand der übrigen Reiter (Hyper-V, Terminalserver, Docker, Proxmox, Updates; ab 0.46.0).
        foreach (var (kind, output) in (inventory.Snapshots ?? new Dictionary<string, string>()).Take(SnapshotStore.MaxKinds))
        {
            if (await KeptAsync(kind)) continue;
            await Part(Clip(kind, 32), async () =>
            {
                if (output is null || output.Length > SnapshotStore.MaxFor(kind) || SnapshotStore.Normalize(kind, output) is not { } snapshot) return;
                await SnapshotStore.SaveAsync(db, id, kind, snapshot, DateTimeOffset.UtcNow);
                if (kind != AgentActions.Updates) return;
                // Der Zustand unten ist noch nicht überschrieben: Er nennt Schweregrad und Datum der eben installierten Updates.
                var before = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.HealthJson).FirstOrDefaultAsync();
                await UpdateEvents.RecordAsync(db, id, inventory.OsPlatform, snapshot, HealthStore.Parse(before) is { } old ? [.. old.OsUpdateList ?? [], .. old.OptionalUpdates ?? []] : null, now, retention.Limit(LogRetention.Updates, now));
                if (inventory.OsPlatform != "windows") return;
                await patching.LearnAsync(db, snapshot, Context.ConnectionAborted);
                await patching.OfferedAgainAsync(db, id, snapshot, Context.ConnectionAborted);
            }, kind);
        }

        if (!partial) await Part("Nicht gelesene Bereiche", () =>
        {
            var errors = SnapshotStore.Errors(inventory.SnapshotErrors);
            return db.Agents.Where(a => a.Id == id && (errors != null || a.InventoryErrorsJson != null)).ExecuteUpdateAsync(s => s.SetProperty(a => a.InventoryErrorsJson, errors));
        });

        if (inventory.BitLocker is { } volumes) await Part("BitLocker", () => bitLocker.SaveAsync(db, id, volumes, now));
        if (!partial) await Part("BitLocker-Hinweis", () =>
        {
            var issue = BitLockerIssue.Write(inventory.BitLockerIssue, now);
            return db.Agents.Where(a => a.Id == id && (issue != null || a.BitLockerIssueJson != null)).ExecuteUpdateAsync(s => s.SetProperty(a => a.BitLockerIssueJson, issue));
        });

        if (inventory.Hardware is { } hardware) await Part("Hardware", async () =>
        {
            if (gaps.Contains(InventorySections.Hardware)) hardware = InventoryGaps.Fill(hardware, await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.HardwareJson).FirstOrDefaultAsync());
            var json = SoftwareStore.Serialize(hardware);
            var at = DateTimeOffset.UtcNow;
            await DeviceChanges.ReplaceAsync(db, id, "hardware_json", () => db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.HardwareJson, json).SetProperty(a => a.HardwareUtc, a => section ? a.HardwareUtc ?? at : at)),
                System.Text.Json.JsonSerializer.Deserialize<HardwareDto>(json, System.Text.Json.JsonSerializerOptions.Web)!, DeviceChanges.CompareHardware, agentUpdated, at, default);
        }, InventorySections.Hardware);

        // Zuletzt, damit der Agent-Status auch zeigt, was hier nicht zu speichern war.
        if (inventory.Health is { } health) await Part("Zustand", async () =>
        {
            health = office.Apply(extensions.Known(health));
            var unsure = gaps.Contains(InventorySections.Security);
            var stored = health.AppUpdateList is not null && health.OsUpdates is not null && !unsure && !section ? null
                : await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.HealthJson).FirstOrDefaultAsync();
            health = PendingUpdates.KeepLast(health, HealthStore.Parse(stored));
            if (unsure && HealthStore.Parse(stored) is { } last) health = health with { Security = last.Security ?? health.Security, FailedServices = health.FailedServices ?? last.FailedServices };
            // Der Knopf an der Karte fragt nur den Zustand. Was der Agent dabei nicht nennt, gilt weiter.
            else if (section && HealthStore.Parse(stored) is { } known) health = InventoryGaps.Fill(health, known);
            await InstallErrors.CloseGoneAsync(db, id, health, now);
            var json = HealthStore.Serialize(health with
            {
                WindowsUpdate = ClipOrNull(health.WindowsUpdate, 32),
                RebootReasons = health.RebootReasons?.Take(8).Select(r => Clip(r, 64)).ToList(),
                FailedServices = health.FailedServices?.Take(50).Select(s => Clip(s, 256)).ToList(),
                Office = health.Office is { } o ? o with { Products = Clip(o.Products, 300), Version = Clip(o.Version, 32), Channel = ClipOrNull(o.Channel, 64), Architecture = ClipOrNull(o.Architecture, 8), Blocked = ClipOrNull(o.Blocked, 16) } : null,
                Extensions = health.Extensions?.Take(ExtensionCatalog.Max).Select(e => e with
                {
                    Id = Clip(e.Id, 16), Version = ClipOrNull(e.Version, 16), ToolVersion = ClipOrNull(e.ToolVersion, 32), Error = ClipOrNull(e.Error, 300), SelfUpdatedFrom = ClipOrNull(e.SelfUpdatedFrom, 32),
                }).ToList(),
                ProxmoxVersion = ClipOrNull(health.ProxmoxVersion, 32),
                Security = health.Security is { } sec ? sec with { Antivirus = (sec.Antivirus ?? []).Take(8).Select(a => a with { Name = Clip(a.Name, 100) }).ToList() } : null,
                Problems = AgentProblems.WithFailed(health.Problems, failed, now).Take(10).Select(p => p with
                {
                    Level = Clip(p.Level, 8), Source = Clip(p.Source, 64), Message = Clip(p.Message, 400), Count = Math.Max(0, p.Count),
                }).ToList(),
                OsUpdateList = Clipped(health.OsUpdateList),
                OptionalUpdates = Clipped(health.OptionalUpdates),
            });
            await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.HealthJson, json));
        });

        if (section)
        {
            await Part("Prüfsummen", () => sync.ForgetAsync(db, id, stored, Context.ConnectionAborted));
            if (failed.Count > 0) throw new HubException($"Bastion konnte nicht alles speichern: {string.Join(", ", failed)}");
            return;
        }

        // Nach Software und Zustand: Auch was jemand am Gerät selbst installiert hat, erledigt einen Installationsfehler.
        if (!partial && !gaps.Contains(AgentActions.Software) && !failed.Contains("Software")) await Part("Installationsfehler", () => InstallMatches.CloseAsync(db, id, now, ownPackages));

        // Erst jetzt, damit die Geräteseite beim Warten auf ein neues Inventar alle Teile vorfindet.
        if (inventory.Sync is { } sums && !partial) await Part("Prüfsummen", () => sync.StoredAsync(db, id, version, sums, stored, now, default));
        if (!partial) await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastInventoryUtc, now));
        tracker.InventoryFinished(id, DateTimeOffset.UtcNow);

        await switches.ReportedAsync(db, id, inventory.AgentVersion, inventory.RuntimeIdentifier, Context.ConnectionAborted);

        // Kommt der Agent nach einem Neustart wegen eines hängenden Updates zurück, soll er es gleich noch einmal versuchen statt erst nach seiner Pause.
        var lastUpdate = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.AgentUpdateJson).FirstOrDefaultAsync();
        var retry = AgentUpdateStatus.StuckFor(lastUpdate, inventory.AgentVersion, now) is { RestartUtc: { } restarted } && now - restarted < TimeSpan.FromMinutes(30);
        var offer = updateOffers.For(id, inventory.AgentVersion, inventory.RuntimeIdentifier, retry);
        if (offer is not null)
        {
            logger.LogInformation("Agent {AgentId}: Update von {Old} auf {New} angeboten", id, inventory.AgentVersion, offer.Version);
            await Clients.Caller.OfferUpdate(offer);
        }
        // Bei jedem Inventar neu: Kommt ein Desktop erst später dazu, meldet der Agent das gleich und bekommt den Bildschirmteil ohne Neustart.
        if (offer is null && inventory.Small is null && !AgentSwitch.IsOld(inventory.AgentVersion, inventory.RuntimeIdentifier) && screens.Offer(inventory.AgentVersion, inventory.RuntimeIdentifier) is { } screen
            && (inventory.OsPlatform == "macos" || HealthStore.Parse(await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.HealthJson).FirstOrDefaultAsync())?.Desktop == true))
            await Clients.Caller.OfferTools([screen]);
        if (offer is null && PackageRepositories.Supports(inventory.OsPlatform, inventory.AgentVersion) && await packages.ForAsync(db, id, Context.ConnectionAborted) is { } setup) await packages.SendAsync(Clients.Caller, id, setup);
        if (offer is null && SmallAgents.Measures(SmallAgents.Write(inventory.Small)) && Checks.CheckService.Supports(inventory.AgentVersion)) await Part("Checks", () => checks.SendAsync(db, Clients.Caller, id, Context.ConnectionAborted));
        var ui = await interfaces.ForAsync(db, id, Context.ConnectionAborted);
        if (offer is null && ui is not null) await Clients.Caller.ConfigureInterface(ui);
        var chat = offer is null && AgentFeatures.Supports(inventory.AgentVersion, AgentFeatures.ChatMinVersion) ? await chats.ConfigAsync(db, id, Context.ConnectionAborted) : null;
        if (chat is not null) await Clients.Caller.ConfigureChat(chat);
        // Nicht während eines Agent-Updates: Der Neustart würde eine Installation abbrechen.
        if (offer is null && await rustDesk.ForAsync(db, id, Context.ConnectionAborted) is { } rd) await Clients.Caller.ConfigureRustDesk(rd);

        // Eigene PCs von Technikern und PCs mit Agent-Fenster oder mit Frage und Meldung zur Fernwartung halten „Bastion Connect“ aktuell, Linux und macOS legen es für den ersten Link bereit.
        // Es steht vorn (ab 0.107.1): Es ist klein, und ohne es fehlen Symbol, Chat und Meldungen, solange PowerShell und ffmpeg laden. Beides in einem
        // Angebot, denn während eines Downloads übergeht der Agent ein weiteres. Nach einem Agent-Update kommt das Angebot mit dem nächsten Inventar.
        List<ToolOfferDto> tools = [];
        if (offer is null && (Bastion.Server.Remote.ConnectLauncher.NeedsProgramAhead(inventory.RuntimeIdentifier, inventory.AgentVersion) || ui is { Enabled: true } || chat is { Enabled: true } || await ShowsRemoteAsync(id) || await db.UserComputers.AnyAsync(c => c.AgentId == id)) && toolCatalog.Offer(AgentToolCatalog.Connect, inventory.RuntimeIdentifier) is { } tool)
            tools.Add(tool);
        if (offer is null) tools.AddRange(toolReleases.Offers(id, inventory.AgentVersion, inventory.RuntimeIdentifier, await db.Agents.Where(a => a.Id == id).Select(a => a.CreatedUtc).FirstOrDefaultAsync()));
        if (tools.Count > 0) await Clients.Caller.OfferTools(tools);

        if (publicIp.Enabled && AgentFeatures.Supports(inventory.AgentVersion, AgentFeatures.PublicIpMinVersion)
            && DeviceOverview.PublicIpOf(Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString()) is null)
            await Clients.Caller.FindPublicIp();
        if (!partial && inventory.Small?.Actions?.Contains(AgentActions.FirewallConfig) == true) configBackups.InventoryChanged(id);
        if (!partial && inventory.Small?.Actions?.Contains(AgentActions.OpnRead) == true) opnReader.InventoryChanged(id);
        if (offer is null && !partial && inventory.Small is null) await Part("Skripte eigener Felder", () => fieldScripts.RunAsync(db, id, Context.ConnectionAborted));
        // Zuletzt, denn danach verbindet sich der Agent neu. Nicht vor einem Agent-Update, das bräche ab.
        if (offer is null && !partial) returns.InventoryChanged(id);
    }

    public Task ReportFieldScripts(Guid run, IReadOnlyList<FieldScriptResultDto> results) => fieldScripts.ReportAsync(AgentId, run, results, Context.ConnectionAborted);

    public async Task ReportScript(ScriptResultDto result)
    {
        // Befehle aus Jobs, Skripte und KI-Befehle laufen auf demselben Weg.
        if (!await jobs.FinishScriptAsync(db, AgentId, result, Context.ConnectionAborted) && !await scriptLauncher.FinishAsync(AgentId, result, Context.ConnectionAborted)) await Commands.AiCommandService.FinishAsync(db, audit, commandSignals, AgentId, result, DateTimeOffset.UtcNow);
    }

    private Task<SystemFacts?> FactsAsync(Guid id)
        => db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => new SystemFacts(a.OsPlatform, a.OsDescription, a.OsVersion, a.OsDisplayVersion, a.OsBuild, a.SystemHostname ?? a.Hostname, a.Domain, a.CpuCores)).FirstOrDefaultAsync();

    private async Task<bool> ShowsRemoteAsync(Guid id)
        => await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id) is { } agent && AgentFeatures.HasRemoteDesktop(agent)
           && Bastion.Server.Remote.RemoteRules.Supports(agent) && await remoteRules.AccessAsync(db, agent, Context.ConnectionAborted) is var access && (access.Ask || access.Rule.Notice);

    /// <summary>Was Benutzer im Agent-Fenster auslösen, steht im Activity Feed (ab 0.54.0). Erlaubt hat es der Agent nach der Regel von hier.</summary>
    public async Task ReportInterfaceAction(string action, string account, string details, string? jobId)
    {
        var name = action switch
        {
            InterfaceActions.Inventory => "interface.inventory", InterfaceActions.ScanUpdates => "interface.updates.scan",
            InterfaceActions.InstallUpdates => "interface.updates.install", InterfaceActions.EndRemote => "interface.remote.end", _ => null,
        };
        var id = AgentId;
        if (name is null || jobId?.Length > 64 || await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is not { } agent) return;
        await audit.WriteAsAsync(null, AuditLog.AgentActor, name, agent, $"Benutzer am Gerät: {Clip(account, 200)}{(details is { Length: > 0 } ? ", " + Clip(details, 300) : "")}", jobId: jobId);
    }

    public Task<IReadOnlyList<KioskGroupDto>> KioskList() => kiosk.ListAsync(db, AgentId, Context.ConnectionAborted);

    public Task<string?> KioskStart(string account, int? session, Guid group, string package, string action) => kiosk.StartAsync(db, AgentId, Clip(account, 200), session, group, Clip(package, 200), Clip(action, 16), Context.ConnectionAborted);

    public Task<WindowHomeDto?> WindowHome(string account) => home.ForAsync(db, AgentId, Clip(account, ChatLimits.Account), Context.ConnectionAborted);

    public Task<string?> WindowReport(string account) => home.ReportAsync(db, AgentId, Clip(account, ChatLimits.Account), audit, Context.ConnectionAborted);

    public Task<string?> WindowRestart(string account, DateTimeOffset? at) => home.RestartAsync(db, AgentId, Clip(account, ChatLimits.Account), at, audit, Context.ConnectionAborted);

    public Task<IReadOnlyList<UserActionDto>> ActionList() => buttons.ListAsync(db, AgentId, Context.ConnectionAborted);

    public Task<string?> ActionStart(string account, Guid id, IReadOnlyDictionary<string, string> answers) => buttons.StartAsync(db, AgentId, Clip(account, 200), id, answers, Context.ConnectionAborted);

    public Task<ChatPageDto?> ChatMessages(string account, long after) => chats.PageAsync(db, AgentId, Clip(account, ChatLimits.Account), after, Context.ConnectionAborted);

    public Task ChatSeen(string account, long id, bool read) => chats.SeenAsync(db, AgentId, Clip(account, ChatLimits.Account), id, read, Context.ConnectionAborted);

    public Task ChatTyping(string account) => chats.UserTypesAsync(db, AgentId, Clip(account, ChatLimits.Account), Context.ConnectionAborted);

    public async Task<ChatWriteResult> ChatWrite(string account, string name, Guid id, string text)
    {
        var agentId = AgentId;
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId) is not { } agent) return new(false, "denied");
        var (result, started) = await chats.UserWritesAsync(db, agent, Clip(account, ChatLimits.Account), name, id, text, Context.ConnectionAborted);
        if (started) await audit.WriteAsAsync(null, AuditLog.AgentActor, "chat.start", agent, $"Benutzer am Gerät: {Clip(account, 200)}");
        return result;
    }

    /// <summary>Liegt hier, bis das Gerät nach dem Verbinden gesagt hat, wann es gestartet ist. Erst dann steht fest, ob die Ergebnisse zählen (ab 0.97.2).</summary>
    private const string Early = "checks.early";

    public Task ReportChecks(IReadOnlyList<CheckResultDto> results)
    {
        if (Context.Items.TryGetValue(Early, out var known) && known is null) return checks.StoreAsync(AgentId, results, Context.ConnectionAborted);
        if (known is not List<IReadOnlyList<CheckResultDto>> waiting) Context.Items[Early] = waiting = [];
        waiting.Add(results);
        // Kommt kein Inventar, sollen sie nicht ewig hier liegen.
        return waiting.Count < 20 ? Task.CompletedTask : StoreEarlyAsync(AgentId);
    }

    /// <summary>Der Agent hat sie schon als angekommen abgehakt und schickt sie nicht noch einmal. Deshalb bricht das Speichern nicht ab, wenn er sich dabei trennt.</summary>
    private async Task StoreEarlyAsync(Guid id)
    {
        Context.Items.TryGetValue(Early, out var known);
        Context.Items[Early] = null;
        foreach (var results in known as List<IReadOnlyList<CheckResultDto>> ?? []) await checks.StoreAsync(id, results, CancellationToken.None);
    }

    public Task ReportLive(CheckResultDto result) { checks.Show(AgentId, result); return Task.CompletedTask; }

    public Task ReportSensors(IReadOnlyList<SensorStateDto> sensors) => Bastion.Server.Sensors.SensorSchedule.StoreAsync(db, AgentId, sensors, DateTimeOffset.UtcNow, Context.ConnectionAborted);

    public Task ReportTools(IReadOnlyList<ToolStateDto> tools) => ToolReleases.StoreAsync(db, AgentId, tools, DateTimeOffset.UtcNow, Context.ConnectionAborted);

    public Task ReportInstallQueue(IReadOnlyList<InstallJobDto> jobs) { installs.Set(AgentId, jobs); return Task.CompletedTask; }

    public Task ReportSessions(DeviceSessionsDto sessions) => DeviceSessions.SaveAsync(db, AgentId, sessions, DateTimeOffset.UtcNow, Context.ConnectionAborted);

    public Task ReportGuests(GuestChangesDto changes) => Virtual.GuestReports.SaveAsync(db, AgentId, changes, DateTimeOffset.UtcNow, Context.ConnectionAborted);

    public async Task ReportNotices(IReadOnlyList<NoticeStateDto> states)
    {
        var id = AgentId;
        if (states is { Count: > 0 } && await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is { } agent) await notices.ReportAsync(db, agent, states, audit);
    }

    public async Task ReportAdminAccess(AdminAccessDto access)
    {
        var id = AgentId;
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is { } agent) await AdminPasswords.AdminPasswordService.ReportAccessAsync(db, audit, agent, access);
    }

    public async Task<bool> NoticeReply(Guid notice, string account, string name)
    {
        var id = AgentId;
        return await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is { } agent && await notices.ReplyAsync(db, agent, notice, Clip(account, ChatLimits.Account), name, audit, Context.ConnectionAborted);
    }

    public async Task ReportRemoteAnswer(Guid sessionId, string answer, string account)
    {
        var id = AgentId;
        var (action, text) = answer switch
        {
            RemoteAnswers.Accepted => ("remote.accepted", $"von {Clip(account, 200)}"),
            RemoteAnswers.Declined => ("remote.declined", $"von {Clip(account, 200)}"),
            RemoteAnswers.TimeoutConnected => ("remote.accepted", $"keine Antwort von {Clip(account, 200)}, nach Ablauf der Zeit verbunden"),
            RemoteAnswers.TimeoutDeclined => ("remote.declined", $"keine Antwort von {Clip(account, 200)}"),
            RemoteAnswers.NobodyConnected => ("remote.accepted", "niemand angemeldet, ohne Frage verbunden"),
            RemoteAnswers.NobodyDeclined => ("remote.declined", "niemand angemeldet"),
            RemoteAnswers.Failed => ("remote.declined", "die Frage ließ sich nicht anzeigen"),
            // Was der Techniker selbst macht (ab 0.113.0). Der Agent meldet es, weil der Server in eine verschlüsselte Fernwartung nicht hineinsieht.
            RemoteAnswers.InputLocked => ("remote.inputlock", ""),
            RemoteAnswers.InputFree => ("remote.inputfree", Clip(account, 200)),
            RemoteAnswers.RecordStarted => ("remote.record.start", ""),
            RemoteAnswers.RecordStopped => ("remote.record.stop", ""),
            _ => ("", ""),
        };
        // Nur für eine eigene, laufende Sitzung, sonst könnte ein Gerät beliebige Einträge schreiben.
        if (action.Length == 0 || remoteSessions.FindRecent(sessionId) is not { } session || session.AgentId != id || await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is not { } agent) return;
        if (answer is RemoteAnswers.InputLocked or RemoteAnswers.InputFree or RemoteAnswers.RecordStarted or RemoteAnswers.RecordStopped)
            await audit.WriteAsAsync(session.UserId, session.RequestedBy, action, agent, text);
        else await audit.WriteAsAsync(null, AuditLog.AgentActor, action, agent, $"Techniker: {session.RequestedBy}, {text}");
    }

    public async Task ReportRustDesk(RustDeskStatusDto status)
    {
        if (await RustDesk.RustDeskService.ReportAsync(db, AgentId, status, Context.ConnectionAborted) && await rustDesk.ForAsync(db, AgentId, Context.ConnectionAborted) is { } next)
            await Clients.Caller.ConfigureRustDesk(next);
    }

    public async Task ReportPublicIp(string ip)
    {
        if (!publicIp.Enabled || DeviceOverview.PublicIpOf(ip) is not { } address || address.Contains(':')) return;
        var id = AgentId;
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.PublicIp, address));
    }

    /// <summary>Wie weit ein Agent-Update ist (ab 0.59.0), für die Seite „Agent-Version“. Nur Fehler kommen in den Activity Feed, der Erfolg steht dort über das Inventar.</summary>
    public async Task ReportAgentUpdate(AgentUpdateReportDto report)
    {
        if (!AgentUpdateStage.All.Contains(report.Stage) || !UpdateSignature.IsValidVersion(report.Version) || report.Version.Length > 64) return;
        var id = AgentId;
        var status = new AgentUpdateStatus(report.Version, report.Stage, ClipOrNull(report.Message, 500), DateTimeOffset.UtcNow);
        var before = AgentUpdateStatus.Parse(await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.AgentUpdateJson).FirstOrDefaultAsync());
        if (before?.Version == report.Version) status = status with { RestartUtc = before.RestartUtc };
        var json = status.ToJson();
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.AgentUpdateJson, json));
        logger.LogInformation("Agent {AgentId}: Update auf {Version}, Schritt {Stage}", id, report.Version, report.Stage);
        if (status.Failed && await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is { } agent)
            await audit.WriteAsAsync(null, AuditLog.AgentActor, report.Stage == AgentUpdateStage.RolledBack ? "agent.update.rollback" : "agent.update.failed", agent,
                $"{agent.AgentVersion} → {report.Version}", error: status.Message ?? "Unbekannter Fehler");
    }

    /// <summary>Der Wächter des Agents (ab 0.84.0). Jeder Eingriff kommt einmal in den Activity Feed, auch wenn der Agent ihn nach einem Abbruch noch einmal schickt.</summary>
    public async Task ReportGuard(GuardReportDto report)
    {
        var id = AgentId;
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is not { } agent) return;
        var (state, added) = AgentGuardState.Next(AgentGuardState.Parse(agent.GuardJson), report, DateTimeOffset.UtcNow);
        if (state is null) return;
        var json = state.ToJson();
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.GuardJson, json));
        foreach (var e in added) await audit.WriteAsAsync(null, AuditLog.AgentActor, "agent.guard", agent, AgentGuardState.Sentence(e));
    }

    /// <summary>Das Gerät fährt kontrolliert herunter, startet neu (ab 0.47.0) oder der Agent wird dort deinstalliert (ab 0.66.0): kein Ausfall.</summary>
    public async Task ReportShutdown(string kind)
    {
        if (kind is not (ShutdownKind.Shutdown or ShutdownKind.Restart or ShutdownKind.Removed)) return;
        var id = AgentId;
        // Angefordert und schon gemeldet: Das Ergebnis kommt eigens, wenn der Agent wirklich weg ist.
        if (kind == ShutdownKind.Removed && await db.Agents.AnyAsync(a => a.Id == id && a.RemovalRequestedUtc != null && a.UninstallStartedUtc != null))
        {
            logger.LogInformation("Agent {AgentId} beendet sich für die Deinstallation", id);
            return;
        }
        var now = DateTimeOffset.UtcNow;
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.ShutdownKind, kind).SetProperty(a => a.ShutdownUtc, now).SetProperty(a => a.LastSeenUtc, now));
        logger.LogInformation("Agent {AgentId} kündigt an: {Kind}", id, kind);
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is { } agent)
        {
            await audit.WriteAsAsync(null, AuditLog.AgentActor, kind switch { ShutdownKind.Restart => "agent.restarting", ShutdownKind.Removed => "agent.uninstalled", _ => "agent.shutdown" }, agent);
            if (kind == ShutdownKind.Restart) await maintenance.RestartingAsync(db, agent, CancellationToken.None);
        }
    }

    public async Task ConnectProgramWanted()
    {
        var id = AgentId;
        if (await db.Agents.AnyAsync(a => a.Id == id && a.OsPlatform == "windows" && a.Architecture == "x64", Context.ConnectionAborted)
            && toolCatalog.Offer(AgentToolCatalog.Connect, "win-x64") is { } tool) await Clients.Caller.OfferTools([tool]);
    }

    public Task<AgentLogReply> StoreLog(AgentLogPart? part) => agentLogs.StoreAsync(db, AgentId, part, Context.ConnectionAborted);

    public Task<ConnectLinkInfo?> ConnectLinkOpened(string ticket) => connect.OpenedAsync(ticket, AgentId, db, Context.ConnectionAborted);

    public Task<OwnComputerClaimDto> ClaimOwnComputer(string account) => OwnComputers.ClaimAsync(db, audit, logger, AgentId, account, Context.ConnectionAborted);

    public Task ConnectLinkAnswered(string ticket, string? account, string? error) => connect.AnsweredAsync(ticket, account, error, AgentId, db, audit);

    public Task<UninstallTicketDto?> UninstallStarted() => Removed ? removed.StartAsync(AgentId) : uninstalls.StartAsync(AgentId);

    /// <summary>Agents vor 0.95.0 melden nur, dass sie anfangen.</summary>
    public async Task ConfirmUninstall()
    {
        var id = AgentId;
        if (Removed) { await removed.ConfirmAsync(id); return; }
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.RemovalRequestedUtc != null);
        // Nur löschen, wenn das Entfernen wirklich angefordert war.
        var deleted = await db.Agents.Where(a => a.Id == id && a.RemovalRequestedUtc != null).ExecuteDeleteAsync();
        if (deleted == 0) return;
        logger.LogInformation("Agent {AgentId} deinstalliert sich, Gerät entfernt", id);
        if (agent is not null) await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.uninstalled", agent);
        await places.FinishAsync(CancellationToken.None);
    }

    public Task ReportNetworkScan(NetScanDto scan) => Discovery.NetworkScans.SaveAsync(db, AgentId, scan, Context.ConnectionAborted);

    public Task ReportSpeedTest(SpeedTestDto test) => speedTests.SaveAsync(db, AgentId, test, Context.ConnectionAborted);

    public Task<bool> ReportSnmpWalk(SnmpWalkPart part) => snmpWalks.ReceiveAsync(AgentId, part, Context.ConnectionAborted);

    /// <summary>Ergebnis eines Auftrags, der im Hintergrund lief (Installation, Updates): im Activity Feed nachtragen.</summary>
    public async Task ReportJobResult(JobResultDto result)
    {
        if (string.IsNullOrEmpty(result.JobId) || result.JobId.Length > 64) return;
        await audit.CompleteJobAsync(AgentId, result.JobId, result.Ok, Clip(result.Message, 1000));
        await PackageTakeovers.FinishAsync(db, AgentId, result.JobId, result.Ok, Clip(result.Message, 1000));
        await Queue.ActionQueue.CompleteAsync(db, AgentId, result.JobId, result.Ok, Clip(result.Message, 1000));
        await patching.CompleteAsync(db, AgentId, result, Context.ConnectionAborted);
        await programs.CompleteAsync(db, AgentId, result, Context.ConnectionAborted);
        await jobs.CompleteAsync(db, AgentId, result with { Message = Clip(result.Message, 1000) }, Context.ConnectionAborted);
    }

    /// <summary>Ausgang einer Installation, Aktualisierung oder Deinstallation für „Installationsfehler“ (ab 0.76.1).</summary>
    public async Task ReportInstall(InstallReportDto report)
    {
        await InstallErrors.SaveAsync(db, AgentId, report, DateTimeOffset.UtcNow, Context.ConnectionAborted);
        await patching.ReportAsync(db, AgentId, report, Context.ConnectionAborted);
        await programs.ReportAsync(db, AgentId, report, Context.ConnectionAborted);
        await jobs.ReportAsync(db, AgentId, report, Context.ConnectionAborted);
    }

    private static List<UpdateDto>? Clipped(IReadOnlyList<UpdateDto>? updates) => updates?.Take(PendingUpdates.MaxSystem).Select(u => u with
    {
        Id = Clip(u.Id, 128), Title = Clip(u.Title, 300), Kb = ClipOrNull(u.Kb, 32), Category = ClipOrNull(u.Category, 100), Severity = ClipOrNull(u.Severity, 32), Categories = ClipOrNull(u.Categories, 1000), DriverClass = ClipOrNull(u.DriverClass, 100),
    }).ToList();

    private static string? ClipOrNull(string? value, int max)
        => string.IsNullOrWhiteSpace(value) ? null : Clip(value.Trim(), max);

    internal static string Clip(string? value, int max = MaxText)
        => string.IsNullOrEmpty(value) ? "" : value.Length <= max ? value : value[..max];
}
