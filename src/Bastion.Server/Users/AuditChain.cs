using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Tls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Users;

/// <param name="Key">Daran erkennt Bastion eine schon bestätigte Abweichung wieder.</param>
/// <param name="Kind">changed, missing, inserted, row, gap, end, state</param>
public sealed record AuditProblem(string Key, string Kind, string Text, long? Entry = null, DateTimeOffset? At = null);

/// <param name="Count">Geprüfte Einträge.</param>
/// <param name="Fresh">Davon noch nicht bestätigt.</param>
public sealed record AuditReport(DateTimeOffset At, int Count, IReadOnlyList<AuditProblem> Problems, int Fresh)
{
    public bool Broken => Fresh > 0;
}

/// <summary>
/// Versiegelt den Activity Feed (ab 0.113.0). Jeder Eintrag bekommt eine Prüfsumme, in die die Prüfsumme des vorigen eingeht. Der Schlüssel
/// dafür liegt als Datei im Datenverzeichnis und nie in der Datenbank: Wer nur die Datenbank ändern kann, kann die Kette nicht nachrechnen.
/// Alte Einträge löscht die Aufbewahrung vom Anfang her, die Kette beginnt danach einfach später.
/// </summary>
public sealed class AuditChain(IServiceScopeFactory scopes, IOptions<TlsOptions> tls, DemoMode demo, TimeProvider time, ILogger<AuditChain> logger) : BackgroundService
{
    public const int MaxProblems = 500;
    private const string StateKey = "audit.chain", ReportKey = "audit.chain.report";
    private const int Batch = 500;
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);

    /// <summary>Anfang und Ende der Kette. <see cref="Sign"/> schützt die Zeile selbst.</summary>
    /// <param name="Pruned">Älteres hat die Aufbewahrung gelöscht.</param>
    /// <param name="Since">Seit wann es die Kette gibt. Ältere Einträge sind erst seitdem geschützt.</param>
    internal sealed record State(long StartSeq, string StartMac, long Seq, string Mac, DateTimeOffset Pruned, DateTimeOffset Since, string? Restarted = null, IReadOnlyList<string>? Accepted = null, string Sign = "");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Lock _keyLock = new();
    private byte[]? _key;

    public AuditReport? Report { get; private set; }
    public DateTimeOffset? Since { get; private set; }
    /// <summary>Warum die Kette neu begonnen hat oder nicht arbeiten kann, sonst null.</summary>
    public string? Trouble { get; private set; }

    private string KeyFile => Path.Combine(tls.Value.DataDirectory, "keys", "activity-feed.key");
    /// <summary>Das Ende der Kette außerhalb der Datenbank. Daran fällt auf, wenn jemand die neuesten Einträge samt Kette löscht.</summary>
    internal const string EndFileName = "activity-feed.end";
    private string EndFile => Path.Combine(tls.Value.DataDirectory, "keys", EndFileName);

    /// <summary>Es gibt neue Einträge.</summary>
    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var next = time.GetUtcNow() + TimeSpan.FromMinutes(1);
        try { await LoadAsync(stoppingToken); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Letzte Prüfung des Activity Feeds nicht gelesen"); }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SealAsync(stoppingToken);
                if (time.GetUtcNow() >= next) { await VerifyAsync(stoppingToken); next = time.GetUtcNow() + Every; }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Der Activity Feed ließ sich nicht versiegeln oder prüfen"); }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(15), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await db.Settings.AsNoTracking().Where(s => s.Key == ReportKey).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } json)
            try { Report = JsonSerializer.Deserialize<AuditReport>(json, JsonSerializerOptions.Web); } catch (JsonException) { }
    }

    // ---- Schlüssel ----

    private byte[] Key()
    {
        lock (_keyLock)
        {
            if (_key is not null) return _key;
            if (demo.Enabled) return _key = RandomNumberGenerator.GetBytes(32);
            if (File.Exists(KeyFile))
            {
                var key = Convert.FromBase64String(File.ReadAllText(KeyFile).Trim());
                return _key = key.Length == 32 ? key : throw new FormatException($"{KeyFile} enthält keinen gültigen Schlüssel.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
            var fresh = RandomNumberGenerator.GetBytes(32);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(KeyFile, options)) { file.Write(Encoding.ASCII.GetBytes(Convert.ToBase64String(fresh))); file.Flush(flushToDisk: true); }
            return _key = fresh;
        }
    }

    internal static byte[] Mac(byte[] key, byte[] previous, AuditChainEntity row)
    {
        var data = new byte[previous.Length + 8 + 2 + 8 + 8 + row.Hash.Length];
        previous.CopyTo(data, 0);
        var rest = data.AsSpan(previous.Length);
        BinaryPrimitives.WriteInt64BigEndian(rest, row.Seq);
        BinaryPrimitives.WriteInt16BigEndian(rest[8..], row.Kind);
        BinaryPrimitives.WriteInt64BigEndian(rest[10..], row.EntryId);
        BinaryPrimitives.WriteInt64BigEndian(rest[18..], Micros(row.TimeUtc));
        row.Hash.CopyTo(rest[26..]);
        return HMACSHA256.HashData(key, data);
    }

    /// <summary>PostgreSQL speichert Mikrosekunden.</summary>
    private static long Micros(DateTimeOffset t) => t.UtcTicks / 10;

    /// <summary>
    /// Was an einem Eintrag geschützt ist. Ein laufender Auftrag bekommt sein Ergebnis später, das schützt eine zweite Zeile der Kette. Die Kennung des
    /// Geräts gehört nicht dazu, sie zieht nach einer Neuinstallation zum alten Eintrag um. Sein Name steht im Ziel.
    /// </summary>
    internal static byte[] Hash(AuditEntity a, short kind, bool open)
        => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(kind == AuditChainEntity.Result
            ? new object?[] { a.Id, a.Details, a.Success, a.Error, a.FinishedUtc is { } end ? Micros(end) : null }
            : [a.Id, Micros(a.TimeUtc), a.UserId, a.UserName, a.Action, a.Target, a.TargetType, a.TargetId, a.CustomerId, a.CustomerName, a.Ip, a.JobId, a.ChangesJson,
                // „Tools aktualisieren“ hängt am Ende die Zusammenfassung an.
                open ? a.Action == "background.tools" ? "offen" : "offen: " + a.Details : new object?[] { a.Details, a.Success, a.Error }]));

    private string SignOf(State s) => Convert.ToBase64String(HMACSHA256.HashData(Key(), JsonSerializer.SerializeToUtf8Bytes(s with { Sign = "" }, JsonSerializerOptions.Web)));

    // ---- Versiegeln ----

    private async Task<State?> StateAsync(BastionDbContext db, CancellationToken ct)
        => await db.Settings.AsNoTracking().Where(s => s.Key == StateKey).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } json ? Parse(json) : null;

    private static State? Parse(string json) { try { return JsonSerializer.Deserialize<State>(json, JsonSerializerOptions.Web); } catch (JsonException) { return null; } }

    private async Task SaveAsync(BastionDbContext db, State state, CancellationToken ct)
        => await SetAsync(db, StateKey, JsonSerializer.Serialize(state with { Sign = SignOf(state) }, JsonSerializerOptions.Web), ct);

    private static Task SetAsync(BastionDbContext db, string key, string value, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"INSERT INTO settings (key, value) VALUES ({key}, {value}) ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value", ct);

    private void WriteEnd(State state)
    {
        if (demo.Enabled) return;
        var temp = EndFile + ".tmp";
        File.WriteAllText(temp, $"{state.Seq} {state.Mac}");
        File.Move(temp, EndFile, overwrite: true);
    }

    /// <summary>Hängt neue Einträge und nachgetragene Ergebnisse an die Kette an.</summary>
    public async Task<int> SealAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            return await SealAsync(db, ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<int> SealAsync(BastionDbContext db, CancellationToken ct)
    {
        var done = 0;
        while (true)
        {
            var entries = await db.AuditLog.AsNoTracking().Where(a => a.Sealed == AuditEntity.Waiting || a.Sealed == AuditEntity.Open && a.Success != null).OrderBy(a => a.Id).Take(Batch).ToListAsync(ct);
            if (entries.Count == 0) { Trouble = null; return done; }
            var state = await StateAsync(db, ct);
            var ids = entries.ConvertAll(e => e.Id);
            if (state is null && !await db.AuditChain.AnyAsync(ct)) state = new(0, "", 0, "", DateTimeOffset.UnixEpoch, time.GetUtcNow());
            // Mit einem fremden Anfang nicht weiterschreiben: Das würde eine Änderung nachträglich gutheißen.
            if (state is null || state.Sign.Length > 0 && state.Sign != SignOf(state)) { Trouble = "Der Stand der Kette passt nicht zum Schlüssel im Datenverzeichnis. Neue Einträge sind bis zur Bestätigung nicht geschützt."; return done; }
            var known = (await db.AuditChain.Where(c => ids.Contains(c.EntryId)).Select(c => new { c.EntryId, c.Kind }).ToListAsync(ct)).Select(c => (c.EntryId, c.Kind)).ToHashSet();
            var (seq, mac) = (state.Seq, Convert.FromBase64String(state.Mac));
            List<long> open = [], closed = [];
            foreach (var e in entries)
            {
                // Eine Zeile gibt es je Eintrag nur einmal. Hat jemand das Merkmal zurückgesetzt, bleibt die alte Prüfsumme und die Prüfung findet die Änderung.
                if (e.Sealed == AuditEntity.Waiting) Add(e, AuditChainEntity.Entry);
                else Add(e, AuditChainEntity.Result);
                (e.Success is null ? open : closed).Add(e.Id);
            }
            void Add(AuditEntity e, short kind)
            {
                if (known.Contains((e.Id, kind))) return;
                var row = new AuditChainEntity { Seq = ++seq, EntryId = e.Id, Kind = kind, TimeUtc = e.TimeUtc, Hash = Hash(e, kind, open: e.Success is null) };
                row.Mac = mac = Mac(Key(), mac, row);
                db.AuditChain.Add(row);
            }
            state = state with { Seq = seq, Mac = Convert.ToBase64String(mac) };
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                await db.SaveChangesAsync(ct);
                await db.AuditLog.Where(a => open.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.Sealed, AuditEntity.Open), ct);
                await db.AuditLog.Where(a => closed.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.Sealed, AuditEntity.Closed), ct);
                await SaveAsync(db, state, ct);
                await tx.CommitAsync(CancellationToken.None);
            }
            db.ChangeTracker.Clear();
            Since = state.Since;
            WriteEnd(state);
            done += entries.Count;
        }
    }

    // ---- Aufbewahrung ----

    /// <summary>Löscht Einträge vor <paramref name="limit"/>. Die Kette merkt sich, bis wohin das erlaubt war, und verliert ihren Anfang.</summary>
    public async Task<int> PruneAsync(BastionDbContext db, DateTimeOffset limit, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!await db.AuditLog.AnyAsync(a => a.TimeUtc < limit, ct)) return 0;
            await SealAsync(db, ct);
            var state = await StateAsync(db, ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (state is not null && state.Sign == SignOf(state))
            {
                // Nur ein Stück vom Anfang kann weg, sonst fehlte der folgenden Zeile ihr Vorgänger.
                var keep = await db.AuditChain.Where(c => c.TimeUtc >= limit).Select(c => (long?)c.Seq).MinAsync(ct) ?? state.Seq + 1;
                if (await db.AuditChain.AsNoTracking().Where(c => c.Seq < keep).OrderByDescending(c => c.Seq).FirstOrDefaultAsync(ct) is { } last)
                {
                    await db.AuditChain.Where(c => c.Seq < keep).ExecuteDeleteAsync(ct);
                    state = state with { StartSeq = last.Seq, StartMac = Convert.ToBase64String(last.Mac) };
                }
                await SaveAsync(db, state with { Pruned = limit > state.Pruned ? limit : state.Pruned }, ct);
            }
            var gone = await db.AuditLog.Where(a => a.TimeUtc < limit).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(CancellationToken.None);
            return gone;
        }
        finally { _gate.Release(); }
    }

    // ---- Prüfen ----

    public async Task<AuditReport> VerifyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            await SealAsync(db, ct);
            var state = await StateAsync(db, ct);
            Since = state?.Since;
            var (count, problems) = await CheckAsync(db, state, ct);
            var accepted = state?.Accepted?.ToHashSet() ?? [];
            var before = Report?.Problems.Select(p => p.Key).ToHashSet() ?? [];
            var fresh = problems.Where(p => !accepted.Contains(p.Key)).ToList();
            Report = new(time.GetUtcNow(), count, [.. fresh, .. problems.Where(p => accepted.Contains(p.Key))], fresh.Count);
            await SetAsync(db, ReportKey, JsonSerializer.Serialize(Report, JsonSerializerOptions.Web), ct);
            if (fresh.Where(p => !before.Contains(p.Key)).ToList() is { Count: > 0 } found)
            {
                logger.LogError("Der Activity Feed wurde außerhalb von Bastion verändert: {Problems}", string.Join(" | ", found.Take(10).Select(p => AuditLog.OneLine(p.Text))));
                await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "audit.broken", null, $"{found.Count} Abweichungen, zuerst: {found[0].Text}", CancellationToken.None);
            }
            return Report;
        }
        finally { _gate.Release(); }
    }

    private async Task<(int Count, List<AuditProblem> Problems)> CheckAsync(BastionDbContext db, State? state, CancellationToken ct)
    {
        List<AuditProblem> problems = [];
        void Found(string kind, string key, string text, long? entry = null, DateTimeOffset? at = null) { if (problems.Count < MaxProblems) problems.Add(new(key.Contains(':') ? key : $"{kind}:{key}", kind, text, entry, at)); }
        if (state is null || state.Sign != SignOf(state))
        {
            if (state is not null || await db.AuditChain.AnyAsync(ct))
                Found("state", state?.Mac ?? "", "Der gespeicherte Stand der Kette fehlt oder passt nicht zum Schlüssel im Datenverzeichnis. Das passiert auch, wenn dort die Datei „keys/activity-feed.key“ verloren ging.");
            return (0, problems);
        }
        // Zählen und lesen im selben Stand: Während der Prüfung kommen Einträge dazu.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var (seq, mac, count) = (state.StartSeq, Convert.FromBase64String(state.StartMac), 0);
        while (true)
        {
            var from = seq;
            var rows = await db.AuditChain.AsNoTracking().Where(c => c.Seq > from).OrderBy(c => c.Seq).Take(2000).ToListAsync(ct);
            if (rows.Count == 0) break;
            var ids = rows.Select(r => r.EntryId).Distinct().ToList();
            var entries = await db.AuditLog.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
            var results = (await db.AuditChain.Where(c => ids.Contains(c.EntryId) && c.Kind == AuditChainEntity.Result).Select(c => c.EntryId).ToListAsync(ct)).ToHashSet();
            foreach (var r in rows)
            {
                if (r.Seq != seq + 1) Found("gap", $"{seq + 1}-{r.Seq - 1}", $"In der Kette fehlen {r.Seq - seq - 1} Einträge vor dem {When(r.TimeUtc)}.", null, r.TimeUtc);
                else if (!CryptographicOperations.FixedTimeEquals(r.Mac, Mac(Key(), mac, r))) Found("row", $"row:{r.Seq}:{Convert.ToHexString(r.Mac, 0, 8)}", $"Die Prüfsumme des Eintrags vom {When(r.TimeUtc)} stimmt nicht.", r.EntryId, r.TimeUtc);
                (seq, mac) = (r.Seq, r.Mac);
                if (!entries.TryGetValue(r.EntryId, out var e))
                {
                    if (r.TimeUtc >= state.Pruned && r.Kind == AuditChainEntity.Entry) Found("missing", $"{r.EntryId}", $"Der Eintrag vom {When(r.TimeUtc)} wurde gelöscht.", r.EntryId, r.TimeUtc);
                    continue;
                }
                if (r.Kind == AuditChainEntity.Entry) count++;
                var hash = Hash(e, r.Kind, open: e.Success is null || results.Contains(e.Id));
                if (!hash.AsSpan().SequenceEqual(r.Hash)) Found("changed", $"changed:{r.EntryId}:{Convert.ToHexString(hash, 0, 8)}", $"Der Eintrag vom {When(e.TimeUtc)} „{AuditActions.Describe(e.Action)}“ wurde verändert.", e.Id, e.TimeUtc);
            }
        }
        // Dieselbe Kennung wie die Lücke, die daraus wird, sobald neue Einträge folgen.
        if (seq < state.Seq || seq == state.Seq && !Convert.FromBase64String(state.Mac).AsSpan().SequenceEqual(mac)) Found("end", $"gap:{seq + 1}-{state.Seq}", $"Am Ende der Kette fehlen {state.Seq - seq} Einträge.");
        else if (!demo.Enabled && End() is { } end && end.Seq > seq) Found("end", $"gap:{seq + 1}-{end.Seq}", $"Am Ende fehlen {end.Seq - seq} Einträge. Hast du die Datenbank ohne Bastion aus einer älteren Sicherung zurückgeholt, ist das normal.");
        else if (!demo.Enabled && End() is { } last && last.Seq > state.StartSeq && await db.AuditChain.AsNoTracking().Where(c => c.Seq == last.Seq).Select(c => c.Mac).FirstOrDefaultAsync(ct) is var at && (at is null || Convert.ToBase64String(at) != last.Mac))
            Found("end", $"end:{last.Seq}:{last.Mac}", "Das Ende der Kette ist ein anderes, als Bastion es sich gemerkt hat.");
        foreach (var e in await db.AuditLog.AsNoTracking().Where(a => a.Sealed != AuditEntity.Waiting && !db.AuditChain.Any(c => c.EntryId == a.Id) && a.TimeUtc >= state.Pruned).OrderBy(a => a.Id).Take(MaxProblems).Select(a => new { a.Id, a.TimeUtc, a.Action }).ToListAsync(ct))
            Found("inserted", $"{e.Id}", $"Der Eintrag vom {When(e.TimeUtc)} „{AuditActions.Describe(e.Action)}“ kam nicht von Bastion.", e.Id, e.TimeUtc);
        return (count, problems);
    }

    private (long Seq, string Mac)? End()
    {
        try { return File.Exists(EndFile) && File.ReadAllText(EndFile).Split(' ') is [var n, var mac] && long.TryParse(n, out var seq) ? (seq, mac) : null; }
        catch (IOException) { return null; }
    }

    private static string When(DateTimeOffset t) => t.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Der Benutzer hat sich die Abweichungen angesehen. Sie bleiben im Bericht, warnen aber nicht mehr. Eine neue Änderung am selben Eintrag warnt wieder.
    /// Ist der Stand selbst unbrauchbar (Schlüssel verloren), beginnt die Kette neu.
    /// </summary>
    public async Task<AuditReport> AcceptAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var state = await StateAsync(db, ct);
            if (state is null || state.Sign != SignOf(state))
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.AuditChain.ExecuteDeleteAsync(ct);
                await db.AuditLog.ExecuteUpdateAsync(s => s.SetProperty(a => a.Sealed, AuditEntity.Waiting), ct);
                await db.Settings.Where(s => s.Key == StateKey).ExecuteDeleteAsync(ct);
                await tx.CommitAsync(CancellationToken.None);
                if (!demo.Enabled) File.Delete(EndFile);
            }
            else
            {
                await SaveAsync(db, state with { Accepted = [.. (state.Accepted ?? []).Union(keys).TakeLast(5000)] }, ct);
                // Fehlt am Ende etwas, gilt ab jetzt das neue Ende.
                if (keys.Any(k => k.StartsWith("end:", StringComparison.Ordinal) || k.StartsWith("gap:", StringComparison.Ordinal) && (k.EndsWith($"-{state.Seq}", StringComparison.Ordinal) || End() is { } end && k.EndsWith($"-{end.Seq}", StringComparison.Ordinal))) && await db.AuditChain.AsNoTracking().OrderByDescending(c => c.Seq).FirstOrDefaultAsync(ct) is var last)
                {
                    var now = await StateAsync(db, ct);
                    now = now! with { Seq = last?.Seq ?? now.StartSeq, Mac = last is null ? now.StartMac : Convert.ToBase64String(last.Mac) };
                    await SaveAsync(db, now, ct);
                    WriteEnd(now);
                }
            }
        }
        finally { _gate.Release(); }
        return await VerifyAsync(ct);
    }
}
