using System.Text.RegularExpressions;

namespace Bastion.Agent.Actions;

/// <summary>
/// Stößt die Prüfung von Microsoft Defender vor dem Start von Windows an und sagt, ob es geklappt hat (ab 0.103.2). Kurz nach dem Hochfahren lehnt Windows sie oft ab, meist mit 0x8000000a,
/// dann versucht es der Agent noch ein paarmal.
/// </summary>
internal static partial class OfflineScan
{
    /// <summary>„Die erforderlichen Daten sind noch nicht verfügbar“, Windows ist nach dem Start noch nicht so weit.</summary>
    private const string NotYet = "0x8000000a";
    /// <summary>Datei nicht gefunden: So meldet es Windows Server, wo der Ordner „Windows Defender\Offline“ leer ist. Warten hilft nicht.</summary>
    private const string Missing = "0x80070002";
    /// <summary>So lange nach dem Hochfahren gelten Fehler als vorläufig.</summary>
    internal static readonly TimeSpan Early = TimeSpan.FromMinutes(5);
    /// <summary>In diesem Ereignis nennt Defender den Code, wenn die Prüfung nicht zustande kommt. Die Meldung von PowerShell enthält ihn oft nicht.</summary>
    internal const int FailedEvent = 2031;
    /// <summary>Pause vor dem nächsten Versuch, so lange wird es überhaupt versucht, und so lange wartet die Antwort auf einen laufenden Aufruf. Der Server gibt nach vier Minuten auf.</summary>
    internal static TimeSpan Again = TimeSpan.FromSeconds(20), Patience = TimeSpan.FromSeconds(110), Limit = TimeSpan.FromSeconds(60);

    public const string Restarts = "Das Gerät startet jetzt neu und prüft vor dem Start von Windows. Das dauert bis zu 15 Minuten.";

    [GeneratedRegex("0x[0-9A-Fa-f]{8}")] private static partial Regex Code();

    /// <param name="start">Ein Versuch.</param>
    /// <param name="down">Fährt Windows schon herunter?</param>
    /// <param name="uptime">So lange läuft Windows schon.</param>
    /// <param name="late">Bekommt einen Fehler, der erst nach der Antwort feststeht.</param>
    public static async Task<(bool Ok, string Message)> RunAsync(Func<Task<PowerShellRunner.Result>> start, Func<bool> down, Action<string> log, Action<string> late, Func<TimeSpan>? uptime = null)
    {
        var began = System.Diagnostics.Stopwatch.StartNew();
        for (var n = 1; ; n++)
        {
            var (run, since) = (TryAsync(start), began.Elapsed);
            while (!run.IsCompleted && !down() && began.Elapsed - since < Limit) await Task.WhenAny(run, Task.Delay(200));
            if (!run.IsCompleted)
            {
                log(down() ? "Prüfung beim Neustart angenommen, Windows fährt herunter" : "Prüfung beim Neustart angestoßen, Windows hat noch nicht geantwortet");
                _ = run.ContinueWith(r =>
                {
                    if (r.Result is not { } fault || down()) return;
                    log($"Die Prüfung beim Neustart ließ sich doch nicht starten. {fault}");
                    late(Explain(fault));
                }, TaskScheduler.Default);
                return (true, down() ? Restarts : "Windows bereitet die Prüfung noch vor. Danach startet das Gerät von selbst neu. Passiert in den nächsten Minuten nichts, sieh im Reiter „Virenscanner“ nach.");
            }
            if (await run is not { } error)
            {
                log($"Prüfung beim Neustart angenommen{(n > 1 ? $", beim {n}. Versuch" : "")}, das Gerät startet gleich neu");
                return (true, Restarts);
            }
            log($"Die Prüfung beim Neustart ließ sich nicht starten, Versuch {n}. {error}");
            if (!(error.Contains(NotYet, StringComparison.OrdinalIgnoreCase) || uptime?.Invoke() < Early && !error.Contains(Missing, StringComparison.OrdinalIgnoreCase)) || began.Elapsed + Again > Patience) return (false, Explain(error));
            await Task.Delay(Again);
        }
    }

    /// <summary>Warum es nicht ging, null = angenommen.</summary>
    private static async Task<string?> TryAsync(Func<Task<PowerShellRunner.Result>> start)
    {
        try
        {
            var r = await start();
            return r.ExitCode == 0 ? null : r.Error.Length > 0 ? r.Error : $"Code {r.ExitCode}";
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return ex.Message; }
    }

    internal static string Explain(string error)
        => error.Contains(NotYet, StringComparison.OrdinalIgnoreCase) ? "Windows ist nach dem Start noch nicht bereit für diese Prüfung (0x8000000a). Das Gerät startet nicht neu. Versuch es in etwa zehn Minuten noch einmal."
            : error.Contains(Missing, StringComparison.OrdinalIgnoreCase) ? "Auf diesem Gerät fehlt der Teil von Defender, der vor dem Start von Windows prüft (0x80070002). Das Gerät startet nicht neu. Nimm stattdessen die vollständige Prüfung."
            : $"Die Prüfung beim Neustart ließ sich nicht starten, das Gerät startet nicht neu. {(Code().Match(error) is { Success: true } code ? $"Defender meldet {code.Value}." : $"Windows meldet: {error}")}";

    internal const string NoRecovery = "Die Windows-Wiederherstellungsumgebung ist auf diesem Gerät ausgeschaltet oder fehlt. Ohne sie gibt es keine Prüfung beim Neustart, das Gerät startet deshalb nicht neu. Einschalten geht in einer Eingabeaufforderung als Administrator mit „reagentc /enable“.";

    /// <summary>Ohne die Wiederherstellungsumgebung nimmt Defender den Auftrag manchmal an, und dann passiert nichts. „reagentc /info“ nennt ihren Ort nur, wenn sie an ist, das gilt in jeder Sprache.</summary>
    /// <returns>null = nicht zu erkennen, dann entscheidet Defender.</returns>
    internal static bool? HasRecovery(int? code, string output)
        => code != 0 || output.Split('\n').Count(l => l.Contains(':')) < 3 ? null : output.Contains(@"\\?\", StringComparison.Ordinal);

    /// <summary>Hängt den Code aus dem Protokoll von Defender an, falls er in der Meldung fehlt.</summary>
    internal static string WithCode(string error, IEnumerable<string?> fromLog)
        => Code().IsMatch(error) || fromLog.Select(t => Code().Match(t ?? "")).FirstOrDefault(m => m.Success) is not { } found ? error : $"{error} ({found.Value})".TrimStart();
}
