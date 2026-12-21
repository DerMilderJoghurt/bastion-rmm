using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Agent.Remote;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Updates;

/// <summary>
/// Auto-Update: Der Server bietet eine neuere Version an, der Agent prüft die Ed25519-Signatur mit dem
/// gemerkten Server-Schlüssel, lädt das Paket, prüft SHA-256, testet die neue Programmdatei, tauscht sie aus
/// und startet sich neu. Laufende Sitzungs-Helfer enden dabei und kommen mit der nächsten Sitzung neu.
/// </summary>
public sealed class AgentUpdater(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    ServerCertificateValidator certificateValidator,
    IHostApplicationLifetime lifetime,
    ILogger<AgentUpdater> logger)
{
    public const string VersionCommand = "version";
    public const string RestartServiceCommand = "restart-service";
    public const string WindowsServiceName = "BastionAgent";

    /// <summary>Dieselbe Version wird höchstens so oft versucht, damit ein kaputtes Paket keine Neustart-Schleife auslöst.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    private int _running;

    private string UpdateDirectory => Path.Combine(options.Value.DataDirectory, "update");

    /// <summary>Merkt sich beim ersten Verbinden den öffentlichen Update-Schlüssel des Servers.</summary>
    public void PinServerKey(ServerInfoDto info)
    {
        var state = stateStore.Load();
        if (state is null || string.IsNullOrWhiteSpace(info.UpdatePublicKey)) return;
        if (state.UpdatePublicKey is null)
        {
            stateStore.Save(state with { UpdatePublicKey = info.UpdatePublicKey });
            logger.LogInformation("Update-Schlüssel des Servers gemerkt");
        }
        else if (state.UpdatePublicKey != info.UpdatePublicKey)
        {
            logger.LogWarning("Der Server meldet einen anderen Update-Schlüssel als gemerkt. Updates werden abgelehnt, " +
                              "bis der Agent neu installiert wird.");
        }
    }

    public void Offer(UpdateOfferDto offer)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try { await ApplyAsync(offer, lifetime.ApplicationStopping); }
            catch (Exception ex) { logger.LogWarning("Update auf {Version} fehlgeschlagen: {Message}", offer.Version, ex.Message); }
            finally { Interlocked.Exchange(ref _running, 0); }
        });
    }

    internal static bool VerifyOffer(UpdateOfferDto offer, string? publicKeyBase64)
    {
        if (string.IsNullOrEmpty(publicKeyBase64)) return false;
        try
        {
            return Ed25519.Verify(Convert.FromBase64String(publicKeyBase64),
                UpdateSignature.Payload(offer.RuntimeIdentifier, offer.Version, offer.Sha256),
                Convert.FromBase64String(offer.Signature));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private async Task ApplyAsync(UpdateOfferDto offer, CancellationToken ct)
    {
        var current = InventoryCollector.AgentVersion;
        if (!options.Value.AutoUpdate)
        {
            logger.LogInformation("Update auf {Version} verfügbar, Auto-Update ist abgeschaltet", offer.Version);
            return;
        }
        if (UpdateSignature.CompareVersions(offer.Version, current) <= 0) return;
        if (!string.Equals(offer.RuntimeIdentifier, RuntimeInformation.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("Update für {Rid} passt nicht zu dieser Plattform ({Own})", offer.RuntimeIdentifier, RuntimeInformation.RuntimeIdentifier);
            return;
        }

        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        if (!VerifyOffer(offer, state.UpdatePublicKey))
        {
            logger.LogWarning("Update auf {Version} abgelehnt: Signatur ungültig oder kein Schlüssel gemerkt", offer.Version);
            return;
        }

        var installed = Environment.ProcessPath;
        var exeName = OperatingSystem.IsWindows() ? "bastion-agent.exe" : "bastion-agent";
        if (installed is null || !string.Equals(Path.GetFileName(installed), exeName, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogInformation("Update auf {Version} übersprungen: Agent läuft nicht als installierte Programmdatei", offer.Version);
            return;
        }
        if (RecentlyAttempted(offer.Version)) return;
        RememberAttempt(offer.Version);

        logger.LogInformation("Aktualisiere Agent von {Old} auf {New}", current, offer.Version);
        Directory.CreateDirectory(UpdateDirectory);
        var package = Path.Combine(UpdateDirectory, "package");
        await DownloadAsync(state, offer, package, ct);

        var installDir = Path.GetDirectoryName(installed)!;
        var staged = Path.Combine(installDir, exeName + ".new");
        ExtractExecutable(package, exeName, staged);
        File.Delete(package);

        // Neue Datei einmal starten: sie muss laufen und die angekündigte Version melden.
        var reported = await RunVersionAsync(staged, ct);
        if (reported != offer.Version)
        {
            File.Delete(staged);
            throw new InvalidOperationException($"Neue Programmdatei meldet Version '{reported}' statt {offer.Version}.");
        }

        // Laufende Programmdateien lassen sich unter Windows und Unix umbenennen, aber nicht überschreiben.
        var old = installed + ".old";
        if (File.Exists(old)) File.Delete(old);
        File.Move(installed, old);
        try
        {
            File.Move(staged, installed);
        }
        catch
        {
            File.Move(old, installed);
            throw;
        }

        logger.LogInformation("Agent {Version} installiert, starte neu", offer.Version);
        if (OperatingSystem.IsWindows())
        {
            // Der Dienst beendet sich sauber; ein kurzer Hilfsprozess startet ihn danach wieder.
            Process.Start(new ProcessStartInfo(installed, [RestartServiceCommand, WindowsServiceName])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
        }
        // systemd (Restart=always) und launchd (KeepAlive) starten den Agent selbst neu.
        lifetime.StopApplication();
    }

    private async Task DownloadAsync(AgentState state, UpdateOfferDto offer, string target, CancellationToken ct)
    {
        using var http = new HttpClient(certificateValidator.CreateHandler()) { Timeout = TimeSpan.FromMinutes(10) };
        var url = new Uri(new Uri(state.ServerUrl), string.Format(AgentProtocol.UpdateDownloadPathFormat, offer.RuntimeIdentifier));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        request.Headers.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using (var file = File.Create(target))
        await using (var body = await response.Content.ReadAsStreamAsync(ct))
            await body.CopyToAsync(file, ct);

        await using var check = File.OpenRead(target);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct));
        if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(hash),
                System.Text.Encoding.ASCII.GetBytes(offer.Sha256.ToLowerInvariant())))
            throw new InvalidDataException("Prüfsumme des Pakets stimmt nicht.");
    }

    /// <summary>Holt nur die Programmdatei aus dem Paket (ZIP unter Windows, tar.gz sonst).</summary>
    internal static void ExtractExecutable(string package, string exeName, string target)
    {
        if (File.Exists(target)) File.Delete(target);
        if (exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(package);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.TrimStart('.', '/') == exeName)
                        ?? throw new InvalidDataException($"{exeName} fehlt im Paket.");
            entry.ExtractToFile(target);
            return;
        }

        using var gz = new GZipStream(File.OpenRead(package), CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
            if (entry.Name.TrimStart('.', '/') != exeName) continue;
            entry.ExtractToFile(target, overwrite: true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                             UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                             UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            return;
        }
        throw new InvalidDataException($"{exeName} fehlt im Paket.");
    }

    private static async Task<string> RunVersionAsync(string exe, CancellationToken ct)
    {
        using var process = Process.Start(new ProcessStartInfo(exe, [VersionCommand])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Neue Programmdatei startet nicht.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        return output.Trim();
    }

    private sealed record Attempt(string Version, DateTimeOffset Utc);

    private string AttemptFile => Path.Combine(UpdateDirectory, "attempt.json");

    private bool RecentlyAttempted(string version)
    {
        try
        {
            if (!File.Exists(AttemptFile)) return false;
            var attempt = JsonSerializer.Deserialize<Attempt>(File.ReadAllText(AttemptFile));
            if (attempt?.Version == version && DateTimeOffset.UtcNow - attempt.Utc < RetryAfter)
            {
                logger.LogInformation("Update auf {Version} wurde vor Kurzem schon versucht, nächster Versuch später", version);
                return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    private void RememberAttempt(string version)
    {
        Directory.CreateDirectory(UpdateDirectory);
        File.WriteAllText(AttemptFile, JsonSerializer.Serialize(new Attempt(version, DateTimeOffset.UtcNow)));
    }

    /// <summary>Nach dem Neustart: Reste des letzten Updates entfernen.</summary>
    public void CleanupAfterStart()
    {
        var installed = Environment.ProcessPath;
        if (installed is null) return;
        foreach (var leftover in new[] { installed + ".old", installed + ".new" })
        {
            try { if (File.Exists(leftover)) File.Delete(leftover); }
            catch (Exception ex) { logger.LogDebug("Konnte {File} nicht löschen: {Message}", leftover, ex.Message); }
        }
    }

    /// <summary>Hilfsmodus unter Windows: wartet, bis der Dienst gestoppt ist, und startet ihn wieder.</summary>
    public static int RestartWindowsService(string name)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        using var service = new System.ServiceProcess.ServiceController(name);
        try
        {
            service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(90));
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            return 1; // Dienstverwaltung startet ihn dann über die Wiederherstellungsoptionen
        }
        service.Start();
        return 0;
    }
}
