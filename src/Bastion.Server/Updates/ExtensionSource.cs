using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Extensions;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Neueste Erweiterung in einem hinterlegten Repository, schon geholt und geprüft.</summary>
/// <param name="Asset">Nummer der Datei auf GitHub. Solange sie gleich bleibt, lädt Bastion nichts erneut.</param>
public sealed record FoundExtension(long Asset, string Id, string Name, string Version);

/// <param name="Token">Verschlüsselter Zugriffstoken für ein privates Repository.</param>
public sealed record ExtensionSourceSettings(string Repository, string? Token, int IntervalHours, DateTimeOffset? LastCheckUtc = null, string? LastError = null, FoundExtension? Found = null)
{
    /// <summary>Kennung aus der Adresse, für Einstellung, Datei und Formulare.</summary>
    [JsonIgnore] public string Id => IdOf(Repository);
    [JsonIgnore] public bool HasToken => Token is not null;
    public static string IdOf(string repository) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(repository.ToLowerInvariant())))[..16];
    public bool IsDue(DateTimeOffset now) => LastCheckUtc is null || now - LastCheckUtc >= TimeSpan.FromHours(Math.Max(1, IntervalHours));
}

/// <summary>
/// Sucht in den Releases der hinterlegten GitHub-Repositorys nach neuen Fassungen von Erweiterungen (ab 0.68.5, mehrere ab 0.68.6). Eingespielt
/// wird nur per Klick und nur mit gültiger Signatur. Jedes Repository hat seinen eigenen Token. Der Token geht ausschließlich an die Schnittstelle von GitHub, nicht an das Ziel einer Weiterleitung.
/// </summary>
public sealed class ExtensionSource(IServiceScopeFactory scopes, IHttpClientFactory http, ExtensionCatalog extensions, IDataProtectionProvider dataProtection,
    IOptions<BastionOptions> options, ILogger<ExtensionSource> logger) : BackgroundService
{
    public const string HttpClientName = "extension-source";
    public const string FileSuffix = ".bastion-addon";
    public const int Max = 10;
    /// <summary>Bis 0.68.5 gab es nur ein Repository unter diesem Namen. Seitdem folgt die Kennung, je Repository eine Einstellung.</summary>
    internal const string OldKey = "extensions.source", KeyPrefix = OldKey + ".";

    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.ExtensionSource.Token.v1");
    private readonly SemaphoreSlim _busy = new(1, 1);
    private volatile IReadOnlyList<ExtensionSourceSettings> _all = [];

    /// <summary>Hinterlegte Repositorys, nach Adresse sortiert.</summary>
    public IReadOnlyList<ExtensionSourceSettings> All => _all;
    public ExtensionSourceSettings? Find(string? id) => _all.FirstOrDefault(s => s.Id == id);
    private string FileOf(string id) => Path.Combine(extensions.Folder, $"github-{id}.neu");

    /// <summary>Fassung aus diesem Repository, die sich einspielen lässt: noch nicht vorhanden oder neuer als die vorhandene.</summary>
    public FoundExtension? Offer(ExtensionSourceSettings source) => source.Found is { } found && File.Exists(FileOf(source.Id))
        && (extensions.All.FirstOrDefault(e => e.State.Id == found.Id) is not { } installed || UpdateSignature.CompareVersions(found.Version, installed.State.Version) > 0) ? found : null;

    /// <summary>Neueste Fassung einer Erweiterung aus allen Repositorys.</summary>
    public string? Newer(string extension) => _all.Select(Offer).Where(o => o?.Id == extension).Select(o => o!.Version).OrderDescending(Comparer<string>.Create(UpdateSignature.CompareVersions)).FirstOrDefault();

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        await MigrateAsync(db, ct);
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith(KeyPrefix)).ToListAsync(ct);
        _all = Sorted(rows.Select(r => Read(r.Value)).OfType<ExtensionSourceSettings>());
    }

    private ExtensionSourceSettings? Read(string json)
    {
        try { return JsonSerializer.Deserialize<ExtensionSourceSettings>(json); }
        catch (JsonException) { logger.LogWarning("Eine GitHub-Adresse für Erweiterungen ist nicht lesbar"); return null; }
    }

    private static List<ExtensionSourceSettings> Sorted(IEnumerable<ExtensionSourceSettings> list) => [.. list.OrderBy(s => s.Repository, StringComparer.OrdinalIgnoreCase)];

    /// <summary>Übernimmt die eine Adresse aus 0.68.5 samt Token und schon geholter Datei.</summary>
    private async Task MigrateAsync(BastionDbContext db, CancellationToken ct)
    {
        if (await db.Settings.FirstOrDefaultAsync(s => s.Key == OldKey, ct) is not { } old) return;
        if (Read(old.Value) is { } settings)
        {
            var key = KeyPrefix + settings.Id;
            if (!await db.Settings.AnyAsync(s => s.Key == key, ct)) db.Settings.Add(new SettingEntity { Key = key, Value = old.Value });
            var file = Path.Combine(extensions.Folder, "github.neu");
            try { if (File.Exists(file)) File.Move(file, FileOf(settings.Id), overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Geholte Erweiterung nicht übernommen, die nächste Suche lädt sie neu: {Message}", ex.Message); }
        }
        db.Settings.Remove(old);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Speichert ein Repository. <paramref name="replaces"/> fällt dabei weg, wenn sich die Adresse geändert hat.</summary>
    private async Task StoreAsync(BastionDbContext db, ExtensionSourceSettings settings, string? replaces, CancellationToken ct)
    {
        var key = KeyPrefix + settings.Id;
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
        row.Value = JsonSerializer.Serialize(settings);
        if (replaces == settings.Id) replaces = null;
        if (replaces is not null) await DropAsync(db, replaces, ct);
        await db.SaveChangesAsync(ct);
        _all = Sorted([.. _all.Where(s => s.Id != settings.Id && s.Id != replaces), settings]);
        if (replaces is not null) DeleteFile(replaces);
    }

    private static async Task DropAsync(BastionDbContext db, string id, CancellationToken ct)
    {
        var key = KeyPrefix + id;
        if (await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct) is { } row) db.Settings.Remove(row);
    }

    private void DeleteFile(string id)
    {
        try { File.Delete(FileOf(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Geholte Erweiterung nicht gelöscht: {Message}", ex.Message); }
    }

    /// <param name="id">Repository, das geändert wird; null = ein weiteres hinzufügen.</param>
    /// <param name="token">Neuer Token; leer = den vorhandenen behalten.</param>
    /// <exception cref="ExtensionException">Mit einem Text für die Oberfläche.</exception>
    public async Task<ExtensionSourceSettings> SaveAsync(BastionDbContext db, string? id, string repository, string? token, bool removeToken, int interval, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            var old = id is null ? null : Find(id) ?? throw new ExtensionException("Dieses Repository ist nicht mehr hinterlegt.");
            var target = ExtensionSourceSettings.IdOf(repository);
            if (target != id && Find(target) is not null) throw new ExtensionException($"{repository} ist schon hinterlegt.");
            if (old is null && _all.Count >= Max) throw new ExtensionException($"Es sind schon {Max} Repositorys hinterlegt. Bitte zuerst eines entfernen.");
            // Ein Token gehört zu seinem Repository, deshalb geht er bei einer anderen Adresse nicht mit.
            var same = target == id ? old : null;
            var settings = new ExtensionSourceSettings(repository, string.IsNullOrWhiteSpace(token) ? removeToken ? null : same?.Token : _protector.Protect(token.Trim()), interval, Found: same?.Found);
            await StoreAsync(db, settings, id, ct);
            return settings;
        }
        finally { _busy.Release(); }
    }

    /// <returns>null, wenn das Repository nicht (mehr) hinterlegt ist.</returns>
    public async Task<ExtensionSourceSettings?> RemoveAsync(BastionDbContext db, string? id, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            if (Find(id) is not { } settings) return null;
            await DropAsync(db, settings.Id, ct);
            await db.SaveChangesAsync(ct);
            _all = _all.Where(s => s.Id != id).ToList();
            DeleteFile(settings.Id);
            return settings;
        }
        finally { _busy.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(3), ct);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            do
            {
                foreach (var due in _all.Where(s => s.IsDue(DateTimeOffset.UtcNow)))
                {
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        await CheckAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), due.Id, ct);
                    }
                    catch (ExtensionException ex) { logger.LogWarning("Suche nach Erweiterungen in {Repository}: {Message}", due.Repository, ex.Message); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Suche nach Erweiterungen in {Repository} gescheitert", due.Repository); }
                }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Sucht jetzt in einem Repository. Das Ergebnis steht danach in <see cref="All"/>.</summary>
    /// <exception cref="ExtensionException">Mit einem Text für die Oberfläche.</exception>
    public async Task CheckAsync(BastionDbContext db, string? id, CancellationToken ct)
    {
        if (!await _busy.WaitAsync(TimeSpan.FromSeconds(30), ct)) throw new ExtensionException("Die Suche läuft gerade schon.");
        try
        {
            if (Find(id) is not { } settings) throw new ExtensionException("Dieses Repository ist nicht mehr hinterlegt.");
            var (found, error) = (settings.Found, (string?)null);
            try { found = await FindAsync(settings, ct); }
            catch (ExtensionException ex) { error = ex.Message; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                error = $"{settings.Repository} ist gerade nicht abrufbar: {ex.Message}";
            }
            await StoreAsync(db, settings with { LastCheckUtc = DateTimeOffset.UtcNow, LastError = error?.Length > 400 ? error[..400] : error, Found = found }, null, ct);
            if (error is not null) throw new ExtensionException(error);
        }
        finally { _busy.Release(); }
    }

    /// <summary>Spielt die gefundene Fassung ein. Die Signatur wird dabei erneut geprüft.</summary>
    public async Task<InstalledExtension> InstallAsync(BastionDbContext db, string? id, string? user, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            if (Find(id) is not { } settings) throw new ExtensionException("Dieses Repository ist nicht mehr hinterlegt.");
            if (Offer(settings) is null) throw new ExtensionException("Es gibt keine neuere Fassung.");
            return await extensions.AddAsync(db, await File.ReadAllBytesAsync(FileOf(settings.Id), ct), user, settings.Repository, ct);
        }
        finally { _busy.Release(); }
    }

    private async Task<FoundExtension?> FindAsync(ExtensionSourceSettings settings, CancellationToken ct)
    {
        string? token = null;
        try { if (settings.Token is not null) token = _protector.Unprotect(settings.Token); }
        catch (CryptographicException) { throw new ExtensionException("Der gespeicherte Token ist nicht mehr lesbar. Bitte neu eintragen."); }
        var api = options.Value.AgentSourceApi.TrimEnd('/');
        using var client = http.CreateClient(HttpClientName);

        using var response = await SendAsync(client, new Uri($"{api}/repos/{settings.Repository}/releases?per_page=50"), token, "application/vnd.github+json", ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized) throw new ExtensionException("GitHub lehnt den Token ab. Er ist falsch, abgelaufen oder zurückgezogen.");
        if (response.StatusCode is HttpStatusCode.TooManyRequests || response.StatusCode is HttpStatusCode.Forbidden && response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.Contains("0"))
            throw new ExtensionException("GitHub nimmt gerade keine weiteren Abfragen an. Bastion versucht es beim nächsten Mal wieder.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            throw new ExtensionException(token is null ? $"{settings.Repository} wurde auf GitHub nicht gefunden. Ist das Repository privat, braucht Bastion einen Token."
                : $"{settings.Repository} wurde auf GitHub nicht gefunden, oder der Token darf es nicht lesen.");
        if ((int)response.StatusCode is >= 300 and < 400) throw new ExtensionException($"{settings.Repository} hat auf GitHub eine neue Adresse. Bitte die neue eintragen.");
        response.EnsureSuccessStatusCode();
        var releases = await response.Content.ReadFromJsonAsync<List<Release>>(ct) ?? [];
        if (Newest(releases) is not { } asset) throw new ExtensionException($"In den Releases von {settings.Repository} liegt keine Datei mit der Endung {FileSuffix}.");
        if (settings.Found is { } known && known.Asset == asset.Id && File.Exists(FileOf(settings.Id))) return known;

        if (asset.Size > ExtensionPackage.MaxBytes) throw new ExtensionException($"{asset.Name} ist zu groß für eine Erweiterung.");
        var file = await DownloadAsync(client, new Uri($"{api}/repos/{settings.Repository}/releases/assets/{asset.Id}"), token, ct);
        ExtensionPackage package;
        try { package = extensions.Check(file); }
        catch (ExtensionException ex) { throw new ExtensionException($"{asset.Name}: {ex.Message}"); }
        Directory.CreateDirectory(extensions.Folder);
        await File.WriteAllBytesAsync(FileOf(settings.Id), file, ct);
        logger.LogInformation("Erweiterung {Name} {Version} in {Repository} gefunden", package.Manifest.Name, package.Manifest.Version, settings.Repository);
        return new FoundExtension(asset.Id, package.Manifest.Id, package.Manifest.Name, package.Manifest.Version);
    }

    /// <summary>Datei aus dem neuesten Release. Es zählt die Version aus dem Tag („v1.2.0“ oder „name-v1.2.0“).</summary>
    internal static Asset? Newest(IEnumerable<Release> releases)
        => releases.Where(r => !r.Draft && !r.Prerelease)
            .Select(r => (Version: r.TagName[(r.TagName.LastIndexOf('-') + 1)..].TrimStart('v', 'V'), File: r.Assets?.FirstOrDefault(a => a.Name.EndsWith(FileSuffix, StringComparison.OrdinalIgnoreCase))))
            .Where(r => r.File is not null && UpdateSignature.IsValidVersion(r.Version))
            .OrderByDescending(r => r.Version, Comparer<string>.Create(UpdateSignature.CompareVersions)).Select(r => r.File).FirstOrDefault();

    internal static async Task<byte[]> DownloadAsync(HttpClient client, Uri url, string? token, CancellationToken ct)
    {
        using var first = await SendAsync(client, url, token, "application/octet-stream", ct);
        if ((int)first.StatusCode is < 300 or >= 400)
        {
            first.EnsureSuccessStatusCode();
            return await first.Content.ReadAsByteArrayAsync(ct);
        }
        // GitHub leitet auf seinen Dateispeicher weiter. Dessen Adresse ist schon signiert, der Token hat dort nichts zu suchen.
        if (first.Headers.Location is not { } location || new Uri(url, location) is var target && target.Scheme != url.Scheme) throw new HttpRequestException("Die Weiterleitung zur Datei ist ungültig.");
        using var second = await SendAsync(client, target, null, "application/octet-stream", ct);
        second.EnsureSuccessStatusCode();
        return await second.Content.ReadAsByteArrayAsync(ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri url, string? token, string accept, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, ct);
    }

    /// <summary>Zeichen, aus denen Tokens von GitHub bestehen.</summary>
    public static bool IsToken(string value) => value.Length is >= 20 and <= 255 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static void Register(IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, client =>
            {
                AgentSource.Configure(client);
                client.Timeout = TimeSpan.FromMinutes(2);
                client.MaxResponseContentBufferSize = ExtensionPackage.MaxBytes;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["Authorization"]);
        services.AddSingleton<ExtensionCatalog>();
        services.AddSingleton<ExtensionSource>();
        services.AddHostedService(sp => sp.GetRequiredService<ExtensionSource>());
    }

    internal sealed record Release([property: JsonPropertyName("tag_name")] string TagName, bool Draft, bool Prerelease, List<Asset>? Assets);
    internal sealed record Asset(long Id, string Name, long Size);
}
