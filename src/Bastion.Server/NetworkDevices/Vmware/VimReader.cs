using System.Globalization;
using System.Xml.Linq;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices.Vmware;

using Row = Dictionary<string, object?>;

/// <summary>Liest einen ESXi-Host oder ein vCenter ganz aus und macht daraus die Tabellen aus <see cref="ServerServices.Vmware"/>.</summary>
public static class VimReader
{
    private const int MaxLayouts = 300, MaxEvents = 500, MaxSnapshotDepth = 40;
    /// <summary>Ab so viel belegtem Platz meldet Bastion einen Datenspeicher selbst, wenn es kein vCenter gibt.</summary>
    public const double StoreWarn = 80, StoreBad = 90;
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Aufrufe mit Namen, damit nirgends Nummern stehen.</summary>
    private sealed class Batch(VimAbout about)
    {
        private readonly List<string> _names = [];
        public List<RestCall> Calls { get; } = [];
        public VimAbout About => about;
        public Batch Add(string name, RestCall? call) { if (call is not null) { _names.Add(name); Calls.Add(call); } return this; }
        public VimReply Reply(VimAnswer answer, string name) => _names.IndexOf(name) is >= 0 and var i ? answer.Reply(i) : new(null, "Missing", null);
        public List<VimObject> Objects(VimAnswer answer, string name) => Vim.Objects(Reply(answer, name));
    }

    /// <summary>Führt Aufrufe am Host aus.</summary>
    public delegate Task<VimAnswer> Caller(Func<VimAbout, IReadOnlyList<RestCall>> calls);

    /// <param name="before">Letzter Stand: Daraus kommen Beginn und Bestätigung der Alarme, die Bastion selbst bildet.</param>
    /// <returns>Der Stand oder warum es ihn nicht gibt.</returns>
    public static async Task<(ServiceStateDto? State, VimAnswer Answer)> ReadAsync(Caller call, ServiceStateDto? before, DateTimeOffset now)
    {
        Batch? main = null;
        var answer = await call(about => (main = Questions(about, now)).Calls);
        if (main is null || answer.Replies.Count == 0) return (null, answer with { Problem = answer.Problem ?? "Der Host hat nichts geantwortet." });
        var hosts = main.Reply(answer, "hosts");
        if (!hosts.Ok) return (null, answer with { Problem = hosts.Problem });
        var read = new Reading(main.About, before, now)
        {
            Hosts = Vim.Objects(hosts), Vms = [.. main.Objects(answer, "vms").Where(v => v.Yes("config.template") != true)], Stores = main.Objects(answer, "stores"), Networks = [.. main.Objects(answer, "networks"), .. main.Objects(answer, "portgroups")],
            Places = [.. main.Objects(answer, "folders"), .. main.Objects(answer, "centers"), .. main.Objects(answer, "clusters"), .. main.Objects(answer, "switches")], Root = main.Objects(answer, "root").FirstOrDefault(), License = main.Objects(answer, "license").FirstOrDefault(),
            Roles = main.Objects(answer, "roles").FirstOrDefault(), Tasks = main.Objects(answer, "tasks"), Clock = main.Reply(answer, "clock"), User = answer.User ?? "",
            Events = [.. new[] { "error", "warning", "done" }.Select(level => (level, main.Reply(answer, "events." + level)))],
        };
        var layouts = read.Vms.Where(v => v["snapshot"] is not null).Select(v => v.Ref).Take(MaxLayouts).ToList();
        var states = read.Root?.List("triggeredAlarmState").ToList() ?? [];
        var alarms = states.Select(s => VimRef.Of(s.Kid("alarm"))).OfType<VimRef>().Distinct().ToList();
        if (layouts.Count + alarms.Count > 0)
        {
            Batch? more = null;
            var second = await call(about => (more = new Batch(about).Add("layouts", layouts.Count > 0 ? Vim.Get(about, Vim.Props("VirtualMachine", "layoutEx"), layouts) : null).Add("alarms", alarms.Count > 0 ? Vim.Get(about, Vim.Props("Alarm", "info.name", "info.description"), alarms) : null)).Calls);
            if (more is not null) (read.Layouts, read.Alarms) = (more.Objects(second, "layouts").ToDictionary(o => o.Id), more.Objects(second, "alarms").ToDictionary(o => o.Id));
        }
        foreach (var (name, table) in new[] { ("vms", "vms"), ("stores", "stores"), ("networks", "networks"), ("root", "alarms"), ("events.warning", "events") })
            if (main.Reply(answer, name) is { Ok: false, Problem: { } why } && (table != "alarms" || read.About.VCenter)) read.Errors[table] = why;
        return (read.Build(), answer);
    }

