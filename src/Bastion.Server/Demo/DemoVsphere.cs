using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices.Vmware;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>
/// Ein vCenter mit zwei Hosts in Hannover und ein einzelner ESXi in Dortmund. Sie antworten wie echte Geräte in der Sprache von vSphere, deshalb läuft in der Demo derselbe Code wie sonst. Was jemand steuert, gilt bis zum nächsten Zurücksetzen.
/// </summary>
internal static class DemoVsphere
{
    public const string Center = "10.20.10.20", First = "10.20.10.21", Second = "10.20.10.22", Alone = "10.25.10.23", User = "VSPHERE.LOCAL\\bastion", Password = "beispiel";
    public const string Certificate = "8E1F0C5A7B3D49E2A6C4F81B2D97E0356A4C1F8E7D2B9053C6E8A1F47B0D3952";
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const long Gb = 1L << 30, Mb = 1L << 20;

    private sealed class Snapshot(string id, string name, string text, DateTimeOffset at, double gb, bool memory) { public string Id => id; public string Name => name; public string Text => text; public DateTimeOffset At => at; public double Gb => gb; public bool Memory => memory; }
    private sealed class Vm(string id, string name, string os, int host, string store, string net, int cores, int ram, int used, int promised, int load, string ip, string tools = "guestToolsCurrent", bool on = true, string note = "", int days = 31)
    {
        public string Id => id; public string Name => name; public string Os => os; public int Host => host; public string Store => store; public string Net => net; public int Cores => cores; public int Ram => ram; public int Used => used; public int Promised => promised; public int Load => load; public string Ip => ip; public string Note => note;
        public string Tools { get; set; } = tools;
        public string Power { get; set; } = on ? "poweredOn" : "poweredOff";
        public DateTimeOffset Boot { get; set; }
        public int Days => days;
        /// <summary>Vom ältesten zum neuesten, jeder baut auf dem davor auf.</summary>
        public List<Snapshot> Snapshots { get; } = [];
        public bool Consolidate { get; set; }
    }
    private sealed class Host(string id, string name, string ip, string model, string cpu, string uuid, string serial, int cores, int mhz, int ram, int load, int memory, int days)
    {
        public string Id => id; public string Name => name; public string Ip => ip; public string Model => model; public string Cpu => cpu; public string Uuid => uuid; public string Serial => serial; public int Cores => cores; public int Mhz => mhz; public int Ram => ram; public int Load => load; public int Memory => memory; public int Days => days;
        public bool Maintenance { get; set; }
        public bool Ssh { get; set; }
    }
    private sealed record Store(string Id, string Name, string Type, long Size, double Used, double Uncommitted, string[] Hosts);
    private sealed class Alarm(string id, string name, string text, bool red, VimRef entity, double hours) { public string Id => id; public string Name => name; public string Text => text; public bool Red => red; public VimRef Entity => entity; public double Hours => hours; public string? By { get; set; } public DateTimeOffset? Acked { get; set; } }
    private sealed record Work(string Id, string Kind, string Target, DateTimeOffset Start, int Seconds, string By);
    private sealed record Event(int Key, DateTimeOffset At, string Type, string Level, string Text, string Target, string By);

    private sealed class World
    {
        public required DateTimeOffset Born;
        public required Host[] Hosts;
        public required List<Vm> Vms;
        public required Store[] Stores;
        public required (string Id, string Name, int Vlan)[] Nets;
        public List<Alarm> Alarms = [];
        public List<Work> Tasks = [];
        public List<Event> Events = [];
        public int Next = 9000;
        /// <summary>Gehören die Hosts zu einem vCenter?</summary>
        public bool Managed;
        /// <summary>So viel GB belegten die Snapshots am Anfang.</summary>
        public Dictionary<string, double> Before = [];
        public double Snapshots(string store) => Vms.Where(v => v.Store == store).SelectMany(v => v.Snapshots).Sum(s => s.Gb);
        public World Ready()
        {
            foreach (var vm in Vms) vm.Boot = Born.AddDays(-vm.Days);
            foreach (var store in Stores) Before[store.Id] = Snapshots(store.Id);
            return this;
        }
    }

    private static readonly Lock Gate = new();
    private static World? _hannover, _dortmund;

    public static void Reset(DateTimeOffset now) { lock (Gate) (_hannover, _dortmund) = (Hannover(now), Dortmund(now)); }

