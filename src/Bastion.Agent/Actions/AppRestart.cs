using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Agent.Channels;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Was mit einem geöffneten Programm geschieht, bevor Bastion es aktualisiert (ab Agent 0.75.0).</summary>
internal enum QuitMode { Leave, Ask, Force }

/// <summary>Ein Programm, das gerade in der Sitzung eines Benutzers läuft.</summary>
/// <param name="Session">Windows: Nummer der Sitzung, Mac: Benutzer. Dort wird es auch wieder gestartet.</param>
/// <param name="Path">Damit startet das Programm wieder; null = nur ein Hilfsprozess, den das Programm selbst mitbringt.</param>
internal sealed record RunningApp(int Pid, string Session, string? Path);

internal interface IAppControl
{
    Task<IReadOnlyList<RunningApp>> RunningAsync();
    /// <summary>Bittet das Programm, sich zu schließen, so wie es der Benutzer selbst täte.</summary>
    Task AskToQuitAsync(IReadOnlyList<RunningApp> apps);
    Task KillAsync(IReadOnlyList<RunningApp> apps);
    Task StartAsync(RunningApp app);
}

/// <summary>
/// „Beenden, aktualisieren, starten“ (ab Agent 0.75.0): schließt das Programm, wartet, bis es wirklich zu ist, aktualisiert und öffnet es
/// beim selben Benutzer wieder, auch wenn das Update nicht geklappt hat. Lief es vorher nicht, bleibt es zu.
/// </summary>
internal static class AppRestart
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public static async Task<string?> RunAsync(string name, IAppControl control, QuitMode mode, Func<Task<string?>> update, Action<string> log, TimeSpan? patience = null)
    {
        if (mode == QuitMode.Leave) return await update();
        var before = await control.RunningAsync();
        if (before.Count == 0)
        {
            log($"{name} ist nicht geöffnet.");
            return await update();
        }
        log($"{name} wird beendet …");
        await control.AskToQuitAsync(before);
        var left = await WaitAsync(control, patience ?? Patience);
        if (left.Count > 0 && mode == QuitMode.Force)
        {
            log($"{name} reagiert nicht und wird jetzt erzwungen beendet.");
            await control.KillAsync(left);
            left = await WaitAsync(control, TimeSpan.FromSeconds(5));
        }
        // Ein Programm je Sitzung und Datei. Was noch läuft, braucht keinen neuen Start.
        var closed = before.Where(a => a.Path is not null && !left.Any(l => l.Session == a.Session)).DistinctBy(a => (a.Session, a.Path)).ToList();
        try
        {
            if (left.Count > 0)
                return mode == QuitMode.Force ? $"{name} ließ sich nicht beenden. Es wurde nichts geändert."
                    : $"{name} hat sich nicht beenden lassen, vielleicht wartet dort noch eine Rückfrage oder ein ungespeichertes Dokument. Es wurde nichts geändert.";
            log($"{name} ist beendet.");
            return await update();
        }
        finally
        {
            foreach (var app in closed)
            {
                try
                {
                    await control.StartAsync(app);
                    log($"{name} wird wieder gestartet.");
                }
                // Ein Programm, das zu bleibt, macht ein gelungenes Update nicht zum Fehler.
                catch (Exception ex) { log($"[hinweis] {name} ließ sich nicht wieder starten: {ex.Message}"); }
            }
        }
    }

    private static async Task<IReadOnlyList<RunningApp>> WaitAsync(IAppControl control, TimeSpan time)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var left = await control.RunningAsync();
            if (left.Count == 0 || watch.Elapsed >= time) return left;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(1000, Math.Max(20, time.TotalMilliseconds / 10))));
        }
    }

    /// <summary>Wo das Programm zu einem Update liegt; null = unbekannt, dann rührt Bastion es nicht an.</summary>
    public static IAppControl? Find(string id, string name)
    {
        var (source, package) = id.Split(':', 2) is [var s, var p] ? (s, p) : ("", id);
        if (OperatingSystem.IsMacOS())
            return source switch
            {
                "cask" => MacUpdates.Apps().FirstOrDefault(a => a.Cask == package) is { } app ? new MacAppControl(app.Path) : null,
                "mau" => MicrosoftAutoUpdate.BundleOf(package) is { } bundle && Directory.Exists(bundle) ? new MacAppControl(bundle) : null,
                _ => null,
            };
        if (!OperatingSystem.IsWindows()) return null;
        var wanted = new AppVersionDto(name, package, "", null, source);
        var hits = (SoftwareActions.Collect() ?? []).Where(x => PackageSource.SameProgram(wanted, x.Name)).Select(FolderOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return hits.Count == 1 ? new WindowsAppControl(hits[0]) : null;
    }

    /// <summary>Programm aus der Software-Liste, bei Übernahmen ist die Kennung bekannt.</summary>
    public static IAppControl? FindInstalled(string softwareId)
        => OperatingSystem.IsWindows() && (SoftwareActions.Collect() ?? []).FirstOrDefault(x => x.Id == softwareId) is { } app && FolderOf(app) is { } folder ? new WindowsAppControl(folder) : null;

    private static string? FolderOf(SoftwareDto app)
        => OwnFolder(app.Location) ?? OwnFolder(app.File is { } f && f.LastIndexOf('\\') is > 0 and var cut ? f[..cut] : null);

    /// <summary>
    /// Nur Ordner, die einem einzelnen Programm gehören. Steht in der Registrierung bloß „C:\Program Files“, träfe das Beenden fremde Programme.
    /// </summary>
    internal static string? OwnFolder(string? path)
    {
        var folder = Environment.ExpandEnvironmentVariables(path ?? "").Trim().Trim('"').TrimEnd('\\');
        if (folder.Length < 4 || folder[1] != ':' || folder.Contains("..") || folder.Contains('/')) return null;
        var parts = folder.Split('\\')[1..];
        if (parts[0].Equals("Windows", StringComparison.OrdinalIgnoreCase)) return null;
        string[] shared = ["Program Files", "Program Files (x86)", "ProgramData", "Common Files", "Users", "AppData", "Local", "LocalLow", "Roaming", "Programs", "Microsoft", "WindowsApps", "Temp", "Desktop", "Downloads", "Documents"];
        if (shared.Contains(parts[^1], StringComparer.OrdinalIgnoreCase)) return null;
        // C:\Users\<Name> ist das Profil und kein Programm.
        return parts[0].Equals("Users", StringComparison.OrdinalIgnoreCase) && parts.Length < 3 ? null : folder;
    }
}

