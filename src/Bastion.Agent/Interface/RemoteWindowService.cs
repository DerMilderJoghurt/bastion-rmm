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
                    await ChatWindowService.RunAsync(key, tool, "remote");
                }
            }
            catch (Exception ex) { logger.LogInformation("Meldung zur Fernwartung nicht gestartet: {Message}", ex.Message); }
        }
    }
}
