using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Firewalls;

/// <summary>
/// Liest die Einstellungen einer OPNsense über den Agent darauf (ab 0.85.0): nach jedem Inventar, wenn sich die config.xml geändert hat, spätestens alle sechs Stunden, und auf Knopfdruck.
/// Kennwörter und private Schlüssel lässt schon der Agent weg.
/// </summary>
public sealed class OpnReader(IServiceScopeFactory scopes, AgentActionService actions, AgentConnectionTracker tracker, TimeProvider time, ILogger<OpnReader> logger) : BackgroundService
{
    private static readonly TimeSpan Stale = TimeSpan.FromHours(6);
    private const int MaxBytes = 60_000_000, MaxRounds = 8;
    private readonly Channel<(Guid Id, bool Force)> _due = Channel.CreateBounded<(Guid, bool)>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly SemaphoreSlim _write = new(1, 1);
    // Wann ein Bereich zuletzt gefragt wurde. Eine früher gestellte, aber später beantwortete Frage überschreibt sonst den neueren Stand.
    private readonly Dictionary<(Guid Agent, string Part), long> _asked = [];
    private long _question;

    public static bool Supports(AgentEntity agent) => Supports(agent.SmallJson);
    public static bool Supports(string? smallJson) => smallJson is not null && SmallAgents.Can(smallJson, AgentActions.OpnRead);