/// <summary>Programme eines Ordners in den Sitzungen der angemeldeten Benutzer. Dienste (Sitzung 0) bleiben außen vor.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsAppControl(string folder) : IAppControl
{
    private static readonly string TaskKill = Path.Combine(Environment.SystemDirectory, "taskkill.exe");

    internal sealed record Row(int Pid, int Parent, int Session, string Path);

    public Task<IReadOnlyList<RunningApp>> RunningAsync() => Task.Run(() =>
    {
        var rows = new List<Row>();
        using var searcher = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, SessionId, ExecutablePath FROM Win32_Process");
        using var found = searcher.Get();
        foreach (var o in found)
            using (o)
                if (o.Text("ExecutablePath") is { Length: > 0 } path)
                    rows.Add(new Row(Convert.ToInt32(o["ProcessId"]), Convert.ToInt32(o["ParentProcessId"]), Convert.ToInt32(o["SessionId"]), path));
        return Select(rows, folder);
    });

    /// <summary>Ein Prozess, den ein anderer desselben Programms gestartet hat, kommt mit diesem von selbst wieder.</summary>
    internal static IReadOnlyList<RunningApp> Select(IReadOnlyList<Row> rows, string folder)
    {
        var own = rows.Where(r => r.Session > 0 && r.Path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
        var pids = own.Select(r => r.Pid).ToHashSet();
        return [.. own.Select(r => new RunningApp(r.Pid, r.Session.ToString(), pids.Contains(r.Parent) && r.Parent != r.Pid ? null : r.Path))];
    }

    public async Task AskToQuitAsync(IReadOnlyList<RunningApp> apps)
    {
        // Ohne /F schickt taskkill den Fenstern dieselbe Nachricht wie der Klick auf das X. Das geht nur aus der Sitzung des Benutzers.
        foreach (var session in apps.GroupBy(a => a.Session))
            await new WindowsUserSession(uint.Parse(session.Key)) { Hidden = true }.RunAsync(TaskKill, [.. session.SelectMany(a => new[] { "/PID", a.Pid.ToString() })], TimeSpan.FromSeconds(15));
    }

    public Task KillAsync(IReadOnlyList<RunningApp> apps)
    {
        foreach (var app in apps)
        {
            try { using var p = Process.GetProcessById(app.Pid); p.Kill(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return Task.CompletedTask;
    }

    public async Task StartAsync(RunningApp app)
    {
        var file = app.Path!;
        // Manche Programme liegen je Version in einem eigenen Unterordner, der alte ist nach dem Update weg.
        if (!File.Exists(file))
            file = Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, Path.GetFileName(file), new System.IO.EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).MaxBy(File.GetLastWriteTimeUtc) ?? throw new FileNotFoundException("Das Programm ist nicht mehr da.")
                : throw new DirectoryNotFoundException("Das Programm ist nicht mehr da.");
        await new WindowsUserSession(uint.Parse(app.Session)).RunAsync(file, [], null);
    }
}

/// <summary>Eine App am Mac. Beendet und gestartet wird sie in der Sitzung des Benutzers, bei dem sie läuft.</summary>
internal sealed class MacAppControl(string bundle) : IAppControl
{
    // Wie „Beenden“ im Dock. Die App darf dabei nach ungespeicherten Dokumenten fragen.
    private const string Quit = """
        ObjC.import('AppKit');
        function run(argv) {
            const apps = $.NSWorkspace.sharedWorkspace.runningApplications;
            for (let i = apps.count - 1; i >= 0; i--) {
                const app = apps.objectAtIndex(i);
                const url = app.bundleURL;
                const path = url && url.path ? ObjC.unwrap(url.path) : '';
                if (path && (path === argv[0] || path.startsWith(argv[0] + '/'))) app.terminate;
            }
        }
        """;

    public async Task<IReadOnlyList<RunningApp>> RunningAsync()
    {
        var (_, output) = await UnixPackages.RunAsync("/bin/ps", ["-axo", "pid=,uid=,comm="], TimeSpan.FromSeconds(15));
        return Select(output, bundle);
    }

    /// <summary>Hilfsprogramme aus dem Inneren der App startet diese selbst wieder. Dienste von macOS (Benutzer unter 500) zählen nicht.</summary>
    internal static IReadOnlyList<RunningApp> Select(string ps, string bundle)
        => [.. ps.Split('\n').Select(l => Regex.Match(l, @"^\s*(\d+)\s+(\d+)\s+(.+?)\s*$")).Where(m => m.Success && int.Parse(m.Groups[2].Value) >= 500 && m.Groups[3].Value.StartsWith(bundle + "/", StringComparison.Ordinal))
            .Select(m => new RunningApp(int.Parse(m.Groups[1].Value), m.Groups[2].Value, m.Groups[3].Value.StartsWith(bundle + "/Contents/MacOS/", StringComparison.Ordinal) ? bundle : null))];

    public async Task AskToQuitAsync(IReadOnlyList<RunningApp> apps)
    {
        foreach (var uid in apps.Select(a => a.Session).Distinct())
            await AsUserAsync(uid, "/usr/bin/osascript", "-l", "JavaScript", "-e", Quit, bundle);
    }

    public Task KillAsync(IReadOnlyList<RunningApp> apps)
        => UnixPackages.RunAsync("/bin/kill", ["-9", .. apps.Select(a => a.Pid.ToString())], TimeSpan.FromSeconds(10));

    public async Task StartAsync(RunningApp app)
    {
        if (!Directory.Exists(bundle)) throw new DirectoryNotFoundException("Die App ist nicht mehr da.");
        // -g: Die App drängt sich nicht vor das, woran der Benutzer gerade arbeitet.
        var (code, output) = await AsUserAsync(app.Session, "/usr/bin/open", "-g", bundle);
        if (code != 0) throw new InvalidOperationException(output.Trim() is { Length: > 0 } text ? text : $"open meldet {code}.");
    }

    private static Task<(int Code, string Output)> AsUserAsync(string uid, params string[] command)
        => UnixPackages.RunAsync("/bin/launchctl", ["asuser", uid, "/usr/bin/sudo", "-u", "#" + uid, "-H", .. command], TimeSpan.FromSeconds(30));
}