    private static World Hannover(DateTimeOffset now)
    {
        const string model = "Beispiel Systems Rack Server R2 G10", cpu = "Intel(R) Xeon(R) Gold 6326 CPU @ 2.90GHz";
        var w = new World
        {
            Born = now, Managed = true,
            Hosts = [new("host-12", "HAN-ESX-01", First, model, cpu, "4c4c4544-0042-3510-8052-b4c04f4a3101", "BSP7K2201", 32, 2900, 512, 41, 78, 212), new("host-15", "HAN-ESX-02", Second, model, cpu, "4c4c4544-0042-3510-8052-b4c04f4a3102", "BSP7K2202", 32, 2900, 512, 23, 54, 212)],
            Stores = [new("datastore-21", "SSD-01", "VMFS", 8L << 40, .93, .24, ["host-12", "host-15"]), new("datastore-22", "HDD-01", "VMFS", 24L << 40, .61, .12, ["host-12", "host-15"]), new("datastore-23", "ISO", "NFS", 2L << 40, .18, 0, ["host-12", "host-15"])],
            Nets = [("network-31", "Server", 20), ("network-32", "Fertigung", 30), ("network-33", "Gäste", 90)],
            Vms =
            [
                new("vm-101", "HAN-VC-01", "VMware Photon OS (64-bit)", 0, "datastore-21", "Server", 4, 21, 310, 694, 14, Center, "guestToolsUnmanaged", note: "Das vCenter selbst. Nicht verschieben, solange ein Update läuft.", days: 40),
                new("vm-102", "HAN-ERP-01", "Microsoft Windows Server 2022 (64-bit)", 0, "datastore-21", "Server", 8, 64, 820, 1200, 38, "10.20.10.31", note: "Warenwirtschaft"), new("vm-103", "HAN-SQL-02", "Microsoft Windows Server 2022 (64-bit)", 0, "datastore-21", "Server", 12, 128, 1900, 2400, 57, "10.20.10.32"),
                new("vm-104", "HAN-BDE-01", "Microsoft Windows Server 2019 (64-bit)", 0, "datastore-21", "Fertigung", 4, 16, 180, 250, 21, "10.20.30.11", "guestToolsNeedUpgrade", note: "Betriebsdaten der Fertigung"), new("vm-105", "HAN-APP-02", "Ubuntu Linux (64-bit)", 0, "datastore-22", "Server", 4, 16, 92, 160, 9, "10.20.10.34", "guestToolsUnmanaged"),
                new("vm-106", "HAN-CAM-01", "Debian GNU/Linux 12 (64-bit)", 1, "datastore-22", "Server", 6, 24, 9200, 10000, 44, "10.20.10.35", "guestToolsUnmanaged", note: "Aufzeichnung der Kameras"), new("vm-107", "HAN-WEB-02", "Ubuntu Linux (64-bit)", 1, "datastore-21", "Server", 2, 8, 41, 80, 6, "10.20.10.36", "guestToolsUnmanaged"),
                new("vm-108", "HAN-PORTAL-01", "Microsoft Windows Server 2022 (64-bit)", 1, "datastore-21", "Gäste", 4, 16, 140, 200, 12, "10.20.90.10", "guestToolsNotInstalled"), new("vm-109", "HAN-TEST-01", "Microsoft Windows Server 2025 (64-bit)", 1, "datastore-22", "Server", 4, 16, 88, 160, 0, "", on: false, note: "Zum Ausprobieren von Updates"),
            ],
        };
        w.Vms[1].Snapshots.Add(new("snapshot-201", "Vor ERP-Update 12.4", "Vor dem Update angelegt, danach bitte löschen.", now.AddDays(-47), 212, false));
        w.Vms[3].Snapshots.AddRange([new("snapshot-202", "Vor Patchday", "", now.AddDays(-6), 11, false), new("snapshot-203", "Neue Schnittstelle", "Mit Arbeitsspeicher", now.AddDays(-2), 19, true)]);
        w.Vms[8].Snapshots.Add(new("snapshot-204", "Frisch installiert", "", now.AddDays(-90), 8, false));
        w.Alarms =
        [
            new("alarm-7", "Datastore usage on disk", "Überwacht den belegten Platz auf Datenspeichern", true, new("Datastore", "datastore-21"), 5.5), new("alarm-12", "Host hardware power status", "Meldet Fehler am Netzteil", true, new("HostSystem", "host-12"), 1.2),
            new("alarm-19", "Virtual machine memory usage", "Überwacht den Arbeitsspeicher von VMs", false, new("VirtualMachine", "vm-103"), 26) { By = "VSPHERE.LOCAL\\Administrator", Acked = now.AddHours(-20) },
            new("alarm-31", "Certificate Status", "Ein Zertifikat des vCenters läuft bald ab", false, new("Folder", "group-d1"), 70),
        ];
        w.Events =
        [
            new(4101, now.AddHours(-1.2), "EventEx", "error", "Host hardware power status: Power Supply 2 meldet „AC lost“", "HAN-ESX-01", ""), new(4100, now.AddHours(-5.5), "EventEx", "error", "Alarm „Datastore usage on disk“ an SSD-01 wechselt von Gelb auf Rot", "SSD-01", ""),
            new(4096, now.AddHours(-26), "EventEx", "warning", "Alarm „Virtual machine memory usage“ an HAN-SQL-02 wechselt von Grün auf Gelb", "HAN-SQL-02", ""), new(4090, now.AddHours(-31), "BadUsernameSessionEvent", "", "Anmeldung für root von 10.20.10.55 aus fehlgeschlagen", "", "root"),
            new(4082, now.AddDays(-2), "VmReconfiguredEvent", "", "HAN-BDE-01 wurde geändert", "HAN-BDE-01", "VSPHERE.LOCAL\\Administrator"), new(4070, now.AddDays(-3), "VmMigratedEvent", "", "HAN-WEB-02 wurde von HAN-ESX-01 nach HAN-ESX-02 verschoben", "HAN-WEB-02", "VSPHERE.LOCAL\\Administrator"),
            new(4055, now.AddDays(-6), "VmPoweredOffEvent", "", "HAN-TEST-01 ist ausgeschaltet", "HAN-TEST-01", "VSPHERE.LOCAL\\Administrator"),
        ];
        w.Tasks = [new("task-801", "VirtualMachine.reconfigure", "HAN-BDE-01", now.AddMinutes(-190), 4, "VSPHERE.LOCAL\\Administrator"), new("task-802", "VirtualMachine.createSnapshot", "HAN-BDE-01", now.AddDays(-2), 12, "VSPHERE.LOCAL\\Administrator")];
        return w.Ready();
    }

