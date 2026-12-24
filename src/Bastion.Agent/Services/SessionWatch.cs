using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Services;

/// <summary>Beobachtet, wer angemeldet ist, und ob gesperrt oder getrennt (ab 0.78.0). Der Server erfährt jede Änderung sofort, gespeichert wird hier nichts.</summary>
public sealed class SessionWatch(ILogger<SessionWatch> logger, TimeProvider time) : BackgroundService
{
    /// <summary>Unter Windows kostet das Nachsehen nichts, sonst startet dafür jedes Mal ein Programm.</summary>
    private static readonly TimeSpan Every = OperatingSystem.IsWindows() ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private DeviceSessionsDto? _current;
    private Func<DeviceSessionsDto, Task>? _send;

    /// <summary>Nach jedem Verbinden zuerst der ganze Stand.</summary>
    public Task ConnectedAsync(Func<DeviceSessionsDto, Task> send)
    {
        DeviceSessionsDto? now;
        lock (_gate) (_send, now) = (send, _current);
        return now is null ? Task.CompletedTask : SendAsync(send, now);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Every, time);
        var failed = false;
        try
        {
            do
            {
                try
                {
                    if (Read() is { } found) await SeenAsync(found, PlatformInfoFactory.BootTime());
                    failed = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (!failed) logger.LogDebug("Angemeldete Benutzer nicht lesbar: {Message}", ex.Message);
                    failed = true;
                }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    internal async Task SeenAsync(IReadOnlyList<DeviceSessionDto> found, DateTimeOffset boot)
    {
        Func<DeviceSessionsDto, Task>? send;
        DeviceSessionsDto next;
        lock (_gate)
        {
            next = Next(_current, found, time.GetUtcNow(), boot);
            if (_current is { } old && old.EmptySince == next.EmptySince && old.Users.SequenceEqual(next.Users)) return;
            (_current, send) = (next, _send);
        }
        if (send is not null) await SendAsync(send, next);
    }

    /// <summary>Der neue Stand. Was gleich geblieben ist, behält seinen Zeitpunkt, was sich geändert hat, zählt ab jetzt.</summary>
    internal static DeviceSessionsDto Next(DeviceSessionsDto? before, IReadOnlyList<DeviceSessionDto> found, DateTimeOffset now, DateTimeOffset boot)
    {
        // Ist jemand mehrfach angemeldet, zählt die Sitzung, in der er am ehesten arbeitet.
        var users = found.GroupBy(u => u.User, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(u => Order(u.State)).First())
            .Select(u =>
            {
                var old = before?.Users.FirstOrDefault(x => string.Equals(x.User, u.User, StringComparison.OrdinalIgnoreCase));
                return u with { Since = old?.State == u.State ? old.Since : u.Since ?? (before is null ? null : now) };
            })
            .OrderBy(u => Order(u.State)).ThenBy(u => u.User, StringComparer.OrdinalIgnoreCase).Take(DeviceSessionsDto.Max).ToList();
        if (users.Count > 0) return new(users, null);
        // Kurz nach dem Einschalten war sicher noch niemand da, sonst weiß es der Agent bei seinem Start nicht.
        return new([], before is null ? now - boot < TimeSpan.FromMinutes(3) ? boot : null : before.Users.Count == 0 ? before.EmptySince : now);
    }

    private static int Order(string state) => SessionStates.All.ToList().IndexOf(state) is >= 0 and var at ? at : 9;

    private async Task SendAsync(Func<DeviceSessionsDto, Task> send, DeviceSessionsDto now)
    {
        try { await send(now); }
        catch (Exception ex) { logger.LogDebug("Angemeldete Benutzer nicht gemeldet: {Message}", ex.Message); } // kommt mit der nächsten Verbindung
    }

    // ---- Lesen ----
    /// <returns>null, wenn es sich hier nicht feststellen lässt.</returns>
    private static IReadOnlyList<DeviceSessionDto>? Read()
        => OperatingSystem.IsWindows() ? Windows()
            : OperatingSystem.IsMacOS() ? Run("/usr/sbin/ioreg", "-n", "Root", "-d1", "-a") is { Length: > 0 } root ? ParseMac(root) : null
            : Run("loginctl", "list-sessions", "--no-legend") is { } list ? Linux(list)
            : Run("who") is { } who ? ParseWho(who) : null;

    [SupportedOSPlatform("windows")]
    private static List<DeviceSessionDto> Windows()
        => [.. WindowsSessions.List().Where(s => s.User.Length > 0).Select(s => s.State != "Aktiv"
            ? new DeviceSessionDto(s.User, SessionStates.Disconnected, TerminalSessionActions.DisconnectedSince(s.Id))
            : new DeviceSessionDto(s.User, Bastion.Agent.Interface.SessionPeople.IsLocked(s.Id) ? SessionStates.Locked : SessionStates.Active, null))];

    private static List<DeviceSessionDto> Linux(string list)
    {
        var ids = list.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()).OfType<string>().Take(DeviceSessionsDto.Max).ToList();
        return ids.Count == 0 ? [] : ParseLogind(Run("loginctl", ["show-session", .. ids, "-p", "Name", "-p", "Class", "-p", "State", "-p", "Active", "-p", "Seat", "-p", "LockedHint"]) ?? "");
    }

    /// <summary>Je Sitzung ein Absatz „Name=…“. Ohne eigenen Bildschirm (SSH) ist eine Sitzung immer aktiv.</summary>
    internal static List<DeviceSessionDto> ParseLogind(string output)
    {
        List<DeviceSessionDto> result = [];
        foreach (var block in output.Replace("\r", "", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var p = block.Split('\n').Select(l => l.Split('=', 2)).Where(f => f.Length == 2).DistinctBy(f => f[0]).ToDictionary(f => f[0], f => f[1].Trim());
            if (p.GetValueOrDefault("Class") is not ("user" or "user-early" or "user-light") || p.GetValueOrDefault("State") == "closing" || p.GetValueOrDefault("Name") is not { Length: > 0 } name) continue;
            result.Add(new(name, p.GetValueOrDefault("LockedHint") == "yes" ? SessionStates.Locked : p.GetValueOrDefault("Seat") is { Length: > 0 } && p.GetValueOrDefault("Active") == "no" ? SessionStates.Disconnected : SessionStates.Active, null));
        }
        return result;
    }

    internal static List<DeviceSessionDto> ParseWho(string output)
        => [.. output.Split('\n').Select(l => l.Split(' ', 2)[0].Trim()).Where(n => n.Length > 0).Select(n => new DeviceSessionDto(n, SessionStates.Active, null))];

    /// <summary>IOConsoleUsers aus ioreg: alle am Bildschirm angemeldeten Benutzer, auch die beim schnellen Benutzerwechsel im Hintergrund.</summary>
    internal static List<DeviceSessionDto> ParseMac(string plist)
    {
        if (PropertyList.Parse(Encoding.UTF8.GetBytes(plist))?.GetValueOrDefault("IOConsoleUsers") is not IEnumerable<object?> users) return [];
        return [.. users.OfType<IReadOnlyDictionary<string, object?>>()
            .Where(u => u.GetValueOrDefault("kCGSSessionUserNameKey") is string { Length: > 0 } && Convert.ToInt64(u.GetValueOrDefault("kCGSSessionUserIDKey") ?? 0L, System.Globalization.CultureInfo.InvariantCulture) >= 500 && u.GetValueOrDefault("kCGSessionLoginDoneKey") is not false)
            .Select(u => new DeviceSessionDto((string)u["kCGSSessionUserNameKey"]!, u.GetValueOrDefault("kCGSSessionOnConsoleKey") is false ? SessionStates.Disconnected
                : u.GetValueOrDefault("CGSSessionScreenIsLocked") is true ? SessionStates.Locked : SessionStates.Active, null))];
    }

    /// <summary>Ohne Eintrag im ausführlichen Log, das kommt alle paar Sekunden vor.</summary>
    private static string? Run(string file, params string[] args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
