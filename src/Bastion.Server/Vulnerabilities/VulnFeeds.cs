using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Vulnerabilities;

/// <summary>
/// Hält die Liste der bekannten Sicherheitslücken aktuell (ab 0.69.0). Geladen werden nur öffentliche Dateien, Angaben über die Geräte gehen nie nach
/// außen. Listen einzelner Distributionen und von Microsoft lädt der Server erst, wenn es ein passendes Gerät gibt.
/// </summary>
public sealed class VulnFeeds(IServiceScopeFactory scopes, IHttpClientFactory http, TimeProvider time, ILogger<VulnFeeds> logger) : BackgroundService
{
    public const string HttpClientName = "vuln-feeds";
    private const string EnabledKey = "vuln.enabled", HoursKey = "vuln.hours";
    /// <summary>Wie oft Bastion nach neuen Lücken sieht, in Stunden; 0 = nur von Hand.</summary>
    public static readonly IReadOnlyList<int> Choices = [1, 2, 3, 6, 8, 12, 24, 0];
    public const int MaxHours = 30 * 24;
    public const int DefaultHours = 6;
    /// <summary>So viele Monate zurück merkt sich Bastion die KB-Nummern von Microsoft. Ältere Lücken stehen in den übrigen Quellen.</summary>
    internal const int MicrosoftMonths = 48;
    private const int FirstYear = 2002;
    internal const string Epss = "epss", Euvd = "euvd", EuvdIds = "euvd:ids", EuvdExploited = "euvd:kev";
    /// <summary>Die EUVD füllt nur Lücken der anderen Quellen. Beim ersten Mal reichen deshalb die Änderungen der letzten Wochen.</summary>
    private const int EuvdDays = 30, EuvdPage = 100, EuvdMaxPerDay = 50_000;
    private static readonly TimeSpan Check = TimeSpan.FromMinutes(10), Retry = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _wake = new(0, 1);
    private volatile bool _enabled = true;
    private volatile string? _running;
    private volatile bool _force, _round;
    private volatile int _hours = DefaultHours;