    private static World Dortmund(DateTimeOffset now)
    {
        var w = new World
        {
            Born = now,
            Hosts = [new("ha-host", "DO-ESX-01", Alone, "Beispiel Systems Tower Server T1", "Intel(R) Xeon(R) E-2378 CPU @ 2.60GHz", "4c4c4544-0042-3510-8052-b4c04f4a3201", "BSP7K5110", 8, 2600, 64, 33, 71, 402) { Ssh = true }],
            Stores = [new("datastore-41", "datastore1", "VMFS", 2L << 40, .86, .31, ["ha-host"])],
            Nets = [("network-51", "VM Network", 0)],
            Vms =
            [
                new("11", "DO-ZEIT-01", "Microsoft Windows Server 2019 (64-bit)", 0, "datastore-41", "VM Network", 4, 16, 210, 300, 18, "10.25.10.61", note: "Zeiterfassung", days: 120), new("12", "DO-TOR-01", "Debian GNU/Linux 11 (64-bit)", 0, "datastore-41", "VM Network", 2, 4, 28, 40, 4, "10.25.10.62", "guestToolsUnmanaged", note: "Steuert das Hoftor", days: 402),
                new("14", "DO-ALT-01", "Microsoft Windows Server 2012 (64-bit)", 0, "datastore-41", "VM Network", 2, 8, 940, 1100, 0, "", "guestToolsTooOld", on: false, note: "Nur noch zum Nachsehen"),
            ],
        };
        w.Vms[0].Consolidate = true;
        w.Events = [new(311, now.AddHours(-9), "EventEx", "warning", "Der Datenspeicher datastore1 ist zu 86 % belegt", "datastore1", ""), new(290, now.AddDays(-4), "VmPoweredOffEvent", "", "DO-ALT-01 ist ausgeschaltet", "DO-ALT-01", "root")];
        return w.Ready();
    }

    // ---- Antworten ----
    /// <summary>Von wo aus jemand auf die Anlage sieht: vom vCenter auf alles, vom Host nur auf sich.</summary>
    private sealed record View(World World, int? Only)
    {
        public bool Center => Only is null;
        public IEnumerable<Host> Hosts => Only is { } i ? [World.Hosts[i]] : World.Hosts;
        public IEnumerable<Vm> Vms => World.Vms.Where(v => Only is not { } i || v.Host == i);
    }

    private static View? Find(string host, DateTimeOffset now)
    {
        if (_hannover is null) Reset(now);
        return host switch { Center => new(_hannover!, null), First => new(_hannover!, 0), Second => new(_hannover!, 1), Alone => new(_dortmund!, 0), _ => null };
    }

    public static RestAnswer Answer(RestOrder order, DateTimeOffset now)
    {
        lock (Gate)
        {
            if (Find(order.Host, now) is not { } view) return new(SshStates.Unreachable, "Das Gerät ist im Netz nicht erreichbar.", null, null, []);
            if (order.Access.Certificate is { } known && known != Certificate) return new(SshStates.HostKey, "Das Gerät zeigt ein anderes Zertifikat als bisher. Bastion hat sich nicht angemeldet.", order.Host, Certificate, []);
            var results = new List<RestResult>();
            foreach (var call in order.Calls)
            {
                var (body, fault) = Call(view, order.Access, XElement.Parse(call.Body!).Descendants().First(e => e.Name.LocalName == "Body").Elements().First(), now);
                results.Add(new(fault is null ? 200 : 500, $"""<?xml version="1.0" encoding="UTF-8"?><soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns:xsi="{Xsi}"><soapenv:Body>{fault ?? body}</soapenv:Body></soapenv:Envelope>"""));
                if (fault is not null && call.Must) break;
            }
            return new(SshStates.Ok, "", order.Host, Certificate, results);
        }
    }

    private static string T(string? text) => Vim.Escape(text);
    private static string Fault(string kind, string text) => $"""<soapenv:Fault><faultcode>ServerFaultCode</faultcode><faultstring>{T(text)}</faultstring><detail><{kind}Fault xsi:type="{kind}"/></detail></soapenv:Fault>""";

