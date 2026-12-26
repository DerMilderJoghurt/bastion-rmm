using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Home Assistant OS in der Demo (ab 0.83.0), mit der App „Bastion Agent“. Es meldet nur, was der Agent dort auch kann.</summary>
internal static class DemoHomeAssistant
{
    private const string Os = "18.1", Core = "2026.12.1", NewCore = "2026.12.3", Supervisor = "2026.12.0", Source = "homeassistant";

    private static readonly SmallAgentDto Small = new(Source, Source,
        [AgentActions.AgentRestart, AgentActions.Check, AgentActions.Folders, AgentActions.GuardPause, AgentActions.InventorySection, AgentActions.Log, AgentActions.LogVerbose, AgentActions.NetCheck, AgentActions.NetControl, AgentActions.NetDevice, AgentActions.NetScan,
            AgentActions.Processes, AgentActions.Restart, AgentActions.Shutdown, AgentActions.ServiceControl, AgentActions.Services, AgentActions.SnmpWalk, AgentActions.Software, AgentActions.SoftwareUninstall, AgentActions.SpeedTest, AgentActions.Ssh,
            AgentActions.SystemAction, AgentActions.SystemList, AgentActions.UpdateAction, AgentActions.Updates, AgentActions.WakeOnLan],
        [RemoteChannelKinds.Files, RemoteChannelKinds.Net, RemoteChannelKinds.Shell, RemoteChannelKinds.Tunnel]);

    private sealed record App(string Slug, string Name, string Version, string? Newer, bool On, string Source, string Text, long Memory, double Cpu);
    private static readonly App[] Apps =
    [
        new("abcd1234_bastion_agent", "Bastion Agent", "1.0.0", null, true, "Bastion RMM", "Verbindet Home Assistant OS mit deinem Bastion RMM", 24, .2),
        new("core_configurator", "File editor", "6.0.0", null, false, "Home Assistant", "Einfacher Editor für die Konfiguration im Browser", 0, 0),
        new("core_mosquitto", "Mosquitto broker", "6.5.0", "6.5.1", true, "Home Assistant", "MQTT-Broker für Sensoren und Schalter", 9, .1),
        new("abcd9876_zigbee", "Zigbee-Brücke", "2.7.1", null, true, "Beispiel-Apps", "Verbindet Lampen und Sensoren über Zigbee", 148, .8),
    ];

    /// <summary>Taskmanager: Unter Home Assistant steht dort der Verbrauch je App.</summary>
    public static (string Name, long Memory, double Cpu, string User)[] Load
        => [("Home Assistant Core", 612, 3.4, "System"), ("Home Assistant Supervisor", 186, .9, "System"), .. Apps.Where(a => a.On).Select(a => (a.Name, a.Memory, a.Cpu, "App"))];

    public static string Log(string source, DateTimeOffset now)
    {
        string[] lines = source switch
        {
            "core" => ["INFO (MainThread) [homeassistant.setup] Setting up mqtt", "WARNING (MainThread) [homeassistant.components.sensor] Sensor sensor.kuehlraum antwortet nicht", "INFO (MainThread) [homeassistant.components.automation] Licht Flur: Running automation actions"],
            "supervisor" => ["INFO (MainThread) [supervisor.updater] Fetching update data", "INFO (MainThread) [supervisor.backups.manager] Found 3 backup files", "INFO (MainThread) [supervisor.apps.manager] Phase 'services' starting 3 apps"],
            "host" => ["homeassistant systemd[1]: Started Docker Application Container Engine.", "homeassistant kernel: eth0: Link is Up - 1Gbps/Full", "homeassistant systemd-timesyncd[412]: Contacted time server"],
            _ => ["Client mqtt-wohnzimmer connected from 192.0.2.31", "Client zigbee disconnected", "Saving in-memory database to /data/mosquitto.db"],
        };
        return string.Join('\n', Enumerable.Range(0, 90).Select(i => $"{now.AddMinutes(i - 90):yyyy-MM-dd HH:mm:ss} {lines[i * 2 % lines.Length]}"));
    }

    public static JsonObject Backup(string name, JsonObject order, DateTimeOffset now)
    {
        var full = order["full"]?.GetValue<bool>() == true;
        return DemoAreas.Rows("title changed kind size state place ident", [name.Length > 0 ? name : $"Bastion {now.ToLocalTime():dd.MM.yyyy HH:mm}", now, full ? "Vollständig" : "Teilweise", (full ? 812L : 96L) << 20, "Ohne Kennwort", "Auf dem Gerät", now.ToUnixTimeSeconds().ToString("x")])[0]!.DeepClone().AsObject();
    }

