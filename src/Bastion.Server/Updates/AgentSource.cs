using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Woher neue Agent-Versionen kommen (Einstellungen → Agent-Version).</summary>
/// <param name="PublicKey">Öffentlicher Ed25519-Schlüssel des Herausgebers (Base64). Ohne ihn holt Bastion nichts.</param>
/// <param name="IntervalHours">Abstand der Suche, einer aus <see cref="Intervals"/> oder ein eigener.</param>
/// <param name="Skip">Bis zu dieser Version nichts holen: Der Benutzer hat sie gelöscht.</param>
public sealed record AgentSourceSettings(bool Enabled, string Repository, string PublicKey, string? Skip = null, int IntervalHours = AgentSourceSettings.DefaultInterval)
{
    public const int DefaultInterval = 6;
    /// <summary>Zur Auswahl stehende Abstände in Stunden.</summary>
    public static IReadOnlyList<(int Hours, string Label)> Intervals { get; } =
        [(1, "Jede Stunde"), (3, "Alle 3 Stunden"), (6, "Alle 6 Stunden"), (12, "Alle 12 Stunden"), (24, "Täglich"), (168, "Wöchentlich")];
    /// <summary>Längster Abstand, den man selbst eintragen kann (ab 0.78.0): 30 Tage.</summary>
    public const int MaxInterval = 720;
    public static bool IsInterval(int hours) => hours is >= 1 and <= MaxInterval;
    public static string Label(int hours) => Intervals.FirstOrDefault(i => i.Hours == hours).Label ?? (hours > 24 && hours % 24 == 0 ? $"Alle {hours / 24} Tage" : $"Alle {hours} Stunden");

    [JsonIgnore] public string IntervalLabel => Label(IntervalHours);

    /// <summary>Ist die nächste Suche fällig? Auch eine von Hand gestartete zählt.</summary>
    public bool IsDue(DateTimeOffset? last, DateTimeOffset now) => Active && (last is null || now - last >= TimeSpan.FromHours(Math.Max(1, IntervalHours)));

    public static AgentSourceSettings Default { get; } = new(true, AgentSource.DefaultRepository, AgentSource.DefaultPublicKey);

    [JsonIgnore] public bool HasKey => TryKey(PublicKey) is not null;
    [JsonIgnore] public bool Active => Enabled && HasKey;

    public static byte[]? TryKey(string? value)
    {
        var bytes = new byte[Ed25519.PublicKeySize + 1];
        return Convert.TryFromBase64String(value?.Trim() ?? "", bytes, out var n) && n == Ed25519.PublicKeySize ? bytes[..n] : null;
    }
}

/// <summary>Datei neben dem Paket im Release: Version, Prüfsumme und die Signatur des Herausgebers darüber.</summary>
public sealed record AgentReleaseSignature(string Version, string Sha256, string Signature)
{
    public static byte[] Payload(string version, string sha256) => Encoding.UTF8.GetBytes($"bastion-agent-release:v1\n{version}\n{sha256.ToLowerInvariant()}");

    public bool IsValid(byte[] publicKey)
    {
        var signature = new byte[Ed25519.SignatureSize + 3];
        return Convert.TryFromBase64String(Signature ?? "", signature, out var n) && Ed25519.Verify(publicKey, Payload(Version ?? "", Sha256 ?? ""), signature[..n]);
    }
}

