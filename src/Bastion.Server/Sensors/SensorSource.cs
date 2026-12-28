using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Sensors;

/// <summary>
/// Holt neue Sensoren von GitHub (ab 0.76.0), aus demselben Repository und mit demselben Schlüssel wie die Agent-Versionen, aber mit eigenen Einstellungen (<see cref="SensorUpdates"/>). Alle liegen in einem einzigen Release, je
/// Sensor eine Datei mit seiner neuesten Fassung. Verteilt werden sie erst nach der Freigabe, von Hand oder automatisch.
/// Daneben liegt die Vorschau-Liste, siehe <see cref="SensorPlans"/>.
/// </summary>
public sealed partial class SensorSource(IServiceScopeFactory scopes, IHttpClientFactory http, SensorCatalog catalog, AgentSource agents, SensorUpdates updates, IOptions<BastionOptions> options, ILogger<SensorSource> logger) : BackgroundService
{
    public const string Tag = "sensors";
    private readonly SemaphoreSlim _busy = new(1, 1);
    /// <summary>Dateien im Release, in denen keine Programme stecken.</summary>
    private readonly HashSet<string> _bare = [];

    public DateTimeOffset? LastCheckUtc { get; private set; }
    public string? LastError { get; private set; }
    public string PublicKey => agents.Settings.PublicKey;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(3), ct);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            var tick = 0;
            do
            {
                try
                {
                    if (agents.Settings.HasKey && updates.Settings.IsDue(LastCheckUtc, DateTimeOffset.UtcNow)) await CheckAsync(ct);
                    await using var scope = scopes.CreateAsyncScope();
                    await updates.TickAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), scope.ServiceProvider.GetRequiredService<AuditLog>(), tick++ % 10 == 0, ct);
                }
                catch (SensorException ex) { logger.LogWarning("Sensoren: {Message}", ex.Message); }
                catch (Exception ex) when (ex is Npgsql.NpgsqlException or Microsoft.EntityFrameworkCore.DbUpdateException) { logger.LogWarning(ex, "Sensoren nicht verteilt"); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Sucht nach neueren Fassungen und neuen Sensoren.</summary>
    /// <returns>Was dazugekommen ist, etwa „Ping 1.1.0“, und die Version einer neuen Vorschau-Liste.</returns>
    /// <exception cref="SensorException">Mit einem Text für die Oberfläche.</exception>
    public async Task<Result> CheckAsync(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(0, ct)) throw new SensorException("Die Suche läuft gerade schon.");
        try
        {
            var (sensors, plans) = await FetchAsync(ct);
            LastError = null;
            await using var scope = scopes.CreateAsyncScope();
            return new(sensors, plans, await updates.ApplyAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), scope.ServiceProvider.GetRequiredService<AuditLog>(), ct));
        }
        catch (SensorException ex) { LastError = ex.Message; throw; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            LastError = $"{agents.Settings.Repository} auf GitHub nicht abrufbar: {ex.Message}";
            throw new SensorException(LastError);
        }
        finally
        {
            LastCheckUtc = DateTimeOffset.UtcNow;
            _busy.Release();
        }
    }

    /// <param name="Released">Schon automatisch für alle freigegeben.</param>
    public sealed record Result(IReadOnlyList<string> Sensors, string? Plans, IReadOnlyList<string> Released);

    private async Task<(IReadOnlyList<string> Sensors, string? Plans)> FetchAsync(CancellationToken ct)
    {
        var settings = agents.Settings;
        if (!settings.HasKey) throw new SensorException("Es ist noch kein Schlüssel des Herausgebers hinterlegt.");
        using var client = http.CreateClient(AgentSource.HttpClientName);
        using var response = await client.GetAsync($"{options.Value.AgentSourceApi.TrimEnd('/')}/repos/{settings.Repository}/releases/tags/{Tag}", ct);
        // Solange es keinen Sensor außer den mitgelieferten gibt, fehlt das Release.
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return ([], null);
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<AgentSource.GitHubRelease>(ct);
        List<string> added = [];
        SensorException? problem = null;
        foreach (var (id, version, url) in Newest(release?.Assets ?? [], [.. catalog.All.Select(v => (v.Package.Manifest.Id, v.Version)), .. (updates.Settings.Skip ?? []).Select(s => s.Split(' ')).Where(s => s.Length == 2).Select(s => (s[0], s[1]))]))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            try
            {
                logger.LogInformation("Hole Sensor {Sensor} {Version} von {Repository}", id, version, settings.Repository);
                var package = await catalog.AddAsync(db, await ReadAsync(client, url, SensorPackage.MaxBytes, ct), settings.PublicKey, SensorPackageEntity.FromGitHub, null, ct);
                if (package.Manifest.Id != id || package.Manifest.Version != version) logger.LogWarning("Im Release für {Sensor} {Version} steckt {Found} {FoundVersion}", id, version, package.Manifest.Id, package.Manifest.Version);
                added.Add($"{package.Manifest.Name} {package.Manifest.Version}");
                await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, "Bastion", "sensor.fetch", $"{package.Manifest.Name} {package.Manifest.Version}", $"{settings.Repository}, SHA-256 {package.Sha256}", ct);
            }
            // Die übrigen Sensoren kommen trotzdem.
            catch (SensorException ex) { problem = ex; }
        }
        foreach (var v in catalog.WithoutPrograms)
        {
            var name = $"bastion-sensor-{v.Package.Manifest.Id}-{v.Version}{SensorPackage.Extension}";
            if (_bare.Contains(name) || release?.Assets.FirstOrDefault(a => a.Name == name) is not { } asset) continue;
            await using var scope = scopes.CreateAsyncScope();
            try { if (!await catalog.AddProgramsAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), await ReadAsync(client, asset.Url, SensorPackage.MaxBytes, ct), settings.PublicKey, ct)) _bare.Add(name); }
            catch (SensorException ex) { problem = ex; }
        }
        string? plans = null;
        if (NewestPlans(release?.Assets ?? [], catalog.PlansVersion) is { } list)
            try
            {
                logger.LogInformation("Hole Vorschau-Liste {Version} von {Repository}", list.Version, settings.Repository);
                await using var scope = scopes.CreateAsyncScope();
                plans = (await catalog.AddPlansAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), await ReadAsync(client, list.Url, SensorPlans.MaxBytes, ct), settings.PublicKey, ct))?.Version;
            }
            catch (SensorException ex) { problem = ex; }
        return added.Count == 0 && plans is null && problem is not null ? throw problem : (added, plans);
    }

    /// <summary>Sensoren, die der Server ausführt, heißen „bastion-server-sensor-…“. Server vor der 0.110.0 können sie nicht laden und übersehen sie so.</summary>
    [GeneratedRegex(@"^bastion-(?:server-)?sensor-([a-z][a-z0-9-]{1,31})-(\d{1,4}\.\d{1,4}\.\d{1,4})\.bastion-sensor\z")] private static partial Regex FileName();

    [GeneratedRegex(@"^bastion-plans-(\d{1,4}\.\d{1,4}\.\d{1,4})\.bastion-plans\z")] private static partial Regex PlansName();

    /// <summary>Die neueste Vorschau-Liste, wenn sie neuer ist als die, die gerade gilt.</summary>
    internal static (string Version, Uri Url)? NewestPlans(IEnumerable<AgentSource.GitHubAsset> files, string known)
        => files.Select(f => (Name: PlansName().Match(f.Name), f.Url)).Where(f => f.Name.Success).Select(f => ((string Version, Uri Url)?)(f.Name.Groups[1].Value, f.Url))
            .Where(f => UpdateSignature.CompareVersions(f!.Value.Version, known) > 0).MaxBy(f => f!.Value.Version, Comparer<string>.Create(UpdateSignature.CompareVersions));

    /// <summary>Höchste Fassung je Sensor, wenn sie neuer ist als alles, was schon da ist.</summary>
    internal static IReadOnlyList<(string Id, string Version, Uri Url)> Newest(IEnumerable<AgentSource.GitHubAsset> files, IReadOnlyList<(string Id, string Version)> known)
        => [.. files.Select(f => (Name: FileName().Match(f.Name), f.Url)).Where(f => f.Name.Success).Select(f => (Id: f.Name.Groups[1].Value, Version: f.Name.Groups[2].Value, f.Url))
            // Kurz nach dem Hochladen liegt die vorige Fassung noch daneben.
            .GroupBy(f => f.Id).Select(g => g.MaxBy(f => f.Version, Comparer<string>.Create(UpdateSignature.CompareVersions)))
            .Where(f => known.Where(k => k.Id == f.Id).All(k => UpdateSignature.CompareVersions(f.Version, k.Version) > 0))];

    private static async Task<byte[]> ReadAsync(HttpClient client, Uri url, int max, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await ReadAsync(stream, ct, max);
    }

    /// <exception cref="SensorException">Die Datei ist zu groß.</exception>
    public static async Task<byte[]> ReadAsync(Stream stream, CancellationToken ct, int max = SensorPackage.MaxBytes)
    {
        using var file = new MemoryStream();
        var buffer = new byte[64 * 1024];
        for (int n; (n = await stream.ReadAsync(buffer, ct)) > 0; file.Write(buffer, 0, n))
            if (file.Length + n > max) throw new SensorException("Die Datei ist zu groß für einen Sensor.");
        return file.ToArray();
    }
}