    private static Batch Questions(VimAbout a, DateTimeOffset now)
    {
        var batch = new Batch(a)
            .Add("hosts", Vim.Tree(a, Vim.Props("HostSystem", "name", "summary.hardware", "summary.quickStats", "summary.managementServerIp", "runtime.connectionState", "runtime.powerState", "runtime.inMaintenanceMode", "runtime.bootTime", "runtime.healthSystemRuntime", "configIssue", "config.product",
                "config.dateTimeInfo", "config.service", "config.lockdownMode", "config.network.pnic", "config.network.vswitch", "config.network.portgroup", "config.network.vnic", "hardware.systemInfo", "hardware.biosInfo", "vm", "parent")))
            .Add("vms", Vim.Tree(a, Vim.Props("VirtualMachine", "name", "parent", "config.uuid", "config.template", "config.guestFullName", "config.version", "config.annotation", "config.hardware.numCPU", "config.hardware.memoryMB", "summary.quickStats", "summary.storage", "guest.hostName", "guest.ipAddress",
                "guest.guestFullName", "guest.toolsRunningStatus", "guest.toolsVersionStatus2", "guest.disk", "guest.net", "runtime.powerState", "runtime.connectionState", "runtime.bootTime", "runtime.host", "runtime.question", "runtime.consolidationNeeded", "runtime.maxCpuUsage", "snapshot", "datastore", "network"), 70))
            .Add("stores", Vim.Tree(a, Vim.Props("Datastore", "name", "summary", "host", "vm")))
            .Add("networks", Vim.Tree(a, Vim.Props("Network", "name", "summary.accessible", "host", "vm")))
            .Add("root", Vim.Get(a, Vim.Props(a.Root.Type, "triggeredAlarmState", "effectiveRole"), [a.Root]))
            .Add("clusters", Vim.Tree(a, Vim.Props("ComputeResource", "name", "host")))
            .Add("license", a.Licenses is { } l ? Vim.Get(a, Vim.Props(l.Type, "licenses", "evaluation"), [l]) : null)
            .Add("roles", a.Rights is { } r ? Vim.Get(a, Vim.Props(r.Type, "roleList"), [r]) : null)
            .Add("tasks", a.Tasks is { } t ? Vim.Via(a, Vim.Props("Task", "info"), t, "recentTask") : null)
            .Add("clock", Vim.Call("CurrentTime", new("ServiceInstance", "ServiceInstance")));
        if (a.VCenter)
            batch.Add("folders", Vim.Tree(a, Vim.Props("Folder", "name", "parent"))).Add("centers", Vim.Tree(a, Vim.Props("Datacenter", "name", "parent"))).Add("switches", Vim.Tree(a, Vim.Props("DistributedVirtualSwitch", "name")))
                .Add("portgroups", Vim.Tree(a, Vim.Props("DistributedVirtualPortgroup", "name", "summary.accessible", "host", "vm", "config.distributedVirtualSwitch", "config.defaultPortConfig")));
        if (a.Events is { } e)
        {
            var from = $"<time><beginTime>{Vim.Time(now.AddDays(-14))}</beginTime></time>";
            foreach (var level in new[] { "error", "warning" }) batch.Add("events." + level, Vim.Call("QueryEvents", e, $"<filter>{from}<category>{level}</category></filter>", 45, RestCalls.MaxBytes));
            batch.Add("events.done", Vim.Call("QueryEvents", e, $"<filter>{from}{string.Concat(Notable.Keys.Select(k => $"<eventTypeId>vim.event.{k}</eventTypeId>"))}</filter>", 45, RestCalls.MaxBytes));
        }
        return batch;
    }

    /// <summary>Ereignisse, die auch ohne Warnung wichtig sind.</summary>
    private static readonly Dictionary<string, string> Notable = new()
    {
        ["VmPoweredOnEvent"] = "VM gestartet", ["VmPoweredOffEvent"] = "VM ausgeschaltet", ["VmSuspendedEvent"] = "VM angehalten", ["VmResettingEvent"] = "VM hart neu gestartet", ["VmGuestShutdownEvent"] = "VM fährt herunter", ["VmGuestRebootEvent"] = "VM startet neu", ["VmCreatedEvent"] = "VM angelegt",
        ["VmRemovedEvent"] = "VM gelöscht", ["VmRenamedEvent"] = "VM umbenannt", ["VmReconfiguredEvent"] = "VM geändert", ["VmMigratedEvent"] = "VM verschoben", ["DrsVmMigratedEvent"] = "VM vom Cluster verschoben", ["EnteredMaintenanceModeEvent"] = "Host in Wartung", ["ExitMaintenanceModeEvent"] = "Host wieder in Betrieb",
        ["HostShutdownEvent"] = "Host heruntergefahren", ["BadUsernameSessionEvent"] = "Falsche Anmeldung", ["PermissionAddedEvent"] = "Recht vergeben", ["PermissionUpdatedEvent"] = "Recht geändert", ["PermissionRemovedEvent"] = "Recht entzogen", ["AccountCreatedEvent"] = "Benutzer angelegt", ["AccountRemovedEvent"] = "Benutzer gelöscht",
    };

