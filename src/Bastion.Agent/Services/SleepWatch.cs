namespace Bastion.Agent.Services;

/// <summary>Schreibt ins Log, wenn das Gerät eine Weile geschlafen hat (ab 0.72.0). Das erklärt abgerissene Verbindungen und Downloads.</summary>
public sealed class SleepWatch(ILogger<SleepWatch> logger, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(15);

    /// <summary>Wie lange der Prozess stand; null, wenn der Takt eingehalten wurde.</summary>
    internal static TimeSpan? Gap(DateTimeOffset before, DateTimeOffset now) => now - before - Every is var gap && gap > TimeSpan.FromSeconds(60) ? gap : null;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var last = time.GetUtcNow();
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                var now = time.GetUtcNow();
                if (Gap(last, now) is { } gap)
                    logger.LogInformation("Das Gerät ist wieder wach. Der Agent stand {Minutes} Minuten still, seit {From} (Ruhezustand oder Uhr umgestellt)", Math.Max(1, (int)gap.TotalMinutes), last.ToLocalTime().ToString("dd.MM. HH:mm:ss"));
                last = now;
            }
        }
        catch (OperationCanceledException) { }
    }
}