    public static InventoryDto Build(DemoMachine m, DateTimeOffset now)
    {
        UpdateDto Update(string id, string name, string from, string to) => new($"{Source}:{id}", name, null, null, null, null, "available", null, false, Source, from, to);
        List<UpdateDto> available = [.. Apps.Where(a => a.Newer is not null).Select(a => Update(a.Slug, a.Name, a.Version, a.Newer!)), Update("core", "Home Assistant Core", Core, NewCore)];
        var updates = new UpdateStateDto(now.AddHours(-2), Source, available, [], null, 0, null, null, false, true, [.. available.Select(u => new AppVersionDto(u.Title, u.Id[(Source.Length + 1)..], u.CurrentVersion!, u.NewVersion, Source))]);
        var last = new DateTimeOffset(now.UtcDateTime.Date.AddHours(3), TimeSpan.Zero) is var today && today > now ? today.AddDays(-1) : today;
        string Day(DateTimeOffset at) => at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var snapshots = new Dictionary<string, object>
        {
            [AgentActions.Updates] = updates,
            [AgentActions.SystemNetwork] = new SystemNetworkDto([m.Gateway], [DemoData.DomainOf(m.Site)], null, [new("0.0.0.0/0", m.Gateway, "end0", 100)], []),
            [AgentActions.SystemPorts] = new List<OpenPortDto> { new("TCP", 8123, "Alle", false, "Home Assistant Core"), new("TCP", 1883, "Alle", false, "Mosquitto broker") },
            [SystemAreas.HomeAssistantSystem] = DemoAreas.Rows("title value state tone", ["Home Assistant Core", Core, "Neu: " + NewCore, "warn"], ["Home Assistant Supervisor", Supervisor, "Aktuell", "ok"], ["Home Assistant OS", Os, "Aktuell", "ok"], ["Zustand", null, "Läuft", "ok"],
                ["Prüfung des Supervisors", null, "In Ordnung", "ok"], ["Letzte Sicherung", Day(last), "Vorhanden", "ok"], ["Update-Kanal", "Stabil"], ["Gerät", "Home Assistant Green"], ["Abnutzung des Datenträgers", "10 %", "In Ordnung", "ok"], ["Port der Oberfläche", "8123"], ["Docker", "29.1.3"]),
            [SystemAreas.HomeAssistantApps] = DemoAreas.Rows("title ident version newer state tone boot auto watchdog guarded source about own",
                [.. Apps.Select(a => new object?[] { a.Name, a.Slug, a.Version, a.Newer, a.On ? "Läuft" : "Gestoppt", a.On ? "ok" : "", a.On ? "Ja" : "Nein", "Nein", "Ja", "Ja", a.Source, a.Text, a.Slug.EndsWith("bastion_agent", StringComparison.Ordinal) ? "1" : null })]),
            [SystemAreas.HomeAssistantBackups] = DemoAreas.Rows("title changed kind size state tone place content ident",
                ["Automatische Sicherung " + Core, last, "Vollständig", 798L << 20, "Verschlüsselt", "ok", "Auf dem Gerät\nnas", "Home Assistant\nMosquitto broker\nZigbee-Brücke\nOrdner ssl", "3f9a1c07"],
                ["Automatische Sicherung " + Core, last.AddDays(-1), "Vollständig", 791L << 20, "Verschlüsselt", "ok", "Auf dem Gerät\nnas", "Home Assistant\nMosquitto broker\nZigbee-Brücke\nOrdner ssl", "8b02d4e1"],
                ["Bastion: Mosquitto broker 6.4.2 vor dem Update", now.AddDays(-21), "Teilweise", 2L << 20, "Ohne Kennwort", "", "Auf dem Gerät", "Mosquitto broker", "c41e77a5"]),
            ["ha.issues"] = DemoAreas.Rows("title state tone place subject hint ident", ["Eine App-Quelle ist beschädigt", "Offen", "warn", "App-Quelle", "Beispiel-Apps", "Neu laden\nEntfernen", "corrupt_repository"]),
        }.ToDictionary(s => s.Key, s => JsonSerializer.Serialize(s.Value, JsonSerializerOptions.Web));
        long total = m.Ram * DemoInventory.GB, disk = m.Disk * 1_000_000_000L;
        SoftwareDto Program(string id, string name, string version, string maker, bool removable, string? text = null) => new($"{Source}:{id}", name, version, maker, null, Source, "machine", null, null, null, removable, Detail: text);
        return new(m.Name, m.Platform, "Home Assistant OS " + Os, Os, "arm64", m.Cpu, m.Cores, total, DemoInventory.AgentVersion, "go-linux-arm64",
            new(m.Maker, m.Model, "DEMO" + (40000 + m.Index * 73), null, "Server", null, now.AddDays(-21), "6.12.62-haos", Os, "Europe/Berlin", false, null, VirtualKinds.None),
            [new("/", "Datenträger", "ext4", disk, (long)(disk * (1 - m.Used)), true, true)],
            [new("end0", m.MacAddress, [m.Ip], true)],
            new(null, false, [], [], OsUpdates: available.Count, OsUpdateList: available),
            [Program("core", "Home Assistant Core", Core, "Home Assistant", false), Program("supervisor", "Home Assistant Supervisor", Supervisor, "Home Assistant", false), Program("os", "Home Assistant OS", Os, "Home Assistant", false),
                .. Apps.Select((a, i) => Program(a.Slug, a.Name, a.Version, a.Source, i > 0, a.Text))],
            [new("core", "Home Assistant Core", "running", "auto", 0, null), .. Apps.Select(a => new ServiceDto(a.Slug, a.Name, a.On ? "running" : "stopped", a.On ? "auto" : "manual", 0, a.Text))],
            new(new(m.Cpu, m.Cores, m.Cores, 1, "arm64", null, null, null, m.Maker, m.Model, null), [new("end0", "Ethernet", "ethernet", true, m.MacAddress, [m.Ip], [m.Gateway], [m.Gateway], 1_000_000_000, true, null, true, [24])], [], [], []),
            null, Snapshots: snapshots, Small: Small);
    }
}
