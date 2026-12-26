using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Tls;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Sensors;

/// <summary>
/// Programme der Sensoren für Geräte, deren Agent ohne .NET läuft (ab 0.88.0). Sie liegen im selben Release wie die Sensoren. Bastion holt eines erst, wenn ein Gerät es braucht,
/// prüft es gegen die Prüfsumme aus dem signierten Sensor und hebt es im Datenverzeichnis auf.
/// </summary>
public sealed class SensorPrograms(IHttpClientFactory http, AgentSource agents, IOptions<BastionOptions> options, IOptions<TlsOptions> tls, TimeProvider time, ILogger<SensorPrograms> logger)
{
    /// <summary>So lange bleibt ein Programm nach dem letzten Abruf liegen.</summary>
    internal static readonly TimeSpan KeepUnused = TimeSpan.FromDays(60);
    private static readonly TimeSpan ListFor = TimeSpan.FromMinutes(10), ListAgain = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _busy = new();
    private readonly SemaphoreSlim _listing = new(1, 1);
    private (string Repository, DateTimeOffset At, IReadOnlyDictionary<string, Uri> Files)? _list;

    private string Folder => Path.Combine(tls.Value.DataDirectory, "sensor-programs");

    /// <summary>Name im Release. Gleiche Programme haben denselben Namen, so liegen sie dort nur einmal.</summary>
    public static string NameOf(string platform, SensorProgramDto program) => $"bastion-sensor-program-{platform}-{program.File[..16]}.gz";

    /// <returns>Pfad der geprüften, gepackten Datei.</returns>
    /// <exception cref="SensorException">Mit einem Text für das Gerät.</exception>
    public async Task<string> FileAsync(string platform, SensorProgramDto program, CancellationToken ct)
    {
        var path = Path.Combine(Folder, program.File + ".gz");
        var gate = _busy.GetOrAdd(program.File, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (new FileInfo(path) is { Exists: true } there && there.Length == program.Bytes) there.LastWriteTimeUtc = time.GetUtcNow().UtcDateTime;
            else await FetchAsync(NameOf(platform, program), program, path, ct);
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Programm {Name} nicht geholt: {Message}", NameOf(platform, program), ex.Message);
            throw new SensorException("Der Server erreicht GitHub gerade nicht.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Programm {Name} nicht gespeichert", NameOf(platform, program));
            throw new SensorException("Der Server kann das Programm nicht in seinem Datenverzeichnis speichern.");
        }
        finally { gate.Release(); }
    }

    private async Task FetchAsync(string name, SensorProgramDto program, string path, CancellationToken ct)
    {
        using var client = http.CreateClient(AgentSource.HttpClientName);
        var url = await FindAsync(client, name, ct) ?? throw new SensorException("Das Programm liegt nicht in der Paketquelle des Servers.");
        Directory.CreateDirectory(Folder);
        TidyUp();
        var work = Path.Combine(Folder, $".laden-{Guid.NewGuid():N}");
        try
        {
            logger.LogInformation("Hole {Name} von {Repository}", name, agents.Settings.Repository);
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var length = 0L;
            await using (var body = await response.Content.ReadAsStreamAsync(ct))
            await using (var file = File.Create(work))
            {
                var buffer = new byte[64 * 1024];
                for (int n; length <= program.Bytes && (n = await body.ReadAsync(buffer, ct)) > 0; length += n)
                {
                    hash.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            if (length != program.Bytes || Convert.ToHexStringLower(hash.GetHashAndReset()) != program.File)
            {
                logger.LogWarning("Die Prüfsumme von {Name} stimmt nicht", name);
                throw new SensorException("Das Programm in der Paketquelle des Servers ist beschädigt.");
            }
            File.Move(work, path, overwrite: true);
        }
        finally { File.Delete(work); }
    }

    private async Task<Uri?> FindAsync(HttpClient client, string name, CancellationToken ct)
    {
        await _listing.WaitAsync(ct);
        try
        {
            var (repository, now) = (agents.Settings.Repository, time.GetUtcNow());
            if (_list is { } known && known.Repository == repository && now - known.At < (known.Files.ContainsKey(name) ? ListFor : ListAgain)) return known.Files.GetValueOrDefault(name);
            Dictionary<string, Uri> files = [];
            using var response = await client.GetAsync($"{options.Value.AgentSourceApi.TrimEnd('/')}/repos/{repository}/releases/tags/{SensorSource.Tag}", ct);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                response.EnsureSuccessStatusCode();
                foreach (var asset in (await response.Content.ReadFromJsonAsync<AgentSource.GitHubRelease>(ct))?.Assets ?? []) files[asset.Name] = asset.Url;
            }
            _list = (repository, now, files);
            return files.GetValueOrDefault(name);
        }
        finally { _listing.Release(); }
    }

    /// <summary>Was lange kein Gerät mehr geholt hat, und Reste abgebrochener Downloads. Beides lässt sich jederzeit neu holen.</summary>
    private void TidyUp()
    {
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var file in new DirectoryInfo(Folder).EnumerateFiles())
            try { if (now - file.LastWriteTimeUtc > (file.Name.EndsWith(".gz", StringComparison.Ordinal) ? KeepUnused : TimeSpan.FromHours(1))) file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("Altes Programm {Name} nicht gelöscht: {Message}", file.Name, ex.Message); }
    }
}