/// <summary>
/// Holt neue Agent-Versionen aus den GitHub-Releases des Herausgebers (ab 0.59.0). GitHub liefert nur die Dateien: Angenommen wird allein,
/// was mit dem Schlüssel des Herausgebers signiert ist. Verteilt wird es erst nach der Freigabe, von Hand oder durch <see cref="AgentRollout"/>.
/// </summary>
public sealed partial class AgentSource(
    IServiceScopeFactory scopes,
    IHttpClientFactory http,
    AgentImport import,
    AgentRollout rollout,
    IOptions<BastionOptions> options,
    ILogger<AgentSource> logger) : BackgroundService
{
    public const string DefaultRepository = "DerMilderJoghurt/bastion-rmm";
    /// <summary>Öffentlicher Schlüssel, mit dem die Releases in <see cref="DefaultRepository"/> signiert sind (.github/workflows/agent-release.yml).</summary>
    public const string DefaultPublicKey = Bastion.Extensions.PublisherKey.Base64;
    public const string TagPrefix = "agent-v";
    public const string HttpClientName = "agent-source";
    private const string Key = "agent.source";
    /// <summary>So oft wird geschaut, ob die Suche fällig ist. Ein neues Intervall gilt damit sofort.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _busy = new(1, 1);
    private volatile AgentSourceSettings _settings = AgentSourceSettings.Default;

    public AgentSourceSettings Settings => _settings;
    public DateTimeOffset? LastCheckUtc { get; private set; }
    public string? LastError { get; private set; }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepositoryPattern();

    /// <summary>„name/repo“, auch aus einer eingefügten GitHub-Adresse; sonst null.</summary>
    public static string? NormalizeRepository(string? value)
    {
        var v = (value ?? "").Trim().TrimEnd('/');
        if (v.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) v = v["https://github.com/".Length..];
        if (v.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) v = v[..^4];
        return RepositoryPattern().IsMatch(v) && v.Split('/')[1] is not ("." or "..") ? v : null;
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var json = await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (json is null) return;
        try
        {
            var stored = JsonSerializer.Deserialize<AgentSourceSettings>(json) ?? AgentSourceSettings.Default;
            // Wer vor dem ersten signierten Release etwas anderes gespeichert hat, bekommt den Schlüssel mit dem nächsten Server-Update.
            _settings = stored is { PublicKey: "", Repository: DefaultRepository } ? stored with { PublicKey = DefaultPublicKey } : stored;
        }
        catch (JsonException) { logger.LogWarning("Einstellung der Paketquelle ist nicht lesbar, es gilt der Standard"); }
    }

    public async Task SaveAsync(BastionDbContext db, AgentSourceSettings settings, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(settings);
        await db.SaveChangesAsync(ct);
        _settings = settings;
        LastError = null;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), ct);
            using var timer = new PeriodicTimer(Tick);
            do
            {
                if (!Settings.IsDue(LastCheckUtc, DateTimeOffset.UtcNow)) continue;
                try { await CheckAsync(ct); }
                catch (AgentPackageException ex) { logger.LogWarning("Paketquelle: {Message}", ex.Message); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Sucht nach einer neueren Version und holt sie. Liefert ihre Nummer oder null, wenn es nichts Neues gibt.</summary>
    /// <exception cref="AgentPackageException">Mit einem Text für die Oberfläche.</exception>
    public async Task<string?> CheckAsync(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) throw new AgentPackageException("Die Suche läuft gerade schon.");
        try
        {
            var found = await FetchAsync(ct);
            LastError = null;
            return found;
        }
        catch (AgentPackageException ex) { LastError = ex.Message; throw; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            LastError = $"{Settings.Repository} auf GitHub nicht abrufbar: {ex.Message}";
            throw new AgentPackageException(LastError);
        }
        finally
        {
            LastCheckUtc = DateTimeOffset.UtcNow;
            _busy.Release();
        }
    }

    private async Task<string?> FetchAsync(CancellationToken ct)
    {
        var settings = Settings;
        if (AgentSourceSettings.TryKey(settings.PublicKey) is not { } key) throw new AgentPackageException("Es ist noch kein Schlüssel des Herausgebers hinterlegt.");
        using var client = http.CreateClient(HttpClientName);
        var list = await client.GetFromJsonAsync<List<GitHubRelease>>($"{options.Value.AgentSourceApi.TrimEnd('/')}/repos/{settings.Repository}/releases?per_page=100", ct) ?? [];

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var known = await db.AgentReleases.AsNoTracking().Where(r => r.Kind == AgentReleaseEntity.AgentKind).Select(r => r.Version).ToListAsync(ct);
        if (settings.Skip is { } skip) known.Add(skip);
        if (Newest(list, known) is not { } release) return null;

        var version = release.TagName[TagPrefix.Length..];
        var package = Asset(release, $"bastion-agent-{version}.zip");
        var signatureText = await ReadSmallAsync(client, Asset(release, $"bastion-agent-{version}.json"), ct);
        var signature = JsonSerializer.Deserialize<AgentReleaseSignature>(signatureText, JsonSerializerOptions.Web);
        if (signature is null || signature.Version != version || AgentPackageUpload.NormalizeHash(signature.Sha256) is not { } sha || !signature.IsValid(key))
            throw new AgentPackageException($"Agent {version} auf GitHub ist nicht mit dem hinterlegten Schlüssel signiert. Er wurde nicht übernommen.");

        logger.LogInformation("Hole Agent {Version} von {Repository}", version, settings.Repository);
        using var response = await client.GetAsync(package, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        var added = await import.RunAsync(db, body, sha, AgentReleaseEntity.FromGitHub, null, ct);
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        await audit.WriteAsAsync(null, "Bastion", "agentversion.fetch", version, $"{settings.Repository}, SHA-256 {sha}", ct);
        await rollout.ApplyAsync(db, audit, ct);
        await CleanUpAsync(db, ct);
        return added.Version;
    }

    /// <summary>Höchste veröffentlichte Agent-Version, wenn sie neuer ist als alles Bekannte.</summary>
    internal static GitHubRelease? Newest(IEnumerable<GitHubRelease> releases, IReadOnlyCollection<string> known)
    {
        var newest = releases.Where(r => !r.Draft && !r.Prerelease && r.TagName.StartsWith(TagPrefix, StringComparison.Ordinal) && UpdateSignature.IsValidVersion(r.TagName[TagPrefix.Length..]))
            .MaxBy(r => r.TagName[TagPrefix.Length..], Comparer<string>.Create(UpdateSignature.CompareVersions));
        return newest is not null && known.All(k => UpdateSignature.CompareVersions(newest.TagName[TagPrefix.Length..], k) > 0) ? newest : null;
    }

    internal static IEnumerable<AgentReleaseEntity> Superfluous(IEnumerable<AgentReleaseEntity> newestFirst, int maxDays, DateTimeOffset now)
        => newestFirst.SkipWhile(r => r.ReleasedUtc is not { } since || since.AddDays(maxDays) > now).Skip(2);

    /// <summary>Jedes Paket belegt rund 250 MB. Es bleiben alle ab der Version, die auch die Gruppe mit der längsten Wartezeit schon bekommt, und eine davor, falls diese zurückgezogen wird.</summary>
    private async Task CleanUpAsync(BastionDbContext db, CancellationToken ct)
    {
        var fetched = (await db.AgentReleases.Where(r => r.Kind == AgentReleaseEntity.AgentKind && r.Source == AgentReleaseEntity.FromGitHub).ToListAsync(ct))
            .OrderByDescending(r => r.Version, Comparer<string>.Create(UpdateSignature.CompareVersions)).ToList();
        foreach (var old in Superfluous(fetched, rollout.Settings.MaxDays, DateTimeOffset.UtcNow)) await import.DeleteAsync(db, old, ct);
    }

    private static Uri Asset(GitHubRelease release, string name)
        => release.Assets.FirstOrDefault(a => a.Name == name)?.Url ?? throw new AgentPackageException($"Im Release {release.TagName} fehlt {name}.");

    private static async Task<byte[]> ReadSmallAsync(HttpClient client, Uri url, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[8 * 1024];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return read < buffer.Length ? buffer[..read] : throw new AgentPackageException("Die Signaturdatei ist zu groß.");
    }

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromMinutes(30);
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BastionRMM", AppInfo.Version.Split('+')[0]));
    }

    public sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string TagName, bool Draft, bool Prerelease, List<GitHubAsset> Assets);
    public sealed record GitHubAsset(string Name, [property: JsonPropertyName("browser_download_url")] Uri Url);
}
