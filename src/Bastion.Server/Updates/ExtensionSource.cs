using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Extensions;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Neueste Erweiterung im hinterlegten Repository, schon geholt und geprüft.</summary>
/// <param name="Asset">Nummer der Datei auf GitHub. Solange sie gleich bleibt, lädt Bastion nichts erneut.</param>
public sealed record FoundExtension(long Asset, string Id, string Name, string Version);

/// <param name="Token">Verschlüsselter Zugriffstoken für ein privates Repository.</param>
public sealed record ExtensionSourceSettings(string Repository, string? Token, int IntervalHours, DateTimeOffset? LastCheckUtc = null, string? LastError = null, FoundExtension? Found = null)
{
    [JsonIgnore] public bool HasToken => Token is not null;
    public bool IsDue(DateTimeOffset now) => LastCheckUtc is null || now - LastCheckUtc >= TimeSpan.FromHours(Math.Max(1, IntervalHours));
}

/// <summary>
/// Sucht in den Releases eines hinterlegten GitHub-Repositorys nach neuen Fassungen einer Erweiterung (ab 0.68.5). Eingespielt wird nur per
/// Klick und nur mit gültiger Signatur. Der Token geht ausschließlich an die Schnittstelle von GitHub, nicht an das Ziel einer Weiterleitung.
/// </summary>
public sealed class ExtensionSource(IServiceScopeFactory scopes, IHttpClientFactory http, ExtensionCatalog extensions, IDataProtectionProvider dataProtection,
    IOptions<BastionOptions> options, ILogger<ExtensionSource> logger) : BackgroundService
{
    public const string HttpClientName = "extension-source";
    public const string FileSuffix = ".bastion-addon";
    private const string Key = "extensions.source";

    private readonly IDataProtector _protector = dataProtection.CreateProtector("Bastion.ExtensionSource.Token.v1");
    private readonly SemaphoreSlim _busy = new(1, 1);
    private volatile ExtensionSourceSettings? _settings;

    /// <summary>null, solange keine Adresse hinterlegt ist.</summary>
    public ExtensionSourceSettings? Settings => _settings;
    private string FoundFile => Path.Combine(extensions.Folder, "github.neu");

    /// <summary>Fassung, die sich einspielen lässt: noch nicht vorhanden oder neuer als die vorhandene.</summary>
    public FoundExtension? Offer => _settings?.Found is { } found && File.Exists(FoundFile)
        && (extensions.All.FirstOrDefault(e => e.State.Id == found.Id) is not { } installed || UpdateSignature.CompareVersions(found.Version, installed.State.Version) > 0) ? found : null;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try { _settings = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<ExtensionSourceSettings>(json); }
        catch (JsonException) { logger.LogWarning("Die GitHub-Adresse für Erweiterungen ist nicht lesbar"); }
    }

    private async Task StoreAsync(BastionDbContext db, ExtensionSourceSettings? settings, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (settings is null) { if (row is not null) db.Settings.Remove(row); }
        else
        {
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
            row.Value = JsonSerializer.Serialize(settings);
        }
        await db.SaveChangesAsync(ct);
        _settings = settings;
    }

    /// <param name="token">Neuer Token; leer = den vorhandenen behalten.</param>
    public async Task SaveAsync(BastionDbContext db, string repository, string? token, bool removeToken, int interval, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            var same = _settings is { } old && old.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase);
            // Ein Token gehört zu seinem Repository, deshalb geht er bei einer anderen Adresse nicht mit.
            var kept = same && !removeToken ? _settings!.Token : null;
            await StoreAsync(db, new ExtensionSourceSettings(repository, string.IsNullOrWhiteSpace(token) ? kept : _protector.Protect(token.Trim()), interval, Found: same ? _settings!.Found : null), ct);
        }
        finally { _busy.Release(); }
    }

    public async Task RemoveAsync(BastionDbContext db, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            await StoreAsync(db, null, ct);
            if (File.Exists(FoundFile)) File.Delete(FoundFile);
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
                if (Settings?.IsDue(DateTimeOffset.UtcNow) != true) continue;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await CheckAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
                }
                catch (ExtensionException ex) { logger.LogWarning("Suche nach Erweiterungen: {Message}", ex.Message); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Suche nach Erweiterungen gescheitert"); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Sucht jetzt. Das Ergebnis steht danach in <see cref="Settings"/> und <see cref="Offer"/>.</summary>
    /// <exception cref="ExtensionException">Mit einem Text für die Oberfläche.</exception>
    public async Task CheckAsync(BastionDbContext db, CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) throw new ExtensionException("Die Suche läuft gerade schon.");
        try
        {
            if (_settings is not { } settings) throw new ExtensionException("Es ist keine GitHub-Adresse hinterlegt.");
            var (found, error) = (settings.Found, (string?)null);
            try { found = await FindAsync(settings, ct); }
            catch (ExtensionException ex) { error = ex.Message; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                error = $"{settings.Repository} ist gerade nicht abrufbar: {ex.Message}";
            }
            await StoreAsync(db, settings with { LastCheckUtc = DateTimeOffset.UtcNow, LastError = error?.Length > 400 ? error[..400] : error, Found = found }, ct);
            if (error is not null) throw new ExtensionException(error);
        }
        finally { _busy.Release(); }
    }

    /// <summary>Spielt die gefundene Fassung ein. Die Signatur wird dabei erneut geprüft.</summary>
    public async Task<InstalledExtension> InstallAsync(BastionDbContext db, string? user, CancellationToken ct)
    {
        await _busy.WaitAsync(ct);
        try
        {
            if (Offer is null) throw new ExtensionException("Es gibt keine neuere Fassung.");
            return await extensions.AddAsync(db, await File.ReadAllBytesAsync(FoundFile, ct), user, _settings!.Repository, ct);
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
        if (settings.Found is { } known && known.Asset == asset.Id && File.Exists(FoundFile)) return known;

        if (asset.Size > ExtensionPackage.MaxBytes) throw new ExtensionException($"{asset.Name} ist zu groß für eine Erweiterung.");
        var file = await DownloadAsync(client, new Uri($"{api}/repos/{settings.Repository}/releases/assets/{asset.Id}"), token, ct);
        ExtensionPackage package;
        try { package = extensions.Check(file); }
        catch (ExtensionException ex) { throw new ExtensionException($"{asset.Name}: {ex.Message}"); }
        Directory.CreateDirectory(extensions.Folder);
        await File.WriteAllBytesAsync(FoundFile, file, ct);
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
