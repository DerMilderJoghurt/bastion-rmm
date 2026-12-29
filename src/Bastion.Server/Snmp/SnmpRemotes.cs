using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Snmp;

/// <summary>Was genau gelesen werden soll. Agents vor 0.106.0 lesen trotzdem alles.</summary>
/// <param name="Roots">Nur diese Nummern samt dem, was darunter steht.</param>
/// <param name="TimeoutMs">Wartezeit des ersten Versuchs.</param>
public sealed record SnmpWish(IReadOnlyList<string> Roots, int TimeoutMs, int Retries);

/// <summary>
/// SNMP-Werte für Checks, in denen Adresse und Zugangsdaten selbst stehen (ab 0.109.0). So lässt sich ein Gerät überwachen, das nicht als Netzwerkgerät angelegt ist. Gelesen
/// werden sie über denselben Auftrag wie „Alle SNMP-Werte lesen“, deshalb können es auch ältere Agents. Die Werte bleiben nur bis zum nächsten Lesen im Arbeitsspeicher.
/// </summary>
public sealed class SnmpRemotes(SnmpWalks walks, AgentConnectionTracker tracker, MibLibrary mibs, TimeProvider time, ILogger<SnmpRemotes> logger)
{
    /// <param name="Reading">null = nichts gelesen, dann steht in Error warum.</param>
    public sealed record Answer(DateTimeOffset AtUtc, SnmpReading? Reading, string? Error);

    /// <summary>Ein großes Gerät hat hunderttausende Werte, für Checks zählen nur wenige Zweige.</summary>
    private static readonly string[] Kept = ["1.3.6.1.2.1.1.", "1.3.6.1.2.1.25.", "1.3.6.1.4.1."];
    private const int Most = 20_000;
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(4), Old = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(Guid Check, Guid Device, string Host), Answer> _answers = new();
    private readonly ConcurrentDictionary<(Guid Check, Guid Device, string Host), byte> _busy = new();

    /// <summary>Was seit der letzten Messung gelesen wurde. Gibt es nichts, liest Bastion im Hintergrund, und der Check kommt eine Minute später wieder dran.</summary>
    public Answer? Take(Guid check, AgentEntity agent, Guid device, string host, SnmpAccess access, SnmpWish? wish = null)
    {
        var key = (check, device, host);
        if (_answers.TryRemove(key, out var ready) && time.GetUtcNow() - ready.AtUtc < TimeSpan.FromMinutes(5)) return ready;
        // Ist das messende Gerät aus, sagt das nichts über das andere.
        if (!tracker.IsConnected(agent.Id) || !_busy.TryAdd(key, 0)) return null;
        _ = Task.Run(async () =>
        {
            try { if (await ReadAsync(agent, host, access, default, wish) is { } answer) _answers[key] = answer; }
            catch (Exception ex) { logger.LogWarning(ex, "SNMP-Werte für Check {Check} über {Agent} nicht gelesen", check, agent.Id); }
            finally { _busy.TryRemove(key, out _); }
            // Checks, die es nicht mehr gibt, holen ihre Antwort nie ab.
            foreach (var (k, a) in _answers) if (time.GetUtcNow() - a.AtUtc > Old) _answers.TryRemove(k, out _);
        });
        return null;
    }

    /// <summary>Liest sofort und wartet darauf.</summary>
    /// <returns>null = gerade liest das Gerät schon zu viele andere.</returns>
    public async Task<Answer?> ReadAsync(AgentEntity agent, string host, SnmpAccess access, CancellationToken ct, SnmpWish? wish = null)
    {
        if (!tracker.IsConnected(agent.Id)) return new(time.GetUtcNow(), null, "Das Gerät, das misst, ist nicht verbunden.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Longest);
        var started = time.GetTimestamp();
        (IReadOnlyList<SnmpValueDto> Values, string? Error)? read;
        try { read = await walks.ReadAsync(agent, host, access, limit.Token, wish); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { read = ([], $"Nach {Longest.TotalMinutes:0} Minuten abgebrochen."); }
        if (read is not { } r) return null;
        var kept = r.Values.Where(v => wish is null ? Kept.Any(k => v.Oid.StartsWith(k, StringComparison.Ordinal)) : wish.Roots.Any(k => Library.SnmpTemplateRules.Below(v.Oid, k))).Take(Most).ToList();
        logger.LogInformation("SNMP-Werte von {Host} über {Agent} für einen Check: {Count} gelesen, {Kept} behalten, {Seconds:0} s{Error}", host, agent.Id, r.Values.Count, kept.Count, time.GetElapsedTime(started).TotalSeconds, r.Error is null ? "" : ", " + r.Error);
        return new(time.GetUtcNow(), kept.Count == 0 ? null : new SnmpReading(kept, mibs.Index), r.Error);
    }
}
