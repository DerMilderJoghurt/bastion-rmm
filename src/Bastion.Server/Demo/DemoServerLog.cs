using System.Globalization;
using Bastion.Server.Upkeep;

namespace Bastion.Server.Demo;

/// <summary>Erfundene Protokolle für Einstellungen → „Wartung“ (ab 0.76.1). Die echten der Demo sieht niemand.</summary>
public sealed class DemoServerLog(ServerLogs logs, TimeProvider time) : BackgroundService
{
    public static string Folder { get; } = Path.Combine(Path.GetTempPath(), "bastion-demo-logs");
    private const int Days = 12;

    private static readonly (LogLevel Level, string Text)[] Own =
    [
        (LogLevel.Information, "AgentHub: Agent {0} verbunden, Version " + DemoInventory.AgentVersion), (LogLevel.Information, "AgentHub: Agent {0} getrennt"), (LogLevel.Information, "InventorySync: Inventar von {0} gespeichert, 214 Programme"),
        (LogLevel.Information, "CheckService: Ergebnis von {0} übernommen: Ping, OK"), (LogLevel.Information, "VulnFeeds: Schwachstellen: NVD eingelesen (12 s)"), (LogLevel.Debug, "ScanQueue: Keine offenen Scans"),
        (LogLevel.Information, "LogRetention: 318 alte Einträge gelöscht"), (LogLevel.Warning, "AgentHub: Keine Antwort von {0} nach 30 s"), (LogLevel.Warning, "SensorSource: Nächster Versuch in 60 min, GitHub hat nicht geantwortet"),
        (LogLevel.Error, "PackageCatalog: Paketliste nicht geladen\nSystem.Net.Http.HttpRequestException: Response status code does not indicate success: 503 (Service Unavailable).\n   at System.Net.Http.HttpResponseMessage.EnsureSuccessStatusCode()"),
    ];
    private static readonly (LogLevel Level, string Text)[] Data =
    [
        (LogLevel.Information, "LOG [27]: checkpoint starting: time"), (LogLevel.Information, "LOG [27]: checkpoint complete: wrote 412 buffers (2.5%); 0 WAL file(s) added, 0 removed, 1 recycled"),
        (LogLevel.Information, "LOG [31]: automatic vacuum of table \"bastion.public.check_results\": index scans: 1"), (LogLevel.Information, "LOG [31]: automatic analyze of table \"bastion.public.agent_availability\""),
        (LogLevel.Error, "ERROR [184]: canceling statement due to user request\nSTATEMENT: SELECT a.id, a.hostname FROM agents AS a ORDER BY a.hostname"), (LogLevel.Critical, "FATAL [207]: terminating connection due to administrator command"),
    ];
    private static readonly string[] Devices = ["DO-DC-01", "HAN-SRV-01", "HL-SRV-01", "DO-WS-014", "HAN-NB-007", "KS-WS-003"];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        var random = new Random(76);
        void One(LogFiles log, (LogLevel, string)[] texts, DateTime at)
        {
            // Die ersten Einträge sind der Alltag, Warnungen und Fehler am Ende der Liste die Ausnahme.
            var (level, text) = texts[(int)(Math.Pow(random.NextDouble(), 1.7) * texts.Length)];
            log.Add(DateOnly.FromDateTime(at), $"{LogFiles.Head(at, level)} {string.Format(CultureInfo.InvariantCulture, text, Devices[random.Next(Devices.Length)])}".ReplaceLineEndings("\n    "));
        }
        var now = time.GetLocalNow().DateTime;
        for (var at = now.AddDays(-Days); at < now; at = at.AddSeconds(random.Next(20, 900))) One(logs.Server, Own, at);
        for (var at = now.AddDays(-Days); at < now; at = at.AddSeconds(random.Next(100, 1800))) One(logs.Database, Data, at);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(random.Next(2, 9)), time, stoppingToken); } catch (OperationCanceledException) { return; }
            One(logs.Server, Own, time.GetLocalNow().DateTime);
            if (random.Next(3) == 0) One(logs.Database, Data, time.GetLocalNow().DateTime);
            logs.Clean();
        }
    }
}
