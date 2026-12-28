using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bastion.Agent.Actions;

/// <summary>
/// Sieht alle fünf Minuten nach, ob die Vorgaben aus dem Patchmanagement am Gerät noch gelten (ab 0.94.1), auch ohne Verbindung zu Bastion. Die Einstellung für andere
/// Microsoft-Produkte prüft er nur stündlich, dafür muss er Windows Update fragen.
/// </summary>
public sealed class AutomaticKeeper(ILogger<AutomaticKeeper> logger, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private const int Hourly = 12;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            for (var round = 1; await timer.WaitForNextTickAsync(ct); round++)
            {
                try
                {
                    if (WindowsAutomatic.Keep()) logger.LogInformation("Die automatischen Updates von Windows waren wieder eingeschaltet. Für das Gerät gilt eine Patch-Richtlinie, der Agent hat sie ausgeschaltet");
                    if (round % Hourly == 0 && await WindowsAutomatic.ProductsAsync()) logger.LogInformation(WindowsAutomatic.ProductsOn);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Vorgaben aus dem Patchmanagement nicht geprüft: {Message}", ex.Message); }
            }
        }
        catch (OperationCanceledException) { }
    }
}
