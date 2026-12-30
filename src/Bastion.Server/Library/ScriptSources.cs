using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Library;

/// <summary>Problem mit einer Quelle, schon als Satz für die Oberfläche.</summary>
public sealed class ScriptSourceException(string message) : Exception(message);

/// <summary>Adresse auf GitHub, zerlegt.</summary>
public sealed partial record SourceAddress(string Kind, string Repository, string Branch = "", string Path = "")
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}\z")] private static partial Regex RepoPattern();
    [GeneratedRegex(@"^[0-9a-fA-F]{20,40}\z")] private static partial Regex GistPattern();
    public static bool IsRepository(string text) => RepoPattern().IsMatch(text) && !text.EndsWith("/.", StringComparison.Ordinal) && !text.EndsWith("/..", StringComparison.Ordinal);

    /// <summary>Versteht Repository, Ordner, einzelne Datei und Gist, so wie sie in der Adresszeile stehen, auch kurz als „besitzer/repo“.</summary>
    public static SourceAddress? Parse(string? text)
    {
        text = (text ?? "").Trim();
        if (IsRepository(text)) return new(ScriptSourceEntity.Repo, text);
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length > 0) return null;
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        if (parts.Any(p => p is "." or ".." || p.Contains('/') || p.Any(char.IsControl))) return null;
        switch (url.Host.ToLowerInvariant())
        {
            case "gist.github.com" or "gist.githubusercontent.com": return parts.Find(p => GistPattern().IsMatch(p)) is { } id ? new(ScriptSourceEntity.Gist, id.ToLowerInvariant()) : null;
            case "raw.githubusercontent.com" when parts.Count >= 4:
                // Neuere Adressen heißen …/refs/heads/main/…
                var at = parts.Count >= 6 && parts[2] == "refs" ? 4 : 2;
                return Checked(new(ScriptSourceEntity.File, $"{parts[0]}/{parts[1]}", parts[at], string.Join('/', parts.Skip(at + 1))));
            case "github.com" or "www.github.com" when parts.Count >= 2:
                var repo = $"{parts[0]}/{(parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1])}";
                if (parts.Count >= 5 && parts[2] is "blob" or "raw") return Checked(new(ScriptSourceEntity.File, repo, parts[3], string.Join('/', parts.Skip(4))));
                return Checked(parts.Count >= 4 && parts[2] == "tree" ? new(ScriptSourceEntity.Repo, repo, parts[3], string.Join('/', parts.Skip(4))) : new(ScriptSourceEntity.Repo, repo));
            default: return null;
        }
        static SourceAddress? Checked(SourceAddress a) => IsRepository(a.Repository) ? a : null;
    }

    /// <summary>Seite auf GitHub zum Ansehen.</summary>
    public static string Link(ScriptSourceEntity s, string? path = null)
    {
        if (s.Kind == ScriptSourceEntity.Gist) return $"https://gist.github.com/{s.Repository}";
        var at = path ?? s.Path;
        var root = $"https://github.com/{s.Repository}";
        if (at.Length == 0) return root;
        return $"{root}/{(path is null && s.Kind != ScriptSourceEntity.File ? "tree" : "blob")}/{Uri.EscapeDataString(s.Commit.Length > 0 && path is not null ? s.Commit : s.Branch.Length > 0 ? s.Branch : "HEAD")}/{string.Join('/', at.Split('/').Select(Uri.EscapeDataString))}";
    }
}

/// <summary>
/// Holt Skripte von GitHub: aus Repositorys, einzelnen Dateien und Gists (ab 0.111.0). Bastion speichert jede Fassung selbst, Geräte laden nie etwas von dort.
/// Ein Lese-Token geht nur an die Schnittstelle von GitHub, nie an das Ziel einer Weiterleitung.
/// </summary>
public sealed class ScriptSources(BastionDbContext db, IHttpClientFactory http, IDataProtectionProvider dataProtection, IOptions<BastionOptions> options, ScriptLibrary library, AuditLog audit, DemoMode demo, TimeProvider time, ILogger<ScriptSources> logger)
{
    public const string HttpClientName = "script-source";
    public const int Max = 30, MaxFiles = 5000, MaxImport = 300, MaxBytes = 1_000_000;
    private const string IndexFile = "index.json";
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Busy = new();
    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.ScriptSource.Token.v1");

