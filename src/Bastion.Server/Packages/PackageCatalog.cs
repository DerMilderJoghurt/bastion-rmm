using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bastion.Server.Packages;

/// <summary>Wonach im Katalog gesucht und gefiltert wird.</summary>
/// <param name="In">all, name, id, moniker, publisher, tag, command, description oder origin.</param>
/// <param name="Only">Nur diese Pakete, zum Beispiel die auf den gewählten Geräten installierten. Kennungen mit dem Verwalter davor.</param>
/// <param name="Without">Diese Pakete nicht.</param>
/// <param name="Sort">name, id, publisher oder leer für die Reihenfolge nach Treffer.</param>
public sealed record CatalogQuery(string? Q = null, string In = "all", CatalogPick? Publishers = null, CatalogPick? Systems = null, CatalogPick? Names = null, CatalogPick? Ids = null, IReadOnlyCollection<string>? Only = null, IReadOnlyCollection<string>? Without = null, string? Sort = null, bool Down = false, int Skip = 0, int Take = 50);

/// <summary>Auswahl aus einem Filter: Werte, die passen sollen, und Werte, die nicht vorkommen dürfen.</summary>
public sealed record CatalogPick(IReadOnlyList<string> In, IReadOnlyList<string> Out)
{
    /// <summary>„a“ schließt ein, „!a“ schließt aus, je Zeile ein Wert. null = nichts gewählt.</summary>
    public static CatalogPick? Parse(string? text)
    {
        var all = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(500).ToLookup(v => v[0] == '!', v => v.TrimStart('!'));
        return all.Count == 0 ? null : new([.. all[false]], [.. all[true]]);
    }
    public bool Has(string value) => In.Contains(value);
    public bool Not(string value) => Out.Contains(value);
}

/// <summary>
/// Katalog der Programmpakete (ab 0.99.0). WinGet und Homebrew holt der Server beim Hersteller und schickt dabei nichts über die Geräte mit.
/// Welche Repositorys es für APT und DNF gibt, sagen die Geräte, von ihnen kommen auch die Listen. So stehen private und fremde Repositorys mit darin.
/// Wie oft das geschieht, steht in <see cref="CatalogPlan"/>, von Hand geht es jederzeit.
/// </summary>
public sealed class PackageCatalog(IServiceScopeFactory scopes, IHttpClientFactory http, AgentConnectionTracker tracker, AgentActionService actions, ExtensionCatalog extensions, PackageMemory memory, CatalogPlan plan, Demo.DemoMode demo, TimeProvider time, ILogger<PackageCatalog> logger) : BackgroundService
{
    public const string HttpClientName = "package-catalog";
    /// <summary>Der Index von WinGet, dieselbe Adresse nimmt auch winget selbst.</summary>
    public const string WingetUrl = "https://cdn.winget.microsoft.com/cache/source.msix";
    public const string FormulaUrl = "https://formulae.brew.sh/api/formula.json", CaskUrl = "https://formulae.brew.sh/api/cask.json";
    private const long MaxDownload = 256L * 1024 * 1024;
    private static readonly TimeSpan Forget = TimeSpan.FromDays(60);
    private static readonly IReadOnlyList<(string Id, string Manager, string Label, string Url)> Public = [("winget", "winget", "WinGet", WingetUrl), ("cask", "cask", "Homebrew Casks", CaskUrl), ("brew", "brew", "Homebrew Formulae", FormulaUrl)];

    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>Wann ein Gerät zuletzt nach seinen Repositorys gefragt wurde.</summary>
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _asked = new();
    /// <summary>Welches Gerät welches Repository gemeldet hat, damit ein aufgeräumtes System wieder verschwindet.</summary>
    private readonly ConcurrentDictionary<(string Feed, Guid Agent), (string System, DateTimeOffset At)> _seen = new();
    /// <summary>Von Hand angestoßene Abrufe, die laufen oder noch warten, weil gerade eine andere Quelle dran ist.</summary>
    private readonly ConcurrentDictionary<string, byte> _wanted = new();
    private volatile string? _busy, _source;

