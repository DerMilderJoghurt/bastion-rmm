using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bastion.Agent.Actions;

/// <summary>Schaltet den Echtzeitschutz von Defender wieder ein, wenn er aus Bastion nur auf Zeit ausgeschaltet war (ab 0.100.0). Das geht auch ohne Verbindung und nach einem Neustart. Dazu trägt er das Ergebnis einer Prüfung beim Neustart nach (ab 0.103.2).</summary>
public sealed class DefenderKeeper(Services.DefenderWatch watch, ILogger<DefenderKeeper> logger, TimeProvider time) : BackgroundService
{
    private string? _last;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        AntivirusActions.Log = text => logger.LogInformation("{Text}", text);
        AntivirusActions.Changed = watch.Noticed;
        string? odd = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), time);
        try
        {
            do
            {
                try { AntivirusActions.AfterRestart(time.GetUtcNow()); }
                catch (Exception ex) when (ex is not OperationCanceledException) { if (ex.Message != odd) logger.LogWarning("Prüfung beim Neustart nicht ausgewertet: {Message}", odd = ex.Message); }
                try
                {
                    // Klappt es nicht, versucht er es weiter, schreibt es aber nur einmal ins Log.
                    if (await AntivirusActions.KeepAsync(time.GetUtcNow()) is { } text && text != _last) logger.LogInformation("{Text}", _last = text);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { if (ex.Message != _last) logger.LogWarning("Echtzeitschutz von Defender nicht geprüft: {Message}", _last = ex.Message); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }
}