    private string Api => options.Value.AgentSourceApi.TrimEnd('/');
    private string Raw => options.Value.ScriptSourceRaw.TrimEnd('/');
    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
    private static AuditTarget Target(ScriptSourceEntity s) => new("scriptsource", s.Name) { Id = s.Id };

    // ---- Verwalten ----
    /// <param name="token">Neuer Lese-Token, leer = den vorhandenen behalten.</param>
    public async Task<(ScriptSourceEntity? Source, string? Problem)> SaveAsync(Guid? id, string? name, string? address, string? branch, string? folder, string? token, bool removeToken, bool daily, CancellationToken ct)
    {
        var row = id is null ? null : await db.ScriptSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (id is not null && row is null) return (null, "Diese Quelle gibt es nicht mehr.");
        if (SourceAddress.Parse(address) is not { } at) return (null, "Das ist keine Adresse, die Bastion versteht. Es gehen ein Repository, ein Ordner darin, eine einzelne Datei und ein Gist auf github.com.");
        branch = (branch ?? "").Trim();
        folder = (folder ?? "").Replace('\\', '/').Trim().Trim('/');
        if (branch.Length > 200 || branch.Any(c => char.IsControl(c) || c is ' ' or '?' or '#' or '\\' or '~' or '^' or ':') || branch.Contains("..", StringComparison.Ordinal)) return (null, "Der Name des Branches ist ungültig.");
        if (folder.Length > 300 || folder.Split('/').Any(p => p is "." or "..") || folder.Any(char.IsControl)) return (null, "Der Ordner ist ungültig.");
        if (at.Kind != ScriptSourceEntity.Gist && branch.Length > 0) at = at with { Branch = branch };
        if (at.Kind == ScriptSourceEntity.Repo && folder.Length > 0) at = at with { Path = folder };
        token = token?.Trim();
        if (!string.IsNullOrEmpty(token) && !ExtensionSource.IsToken(token)) return (null, "Das sieht nicht nach einem Token von GitHub aus. Er beginnt meist mit „github_pat_“ oder „ghp_“.");
        if (await db.ScriptSources.AnyAsync(s => s.Id != id && s.Kind == at.Kind && s.Repository.ToLower() == at.Repository.ToLower() && s.Branch == at.Branch && s.Path == at.Path, ct)) return (null, "Diese Quelle gibt es schon.");
        if (row is null && await db.ScriptSources.CountAsync(ct) >= Max) return (null, $"Mehr als {Max} Quellen gehen nicht. Entferne zuerst eine.");
        var text = Clip(new string((CleanText.Of(name ?? "") ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim(), 100);
        if (text.Length == 0) text = at.Kind switch { ScriptSourceEntity.Gist => "Gist " + at.Repository[..7], ScriptSourceEntity.File => at.Path.Split('/')[^1], _ => at.Repository + (at.Path.Length > 0 ? "/" + at.Path : "") };
        var fresh = row is null;
        if (row is null) db.ScriptSources.Add(row = new() { Id = Guid.CreateVersion7(), CreatedUtc = time.GetUtcNow(), CreatedBy = Clip(audit.Actor, 64) });
        // Ein Token gehört zu seinem Repository, deshalb geht er bei einer anderen Adresse nicht mit.
        var same = row.Repository.Equals(at.Repository, StringComparison.OrdinalIgnoreCase);
        if (!same || row.Branch != at.Branch || row.Path != at.Path) (row.FilesJson, row.Commit, row.CheckedUtc, row.CommitUtc) = ("[]", "", null, null);
        row.Token = !string.IsNullOrEmpty(token) ? _protector.Protect(token) : removeToken || !same ? null : row.Token;
        (row.Kind, row.Repository, row.Branch, row.Path, row.Name, row.Daily) = (at.Kind, at.Repository, at.Branch, at.Path, text, daily);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(fresh ? "scriptsource.create" : "scriptsource.update", Target(row), row.Kind == ScriptSourceEntity.Gist ? "Gist" : row.Repository, ct);
        return (row, null);
    }

    /// <summary>Schon importierte Skripte bleiben.</summary>
    public async Task<string?> RemoveAsync(Guid id, CancellationToken ct)
    {
        if (await db.ScriptSources.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } row) return "Diese Quelle gibt es nicht mehr.";
        db.ScriptSources.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("scriptsource.delete", Target(row), ct: ct);
        return null;
    }

    // ---- Nachsehen ----
    /// <summary>Liest, welche Skripte es in der Quelle gibt, und holt neue Fassungen der schon importierten. Freigeben muss sie danach jemand.</summary>
    /// <returns>So viele neue Fassungen.</returns>
    /// <exception cref="ScriptSourceException">Mit einem Text für die Oberfläche.</exception>
    public async Task<int> CheckAsync(Guid id, CancellationToken ct)
    {
        var gate = Busy.GetOrAdd(id, _ => new(1, 1));
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(30), ct)) throw new ScriptSourceException("Bastion sieht dort gerade schon nach.");
        try
        {
            var source = await db.ScriptSources.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new ScriptSourceException("Diese Quelle gibt es nicht mehr.");
            if (demo.Enabled) { source.CheckedUtc = time.GetUtcNow(); await db.SaveChangesAsync(ct); return 0; }
            string? error = null;
            var newer = 0;
            try
            {
                var before = SourceFile.Parse(source.FilesJson).ToDictionary(f => f.Path, f => f.Hash, StringComparer.Ordinal);
                var (files, commit, at, license, contents) = await ListAsync(source, ct);
                (source.Commit, source.CommitUtc, source.License) = (commit, at, Clip(license, 100));
                var mine = await db.Scripts.AsNoTracking().Where(s => s.SourceId == id).Select(s => s.Path).ToListAsync(ct);
                foreach (var file in files.Where(f => mine.Contains(f.Path) && before.GetValueOrDefault(f.Path) != f.Hash))
                {
                    var (_, _, changed, _) = await ImportAsync(source, file, contents.GetValueOrDefault(file.Path), null, null, null, ct);
                    if (changed) newer++;
                }
                source.FilesJson = SourceFile.Write(files);
            }
            catch (ScriptSourceException ex) { error = ex.Message; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException or KeyNotFoundException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Quelle {Source} nicht gelesen", source.Name);
                error = "GitHub ist gerade nicht erreichbar oder hat unverständlich geantwortet. Bastion versucht es später wieder.";
            }
            // Dann kommt beim nächsten Mal alles, was diesmal fehlte.
            if (error is not null) source.Commit = "";
            (source.CheckedUtc, source.Error) = (time.GetUtcNow(), error);
            await db.SaveChangesAsync(ct);
            return error is null ? newer : throw new ScriptSourceException(error);
        }
        finally { gate.Release(); }
    }

    private sealed record Listing(List<SourceFile> Files, string Commit, DateTimeOffset? At, string License, Dictionary<string, byte[]> Contents);

    private async Task<Listing> ListAsync(ScriptSourceEntity s, CancellationToken ct)
    {
        var token = TokenOf(s);
        if (s.Kind == ScriptSourceEntity.Gist)
        {
            var gist = await JsonAsync(s, $"/gists/{s.Repository}", token, ct);
            var (list, contents) = (new List<SourceFile>(), new Dictionary<string, byte[]>());
            foreach (var f in gist.GetProperty("files").EnumerateObject())
            {
                var (name, size) = (Text(f.Value, "filename"), f.Value.GetProperty("size").GetInt64());
                if (!IsScript(name, alone: true) || size > MaxBytes || f.Value.TryGetProperty("truncated", out var cut) && cut.ValueKind == JsonValueKind.True) continue;
                var bytes = System.Text.Encoding.UTF8.GetBytes(Text(f.Value, "content"));
                contents[name] = bytes;
                list.Add(new(name, BlobHash(bytes), size));
            }
            var last = gist.TryGetProperty("history", out var history) && history.ValueKind == JsonValueKind.Array && history.GetArrayLength() > 0 ? history[0] : default;
            return new(list, last.ValueKind == JsonValueKind.Object ? Text(last, "version") : "", Date(gist, "updated_at"), "", contents);
        }
        var repo = await JsonAsync(s, $"/repos/{s.Repository}", token, ct);
        var license = repo.TryGetProperty("license", out var l) && l.ValueKind == JsonValueKind.Object ? Text(l, "spdx_id") : "";
        if (license == "NOASSERTION") license = Text(l, "name");
        var branch = s.Branch.Length > 0 ? s.Branch : Text(repo, "default_branch");
        var commit = await JsonAsync(s, $"/repos/{s.Repository}/commits/{Uri.EscapeDataString(branch)}", token, ct, $"Den Branch „{branch}“ gibt es in {s.Repository} nicht.");
        var (sha, at) = (Text(commit, "sha"), Date(commit.GetProperty("commit").GetProperty("committer"), "date"));
        if (s.Commit == sha && SourceFile.Parse(s.FilesJson) is { Count: > 0 } known) return new([.. known], sha, at, license, []);

        var tree = await JsonAsync(s, $"/repos/{s.Repository}/git/trees/{sha}?recursive=1", token, ct);
        List<SourceFile> files = [];
        foreach (var e in tree.GetProperty("tree").EnumerateArray())
        {
            if (Text(e, "type") != "blob" || files.Count >= MaxFiles) continue;
            var (path, size) = (Text(e, "path"), e.TryGetProperty("size", out var n) ? n.GetInt64() : 0);
            var wanted = s.Kind == ScriptSourceEntity.File ? path == s.Path : IsScript(path, alone: false) && (s.Path.Length == 0 || path.StartsWith(s.Path + "/", StringComparison.Ordinal));
            if (wanted && size is > 0 and <= MaxBytes && path.Length <= 400) files.Add(new(path, Text(e, "sha"), size));
        }
        if (files.Count == 0)
            throw new ScriptSourceException(s.Kind == ScriptSourceEntity.File ? $"Die Datei „{s.Path}“ gibt es dort nicht." : s.Path.Length > 0 ? $"Im Ordner „{s.Path}“ liegt kein Skript." : "In diesem Repository liegt kein Skript. Bastion sucht nach .ps1, .sh, .bash, .cmd und .bat.");
        return new(files, sha, at, license, []);
    }

    private static bool IsScript(string path, bool alone)
        => ScriptReader.Extensions.ContainsKey(Path.GetExtension(path)) || alone && Path.GetExtension(path) is "" or ".txt";

    // ---- Holen ----
    /// <summary>Skript aus einer Quelle ansehen, ohne es aufzunehmen.</summary>
    public async Task<(ReadScript Script, string Text, SourceFile File, ScriptSourceEntity Source)> ReadAsync(Guid source, string path, CancellationToken ct)
    {
        var s = await db.ScriptSources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == source, ct) ?? throw new ScriptSourceException("Diese Quelle gibt es nicht mehr.");
        var file = SourceFile.Parse(s.FilesJson).FirstOrDefault(f => f.Path == path) ?? throw new ScriptSourceException("Dieses Skript gibt es in der Quelle nicht mehr. Lade die Liste neu.");
        var text = Decode(await GuardedAsync(s, file, ct));
        return (Describe(file, text), text, file, s);
    }

    private static string Decode(byte[] data) => ScriptReader.Decode(data) ?? throw new ScriptSourceException("Das ist keine Textdatei.");

    private static ReadScript Describe(SourceFile file, string text) => ScriptReader.Read(file.Path.Split('/')[^1], text);

    private async Task<byte[]> GuardedAsync(ScriptSourceEntity s, SourceFile file, CancellationToken ct)
    {
        try
        {
            if (demo.Enabled) return DemoScripts.File(file.Path) ?? throw new ScriptSourceException(DemoMode.Refused);
            if (s.Kind != ScriptSourceEntity.Gist) return await FileAsync(s, s.Commit, file.Path, ct);
            return (await ListAsync(s, ct)).Contents.GetValueOrDefault(file.Path) ?? throw new ScriptSourceException("Dieses Skript gibt es in der Quelle nicht mehr. Lade die Liste neu.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested) { throw new ScriptSourceException("GitHub ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal."); }
    }

    private async Task<(ScriptEntity? Script, bool Fresh, bool Changed, string? Problem)> ImportAsync(ScriptSourceEntity s, SourceFile file, byte[]? data, Guid? category, bool? checks, bool? jobs, CancellationToken ct, bool reload = true, bool? workflows = null)
    {
        var text = Decode(data ?? await FileAsync(s, s.Commit, file.Path, ct));
        var read = Describe(file, text);
        var from = new ImportOrigin(s.Id, "repo", s.Kind == ScriptSourceEntity.Gist ? "Gist " + s.Repository : s.Repository, file.Path,
            s.License.Length > 0 ? s.License : read.Meta?.License ?? "", read.Author.Length > 0 ? read.Author : s.Kind == ScriptSourceEntity.Gist ? "" : s.Repository.Split('/')[0], s.Commit, s.CommitUtc);
        return await library.ImportAsync(read, text, from, category, checks, jobs, ct, reload, workflows);
    }

    /// <summary>Nimmt ausgewählte Skripte in die Bibliothek auf, ungeprüft und gesperrt.</summary>
    public async Task<(int Fresh, int Known, List<string> Problems, Guid? Last)> ImportAsync(Guid source, IReadOnlyCollection<string> paths, Guid? category, bool? checks, bool? jobs, CancellationToken ct, bool? workflows = null)
    {
        if (paths.Count > MaxImport) throw new ScriptSourceException($"Auf einmal gehen höchstens {MaxImport} Skripte.");
        var s = await db.ScriptSources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == source, ct) ?? throw new ScriptSourceException("Diese Quelle gibt es nicht mehr.");
        if (category is { } c && !await db.ScriptCategories.AnyAsync(x => x.Id == c, ct)) throw new ScriptSourceException("Die Kategorie gibt es nicht mehr.");
        var files = SourceFile.Parse(s.FilesJson).Where(f => paths.Contains(f.Path)).ToList();
        if (files.Count == 0) throw new ScriptSourceException("Diese Skripte gibt es in der Quelle nicht mehr. Lade die Liste neu.");
        ConcurrentDictionary<string, byte[]> data = new();
        ConcurrentBag<string> problems = [];
        if (s.Kind == ScriptSourceEntity.Gist) foreach (var (path, bytes) in (await ListAsync(s, ct)).Contents) data[path] = bytes;
        else await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (f, token) =>
        {
            try { data[f.Path] = await GuardedAsync(s, f, token); }
            catch (ScriptSourceException ex) { problems.Add($"{f.Path}: {ex.Message}"); }
        });
        var (fresh, known) = (0, 0);
        Guid? last = null;
        try
        {
            foreach (var f in files.Where(f => data.ContainsKey(f.Path)))
            {
                try
                {
                    var (script, added, changed, problem) = await ImportAsync(s, f, data[f.Path], category, checks, jobs, ct, reload: false, workflows);
                    if (problem is not null) problems.Add($"{f.Path}: {problem}");
                    else { if (added || changed) fresh++; else known++; last = script?.Id; }
                }
                catch (ScriptSourceException ex) { problems.Add($"{f.Path}: {ex.Message}"); }
            }
        }
        finally { await library.ReloadAsync(CancellationToken.None); }
        return (fresh, known, [.. problems.Order(StringComparer.Ordinal)], last);
    }

    // ---- GitHub ----
    private string? TokenOf(ScriptSourceEntity s)
    {
        if (s.Token is null) return null;
        try { return _protector.Unprotect(s.Token); }
        catch (CryptographicException) { throw new ScriptSourceException("Der gespeicherte Token ist nicht mehr lesbar. Bitte neu eintragen."); }
    }

    /// <summary>Ohne Token über die Adresse für Rohdateien: Sie zählt nicht zu den 60 Abfragen, die GitHub je Stunde erlaubt.</summary>
    private async Task<byte[]> FileAsync(ScriptSourceEntity s, string commit, string path, CancellationToken ct)
    {
        var token = TokenOf(s);
        var place = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        using var response = await SendAsync(token is null ? $"{Raw}/{s.Repository}/{commit}/{place}" : $"{Api}/repos/{s.Repository}/contents/{place}?ref={commit}", token, "application/vnd.github.raw+json", ct);
        Judge(s, response, token, $"„{path}“ gibt es in {s.Repository} nicht.");
        var data = await response.Content.ReadAsByteArrayAsync(ct);
        return data.Length > MaxBytes && path != IndexFile ? throw new ScriptSourceException($"„{path}“ ist zu groß für ein Skript.") : data;
    }

    private async Task<JsonElement> JsonAsync(ScriptSourceEntity s, string path, string? token, CancellationToken ct, string? missing = null)
    {
        using var response = await SendAsync(Api + path, token, "application/vnd.github+json", ct);
        Judge(s, response, token, missing);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return doc.RootElement.Clone();
    }

    private static void Judge(ScriptSourceEntity s, HttpResponseMessage response, string? token, string? missing)
    {
        if (response.IsSuccessStatusCode) return;
        var name = s.Kind == ScriptSourceEntity.Gist ? "Der Gist" : s.Repository;
        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new ScriptSourceException("GitHub lehnt den Token ab. Er ist falsch, abgelaufen oder zurückgezogen."),
            HttpStatusCode.TooManyRequests => Limited(),
            HttpStatusCode.Forbidden when response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.Contains("0") => Limited(),
            HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict => new ScriptSourceException(missing ?? (token is null ? $"{name} wurde auf GitHub nicht gefunden. Ist es privat, braucht Bastion einen Lese-Token." : $"{name} wurde auf GitHub nicht gefunden, oder der Token darf es nicht lesen.")),
            >= HttpStatusCode.Ambiguous and < HttpStatusCode.BadRequest => new ScriptSourceException($"{name} hat auf GitHub eine neue Adresse. Bitte die neue eintragen."),
            _ => new ScriptSourceException("GitHub ist gerade nicht erreichbar. Versuche es in ein paar Minuten noch einmal."),
        };
        static ScriptSourceException Limited() => new("GitHub nimmt gerade keine weiteren Abfragen an. Mit einem Lese-Token sind deutlich mehr möglich, sonst geht es spätestens in einer Stunde weiter.");
    }

    private async Task<HttpResponseMessage> SendAsync(string url, string? token, string accept, CancellationToken ct)
    {
        using var client = http.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, ct);
    }

    private static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static DateTimeOffset? Date(JsonElement e, string name) => DateTimeOffset.TryParse(Text(e, name), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at.ToUniversalTime() : null;
    /// <summary>So rechnet Git die Kennung einer Datei aus.</summary>
#pragma warning disable CA5350 // Vorgabe von Git, hier geht es nicht um Sicherheit.
    internal static string BlobHash(byte[] data) => Convert.ToHexStringLower(SHA1.HashData([.. System.Text.Encoding.ASCII.GetBytes($"blob {data.Length}\0"), .. data]));
#pragma warning restore CA5350

    public static void Register(IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, client =>
            {
                AgentSource.Configure(client);
                client.Timeout = TimeSpan.FromSeconds(60);
                client.MaxResponseContentBufferSize = 40_000_000;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["Authorization"]);
        services.AddScoped<ScriptSources>();
        services.AddHostedService<ScriptSourceWatch>();
    }
}

/// <summary>Sieht einmal am Tag in jeder Quelle nach.</summary>
public sealed class ScriptSourceWatch(IServiceScopeFactory scopes, TimeProvider time, ILogger<ScriptSourceWatch> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(4), time, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), time);
            do await RunAsync(stoppingToken); while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    internal async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var limit = time.GetUtcNow().AddDays(-1);
            List<Guid> due;
            await using (var scope = scopes.CreateAsyncScope())
                due = await scope.ServiceProvider.GetRequiredService<BastionDbContext>().ScriptSources.Where(s => s.Daily && (s.CheckedUtc == null || s.CheckedUtc < limit)).Select(s => s.Id).ToListAsync(ct);
            foreach (var id in due)
            {
                await using var scope = scopes.CreateAsyncScope();
                try { await scope.ServiceProvider.GetRequiredService<ScriptSources>().CheckAsync(id, ct); }
                catch (ScriptSourceException ex) { logger.LogInformation("Quelle für Skripte: {Message}", ex.Message); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Quellen für Skripte nicht abgefragt"); }
    }
}