    /// <summary>Was gerade geladen wird, für die Oberfläche.</summary>
    public string? Busy => _busy;
    /// <summary>Wird diese Quelle gerade geladen?</summary>
    public bool Loading(string source) => _source == source;
    /// <summary>Kommt diese Quelle dran, sobald die vor ihr fertig sind?</summary>
    public bool Waiting(string source) => _source != source && _wanted.ContainsKey(source);

    /// <summary>Holt Kataloge jetzt, auch wenn noch keiner fällig ist, und wartet nicht darauf.</summary>
    /// <returns>Die Quellen, die damit neu dazugekommen sind. Leer = alle laufen oder warten schon.</returns>
    public IReadOnlyList<string> Request(IEnumerable<string> sources, string actor)
    {
        var added = sources.Where(s => CatalogPlan.Has(s) && _source != s && _wanted.TryAdd(s, 0)).ToList();
        if (added.Count == 0) return added;
        logger.LogInformation("Paketkatalog: Abruf von Hand durch {Actor}: {Sources}", actor, AuditLog.OneLine(string.Join(", ", added)));
        _ = Task.Run(async () =>
        {
            foreach (var source in added)
            {
                try { if (demo.Enabled) await PlayAsync(source); else await RefreshAsync(true, CancellationToken.None, source); }
                catch (Exception ex) { logger.LogWarning(ex, "Paketkatalog {Source}: Abruf von Hand gescheitert", AuditLog.OneLine(source)); }
                finally { _wanted.TryRemove(source, out _); }
            }
        });
        return added;
    }

