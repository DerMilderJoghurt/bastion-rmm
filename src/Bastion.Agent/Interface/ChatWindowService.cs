using System.Diagnostics;
using Bastion.Agent.Actions;
using Bastion.Agent.Channels;
using Bastion.Agent.Remote.Windows;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Interface;

/// <summary>Meldet eine neue Nachricht neben der Uhr des Benutzers, auch wenn das Agent-Fenster ausgeschaltet ist (ab 0.70.0). Die Meldung beendet sich selbst.</summary>
public sealed class ChatWindowService(ChatRooms rooms, ILogger<ChatWindowService> logger) : BackgroundService
{
    internal static readonly Version ProgramVersion = new(1, 12, 0);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(8);
    private readonly Dictionary<(uint, bool), DateTime> _started = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Eine neue Nachricht weckt sofort. Sonst reicht jede Sekunde ein Blick, ob ein Fenster zugegangen oder der Bildschirm wieder frei ist.
            var news = rooms.Next;
            await Task.WhenAny(news, Task.Delay(TimeSpan.FromSeconds(1), stoppingToken));
            if (!rooms.AnyWaiting) continue;
            try
            {
                if (!OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), ProgramVersion) || AgentToolPaths.Find("connect", OwnComputer.ProgramFile) is not { } tool) continue;
                foreach (var (key, account, locked) in Screens())
                {
                    if (!(locked ? rooms.NeedsLockNotice(key, account) : rooms.NeedsNotice(key, account))) continue;
                    if (_started.TryGetValue((key, locked), out var last) && DateTime.UtcNow - last < Pause) continue;
                    _started[(key, locked)] = DateTime.UtcNow;
                    if (locked && OperatingSystem.IsWindows()) WindowsSessionLauncher.StartVisible(tool, $"\"{tool}\" chatlock", key, @"winsta0\winlogon");
                    else await RunAsync(key, tool, "chat");
                }
            }
            catch (Exception ex) { logger.LogInformation("Meldung zum Chat nicht gestartet: {Message}", ex.Message); }
        }
    }

    private static List<(uint Key, string Account, bool Locked)> Screens()
        => OperatingSystem.IsWindows() ? WindowsSessions.List().Where(s => s.User.Length > 0 && s.State == "Aktiv").Select(s => (s.Id, s.User, SessionPeople.IsLocked(s.Id))).ToList()
            : ScreenUser.At() is { } who ? [(who.Key, who.Account, false)] : [];

    /// <summary>Startet Bastion Connect mit den Rechten des Benutzers an seinem Bildschirm.</summary>
    internal static async Task RunAsync(uint key, string tool, string command)
    {
        if (OperatingSystem.IsWindows()) { await new WindowsUserSession(key).RunAsync(tool, [command], null); return; }
        (string File, string[] Args)? call = OperatingSystem.IsMacOS() ? ("/bin/launchctl", ["asuser", key.ToString(), "/usr/bin/sudo", "-n", "-u", $"#{key}"])
            : OperatingSystem.IsLinux() && ScreenUser.At() is { } who && who.Key == key ? UserPrograms.In(who) : null;
        if (call is not { } c) return;
        var p = VerboseLog.Start(new ProcessStartInfo(c.File, [.. c.Args, tool, command]) { UseShellExecute = false })!;
        _ = p.WaitForExitAsync().ContinueWith(_ => p.Dispose());
    }
}
