using System.Globalization;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Was ein Gerät nur live zeigt: Prozesse, Ereignisse, Ordner, Agent-Log. Entsteht bei jeder Abfrage aus dem erfundenen Gerät, ähnlich, aber nie ganz gleich.</summary>
internal static class DemoLive
{
    /// <summary>Das erste weitere Netz antwortet, das zweite ist gesperrt, bei den übrigen schweigen alle.</summary>
    public static AgentActionResult NetCheck(DemoMachine m, string nets)
    {
        var (own, router) = (m.Ip[..m.Ip.LastIndexOf('.')] + ".0/24", m.Ip[..m.Ip.LastIndexOf('.')] + ".1");
        NetCheckResult Judge(string net, int i) => (i % 3) switch
        {
            0 => new(net, "ok", $"{net[..net.LastIndexOf('.')]}.1 hat geantwortet."),
            1 => new(net, "unknown", $"Niemand hat geantwortet. Eine Route gibt es, über {router}. Das Netz kann also trotzdem erreichbar sein."),
            _ => new(net, "unreachable", $"{router} meldet, dass es keinen Weg in dieses Netz gibt. Dort fehlt eine Route."),
        };
        return new(true, "", JsonSerializer.Serialize(new NetCheckDto([own], nets.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Judge).ToList(),
            [new("10.99.10.0/24", router, "Ethernet"), new("10.99.20.0/24", router, "Ethernet")]), JsonSerializerOptions.Web));
    }

    private const long MB = DemoInventory.MB;

    /// <summary>Wer gerade angemeldet ist, passend zu den Sitzungen aus <see cref="DemoHistory"/>.</summary>
    public static List<ChatPersonDto> People(DemoMachine m)
    {
        if (m.Has("terminal"))
            return [.. Enumerable.Range(0, 9).Select(i => { var (f, l) = DemoMachine.Person(i * 3 + 1); return new ChatPersonDto($@"{m.Authority}\{DemoMachine.Account(f, l)}", $"{f} {l}", i % 4 == 3 ? SessionStates.Disconnected : SessionStates.Active); })];
        return m.IsServer ? [] : [new(DemoInventory.UserOf(m), $"{m.User.First} {m.User.Last}", m.Index % 5 == 3 ? SessionStates.Locked : SessionStates.Active)];
    }

    public static ProcessSnapshot Processes(DemoMachine m, DateTimeOffset now, IReadOnlySet<int> killed)
    {
        var user = DemoInventory.UserOf(m);
        const string system = @"NT-AUTORITÄT\SYSTEM";
        (string Name, long Memory, double Cpu, string User)[] list = m.Windows
            ? [("System", 1, .4, system), ("svchost.exe", 38, .3, system), ("svchost.exe", 21, .1, @"NT-AUTORITÄT\NETZWERKDIENST"), ("svchost.exe", 64, .6, system), ("lsass.exe", 29, .1, system), ("MsMpEng.exe", 246, 1.4, system), ("bastion-agent.exe", 58, .2, system), ("spoolsv.exe", 17, 0, system), ("WmiPrvSE.exe", 24, .2, system),
                .. m.IsServer ? Array.Empty<(string, long, double, string)>() : [("explorer.exe", 168, .7, user), ("msedge.exe", 412, 2.6, user), ("msedge.exe", 188, .8, user), ("chrome.exe", 356, 1.9, user), ("OUTLOOK.EXE", 298, .6, user), ("ms-teams.exe", 521, 1.7, user), ("EXCEL.EXE", 214, .4, user), ("dwm.exe", 96, 1.2, @"Window Manager\DWM-1")],
                .. m.Has("sql") ? [("sqlservr.exe", 12_400L, 6.2, @"NT-Dienst\MSSQLSERVER")] : Array.Empty<(string, long, double, string)>(), .. m.Has("hyperv") ? [("vmms.exe", 74L, .4, system), ("vmwp.exe", 62L, 3.8, "NT VIRTUAL MACHINE")] : Array.Empty<(string, long, double, string)>(),
                .. m.Has("dc") ? [("dns.exe", 142L, .3, system), ("ntds.exe", 380L, .8, system)] : Array.Empty<(string, long, double, string)>(), .. m.Has("exchange") ? [("store.exe", 9_800L, 4.1, system), ("w3wp.exe", 860L, 2.2, system)] : Array.Empty<(string, long, double, string)>(),
                .. m.Has("veeam") ? [("Veeam.Backup.Service.exe", 610L, 1.2, system)] : Array.Empty<(string, long, double, string)>(), .. m.Has("pos") ? [("ProbeKasse.exe", 184L, 1.1, user)] : Array.Empty<(string, long, double, string)>()]
            : m.Mac ? [("kernel_task", 1900, 2.1, "root"), ("WindowServer", 640, 4.8, "_windowserver"), ("launchd", 24, .1, "root"), ("Finder", 180, .3, user), ("Google Chrome", 520, 2.4, user), ("Beispiel Zeichnen", 1430, 7.9, user), ("bastion-agent", 61, .2, "root"), ("mds_stores", 210, .9, "root")]
            : m.HomeAssistant ? DemoHomeAssistant.Load
            : m.Firewall ? [("init", 1, 0, "root"), ("python3.13", 61, .3, "root"), ("unbound", 94, .4, "unbound"), ("lighttpd", 12, .1, "root"), ("php-cgi", 58, .2, "root"), ("dpinger", 4, .1, "root"), ("dhcpd", 14, 0, "dhcpd"), ("syslog-ng", 22, .1, "root"), ("sshd", 9, 0, "root"), ("bastion-agent", 24, .1, "root")]
            : [("systemd", 13, .1, "root"), ("sshd", 9, 0, "root"), ("cron", 3, 0, "root"), ("bastion-agent", 57, .2, "root"), ("systemd-journald", 48, .1, "root"),
                .. m.Has("docker") ? [("dockerd", 118L, .8, "root"), ("containerd", 62L, .3, "root"), ("nginx", 21L, .4, "www-data"), ("postgres", 340L, 1.8, "999")] : Array.Empty<(string, long, double, string)>(),
                .. m.Has("database") ? [("postgres", 4_200L, 5.3, "postgres"), ("postgres", 210L, 1.1, "postgres")] : Array.Empty<(string, long, double, string)>(), .. m.Has("proxmox") ? [("kvm", 65_800L, 11.4, "root"), ("kvm", 33_100L, 6.7, "root"), ("pveproxy", 160L, .3, "www-data"), ("pvedaemon", 148L, .2, "root")] : Array.Empty<(string, long, double, string)>()];
        var random = Random.Shared;
        var processes = list.Select((p, i) => new ProcessDto(m.HomeAssistant ? 0 : i == 0 ? m.Windows ? 4 : 1 : 600 + i * 412 + m.Index * 8, p.Name, Math.Round(p.Cpu * (.4 + random.NextDouble() * 1.3), 1), (long)(p.Memory * MB * (.97 + random.NextDouble() * .06)), p.User, p.User == user && m.Windows ? 1 : 0)).Where(p => !killed.Contains(p.Pid)).ToList();
        var total = m.Ram * DemoInventory.GB;
        return new(new(Math.Min(99, Math.Round(processes.Sum(p => p.Cpu) + 2, 1)), Math.Min(total * 9 / 10, processes.Sum(p => p.Memory) + total * 22 / 100), total, random.Next(20, 900) * 1024L, random.Next(40, 1800) * 1024L, random.Next(10, 600) * 1024L, random.Next(5, 200) * 1024L), processes, m.HomeAssistant ? processes.Count : processes.Count + 90 + m.Index);
    }

    // ---- Ereignisanzeige ----
    private sealed record Event(string Log, int Level, string Provider, int Id, string Task, string Message);
    private static readonly Event[] Samples =
    [
        new("System", 4, "Service Control Manager", 7036, "", "Dienst \"Windows Update\" befindet sich jetzt im Status \"Ausgeführt\"."), new("System", 3, "Microsoft-Windows-DNS-Client", 1014, "", "Zeitüberschreitung bei der Namensauflösung für den Namen wpad.example, nachdem keiner der konfigurierten DNS-Server geantwortet hat."),
        new("System", 2, "Service Control Manager", 7000, "", "Der Dienst \"Beispiel Zeiterfassung\" wurde aufgrund folgenden Fehlers nicht gestartet: Der Dienst antwortete nicht rechtzeitig auf die Startanforderung."), new("System", 4, "Microsoft-Windows-Kernel-General", 16, "", "Der Zugriffsverlauf in der Struktur wurde gelöscht."),
        new("System", 4, "Microsoft-Windows-WindowsUpdateClient", 19, "Windows Update-Agent", "Installation erfolgreich: Das folgende Update wurde installiert: Security Intelligence-Update für Microsoft Defender Antivirus - KB2267602"), new("System", 1, "Microsoft-Windows-Kernel-Power", 41, "", "Das System wurde neu gestartet, ohne dass es zuvor ordnungsgemäß heruntergefahren wurde."),
        new("System", 3, "Microsoft-Windows-Time-Service", 36, "", "Der Zeitdienst hat die Systemzeit für 86400 Sekunden nicht synchronisiert."), new("Application", 4, "MsiInstaller", 1033, "", "Das Produkt wurde durch Windows Installer installiert. Produktname: Greenshot. Installation erfolgreich."),
        new("Application", 2, "Application Error", 1000, "Anwendungsabsturzereignisse", "Name der fehlerhaften Anwendung: BeispielCAD.exe, Version: 33.1.204.0, Ausnahmecode: 0xc0000005"), new("Application", 3, "Microsoft-Windows-User Profiles Service", 1530, "", "Es wurde festgestellt, dass Ihre Registrierungsdatei noch von anderen Anwendungen oder Diensten verwendet wird."),
        new("Application", 4, "ESENT", 326, "Allgemein", "svchost (4120) Die Datenbank-Engine hat eine Datenbank angefügt."), new("Application", 2, "Outlook", 27, "", "Die Verbindung zum Server wurde unterbrochen."), new("Security", 0, "Microsoft-Windows-Security-Auditing", 4624, "Logon", "Ein Konto wurde erfolgreich angemeldet."),
        new("Security", 0, "Microsoft-Windows-Security-Auditing", 4625, "Logon", "Fehler beim Anmelden eines Kontos. Fehlerursache: Unbekannter Benutzername oder falsches Kennwort."), new("Security", 0, "Microsoft-Windows-Security-Auditing", 4672, "Special Logon", "Einer neuen Anmeldung wurden besondere Rechte zugewiesen."), new("Setup", 4, "Microsoft-Windows-Servicing", 2, "", "Das Paket KB5135659 wurde erfolgreich in den Status \"Installiert\" geändert."),
    ];
    private static string LevelName(int level) => level switch { 1 => "Kritisch", 2 => "Fehler", 3 => "Warnung", _ => "Informationen" };
    private const int Records = 900;

    public static List<EventLogInfo> EventLogs(DemoMachine m) => [new("Application", 18_420 + m.Index * 31), new("Security", 31_077), new("Setup", 214), new("System", 24_611 + m.Index * 17), new("Microsoft-Windows-PrintService/Admin", 0), new("Windows PowerShell", 0)];

    public static EventPage Events(DemoMachine m, DateTimeOffset now, IReadOnlyDictionary<string, string> args)
    {
        var log = args.GetValueOrDefault("log") ?? "System";
        var samples = Samples.Where(e => e.Log == log).ToArray();
        if (samples.Length == 0) return new(log, [], false);
        var levels = (args.GetValueOrDefault("levels") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet();
        var (before, max, search) = (long.Parse(args.GetValueOrDefault("before") ?? "999999999", CultureInfo.InvariantCulture), int.Parse(args.GetValueOrDefault("max") ?? "200", CultureInfo.InvariantCulture), args.GetValueOrDefault("search"));
        // Alle 23 Minuten eins, die Nummern bleiben beim nächsten Abruf dieselben.
        var step = now.ToUnixTimeSeconds() / 1380;
        var found = Enumerable.Range(0, Records).Select(i => step - i).Where(n => n < before)
            .Select(n => (Number: n, Event: samples[(int)((n * 7 + n / 5 + m.Index) % samples.Length)]))
            .Where(x => levels.Count == 0 || levels.Contains(x.Event.Level) || x.Event.Level is 0 && levels.Contains(4)).Where(x => args.GetValueOrDefault("eventId") is not { } id || id == x.Event.Id.ToString(CultureInfo.InvariantCulture))
            .Where(x => search is null || (x.Event.Message + x.Event.Provider).Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(x => new EventEntryDto(x.Number, DateTimeOffset.FromUnixTimeSeconds(x.Number * 1380 + x.Number * 37 % 1200), x.Event.Level, LevelName(x.Event.Level), x.Event.Provider, x.Event.Id, x.Event.Task, "SYSTEM", x.Event.Message)).Take(max + 1).ToList();
        return new(log, [.. found.Take(max)], found.Count > max);
    }

    // ---- Ordner ----
    public static FolderListDto Folders(DemoMachine m, string path)
    {
        var (sep, windows) = (m.Windows ? '\\' : '/', m.Windows);
        if (path.Length == 0 && windows) return new("", null, [new(@"C:\", @"C:\", false, "System"), .. m.IsServer && m.Disk > 500 ? [new FolderEntryDto(@"D:\", @"D:\", false, "Daten")] : Array.Empty<FolderEntryDto>()]);
        if (path.Length == 0) path = "/";
        var depth = path.Trim(sep).Split(sep, StringSplitOptions.RemoveEmptyEntries).Length;
        string[] names = depth switch
        {
            1 when windows && path.StartsWith("C:", StringComparison.OrdinalIgnoreCase) => ["$Recycle.Bin", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Windows"],
            1 when windows => ["Freigaben", "Projekte", "Sicherung", "System Volume Information"],
            0 => m.Mac ? ["Applications", "Library", "System", "Users", ".fseventsd"] : m.HomeAssistant ? ["app_configs", "backup", "homeassistant", "local_apps", "media", "share", "ssl"] : m.Firewall ? ["conf", "etc", "home", "root", "usr", "var"] : ["etc", "home", "opt", "srv", "usr", "var"],
            2 or 1 => ["Beispiele", "Archiv", "Vorlagen", windows ? "Temp" : ".cache"],
            3 => ["2025", "2026"],
            _ => [],
        };
        var trimmed = path.TrimEnd(sep);
        var parent = depth <= 1 && windows ? "" : depth == 0 ? null : trimmed[..trimmed.LastIndexOf(sep)] is { Length: > 0 } p ? p.EndsWith(':') ? p + sep : p : "/";
        return new(path, parent, [.. names.Select(n => new FolderEntryDto(n, trimmed + sep + n, n[0] is '.' or '$' || n is "ProgramData" or "System Volume Information", null)).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)]);
    }

    // ---- Agent-Log ----
    public static AgentActionResult Log(DemoMachine m, DateTimeOffset now, IReadOnlyDictionary<string, string> args)
    {
        (string Level, string Text)[] texts =
        [
            ("INFO ", "Verbindung: Mit dem Server verbunden"), ("DEBUG", "Verbindung: Lebenszeichen gesendet"), ("INFO ", "Inventar: Vollständig gemeldet in 6,4 s"), ("DEBUG", "Aktion: updates.state beantwortet in 12 ms"), ("INFO ", "Updates: Suche beendet, 2 verfügbar"), ("DEBUG", "Verbindung: Lebenszeichen gesendet"),
            ("WARN ", "Updates: Die Suche nach Updates hat ungewöhnlich lange gedauert (184 s)"), ("INFO ", "Aktion: services.control (restart) für Spooler erledigt"), ("DEBUG", "Inventar: 31 Bereiche unverändert"), ("INFO ", "Sitzung: Benutzer angemeldet"), ("ERROR", "Verbindung: Server nicht erreichbar, nächster Versuch in 10 s"), ("INFO ", "Verbindung: Mit dem Server verbunden"),
        ];
        // Jede Viertelstunde eine Zeile, eine Woche zurück.
        var step = now.ToUnixTimeSeconds() / 900;
        var before = step + 1;
        var cursor = args.GetValueOrDefault("cursor") ?? "";
        if (cursor.StartsWith("demo:", StringComparison.Ordinal)) before = long.Parse(cursor[5..], CultureInfo.InvariantCulture);
        else if (cursor.Length > 16 && DateOnly.TryParseExact(cursor.AsSpan(6, 10), "yyyy-MM-dd", out var day)) before = new DateTimeOffset(day.ToDateTime(default), TimeSpan.Zero).ToUnixTimeSeconds() / 900;
        var (first, max, search, level) = (step - 7 * 96, int.Parse(args.GetValueOrDefault("lines") ?? "500", CultureInfo.InvariantCulture), args.GetValueOrDefault("q"), args.GetValueOrDefault("level"));
        var lines = new List<string>();
        var n = Math.Min(before, step + 1) - 1;
        for (; n >= first && lines.Count < max; n--)
        {
            var (rank, text) = texts[(int)((n + m.Index) % texts.Length)];
            var line = $"{DateTimeOffset.FromUnixTimeSeconds(n * 900 + n * 53 % 840).ToLocalTime():yyyy-MM-dd HH:mm:ss} {rank} {text}";
            if (AgentLogLevels.Includes(level, line) && (string.IsNullOrEmpty(search) || line.Contains(search, StringComparison.OrdinalIgnoreCase))) lines.Add(line);
        }
        lines.Reverse();
        return args.GetValueOrDefault("page") == "1" ? new(true, "", JsonSerializer.Serialize(new AgentLogPage(lines, n >= first ? $"demo:{n + 1}" : null), JsonSerializerOptions.Web)) : new(true, "", string.Join('\n', lines));
    }

    public static string ContainerLog(DateTimeOffset now)
    {
        string[] paths = ["GET / HTTP/1.1\" 200 4312", "GET /api/orders HTTP/1.1\" 200 1873", "POST /api/login HTTP/1.1\" 200 214", "GET /favicon.ico HTTP/1.1\" 304 0", "GET /api/orders/1042 HTTP/1.1\" 404 58"];
        return string.Join('\n', Enumerable.Range(0, 120).Select(i => (At: now.AddSeconds((i - 120) * 41), i)).Select(x => $"{x.At:yyyy-MM-ddTHH:mm:ss.fffZ} 192.0.2.{10 + x.i % 7} - \"{paths[x.i * 3 % paths.Length]}"));
    }

    // ---- Freigaben und Drucker ----
    public static ShareDetailDto Share(ShareDto? share, string path)
    {
        RightDto system = new("S-1-5-18", "SYSTEM", "system", "full", true, Fixed: true), admins = new("S-1-5-32-544", "Administratoren", "group", "full", true, Fixed: true), everyone = new("S-1-1-0", "Jeder", "group", "full", Everyone: true), users = new("S-1-5-32-545", "Benutzer", "group", "read", Everyone: true);
        return new(share?.Name, share?.Path ?? path, share?.Description, share?.Hidden ?? false, true, share?.Name.EndsWith('$') == true ? "Diese Freigabe legt Windows selbst an." : null, null, null, [everyone], true, false, [system, admins, new("S-1-5-21-1-1-1-1201", "Beispielgruppe", "group", "change")], [users, everyone, new("S-1-5-21-1-1-1-1202", "Empfang", "group", "read")]);
    }

    public static PrinterDetailDto Printer(PrinterDto printer) => new(printer, [printer.Driver ?? "Beispiel Universal PCL6", "Microsoft Print To PDF", "Beispiel Universal PCL6"], true, true, printer.Address, []);

    /// <summary>Speedtests gehen wie am echten Gerät ohne Web-Schreibweise über die Leitung.</summary>
    public static string Speed(SpeedTestDto test) => JsonSerializer.Serialize(test);
}