    /// <summary>In der Demo gibt es nichts zu holen, der Abruf läuft nur zum Ansehen.</summary>
    private async Task PlayAsync(string source)
    {
        await _gate.WaitAsync();
        try
        {
            var from = PackageRules.Find(extensions, source)!;
            (_source, _busy) = (source, from.Label);
            await Task.Delay(TimeSpan.FromSeconds(3), time);
            await using var scope = scopes.CreateAsyncScope();
            var (now, managers) = (time.GetUtcNow(), from.Managers.ToArray());
            await scope.ServiceProvider.GetRequiredService<BastionDbContext>().PackageFeeds.Where(f => managers.Contains(f.Manager)).ExecuteUpdateAsync(s => s.SetProperty(f => f.CheckedUtc, now).SetProperty(f => f.FetchedUtc, now).SetProperty(f => f.SeenUtc, now).SetProperty(f => f.Error, (string?)null));
        }
        finally { (_busy, _source) = (null, null); _gate.Release(); }
    }

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromMinutes(10);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (demo.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), time);
        // Erst den Server hochkommen lassen, der Katalog hat Zeit.
        try { await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken); } catch (OperationCanceledException) { return; }
        do
        {
            try { await RefreshAsync(false, stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Paketkatalog nicht aktualisiert"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <param name="force">Auch wenn noch kein Abruf fällig ist, zum Beispiel von Hand.</param>
    public async Task RefreshAsync(bool force, CancellationToken ct, string? source = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var platforms = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => a.OsPlatform).Distinct().ToListAsync(ct)).ToHashSet();
            foreach (var s in PackageRules.Sources(extensions).Where(s => (source is null || s.Key == source) && (platforms.Contains(s.Platform) || force)))
            {
                if (!force && plan.Hours(s.Key) == 0) continue;
                _source = s.Key;
                if (s.Key is "winget" or "brew") foreach (var f in Public.Where(p => s.Managers.Contains(p.Manager))) await DownloadAsync(db, s.Key, f, force, ct);
                else if (s.Key is "apt" or "dnf") await CollectAsync(db, s, force, ct);
            }
        }
        finally { (_busy, _source) = (null, null); _gate.Release(); }
    }

    // ---------- WinGet und Homebrew ----------

    private async Task DownloadAsync(BastionDbContext db, string key, (string Id, string Manager, string Label, string Url) source, bool force, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var feed = await db.PackageFeeds.FirstOrDefaultAsync(f => f.Id == source.Id, ct);
        if (feed is null) db.PackageFeeds.Add(feed = new() { Id = source.Id, Manager = source.Manager, Label = source.Label });
        if (!force && !plan.Due(key, feed.CheckedUtc, feed.Error is not null, now)) return;
        _busy = source.Label;
        (feed.CheckedUtc, feed.SeenUtc) = (now, now);
        var folder = Directory.CreateTempSubdirectory("bastion-catalog-").FullName;
        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            if (feed.Stamp is { } tag && feed.Count > 0 && EntityTagHeaderValue.TryParse(tag, out var known)) request.Headers.IfNoneMatch.Add(known);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            feed.Error = null;
            if (response.StatusCode == HttpStatusCode.NotModified) 
            {
                // Der gespeicherte Stand ist noch der neueste, also stimmt er ab jetzt wieder.
                feed.FetchedUtc = now;
                logger.LogInformation("Paketkatalog {Source}: nichts Neues", source.Label);
                return;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxDownload) throw new InvalidDataException("Die Datei ist zu groß.");
            var file = Path.Combine(folder, "download");
            await using (var target = File.Create(file))
            await using (var from = await response.Content.ReadAsStreamAsync(ct))
            {
                var buffer = new byte[128 * 1024];
                for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
                {
                    if (target.Length + n > MaxDownload) throw new InvalidDataException("Die Datei ist zu groß.");
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            List<PackageCatalogEntity> list;
            if (source.Manager == "winget") list = PackageLists.Winget(file, folder);
            else await using (var json = File.OpenRead(file)) list = await PackageLists.BrewAsync(source.Manager, json, ct);
            if (list.Count == 0) throw new InvalidDataException("Die Liste ist leer.");
            await StoreAsync(db, source.Manager, list, ct);
            (feed.Stamp, feed.Count, feed.FetchedUtc) = (response.Headers.ETag?.ToString() is { Length: <= 200 } etag ? etag : null, list.Count, now);
            logger.LogInformation("Paketkatalog {Source}: {Count} Pakete, {Size} KB geladen", source.Label, list.Count, new FileInfo(file).Length / 1024);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException or IOException or Microsoft.Data.Sqlite.SqliteException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Der letzte Stand gilt weiter. Ohne Internet am Server sucht die Oberfläche über ein Gerät.
            feed.Error = Clip(ex is OperationCanceledException ? "Zeitüberschreitung" : ex.Message, 1000);
            logger.LogWarning("Paketkatalog {Source} nicht geladen: {Message}", source.Label, feed.Error);
        }
        finally
        {
            Directory.Delete(folder, true);
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    // ---------- APT und DNF ----------

    /// <summary>Fragt die verbundenen Geräte nach ihren Repositorys und holt die Listen, zu denen es etwas Neues gibt.</summary>
    private async Task CollectAsync(BastionDbContext db, PackageSource source, bool force, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var manager = source.Managers[0];
        var agents = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.OsPlatform == "linux" && a.SmallJson == null).Select(a => new { a.Id, a.Hostname, a.AgentVersion }).ToListAsync(ct))
            .Where(a => tracker.IsConnected(a.Id) && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.PackagesMinVersion) && (force || plan.Due(source.Key, _asked.TryGetValue(a.Id, out var at) ? at : null, false, now))).ToList();
        if (agents.Count == 0) return;
        _busy = source.Label;
        var feeds = await db.PackageFeeds.Where(f => f.Manager == manager).ToDictionaryAsync(f => f.Id, ct);
        var changed = false;
        // Auffrischen dauert je Gerät einige Sekunden, deshalb antworten mehrere zugleich. Ältere Agents nennen die Listen, wie sie sind.
        using var slots = new SemaphoreSlim(8);
        var answers = await Task.WhenAll(agents.Select(async a =>
        {
            await slots.WaitAsync(ct);
            try { return await actions.RunAsync(a.Id, AgentActions.AppCatalog, new Dictionary<string, string> { ["fresh"] = "1" }, AuditLog.SystemActor, ct); }
            finally { slots.Release(); }
        }));
        foreach (var (a, result) in agents.Zip(answers))
        {
            _asked[a.Id] = now;
            List<PackageFeedDto>? there = null;
            try { if (result is { Ok: true, Output: { } json }) there = JsonSerializer.Deserialize<List<PackageFeedDto>>(json, JsonSerializerOptions.Web); } catch (JsonException) { }
            if (there is null) { logger.LogInformation("Paketkatalog {Source}: {Device} nennt seine Repositorys nicht: {Message}", source.Label, a.Hostname, result.Message); continue; }
            foreach (var old in _seen.Keys.Where(k => k.Agent == a.Id)) _seen.TryRemove(old, out _);
            foreach (var f in there.Where(f => f.Id.StartsWith(manager + "|", StringComparison.Ordinal) && f.Id.Length <= 300).Take(200))
            {
                _seen[(f.Id, a.Id)] = (f.System, now);
                if (!feeds.TryGetValue(f.Id, out var feed)) { db.PackageFeeds.Add(feeds[f.Id] = feed = new() { Id = f.Id, Manager = manager }); changed = true; }
                (feed.Label, feed.Foreign, feed.SeenUtc, feed.CheckedUtc) = (Clip(CleanText.Of(f.Label) ?? "", 300), f.Foreign, now, now);
                var system = Clip(CleanText.Of(f.System) ?? "", 100);
                if (system.Length > 0 && !feed.Systems.Contains(system)) { feed.Systems = [.. feed.Systems, system]; changed = true; }
                // Der Stempel beginnt mit dem Datum. Ein Gerät, das länger nicht nachgesehen hat, bringt nichts Neues.
                if (feed.Data is not null && string.CompareOrdinal(f.Stamp, feed.Stamp) <= 0) continue;
                var list = await actions.RunAsync(a.Id, AgentActions.AppCatalog, new Dictionary<string, string> { ["feed"] = f.Id }, AuditLog.SystemActor, ct);
                byte[]? data = null;
                try { if (list is { Ok: true, Output: { Length: > 0 } packed }) data = Convert.FromBase64String(packed); } catch (FormatException) { }
                if (data is null || Packed.ReadText(data, PackageLists.MaxText) is not { } text)
                {
                    feed.Error = Clip(list.Ok ? "Die Antwort des Geräts war nicht lesbar." : list.Message, 1000);
                    logger.LogWarning("Paketkatalog {Source}: „{Feed}“ kam nicht von {Device}: {Message}", source.Label, f.Label, a.Hostname, feed.Error);
                    continue;
                }
                (feed.Data, feed.Stamp, feed.Count, feed.FetchedUtc, feed.Error) = (data, Clip(f.Stamp, 200), PackageLists.Count(text), now, null);
                changed = true;
                logger.LogInformation("Paketkatalog {Source}: „{Feed}“ von {Device} geladen, {Count} Pakete", source.Label, f.Label, a.Hostname, feed.Count);
                await db.SaveChangesAsync(ct);
            }
        }
        // Gibt es das Repository auf keinem Gerät mehr, verschwinden nach zwei Monaten auch seine Pakete.
        foreach (var old in feeds.Values.Where(f => now - f.SeenUtc > Forget).ToList()) { db.Remove(old); feeds.Remove(old.Id); changed = true; }
        await db.SaveChangesAsync(ct);
        if (!changed) return;
        var merged = PackageLists.Merge(manager, feeds.Values.OrderBy(f => f.Foreign).ThenBy(f => f.Label, StringComparer.Ordinal));
        if (merged.Count > 0) await StoreAsync(db, manager, merged, ct);
    }

    // ---------- Speichern ----------

    /// <summary>Tauscht alle Pakete einer Verwaltung aus. Wer gerade sucht, sieht bis zum Schluss die alten.</summary>
    public static async Task StoreAsync(BastionDbContext db, string manager, IReadOnlyCollection<PackageCatalogEntity> list, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.PackageCatalog.Where(p => p.Manager == manager).ExecuteDeleteAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using (var writer = await connection.BeginBinaryImportAsync("copy package_catalog (manager, package_id, name, publisher, moniker, tags, commands, description, versions, systems, origin) from stdin (format binary)", ct))
        {
            foreach (var p in list.DistinctBy(p => p.PackageId))
            {
                await writer.StartRowAsync(ct);
                foreach (var text in (string[])[manager, p.PackageId, p.Name, p.Publisher, p.Moniker, p.Tags, p.Commands, p.Description]) await writer.WriteAsync(CleanText.Of(text), ct);
                await writer.WriteAsync(p.Versions.ToArray(), ct);
                await writer.WriteAsync(p.Systems.ToArray(), ct);
                await writer.WriteAsync(p.Origin, ct);
            }
            await writer.CompleteAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // ---------- Suchen ----------

    /// <summary>Alle Pakete, die zu Suche und Filtern passen.</summary>
    public static IQueryable<PackageCatalogEntity> Find(BastionDbContext db, PackageSource source, CatalogQuery query)
    {
        var managers = source.Managers.ToArray();
        var all = db.PackageCatalog.AsNoTracking().Where(p => managers.Contains(p.Manager));
        if (query.Publishers is { } publishers) { var (yes, no) = Both(publishers); all = all.Where(p => (yes.Length == 0 || yes.Contains(p.Publisher)) && !no.Contains(p.Publisher)); }
        if (query.Names is { } names) { var (yes, no) = Both(names); all = all.Where(p => (yes.Length == 0 || yes.Contains(p.Name)) && !no.Contains(p.Name)); }
        if (query.Ids is { } chosen) { var (yes, no) = Both(chosen); all = all.Where(p => (yes.Length == 0 || yes.Contains(p.PackageId)) && !no.Contains(p.PackageId)); }
        if (query.Systems is { } systems) { var (yes, no) = Both(systems); all = all.Where(p => (yes.Length == 0 || p.Systems.Any(x => yes.Contains(x))) && !p.Systems.Any(x => no.Contains(x))); }
        if (query.Only is { } only) { var ids = only.ToArray(); all = all.Where(p => ids.Contains(p.Manager + ":" + p.PackageId)); }
        if (query.Without is { Count: > 0 } without) { var ids = without.ToArray(); all = all.Where(p => !ids.Contains(p.Manager + ":" + p.PackageId)); }
        var q = (query.Q ?? "").Trim();
        // Jedes Wort muss vorkommen, die Reihenfolge ist egal: „firefox de“ findet „Mozilla Firefox (de)“.
        foreach (var word in q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(6))
        {
            var like = "%" + Escape(word) + "%";
            all = query.In switch
            {
                "name" => all.Where(p => EF.Functions.ILike(p.Name, like, "\\")), "id" => all.Where(p => EF.Functions.ILike(p.PackageId, like, "\\")), "moniker" => all.Where(p => EF.Functions.ILike(p.Moniker, like, "\\")),
                "publisher" => all.Where(p => EF.Functions.ILike(p.Publisher, like, "\\")), "tag" => all.Where(p => EF.Functions.ILike(p.Tags, like, "\\")), "command" => all.Where(p => EF.Functions.ILike(p.Commands, like, "\\")),
                "description" => all.Where(p => EF.Functions.ILike(p.Description, like, "\\")), "origin" => all.Where(p => EF.Functions.ILike(p.Origin, like, "\\")),
                _ => all.Where(p => EF.Functions.ILike(p.Name + " " + p.PackageId + " " + p.Moniker + " " + p.Publisher + " " + p.Tags + " " + p.Commands + " " + p.Description + " " + p.Origin, like, "\\")),
            };
        }
        return all;
    }

    private static (string[] Yes, string[] No) Both(CatalogPick pick) => ([.. pick.In], [.. pick.Out]);

    /// <summary>Treffer und wie viele es insgesamt sind.</summary>
    public static async Task<(List<PackageCatalogEntity> List, int Total)> SearchAsync(BastionDbContext db, PackageSource source, CatalogQuery query, CancellationToken ct)
    {
        var (all, q) = (Find(db, source, query), (query.Q ?? "").Trim());
        var total = await all.CountAsync(ct);
        IOrderedQueryable<PackageCatalogEntity> sorted;
        if (query.Sort == "id") sorted = query.Down ? all.OrderByDescending(p => p.PackageId.ToLower()) : all.OrderBy(p => p.PackageId.ToLower());
        else if (query.Sort == "publisher") sorted = (query.Down ? all.OrderByDescending(p => p.Publisher.ToLower()) : all.OrderBy(p => p.Publisher.ToLower())).ThenBy(p => p.Name.ToLower());
        else if (query.Sort == "name" || q.Length == 0) sorted = query.Down ? all.OrderByDescending(p => p.Name.ToLower()) : all.OrderBy(p => p.Name.ToLower());
        else
        {
            var (low, start, part) = (q.ToLowerInvariant(), Escape(q) + "%", "%" + Escape(q) + "%");
            var whole = WholeWords(q);
            sorted = all.OrderBy(p => p.Name.ToLower() == low || p.PackageId.ToLower() == low || p.Moniker.ToLower() == low ? 0
                : Regex.IsMatch(p.Name + " " + p.PackageId, whole, RegexOptions.IgnoreCase) ? 1 : EF.Functions.ILike(p.Name, start, "\\") ? 2 : EF.Functions.ILike(p.Name, part, "\\") || EF.Functions.ILike(p.PackageId, part, "\\") ? 3 : 4)
                // „firefox“ passt auf über hundert Sprachfassungen gleich gut, die ohne Zusatz in der Kennung gehört nach vorn.
                .ThenBy(p => p.PackageId.Length).ThenBy(p => p.Name.Length).ThenBy(p => p.Name.ToLower());
        }
        return (await sorted.ThenBy(p => p.PackageId).Skip(query.Skip).Take(query.Take).ToListAsync(ct), total);
    }

    /// <summary>Alle Wörter kommen als ganzes Wort vor, für PostgreSQL. So steht bei „firefox de“ „Mozilla Firefox (de)“ vor der „Developer Edition“.</summary>
    internal static string WholeWords(string q)
        => "^" + string.Concat(q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(6).Select(w => $"(?=.*(^|[^[:alnum:]]){Regex.Escape(w)}($|[^[:alnum:]]))"));

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>
    /// Sucht direkt über ein Gerät: für Paketverwaltungen aus Erweiterungen und solange der Katalog noch leer ist. Was es findet, steht danach auch im Katalog.
    /// </summary>
    /// <returns>Fehlermeldung oder null.</returns>
    public async Task<string?> AskDeviceAsync(BastionDbContext db, PackageSource source, string q, IReadOnlyCollection<Guid> preferred, CancellationToken ct)
    {
        q = q.Trim();
        if (q.Length < 2) return "Bitte mindestens zwei Zeichen eingeben.";
        var platform = source.Platform;
        var devices = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.OsPlatform == platform && a.SmallJson == null).Select(a => a.Id).ToListAsync(ct)).Where(tracker.IsConnected).OrderByDescending(preferred.Contains).Take(20).ToList();
        if (devices.Count == 0) return "Dafür muss mindestens ein Gerät mit dieser Paketverwaltung online sein.";
        var states = await db.AgentSnapshots.AsNoTracking().Where(s => devices.Contains(s.AgentId) && s.Kind == AgentActions.Updates).ToDictionaryAsync(s => s.AgentId, s => s.DataJson, ct);
        bool Has(Guid id, string manager)
        {
            try { return states.GetValueOrDefault(id) is { } json && JsonSerializer.Deserialize<UpdateStateDto>(json, JsonSerializerOptions.Web)?.Managers?.Contains(manager) == true; }
            catch (JsonException) { return false; }
        }
        string? problem = null;
        foreach (var manager in source.Managers)
        {
            var device = devices.Find(d => Has(d, manager));
            if (device == default) { problem ??= $"Auf keinem Gerät, das gerade online ist, gibt es {source.Label}."; continue; }
            var key = await memory.KeyAsync(db, device, manager, q, extensions.IsSource(manager), ct);
            var hits = memory.Find(key);
            if (hits is null)
            {
                var result = await actions.RunAsync(device, AgentActions.AppSearch, new Dictionary<string, string> { ["manager"] = manager, ["q"] = q }, AuditLog.SystemActor, ct);
                try { if (result is { Ok: true, Output: { } json }) hits = JsonSerializer.Deserialize<List<AppVersionDto>>(json, JsonSerializerOptions.Web); } catch (JsonException) { }
                if (hits is null) { problem = result.Message; continue; }
                memory.Remember(key, hits);
            }
            problem = null;
            var valid = hits.Where(h => PackageRules.ValidId($"{manager}:{h.Id}")).DistinctBy(h => h.Id).ToList();
            var ids = valid.Select(h => h.Id).ToList();
            var known = await db.PackageCatalog.Where(p => p.Manager == manager && ids.Contains(p.PackageId)).ToDictionaryAsync(p => p.PackageId, ct);
            foreach (var h in valid)
            {
                if (!known.TryGetValue(h.Id, out var p)) db.PackageCatalog.Add(p = new() { Manager = manager, PackageId = h.Id, Publisher = manager == "winget" ? Clip(PackageLists.Publisher(h.Id), 200) : "" });
                p.Name = Clip(CleanText.Of(h.Name) ?? h.Id, 300);
                // Der Kurzname merkt sich bei Snaps, dass sie ohne Abschottung laufen. Der Herausgeber steht hinter „Snap Store“.
                if (manager == "snap") (p.Moniker, p.Publisher) = (h.Classic == true ? "classic" : "", Clip(CleanText.Of(h.Origin?.Split(", ", 2) is [_, var who] ? who : "") ?? "", 200));
                if (!string.IsNullOrEmpty(h.Description)) p.Description = Clip(CleanText.Of(h.Description)!, 500);
                // Ist das Paket dort installiert, nennt manche Quelle statt der neuesten die installierte Version.
                if (p.Versions.Count == 0 && h.Installed != true && PackageRules.ValidVersion(h.Version)) p.Versions = [h.Version];
            }
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { db.ChangeTracker.Clear(); }
        }
        return problem;
    }

    /// <summary>Alle Versionen eines Pakets vom Gerät, wenn der Katalog sie nicht kennt.</summary>
    public async Task<List<string>> VersionsAsync(BastionDbContext db, PackageSource source, string id, CancellationToken ct)
    {
        var (manager, name) = (id.Split(':')[0], PackageRules.Bare(id));
        var package = await db.PackageCatalog.FirstOrDefaultAsync(p => p.Manager == manager && p.PackageId == name, ct);
        if (package?.Versions.Count > 1 || source.Key is not "winget" && !source.Windows) return package?.Versions ?? [];
        var platform = source.Platform;
        var device = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.OsPlatform == platform && a.SmallJson == null).Select(a => a.Id).ToListAsync(ct)).FirstOrDefault(tracker.IsConnected);
        if (device == default) return package?.Versions ?? [];
        var result = await actions.RunAsync(device, AgentActions.AppVersions, new Dictionary<string, string> { ["manager"] = manager, ["id"] = name }, AuditLog.SystemActor, ct);
        try
        {
            if (result is not { Ok: true, Output: { } json } || JsonSerializer.Deserialize<List<string>>(json) is not { Count: > 0 } list) return package?.Versions ?? [];
            list = [.. list.Where(PackageRules.ValidVersion).Take(PackageLists.MaxVersions)];
            if (package is not null) { package.Versions = list; await db.SaveChangesAsync(ct); }
            return list;
        }
        catch (JsonException) { return package?.Versions ?? []; }
    }
}
