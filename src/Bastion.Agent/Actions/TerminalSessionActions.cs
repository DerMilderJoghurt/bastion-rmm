using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Angemeldete Benutzer auf einem Terminalserver ansehen und abmelden (ab 0.46.0).</summary>
public static class TerminalSessionActions
{
    private static readonly TimeSpan LogoffWait = TimeSpan.FromSeconds(25);

    [SupportedOSPlatform("windows")]
    public static AgentActionResult List()
        => new(true, "", JsonSerializer.Serialize(Sessions(), JsonSerializerOptions.Web));

    [SupportedOSPlatform("windows")]
    internal static List<TerminalSessionDto> Sessions()
    {
        var result = new List<TerminalSessionDto>();
        if (!Native.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buffer, out var count))
            throw new InvalidOperationException($"Die Sitzungen lassen sich nicht abfragen (Fehler {Marshal.GetLastWin32Error()}).");
        try
        {
            var console = Native.WTSGetActiveConsoleSessionId();
            var size = Marshal.SizeOf<Native.WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var entry = Marshal.PtrToStructure<Native.WTS_SESSION_INFO>(buffer + i * size);
                if (entry.SessionId == 0 || Info(entry.SessionId) is not { UserName.Length: > 0 } info) continue;
                var client = WindowsSessions.Query(entry.SessionId, Native.WTSClientName);
                result.Add(new TerminalSessionDto(entry.SessionId, UserOf(info), StateOf(entry.State), Time(info.LogonTime),
                    IdleSeconds(entry.State, info.CurrentTime, info.LastInputTime, info.DisconnectTime),
                    client.Length > 0 ? client : null, entry.SessionId == console));
            }
        }
        finally { Native.WTSFreeMemory(buffer); }
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static Native.WTSINFO? Info(uint session)
    {
        if (!Native.WTSQuerySessionInformation(IntPtr.Zero, session, Native.WTSSessionInfo, out var buffer, out var bytes)) return null;
        try { return bytes >= Marshal.SizeOf<Native.WTSINFO>() ? Marshal.PtrToStructure<Native.WTSINFO>(buffer) : null; }
        finally { Native.WTSFreeMemory(buffer); }
    }

    [SupportedOSPlatform("windows")]
    private static string UserOf(Native.WTSINFO info) => info.Domain.Length > 0 ? $"{info.Domain}\\{info.UserName}" : info.UserName;

    internal static string StateOf(int state) => state switch { 0 => "active", 1 or 2 => "connected", 4 => "disconnected", _ => "other" };

    /// <summary>Seit wann eine Sitzung getrennt ist, laut Windows.</summary>
    [SupportedOSPlatform("windows")]
    internal static DateTimeOffset? DisconnectedSince(uint session) => Info(session) is { } info ? Time(info.DisconnectTime) : null;

    private static DateTimeOffset? Time(long fileTime) => fileTime > 0 ? DateTimeOffset.FromFileTime(fileTime).ToUniversalTime() : null;

    /// <summary>Leerlauf in Sekunden: seit der letzten Eingabe, bei getrennten Sitzungen mindestens seit dem Trennen. Zeiten als FILETIME.</summary>
    internal static long? IdleSeconds(int state, long now, long lastInput, long disconnected)
    {
        var since = lastInput > 0 ? lastInput : state == 4 ? disconnected : 0;
        return since <= 0 || now <= 0 ? null : Math.Max(0, (now - since) / TimeSpan.TicksPerSecond);
    }

    /// <summary>Prüft id und user; der Benutzername schützt davor, eine inzwischen neu vergebene Sitzungsnummer abzumelden.</summary>
    internal static string? Validate(IReadOnlyDictionary<string, string> args, out uint id, out string user)
    {
        user = args.GetValueOrDefault("user") ?? "";
        if (!uint.TryParse(args.GetValueOrDefault("id"), NumberStyles.None, CultureInfo.InvariantCulture, out id) || id is 0 or > 65535) return "Die Sitzung ist ungültig.";
        return user.Length is 0 or > 200 ? "Der Benutzer fehlt." : null;
    }

    [SupportedOSPlatform("windows")]
    public static async Task<AgentActionResult> LogoffAsync(IReadOnlyDictionary<string, string> args)
    {
        if (Validate(args, out var id, out var user) is { } error) return new(false, error);
        bool StillThere() => Info(id) is { UserName.Length: > 0 } info && string.Equals(UserOf(info), user, StringComparison.OrdinalIgnoreCase);
        if (!StillThere()) return new(false, $"{user} ist in dieser Sitzung nicht mehr angemeldet.");
        if (!Native.WTSLogoffSession(IntPtr.Zero, id, false))
            return new(false, $"{user} ließ sich nicht abmelden (Fehler {Marshal.GetLastWin32Error()}).");
        // Programme dürfen beim Abmelden noch aufräumen; so lange nachsehen, ob die Sitzung verschwindet.
        var until = DateTime.UtcNow + LogoffWait;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(500);
            if (!StillThere()) return new(true, $"{user} wurde abgemeldet.");
        }
        return new(true, $"{user} wird abgemeldet, Windows beendet noch Programme.");
    }
}
