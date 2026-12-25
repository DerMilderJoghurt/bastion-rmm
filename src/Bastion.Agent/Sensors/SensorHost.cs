using System.Runtime.Loader;
using System.Text.Json;
using Bastion.Agent.Services;
using Bastion.Sensors;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Sensors;

/// <summary>Ein geladener Sensor. Seine Programmdatei kommt aus dem geprüften Paket direkt in den Speicher.</summary>
internal sealed class LoadedSensor
{
    private readonly AssemblyLoadContext _context;
    private readonly ISensor _sensor;
    public SensorManifest Manifest { get; }
    public string Sha256 { get; }

    public LoadedSensor(SensorPackage package)
    {
        (Manifest, Sha256) = (package.Manifest, package.Sha256);
        _context = new AssemblyLoadContext("bastion-sensor-" + Manifest.Id, isCollectible: true);
        if (_context.LoadFromStream(new MemoryStream(package.Assembly)).GetType(Manifest.Entry) is not { } type || Activator.CreateInstance(type) is not ISensor sensor)
            throw new SensorException($"Im Sensor fehlt die Klasse {Manifest.Entry}.");
        _sensor = sensor;
    }

    /// <summary>Misst und bewertet. Wirft nie: Geht etwas schief, ist das Ergebnis „Unbekannt“ mit dem Grund.</summary>
    public async Task<(SensorReading Reading, SensorStatus Status)> MeasureAsync(CheckDto check, CancellationToken ct)
    {
        var limit = TimeSpan.FromSeconds(Manifest.TimeoutSeconds);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limit);
        try
        {
            // Ein Sensor, der nicht auf den Abbruch hört, darf die übrigen nicht aufhalten.
            var reading = await Task.Run(() => _sensor.MeasureAsync(new SensorInput(check.Settings), stop.Token), CancellationToken.None).WaitAsync(limit + TimeSpan.FromSeconds(5), ct);
            return (reading, SensorRules.Rate(Manifest, check.Limits, reading));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) { return Failed($"Die Messung war nach {Manifest.TimeoutSeconds} Sekunden nicht fertig"); }
        catch (Exception ex) { return Failed($"Die Messung ist fehlgeschlagen: {ex.Message}"); }
    }

    public static (SensorReading, SensorStatus) Failed(string message) => (new(message, new Dictionary<string, double>(), SensorStatus.Unknown), SensorStatus.Unknown);

    public void Unload() => _context.Unload();
}

