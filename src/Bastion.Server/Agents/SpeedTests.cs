using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Speedtests (ab 0.68.7): Gegenstelle für die Messung mit dem eigenen Server und der Verlauf je Gerät. Messen darf nur ein Gerät zugleich,
/// und nur nachdem jemand in Bastion den Test gestartet hat. Zwei auf einmal würden sich gegenseitig ausbremsen.
/// </summary>
public sealed class SpeedTests(TimeProvider time)
{
    /// <summary>M-Lab erlaubt 40 am Tag je Anschluss. Dahinter können aber mehrere Geräte und andere Programme stehen.</summary>
    public const int MaxMLabPerDay = 10;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(365);
    private static readonly TimeSpan Reserved = TimeSpan.FromSeconds(70);

    private readonly Lock _gate = new();
    private (Guid Agent, DateTimeOffset Until)? _current;
    private readonly ConcurrentDictionary<string, string> _users = new();

    public bool TryReserve(Guid agent)
    {
        lock (_gate)
        {
            if (_current is { } c && c.Agent != agent && c.Until > time.GetUtcNow()) return false;
            _current = (agent, time.GetUtcNow() + Reserved);
            return true;
        }
    }

    public void Release(Guid agent) { lock (_gate) if (_current?.Agent == agent) _current = null; }
    public bool IsReserved(Guid agent) { lock (_gate) return _current is { } c && c.Agent == agent && c.Until > time.GetUtcNow(); }

    /// <summary>Merkt sich, wer den Test gestartet hat. Das Ergebnis meldet später der Agent.</summary>
    public void Started(string testId, string user)
    {
        if (_users.Count > 1000) _users.Clear();
        _users[testId] = user;
    }

    public static SpeedTestDto? Read(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<SpeedTestDto>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Kommt vom Agent, sobald er fertig ist, und noch einmal, wenn die offene Seite nachfragt. Gespeichert wird jeder Test einmal.</summary>
    public async Task SaveAsync(BastionDbContext db, Guid agentId, SpeedTestDto test, CancellationToken ct)
    {
        if (test.FinishedUtc is null || test.Id is not { Length: > 0 and <= 64 } || !SpeedTestTargets.IsKnown(test.Target)) return;
        Release(agentId);
        static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Length > max ? s[..max] : s;
        static long? Rate(long? v) => v is > 0 and < 1_000_000_000_000 ? v : null;
        // Der Agent darf keine Zeit in der Zukunft melden, sonst stünde der Eintrag für immer oben.
        var at = test.StartedUtc > time.GetUtcNow() ? time.GetUtcNow() : test.StartedUtc.ToUniversalTime();
        var (down, up, latency) = (Rate(test.Down), Rate(test.Up), test.LatencyMs is >= 0 and < 100_000 ? test.LatencyMs : null);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO speed_tests (id, agent_id, at_utc, target, down, up, latency_ms, bytes_down, bytes_up, place, error, requested_by, streams)
            VALUES ({test.Id}, {agentId}, {at}, {test.Target}, {down}, {up}, {latency}, {Math.Max(0, test.BytesDown)}, {Math.Max(0, test.BytesUp)}, {Clip(test.Place, 100)}, {Clip(test.Error, 500)}, {(_users.TryRemove(test.Id, out var user) ? Clip(user, 64) : null)}, {Math.Clamp(test.Streams, 0, 64)})
            ON CONFLICT (id) DO NOTHING
            """, ct);
    }

    public static Task<int> PruneAsync(BastionDbContext db, DateTimeOffset now) => db.SpeedTests.Where(t => t.AtUtc < now - Retention).ExecuteDeleteAsync();

    // ---- Gegenstelle ----
    private static readonly TimeSpan Longest = SpeedTestTargets.Duration + TimeSpan.FromSeconds(3), LongestUpload = SpeedTestTargets.Duration + TimeSpan.FromSeconds(15);

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(AgentProtocol.SpeedTestPath)
            .RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { AuthenticationSchemes = AgentAuthenticationHandler.SchemeName });
        group.AddEndpointFilter(async (context, next) =>
            context.HttpContext.RequestServices.GetRequiredService<SpeedTests>().IsReserved(Guid.Parse(context.HttpContext.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value))
                ? await next(context) : Results.Conflict());
        group.MapGet("", () => Results.NoContent());
        group.MapGet("/down", (Delegate)DownAsync);
        group.MapPost("/up", (Delegate)UpAsync);
    }

    internal static async Task DownAsync(HttpContext http)
    {
        http.Response.ContentType = "application/octet-stream";
        http.Response.Headers.CacheControl = "no-store, no-transform";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        var data = new byte[64 * 1024];
        Random.Shared.NextBytes(data);
        var watch = Stopwatch.StartNew();
        try { while (watch.Elapsed < Longest && !http.RequestAborted.IsCancellationRequested) await http.Response.Body.WriteAsync(data, http.RequestAborted); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { } // So beendet der Agent die Messung.
    }

    internal static async Task<IResult> UpAsync(HttpContext http)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        stop.CancelAfter(LongestUpload);
        var buffer = new byte[128 * 1024];
        var watch = new Stopwatch();
        long bytes = 0;
        for (int n; (n = await http.Request.Body.ReadAsync(buffer, stop.Token)) > 0; bytes += n) if (!watch.IsRunning) watch.Start();
        return Results.Ok(new SpeedTestUploadDto(bytes, watch.Elapsed.TotalSeconds));
    }
}
