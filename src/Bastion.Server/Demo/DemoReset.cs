using Microsoft.AspNetCore.Antiforgery;

namespace Bastion.Server.Demo;

/// <summary>Setzt die Demo jede Nacht und auf Knopfdruck zurück. Dazu beendet sich der Server, Docker startet ihn neu und dabei entsteht alles frisch.</summary>
public sealed class DemoReset(DemoMode demo, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<DemoReset> logger) : BackgroundService
{
    public static readonly TimeOnly At = new(4, 0);
    /// <summary>So lange nach einem Start geht der Knopf nicht, damit niemand die anderen ständig hinauswirft.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);
    private readonly DateTimeOffset _started = time.GetUtcNow();

    /// <summary>Nächstes Zurücksetzen in der eingestellten Zeitzone.</summary>
    public static DateTimeOffset Next(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var day = DateOnly.FromDateTime(local.DateTime);
        for (; ; day = day.AddDays(1))
        {
            var at = day.ToDateTime(At);
            if (zone.IsInvalidTime(at)) at = at.AddHours(1);
            var next = new DateTimeOffset(at, zone.GetUtcOffset(at));
            if (next > now) return next.ToUniversalTime();
        }
    }

    /// <returns>Minuten, nach denen es wieder geht, 0 = der Server startet jetzt neu.</returns>
    public int Request()
    {
        var wait = _started + Pause - time.GetUtcNow();
        if (wait > TimeSpan.Zero) return (int)Math.Ceiling(wait.TotalMinutes);
        logger.LogInformation("Demo wird auf Wunsch zurückgesetzt, der Server startet neu");
        // Erst antworten, dann beenden.
        _ = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => lifetime.StopApplication(), TaskScheduler.Default);
        return 0;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!demo.Enabled) return;
        var next = Next(time.GetUtcNow(), TimeZoneInfo.Local);
        while (time.GetUtcNow() < next) await Task.Delay(TimeSpan.FromSeconds(30), time, stop);
        logger.LogInformation("Demo wird wie jede Nacht zurückgesetzt, der Server startet neu");
        lifetime.StopApplication();
    }

    public static void Map(IEndpointRouteBuilder app) => app.MapPost("/api/demo/reset", async (HttpContext http, IAntiforgery antiforgery, DemoReset reset) =>
    {
        try { await antiforgery.ValidateRequestAsync(http); } catch (AntiforgeryValidationException) { return Results.BadRequest(); }
        var minutes = reset.Request();
        return Results.Json(minutes == 0 ? new { ok = true, message = "Die Demo wird zurückgesetzt. Gleich geht es auf der Anmeldeseite weiter." }
            : new { ok = false, message = $"Die Demo wurde gerade erst zurückgesetzt. Das geht wieder in {(minutes == 1 ? "einer Minute" : $"{minutes} Minuten")}." });
    });
}
