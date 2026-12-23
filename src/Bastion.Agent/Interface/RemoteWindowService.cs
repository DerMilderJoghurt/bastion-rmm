using System.Diagnostics;
using Bastion.Agent.Channels;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Interface;

/// <summary>Hält Frage und Meldung zur Fernwartung am Bildschirm, solange es sie braucht. Das Fenster beendet sich selbst.</summary>
public sealed class RemoteWindowService(RemoteVisitors visitors, ILogger<RemoteWindowService> logger) : BackgroundService
{
    internal static readonly Version ProgramVersion = new(1, 6, 0);
    private readonly Dictionary<uint, DateTime> _started = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(stoppingToken).AsTask().ContinueWith(t => t.IsCompletedSuccessfully && t.Result, CancellationToken.None))
        {
            try
            {
                foreach (var key in visitors.MissingWindows())
                {
                    if (_started.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(6)) continue;
                    if (!OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), ProgramVersion) || AgentToolPaths.Find("connect", OwnComputer.ProgramFile) is not { } tool) continue;
                    _started[key] = DateTime.UtcNow;
                    await StartAsync(key, tool);
                }
            }
            catch (Exception ex) { logger.LogInformation("Meldung zur Fernwartung nicht gestartet: {Message}", ex.Message); }
        }
    }

    private static async Task StartAsync(uint key, string tool)
    {
        if (OperatingSystem.IsWindows()) { await new WindowsUserSession(key).RunAsync(tool, ["remote"], null); return; }
        (string File, string[] Args)? call = OperatingSystem.IsMacOS() ? ("/bin/launchctl", ["asuser", key.ToString(), "/usr/bin/sudo", "-n", "-u", $"#{key}"])
            : OperatingSystem.IsLinux() && ScreenUser.At() is { } who && who.Key == key ? UserPrograms.In(who) : null;
        if (call is not { } c) return;
        // Eigene Sitzung des Kerns, damit ein Neustart des Agents das Fenster nicht mitnimmt, ist nicht nötig: Es fragt den Agent und endet mit ihm.
        var p = Process.Start(new ProcessStartInfo(c.File, [.. c.Args, tool, "remote"]) { UseShellExecute = false })!;
        _ = p.WaitForExitAsync().ContinueWith(_ => p.Dispose());
    }
}
