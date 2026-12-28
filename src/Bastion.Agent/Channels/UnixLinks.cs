using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Channels;

/// <summary>
/// Bastion-Links unter Linux und macOS (ab 0.52.0). Zuständig ist „Bastion Connect“, das der Agent als Zusatzprogramm lädt
/// und beim Desktop anmeldet. Es gibt den Link über einen Socket hierher. Ist Bastion Connect selbst installiert, bleibt es
/// zuständig. Geräte ohne grafische Oberfläche machen nicht mit.
/// </summary>
internal static class UnixLinks
{
    private const string DesktopFile = "/usr/share/applications/bastion-agent-connect.desktop", PanelFile = "/usr/share/applications/bastion-agent-window.desktop", LinuxProgram = "/usr/bin/bastion-connect";
    internal const string MacApp = "/Applications/Bastion Connect.app";
    private const string MacSettings = "/Library/Application Support/Bastion Connect/config.json";
    private static readonly string MacMarker = Path.Combine(MacApp, "Contents/Resources/agent-version");
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);

    private static string SocketFolder => (OperatingSystem.IsMacOS() ? "/var/run" : "/run") + "/bastion-agent";

    public static bool HasDesktop()
        => OperatingSystem.IsMacOS() || OperatingSystem.IsLinux() && (HasSessions("/usr/share/xsessions") || HasSessions("/usr/share/wayland-sessions"));

    private static bool HasSessions(string directory)
    {
        try { return Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.desktop").Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static async Task RunAsync(OwnComputer ownComputer, ILogger logger, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows() || Environment.UserName != "root") return;
        while (!HasDesktop())
        {
            await Task.Delay(TimeSpan.FromHours(1), ct).ContinueWith(_ => { }, CancellationToken.None);
            if (ct.IsCancellationRequested) return;
        }
        try
        {
            using var listener = Listen("link.sock");
            var registration = RegisterLoopAsync(logger, ct);
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptAsync(ct);
                _ = ServeAsync(client, ownComputer, logger, ct);
            }
            await registration;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException) { logger.LogWarning("Bastion-Links lassen sich nicht einrichten: {Message}", ex.Message); }
    }

    /// <summary>Den Ordner legt der Agent an, er gehört root. So kann kein anderes Programm den Socket unterschieben.</summary>
    internal static string PathOf(string name) => Path.Combine(SocketFolder, name);

    [UnsupportedOSPlatform("windows")]
    internal static Socket Listen(string name)
    {
        var path = PathOf(name);
        const UnixFileMode folder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        Directory.CreateDirectory(SocketFolder, folder);
        File.Delete(path);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(path));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
        socket.Listen(4);
        return socket;
    }

    private static async Task ServeAsync(Socket client, OwnComputer ownComputer, ILogger logger, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                if (await HelperSession.AccountOfAsync(client) is not { } account) return;
                await using var stream = new NetworkStream(client);
                if (await LinkHandler.ReadLinkAsync(stream, ct) is { } link) await ownComputer.OpenLinkAsync(link, new HelperSession(client, account));
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { logger.LogDebug(ex, "Bastion-Link nicht angenommen"); }
        }
    }

    // ---- Anmeldung beim Desktop ----
    private static async Task RegisterLoopAsync(ILogger logger, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await RegisterAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { logger.LogWarning("Bastion-Links lassen sich nicht einrichten: {Message}", ex.Message); }
            await Task.Delay(CheckInterval, ct).ContinueWith(_ => { }, CancellationToken.None); // Das Programm kann später kommen oder erneuert werden.
        }
    }

    private static async Task RegisterAsync()
    {
        if (AgentToolPaths.Find("connect", OwnComputer.ProgramFile) is not { } program) return;
        if (OperatingSystem.IsMacOS()) { await RegisterMacAsync(program); return; }
        if (File.Exists(LinuxProgram)) { if (File.Exists(DesktopFile)) await RemoveDesktopFileAsync(); return; }
        var entry = DesktopEntry(program);
        if (File.Exists(DesktopFile) && await File.ReadAllTextAsync(DesktopFile) == entry) return;
        Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!);
        await File.WriteAllTextAsync(DesktopFile, entry);
        await RunAsync("update-desktop-database", "-q", "/usr/share/applications");
    }

    internal static string DesktopEntry(string program) => $"""
        [Desktop Entry]
        Type=Application
        Name=Bastion Connect
        Comment=SSH, RDP und VPN zu Geräten in Bastion
        Exec="{program}" agent-link %u
        Icon={Path.Combine(Path.GetDirectoryName(program)!, "icon.png")}
        Terminal=false
        Categories=Network;RemoteAccess;
        MimeType=x-scheme-handler/{ConnectLink.Scheme};
        StartupNotify=false
        StartupWMClass=bastion-connect

        """.ReplaceLineEndings("\n");

    /// <summary>Eintrag „Bastion Agent“ im Startmenü (ab 0.61.0).</summary>
    /// <param name="program">null = das Fenster ist ausgeschaltet, der Eintrag verschwindet.</param>
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public static async Task OfferPanelAsync(string? program, string? name = null)
    {
        if (program is null) { File.Delete(PanelFile); return; }
        var entry = PanelEntry(program, name);
        if (File.Exists(PanelFile) && await File.ReadAllTextAsync(PanelFile) == entry) return;
        Directory.CreateDirectory(Path.GetDirectoryName(PanelFile)!);
        await File.WriteAllTextAsync(PanelFile, entry);
    }

    /// <param name="name">Eigener Name aus dem Branding (ab Agent 0.77.0), leer = „Bastion Agent“.</param>
    internal static string PanelEntry(string program, string? name = null) => $"""
        [Desktop Entry]
        Type=Application
        Name={EntryName(name)}
        Comment=Dieser Computer in Bastion: Hardware, Software, Updates und Fernwartung
        Comment[en]=This computer in Bastion: hardware, software, updates and remote support
        Exec="{program}" panel
        Icon={Path.Combine(Path.GetDirectoryName(program)!, "icon.png")}
        Terminal=false
        Categories=System;
        StartupNotify=false
        StartupWMClass=bastion-agent

        """.ReplaceLineEndings("\n");

    private static string EntryName(string? name)
        => new string([.. (name ?? "").Where(c => c >= ' ')]).Trim() is { Length: > 0 } own ? own.Replace("\\", "\\\\") : Interface.PanelShortcuts.DefaultName;

    /// <summary>Jemand hat „Bastion Connect“ selbst installiert. Landet nur die App im Papierkorb, bleiben die Einstellungen liegen: Dann übernimmt der Agent (ab 0.104.0).</summary>
    private static bool SelfInstalled => File.Exists(MacSettings) && Directory.Exists(MacApp) && !File.Exists(MacMarker);

    /// <summary>macOS öffnet Links nur mit Programmen, die als Paket im Programme-Ordner liegen.</summary>
    private static async Task RegisterMacAsync(string program)
    {
        if (SelfInstalled) return;
        var version = AgentToolPaths.CurrentVersion("connect") ?? "";
        if (Directory.Exists(MacApp) && (!File.Exists(MacMarker) || await File.ReadAllTextAsync(MacMarker) == version)) return;
        var source = program[..(program.IndexOf(".app/", StringComparison.Ordinal) + 4)];
        if (await Actions.AppSwap.RunAsync(MacApp, async () => { await RunAsync("/bin/cp", "-R", source, MacApp); return File.Exists(Path.Combine(MacApp, "Contents/Info.plist")) ? null : "unvollständig"; }) is { } error)
            throw new IOException(error);
        await File.WriteAllTextAsync(MacMarker, version);
        await RunAsync("/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister", "-f", MacApp);
    }

    /// <summary>Version des Programms, das auf dem Mac Links und Symbol übernimmt, egal wer es installiert hat.</summary>
    internal static Version? MacAppVersion()
    {
        var info = Path.Combine(MacApp, "Contents/Info.plist");
        return File.Exists(info) ? VersionOf(File.ReadAllText(info)) : null;
    }

    internal static Version? VersionOf(string plist)
        => System.Text.RegularExpressions.Regex.Match(plist, @"<key>CFBundleShortVersionString</key>\s*<string>([\d.]+)</string>") is { Success: true } m && Version.TryParse(m.Groups[1].Value, out var v) ? v : null;

    /// <summary>Beim Deinstallieren des Agents aufräumen, aber nur, was er selbst angelegt hat.</summary>
    public static void Unregister()
    {
        if (File.Exists(DesktopFile)) RemoveDesktopFileAsync().GetAwaiter().GetResult();
        File.Delete(PanelFile);
        Interface.PanelShortcuts.Remove();
        if (OperatingSystem.IsMacOS() && File.Exists(MacMarker) && !SelfInstalled) Directory.Delete(MacApp, true);
    }

    private static async Task RemoveDesktopFileAsync()
    {
        File.Delete(DesktopFile);
        await RunAsync("update-desktop-database", "-q", "/usr/share/applications");
    }

    private static async Task RunAsync(string file, params string[] args)
    {
        try
        {
            using var process = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true });
            if (process is not null) await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or TimeoutException) { } // Hilfsprogramm fehlt, geht auch ohne
    }
}