    /// <summary>Nach einem Inventar: im Hintergrund nachsehen, ob sich etwas geändert hat.</summary>
    public void InventoryChanged(Guid agent) => _due.Writer.TryWrite((agent, false));
    public void Refresh(Guid agent) => _due.Writer.TryWrite((agent, true));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Das Lesen dauert je nach Firewall einige Sekunden. Eine langsame soll die anderen nicht aufhalten.
        await Parallel.ForEachAsync(_due.Reader.ReadAllAsync(stoppingToken), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = stoppingToken }, async (due, ct) =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                if (!tracker.IsConnected(due.Id) || !due.Force && !await OutdatedAsync(db, due.Id, ct)) return;
                if (await ReadAsync(db, due.Id, null, "Bastion", ct) is { } problem) logger.LogWarning("Einstellungen der OPNsense {AgentId} nicht gelesen: {Reason}", due.Id, problem);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Einstellungen der OPNsense {AgentId} nicht gelesen", due.Id); }
        });
    }

    private async Task<bool> OutdatedAsync(BastionDbContext db, Guid id, CancellationToken ct)
    {
        var row = await db.Firewalls.AsNoTracking().Where(f => f.AgentId == id).Select(f => new { f.AtUtc, f.Sha256 }).FirstOrDefaultAsync(ct);
        return row?.AtUtc is not { } at || time.GetUtcNow() - at > Stale || await CurrentAsync(db, id, ct) is { } sum && sum != row.Sha256;
    }

    /// <summary>Prüfsumme der config.xml laut letztem Inventar.</summary>
    private static async Task<string?> CurrentAsync(BastionDbContext db, Guid id, CancellationToken ct)
        => AreaRows.Read(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind == SystemAreas.FirewallHistory).Select(s => s.DataJson).FirstOrDefaultAsync(ct))
            .FirstOrDefault(r => r.GetValueOrDefault("state") as string == "Aktuell")?.GetValueOrDefault("sha256") as string;

    /// <summary>Liest alles oder nur einige Bereiche und speichert es.</summary>
    /// <param name="only">Quellen (<see cref="OpnArea.Source"/>) und Schlüssel von <see cref="OpnCatalog.Lives"/>. null = alles.</param>
    /// <returns>null oder der Grund, warum es nicht ging.</returns>
    public async Task<string?> ReadAsync(BastionDbContext db, Guid agent, IReadOnlyCollection<string>? only, string user, CancellationToken ct)
    {
        var sum = only is null ? await CurrentAsync(db, agent, ct) : null;
        // Langsame Firewalls schaffen nicht alles in einem Auftrag. Was fehlt, wird nachgefragt, solange noch etwas kommt.
        var left = Keys.Where(k => only?.Contains(k.Name) != false).ToList();
        var parts = new Dictionary<string, (JsonElement Line, long Asked)>();
        string? version = null, problem = null;
        for (var round = 0; left.Count > 0 && round < MaxRounds; round++)
        {
            var asked = Interlocked.Increment(ref _question);
            var (more, v, trouble) = await AskAsync(agent, Request([.. left.Select(k => k.Name)]), user, ct);
            (version, problem) = (v ?? version, trouble);
            foreach (var (key, line) in more) parts[key] = (line, asked);
            if (left.RemoveAll(k => k.Parts.All(parts.ContainsKey)) == 0) break;
        }
        if (parts.Count > 0) problem = null;
        // Der Rest bleibt, wie er war. Beim nächsten Lesen kommt er wieder dran.
        else problem ??= "Die Firewall hat nicht geantwortet.";
        await _write.WaitAsync(CancellationToken.None);
        try
        {
            var row = await db.Firewalls.FirstOrDefaultAsync(f => f.AgentId == agent, CancellationToken.None);
            if (row is null && problem is not null) return problem;
            if (row is null) db.Firewalls.Add(row = new() { AgentId = agent });
            else await db.Entry(row).ReloadAsync(CancellationToken.None);
            if (problem is not null) { if (only is null) { row.Problem = Clip(problem); await db.SaveChangesAsync(CancellationToken.None); } return problem; }
            var state = OpnState.Parse(row.DataJson) ?? new([], []);
            state = state with { Times = only is null ? null : state.Times ?? [] };
            if (only is null && left.Count == 0)
            {
                foreach (var gone in state.Areas.Keys.Where(k => !parts.ContainsKey(k)).ToList()) state.Areas.Remove(gone);
                foreach (var gone in state.Live.Keys.Where(k => !parts.ContainsKey(k)).ToList()) state.Live.Remove(gone);
            }
            foreach (var (key, (line, asked)) in parts)
            {
                if (_asked.GetValueOrDefault((agent, key)) > asked) continue;
                _asked[(agent, key)] = asked;
                if (OpnCatalog.Lives.Any(l => l.Key == key)) { if (line.TryGetProperty("data", out var data)) state.Live[key] = data.Clone(); else state.Live.Remove(key); }
                else state.Areas[key] = Part(line);
                if (state.Times is { } times) times[key] = time.GetUtcNow();
            }
            (row.DataJson, row.Problem, row.Version) = (state.Write(), left.Count > 0 ? $"Nicht alles gelesen, es fehlen {left.Count} Bereiche." : null, version ?? row.Version);
            if (only is null) (row.AtUtc, row.Sha256) = (time.GetUtcNow(), left.Count > 0 ? null : sum);
            await db.SaveChangesAsync(CancellationToken.None);
            return null;
        }
        finally { _write.Release(); }
    }

    private static OpnPart Part(JsonElement line)
    {
        try { return Named(line.Deserialize<OpnPart>(OpnState.Json) ?? new(Missing: true)); }
        catch (JsonException) { return new(Error: "Die Antwort der Firewall ist nicht lesbar."); }
    }

    /// <summary>Ein paar Werte bekommen deutsche Namen.</summary>
    internal static OpnPart Named(OpnPart part)
    {
        foreach (var row in part.Rows ?? [])
            foreach (var key in row.Keys.Where(OpnCatalog.Named).ToList())
                if (OpnCatalog.Value(key, row[key]) is { } text) row["%" + key] = text;
        return part.Fields is null ? part : part with
        {
            Fields = part.Fields.ToDictionary(f => f.Key, f => !OpnCatalog.Named(f.Key) || f.Value.Options is null ? f.Value : f.Value with { Options = [.. f.Value.Options.Select(o => OpnCatalog.Value(f.Key, o[0]) is { } text ? [o[0], text] : o)] }),
        };
    }

    /// <summary>Alles, was sich lesen lässt, und unter welchen Namen die Antworten kommen.</summary>
    private static readonly IReadOnlyList<(string Name, string[] Parts)> Keys = [.. OpnCatalog.Areas.Select(a => a.Source).Concat(OpnCatalog.Forms.Select(f => f.Key)).Append(OpnCatalog.NetFlow.Key).Concat(OpnCatalog.Lives.Select(l => l.Key)).Distinct().Select(k => (k, new[] { k })),
        (OpnCatalog.Legacy, [.. LegacyLists.Select(l => "legacy-" + l)])];
    private static string[] LegacyLists => [OpnPlans.LegacyFilter, OpnPlans.LegacyNat, OpnPlans.LegacyOutbound];

    private static JsonObject Request(IReadOnlyCollection<string>? only)
    {
        bool Wanted(string key) => only?.Contains(key) != false;
        var plan = new JsonObject
        {
            ["areas"] = new JsonArray([.. OpnCatalog.Areas.Select(a => a.Read).Concat(OpnCatalog.Forms.Select(f => f.Read)).Append(OpnCatalog.NetFlow).DistinctBy(r => r.Key).Where(r => Wanted(r.Key))
                .Select(r => (JsonNode)new JsonObject { ["key"] = r.Key, ["model"] = new JsonArray([.. r.Model.Select(m => (JsonNode)OpnCatalog.Class(m))]), ["path"] = r.Path })]),
            ["calls"] = new JsonArray([.. OpnCatalog.Lives.Where(l => Wanted(l.Key)).Select(l => (JsonNode)Ask(l.Key, l.Call))]),
        };
        if (Wanted(OpnCatalog.Legacy)) plan["legacy"] = new JsonObject(LegacyLists.Select(l => KeyValuePair.Create("legacy-" + l, (JsonNode?)l)));
        return plan;
    }

    public static JsonObject Ask(string key, OpnCall call, string[]? args = null, string method = "GET", IReadOnlyDictionary<string, string>? post = null) => new()
    {
        ["key"] = key, ["controller"] = OpnCatalog.ControllerClass(call.Controller), ["action"] = call.Action, ["args"] = new JsonArray([.. (args ?? []).Select(a => (JsonNode)a)]), ["method"] = method,
        ["post"] = new JsonObject((post ?? new Dictionary<string, string>()).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
    };

    /// <summary>Ruft Aktionen auf, die an den Einstellungen nichts ändern, etwa Gutscheine erzeugen.</summary>
    public async Task<(IReadOnlyDictionary<string, JsonElement> Parts, string? Problem)> CallAsync(Guid agent, string user, CancellationToken ct, params JsonObject[] calls)
    {
        var (parts, _, problem) = await AskAsync(agent, new() { ["areas"] = new JsonArray(), ["calls"] = new JsonArray([.. calls]) }, user, ct, AgentActions.OpnCall);
        return (parts, problem);
    }

    private async Task<(Dictionary<string, JsonElement> Parts, string? Version, string? Problem)> AskAsync(Guid agent, JsonObject plan, string user, CancellationToken ct, string kind = AgentActions.OpnRead)
    {
        var result = await actions.RunAsync(agent, kind, new Dictionary<string, string> { ["plan"] = plan.ToJsonString() }, user, ct);
        if (!result.Ok) return ([], null, result.Message ?? "Die Firewall hat nicht geantwortet.");
        try
        {
            using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(result.Output ?? "")), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = gzip.Read(buffer)) > 0;) { plain.Write(buffer, 0, n); if (plain.Length > MaxBytes) throw new InvalidDataException("zu groß"); }
            using var json = JsonDocument.Parse(CleanText.Json(System.Text.Encoding.UTF8.GetString(plain.ToArray())) ?? "{}");
            var parts = json.RootElement.GetProperty("parts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
            return (parts, json.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null, null);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException) { return ([], null, "Die Antwort der Firewall ist unvollständig, bitte noch einmal versuchen."); }
    }

    private static string Clip(string text) => text.Length > 500 ? text[..500] : text;
}