    private static (string? Body, string? Fault) Call(View view, RestAccess access, XElement ask, DateTimeOffset now)
    {
        var (method, w) = (ask.Name.LocalName, view.World);
        string Arg(string name) => ask.Kid(name)?.Value ?? "";
        (string?, string?) Reply(string inner = "") => ($"<{method}Response xmlns=\"urn:vim25\">{inner}</{method}Response>", null);
        (string?, string?) Task(string kind, string target, int seconds = 1)
        {
            var task = new Work($"task-{w.Next++}", kind, target, now, seconds, access.User);
            w.Tasks.Insert(0, task);
            if (w.Tasks.Count > 40) w.Tasks.RemoveAt(40);
            return Reply($"<returnval type=\"Task\">{task.Id}</returnval>");
        }
        void Say(string type, string text, string target) => w.Events.Insert(0, new(w.Next++, now, type, "", text, target, access.User));
        var self = Arg("_this");
        switch (method)
        {
            case "RetrieveServiceContent":
                var (name, version, build) = view.Center ? ("VMware vCenter Server", "8.0.3", "24322831") : ("VMware ESXi", "8.0.3", "24280767");
                return Reply($"<returnval><rootFolder type=\"Folder\">group-d1</rootFolder><propertyCollector type=\"PropertyCollector\">propertyCollector</propertyCollector><about><name>{name}</name><version>{version}</version><build>{build}</build><apiType>{(view.Center ? "VirtualCenter" : "HostAgent")}</apiType><apiVersion>8.0.3.0</apiVersion>"
                             + (view.Center ? "<instanceUuid>5b1f0a72-3c44-4e19-9d55-0f6a4b7c2e10</instanceUuid>" : "") + "</about><sessionManager type=\"SessionManager\">SessionManager</sessionManager><authorizationManager type=\"AuthorizationManager\">AuthorizationManager</authorizationManager><eventManager type=\"EventManager\">EventManager</eventManager>"
                             + "<taskManager type=\"TaskManager\">TaskManager</taskManager><licenseManager type=\"LicenseManager\">LicenseManager</licenseManager>" + (view.Center ? "<alarmManager type=\"AlarmManager\">AlarmManager</alarmManager>" : "") + "</returnval>");
            case "Login": return Arg("password") == Password ? Reply($"<returnval><key>demo</key><userName>{T(Arg("userName"))}</userName></returnval>") : (null, Fault("InvalidLogin", "Cannot complete login due to an incorrect user name or password."));
            case "SetLocale" or "Logout": return Reply();
            case "CurrentTime": return Reply($"<returnval>{Vim.Time(now)}</returnval>");
            case "RetrieveProperties": return Reply(Read(view, ask, now));
            case "QueryEvents":
                var (level, types) = (ask.At("filter.category")?.Value, ask.Kid("filter")!.Kids("eventTypeId").Select(e => e.Value.Split('.')[^1]).ToHashSet());
                return Reply(string.Concat(w.Events.Where(e => level is not null ? e.Level == level : types.Contains(e.Type)).Where(e => view.Center || !w.Managed || e.Target == view.Hosts.First().Name || view.Vms.Any(v => v.Name == e.Target))
                    .Select(e => $"<returnval xsi:type=\"{e.Type}\"><key>{e.Key}</key><createdTime>{Vim.Time(e.At)}</createdTime><userName>{T(e.By)}</userName><fullFormattedMessage>{T(e.Text)}</fullFormattedMessage>{(e.Target.Length > 0 ? $"<vm><name>{T(e.Target)}</name></vm>" : "")}</returnval>")));
            case "AcknowledgeAlarm" or "DisableAlarm" or "EnableAlarm":
                if (w.Alarms.FirstOrDefault(a => a.Id == Arg("alarm") && a.Entity.Id == Arg("entity")) is not { } alarm) return method == "EnableAlarm" ? Reply() : (null, Fault("ManagedObjectNotFound", ""));
                if (method == "AcknowledgeAlarm") (alarm.By, alarm.Acked) = (alarm.By ?? access.User, alarm.Acked ?? now);
                else if (method == "DisableAlarm") w.Alarms.Remove(alarm);
                return Reply();
            case "StartService" or "StopService":
                if (view.Hosts.FirstOrDefault(h => "services-" + h.Id == self) is not { } owner) return (null, Fault("ManagedObjectNotFound", ""));
                owner.Ssh = method == "StartService";
                return Reply();
            case "RefreshDatastore": return Reply();
            case "EnterMaintenanceMode_Task" or "ExitMaintenanceMode_Task":
                if (view.Hosts.FirstOrDefault(h => h.Id == self) is not { } host) return (null, Fault("ManagedObjectNotFound", ""));
                if (method[0] == 'E' && method[1] == 'n' && view.World.Vms.Any(v => w.Hosts[v.Host] == host && v.Power == "poweredOn")) return (null, Fault("GenericVm", "Auf dem Host laufen noch VMs. Fahr sie zuerst herunter oder verschiebe sie."));
                host.Maintenance = method.StartsWith("Enter", StringComparison.Ordinal);
                Say(host.Maintenance ? "EnteredMaintenanceModeEvent" : "ExitMaintenanceModeEvent", $"{host.Name} ist {(host.Maintenance ? "in Wartung" : "wieder in Betrieb")}", host.Name);
                return Task(host.Maintenance ? "HostSystem.enterMaintenanceMode" : "HostSystem.exitMaintenanceMode", host.Name);
            case "RebootHost_Task" or "ShutdownHost_Task": return (null, Fault("NotSupported", "In der Demo bleibt der Host an."));
        }
        var snapshot = view.Vms.SelectMany(v => v.Snapshots.Select(s => (Vm: v, Snapshot: s))).FirstOrDefault(s => s.Snapshot.Id == self);
        if ((snapshot.Vm ?? view.Vms.FirstOrDefault(v => v.Id == self)) is not { } vm) return (null, Fault("ManagedObjectNotFound", ""));
        var on = vm.Power == "poweredOn";
        void Turn(string power, string type, string text) { vm.Power = power; if (power == "poweredOn") vm.Boot = now; Say(type, $"{vm.Name} {text}", vm.Name); }
        (string?, string?) state = (null, Fault("InvalidPowerState", ""));
        switch (method)
        {
            case "PowerOnVM_Task": if (on) return state; Turn("poweredOn", "VmPoweredOnEvent", "ist eingeschaltet"); return Task("VirtualMachine.powerOn", vm.Name);
            case "PowerOffVM_Task": if (!on) return state; Turn("poweredOff", "VmPoweredOffEvent", "ist ausgeschaltet"); return Task("VirtualMachine.powerOff", vm.Name);
            case "ResetVM_Task": if (!on) return state; Turn("poweredOn", "VmResettingEvent", "wurde hart neu gestartet"); return Task("VirtualMachine.reset", vm.Name);
            case "SuspendVM_Task": if (!on) return state; Turn("suspended", "VmSuspendedEvent", "ist angehalten"); return Task("VirtualMachine.suspend", vm.Name, 2);
            case "ShutdownGuest" or "RebootGuest":
                if (!on) return state;
                if (vm.Tools == "guestToolsNotInstalled") return (null, Fault("ToolsUnavailable", ""));
                if (method == "ShutdownGuest") Turn("poweredOff", "VmGuestShutdownEvent", "wurde heruntergefahren"); else Turn("poweredOn", "VmGuestRebootEvent", "wurde neu gestartet");
                return Reply();
            case "CreateSnapshot_Task": vm.Snapshots.Add(new($"snapshot-{w.Next++}", Arg("name"), Arg("description"), now, .1, Arg("memory") == "true")); return Task("VirtualMachine.createSnapshot", vm.Name, 2);
            case "RemoveAllSnapshots_Task": vm.Snapshots.Clear(); return Task("VirtualMachine.removeAllSnapshots", vm.Name, 3);
            case "ConsolidateVMDisks_Task": vm.Consolidate = false; return Task("VirtualMachine.consolidateDisks", vm.Name, 3);
            case "UpgradeTools_Task": if (!on) return state; vm.Tools = "guestToolsCurrent"; return Task("VirtualMachine.upgradeTools", vm.Name, 4);
            case "RemoveSnapshot_Task":
                var at = vm.Snapshots.IndexOf(snapshot.Snapshot);
                if (Arg("removeChildren") == "true") vm.Snapshots.RemoveRange(at, vm.Snapshots.Count - at); else vm.Snapshots.RemoveAt(at);
                return Task("vm.Snapshot.remove", vm.Name, 2);
            case "RevertToSnapshot_Task":
                vm.Snapshots.RemoveRange(vm.Snapshots.IndexOf(snapshot.Snapshot) + 1, vm.Snapshots.Count - 1 - vm.Snapshots.IndexOf(snapshot.Snapshot));
                vm.Power = snapshot.Snapshot.Memory && Arg("suppressPowerOn") != "true" ? "poweredOn" : "poweredOff";
                return Task("vm.Snapshot.revert", vm.Name, 2);
            default: return (null, Fault("NotSupported", "Das kann die Demo nicht."));
        }
    }

