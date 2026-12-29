using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Führt Aufträge aus dem „…“-Menü der Geräteseite aus. Alle Eingaben werden geprüft, nichts läuft über eine Shell.</summary>
public sealed class AgentActionRunner(LogBuffer log, ScriptRunner scripts, ILogger<AgentActionRunner> logger, ProcessActions processes, UpdateManager updates,
    Bastion.Agent.Channels.OwnComputer ownComputer, Bastion.Agent.Discovery.NetworkScanner scanner, Bastion.Agent.Discovery.NetworkDevices networkDevices, Bastion.Agent.Discovery.SnmpWalks walks, Bastion.Agent.Discovery.SshRunner ssh, Bastion.Agent.Discovery.RestRunner rest, Bastion.Agent.Discovery.FlowCollector flows, Bastion.Agent.Discovery.TrapCollector traps,
    FirewallActions firewall, Bastion.Agent.Updates.PackageSetup packages, Bastion.Agent.Network.SpeedTest speedTest,
    ProgramFinder programFinder, Bastion.Agent.Remote.Background.BackgroundHost background, AdminAccountActions adminAccount, Bastion.Agent.Interface.NoticeBoard notices, LocalGroupActions localGroups, Bastion.Agent.Sensors.CheckRunner checks, UpdateRestarts restarts, Bastion.Agent.Services.InventoryCollector inventory)
{
    public const int MaxMessageChars = 1000;
    public const int MaxDelaySeconds = 24 * 3600;

    public async Task<AgentActionResult> RunAsync(AgentActionRequest request)
    {
        // Was eine offene Seite alle paar Sekunden abfragt, steht nur im ausführlichen Log.
        var (level, what, clock) = (ActionLog.IsPolling(request) ? LogLevel.Trace : LogLevel.Information, ActionLog.Describe(request), Stopwatch.StartNew());
        try
        {
            logger.Log(level is LogLevel.Trace ? LogLevel.Trace : LogLevel.Debug, "Auftrag {What} von {User} beginnt", what, request.RequestedBy);
            var result = request.Kind switch
            {
                AgentActions.Restart => await PowerAsync(restart: true, request.Args),
                AgentActions.Shutdown => await PowerAsync(restart: false, request.Args),
                AgentActions.Message => await MessageAsync(request.Args),
                AgentActions.Notice => await notices.AddAsync(Arg(request.Args, "notice")),
                AgentActions.NetPorts => NetPortActions.List(processes),
                AgentActions.TimeZone => await TimeZoneAsync(request.Args),
                AgentActions.ComputerName => await ComputerNameActions.RunAsync(request.Args),
                AgentActions.WakeOnLan => await WakeOnLanAsync(request.Args),
                AgentActions.Log => Log(request.Args),
                AgentActions.LogVerbose => Verbose(request),
                AgentActions.EventLogs => OperatingSystem.IsWindows() ? EventLogActions.ListLogs() : NotWindows,
                AgentActions.Events => OperatingSystem.IsWindows() ? EventLogActions.Query(request.Args) : NotWindows,
                AgentActions.RegistryList => OperatingSystem.IsWindows() ? RegistryActions.List(Arg(request.Args, "path"), Arg(request.Args, "user")) : NotWindows,
                AgentActions.RegistrySet => OperatingSystem.IsWindows() ? RegistryActions.Set(request.Args) : NotWindows,
                AgentActions.RegistryDelete => OperatingSystem.IsWindows() ? RegistryActions.Delete(request.Args) : NotWindows,
                AgentActions.RegistryCreateKey => OperatingSystem.IsWindows() ? RegistryActions.CreateKey(request.Args) : NotWindows,
                AgentActions.RegistryTool => OperatingSystem.IsWindows() ? RegistryTools.Run(request.Args) : NotWindows,
                AgentActions.ConditionPaths => PathFacts.Read(request.Args),
                AgentActions.Processes => processes.List(),
                AgentActions.ProcessKill => ProcessActions.Kill(request.Args),
                AgentActions.Services => await WholeAsync(request.Kind, () => Task.FromResult(ServiceActions.List())),
                AgentActions.ServiceControl => await ServiceActions.ControlAsync(request.Args, request.RequestedBy ?? ""),
                AgentActions.Software => await WholeAsync(request.Kind, () => Task.FromResult(SoftwareActions.List())),
                AgentActions.SoftwareUninstall => await updates.UninstallAsync(request.Args),
                AgentActions.BitLockerStatus => OperatingSystem.IsWindows() ? await BitLockerActions.StatusAsync() : NotWindows,
                AgentActions.BitLockerAction => OperatingSystem.IsWindows() ? await BitLockerActions.RunAsync(request.Args) : NotWindows,
                AgentActions.Firewall => FirewallActions.List(),
                AgentActions.SystemList => Platform.Inventory.SystemInventory.List(Arg(request.Args, "kind")),
                AgentActions.SystemAction => await SystemActions.RunAsync(request.Args, request.RequestedBy ?? ""),
                AgentActions.RoleList => await Roles.RoleServices.ListAsync(request.Args),
                AgentActions.RoleAction => await Roles.RoleServices.RunAsync(request.Args, request.RequestedBy ?? ""),
                AgentActions.FirewallAction => await firewall.RunAsync(request.Args),
                AgentActions.Autostart => await WholeAsync(request.Kind, Autostart.AutostartActions.ListAsync),
                AgentActions.AutostartAction => await Autostart.AutostartActions.RunAsync(request.Args),
                AgentActions.SpeedTest => await speedTest.ActionAsync(request.Args),
                AgentActions.Check => await checks.ActionAsync(request.Args),
                AgentActions.VulnScan => programFinder.Action(request.Args),
                AgentActions.AdminAccount => await adminAccount.RunAsync(request.Args),
                AgentActions.Folders => FolderActions.List(request.Args),
                AgentActions.LocalGroups => await localGroups.RunAsync(request.Args),
                AgentActions.BackgroundRefresh => background.Refresh(request.Args, updates.Complete),
                AgentActions.BackgroundRun => await background.LaunchAsync(request.Args),
                AgentActions.Roles => await RolesActions.ListAsync(),
                AgentActions.HyperVList => await HyperVActions.ListAsync(),
                AgentActions.HyperVDetail => Keep(AgentActions.HyperVDetails, request, await HyperVActions.DetailAsync(request.Args)),
                AgentActions.HyperVAction => await HyperVActions.ActionAsync(request.Args),
                AgentActions.HyperVConsole => HyperVActions.Console(request.Args),
                AgentActions.ChatPeople => new(true, "", JsonSerializer.Serialize(Bastion.Agent.Interface.SessionPeople.List(), JsonSerializerOptions.Web)),
                AgentActions.TerminalSessions => OperatingSystem.IsWindows() ? TerminalSessionActions.List() : NotWindows,
                AgentActions.TerminalLogoff => OperatingSystem.IsWindows() ? await TerminalSessionActions.LogoffAsync(request.Args) : NotWindows,
                AgentActions.AdRead => await ActiveDirectory.AdReader.RunAsync(request.Args),
                AgentActions.AdAction => await ActiveDirectory.AdActions.RunAsync(request.Args),
                AgentActions.EntraAction => await ActiveDirectory.EntraConnect.RunAsync(request.Args),
                AgentActions.GpoRefresh => await ActiveDirectory.GpoResults.RefreshAsync(),
                AgentActions.DockerList => await DockerActions.ListAsync(),
                AgentActions.DockerAction => await DockerActions.ActionAsync(request.Args),
                AgentActions.DockerLogs => await DockerActions.LogsAsync(request.Args),
                AgentActions.DockerDetail => Keep(AgentActions.DockerDetails, request, await DockerActions.DetailAsync(request.Args)),
                AgentActions.ProxmoxList => await ProxmoxActions.ListAsync(),
                AgentActions.ProxmoxSnapshots => Keep(AgentActions.ProxmoxAllSnapshots, request, await ProxmoxActions.SnapshotsAsync(request.Args)),
                AgentActions.ProxmoxDetail => Keep(AgentActions.ProxmoxDetails, request, await ProxmoxActions.DetailAsync(request.Args)),
                AgentActions.ProxmoxAction => await ProxmoxActions.ActionAsync(request.Args),
                AgentActions.LocalUsers => await WholeAsync(request.Kind, LocalUserActions.ListAsync),
                AgentActions.LocalUserAction => await LocalUserActions.ActionAsync(request.Args),
                AgentActions.Updates => updates.State(request.Args),
                AgentActions.AppSearch => await AppManagers.SearchAsync(request.Args),
                AgentActions.AppVersions => await AppManagers.VersionsAsync(request.Args),
                AgentActions.UpdateAction => updates.Action(request.Args),
                AgentActions.OwnPackage => updates.OwnPackage(request.Args),
                AgentActions.PatchState => OperatingSystem.IsWindows() ? WindowsAutomatic.Apply(request.Args, updates.Rescan, text => logger.LogInformation("{Text}", text)) : NotWindows,
                AgentActions.PatchRestart => OperatingSystem.IsWindows() ? restarts.Start(request.Args) : NotWindows,
                AgentActions.PackageTest => OperatingSystem.IsWindows() ? await packages.TestAsync(request.Args) : NotWindows,
                AgentActions.NetCheck => await Channels.NetworkCheck.RunAsync(request.Args),
                AgentActions.NetScan => scanner.Action(request.Args),
                AgentActions.SnmpWalk => walks.Action(request.Args),
                AgentActions.NetDevice => await networkDevices.RunAsync(request.Args),
                AgentActions.NetControl => await networkDevices.ControlAsync(request.Args),
                AgentActions.Ssh => await ssh.RunAsync(request.Args),
                AgentActions.Rest => await rest.RunAsync(request.Args),
                AgentActions.Flow => await flows.RunAsync(request.Args),
                AgentActions.SnmpTraps => await traps.RunAsync(request.Args),
                AgentActions.ScriptRun => scripts.Action(request.Args),
                AgentActions.ConnectUnlink => ownComputer.Unlink(request.Args),
                AgentActions.ConnectLink => await ownComputer.LinkAsync(request.Args),
                AgentActions.ConnectOpen => await ownComputer.OpenAsync(request.Args),
                _ => new AgentActionResult(false, "Diesen Auftrag kennt der Agent nicht. Ist er aktuell?"),
            };
            logger.Log(result.Ok ? level : LogLevel.Information, "Auftrag {What} von {User}: {Result}, {Seconds:0.0} s", what, request.RequestedBy, ActionLog.Result(request, result), clock.Elapsed.TotalSeconds);
            if (result.Ok) log.Resolve(nameof(AgentActionRunner), request.Kind);
            return result;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Auftrag {Kind} fehlgeschlagen ({What} von {User}, {Seconds:0.0} s)", request.Kind, what, request.RequestedBy, clock.Elapsed.TotalSeconds);
            return new AgentActionResult(false, $"Fehlgeschlagen: {ex.Message}");
        }
    }

    /// <summary>Live geholte Einzelheiten merkt sich auch das Inventar, sonst schickte es beim nächsten Mal wieder die älteren.</summary>
    private AgentActionResult Keep(string area, AgentActionRequest request, AgentActionResult result)
    {
        if (result is { Ok: true, Output: { Length: > 0 } json } && Arg(request.Args, "id") is { Length: > 0 } id) inventory.Put(area, id, json);
        return result;
    }

    /// <summary>Hat etwas nicht geantwortet, sagt die Antwort es dazu.</summary>
    private static async Task<AgentActionResult> WholeAsync(string kind, Func<Task<AgentActionResult>> list)
        => await Platform.Gaps.WatchAsync(list) is var (result, gap) && gap && result.Ok ? result with { Partial = [kind] } : result;

    private static readonly AgentActionResult NotWindows = new(false, "Gibt es nur auf Windows-Geräten.");

    private static string Arg(IReadOnlyDictionary<string, string> args, string key) => args.TryGetValue(key, out var v) ? v ?? "" : "";

    private static string Clean(string text, int max)
    {
        // Steuerzeichen außer Zeilenumbruch raus, Länge begrenzen.
        var chars = text.Where(c => c == '\n' || !char.IsControl(c)).Take(max).ToArray();
        return new string(chars).Trim();
    }

    // ---- Neustart / Herunterfahren ----
    private static async Task<AgentActionResult> PowerAsync(bool restart, IReadOnlyDictionary<string, string> args)
    {
        var delay = int.TryParse(Arg(args, "delay"), out var d) ? Math.Clamp(d, 0, MaxDelaySeconds) : 0;
        var message = Clean(Arg(args, "message"), 500).Replace('\n', ' ');
        var what = restart ? "Neustart" : "Herunterfahren";
        if (OperatingSystem.IsWindows())
        {
            var psi = Tool(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), restart ? "/r" : "/s", "/t", delay.ToString(), "/d", "p:0:0");
            if (message.Length > 0) { psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(message); }
            await RunToolAsync(psi);
        }
        else
        {
            var when = delay == 0 ? "now" : $"+{Math.Max(1, (delay + 59) / 60)}";
            Platform.MacShutdown.Requested = new(restart ? ShutdownKind.Restart : ShutdownKind.Shutdown, DateTimeOffset.UtcNow.AddMinutes(delay == 0 ? 0 : Math.Max(1, (delay + 59) / 60)));
            var psi = Tool("/sbin/shutdown", restart ? "-r" : (OperatingSystem.IsMacOS() ? "-h" : "-P"), when);
            if (message.Length > 0 && !OperatingSystem.IsMacOS()) psi.ArgumentList.Add(message);
            await RunToolAsync(psi);
        }
        return new AgentActionResult(true, delay == 0 ? $"{what} wird ausgeführt." : $"{what} in {FormatDelay(delay)} geplant.");
    }

    private static string FormatDelay(int seconds) => seconds < 60 ? $"{seconds} s" : seconds < 3600 ? $"{seconds / 60} min" : $"{seconds / 3600} h {seconds % 3600 / 60} min";

    // ---- Benachrichtigung ----
    private static async Task<AgentActionResult> MessageAsync(IReadOnlyDictionary<string, string> args)
    {
        var title = Clean(Arg(args, "title"), 100);
        if (title.Length == 0) title = "Nachricht vom IT-Support";
        var text = Clean(Arg(args, "message"), MaxMessageChars);
        if (text.Length == 0) return new AgentActionResult(false, "Die Nachricht ist leer.");
        var timeout = int.TryParse(Arg(args, "timeout"), out var t) ? Math.Clamp(t, 0, 86400) : 0;

        if (OperatingSystem.IsWindows())
        {
            var sent = SendWindowsMessage(title, text, timeout);
            return sent > 0
                ? new AgentActionResult(true, sent == 1 ? "Nachricht angezeigt." : $"Nachricht in {sent} Sitzungen angezeigt.")
                : new AgentActionResult(false, "Niemand angemeldet, die Nachricht wurde nicht angezeigt.");
        }
        if (OperatingSystem.IsLinux())
        {
            await WallAsync(title, text);
            return new AgentActionResult(true, "Nachricht an alle Terminals gesendet.");
        }
        return new AgentActionResult(false, "Benachrichtigungen gibt es auf diesem System noch nicht.");
    }

    internal static async Task WallAsync(string title, string text)
    {
        var psi = Tool("/usr/bin/wall");
        psi.RedirectStandardInput = true;
        using var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException("wall ließ sich nicht starten.");
        await p.StandardInput.WriteAsync($"{title}\n\n{text}\n");
        p.StandardInput.Close();
        await p.WaitForExitAsync();
    }

    [SupportedOSPlatform("windows")]
    private static int SendWindowsMessage(string title, string text, int timeout)
    {
        if (!Native.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var list, out var count)) return 0;
        var sent = 0;
        try
        {
            var size = Marshal.SizeOf<Native.WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<Native.WTS_SESSION_INFO>(list + i * size);
                if (info.SessionId == 0 || info.State != Native.WTSActive) continue;
                // Nicht warten: das Fenster bleibt beim Benutzer, bis er OK klickt oder die Zeit abläuft.
                if (Native.WTSSendMessage(IntPtr.Zero, info.SessionId, title, title.Length * 2, text, text.Length * 2,
                        Native.MB_ICONINFORMATION | Native.MB_SETFOREGROUND | Native.MB_TOPMOST, timeout, out _, false))
                    sent++;
            }
        }
        finally { Native.WTSFreeMemory(list); }
        return sent;
    }

    // ---- Zeitzone ----
    private static async Task<AgentActionResult> TimeZoneAsync(IReadOnlyDictionary<string, string> args)
    {
        var iana = Arg(args, "timezone");
        if (iana.Length is 0 or > 64 || !iana.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '+'))
            return new AgentActionResult(false, "Ungültige Zeitzone.");
        if (OperatingSystem.IsWindows())
        {
            // Umrechnen kann nur der Server (ab 0.82.2): Der Agent läuft ohne Sprachtabellen, darin stünden auch die Namen der Zeitzonen.
            var windows = Arg(args, "windows");
            if (windows.Length is 0 or > 64 || !windows.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '+' or '(' or ')'))
                return new AgentActionResult(false, "Dafür muss der Bastion-Server mindestens Version 0.82.2 haben.");
            await RunToolAsync(Tool(Path.Combine(Environment.SystemDirectory, "tzutil.exe"), "/s", windows));
        }
        else if (OperatingSystem.IsLinux())
            await RunToolAsync(Tool("/usr/bin/timedatectl", "set-timezone", iana));
        else if (OperatingSystem.IsMacOS())
            await RunToolAsync(Tool("/usr/sbin/systemsetup", "-settimezone", iana));
        TimeZoneInfo.ClearCachedData();
        return new AgentActionResult(true, $"Zeitzone ist jetzt {iana}.");
    }

    // ---- Wake-on-LAN ----
    private static async Task<AgentActionResult> WakeOnLanAsync(IReadOnlyDictionary<string, string> args)
    {
        var macs = Arg(args, "macs").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseMac).Where(m => m is not null).Cast<byte[]>().Take(16).ToList();
        if (macs.Count == 0) return new AgentActionResult(false, "Keine gültige MAC-Adresse.");

        var targets = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var a in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address)))
                if (SubnetBroadcast(a.Address, a.IPv4Mask) is { } b) targets.Add(b);
        // Von einem anderen Standort: gerichtet an die letzten IPs des Zielgeräts und deren /24-Broadcast (ab 0.24.0).
        foreach (var text in Arg(args, "ips").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8))
            if (IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
            {
                targets.Add(ip);
                if (SubnetBroadcast(ip, IPAddress.Parse("255.255.255.0")) is { } b24) targets.Add(b24);
            }

        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        foreach (var mac in macs)
        {
            var packet = MagicPacket(mac);
            foreach (var target in targets)
                foreach (var port in new[] { 9, 7 })
                    try { await udp.SendAsync(packet, new IPEndPoint(target, port)); } catch (SocketException) { }
        }
        return new AgentActionResult(true, $"Weckpaket für {macs.Count} Netzwerkkarte(n) an {targets.Count} Netz(e) gesendet.");
    }

    internal static byte[]? ParseMac(string text)
    {
        var hex = new string(text.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12 || text.Length > 17) return null;
        return Convert.FromHexString(hex);
    }

    internal static byte[] MagicPacket(byte[] mac)
    {
        var packet = new byte[6 + 16 * 6];
        Array.Fill(packet, (byte)0xFF, 0, 6);
        for (var i = 0; i < 16; i++) mac.CopyTo(packet, 6 + i * 6);
        return packet;
    }

    internal static IPAddress? SubnetBroadcast(IPAddress address, IPAddress? mask)
    {
        if (mask is null) return null;
        var a = address.GetAddressBytes();
        var m = mask.GetAddressBytes();
        if (a.Length != 4 || m.Length != 4 || m.All(b => b == 0)) return null;
        var b = new byte[4];
        for (var i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
        return new IPAddress(b);
    }

    // ---- Log ----
    private AgentActionResult Log(IReadOnlyDictionary<string, string> args)
    {
        var lines = int.TryParse(Arg(args, "lines"), out var n) ? Math.Clamp(n, 10, LogBuffer.MaxLines) : 500;
        // Ab 0.74.0: in Teilen, von hinten nach vorn, auf Wunsch nur Zeilen mit einem Suchwort.
        if (Arg(args, "page") == "1")
        {
            var page = log.Page(lines, Arg(args, "level"), Arg(args, "q"), Arg(args, "cursor"), AgentActions.MaxLogChars);
            return new AgentActionResult(true, "", System.Text.Json.JsonSerializer.Serialize(page, System.Text.Json.JsonSerializerOptions.Web));
        }
        var tail = log.Tail(lines, Arg(args, "level"));
        var text = string.Join('\n', tail);
        // Antwort muss in eine SignalR-Nachricht passen: notfalls nur das Ende schicken.
        var max = lines > 2000 ? AgentActions.MaxLogChars : AgentActions.MaxOutputChars;
        if (text.Length > max) text = text[(text.IndexOf('\n', text.Length - max) + 1)..];
        return new AgentActionResult(true, tail.Count == 1 ? "1 Zeile." : $"{text.AsSpan().Count('\n') + (tail.Count > 0 ? 1 : 0)} Zeilen.", text);
    }

    private AgentActionResult Verbose(AgentActionRequest request)
    {
        if (Arg(request.Args, "on") is var on && on is ("1" or "0"))
        {
            VerboseLog.Set(on == "1");
            if (VerboseLog.Until is { } until) logger.LogInformation("Ausführliches Log eingeschaltet von {User}, bis {Until:dd.MM.yyyy HH:mm}", request.RequestedBy, until.ToLocalTime());
            else logger.LogInformation("Ausführliches Log ausgeschaltet von {User}", request.RequestedBy);
        }
        return new AgentActionResult(true, "", VerboseLog.Until?.ToString("O") ?? "");
    }

    // ---- Hilfen ----
    private static ProcessStartInfo Tool(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static async Task RunToolAsync(ProcessStartInfo psi)
    {
        if (!File.Exists(psi.FileName)) throw new InvalidOperationException($"{Path.GetFileName(psi.FileName)} fehlt auf dem Gerät.");
        using var p = VerboseLog.Start(psi) ?? throw new InvalidOperationException($"{psi.FileName} ließ sich nicht starten.");
        var stderr = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await p.WaitForExitAsync(cts.Token);
        if (p.ExitCode != 0)
        {
            var err = (await stderr).Trim();
            if (err.Length == 0) err = (await stdout).Trim();
            throw new InvalidOperationException($"{Path.GetFileName(psi.FileName)} meldet Fehler {p.ExitCode}{(err.Length > 0 ? ": " + err[..Math.Min(err.Length, 300)] : "")}");
        }
    }
}
