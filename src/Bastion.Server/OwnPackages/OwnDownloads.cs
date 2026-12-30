using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.OwnPackages;

/// <summary>Gibt Paketdateien an Geräte aus, höchstens so viele gleichzeitig, wie der Admin erlaubt. Alle anderen warten und fragen wieder.</summary>
public sealed class OwnDownloads(OwnSettings settings, ILogger<OwnDownloads> logger)
{
    /// <summary>Für kleine Zusatzdateien lohnt sich das Warten nicht.</summary>
    private const long Small = 1 << 20;
    private readonly ConcurrentDictionary<Guid, Guid> _running = new();
    private readonly ILogger _log = logger;
    private readonly Lock _gate = new();
    public int Running => _running.Count;

    private Lease? Enter(Guid agent)
    {
        lock (_gate)
        {
            if (settings.Limits.Downloads is > 0 and var most && _running.Count >= most) return null;
            var id = Guid.NewGuid();
            _running[id] = agent;
            return new(this, id);
        }
    }
    private sealed class Lease(OwnDownloads owner, Guid id) : IDisposable { public void Dispose() => owner._running.TryRemove(id, out _); }

    /// <summary>Nur für das Gerät, das den Auftrag bekommen hat, und nur solange er läuft.</summary>
    public static async Task<IResult> Endpoint(Guid job, string sha, HttpContext http, BastionDbContext db, OwnFiles files, OwnOrders orders, OwnDownloads downloads, CancellationToken ct)
    {
        if (!Guid.TryParse(http.User.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, out var agent)) return Results.NotFound();
        http.Response.Headers.CacheControl = "no-store";
        var row = await db.PackageJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == job && j.AgentId == agent && j.Source == OwnPackaging.Manager && (j.State == PackageJobEntity.Waiting || j.State == PackageJobEntity.Running), ct);
        var item = row is null ? null : orders.Book.Find(row.PackageId);
        if (item is null || await db.OwnVersionFiles.AsNoTracking().Where(f => f.Sha256 == sha && db.OwnVersions.Any(v => v.Id == f.VersionId && v.PackageId == item.Id)).Select(f => f.Name).FirstOrDefaultAsync(ct) is not { } name)
        {
            downloads._log.LogWarning("Eigene Pakete: {Agent} fragt nach {File}, dazu gibt es keinen laufenden Auftrag", agent, sha.Length > 12 ? CleanText.Of(sha[..12]) : "einer Datei");
            return Results.NotFound();
        }
        return await downloads.SendAsync(http, db, files, agent, sha, () => downloads._log.LogInformation("Eigene Pakete: {Agent} lädt „{File}“ von „{Package}“{From}", agent, name, item.Name, http.Request.Headers.Range.Count > 0 ? $", Fortsetzung {http.Request.Headers.Range}" : ""), ct);
    }

    /// <summary>Schickt eine Datei aus dem Speicher oder bittet das Gerät zu warten. Wer fragen darf, ist vorher geprüft.</summary>
    internal async Task<IResult> SendAsync(HttpContext http, BastionDbContext db, OwnFiles files, Guid agent, string sha, Action started, CancellationToken ct)
    {
        var ready = await files.ReadyAsync(db, sha, ct);
        if (ready.Error is { } error) return Results.Text(error, "text/plain", System.Text.Encoding.UTF8, StatusCodes.Status502BadGateway);
        if (ready.Path is null) return Later(http, 10, "Der Server holt die Datei gerade vom Speicherort.");
        if (new FileInfo(ready.Path).Length > Small)
        {
            if (Enter(agent) is not { } lease) return Later(http, 15, "Es laden gerade schon genug andere Geräte.");
            http.Response.RegisterForDispose(lease);
        }
        started();
        return Results.File(ready.Path, "application/octet-stream", enableRangeProcessing: true);
    }

    private static IResult Later(HttpContext http, int seconds, string why)
    {
        // Sonst fragen alle wartenden Geräte im selben Augenblick wieder.
        http.Response.Headers.RetryAfter = (seconds + Random.Shared.Next(seconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.Text(why, "text/plain", System.Text.Encoding.UTF8, StatusCodes.Status503ServiceUnavailable);
    }
}