    // ---- Eigenschaften ----
    private static string Read(View view, XElement ask, DateTimeOffset now)
    {
        var set = ask.Kid("specSet")!;
        var (type, paths) = (set.At("propSet.type")!.Value, set.Kid("propSet")!.Kids("pathSet").Select(p => p.Value).ToList());
        var asked = set.Kids("objectSet").Select(o => (Ref: VimRef.Of(o.Kid("obj"))!.Value, Deep: o.Kid("selectSet") is not null)).ToList();
        var ids = asked.Any(a => a.Deep) ? null : asked.Select(a => a.Ref.Id).ToHashSet();
        return string.Concat(Objects(view, type, now).Where(o => ids is null || ids.Contains(o.Ref.Id)).Select(o =>
            $"<returnval>{Vim.Tag("obj", o.Ref)}{string.Concat(paths.Where(p => o.Values.GetValueOrDefault(p) is not null).Select(p => $"<propSet><name>{p}</name>{o.Values[p]}</propSet>"))}</returnval>"));
    }

    private static string N(double value) => value.ToString("0", CultureInfo.InvariantCulture);
    private static string S(string? text) => $"<val>{T(text)}</val>";
    private static string X(string inner) => $"<val>{inner}</val>";
    private static string L(string type, string id) => $"<val type=\"{type}\">{id}</val>";
    private static string Links(string type, IEnumerable<string> ids) => X(string.Concat(ids.Select(i => $"<ManagedObjectReference type=\"{type}\">{i}</ManagedObjectReference>")));
    private static string State(string key, string text) => $"<label>{T(text)}</label><summary>{T(text)}</summary><key>{key}</key>";

