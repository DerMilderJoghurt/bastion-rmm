using System.Diagnostics;
using Bastion.Agent.Actions;
using Bastion.Agent.Channels;
using Bastion.Agent.Remote.Windows;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Interface;

/// <summary>
/// Zeigt Nachrichten an Benutzer im Fenster von Bastion Connect, in der Sitzung des Empfängers. Fehlt das Programm oder meldet sich das Fenster nicht,
/// zeigt das Betriebssystem sie: Verloren gehen soll keine.
/// </summary>
public sealed class NoticeWindowService(NoticeBoard board, ILogger<NoticeWindowService> logger) : BackgroundService
{
    /// <summary>So lange darf das Programm noch herunterladen, wenn es auf dem Gerät fehlt.</summary>
    private static readonly TimeSpan Download = TimeSpan.FromSeconds(30), Pause = TimeSpan.FromSeconds(7);
    private const int MaxTries = 3;
    private readonly Dictionary<uint, (int Tries, DateTime Last)> _starts = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var news = board.Next;
            try
            {
                if (board.Any)
                {
                    var missing = await Task.Run(board.Check, stoppingToken);
                    foreach (var key in _starts.Keys.Except(missing.Select(m => m.Key)).ToList()) _starts.Remove(key);
                    foreach (var screen in missing) await ShowAsync(screen);
                    _ = board.TellAsync();
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { logger.LogInformation("Nachricht an Benutzer nicht angezeigt: {Message}", ex.Message); }
            await Task.WhenAny(news, Task.Delay(TimeSpan.FromSeconds(1), stoppingToken));
        }
    }

    private async Task ShowAsync(NoticeScreen screen)
    {
        var (tries, last) = _starts.GetValueOrDefault(screen.Key, (0, DateTime.UtcNow));
        var tool = OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), ChatWindowService.ProgramVersion) ? AgentToolPaths.Find("connect", OwnComputer.ProgramFile) : null;
        if (tool is null)
        {
            _starts[screen.Key] = (0, last);
            if (DateTime.UtcNow - last < Download) return;
        }
        else if (tries < MaxTries)
        {
            if (tries > 0 && DateTime.UtcNow - last < Pause) return;
            _starts[screen.Key] = (tries + 1, DateTime.UtcNow);
            try { await ChatWindowService.RunAsync(screen.Key, tool, "message"); }
            catch (Exception ex) { logger.LogInformation("Fenster für die Nachricht nicht gestartet: {Message}", ex.Message); }
            return;
        }
        else if (DateTime.UtcNow - last < Pause) return;
        foreach (var (notice, set) in board.TakePlain(screen.Account))
        {
            logger.LogInformation("Nachricht an {Account} zeigt das Betriebssystem, das eigene Fenster ging nicht auf", screen.Account);
            _ = Task.Factory.StartNew(() => PlainAsync(screen, notice, set), TaskCreationOptions.LongRunning).Unwrap();
        }
    }

    private async Task PlainAsync(NoticeScreen screen, NoticeDto notice, Action<string> set)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                set(NoticeStates.Shown);
                const int ok = 1, timeout = 32000;
                if (Native.WTSSendMessage(IntPtr.Zero, screen.Key, notice.Title, notice.Title.Length * 2, notice.Text, notice.Text.Length * 2,
                        Native.MB_ICONINFORMATION | Native.MB_SETFOREGROUND | Native.MB_TOPMOST, notice.Timeout, out var answer, true) && answer is ok or timeout)
                    set(answer == ok ? NoticeStates.Confirmed : NoticeStates.Closed);
                else set(NoticeStates.Missed); // abgemeldet
            }
            else if (OperatingSystem.IsMacOS())
            {
                set(NoticeStates.Shown);
                using var p = VerboseLog.Start(new ProcessStartInfo("/bin/launchctl", ["asuser", screen.Key.ToString(), "/usr/bin/sudo", "-n", "-u", $"#{screen.Key}", "/usr/bin/osascript", "-e", MacScript, notice.Title, notice.Text, notice.Timeout.ToString()])
                    { RedirectStandardOutput = true, RedirectStandardError = true })!;
                _ = p.StandardError.ReadToEndAsync();
                var answer = (await p.StandardOutput.ReadToEndAsync()).Trim();
                await p.WaitForExitAsync();
                set(p.ExitCode != 0 ? NoticeStates.Missed : answer == "OK" ? NoticeStates.Confirmed : NoticeStates.Closed);
            }
            else
            {
                await AgentActionRunner.WallAsync(notice.Title, notice.Text);
                set(NoticeStates.Sent);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Nachricht an Benutzer nicht angezeigt: {Message}", ex.Message);
            set(NoticeStates.Missed);
        }
    }

    // Alle Texte gehen als Angaben an das Skript, nie in das Skript.
    private const string MacScript = "on run argv\nset wait to (item 3 of argv) as integer\nif wait is 0 then\nset answer to display alert (item 1 of argv) message (item 2 of argv) buttons {\"OK\"} default button 1\nelse\nset answer to display alert (item 1 of argv) message (item 2 of argv) buttons {\"OK\"} default button 1 giving up after wait\nif gave up of answer then return \"\"\nend if\nreturn button returned of answer\nend run";
}
