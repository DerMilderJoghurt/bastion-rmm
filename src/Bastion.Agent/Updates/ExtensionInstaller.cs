using System.Security.Cryptography;
using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Services;
using Bastion.Extensions;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Updates;

/// <summary>
/// Holt die Erweiterungen, die der Server eingeschaltet hat, und lädt sie (ab 0.69.0, nur Windows). Der Server ist nur der Bote: Geladen
/// wird allein, was der Herausgeber signiert hat. Vor der ersten Nachricht des Servers bleibt alles aus.
/// </summary>
public sealed class ExtensionInstaller(IOptions<AgentOptions> options, AgentStateStore stateStore, ServerCertificateValidator certificateValidator,
    UpdateManager updates, PackageSetup packages, LogBuffer log, ILogger<ExtensionInstaller> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile IReadOnlyList<ExtensionStatusDto> _errors = [];
    /// <summary>Geprüfte Erweiterungen, die nur eine Paketquelle mitbringen.</summary>
    private volatile IReadOnlyList<ExtensionPackage> _repositories = [];
    private IReadOnlyList<ExtensionOfferDto> _wanted = [];
    private int _round;

    private string Root => Path.Combine(options.Value.DataDirectory, "extensions");

    /// <summary>Stand für das Inventar; null, solange es keine Erweiterung gibt.</summary>
    public IReadOnlyList<ExtensionStatusDto>? Status()
    {
        List<ExtensionStatusDto> list = [.. PackageSources.Extensions.Select(s => s.Status), .. _repositories.Select(r => new ExtensionStatusDto(r.Manifest.Id, r.Manifest.Version, null)), .. _errors];
        return list.Count > 0 ? list : null;
    }

    public void Apply(IReadOnlyList<ExtensionOfferDto>? offers, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || offers is null) return;
        _wanted = offers;
        var round = Interlocked.Increment(ref _round);
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await _gate.WaitAsync(ct);
                // Kam inzwischen eine neuere Nachricht, gilt nur noch die.
                try { if (round != Volatile.Read(ref _round) || await SyncAsync(_wanted, ct)) return; }
                finally { _gate.Release(); }
                await Task.Delay(TimeSpan.FromMinutes(1 << attempt), ct);
            }
        }, ct);
    }

    /// <returns>false, wenn etwas nicht geholt werden konnte.</returns>
    private async Task<bool> SyncAsync(IReadOnlyList<ExtensionOfferDto> offers, CancellationToken ct)
    {
        var before = PackageSources.Extensions;
        var active = new List<PackageSource>();
        var repositories = new List<ExtensionPackage>();
        var errors = new List<ExtensionStatusDto>();
        var complete = true;
        foreach (var offer in offers.Where(o => ExtensionPackage.IsId(o.Id)).DistinctBy(o => o.Id))
        {
            if (before.FirstOrDefault(s => s.Id == offer.Id && s.Sha256 == offer.Sha256) is { } same) { active.Add(same); continue; }
            if (_repositories.FirstOrDefault(r => r.Manifest.Id == offer.Id && r.Sha256 == offer.Sha256) is { } kept) { repositories.Add(kept); continue; }
            try
            {
                if (UpdateSignature.CompareVersions(InventoryCollector.AgentVersion, offer.MinAgent) < 0) throw new ExtensionException($"Braucht mindestens Agent {offer.MinAgent}.");
                var package = ExtensionPackage.Open(await FileAsync(offer, ct));
                if (package.Manifest.Id != offer.Id) throw new ExtensionException("Der Server hat eine andere Erweiterung geschickt.");
                if (package.Manifest.Kind == ExtensionPackage.RepositoryKind) repositories.Add(package);
                else active.Add(PackageSource.Load(package, Path.Combine(Root, offer.Id)));
                logger.LogInformation("Erweiterung {Name} {Version} geladen", package.Manifest.Name, package.Manifest.Version);
                log.Resolve(nameof(ExtensionInstaller), offer.Id);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                if (ex is not ExtensionException) complete = false;
                logger.LogWarning("Erweiterung {Name} {Version} ließ sich nicht laden: {Message}", offer.Id, offer.Version, ex.Message);
                errors.Add(new ExtensionStatusDto(offer.Id, null, null, ex.Message.Length > 300 ? ex.Message[..300] : ex.Message));
            }
        }
        var changed = !before.SequenceEqual(active) || !errors.SequenceEqual(_errors);
        PackageSources.Extensions = active;
        var added = !repositories.SequenceEqual(_repositories);
        _repositories = repositories;
        _errors = errors;
        CleanUp(offers);
        if (added) packages.Signed(repositories.ToDictionary(r => r.Manifest.Id, r => r.Manifest.Repository!));
        if (changed) updates.SourcesChanged();
        return complete;
    }

    private string FileOf(string id) => Path.Combine(Root, id + ".bastion-addon");

    /// <summary>Aus dem Zwischenspeicher oder vom Server. Die Signatur prüft danach <see cref="ExtensionPackage.Open"/>.</summary>
    private async Task<byte[]> FileAsync(ExtensionOfferDto offer, CancellationToken ct)
    {
        var file = FileOf(offer.Id);
        if (File.Exists(file) && new FileInfo(file).Length <= ExtensionPackage.MaxBytes && await File.ReadAllBytesAsync(file, ct) is var stored && Matches(stored, offer)) return stored;
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        using var http = new HttpClient(certificateValidator.CreateHandler()) { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = ExtensionPackage.MaxBytes };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(state.ServerUrl), string.Format(AgentProtocol.ExtensionDownloadPathFormat, Uri.EscapeDataString(offer.Id))));
        request.Headers.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        request.Headers.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (!Matches(bytes, offer)) throw new InvalidDataException("Die Prüfsumme stimmt nicht.");
        Directory.CreateDirectory(Root);
        await File.WriteAllBytesAsync(file, bytes, ct);
        return bytes;
    }

    private static bool Matches(byte[] file, ExtensionOfferDto offer)
        => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(file))), Encoding.ASCII.GetBytes(offer.Sha256.ToLowerInvariant()));

    /// <summary>Entfernt, was nicht mehr eingeschaltet ist. Die Paketverwaltung selbst bleibt auf dem Gerät.</summary>
    private void CleanUp(IReadOnlyList<ExtensionOfferDto> offers)
    {
        if (!Directory.Exists(Root)) return;
        var keep = offers.Select(o => o.Id).ToHashSet();
        try
        {
            foreach (var file in Directory.GetFiles(Root, "*.bastion-addon")) if (!keep.Contains(Path.GetFileNameWithoutExtension(file))) File.Delete(file);
            foreach (var dir in Directory.GetDirectories(Root)) if (!keep.Contains(Path.GetFileName(dir))) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("Reste einer Erweiterung nicht gelöscht: {Message}", ex.Message); }
    }
}