    private static IEnumerable<(VimRef Ref, Dictionary<string, string?> Values)> Objects(View view, string type, DateTimeOffset now)
    {
        var w = view.World;
        // Die Last schwankt über den Tag, damit eine neue Abfrage neue Werte zeigt.
        double Sway(double percent, int seed) => Math.Clamp(percent * (1 + .12 * Math.Sin(now.ToUnixTimeSeconds() / 700.0 + seed)), 0, 99);
        switch (type)
        {
            case "HostSystem":
                foreach (var (h, i) in view.Hosts.Select((h, i) => (h, i)))
                {
                    var broken = h.Name == "HAN-ESX-01";
                    string Sensor(string name, string kind, string unit, double value, int modifier = 0, string key = "green", string text = "Normal") => $"<numericSensorInfo><name>{T(name)}</name><healthState>{State(key, text)}</healthState><currentReading>{N(value)}</currentReading><unitModifier>{modifier}</unitModifier><baseUnits>{unit}</baseUnits><sensorType>{kind}</sensorType></numericSensorInfo>";
                    string Service(string key, bool runs) => $"<service><key>{key}</key><running>{(runs ? "true" : "false")}</running></service>";
                    yield return (new("HostSystem", h.Id), new()
                    {
                        ["name"] = S(h.Name), ["parent"] = L("ClusterComputeResource", "domain-c8"), ["vm"] = Links("VirtualMachine", w.Vms.Where(v => w.Hosts[v.Host] == h).Select(v => v.Id)), ["runtime.connectionState"] = S("connected"), ["runtime.powerState"] = S("poweredOn"), ["runtime.inMaintenanceMode"] = S(h.Maintenance ? "true" : "false"),
                        ["runtime.bootTime"] = S(Vim.Time(w.Born.AddDays(-h.Days))), ["config.product"] = X("<version>8.0.3</version><build>24280767</build>"), ["config.lockdownMode"] = S("lockdownDisabled"), ["summary.managementServerIp"] = view.Center || !w.Managed ? null : S(Center),
                        ["summary.hardware"] = X($"<vendor></vendor><model>{T(h.Model)}</model><uuid>{h.Uuid}</uuid><memorySize>{h.Ram * Gb}</memorySize><cpuModel>{T(h.Cpu)}</cpuModel><cpuMhz>{h.Mhz}</cpuMhz><numCpuCores>{h.Cores}</numCpuCores>"),
                        ["summary.quickStats"] = X($"<overallCpuUsage>{N(h.Mhz * h.Cores * Sway(h.Load, i) / 100)}</overallCpuUsage><overallMemoryUsage>{N(h.Ram * 1024 * h.Memory / 100.0)}</overallMemoryUsage>"),
                        ["config.dateTimeInfo"] = X($"<ntpConfig><server>10.{(w.Managed ? 20 : 25)}.10.1</server></ntpConfig>"), ["config.service"] = X(Service("TSM", false) + Service("TSM-SSH", h.Ssh) + Service("ntpd", true)), ["configManager.serviceSystem"] = L("HostServiceSystem", "services-" + h.Id),
                        ["hardware.systemInfo"] = X($"<serialNumber>{h.Serial}</serialNumber>"), ["hardware.biosInfo"] = X("<biosVersion>2.19.1</biosVersion><releaseDate>2026-03-11T00:00:00Z</releaseDate>"),
                        ["config.network.pnic"] = X(string.Concat(Enumerable.Range(0, 2).Select(n => $"<PhysicalNic><key>key-vim.host.PhysicalNic-vmnic{n}</key><device>vmnic{n}</device>{(n == 1 && !w.Managed ? "" : $"<linkSpeed><speedMb>{(w.Managed ? 25000 : 1000)}</speedMb></linkSpeed>")}</PhysicalNic>"))),
                        ["config.network.vswitch"] = X("<HostVirtualSwitch><name>vSwitch0</name><pnic>key-vim.host.PhysicalNic-vmnic0</pnic><pnic>key-vim.host.PhysicalNic-vmnic1</pnic></HostVirtualSwitch>"),
                        ["config.network.portgroup"] = X(string.Concat(w.Nets.Append(("", "Management Network", 0)).Select(n => $"<HostPortGroup><spec><name>{T(n.Item2)}</name><vlanId>{n.Item3}</vlanId><vswitchName>vSwitch0</vswitchName></spec></HostPortGroup>"))),
                        ["config.network.vnic"] = X($"<HostVirtualNic><device>vmk0</device><portgroup>Management Network</portgroup><spec><ip><ipAddress>{h.Ip}</ipAddress></ip></spec></HostVirtualNic>"),
                        ["runtime.healthSystemRuntime"] = X("<systemHealthInfo>" + Sensor("System Board Inlet Temp", "temperature", "degrees C", 2300 + i * 100, -2) + Sensor("Processor 1 Temp", "temperature", "degrees C", 5400 + 100 * Math.Round(Sway(4, i)), -2) + Sensor("System Board Fan1A", "fan", "RPM", 6840) + Sensor("System Board Fan2A", "fan", "RPM", 6960)
                                                               + Sensor("Power Supply 1 Status", "power", "Watts", broken ? 412 : 236) + Sensor("Power Supply 2 Status", "power", "Watts", broken ? 0 : 228, 0, broken ? "red" : "green", broken ? "Netzteil 2 bekommt keinen Strom" : "Normal") + Sensor("System Board CMOS Battery", "battery", "Volts", 302, -2)
                                                               + "</systemHealthInfo><hardwareStatusInfo>" + $"<cpuStatusInfo><name>CPU 1</name><status>{State("green", "Normal")}</status></cpuStatusInfo><memoryStatusInfo><name>DIMM A1 bis A8</name><status>{State("green", "Normal")}</status></memoryStatusInfo><storageStatusInfo><name>RAID 1, Disk 0</name><status>{State("green", "Normal")}</status></storageStatusInfo>"
                                                               + $"<storageStatusInfo><name>RAID 1, Disk 1</name><status>{(!w.Managed ? State("yellow", "Die Platte meldet, dass sie bald ausfällt") : State("green", "Normal"))}</status></storageStatusInfo></hardwareStatusInfo>"),
                    });
                }
                break;
            case "VirtualMachine":
                foreach (var (v, i) in view.Vms.Select((v, i) => (v, i)))
                {
                    var on = v.Power == "poweredOn";
                    var layout = Layout(v);
                    yield return (new("VirtualMachine", v.Id), new()
                    {
                        ["name"] = S(v.Name), ["parent"] = L("Folder", "group-v3"), ["config.uuid"] = S($"421c8f00-6d2e-4a11-b0c3-0000000{v.Id.Replace("vm-", "").PadLeft(5, '0')}"), ["config.template"] = S("false"), ["config.guestFullName"] = S(v.Os), ["config.version"] = S("vmx-19"), ["config.annotation"] = S(v.Note),
                        ["config.hardware.numCPU"] = S(N(v.Cores)), ["config.hardware.memoryMB"] = S(N(v.Ram * 1024)), ["runtime.maxCpuUsage"] = S(N(v.Cores * 2900)), ["runtime.powerState"] = S(v.Power), ["runtime.connectionState"] = S("connected"), ["runtime.host"] = L("HostSystem", w.Hosts[v.Host].Id), ["runtime.consolidationNeeded"] = S(v.Consolidate ? "true" : "false"),
                        ["runtime.bootTime"] = on ? S(Vim.Time(v.Boot)) : null, ["summary.quickStats"] = X($"<overallCpuUsage>{N(v.Cores * 29 * Sway(v.Load, i))}</overallCpuUsage><guestMemoryUsage>{N(v.Ram * 1024 * Math.Min(96, 32 + v.Load) / 100.0)}</guestMemoryUsage>"),
                        ["summary.storage"] = X($"<committed>{v.Used * Gb + (long)(v.Snapshots.Sum(s => s.Gb) * Gb)}</committed><uncommitted>{(v.Promised - v.Used) * Gb}</uncommitted>"), ["guest.toolsRunningStatus"] = S(on && v.Tools != "guestToolsNotInstalled" ? "guestToolsRunning" : "guestToolsNotRunning"), ["guest.toolsVersionStatus2"] = S(v.Tools),
                        ["guest.hostName"] = on && v.Tools != "guestToolsNotInstalled" ? S(v.Name) : null, ["guest.ipAddress"] = on && v.Tools != "guestToolsNotInstalled" ? S(v.Ip) : null, ["guest.net"] = on ? X($"<GuestNicInfo><network>{T(v.Net)}</network>{(v.Tools != "guestToolsNotInstalled" ? $"<ipAddress>{v.Ip}</ipAddress>" : "")}<macAddress>02:00:5e:50:00:{int.Parse(v.Id.Replace("vm-", ""), CultureInfo.InvariantCulture) % 256:x2}</macAddress></GuestNicInfo>") : null,
                        ["guest.disk"] = on && v.Tools != "guestToolsNotInstalled" ? X($"<GuestDiskInfo><diskPath>{(v.Os.StartsWith("Microsoft", StringComparison.Ordinal) ? "C:\\" : "/")}</diskPath><capacity>{v.Promised * Gb}</capacity><freeSpace>{(v.Promised - v.Used) * Gb}</freeSpace></GuestDiskInfo>") : null,
                        ["snapshot"] = v.Snapshots.Count > 0 ? X(L("VirtualMachineSnapshot", v.Snapshots[^1].Id).Replace("val", "currentSnapshot", StringComparison.Ordinal) + Tree(v, 0)) : null, ["datastore"] = Links("Datastore", [v.Store]), ["network"] = Links("Network", w.Nets.Where(n => n.Name == v.Net).Select(n => n.Id)), ["layoutEx"] = X(layout),
                    });
                }
                break;
            case "Datastore":
                foreach (var s in w.Stores)
                {
                    // Neue Snapshots brauchen Platz, gelöschte geben ihn frei.
                    var used = Math.Clamp(s.Size * s.Used + (w.Snapshots(s.Id) - w.Before[s.Id]) * Gb, 0, s.Size);
                    yield return (new("Datastore", s.Id), new()
                    {
                        ["name"] = S(s.Name), ["summary"] = X($"<url>ds:///vmfs/volumes/{s.Name.ToLowerInvariant()}/</url><capacity>{s.Size}</capacity><freeSpace>{N(s.Size - used)}</freeSpace><uncommitted>{N(s.Size * s.Uncommitted)}</uncommitted><accessible>true</accessible><type>{s.Type}</type><maintenanceMode>normal</maintenanceMode>"),
                        ["host"] = X(string.Concat(s.Hosts.Where(h => view.Hosts.Any(x => x.Id == h)).Select(h => $"<DatastoreHostMount><key type=\"HostSystem\">{h}</key></DatastoreHostMount>"))), ["vm"] = Links("VirtualMachine", view.Vms.Where(v => v.Store == s.Id).Select(v => v.Id)),
                    });
                }
                break;
            case "Network":
                foreach (var n in w.Nets) yield return (new("Network", n.Id), new() { ["name"] = S(n.Name), ["summary.accessible"] = S("true"), ["host"] = Links("HostSystem", view.Hosts.Select(h => h.Id)), ["vm"] = Links("VirtualMachine", view.Vms.Where(v => v.Net == n.Name).Select(v => v.Id)) });
                break;
            case "Folder":
                yield return (new("Folder", "group-d1"), new()
                {
                    ["name"] = S("Datacenters"), ["effectiveRole"] = X("<int>-1</int>"),
                    ["triggeredAlarmState"] = view.Center ? X(string.Concat(w.Alarms.Select(a => $"<AlarmState>{Vim.Tag("entity", a.Entity)}{Vim.Tag("alarm", new VimRef("Alarm", a.Id))}<overallStatus>{(a.Red ? "red" : "yellow")}</overallStatus><time>{Vim.Time(w.Born.AddHours(-a.Hours))}</time><acknowledged>{(a.Acked is null ? "false" : "true")}</acknowledged>"
                        + (a.Acked is { } at ? $"<acknowledgedByUser>{T(a.By)}</acknowledgedByUser><acknowledgedTime>{Vim.Time(at)}</acknowledgedTime>" : "") + "</AlarmState>"))) : null,
                });
                if (view.Center) yield return (new("Folder", "group-v3"), new() { ["name"] = S("Hannover"), ["parent"] = L("Datacenter", "datacenter-2") });
                break;
            case "Datacenter": yield return (new("Datacenter", "datacenter-2"), new() { ["name"] = S("Hannover"), ["parent"] = L("Folder", "group-d1") }); break;
            case "ComputeResource": yield return (new("ClusterComputeResource", "domain-c8"), new() { ["name"] = S("Produktion"), ["host"] = Links("HostSystem", view.Hosts.Select(h => h.Id)) }); break;
            case "Alarm":
                foreach (var a in w.Alarms.DistinctBy(a => a.Id)) yield return (new("Alarm", a.Id), new() { ["info.name"] = S(a.Name), ["info.description"] = S(a.Text) });
                break;
            case "LicenseManager": yield return (new("LicenseManager", "LicenseManager"), new() { ["licenses"] = X($"<LicenseManagerLicenseInfo><editionKey>{(view.Center ? "vc.standard.instance" : "esx.standard.cpuPackageCoreLimited")}</editionKey><name>{(view.Center ? "vCenter Server 8 Standard" : "vSphere 8 Standard")}</name></LicenseManagerLicenseInfo>") }); break;
            case "AuthorizationManager": yield return (new("AuthorizationManager", "AuthorizationManager"), new() { ["roleList"] = X("<AuthorizationRole><roleId>-1</roleId><name>Admin</name><privilege>VirtualMachine.Interact.PowerOn</privilege><privilege>VirtualMachine.State.CreateSnapshot</privilege><privilege>Alarm.Acknowledge</privilege></AuthorizationRole>") }); break;
            case "Task":
                foreach (var t in w.Tasks.Take(12))
                {
                    var (end, state) = (t.Start.AddSeconds(t.Seconds), t.Start.AddSeconds(t.Seconds) > now ? "running" : "success");
                    yield return (new("Task", t.Id), new()
                    {
                        ["info.state"] = S(state), ["info.cancelled"] = S("false"),
                        ["info"] = X($"<key>{t.Id}</key><descriptionId>{t.Kind}</descriptionId><entityName>{T(t.Target)}</entityName><state>{state}</state><cancelled>false</cancelled>{(state == "running" ? $"<progress>{N(100 * (now - t.Start).TotalSeconds / t.Seconds)}</progress>" : "")}<startTime>{Vim.Time(t.Start)}</startTime>{(state == "success" ? $"<completeTime>{Vim.Time(end)}</completeTime>" : "")}"),
                    });
                }
                break;
        }
    }