    private static readonly Dictionary<string, string> TaskNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VirtualMachine.powerOn"] = "VM starten", ["VirtualMachine.powerOff"] = "VM ausschalten", ["VirtualMachine.reset"] = "VM hart neu starten", ["VirtualMachine.suspend"] = "VM anhalten", ["VirtualMachine.createSnapshot"] = "Snapshot erstellen", ["vm.Snapshot.remove"] = "Snapshot löschen", ["vm.Snapshot.revert"] = "Auf Snapshot zurücksetzen",
        ["VirtualMachine.revertToCurrentSnapshot"] = "Auf Snapshot zurücksetzen", ["VirtualMachine.removeAllSnapshots"] = "Alle Snapshots löschen", ["VirtualMachine.consolidateDisks"] = "Snapshot-Dateien zusammenführen", ["VirtualMachine.upgradeTools"] = "VMware Tools aktualisieren", ["VirtualMachine.migrate"] = "VM verschieben",
        ["VirtualMachine.relocate"] = "VM verschieben", ["VirtualMachine.clone"] = "VM kopieren", ["VirtualMachine.reconfigure"] = "VM ändern", ["VirtualMachine.destroy"] = "VM löschen", ["HostSystem.enterMaintenanceMode"] = "Host in Wartung nehmen", ["HostSystem.exitMaintenanceMode"] = "Wartung beenden",
        ["HostSystem.reboot"] = "Host neu starten", ["HostSystem.shutdown"] = "Host herunterfahren",
    };

    private static readonly Dictionary<string, (string Name, string Table)> Kinds = new()
    {
        ["VirtualMachine"] = ("VM", "vms"), ["HostSystem"] = ("Host", "hosts"), ["Datastore"] = ("Datenspeicher", "stores"), ["ClusterComputeResource"] = ("Cluster", ""), ["ComputeResource"] = ("Host", ""), ["Datacenter"] = ("Rechenzentrum", ""), ["Folder"] = ("Ordner", ""), ["Network"] = ("Netzwerk", "networks"),
        ["DistributedVirtualPortgroup"] = ("Netzwerk", "networks"), ["VmwareDistributedVirtualSwitch"] = ("Switch", ""), ["DistributedVirtualSwitch"] = ("Switch", ""), ["ResourcePool"] = ("Ressourcenpool", ""), ["VirtualApp"] = ("vApp", ""), ["StoragePod"] = ("Datenspeicher-Cluster", ""),
    };

    /// <summary>Alles, was gelesen wurde, und wie daraus Zeilen werden.</summary>
    private sealed class Reading(VimAbout about, ServiceStateDto? before, DateTimeOffset now)
    {
        public VimAbout About => about;
        public required List<VimObject> Hosts { get; init; }
        public required List<VimObject> Vms { get; init; }
        public required List<VimObject> Stores { get; init; }
        public required List<VimObject> Networks { get; init; }
        public required List<VimObject> Places { get; init; }
        public required List<VimObject> Tasks { get; init; }
        public VimObject? Root { get; init; }
        public VimObject? License { get; init; }
        public VimObject? Roles { get; init; }
        public required VimReply Clock { get; init; }
        public required string User { get; init; }
        public required IReadOnlyList<(string Level, VimReply Reply)> Events { get; init; }
        public Dictionary<string, VimObject> Layouts { get; set; } = [];
        public Dictionary<string, VimObject> Alarms { get; set; } = [];
        public Dictionary<string, string> Errors { get; } = [];

        private readonly Dictionary<string, string> _names = [];
        private readonly Dictionary<string, double> _snapBytes = [];
        private long At => now.ToUnixTimeMilliseconds();
        private bool Several => Hosts.Count > 1 || about.VCenter;
        private string Name(VimRef? r) => r is { } known ? _names.GetValueOrDefault(known.Id) ?? "" : "";

        public ServiceStateDto Build()
        {
            foreach (var o in Hosts.Concat(Vms).Concat(Stores).Concat(Networks).Concat(Places)) _names[o.Id] = Uri.UnescapeDataString(Vim.Clean(o.Text("name")));
            var tables = new Dictionary<string, List<Row>>();
            tables["hosts"] = [.. Hosts.Select(Host)];
            tables["snapshots"] = [.. Vms.SelectMany(Snapshots)];
            tables["vms"] = [.. Vms.Select(v => Vm(v, tables["snapshots"].Count(s => (string?)s["vmId"] == v.Id)))];
            tables["stores"] = [.. Stores.Select(Store)];
            tables["networks"] = Nets();
            tables["hardware"] = [.. Hosts.SelectMany(Sensors)];
            tables["events"] = EventRows();
            tables["alarms"] = about.VCenter ? [.. (Root?.List("triggeredAlarmState") ?? []).Select(Alarm).OfType<Row>()] : OwnAlarms(tables);
            tables[ServerServices.RunTable.Key] = [.. Tasks.Select(Run).OfType<Row>()];
            var facts = Facts(tables["hosts"]);
            // Darf der Benutzer nur ansehen, sagt Bastion das gleich und nicht erst nach dem Klick.
            if (facts.GetValueOrDefault("canChange") is false)
                foreach (var table in new[] { "vms", "snapshots", "stores", "hosts" }.Append(about.VCenter ? "alarms" : "")) foreach (var row in tables.GetValueOrDefault(table) ?? []) row["locked"] = "Der Benutzer, mit dem sich Bastion hier anmeldet, darf nur ansehen.";
            foreach (var table in tables.Values) foreach (var row in table) foreach (var empty in row.Where(v => v.Value is null or "").Select(v => v.Key).ToList()) row.Remove(empty);
            return new(facts.Where(f => f.Value is not null and not "").ToDictionary(), tables, null, Errors.Count > 0 ? Errors : null);
        }

        // ---- Angaben ----
        private Row Facts(List<Row> hosts)
        {
            var facts = new Row { ["vcenter"] = about.VCenter, ["several"] = Several, ["instance"] = about.VCenter ? about.Uuid : null, ["product"] = about.Product, ["version"] = about.Version, ["build"] = about.Build, ["api"] = about.Api, ["user"] = User, ["hosts"] = (long)Hosts.Count };
            if (Vim.Time(Clock.Values.FirstOrDefault()) is { } clock) facts["drift"] = Math.Round((clock - At) / 1000.0);
            var (role, may) = Rights();
            (facts["role"], facts["canChange"], facts["canAck"]) = (role, may is null ? null : may.Contains("VirtualMachine.Interact.PowerOn") || may.Contains("VirtualMachine.State.CreateSnapshot"), may?.Contains("Alarm.Acknowledge"));
            var licenses = License?.List("licenses").ToList() ?? [];
            // Den Schlüssel selbst speichert Bastion nicht.
            var names = licenses.Select(l => l.Text("name")).OfType<string>().Distinct().ToList();
            facts["license"] = names.Count > 0 ? InsightBuilder.Names(names) : null;
            facts["free"] = licenses.Any(l => l.Text("editionKey") is { } key && (key.StartsWith("esxBasic", StringComparison.OrdinalIgnoreCase) || key.StartsWith("esxHypervisor", StringComparison.OrdinalIgnoreCase)));
            var ends = licenses.SelectMany(l => l.Kids("properties")).Where(p => p.Text("key") == "expirationDate").Select(p => p.Time("value")).OfType<long>().ToList();
            if (License?["evaluation"] is { } trial && licenses.Any(l => l.Text("editionKey") == "eval") && trial.Kids("properties").FirstOrDefault(p => p.Text("key") == "expirationHours").Number("value") is { } hours) { facts["trial"] = true; ends.Add(now.AddHours(hours).ToUnixTimeMilliseconds()); }
            if (ends.Count > 0) facts["licenseEnd"] = ends.Min();
            if (!about.VCenter && Hosts is [var host])
            {
                facts["uuid"] = host["summary.hardware"].Text("uuid")?.ToLowerInvariant();
                facts["manager"] = host.Text("summary.managementServerIp");
                facts["lockdown"] = host.Text("config.lockdownMode") is { } mode ? mode != "lockdownDisabled" : null;
                facts["model"] = Join(" ", host["summary.hardware"].Text("vendor"), host["summary.hardware"].Text("model"));
                facts["cpuModel"] = host["summary.hardware"].Text("cpuModel");
                foreach (var key in new[] { "serial", "bios", "since", "ntp", "ssh", "ram", "cores" }) facts[key] = hosts[0].GetValueOrDefault(key);
                facts["ghz"] = host["summary.hardware"].Number("cpuMhz") is { } mhz ? Math.Round(mhz / 1000.0, 1) : null;
                facts["shell"] = Service(host, "TSM") is { } shell ? shell ? "An" : "Aus" : null;
                facts["maintenance"] = host.Yes("runtime.inMaintenanceMode");
            }
            return facts;
        }

        /// <returns>Name der Rolle und was sie erlaubt, null = der Host sagt es nicht.</returns>
        private (string? Role, HashSet<string>? May) Rights()
        {
            var own = (Root?.List("effectiveRole") ?? []).Select(Vim.Number).OfType<long>().ToHashSet();
            if (own.Count == 0) return (null, null);
            var roles = (Roles?.List("roleList") ?? []).Where(r => r.Number("roleId") is { } id && own.Contains(id)).ToList();
            var name = own.Contains(-1) ? "Administrator" : own.Contains(-2) ? "Nur Lesen" : InsightBuilder.Names(roles.Select(r => r.At("info").Text("label") ?? r.Text("name") ?? ""));
            if (own.Contains(-2)) return (name, []);
            return roles.Count == 0 ? (name, null) : (name, [.. roles.SelectMany(r => r.Kids("privilege")).Select(p => p.Value)]);
        }

        // ---- Hosts ----
        private Row Host(VimObject h)
        {
            var (hardware, stats, down) = (h["summary.hardware"], h["summary.quickStats"], h.Text("runtime.connectionState") is not (null or "connected"));
            var maintenance = h.Yes("runtime.inMaintenanceMode") == true;
            var mhz = hardware.Number("cpuMhz") * hardware.Number("numCpuCores");
            var (state, tone) = down ? (h.Text("runtime.connectionState") == "disconnected" ? "Getrennt" : "Antwortet nicht", "bad") : maintenance ? ("In Wartung", "warn") : ("Verbunden", "ok");
            var info = h["hardware.systemInfo"];
            var servers = h["config.dateTimeInfo"].At("ntpConfig")?.Kids("server").Select(s => s.Value).ToList() ?? [];
            var bios = h["hardware.biosInfo"];
            return new()
            {
                ["id"] = h.Id, ["title"] = _names[h.Id], ["model"] = Join(" ", hardware.Text("vendor"), hardware.Text("model")), ["state"] = state, ["tone"] = tone, ["cpu"] = Percent(stats.Number("overallCpuUsage"), mhz), ["memory"] = Percent(stats.Number("overallMemoryUsage") * 1048576, hardware.Number("memorySize")),
                ["vms"] = h.List("vm").LongCount(), ["cluster"] = Places.FirstOrDefault(p => p.Ref.Type == "ClusterComputeResource" && p.List("host").Any(x => x.Value == h.Id)) is { } cluster ? _names[cluster.Id] : null,
                ["version"] = h["config.product"] is { } p ? Join(" ", p.Text("version"), p.Text("build") is { } build ? $"({build})" : null) : null, ["since"] = Vim.Time(h["runtime.bootTime"]), ["cores"] = hardware.Number("numCpuCores"), ["ram"] = hardware.Number("memorySize"),
                ["ssh"] = Service(h, "TSM-SSH") is { } ssh ? ssh ? "An" : "Aus" : null, ["sshKey"] = Service(h, "TSM-SSH") is { } on ? on ? 1L : 0L : null, ["services"] = "",
                ["ntp"] = Service(h, "ntpd") is not { } time ? null : servers.Count == 0 ? "Nicht eingerichtet" : time ? string.Join(", ", servers.Take(3)) : "Eingerichtet, läuft aber nicht",
                ["serial"] = info.Text("serialNumber") ?? info?.Kids("otherIdentifyingInfo").Where(i => i.At("identifierType").Text("key") == "ServiceTag").Select(i => i.Text("identifierValue")).FirstOrDefault(v => v is { Length: > 2 }),
                ["bios"] = Join(" ", bios.Text("biosVersion"), bios.Time("releaseDate") is { } day ? $"({InsightBuilder.Day(DateTimeOffset.FromUnixTimeMilliseconds(day))})" : null),
                ["text"] = h["config.network.vnic"]?.Elements().OrderBy(v => v.Text("device"), StringComparer.Ordinal).Select(v => v.At("spec.ip").Text("ipAddress")).FirstOrDefault(ip => ip is not null), ["uuid"] = hardware.Text("uuid")?.ToLowerInvariant(), ["maintenance"] = maintenance ? 1L : 0L,
            };
        }

        private static bool? Service(VimObject host, string key) => host["config.service"]?.Kids("service").FirstOrDefault(s => s.Text("key") == key).Yes("running");

        // ---- VMs ----
        private Row Vm(VimObject v, int snapshots)
        {
            var (stats, storage, power, tools) = (v["summary.quickStats"], v["summary.storage"], v.Text("runtime.powerState") switch { "poweredOn" => "on", "suspended" => "suspended", _ => "off" }, v.Text("guest.toolsRunningStatus") is "guestToolsRunning" or "guestToolsExecutingScripts");
            var (on, lost, question, version) = (power == "on", v.Text("runtime.connectionState") is not (null or "connected"), v["runtime.question"], v.Text("guest.toolsVersionStatus2"));
            var (state, tone) = lost ? ("Nicht erreichbar", "bad") : question is not null ? ("Wartet auf eine Antwort", "warn") : power switch { "on" => ("Läuft", "ok"), "suspended" => ("Angehalten", "warn"), _ => ("Aus", "") };
            var old = version is "guestToolsNeedUpgrade" or "guestToolsSupportedOld" or "guestToolsTooOld" or "guestToolsBlacklisted";
            var nics = v.List("guest.net").ToList();
            return new()
            {
                ["id"] = v.Id, ["title"] = _names[v.Id], ["os"] = v.Text("guest.guestFullName") ?? v.Text("config.guestFullName"), ["state"] = state, ["tone"] = tone, ["cpu"] = on ? Percent(stats.Number("overallCpuUsage"), v.Number("runtime.maxCpuUsage")) : null,
                ["memory"] = on ? Percent(stats.Number("guestMemoryUsage"), v.Number("config.hardware.memoryMB")) : null, ["used"] = storage.Number("committed"), ["promised"] = storage.Number("committed") + (storage.Number("uncommitted") ?? 0),
                ["tools"] = version == "guestToolsNotInstalled" ? "Nicht installiert" : on && !tools ? "Laufen nicht" : version switch { "guestToolsUnmanaged" => "Vom Betriebssystem", _ when old => "Veraltet", null => null, _ => "Aktuell" }, ["toolsKey"] = tools ? 1L : 0L, ["toolsOld"] = old ? 1L : 0L,
                ["host"] = Several ? Name(v.Link("runtime.host")) : null, ["hostId"] = v.Link("runtime.host")?.Id, ["cores"] = v.Number("config.hardware.numCPU"), ["ram"] = v.Number("config.hardware.memoryMB") * 1048576, ["snaps"] = (long)snapshots, ["name"] = v.Text("guest.hostName"),
                ["ip"] = Lines(nics.SelectMany(n => n.Kids("ipAddress")).Select(i => i.Value).Where(i => !i.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty(v.Text("guest.ipAddress") ?? "")), ["mac"] = Lines(nics.Select(n => n.Text("macAddress")?.ToUpperInvariant())),
                ["disks"] = Lines(v.List("guest.disk").Select(d => d.Number("capacity") is > 0 and var all && d.Number("freeSpace") is { } free ? $"{d.Text("diskPath")}  {InsightBuilder.Bytes(free)} von {InsightBuilder.Bytes(all)} frei" : null)),
                ["stores"] = string.Join(", ", v.List("datastore").Select(d => Name(VimRef.Of(d)))), ["networks"] = string.Join(", ", v.List("network").Select(d => Name(VimRef.Of(d)))), ["since"] = on ? Vim.Time(v["runtime.bootTime"]) : null, ["folder"] = about.VCenter ? Name(v.Link("parent")) : null,
                ["version"] = v.Text("config.version")?.Replace("vmx-", "", StringComparison.Ordinal), ["note"] = Vim.Clean(v.Text("config.annotation")), ["question"] = question.Text("text"), ["uuid"] = v.Text("config.uuid")?.ToLowerInvariant(), ["power"] = power, ["consolidate"] = v.Yes("runtime.consolidationNeeded") == true ? 1L : 0L,
            };
        }

        private List<Row> Snapshots(VimObject v)
        {
            if (v["snapshot"] is not { } info) return [];
            var (rows, current, layout) = (new List<Row>(), info.Kid("currentSnapshot")?.Value, Layouts.GetValueOrDefault(v.Id)?["layoutEx"]);
            var files = layout?.Kids("file").Where(f => f.Number("key") is not null).DistinctBy(f => f.Number("key")).ToDictionary(f => f.Number("key")!.Value, f => f.Number("size") ?? 0) ?? [];
            var known = layout?.Kids("snapshot").Where(s => s.Kid("key") is not null).DistinctBy(s => s.Kid("key")!.Value).ToDictionary(s => s.Kid("key")!.Value) ?? [];
            static HashSet<long> Chain(IEnumerable<XElement> disks) => [.. disks.SelectMany(d => d.Kids("chain")).SelectMany(c => c.Kids("fileKey")).Select(Vim.Number).OfType<long>()];
            var now = layout is null ? [] : Chain(layout.Kids("disk"));
            void Add(XElement tree, string parent, int depth)
            {
                if (tree.Kid("snapshot")?.Value is not { } id || depth > MaxSnapshotDepth) return;
                var children = tree.Kids("childSnapshotList").ToList();
                double? size = null;
                if (known.GetValueOrDefault(id) is { } own)
                {
                    // Belegt ist, was seit dem Snapshot neu dazukam, und sein gesicherter Arbeitsspeicher.
                    var mine = Chain(own.Kids("disk"));
                    var after = new HashSet<long>(children.Select(c => known.GetValueOrDefault(c.Kid("snapshot")?.Value ?? "")).OfType<XElement>().SelectMany(c => Chain(c.Kids("disk"))));
                    if (id == current) after.UnionWith(now);
                    after.ExceptWith(mine);
                    foreach (var key in new[] { own.Number("dataKey"), own.Number("memoryKey") }.OfType<long>().Where(k => k >= 0)) after.Add(key);
                    size = after.Sum(k => (double)files.GetValueOrDefault(k));
                    foreach (var store in v.List("datastore").Take(1)) _snapBytes[store.Value] = _snapBytes.GetValueOrDefault(store.Value) + size.Value;
                }
                var title = Uri.UnescapeDataString(tree.Text("name") ?? id);
                rows.Add(new() { ["id"] = id, ["title"] = title, ["text"] = tree.Text("description"), ["vm"] = _names[v.Id], ["vmId"] = v.Id, ["created"] = tree.Time("createTime"), ["size"] = size is { } s ? (long)s : null, ["state"] = id == current ? "Aktuell" : "Älter", ["place"] = parent, ["power"] = tree.Text("state"),
                    ["tone"] = tree.Time("createTime") is { } made && At - made > TimeSpan.FromDays(14).TotalMilliseconds ? "warn" : "" });
                foreach (var child in children) Add(child, title, depth + 1);
            }
            foreach (var root in info.Kids("rootSnapshotList")) Add(root, "", 0);
            return rows;
        }

        // ---- Datenspeicher und Netzwerke ----
        private Row Store(VimObject s)
        {
            var summary = s["summary"];
            var (size, free, open) = (summary.Number("capacity"), summary.Number("freeSpace"), summary.Yes("accessible") != false);
            var used = open ? Percent(size - free, size) : null;
            var service = summary.Text("maintenanceMode") is not (null or "normal");
            return new()
            {
                ["id"] = s.Id, ["title"] = _names[s.Id], ["kind"] = summary.Text("type") switch { "NFS" or "NFS41" => "NFS", "vsan" => "vSAN", "vVol" or "VVOL" => "vVol", "CIFS" => "SMB", var type => type }, ["used"] = used, ["free"] = free, ["size"] = size, ["promised"] = Percent(size - free + (summary.Number("uncommitted") ?? 0), size),
                ["snaps"] = _snapBytes.GetValueOrDefault(s.Id) is > 0 and var bytes ? (long)bytes : null, ["vms"] = s.List("vm").LongCount(), ["hosts"] = s.List("host").LongCount(), ["url"] = summary.Text("url"), ["uuids"] = Uuids(s.List("host").Select(h => h.Kid("key")?.Value)),
                ["state"] = !open ? "Nicht erreichbar" : service ? "In Wartung" : used >= StoreBad ? "Fast voll" : used >= StoreWarn ? "Wird voll" : "In Ordnung", ["tone"] = !open || used >= StoreBad ? "bad" : service || used >= StoreWarn ? "warn" : "ok",
            };
        }

        private string Uuids(IEnumerable<string?> hosts) => string.Join(',', Hosts.Where(h => hosts.Contains(h.Id)).Select(h => h["summary.hardware"].Text("uuid")?.ToLowerInvariant()).OfType<string>().Take(64));

        private List<Row> Nets()
        {
            var rows = new Dictionary<string, Row>();
            foreach (var h in Hosts)
            {
                var pnics = h["config.network.pnic"]?.Elements().Where(p => p.Text("key") is not null).DistinctBy(p => p.Text("key")).ToDictionary(p => p.Text("key")!, p => (Name: p.Text("device") ?? "", Speed: p.At("linkSpeed").Number("speedMb"))) ?? [];
                var switches = h["config.network.vswitch"]?.Elements().Where(s => s.Text("name") is not null).DistinctBy(s => s.Text("name")).ToDictionary(s => s.Text("name")!, s => s.Kids("pnic").Select(p => pnics.GetValueOrDefault(p.Value)).Where(p => p.Name is { Length: > 0 }).ToList()) ?? [];
                var kernel = h["config.network.vnic"]?.Elements().Where(v => v.Text("portgroup") is not null).ToLookup(v => v.Text("portgroup")!, v => v.Text("device") ?? "");
                foreach (var spec in h["config.network.portgroup"]?.Elements().Select(p => p.Kid("spec")).OfType<XElement>() ?? [])
                {
                    var (name, on, vlan) = (spec.Text("name") ?? "", spec.Text("vswitchName") ?? "", spec.Number("vlanId"));
                    var key = $"{name}|{on}|{vlan}";
                    var cards = switches.GetValueOrDefault(on) ?? [];
                    var lines = cards.Select(c => $"{(Several ? _names[h.Id] + ": " : "")}{c.Name}, {(c.Speed is { } mb ? Speed(mb) : "keine Verbindung")}");
                    var (state, tone) = cards.Count == 0 ? ("Nur intern", "") : cards.All(c => c.Speed is null) ? ("Keine Verbindung", "bad") : cards.Any(c => c.Speed is null) ? ("Eine Karte ohne Verbindung", "warn") : ("Verbunden", "ok");
                    if (rows.TryGetValue(key, out var row))
                    {
                        (row["cards"], row["host"]) = (Lines([(string?)row["cards"], .. lines]), $"{row["host"]}, {_names[h.Id]}");
                        if (tone == "bad" || tone == "warn" && (string?)row["tone"] != "bad") (row["state"], row["tone"]) = (state, tone);
                        continue;
                    }
                    var there = Networks.Where(n => n.Ref.Type == "Network" && _names[n.Id] == name).ToList();
                    rows[key] = new()
                    {
                        ["id"] = there.FirstOrDefault()?.Id is { } id && rows.Values.All(r => (string?)r["id"] != id) ? id : key, ["title"] = name, ["kind"] = kernel?[name].Distinct().ToList() is { Count: > 0 } vmk ? $"Host selbst ({string.Join(", ", vmk)})" : "Für VMs", ["switch"] = on,
                        ["vlan"] = vlan switch { null or 0 => "Ohne", 4095 => "Alle", _ => vlan.Value.ToString(CultureInfo.InvariantCulture) }, ["vms"] = there.Sum(n => n.List("vm").LongCount()), ["cards"] = Lines(lines), ["state"] = state, ["tone"] = tone, ["host"] = _names[h.Id],
                    };
                }
            }
            foreach (var g in Networks.Where(n => n.Ref.Type == "DistributedVirtualPortgroup"))
            {
                var vlan = g["config.defaultPortConfig"].At("vlan");
                var open = g.Yes("summary.accessible") != false;
                rows["dv|" + g.Id] = new()
                {
                    ["id"] = g.Id, ["title"] = _names[g.Id], ["kind"] = "Verteilt", ["switch"] = Name(g.Link("config.distributedVirtualSwitch")), ["vlan"] = vlan?.Elements().FirstOrDefault(e => e.Name.LocalName is "vlanId") is { HasElements: false } one ? one.Value == "0" ? "Ohne" : one.Value : vlan is null ? null : "Mehrere",
                    ["vms"] = g.List("vm").LongCount(), ["state"] = open ? "Verbunden" : "Keine Verbindung", ["tone"] = open ? "ok" : "bad", ["host"] = string.Join(", ", g.List("host").Select(h => Name(VimRef.Of(h)))),
                };
            }
            return [.. rows.Values];
        }

        // ---- Hardware ----
        private IEnumerable<Row> Sensors(VimObject h)
        {
            var host = Several ? _names[h.Id] : null;
            Row Line(string id, string title, string kind, string? value, XElement? state)
            {
                var (label, tone) = state.Text("key")?.ToLowerInvariant() switch { "green" => ("In Ordnung", "ok"), "yellow" => ("Warnung", "warn"), "red" => ("Fehler", "bad"), _ => ("Unbekannt", "") };
                return new() { ["id"] = $"{h.Id}|{id}", ["title"] = title, ["kind"] = kind, ["value"] = value, ["state"] = label, ["tone"] = tone, ["text"] = tone is "warn" or "bad" ? state.Text("summary") : null, ["host"] = host };
            }
            var runtime = h["runtime.healthSystemRuntime"];
            var seen = new HashSet<string>();
            foreach (var (path, kind) in new[] { ("cpuStatusInfo", "Prozessor"), ("memoryStatusInfo", "Arbeitsspeicher"), ("storageStatusInfo", "Datenträger") })
                foreach (var s in runtime.At("hardwareStatusInfo")?.Kids(path) ?? [])
                    if (s.Text("name") is { } name && seen.Add($"{kind}|{name}")) yield return Line($"{kind}|{name}", name, kind, null, s.Kid("status"));
            foreach (var s in runtime.At("systemHealthInfo")?.Kids("numericSensorInfo") ?? [])
            {
                if (s.Text("name") is not { } name || !seen.Add("sensor|" + name)) continue;
                var kind = s.Text("sensorType")?.ToLowerInvariant() switch { "fan" => "Lüfter", "power" => "Strom", "temperature" => "Temperatur", "voltage" => "Spannung", "storage" => "Datenträger", "memory" => "Arbeitsspeicher", "processors" or "processor" or "cpu" => "Prozessor", "battery" => "Batterie", _ => "Anderes" };
                var unit = s.Text("baseUnits")?.ToLowerInvariant() switch { "degrees c" => "°C", "volts" => "V", "rpm" => "U/min", "watts" => "W", "amps" => "A", "percent" or "%" => "%", null or "" or "unspecified" => "", var other => other };
                var value = unit.Length > 0 && s.Number("currentReading") is { } raw ? $"{(raw * Math.Pow(10, Math.Clamp(s.Number("unitModifier") ?? 0, -9, 9))).ToString("#,0.##", De)} {unit}" : null;
                if (value is null && s.At("healthState").Text("key")?.ToLowerInvariant() is null or "unknown") continue;
                yield return Line("sensor|" + name, name, kind, value, s.Kid("healthState"));
            }
        }

        // ---- Ereignisse und Aufträge ----
        private List<Row> EventRows()
        {
            var rows = new List<(long At, Row Row)>();
            foreach (var (level, reply) in Events)
                foreach (var e in reply.Values)
                {
                    var type = e.Kind();
                    if (type is "UserLoginSessionEvent" or "UserLogoutSessionEvent" || e.Time("createdTime") is not { } at) continue;
                    var (label, tone) = level switch { "error" => ("Fehler", "bad"), "warning" => ("Warnung", "warn"), _ when type == "BadUsernameSessionEvent" => ("Warnung", "warn"), _ => ("Info", "") };
                    rows.Add((at, new()
                    {
                        ["id"] = e.Text("key"), ["title"] = at, ["level"] = label, ["tone"] = tone, ["message"] = e.Text("fullFormattedMessage") ?? Notable.GetValueOrDefault(type) ?? type, ["who"] = e.Text("userName"),
                        ["target"] = Uri.UnescapeDataString(e.At("vm").Text("name") ?? e.At("ds").Text("name") ?? e.At("host").Text("name") ?? ""),
                    }));
                }
            return [.. rows.DistinctBy(r => r.Row["id"]).OrderByDescending(r => r.At).Take(MaxEvents).Select(r => r.Row)];
        }

        private Row? Run(VimObject t)
        {
            if (t["info"] is not { } info || info.Text("state") is not { } state) return null;
            var (start, end, id) = (info.Time("startTime") ?? info.Time("queueTime"), info.Time("completeTime"), info.Text("descriptionId") ?? "");
            var active = state is "running" or "queued";
            var known = TaskNames.GetValueOrDefault(id);
            if (!active && known is null) return null;
            var (label, tone) = state switch { "running" => ("Läuft", "maint"), "queued" => ("Wartet", "maint"), "success" => ("Fertig", "ok"), _ when info.Yes("cancelled") == true => ("Abgebrochen", "warn"), _ => ("Fehlgeschlagen", "bad") };
            return new()
            {
                ["id"] = info.Text("key") ?? t.Id, ["title"] = Join(": ", known ?? info.Text("name") ?? id, Uri.UnescapeDataString(info.Text("entityName") ?? "")), ["state"] = label, ["tone"] = tone, ["start"] = start, ["end"] = end, ["run"] = active ? 1L : 0L,
                ["message"] = tone == "bad" ? Vim.Explain(info.Kid("error")) : active && info.Number("progress") is { } percent ? $"{percent} %" : null,
            };
        }

        // ---- Alarme ----
        /// <summary>Ein Alarm, den das vCenter führt.</summary>
        private Row? Alarm(XElement s)
        {
            if (s.Text("overallStatus") is not ("red" or "yellow") || VimRef.Of(s.Kid("alarm")) is not { } alarm || VimRef.Of(s.Kid("entity")) is not { } entity) return null;
            var (red, acked, kind, info) = (s.Text("overallStatus") == "red", s.Yes("acknowledged") == true, Kinds.GetValueOrDefault(entity.Type, (entity.Type, "")), Alarms.GetValueOrDefault(alarm.Id));
            return new()
            {
                ["id"] = $"{alarm.Id}|{entity}", ["title"] = info?.Text("info.name") is { } name ? Vim.Clean(name) : "Alarm", ["detail"] = Vim.Clean(info?.Text("info.description")), ["level"] = red ? "Rot" : "Gelb", ["tone"] = red ? "bad" : "warn", ["target"] = entity == about.Root ? "Das ganze vCenter" : Name(entity), ["kind"] = entity == about.Root ? "vCenter" : kind.Item1,
                ["since"] = s.Time("time"), ["ackKey"] = acked ? 1L : 0L, ["open"] = acked ? "Bestätigt" : "Offen", ["acked"] = acked ? Acked(s.Text("acknowledgedByUser"), s.Time("acknowledgedTime")) : null, ["alarm"] = alarm.ToString(), ["entity"] = entity.ToString(), ["resetKey"] = about.CanReset ? 1L : 0L,
                ["goTable"] = kind.Item2, ["goId"] = kind.Item2.Length > 0 ? entity.Id : null, ["uuids"] = Uuids(entity.Type switch
                {
                    "HostSystem" => [entity.Id], "VirtualMachine" => [Vms.FirstOrDefault(v => v.Id == entity.Id)?.Link("runtime.host")?.Id], "Datastore" => Stores.FirstOrDefault(d => d.Id == entity.Id)?.List("host").Select(h => h.Kid("key")?.Value) ?? [],
                    _ => Places.FirstOrDefault(p => p.Id == entity.Id)?.List("host").Select(h => h.Value) ?? [],
                }),
            };
        }

        /// <summary>Ein Host ohne vCenter führt keine Liste. Bastion bildet sie aus dem, was er über Hardware, Speicher und Einstellungen sagt.</summary>
        private List<Row> OwnAlarms(Dictionary<string, List<Row>> tables)
        {
            var old = before?.Tables.GetValueOrDefault("alarms")?.Where(r => r.GetValueOrDefault("id") is string).DistinctBy(r => (string)r["id"]!).ToDictionary(r => (string)r["id"]!) ?? [];
            var rows = new List<Row>();
            void Add(string id, bool red, string title, string? detail, string? target, string kind, string table = "", string go = "", long? since = null)
            {
                var last = old.GetValueOrDefault(id);
                // Wird aus Gelb Rot, ist die alte Bestätigung hinfällig.
                var keep = last is not null && InsightBuilder.On(last, "ackKey") && !(red && InsightBuilder.Text(last, "level") == "Gelb");
                rows.Add(new()
                {
                    ["id"] = id, ["title"] = title, ["detail"] = detail, ["level"] = red ? "Rot" : "Gelb", ["tone"] = red ? "bad" : "warn", ["target"] = target, ["kind"] = kind, ["since"] = since ?? last?.GetValueOrDefault("since") ?? At, ["ackKey"] = keep ? 1L : 0L, ["open"] = keep ? "Bestätigt" : "Offen",
                    ["acked"] = keep ? last!.GetValueOrDefault("acked") : null, ["resetKey"] = 0L, ["goTable"] = table, ["goId"] = go,
                });
            }
            string T(Row r, string key) => InsightBuilder.Text(r, key);
            foreach (var r in tables["hardware"].Where(r => T(r, "tone") is "warn" or "bad")) Add("own|hardware|" + T(r, "id"), T(r, "tone") == "bad", $"{T(r, "kind")}: {T(r, "title")}", T(r, "text") is { Length: > 0 } text ? text : T(r, "value"), Name(Hosts.FirstOrDefault()?.Ref), "Hardware", "hardware", T(r, "id"));
            foreach (var r in tables["stores"].Where(r => T(r, "tone") is "warn" or "bad" && T(r, "state") != "In Wartung"))
                if (T(r, "state") == "Nicht erreichbar") Add("own|store|" + T(r, "id"), true, "Datenspeicher nicht erreichbar", null, T(r, "title"), "Datenspeicher", "stores", T(r, "id"));
                else Add("own|store|" + T(r, "id"), T(r, "tone") == "bad", "Auf dem Datenspeicher ist kaum noch Platz", $"{InsightBuilder.N(Math.Round(InsightBuilder.Number(r, "used") ?? 0))} % belegt, {InsightBuilder.Bytes(InsightBuilder.Number(r, "free") ?? 0)} frei", T(r, "title"), "Datenspeicher", "stores", T(r, "id"));
            foreach (var r in tables["vms"])
            {
                if (T(r, "state") == "Nicht erreichbar") Add("own|vm|" + T(r, "id"), true, "Der Host erreicht die Dateien der VM nicht", null, T(r, "title"), "VM", "vms", T(r, "id"));
                else if (T(r, "question") is { Length: > 0 } question) Add("own|question|" + T(r, "id"), false, "Die VM steht und wartet auf eine Antwort", question, T(r, "title"), "VM", "vms", T(r, "id"));
                if (InsightBuilder.On(r, "consolidate")) Add("own|consolidate|" + T(r, "id"), false, "Dateien eines gelöschten Snapshots sind noch da", "Sie wachsen weiter, bis jemand sie zusammenführt.", T(r, "title"), "VM", "vms", T(r, "id"));
            }
            foreach (var r in tables["networks"].Where(r => T(r, "tone") is "bad").DistinctBy(r => T(r, "switch"))) Add("own|switch|" + T(r, "switch"), true, "Keine Netzwerkkarte hat Verbindung", T(r, "cards").Replace("\n", ", ", StringComparison.Ordinal), T(r, "switch"), "Netzwerk", "networks", T(r, "id"));
            foreach (var h in Hosts)
            {
                foreach (var issue in h.List("configIssue"))
                    if (issue.Text("fullFormattedMessage") is { } message) Add("own|issue|" + (issue.Text("eventTypeId") ?? issue.Kind()), false, "Meldung des Hosts", message, _names[h.Id], "Host", since: issue.Time("createdTime"));
                if (Percent(h["summary.quickStats"].Number("overallMemoryUsage") * 1048576, h["summary.hardware"].Number("memorySize")) is >= 95 and var full) Add("own|memory|" + h.Id, full >= 98, "Der Arbeitsspeicher des Hosts ist fast voll", $"{InsightBuilder.N(Math.Round(full))} % belegt", _names[h.Id], "Host");
            }
            return [.. rows.DistinctBy(r => r["id"])];
        }
    }

    // ---- Kleinigkeiten ----
    public static string Acked(string? who, long? at) => Join(", ", who, at is { } ms ? InsightBuilder.At(DateTimeOffset.FromUnixTimeMilliseconds(ms)) : null) is { Length: > 0 } text ? text : "Bestätigt";
    private static double? Percent(double? part, double? all) => part is { } p && all is > 0 ? Math.Round(Math.Max(0, 100 * p / all.Value), 1) : null;
    private static string Join(string between, params string?[] parts) => string.Join(between, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    private static string Lines(IEnumerable<string?> lines) => string.Join('\n', lines.Where(l => !string.IsNullOrWhiteSpace(l)).Distinct().Take(40));
    private static string Speed(long mb) => mb >= 1000 ? $"{(mb / 1000.0).ToString("0.#", De)} Gbit/s" : $"{mb} Mbit/s";
}
