namespace Bastion.Agent.RustDesk;

/// <summary>
/// RustDesk auf dem Mac. Sein eigener Weg zum Dienst fragt am Bildschirm nach dem Administrator, deshalb legt der Agent dieselben launchd-Dateien an.
/// Bildschirmaufnahme und Bedienungshilfen muss der Benutzer in den Systemeinstellungen selbst erlauben, das gibt macOS so vor.
/// </summary>
public sealed class MacRustDesk(ILogger logger) : RustDeskProgram(logger)
{
    private const string App = "/Applications/RustDesk.app";
    private const string Daemon = "/Library/LaunchDaemons/com.carriez.RustDesk_service.plist";
    private const string Agent = "/Library/LaunchAgents/com.carriez.RustDesk_server.plist";
    private const string DaemonLabel = "com.carriez.RustDesk_service", AgentLabel = "com.carriez.RustDesk_server";
    private static readonly TimeSpan Short = TimeSpan.FromMinutes(1);

    public override string PackageKind => "dmg";
    protected override string Executable => App + "/Contents/MacOS/RustDesk";

    public override async Task InstallAsync(string file, CancellationToken ct)
    {
        var mount = Directory.CreateTempSubdirectory("bastion-rustdesk-").FullName;
        await CheckedAsync("/usr/bin/hdiutil", ["attach", "-nobrowse", "-readonly", "-mountpoint", mount, file], TimeSpan.FromMinutes(5), ct);
        try
        {
            await StopAsync(ct);
            var error = await Actions.AppSwap.RunAsync(App, async () =>
            {
                await CheckedAsync("/usr/bin/ditto", [Path.Combine(mount, "RustDesk.app"), App], TimeSpan.FromMinutes(5), ct);
                return null;
            });
            if (error is not null) throw new InvalidOperationException(error);
        }
        catch when (File.Exists(Daemon))
        {
            // Die alte Fassung ist wieder da und soll weiterlaufen.
            await StartAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            await RunAsync("/usr/bin/hdiutil", ["detach", mount, "-force"], Short, CancellationToken.None);
            try { Directory.Delete(mount); } catch (IOException) { }
        }
        // Der Dienst läuft als root: Niemand sonst darf sein Programm ändern können.
        await CheckedAsync("/usr/sbin/chown", ["-R", "root:wheel", App], Short, ct);
        await CheckedAsync("/bin/chmod", ["-R", "go-w", App], Short, ct);
        await WriteAsync(Daemon, DaemonPlist, ct);
        await WriteAsync(Agent, AgentPlist, ct);
        if (await StartAsync(ct) is { } failed) throw new InvalidOperationException(failed);
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
    }

    /// <summary>Startet beide Teile. Gibt die Fehlermeldung zum Dienst zurück oder null.</summary>
    private static async Task<string?> StartAsync(CancellationToken ct)
    {
        var (code, output) = await RunAsync("/bin/launchctl", ["bootstrap", "system", Daemon], Short, ct);
        if (await ConsoleUserAsync(ct) is { } uid) await RunAsync("/bin/launchctl", ["bootstrap", $"gui/{uid}", Agent], Short, ct);
        return code == 0 ? null : $"launchctl meldet {code}: {LastLine(output) ?? "keine Ausgabe"}";
    }

    public override async Task UninstallAsync(CancellationToken ct)
    {
        await StopAsync(ct);
        File.Delete(Daemon);
        File.Delete(Agent);
        if (Directory.Exists(App)) Directory.Delete(App, true);
        const string settings = "/var/root/Library/Preferences/com.carriez.RustDesk";
        if (Directory.Exists(settings)) Directory.Delete(settings, true);
    }

    /// <summary>Beendet beide Teile. Laufen sie nicht, meldet launchctl nur einen Fehler.</summary>
    private static async Task StopAsync(CancellationToken ct)
    {
        await RunAsync("/bin/launchctl", ["bootout", $"system/{DaemonLabel}"], Short, ct);
        if (await ConsoleUserAsync(ct) is { } uid) await RunAsync("/bin/launchctl", ["bootout", $"gui/{uid}/{AgentLabel}"], Short, ct);
    }

    private static async Task<string?> ConsoleUserAsync(CancellationToken ct)
        => (await RunAsync("/usr/bin/stat", ["-f", "%u", "/dev/console"], Short, ct, stdoutOnly: true)).Output.Trim() is { Length: > 0 } uid && uid != "0" && uid.All(char.IsAsciiDigit) ? uid : null;

    private static async Task WriteAsync(string path, string content, CancellationToken ct)
    {
        await File.WriteAllTextAsync(path, content, ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        await CheckedAsync("/usr/sbin/chown", ["root:wheel", path], Short, ct);
    }

    // Inhalt wie in src/platform/privileges_scripts von RustDesk.
    internal const string DaemonPlist = $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key><string>{DaemonLabel}</string>
            <key>AssociatedBundleIdentifiers</key><string>com.carriez.rustdesk</string>
            <key>KeepAlive</key><true/>
            <key>ThrottleInterval</key><integer>1</integer>
            <key>ProgramArguments</key><array><string>{App}/Contents/MacOS/service</string></array>
            <key>RunAtLoad</key><true/>
            <key>WorkingDirectory</key><string>{App}/Contents/MacOS/</string>
            <key>StandardErrorPath</key><string>/var/log/rustdesk_service.err</string>
            <key>StandardOutPath</key><string>/var/log/rustdesk_service.out</string>
        </dict>
        </plist>
        """;

    internal const string AgentPlist = $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key><string>{AgentLabel}</string>
            <key>AssociatedBundleIdentifiers</key><string>com.carriez.rustdesk</string>
            <key>LimitLoadToSessionType</key><array><string>LoginWindow</string><string>Aqua</string></array>
            <key>KeepAlive</key><dict><key>SuccessfulExit</key><false/><key>AfterInitialDemand</key><false/></dict>
            <key>ThrottleInterval</key><integer>1</integer>
            <key>RunAtLoad</key><true/>
            <key>ProgramArguments</key><array><string>{App}/Contents/MacOS/RustDesk</string><string>--server</string></array>
            <key>WorkingDirectory</key><string>{App}/Contents/MacOS/</string>
            <key>ProcessType</key><string>Interactive</string>
        </dict>
        </plist>
        """;
}