    private static string Tree(Vm v, int at)
    {
        var s = v.Snapshots[at];
        return $"<{(at == 0 ? "rootSnapshotList" : "childSnapshotList")}><snapshot type=\"VirtualMachineSnapshot\">{s.Id}</snapshot><name>{T(s.Name)}</name><description>{T(s.Text)}</description><createTime>{Vim.Time(s.At)}</createTime><state>{(s.Memory ? "poweredOn" : "poweredOff")}</state>{(at + 1 < v.Snapshots.Count ? Tree(v, at + 1) : "")}</{(at == 0 ? "rootSnapshotList" : "childSnapshotList")}>";
    }

    /// <summary>Jeder Snapshot legt eine neue Datei an, in die ab dann geschrieben wird.</summary>
    private static string Layout(Vm v)
    {
        static string Chain(int files) => $"<disk><key>2000</key>{string.Concat(Enumerable.Range(0, files + 1).Select(f => $"<chain><fileKey>{f}</fileKey></chain>"))}</disk>";
        return $"<file><key>0</key><size>{v.Used * Gb}</size></file>" + string.Concat(v.Snapshots.Select((s, i) => $"<file><key>{i + 1}</key><size>{N(s.Gb * Gb)}</size></file><file><key>{100 + i}</key><size>{(s.Memory ? v.Ram * Gb : 24 * Mb / 1024)}</size></file>"))
               + Chain(v.Snapshots.Count) + string.Concat(v.Snapshots.Select((s, i) => $"<snapshot><key type=\"VirtualMachineSnapshot\">{s.Id}</key><dataKey>{100 + i}</dataKey>{Chain(i)}</snapshot>"));
    }

