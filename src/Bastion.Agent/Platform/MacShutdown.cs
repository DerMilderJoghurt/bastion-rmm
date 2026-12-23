using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>
/// Herunterfahren auf dem Mac (ab 0.56.0). launchd beendet den Agent beim Ausschalten genauso wie beim Stoppen des Dienstes.
/// Den Unterschied zeigen zwei Quellen: das Anmeldefenster meldet „Neustart …“ und „Ausschalten …“ über notify(3),
/// und jeder Weg über den Befehl shutdown oder reboot schreibt vorher einen Eintrag ins Anmeldeprotokoll (last).
/// </summary>
public sealed partial class MacShutdown(ILogger<MacShutdown> logger) : BackgroundService
{
    /// <summary>Vom Agent selbst ausgelöstes Ausschalten: Art und Zeitpunkt sind schon bekannt.</summary>
    internal sealed record Order(string Kind, DateTimeOffset At)
    {
        /// <summary>Endet der Agent um diese Zeit, liegt es am Ausschalten. shutdown rechnet in ganzen Minuten.</summary>
        public bool IsDue(DateTimeOffset now) => now > At - TimeSpan.FromSeconds(75) && now < At + TimeSpan.FromMinutes(5);
    }

    internal static volatile Order? Requested;

    internal sealed class State
    {
        private readonly Lock _gate = new();
        private string? _kind;

        public string? Kind { get { lock (_gate) return _kind; } }

        /// <summary>Was seit der letzten Abfrage gemeldet wurde. Ein Abbruch gilt nur, wenn nicht gleichzeitig ein neuer Versuch begann.</summary>
        public void Apply(bool shutdown, bool restart, bool cancelled)
        {
            lock (_gate)
            {
                if (cancelled) _kind = null;
                else if (restart) _kind = ShutdownKind.Restart;
                else if (shutdown) _kind = ShutdownKind.Shutdown;
            }
        }
    }

    private static readonly State Signals = new();
    private static readonly string[] Names = ["shutdownInitiated", "restartinitiated", "logoutcancelled"];
    private static int[]? _tokens;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var tokens = new int[Names.Length];
            for (var i = 0; i < Names.Length; i++)
            {
                var status = notify_register_check("com.apple.system.loginwindow." + Names[i], out tokens[i]);
                if (status != 0) { logger.LogWarning("Meldungen zum Ausschalten sind nicht verfügbar ({Status})", status); return; }
                notify_check(tokens[i], out _); // Die erste Abfrage meldet immer etwas.
            }
            _tokens = tokens;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (await timer.WaitForNextTickAsync(ct)) Poll();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { logger.LogWarning("Meldungen zum Ausschalten sind nicht verfügbar: {Message}", ex.Message); }
    }

    private static void Poll()
    {
        if (_tokens is not { } t) return;
        lock (Signals) Signals.Apply(Changed(t[0]), Changed(t[1]), Changed(t[2]));
        static bool Changed(int token) => notify_check(token, out var changed) == 0 && changed != 0;
    }

    /// <summary>Art des Herunterfahrens oder null, wenn nur der Agent endet.</summary>
    [SupportedOSPlatform("macos")]
    public static async Task<string?> DetectAsync(Func<string, string[], Task<string>> run)
    {
        try { Poll(); } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        if (Signals.Kind is { } kind) return kind;
        // Der Eintrag im Anmeldeprotokoll kommt bei „sofort“ zu spät, darum zählt der eigene Auftrag (ab 0.60.0).
        if (Requested is { } order && order.IsDue(DateTimeOffset.UtcNow)) return order.Kind;
        var last = await run("/usr/bin/last", ["-5", "shutdown"]);
        if (!IsShuttingDown(last, DateTime.Now, PlatformInfoFactory.BootTime().LocalDateTime)) return null;
        // Der Eintrag sieht bei Neustart und Ausschalten gleich aus. Welcher Befehl es war, zeigt die Prozessliste (ab 0.65.0).
        return IsRestartCommand(await run("/bin/ps", ["-axo", "command="])) ? ShutdownKind.Restart : ShutdownKind.Shutdown;
    }

    /// <summary>Läuft gerade „reboot“ oder „shutdown -r“?</summary>
    internal static bool IsRestartCommand(string processes) => RestartCommand().IsMatch(processes);

    [GeneratedRegex(@"^(?:\S*/)?(?:reboot(?:\s|$)|shutdown\s+(?:-\w+\s+)*-\w*r)", RegexOptions.Multiline)] private static partial Regex RestartCommand();

    [GeneratedRegex(@"^shutdown\s+\S*\s+\w{3}\s+(\w{3})\s+(\d{1,2})\s+(\d{1,2}):(\d{2})")] private static partial Regex LastLine();

    /// <summary>
    /// Steht ein Ausschalten aus den letzten Minuten im Protokoll, das nach dem letzten Start liegt? Die Zeilen nennen weder Jahr
    /// noch Sekunden: „shutdown  ~    Tue Dec 22 10:20“.
    /// </summary>
    internal static bool IsShuttingDown(string last, DateTime now, DateTime? boot)
    {
        foreach (var line in last.Split('\n'))
        {
            var m = LastLine().Match(line);
            if (!m.Success) continue;
            var text = $"{now.Year} {m.Groups[1].Value} {m.Groups[2].Value} {m.Groups[3].Value}:{m.Groups[4].Value}";
            if (!DateTime.TryParseExact(text, "yyyy MMM d H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
            if (at > now) at = at.AddYears(-1);
            if (now - at < TimeSpan.FromMinutes(4) && (boot is null || at > boot)) return true;
        }
        return false;
    }

    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern uint notify_register_check([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out int token);
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern uint notify_check(int token, out int check);
}