/// <summary>
/// Holt Sensoren vom eigenen Server, prüft sie und hält sie geladen, solange ein Check sie braucht (ab Agent 0.81.0). Geladen wird nur, was mit dem Schlüssel
/// unterschrieben ist, den sich der Agent beim ersten Verbinden gemerkt hat.
/// </summary>
public sealed class SensorHost(IOptions<AgentOptions> options, AgentStateStore stateStore, ServerCertificateValidator certificateValidator, Bastion.Agent.Actions.LogBuffer log, ILogger<SensorHost> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, LoadedSensor> _loaded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Sha256, string Message, DateTime Again, int Tries, bool Broken)> _failed = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<SensorOfferDto> _wanted = [];

    private string Root => Path.Combine(options.Value.DataDirectory, "sensors");
    private string FileOf(string id) => Path.Combine(Root, id + ".zip");

    /// <summary>
    /// Stand für den Server. Als gescheitert gilt nur, was am Sensor selbst liegt. Lässt er sich nicht herunterladen oder ist der Agent zu alt, sagt das nichts über die Fassung.
    /// </summary>
    internal IReadOnlyList<SensorStateDto> States()
    {
        // Lädt gerade einer, kommt der Stand gleich danach.
        if (!_gate.Wait(0)) return [];
        try
        {
            return [.. _wanted.OrderBy(o => o.Id, StringComparer.Ordinal).Select(o => new SensorStateDto(o.Id, _loaded.GetValueOrDefault(o.Id)?.Manifest.Version,
                _failed.TryGetValue(o.Id, out var f) && f.Broken && f.Sha256 == o.Sha256 ? o.Version : null, f.Broken && f.Sha256 == o.Sha256 ? f.Message : null))];
        }
        finally { _gate.Release(); }
    }

    /// <summary>Das sind ab jetzt alle Sensoren, die dieses Gerät braucht. Andere werden entladen und gelöscht.</summary>
    public async Task WantAsync(IReadOnlyList<SensorOfferDto> offers, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _wanted = offers.Where(o => SensorPackage.IsId(o.Id)).DistinctBy(o => o.Id).ToList();
            var keep = _wanted.Select(o => o.Id).ToHashSet();
            foreach (var id in _loaded.Keys.Where(id => !keep.Contains(id)).ToList()) Unload(id);
            foreach (var id in _failed.Keys.Where(id => !keep.Contains(id)).ToList()) { _failed.Remove(id); log.Resolve(nameof(SensorHost), id); }
            if (!Directory.Exists(Root)) return;
            foreach (var file in Directory.GetFiles(Root).Where(f => !keep.Contains(Path.GetFileNameWithoutExtension(f)) || !f.EndsWith(".zip", StringComparison.Ordinal)))
            {
                File.Delete(file);
                logger.LogInformation("Sensor {Name} entfernt, kein Check braucht ihn mehr", Path.GetFileNameWithoutExtension(file));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("Reste eines Sensors nicht gelöscht: {Message}", ex.Message); }
        finally { _gate.Release(); }
    }

    /// <summary>Der Sensor in der Version, die der Server vorgibt. Bei einem Problem steht der Grund in Problem.</summary>
    internal async Task<(LoadedSensor? Sensor, string? Problem)> GetAsync(string id, CancellationToken ct)
        => _wanted.FirstOrDefault(o => o.Id == id) is { } offer ? await GetAsync(offer, ct) : (null, $"Der Server hat den Sensor „{id}“ nicht mitgeschickt");

    internal async Task<(LoadedSensor? Sensor, string? Problem)> GetAsync(SensorOfferDto offer, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_loaded.TryGetValue(offer.Id, out var sensor) && sensor.Sha256 == offer.Sha256) return (sensor, null);
            if (_failed.TryGetValue(offer.Id, out var last) && last.Sha256 == offer.Sha256 && DateTime.UtcNow < last.Again) return (sensor, sensor is null ? last.Message : null);
            try
            {
                var fresh = new LoadedSensor(await PackageAsync(offer, ct));
                Unload(offer.Id);
                _loaded[offer.Id] = fresh;
                _failed.Remove(offer.Id);
                log.Resolve(nameof(SensorHost), offer.Id);
                logger.LogInformation("Sensor {Name} {Version} geladen", offer.Id, offer.Version);
                return (fresh, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var tries = last.Sha256 == offer.Sha256 ? last.Tries + 1 : 1;
                var message = $"Sensor {offer.Id} {offer.Version} ließ sich nicht laden: {ex.Message}";
                _failed[offer.Id] = (offer.Sha256, message, DateTime.UtcNow.AddMinutes(Math.Min(60, 1 << Math.Min(tries - 1, 6))), tries,
                    ex is not (HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException) && UpdateSignature.CompareVersions(InventoryCollector.AgentVersion, offer.MinAgent) >= 0);
                logger.LogWarning("Sensor {Name} {Version} ließ sich nicht laden: {Message}", offer.Id, offer.Version, ex.Message);
                // Bis die neue Version da ist, misst die alte weiter.
                return (sensor, sensor is null ? message : null);
            }
        }
        finally { _gate.Release(); }
    }

    private void Unload(string id)
    {
        if (_loaded.Remove(id, out var old)) old.Unload();
    }

    internal static bool Verify(SensorOfferDto offer, string? publicKeyBase64)
    {
        if (string.IsNullOrEmpty(publicKeyBase64)) return false;
        try { return Ed25519.Verify(Convert.FromBase64String(publicKeyBase64), UpdateSignature.SensorPayload(offer.Id, offer.Version, offer.Sha256), Convert.FromBase64String(offer.Signature)); }
        catch (FormatException) { return false; }
    }

    private async Task<SensorPackage> PackageAsync(SensorOfferDto offer, CancellationToken ct)
    {
        if (UpdateSignature.CompareVersions(InventoryCollector.AgentVersion, offer.MinAgent) < 0) throw new SensorException($"Braucht mindestens Agent {offer.MinAgent}.");
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        if (!Verify(offer, state.UpdatePublicKey)) throw new SensorException("Die Signatur ist ungültig oder der Schlüssel des Servers unbekannt.");
        var package = SensorPackage.Open(await FileAsync(offer, state, ct));
        return package.Manifest.Id == offer.Id && package.Manifest.Version == offer.Version ? package : throw new SensorException("Der Server hat einen anderen Sensor geschickt.");
    }

    /// <summary>Aus dem Zwischenspeicher oder vom Server. Was die unterschriebene Prüfsumme nicht hat, kommt nicht durch.</summary>
    private async Task<byte[]> FileAsync(SensorOfferDto offer, AgentState state, CancellationToken ct)
    {
        var file = FileOf(offer.Id);
        bool Matches(byte[] zip) => string.Equals(SensorPackage.HashOf(zip), offer.Sha256, StringComparison.OrdinalIgnoreCase);
        if (File.Exists(file) && new FileInfo(file).Length <= SensorPackage.MaxBytes && await File.ReadAllBytesAsync(file, ct) is var stored && Matches(stored)) return stored;
        using var http = new HttpClient(certificateValidator.CreateHandler()) { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = SensorPackage.MaxBytes };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(state.ServerUrl), string.Format(AgentProtocol.SensorDownloadPathFormat, Uri.EscapeDataString(offer.Id), Uri.EscapeDataString(offer.Version))));
        request.Headers.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        request.Headers.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (!Matches(bytes)) throw new SensorException("Die Prüfsumme stimmt nicht.");
        Directory.CreateDirectory(Root);
        await File.WriteAllBytesAsync(file, bytes, ct);
        return bytes;
    }

    /// <summary>Nach „Jetzt testen“ mit einem Sensor, den sonst kein Check braucht.</summary>
    internal Task TidyAsync(CancellationToken ct) => WantAsync(_wanted, ct);
}