    // ---- Beim Anlegen der Demo ----
    /// <summary>Liest eine Anlage einmal aus, damit ihre Seite von Anfang an gefüllt ist.</summary>
    public static async Task AddAsync(IServiceProvider services, BastionDbContext db, NetworkDeviceEntity device, DateTimeOffset now)
    {
        var client = new VimClient(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<Agents.AgentActionService>(), services.GetRequiredService<NetworkDevices.NetworkDeviceSecrets>(), services.GetRequiredService<Languages.LanguageStore>(), TimeProvider.System, services.GetRequiredService<ILogger<VimClient>>())
        {
            Route = args => Task.FromResult(new AgentActionResult(true, "", Zipped.Pack(Answer(JsonSerializer.Deserialize<RestOrder>(args["order"])!, now)))),
        };
        var access = new RestAccess(true, device.VmwarePort, device.VmwareUser, Password, device.VmwareCertificate);
        var (state, answer) = await VimReader.ReadAsync(calls => client.AskAsync(Guid.Empty, device.Host, access, calls, CancellationToken.None), null, now);
        if (state is null) throw new InvalidOperationException(answer.Problem);
        await VmwareService.StoreAsync(db, device.Id, state, now, CancellationToken.None);
        var read = VmwareService.Reading(state, now);
        device.DataJson = JsonSerializer.Serialize(new NetworkDevices.NetworkDeviceData(read.System, [], null, read.Load, Ssh: read.Facts));
    }
}