    public bool Enabled => _enabled;
    public int Hours => _hours;
    public static string HoursText(int hours) => hours switch { 0 => "Nur von Hand", 1 => "Jede Stunde", 24 => "Einmal am Tag", _ when hours % 24 == 0 => $"Alle {hours / 24} Tage", _ => $"Alle {hours} Stunden" };
    /// <summary>Was gerade geladen wird, null = nichts.</summary>
    public string? Running => _running;
    /// <summary>Ein Lauf ist unterwegs oder beginnt gleich.</summary>
    public bool Busy => _enabled && (_force || _round);
    /// <summary>Stand je Quelle, auch während eines Laufs im Hintergrund.</summary>
    public FeedProgress Progress { get; } = new();
    /// <summary>Die Demo spielt gerade einen Lauf vor.</summary>
    internal bool Playing { get; set; }
    /// <summary>Neue Daten sind da, die Geräte müssen neu verglichen werden.</summary>
    public event Action? Changed;

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromMinutes(60);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
        // Ohne „Accept“ halten manche Firewalls eine Abfrage für einen Angriff und antworten mit 403.
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
    }

    public async Task LoadAsync(BastionDbContext db)
    {
        var values = await db.Settings.AsNoTracking().Where(s => s.Key == EnabledKey || s.Key == HoursKey).ToDictionaryAsync(s => s.Key, s => s.Value);
        _enabled = values.GetValueOrDefault(EnabledKey) != "0";
        _hours = int.TryParse(values.GetValueOrDefault(HoursKey), out var hours) && hours is >= 0 and <= MaxHours ? hours : DefaultHours;
    }

    public async Task SaveAsync(BastionDbContext db, bool on, int hours, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (EnabledKey, on ? "1" : "0"), (HoursKey, hours.ToString(CultureInfo.InvariantCulture)) })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value;
        }
        await db.SaveChangesAsync(ct);
        (_enabled, _hours) = (on, hours);
        if (on) Wake();
    }

    /// <summary>Sofort nach neuen Daten sehen.</summary>
    public void Refresh() { _force = true; Wake(); }

    /// <summary>Prüft, ob es für ein neues Gerät noch Daten zu laden gibt.</summary>
    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    /// <summary>Beschriftung einer Quelle für die Oberfläche.</summary>
    public static string Label(string key)
    {
        var (kind, rest) = key.Split(':', 2) is { Length: 2 } p ? (p[0], p[1]) : (key, "");
        return kind switch
        {
            "nvd" => rest.Length > 0 ? "NVD " + rest : "NVD", "cve" => "CVE.org", "kev" => "CISA KEV", Epss => "EPSS (FIRST.org)", Euvd => "EUVD (ENISA)", "msrc" => "Microsoft " + rest, "debian" => "Debian " + rest, "ubuntu" => "Ubuntu " + rest,
            "almalinux" => "AlmaLinux " + rest, "rocky" => "Rocky Linux " + rest, "redhat" => "Red Hat Enterprise Linux " + rest, "opensuse" => "openSUSE Leap " + rest, "alpine" => "Alpine Linux " + rest, "freebsd" => "FreeBSD (VuXML)", _ => key,
        };
    }

    private sealed record Job(string Key, TimeSpan Every, Func<BastionDbContext, VulnFeedEntity, CancellationToken, Task<bool>> Run);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), time, stoppingToken);
            while (true)
            {
                // Ist die Datenbank mitten im Abruf weg, darf das nicht den ganzen Server beenden (bis 0.97.2 war das so).
                try { if (_enabled && (_hours > 0 || _force)) await RoundAsync(stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Schwachstellen: Abruf abgebrochen, Bastion versucht es später wieder"); }
                await _wake.WaitAsync(Check, stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }

    internal async Task RoundAsync(CancellationToken ct)
    {
        _round = true;
        try { await LoadAllAsync(ct); }
        finally { _round = false; }
    }

    private async Task LoadAllAsync(CancellationToken ct)
    {
        var force = _force;
        _force = false;
        List<Job> jobs;
        try { jobs = await JobsAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Quellen für Schwachstellen nicht bestimmt"); return; }
        // Nicht jede Quelle ist jedes Mal dran.
        bool Due(Job job, VulnFeedEntity? feed, DateTimeOffset now)
            => feed?.FetchedUtc is null || now - feed.FetchedUtc >= job.Every || force && job.Every <= TimeSpan.FromDays(1) && now - feed.FetchedUtc > TimeSpan.FromMinutes(1);
        bool Later(VulnFeedEntity? feed, DateTimeOffset now) => !force && feed?.Error is not null && now - feed.TriedUtc < Retry;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var known = await scope.ServiceProvider.GetRequiredService<BastionDbContext>().VulnFeeds.AsNoTracking().ToDictionaryAsync(f => f.Key, ct);
            var now = time.GetUtcNow();
            var open = jobs.Where(j => known.GetValueOrDefault(j.Key) is var feed && Due(j, feed, now) && !Later(feed, now)).Select(j => j.Key).ToList();
            if (open.Count > 0) Progress.Begin(open);
        }
        try { if (await JobsAsync(jobs, Due, Later, ct)) Changed?.Invoke(); }
        finally { Progress.End(); }
    }

    /// <returns>Gibt es Neues, das die Geräte betrifft?</returns>
    private async Task<bool> JobsAsync(List<Job> jobs, Func<Job, VulnFeedEntity?, DateTimeOffset, bool> isDue, Func<VulnFeedEntity?, DateTimeOffset, bool> later, CancellationToken ct)
    {
        var changed = false;
        foreach (var job in jobs)
        {
            if (!_enabled) break;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var feed = await FeedAsync(db, job.Key, ct);
            var now = time.GetUtcNow();
            var due = isDue(job, feed, now);
            // Die großen Bestände brauchen beim ersten Mal lange. Was bis dahin da ist, zeigt Bastion schon.
            if (due && changed && job.Key == "cve") { changed = false; Changed?.Invoke(); }
            if (!due || later(feed, now)) { Progress.Skip(job.Key); continue; }
            _running = Label(job.Key);
            Progress.Start(job.Key);
            var started = System.Diagnostics.Stopwatch.StartNew();
            string? error = null;
            var (updated, state) = (false, feed.State);
            try
            {
                updated = await job.Run(db, feed, ct);
                state = feed.State;
                if (updated) logger.LogInformation("Schwachstellen: {Feed} eingelesen ({Seconds} s)", Label(job.Key), (int)started.Elapsed.TotalSeconds);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // Bei CVE.org und EUVD ist der Stand der letzte übernommene Tag und gilt auch, wenn ein späterer fehlt.
                if (job.Key is "cve" or Euvd) state = feed.State;
                error = ex is RefusedException refused ? refused.Message : ex is HttpRequestException { StatusCode: { } code } ? $"Der Server der Quelle antwortet mit Fehler {(int)code}." : ex is HttpRequestException or TaskCanceledException ? "Die Quelle ist nicht erreichbar." : ex is HttpIOException ? "Die Verbindung zur Quelle brach ab." : ex.Message;
                logger.LogWarning("Schwachstellen: {Feed} nicht geladen: {Message}", Label(job.Key), ex.Message);
            }
            finally { _running = null; }
            error = error is { Length: > 500 } ? error[..500] : error;
            var done = time.GetUtcNow();
            await using var after = scopes.CreateAsyncScope();
            await after.ServiceProvider.GetRequiredService<BastionDbContext>().VulnFeeds.Where(f => f.Id == feed.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.TriedUtc, done).SetProperty(f => f.Error, error).SetProperty(f => f.FetchedUtc, f => error == null ? done : f.FetchedUtc).SetProperty(f => f.State, state), ct);
            // Angriffswahrscheinlichkeit und Kennungen ändern nichts daran, welches Gerät betroffen ist.
            changed |= updated && job.Key is not (Epss or EuvdIds or EuvdExploited);
            Progress.Finish(job.Key, error is null);
            if (updated && job.Key == "cve") { changed = false; Changed?.Invoke(); }
        }
        return changed;
    }

    private static async Task<VulnFeedEntity> FeedAsync(BastionDbContext db, string key, CancellationToken ct)
    {
        var feed = await db.VulnFeeds.AsNoTracking().FirstOrDefaultAsync(f => f.Key == key, ct);
        if (feed is not null) return feed;
        // NVD und CVE.org teilen sich je eine Nummer, ihre Bereiche werden je Lücke ersetzt.
        var row = new VulnFeedEntity { Id = (short)((await db.VulnFeeds.MaxAsync(f => (short?)f.Id, ct) ?? 0) + 1), Key = key };
        db.VulnFeeds.Add(row);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return row;
    }

    /// <summary>Welche Quellen die vorhandenen Geräte brauchen. Das Wichtigste zuerst, damit früh Ergebnisse da sind.</summary>
    private async Task<List<Job>> JobsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var systems = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.OsPlatform, a.OsDescription }).Distinct().ToListAsync(ct))
            .Select(a => DistroFeeds.Of(a.OsPlatform, a.OsDescription)).ToList();
        if (systems.Count == 0) return [];
        var now = time.GetUtcNow();
        var every = TimeSpan.FromHours(_hours > 0 ? _hours : DefaultHours) - TimeSpan.FromMinutes(1);
        // Diese Listen erscheinen einmal am Tag, öfter als alle sechs Stunden fragt Bastion deshalb nicht.
        var daily = every > TimeSpan.FromHours(5.9) ? every : TimeSpan.FromHours(5.9);
        var jobs = new List<Job> { new("kev", every, ExploitedAsync), new(EuvdExploited, daily, EuvdExploitedAsync), new(Epss, daily, EpssAsync) };
        var distros = systems.OfType<string>().Distinct().Order().ToList();
        foreach (var name in distros.Where(d => d.StartsWith("debian:", StringComparison.Ordinal))) jobs.Add(new(name, every, (d, f, t) => DebianAsync(d, f, name[7..], t)));
        foreach (var name in distros.Where(d => d.StartsWith("ubuntu:", StringComparison.Ordinal))) jobs.Add(new(name, every, (d, f, t) => UbuntuAsync(d, f, name[7..], t)));
        foreach (var name in distros.Where(d => OsvArchive(d) is not null)) jobs.Add(new(name, every, (d, f, t) => OsvAsync(d, f, name, t)));
        foreach (var name in distros.Where(d => d.StartsWith("alpine:", StringComparison.Ordinal))) jobs.Add(new(name, every, (d, f, t) => AlpineAsync(d, f, name[7..], t)));
        if (distros.Contains("freebsd")) jobs.Add(new("freebsd", every, FreeBsdAsync));
        if (systems.Contains("windows"))
            for (var i = 0; i < MicrosoftMonths; i++)
            {
                var month = now.AddMonths(-i).ToString("yyyy-MMM", CultureInfo.InvariantCulture);
                var early = i == 0 && now.Day < 14; // Vor dem Patchday gibt es das Dokument oft noch nicht.
                jobs.Add(new("msrc:" + month, i < 2 ? every : TimeSpan.FromDays(30), (d, f, t) => MicrosoftAsync(d, f, month, early, t)));
            }
        jobs.Add(new("cve", every, CveOrgAsync));
        for (var year = now.Year; year >= FirstYear; year--)
        {
            var y = year;
            jobs.Add(new("nvd:" + y, TimeSpan.FromDays(3650), (d, f, t) => NvdAsync(d, f, y.ToString(CultureInfo.InvariantCulture), t)));
        }
        jobs.Add(new("nvd", every, (d, f, t) => NvdAsync(d, f, "modified", t)));
        // Zuletzt: Was die anderen schon kennen, braucht die EUVD nicht mehr zu ergänzen. Fällt eine von ihnen aus, springt sie ein.
        jobs.Add(new(EuvdIds, daily, EuvdIdsAsync));
        jobs.Add(new(Euvd, every, EuvdAsync));
        return jobs;
    }

    // ---- Laden ----
    /// <summary>Lädt nur, was sich geändert hat; null = unverändert.</summary>
    private async Task<(HttpResponseMessage Response, Stream Body)?> GetAsync(string url, VulnFeedEntity feed, CancellationToken ct, string? accept = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (accept is not null) request.Headers.Accept.ParseAdd(accept);
            if (feed is { FetchedUtc: not null, State: { Length: > 2 } tag }) request.Headers.TryAddWithoutValidation("If-None-Match", tag);
            var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotModified) { response.Dispose(); return null; }
            // Erst ganz herunterladen, dann einlesen: Wartet die Leitung auf die Datenbank, legt die Quelle irgendwann auf.
            FileStream? file = null;
            try
            {
                if (!response.IsSuccessStatusCode) throw new RefusedException(response.StatusCode, url, await StartAsync(response, ct), response.Headers.RetryAfter is { } after ? after.Delta ?? after.Date - time.GetUtcNow() : null);
                file = await TempAsync(await response.Content.ReadAsStreamAsync(ct), response.Content.Headers.ContentLength, ct);
                feed.State = response.Headers.ETag?.ToString() is { Length: <= 300 } e ? e : null;
                return (response, file);
            }
            catch (Exception ex)
            {
                if (file is not null) await file.DisposeAsync();
                response.Dispose();
                if (attempt >= 3 || ex is not (IOException or HttpRequestException { StatusCode: null })) throw;
            }
            await Task.Delay(TimeSpan.FromSeconds(5 * attempt), time, ct);
        }
    }

    /// <summary>Die Quelle hat abgelehnt. Adresse und Anfang der Antwort stehen dabei, denn oft sagt erst die, wer ablehnt: die Quelle, ihre Firewall oder ein Proxy dazwischen.</summary>
    internal sealed class RefusedException(HttpStatusCode code, string url, string answer, TimeSpan? after)
        : HttpRequestException($"Der Server der Quelle antwortet mit Fehler {(int)code}. Adresse: {url}" + (answer.Length > 0 ? $" Antwort: {answer}" : ""), null, code)
    {
        /// <summary>So lange soll Bastion laut Quelle warten.</summary>
        public TimeSpan? After => after;
    }

    private static async Task<string> StartAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var buffer = new byte[4096];
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            return Plain(Encoding.UTF8.GetString(buffer, 0, await body.ReadAtLeastAsync(buffer, buffer.Length, false, ct)));
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException) { return ""; }
    }

    /// <summary>Fehlerseite ohne HTML, höchstens 200 Zeichen.</summary>
    internal static string Plain(string html)
    {
        var text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<(style|script)\b.*?(</\1>|$)", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase), "<[^>]*>?", " "));
        text = Regex.Replace(text, @"[\s\p{C}]+", " ").Trim();
        return text.Length > 200 ? text[..200] + " …" : text;
    }

    private async Task<bool> ExploitedAsync(BastionDbContext db, VulnFeedEntity feed, CancellationToken ct)
    {
        if (await GetAsync("https://raw.githubusercontent.com/cisagov/kev-data/main/known_exploited_vulnerabilities.json", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        await using var body = r.Body;
        var rows = VulnParsers.Exploited(r.Body);
        if (rows.Count == 0) throw new InvalidDataException("Die Liste ist leer.");
        await VulnStore.ReplaceExploitedAsync(db, rows, false, ct);
        return true;
    }

    // ---- EPSS: Angriffswahrscheinlichkeit ----
    /// <summary>Die Tagesdatei mit allen CVEs. Einzelne CVEs fragt Bastion nie ab, sonst ließe sich daraus auf die Geräte schließen.</summary>
    private async Task<bool> EpssAsync(BastionDbContext db, VulnFeedEntity feed, CancellationToken ct)
    {
        if (await GetAsync("https://epss.empiricalsecurity.com/epss_scores-current.csv.gz", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        await using var gzip = new GZipStream(r.Body, CompressionMode.Decompress);
        await VulnStore.ReplaceEpssAsync(db, VulnParsers.Epss(gzip), ct);
        return true;
    }

    // ---- EUVD: Datenbank der EU ----
    private const string EuvdApi = "https://euvdservices.enisa.europa.eu/api/";

    private async Task<bool> EuvdExploitedAsync(BastionDbContext db, VulnFeedEntity feed, CancellationToken ct)
    {
        if (await GetAsync(EuvdApi + "kev/dump", feed, ct, "application/json") is not { } r) return false;
        using var _ = r.Response;
        await using var body = r.Body;
        var rows = VulnParsers.EuvdExploited(r.Body);
        if (rows.Count == 0) throw new InvalidDataException("Die Liste ist leer.");
        await VulnStore.ReplaceExploitedAsync(db, rows, true, ct);
        return true;
    }

    private async Task<bool> EuvdIdsAsync(BastionDbContext db, VulnFeedEntity feed, CancellationToken ct)
    {
        if (await GetAsync(EuvdApi + "dump/cve-euvd-mapping", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        await using var body = r.Body;
        await VulnStore.ReplaceEuvdAsync(db, VulnParsers.EuvdIds(r.Body), ct);
        return true;
    }

    internal async Task<(HttpResponseMessage Response, Stream Body)?> EuvdPageAsync(string url, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await GetAsync(url, new VulnFeedEntity(), ct, "application/json"); }
            // Zu viele Abfragen weist die EUVD mit 403 oder 429 ab. Eine Pause und weiter an derselben Stelle.
            catch (RefusedException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                if (attempt >= EuvdWaits.Length) throw;
                var wait = ex.After is { } asked && asked > EuvdWaits[attempt] ? asked : EuvdWaits[attempt];
                if (wait > TimeSpan.FromHours(1)) throw;
                logger.LogInformation("EUVD lehnt ab ({Code}), nächster Versuch in {Minutes} min", (int?)ex.StatusCode, Math.Ceiling(wait.TotalMinutes));
                Progress.Pause(time.GetUtcNow() + wait);
                await Task.Delay(wait, time, ct);
            }
        }
    }

    /// <summary>
    /// Alle Änderungen je Tag, höchstens 100 Einträge je Abfrage und mit einer Pause dazwischen: Eine Datei mit allem gibt es bei der EUVD nicht.
    /// Stand ist der letzte übernommene Tag, z. B. 2026-12-24. Abgefragt wird nur nach dem Datum, nie nach Programmen oder Geräten.
    /// </summary>
    private async Task<bool> EuvdAsync(BastionDbContext db, VulnFeedEntity feed, CancellationToken ct)
    {
        static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        if (!DateOnly.TryParseExact(feed.State, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day > today || today.DayNumber - day.DayNumber > EuvdDays) day = today.AddDays(-EuvdDays);
        var changed = false;
        var (first, days) = (day, today.DayNumber - day.DayNumber + 1);
        for (; day <= today; day = day.AddDays(1))
        {
            void Show(double part) => Progress.Step($"Änderungen vom {day:dd.MM.}", (int)((day.DayNumber - first.DayNumber + part) * 100 / days));
            Show(0);
            var items = new Dictionary<long, VulnItem>();
            for (var page = 0; ; page++)
            {
                if (await EuvdPageAsync($"{EuvdApi}search?fromUpdatedDate={Day(day)}&toUpdatedDate={Day(day.AddDays(1))}&size={EuvdPage}&page={page}", ct) is not { } r) break;
                using var _ = r.Response;
                await using var body = r.Body;
                var (total, count, found) = VulnParsers.EuvdPage(r.Body);
                // Wertet die Quelle das Datum nicht mehr aus, käme der ganze Bestand in tausenden Abfragen.
                if (total > EuvdMaxPerDay)
                {
                    // War es nur ein einzelner Tag mit einer Massenänderung, geht es beim nächsten Versuch danach weiter.
                    feed.State = Day(day < today ? day.AddDays(1) : today);
                    throw new InvalidDataException("Die Quelle antwortet mit dem ganzen Bestand statt mit den Änderungen eines Tages.");
                }
                foreach (var item in found) items[item.Cve.Id] = item;
                if (count == 0 || (page + 1) * EuvdPage >= total) break;
                Show((page + 1d) * EuvdPage / total);
                await Task.Delay(EuvdPause, time, ct);
            }
            changed |= await VulnStore.FillAsync(db, feed.Id, items.Values, ct);
            feed.State = Day(day);
            if (day < today) await Task.Delay(EuvdPause, time, ct);
        }
        return changed;
    }

    /// <summary>Abstand zwischen zwei Abfragen. Eine feste Grenze nennt die EUVD nicht.</summary>
    internal static TimeSpan EuvdPause { get; set; } = TimeSpan.FromSeconds(2);
    /// <summary>Pausen, nachdem die EUVD eine Abfrage abgelehnt hat.</summary>
    internal static TimeSpan[] EuvdWaits { get; set; } = [TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    private async Task<bool> NvdAsync(BastionDbContext db, VulnFeedEntity feed, string name, CancellationToken ct)
    {
        // „modified“ reicht acht Tage zurück. War der Server länger aus, müssen alle Jahre noch einmal geladen werden.
        if (name == "modified" && feed.FetchedUtc is { } last && time.GetUtcNow() - last > TimeSpan.FromDays(7))
            await db.VulnFeeds.Where(f => f.Key.StartsWith("nvd:")).ExecuteUpdateAsync(s => s.SetProperty(f => f.FetchedUtc, (DateTimeOffset?)null), ct);
        if (await GetAsync($"https://nvd.nist.gov/feeds/json/cve/2.0/nvdcve-2.0-{name}.json.gz", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        var id = (await FeedAsync(db, "nvd", ct)).Id;
        await using var gzip = new GZipStream(r.Body, CompressionMode.Decompress);
        await BatchesAsync(db, id, VulnParsers.Nvd(gzip), ct);
        return true;
    }

    private static async Task BatchesAsync(BastionDbContext db, short feed, IEnumerable<VulnItem> items, CancellationToken ct)
    {
        var batch = new Dictionary<long, VulnItem>();
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            batch[item.Cve.Id] = item;
            if (batch.Count < VulnStore.Batch) continue;
            await VulnStore.ReplaceAsync(db, feed, batch.Values, ct);
            batch.Clear();
        }
        await VulnStore.ReplaceAsync(db, feed, batch.Values, ct);
    }

    private async Task<bool> DebianAsync(BastionDbContext db, VulnFeedEntity feed, string release, CancellationToken ct)
    {
        if (await GetAsync("https://security-tracker.debian.org/tracker/data/json", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        await using var body = r.Body;
        await VulnStore.ReplaceAllAsync(db, feed.Id, VulnParsers.Debian(r.Body, new HashSet<string> { release }).Select(x => x.Item), ct);
        return true;
    }

    private async Task<bool> UbuntuAsync(BastionDbContext db, VulnFeedEntity feed, string release, CancellationToken ct)
    {
        if (await GetAsync($"https://security-metadata.canonical.com/oval/com.ubuntu.{release}.cve.oval.xml.bz2", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        await using var xml = new BufferedStream(new BZip2Reader(r.Body), 1 << 16);
        await VulnStore.ReplaceAllAsync(db, feed.Id, VulnParsers.Ubuntu(xml), ct);
        return true;
    }

    private static string? OsvArchive(string distro) => distro.Split(':')[0] switch { "almalinux" => "AlmaLinux", "rocky" => "Rocky Linux", "redhat" => "Red Hat", "opensuse" => "openSUSE", _ => null };

    private async Task<bool> OsvAsync(BastionDbContext db, VulnFeedEntity feed, string distro, CancellationToken ct)
    {
        if (await GetAsync($"https://storage.googleapis.com/osv-vulnerabilities/{Uri.EscapeDataString(OsvArchive(distro)!)}/all.zip", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        await using var file = r.Body;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var systems = new HashSet<string> { distro };
        IEnumerable<VulnItem> Items()
        {
            foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".json", StringComparison.Ordinal)))
            {
                using var stream = entry.Open();
                using var doc = JsonDocument.Parse(stream);
                foreach (var (_, item) in VulnParsers.Osv(doc.RootElement, systems)) yield return item;
            }
        }
        await VulnStore.ReplaceAllAsync(db, feed.Id, Items(), ct);
        return true;
    }

    private async Task<bool> AlpineAsync(BastionDbContext db, VulnFeedEntity feed, string version, CancellationToken ct)
    {
        var (items, tags) = (new List<VulnItem>(), new List<string>());
        // Die Liste besteht aus zwei Dateien. Hat sich nur eine geändert, braucht es trotzdem beide.
        foreach (var part in new[] { "main", "community" })
        {
            var one = new VulnFeedEntity { Key = feed.Key };
            if (await GetAsync($"https://secdb.alpinelinux.org/v{version}/{part}.json", one, ct) is not { } r) return false;
            using var _ = r.Response;
            await using var body = r.Body;
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            items.AddRange(VulnParsers.Alpine(doc.RootElement));
            tags.Add(one.State ?? "");
        }
        if (items.Count == 0) throw new InvalidDataException("Die Liste ist leer.");
        var state = tags.All(t => t.Length > 0) ? string.Join('|', tags) : null;
        if (state is not null && state == feed.State) return false;
        await VulnStore.ReplaceAllAsync(db, feed.Id, items, ct);
        feed.State = state is { Length: <= 300 } ? state : null;
        return true;
    }

    private async Task<bool> FreeBsdAsync(BastionDbContext db, VulnFeedEntity feed, CancellationToken ct)
    {
        if (await GetAsync("https://vuxml.freebsd.org/freebsd/vuln.xml.bz2", feed, ct) is not { } r) return false;
        using var _ = r.Response;
        await using var file = r.Body;
        await using var xml = new BZip2Reader(file);
        await VulnStore.ReplaceAllAsync(db, feed.Id, VulnParsers.VuXml(xml), ct);
        return true;
    }

    private async Task<bool> MicrosoftAsync(BastionDbContext db, VulnFeedEntity feed, string month, bool early, CancellationToken ct)
    {
        (HttpResponseMessage Response, Stream Body)? r;
        try { r = await GetAsync($"https://api.msrc.microsoft.com/cvrf/v3.0/cvrf/{month}", feed, ct, "application/json"); }
        catch (HttpRequestException ex) when (early && ex.StatusCode == HttpStatusCode.NotFound) { return false; }
        if (r is not { } found) return false;
        using var _ = found.Response;
        await using var body = found.Body;
        var id = (await FeedAsync(db, "msrc", ct)).Id;
        await BatchesAsync(db, id, VulnParsers.Microsoft(found.Body), ct);
        return true;
    }

    // ---- CVE.org: einmal alles, danach die Änderungen je Tag und Stunde ----
    private const string Releases = "https://github.com/CVEProject/cvelistV5/releases/download/";

    /// <summary>Stand ist der letzte vollständig übernommene Tag, z. B. 2026-12-22.</summary>
    private async Task<bool> CveOrgAsync(BastionDbContext db, VulnFeedEntity feed, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!DateOnly.TryParseExact(feed.State, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) || today.DayNumber - last.DayNumber > 20)
        {
            // Die Datei trägt das Datum des Tages, an dessen Beginn sie entstand, und enthält alles bis zum Vortag.
            await FullAsync(db, feed.Id, [Day(today), Day(today.AddDays(-1))], ct);
            last = today.AddDays(-1);
            feed.State = Day(last);
        }
        for (var day = last.AddDays(1); day < today; day = day.AddDays(1))
        {
            if (!await DeltaAsync(db, feed.Id, $"cve_{Day(day)}_at_end_of_day/{Day(day)}_delta_CVEs_at_end_of_day.zip", ct))
            {
                // Kurz nach Mitternacht fehlt die Datei noch. Fehlt sie länger, muss der ganze Bestand her.
                if (day == today.AddDays(-1) && now.Hour < 6) return true;
                feed.State = null;
                throw new InvalidDataException($"Die Änderungen vom {day:dd.MM.yyyy} fehlen, beim nächsten Versuch lädt Bastion den ganzen Bestand.");
            }
            feed.State = Day(day);
        }
        for (var hour = now.Hour; hour > Math.Max(0, now.Hour - 6); hour--)
            if (await DeltaAsync(db, feed.Id, $"cve_{Day(today)}_{hour:00}00Z/{Day(today)}_delta_CVEs_at_{hour:00}00Z.zip", ct)) break;
        return true;
    }

    private async Task<bool> DeltaAsync(BastionDbContext db, short feed, string path, CancellationToken ct)
    {
        using var response = await http.CreateClient(HttpClientName).GetAsync(Releases + path, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        response.EnsureSuccessStatusCode();
        await using var file = await TempAsync(await response.Content.ReadAsStreamAsync(ct), response.Content.Headers.ContentLength, ct);
        await ZipAsync(db, feed, file, ct);
        return true;
    }

    private async Task FullAsync(BastionDbContext db, short feed, string[] days, CancellationToken ct)
    {
        HttpResponseMessage? response = null;
        foreach (var day in days)
        {
            response?.Dispose();
            response = await http.CreateClient(HttpClientName).GetAsync($"{Releases}cve_{day}_0000Z/{day}_all_CVEs_at_midnight.zip.zip", HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.NotFound) break;
        }
        using var found = response!;
        found.EnsureSuccessStatusCode();
        await using var inner = await UnwrapAsync(await found.Content.ReadAsStreamAsync(ct), found.Content.Headers.ContentLength, ct);
        await ZipAsync(db, feed, inner, ct);
    }

    /// <summary>Der ganze Bestand kommt als ZIP in einer ZIP. Gibt die innere zurück, die äußere ist dann schon wieder weg.</summary>
    internal async Task<FileStream> UnwrapAsync(Stream source, long? size, CancellationToken ct)
    {
        await using var outer = await TempAsync(source, size, ct);
        using var wrapper = new ZipArchive(outer, ZipArchiveMode.Read);
        var entry = wrapper.Entries.FirstOrDefault(e => e.Name.EndsWith(".zip", StringComparison.Ordinal)) ?? throw new InvalidDataException("Die Datei hat einen unbekannten Aufbau.");
        await using var stream = entry.Open();
        return await TempAsync(stream, entry.Length, ct, "Wird entpackt");
    }

    private static async Task ZipAsync(BastionDbContext db, short feed, Stream file, CancellationToken ct)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        IEnumerable<VulnItem> Items()
        {
            foreach (var entry in zip.Entries)
            {
                if (!entry.Name.StartsWith("CVE-", StringComparison.Ordinal)) continue;
                using var stream = entry.Open();
                using var doc = JsonDocument.Parse(stream);
                if (VulnParsers.CveOrg(doc.RootElement) is { } item) yield return item;
            }
        }
        await BatchesAsync(db, feed, Items(), ct);
    }

    /// <summary>Zwischendatei, die von selbst verschwindet, auch wenn der Server mittendrin beendet wird.</summary>
    private async Task<FileStream> TempAsync(Stream source, long? size, CancellationToken ct, string? phase = null)
    {
        var file = new CountedFile(Path.Combine(Path.GetTempPath(), "bastion-vuln-" + Guid.NewGuid().ToString("N")), Progress);
        try
        {
            if (phase is null) Progress.Load(size); else Progress.Phase(phase, size);
            var buffer = new byte[1 << 17];
            for (int n; (n = await source.ReadAsync(buffer, ct)) > 0; Progress.Add(n)) await file.WriteAsync(buffer.AsMemory(0, n), ct);
            file.Position = 0;
            Progress.Read(file.Length);
            return file;
        }
        catch { await file.DisposeAsync(); throw; }
    }

    /// <summary>
    /// Zählt beim Einlesen mit, wie weit es ist. FileStream leitet in Unterklassen auch die Aufrufe mit Span und Memory hierher. Wer die ebenfalls
    /// überschreibt, zählt doppelt, und beim asynchronen Lesen rufen sich beide endlos gegenseitig auf.
    /// </summary>
    private sealed class CountedFile(string path, FeedProgress progress) : FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose | FileOptions.Asynchronous)
    {
        private int Count(int n) { progress.Add(n); return n; }
        public override int Read(byte[] buffer, int offset, int count) => Count(base.Read(buffer, offset, count));
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Count(await base.ReadAsync(buffer, offset, count, cancellationToken));
    }
}
