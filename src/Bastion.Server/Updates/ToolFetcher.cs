using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>
/// Sucht neue Versionen von PowerShell 7 (Microsoft) und ffmpeg (Builds von BtbN, von ffmpeg.org für Windows verlinkt), ab 0.80.0. Bastion lädt jede einmal selbst und prüft sie gegen die Prüfsumme
/// aus der Veröffentlichung. Erst danach wird sie Geräten angeboten, und erst nach der Freigabe, von Hand oder automatisch.
/// </summary>
public sealed partial class ToolFetcher(IServiceScopeFactory scopes, IHttpClientFactory http, ToolReleases releases, ToolUpdates updates, IOptions<BastionOptions> options, ILogger<ToolFetcher> logger) : BackgroundService
{
    /// <summary>Diese Reihe von ffmpeg. Eine neue bringt andere Bibliotheken mit und kommt deshalb mit einer neuen Version von Bastion.</summary>
    public const string FfmpegBranch = "8.1";
    private readonly SemaphoreSlim _busy = new(1, 1);

    public DateTimeOffset? LastCheckUtc { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>Eine Version beim Herausgeber.</summary>
    /// <param name="Files">Dateiname und Adresse je Plattform.</param>
    internal sealed record Candidate(string Tool, string Version, Uri Checksums, IReadOnlyDictionary<string, AgentSource.GitHubAsset> Files);

    /// <param name="Added">Neu geholt, etwa „ffmpeg 8.1.3-1018“.</param>
    /// <param name="Released">Davon schon automatisch für alle freigegeben.</param>
    /// <param name="Devices">false = Es gibt noch kein Windows-Gerät, dann holt Bastion nichts.</param>
    public sealed record Result(IReadOnlyList<string> Added, IReadOnlyList<string> Released, bool Devices);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(4), ct);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            var tick = 0;
            do
            {
                try
                {
                    if (updates.Settings.IsDue(LastCheckUtc, DateTimeOffset.UtcNow)) await CheckAsync(ct);
                    await using var scope = scopes.CreateAsyncScope();
                    await updates.TickAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), scope.ServiceProvider.GetRequiredService<AuditLog>(), tick++ % 10 == 0, ct);
                }
                catch (AgentPackageException ex) { logger.LogWarning("Zusatzprogramme: {Message}", ex.Message); }
                catch (Exception ex) when (ex is Npgsql.NpgsqlException or DbUpdateException) { logger.LogWarning(ex, "Zusatzprogramme nicht verteilt"); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Sucht nach neueren Versionen und holt sie.</summary>
    /// <exception cref="AgentPackageException">Mit einem Text für die Oberfläche.</exception>
    public async Task<Result> CheckAsync(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) throw new AgentPackageException("Die Suche läuft gerade schon.");
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            var rids = (await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows").Select(a => new { a.OsPlatform, a.Architecture, a.AgentRid }).Distinct().ToListAsync(ct))
                .Select(a => AgentPackageCatalog.RidOf(a.OsPlatform, a.Architecture, a.AgentRid)).OfType<string>().Where(ToolReleases.Rids.Contains).Distinct().ToList();
            if (rids.Count == 0) { LastError = null; return new([], [], false); }

            List<string> added = [], problems = [];
            foreach (var tool in ToolReleases.Tools)
            {
                try { if (await FetchAsync(db, audit, tool, rids, ct) is { } label) added.Add(label); }
                // Das andere Programm kommt trotzdem.
                catch (AgentPackageException ex) { problems.Add($"{ToolReleases.NameOf(tool)}: {ex.Message}"); }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException || ex is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    problems.Add($"{ToolSources.Repository(tool)} auf GitHub nicht abrufbar: {ex.Message}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogError(ex, "{Tool} nicht gespeichert", tool);
                    problems.Add($"{ToolReleases.NameOf(tool)} ließ sich nicht im Datenverzeichnis speichern. Ist genug Platz frei und das Volume /data beschreibbar?");
                }
            }
            var released = await updates.ApplyAsync(db, audit, ct);
            await CleanUpAsync(db, ct);
            LastError = problems.Count == 0 ? null : string.Join(" ", problems);
            return problems.Count > 0 && added.Count == 0 ? throw new AgentPackageException(LastError!) : new(added, released, true);
        }
        finally
        {
            LastCheckUtc = DateTimeOffset.UtcNow;
            _busy.Release();
        }
    }

    /// <returns>Name der neuen Version, null wenn es nichts zu holen gab.</returns>
    private async Task<string?> FetchAsync(BastionDbContext db, AuditLog audit, string tool, IReadOnlyList<string> rids, CancellationToken ct)
    {
        using var client = http.CreateClient(AgentSource.HttpClientName);
        var list = await client.GetFromJsonAsync<List<AgentSource.GitHubRelease>>($"{options.Value.AgentSourceApi.TrimEnd('/')}/repos/{ToolSources.Repository(tool)}/releases?per_page=40", ct) ?? [];
        if (Newest(tool, list, DateTimeOffset.UtcNow) is not { } found) return null;
        if ((updates.Settings.Skip ?? []).Contains(ToolSchedule.Key(tool, found.Version))) return null;
        if (releases.All.Any(r => r.Tool == tool && r.Id is null && ToolReleases.Order.Compare(r.Version, found.Version) >= 0)) return null;
        var row = await db.ToolReleases.FirstOrDefaultAsync(r => r.Tool == tool && r.Version == found.Version, ct);
        // Fehlt nur eine Datei, etwa für das erste Gerät mit ARM, kommt sie zur vorhandenen Version dazu.
        List<ToolFile> files = row is null ? [] : [.. ToolReleases.Files(row).Where(f => File.Exists(releases.PathOf(tool, found.Version, f.Rid)))];
        var missing = rids.Where(rid => found.Files.ContainsKey(rid) && files.All(f => f.Rid != rid)).ToList();
        if (missing.Count == 0) return null;

        var sums = ParseSums(await ReadTextAsync(client, found.Checksums, ct));
        foreach (var rid in missing)
        {
            var asset = found.Files[rid];
            if (!ToolSources.IsOfficial(tool, asset.Url.AbsoluteUri)) throw new AgentPackageException($"Die Adresse {asset.Url.Host} gehört nicht zum Herausgeber.");
            if (!sums.TryGetValue(asset.Name, out var sha)) throw new AgentPackageException($"Für {asset.Name} fehlt die Prüfsumme in der Veröffentlichung.");
            logger.LogInformation("Hole {File} von {Repository}", asset.Name, ToolSources.Repository(tool));
            files.Add(await DownloadAsync(client, tool, found.Version, rid, asset.Url, sha, ct));
        }
        var added = row is null;
        if (row is null) db.ToolReleases.Add(row = new() { Id = Guid.CreateVersion7(), Tool = tool, Version = found.Version, AddedUtc = DateTimeOffset.UtcNow });
        row.FilesJson = JsonSerializer.Serialize(files.OrderByDescending(f => f.Rid == ToolReleases.Rids[0]));
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        if (!added) return null;
        await audit.WriteAsAsync(null, "Bastion", "tools.fetch", ToolUpdates.LabelOf(row), $"{ToolSources.Repository(tool)}, SHA-256 {string.Join(", ", files.Select(f => f.Source!.Sha256))}", ct);
        return ToolUpdates.LabelOf(row);
    }

    private async Task<ToolFile> DownloadAsync(HttpClient client, string tool, string version, string rid, Uri url, string sha, CancellationToken ct)
    {
        Directory.CreateDirectory(releases.Directory);
        var work = Path.Combine(releases.Directory, $".laden-{Guid.NewGuid():N}");
        var target = releases.PathOf(tool, version, rid);
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using (var body = await response.Content.ReadAsStreamAsync(ct)) await AgentPackageUpload.ReceiveAsync(body, work, sha, ct);
            var source = new AgentToolSource(url.AbsoluteUri, sha, new FileInfo(work).Length);
            var package = tool == ToolSources.Ffmpeg ? work + ".zip" : work;
            // Die Kopie für den Webservice braucht nur, was der Agent benutzt. Ältere Agents erwarten ffmpeg.exe außerdem oben im Paket.
            if (package != work) Repack(tool, work, package);
            using (var zip = ZipFile.OpenRead(package))
                if (zip.GetEntry(ToolSources.Program(tool)!) is null) throw new AgentPackageException($"In {url.Segments[^1]} fehlt {ToolSources.Program(tool)}.");
            string hash;
            await using (var stream = File.OpenRead(package)) hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
            File.Move(package, target, overwrite: true);
            return new(rid, hash, new FileInfo(target).Length, source);
        }
        finally
        {
            foreach (var file in new[] { work, work + ".zip" })
                try { File.Delete(file); } catch (IOException ex) { logger.LogWarning("Zwischendatei {Path} nicht gelöscht: {Message}", file, ex.Message); }
        }
    }

    internal static void Repack(string tool, string from, string to)
    {
        using var source = ZipFile.OpenRead(from);
        using var target = ZipFile.Open(to, ZipArchiveMode.Create);
        foreach (var entry in source.Entries)
        {
            if (ToolSources.Keep(tool, entry.FullName) is not { Length: > 0 } name) continue;
            var copy = target.CreateEntry(name, CompressionLevel.Optimal);
            copy.LastWriteTime = entry.LastWriteTime;
            using var a = entry.Open();
            using var b = copy.Open();
            a.CopyTo(b);
        }
    }

    [GeneratedRegex(@"^v(7\.\d{1,3}\.\d{1,4})\z")] private static partial Regex PowerShellTag();
    [GeneratedRegex(@"^autobuild-(\d{4})-(\d{2})-\d{2}-\d{2}-\d{2}\z")] private static partial Regex FfmpegTag();
    [GeneratedRegex(@"^ffmpeg-n(\d+\.\d+(?:\.\d+)?(?:-\d+)?)(?:-g[0-9a-f]+)?-(win64|winarm64)-lgpl-shared-(\d+\.\d+)\.zip\z")] private static partial Regex FfmpegFile();

    /// <summary>
    /// Neueste Version beim Herausgeber. Von PowerShell die höchste fertige 7er, keine Vorabversion. Von ffmpeg der letzte Build des letzten abgeschlossenen Monats, in der Fassung ohne GPL-Teile:
    /// Nur diese Builds bleiben bei BtbN zwei Jahre liegen, die täglichen verschwinden nach zwei Wochen.
    /// </summary>
    internal static Candidate? Newest(string tool, IEnumerable<AgentSource.GitHubRelease> list, DateTimeOffset now)
    {
        var published = list.Where(r => !r.Draft && !r.Prerelease && r.Assets is not null);
        if (tool == ToolSources.PowerShell)
        {
            foreach (var (release, version) in published.Select(r => (r, Match: PowerShellTag().Match(r.TagName))).Where(x => x.Match.Success).Select(x => (x.r, x.Match.Groups[1].Value)).OrderByDescending(x => x.Value, ToolReleases.Order))
            {
                var files = ToolReleases.Rids.Select(rid => (rid, Asset: release.Assets.FirstOrDefault(a => a.Name == $"PowerShell-{version}-{rid}.zip"))).Where(x => x.Asset is not null).ToDictionary(x => x.rid, x => x.Asset!);
                if (files.Count > 0 && release.Assets.FirstOrDefault(a => a.Name == "hashes.sha256") is { } sums) return new(tool, version, sums.Url, files);
            }
            return null;
        }
        var month = now.UtcDateTime.Year * 12 + now.UtcDateTime.Month;
        foreach (var release in published.Where(r => FfmpegTag().Match(r.TagName) is { Success: true } m && int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) * 12 + int.Parse(m.Groups[2].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) < month)
                     .OrderByDescending(r => r.TagName, StringComparer.Ordinal))
        {
            var files = release.Assets.Select(a => (Asset: a, Match: FfmpegFile().Match(a.Name))).Where(x => x.Match.Success && x.Match.Groups[3].Value == FfmpegBranch).ToList();
            if (files.Count == 0 || release.Assets.FirstOrDefault(a => a.Name == "checksums.sha256") is not { } sums) continue;
            var version = files[0].Match.Groups[1].Value;
            return !ToolReleases.IsVersion(version) ? null : new(tool, version, sums.Url,
                files.Where(x => x.Match.Groups[1].Value == version).DistinctBy(x => x.Match.Groups[2].Value).ToDictionary(x => x.Match.Groups[2].Value == "win64" ? "win-x64" : "win-arm64", x => x.Asset));
        }
        return null;
    }

    /// <summary>„&lt;SHA-256&gt; *Datei“, eine Zeile je Datei.</summary>
    internal static IReadOnlyDictionary<string, string> ParseSums(string text)
        => text.Split('\n').Select(l => l.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length == 2 && AgentPackageUpload.NormalizeHash(p[0]) is not null)
            .GroupBy(p => p[1].TrimStart(' ', '*')).ToDictionary(g => g.Key, g => AgentPackageUpload.NormalizeHash(g.First()[0])!);

    private static async Task<string> ReadTextAsync(HttpClient client, Uri url, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[256 * 1024];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        if (read == buffer.Length) throw new AgentPackageException("Die Liste der Prüfsummen ist zu groß.");
        // Microsoft schreibt sie in UTF-16.
        using var reader = new StreamReader(new MemoryStream(buffer, 0, read), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct);
    }

    /// <summary>
    /// Ein Satz belegt je Plattform rund 160 MB. Es bleiben alle Versionen ab der, die auch die Gruppe mit der längsten Wartezeit schon bekommt, und eine davor, falls diese zurückgezogen wird.
    /// Was älter ist als die Fassung im Image, braucht niemand mehr.
    /// </summary>
    private async Task CleanUpAsync(BastionDbContext db, CancellationToken ct)
    {
        var old = Superfluous(await db.ToolReleases.ToListAsync(ct), releases.All, updates.Settings.Order.MaxDays, DateTimeOffset.UtcNow);
        if (old.Count > 0)
        {
            db.ToolReleases.RemoveRange(old);
            await db.SaveChangesAsync(ct);
            await releases.ReloadAsync(db, ct);
        }
        var known = (await db.ToolReleases.AsNoTracking().ToListAsync(ct)).SelectMany(r => ToolReleases.Files(r).Select(f => releases.PathOf(r.Tool, r.Version, f.Rid))).ToHashSet();
        if (!Directory.Exists(releases.Directory)) return;
        foreach (var file in Directory.GetFiles(releases.Directory).Where(f => !known.Contains(f)))
            try { File.Delete(file); } catch (IOException ex) { logger.LogWarning("{Path} nicht gelöscht: {Message}", file, ex.Message); }
    }

    internal static IReadOnlyList<ToolReleaseEntity> Superfluous(IEnumerable<ToolReleaseEntity> stored, IReadOnlyList<ToolRelease> all, int maxDays, DateTimeOffset now)
        => [.. stored.GroupBy(r => r.Tool).SelectMany(g => g.Where(r => all.Any(i => i.Id is null && i.Tool == r.Tool && ToolReleases.Order.Compare(i.Version, r.Version) >= 0))
            .Union(g.OrderByDescending(r => r.Version, ToolReleases.Order).SkipWhile(r => r.ReleasedUtc is not { } since || since.AddDays(maxDays) > now).Skip(2)))];

    public async Task DeleteAsync(BastionDbContext db, ToolReleaseEntity release, CancellationToken ct)
    {
        db.ToolReleases.Remove(release);
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        foreach (var file in ToolReleases.Files(release).Select(f => releases.PathOf(release.Tool, release.Version, f.Rid)))
            try { File.Delete(file); } catch (IOException ex) { logger.LogWarning("{Path} nicht gelöscht: {Message}", file, ex.Message); }
    }
}
