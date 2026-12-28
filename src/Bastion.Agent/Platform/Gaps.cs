using System.Management;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>
/// Merkt sich beim Auslesen, ob etwas nicht geantwortet hat (ab 0.80.1). „Nichts da“ und „keine Antwort“ sehen sonst gleich aus: Kurz nach dem Start
/// und beim Herunterfahren antwortet z. B. WMI nicht, und der Server hielte Leeres für den neuen Stand.
/// </summary>
internal static class Gaps
{
    private sealed class Mark { public volatile bool Set; }
    private static readonly AsyncLocal<Mark?> Current = new();

    /// <summary>Hier fehlt etwas, obwohl es das geben könnte. Was es auf dem Gerät gar nicht gibt, ist keine Lücke.</summary>
    public static void Note() { if (Current.Value is { } mark) mark.Set = true; }

    /// <summary>Im laufenden <see cref="Watch{T}"/> fehlt schon etwas.</summary>
    public static bool Noted => Current.Value is { Set: true };

    public static (T Value, bool Gap) Watch<T>(Func<T> read)
    {
        var (outer, mark) = (Current.Value, new Mark());
        Current.Value = mark;
        try { return (read(), mark.Set); }
        finally
        {
            Current.Value = outer;
            if (mark.Set && outer is not null) outer.Set = true;
        }
    }

    public static async Task<(T Value, bool Gap)> WatchAsync<T>(Func<Task<T>> read)
    {
        var mark = new Mark();
        Current.Value = mark; // gilt nur bis zum Ende dieser Methode
        return (await read(), mark.Set);
    }

    /// <summary>
    /// Von außen beendet, etwa beim Herunterfahren: Die Ausgabe ist womöglich nur halb da. Unter Windows sind auch große und negative Codes gewöhnliche
    /// Fehler (w32tm meldet z. B. 0x80070426, wenn der Zeitdienst nicht läuft), dort zählen nur die Codes für ein erzwungenes Ende.
    /// </summary>
    public static bool Killed(int exitCode) => Killed(exitCode, OperatingSystem.IsWindows());

    internal static bool Killed(int exitCode, bool windows)
        => windows ? unchecked((uint)exitCode) is 0xC000013A or 0xC0000142 or 0x40010004 : exitCode is > 128 or < 0;

    /// <summary>WMI hat gerade nicht geantwortet, etwa kurz nach dem Start oder beim Herunterfahren. Später klappt dieselbe Abfrage meist.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static bool Passing(Exception ex) => ex is System.Runtime.InteropServices.COMException or ManagementException { ErrorCode: ManagementStatus.InitializationFailure or ManagementStatus.TransportFailure
        or ManagementStatus.ProviderLoadFailure or ManagementStatus.CallCanceled or ManagementStatus.ShuttingDown or ManagementStatus.ServerTooBusy or ManagementStatus.Timedout };

    /// <summary>Grund fürs Log. Kurz nach dem Start hat Windows oft keinen Text zu seinem Fehler, dann stehen Art und Code da.</summary>
    internal static string Reason(Exception ex)
    {
        var e = ex is InvalidOperationException { InnerException: { } inner } ? inner : ex;
        if ((CleanText.Of(e.Message) ?? CleanText.Of(ex.Message))?.Trim() is { Length: > 0 } text) return text;
        return OperatingSystem.IsWindows() && e is ManagementException wmi ? $"WMI meldet {wmi.ErrorCode}, 0x{(uint)wmi.ErrorCode:X8}" : $"{e.GetType().Name}, 0x{e.HResult:X8}";
    }

    /// <summary>So lange nach dem Hochfahren kann Windows noch Abfragen ablehnen, die es danach beantwortet. Windows Server 2025 meldet dann sogar „Zugriff verweigert“.</summary>
    internal static readonly TimeSpan Booting = TimeSpan.FromMinutes(10);
    internal static bool JustBooted(long uptime) => uptime < Booting.TotalMilliseconds;

    /// <summary>Windows ist gerade erst hochgefahren und hat deshalb abgelehnt.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static bool Early(Exception ex, long uptime)
        => JustBooted(uptime) && (ex is InvalidOperationException { InnerException: { } inner } ? inner : ex) is var e && (e is UnauthorizedAccessException or ManagementException { ErrorCode: ManagementStatus.AccessDenied } || Passing(e));
}
