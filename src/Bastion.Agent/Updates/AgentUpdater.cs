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
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Updates;

/// <summary>
/// Auto-Update: Der Server bietet eine neuere Version an, der Agent prüft die Ed25519-Signatur mit dem
/// gemerkten Server-Schlüssel, lädt das Paket und prüft SHA-256. Dann läuft die neue Version neben der alten und muss sich am Server
/// anmelden können (ab 0.57.0, <see cref="AgentTrial"/>). Erst danach wird getauscht, und <see cref="UpdateGuard"/> holt die alte Version
/// zurück, wenn sich die neue nicht meldet. Laufende Sitzungs-Helfer enden dabei und kommen mit der nächsten Sitzung neu.
/// </summary>
public sealed class AgentUpdater(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    ServerCertificateValidator certificateValidator,
    IHostApplicationLifetime lifetime,
    UpdateGuard guard,
    Actions.UpdateManager installs,
    ILogger<AgentUpdater> logger)
{
    public const string VersionCommand = "version";
    /// <summary>Agents bis 0.56.0 rufen nach ihrem Update die neue Programmdatei damit auf. Muss bleiben, solange es solche gibt.</summary>
    public const string RestartServiceCommand = "restart-service";
    public const string WindowsServiceName = "BastionAgent";

    /// <summary>Pause vor dem nächsten Versuch mit derselben Version, damit ein kaputtes Paket keine Neustart-Schleife auslöst.</summary>
    internal static TimeSpan RetryAfter(int attempts) => attempts switch { <= 1 => TimeSpan.FromHours(1), 2 => TimeSpan.FromHours(6), _ => TimeSpan.FromHours(24) };

    /// <summary>Nach einem Abbruch der Übertragung lag es nicht am Paket.</summary>
    internal static readonly TimeSpan RetryTransfer = TimeSpan.FromMinutes(10);
    /// <summary>So lange dürfen Laden und Testen zusammen dauern.</summary>
    private static readonly TimeSpan PrepareLimit = TimeSpan.FromMinutes(30);
    /// <summary>So lange wartet der Tausch auf eine laufende Installation.</summary>
    private static readonly TimeSpan InstallLimit = TimeSpan.FromMinutes(20);

    /// <summary>Ein laufendes Update. <paramref name="Since"/> ist Uhrzeit, der Ruhezustand zählt also mit.</summary>
    private sealed class Run(string version, DateTimeOffset since)
    {
        public readonly string Version = version;
        public readonly DateTimeOffset Since = since;
        public readonly CancellationTokenSource Cancel = new();
        public Task Task = Task.CompletedTask;
        /// <summary>Ab hier wird getauscht, das lässt sich nicht mehr abbrechen.</summary>
        public volatile bool Installing;
        public volatile bool Replaced;
    }

    private readonly Lock _gate = new();
    private Run? _run;

    /// <summary>
    /// Darf ein neues Angebot das laufende Update ablösen? Von Hand nach zwei Minuten, sonst erst, wenn es viel zu lange dauert. Bis 0.71.0 blockierte ein
    /// hängender Download jedes weitere Update bis zum Neustart des Geräts.
    /// </summary>
    internal static bool Replaces(bool now, bool installing, TimeSpan running) => !installing && running > (now ? TimeSpan.FromMinutes(2) : PrepareLimit + TimeSpan.FromMinutes(5));

    /// <summary>Aktuelle Verbindung für Meldungen an den Server.</summary>
    public HubConnection? Server { private get; set; }

    private async Task ReportAsync(string version, string stage, string? message = null)
    {
        try
        {
            if (Server is { State: HubConnectionState.Connected } server)
                await server.InvokeAsync(nameof(IAgentHubServer.ReportAgentUpdate), new AgentUpdateReportDto(version, stage, message));
        }
        catch (Exception ex) { logger.LogDebug("Stand des Updates nicht gemeldet: {Message}", ex.Message); }
    }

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
        lock (_gate)
        {
            var before = _run;
            if (before is not null)
            {
                var running = DateTimeOffset.UtcNow - before.Since;
                if (!Replaces(offer.Now, before.Installing, running))
                {
                    logger.LogInformation("Angebot für {Version} übergangen: Das Update auf {Running} läuft schon seit {Minutes} Minuten", offer.Version, before.Version, (int)running.TotalMinutes);
                    return;
                }
                logger.LogWarning("Das Update auf {Running} läuft seit {Minutes} Minuten ohne Ergebnis und wird abgebrochen", before.Version, (int)running.TotalMinutes);
                before.Replaced = true;
                before.Cancel.Cancel();
            }
            var run = _run = new Run(offer.Version, DateTimeOffset.UtcNow);
            run.Task = Task.Run(() => RunAsync(offer, run, before?.Task));
        }
    }

    private async Task RunAsync(UpdateOfferDto offer, Run run, Task? before)
    {
        try
        {
            if (before is not null) await before.WaitAsync(TimeSpan.FromMinutes(1));
            await ApplyAsync(offer, run, lifetime.ApplicationStopping);
        }
        catch (Exception) when (run.Replaced) { }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) { logger.LogInformation("Update auf {Version} abgebrochen, weil der Agent endet", offer.Version); }
        catch (Exception ex)
        {
            var message = ex is OperationCanceledException ? $"Laden und Testen dauerten länger als {PrepareLimit.TotalMinutes:0} Minuten." : ex.Message;
            logger.LogWarning("Update auf {Version} fehlgeschlagen: {Message}", offer.Version, message);
            await ReportAsync(offer.Version, AgentUpdateStage.Failed, message);
        }
        finally
        {
            lock (_gate) if (_run == run) _run = null;
        }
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

    private async Task ApplyAsync(UpdateOfferDto offer, Run run, CancellationToken stopping)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping, run.Cancel.Token);
        limit.CancelAfter(PrepareLimit);
        var ct = limit.Token;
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
        if (!offer.Now && RecentlyAttempted(offer.Version)) return;
        RememberAttempt(offer.Version);

        logger.LogInformation("Aktualisiere Agent von {Old} auf {New}", current, offer.Version);
        await ReportAsync(offer.Version, AgentUpdateStage.Downloading);
        Directory.CreateDirectory(UpdateDirectory);
        var package = Path.Combine(UpdateDirectory, "package");
        try { await DownloadAsync(state, offer, package, ct); }
        catch (Exception ex) when (ex is TimeoutException or HttpRequestException or IOException or OperationCanceledException)
        {
            RememberAttempt(offer.Version, transfer: true);
            throw;
        }

        var installDir = Path.GetDirectoryName(installed)!;
        var staged = Path.Combine(installDir, exeName + ".new");
        ExtractExecutable(package, exeName, staged);
        File.Delete(package);

        // Neue Datei neben der laufenden starten: Sie muss die angekündigte Version melden und selbst zum Server kommen.
        await ReportAsync(offer.Version, AgentUpdateStage.Testing);
        var reported = await RunVersionAsync(staged, ct);
        if (reported != offer.Version)
        {
            File.Delete(staged);
            throw new InvalidOperationException($"Neue Programmdatei meldet Version '{reported}' statt {offer.Version}.");
        }
        logger.LogInformation("Neue Version {Version} startet, teste ihre Verbindung zum Server", reported);
        if (await AgentTrial.RunOtherAsync(staged, ct) is { } error)
        {
            File.Delete(staged);
            throw new InvalidOperationException($"Test neben der laufenden Version nicht bestanden: {error}");
        }

        logger.LogInformation("Probeverbindung von {Version} bestanden, tausche die Programmdatei", offer.Version);
        // Der Neustart des Dienstes risse eine laufende Installation mit. Was noch wartet, macht die neue Version weiter.
        try
        {
            if (!await installs.HoldInstallsAsync(InstallLimit, ct)) throw new InvalidOperationException("Auf dem Gerät läuft noch eine Installation. Das Update folgt später.");
        }
        catch
        {
            installs.ReleaseInstalls();
            File.Delete(staged);
            throw;
        }
        await ReportAsync(offer.Version, AgentUpdateStage.Installing);
        // Wer das Update ablösen will, muss sich vorher entscheiden: Der Tausch läuft zu Ende.
        lock (_gate)
        {
            if (ct.IsCancellationRequested) installs.ReleaseInstalls();
            ct.ThrowIfCancellationRequested();
            run.Installing = true;
        }
        ct = stopping;
        // Der Tausch kommt zuletzt: .NET lädt Teile der Programmdatei bei Bedarf nach und fände danach die neue an ihrer Stelle.
        // Der Wächter läuft aus demselben Grund aus einer eigenen Kopie.
        var previous = UpdateGuard.PreviousOf(installed);
        var old = installed + ".old";
        File.Delete(old);
        File.Copy(installed, previous, overwrite: true);
        guard.Begin(new UpdateProbation(current, offer.Version, installed, DateTimeOffset.UtcNow));
        try
        {
            await guard.StartAsync(previous, ct);
            // Laufende Programmdateien lassen sich unter Windows und Unix umbenennen, aber nicht überschreiben.
            File.Move(installed, old);
            try { File.Move(staged, installed); }
            catch
            {
                File.Move(old, installed);
                throw;
            }
        }
        catch
        {
            guard.Confirm();
            installs.ReleaseInstalls();
            throw;
        }

        logger.LogInformation("Agent {Version} installiert, starte neu", offer.Version);
        // Unter Windows startet der Wächter den Dienst, sobald dieser hier beendet ist.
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
        var watch = Stopwatch.StartNew();
        var bytes = await Platform.Download.SaveAsync(http, request, target, TimeSpan.FromMinutes(20), ct);
        logger.LogInformation("Paket {Version} geladen, {Size:0.0} MB in {Seconds:0} Sekunden", offer.Version, bytes / 1_048_576.0, watch.Elapsed.TotalSeconds);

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
        using var process = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(exe, [VersionCommand])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Neue Programmdatei startet nicht.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return output.Trim();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("Die neue Programmdatei antwortet nicht."); }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private sealed record Attempt(string Version, DateTimeOffset Utc, int Count = 1, bool Transfer = false);

    private string AttemptFile => Path.Combine(UpdateDirectory, "attempt.json");

    private Attempt? LastAttempt(string version)
    {
        try
        {
            var attempt = File.Exists(AttemptFile) ? JsonSerializer.Deserialize<Attempt>(File.ReadAllText(AttemptFile)) : null;
            return attempt?.Version == version ? attempt : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    private bool RecentlyAttempted(string version)
    {
        if (LastAttempt(version) is not { } attempt) return false;
        var next = attempt.Utc + (attempt.Transfer ? RetryTransfer : RetryAfter(attempt.Count));
        if (DateTimeOffset.UtcNow >= next) return false;
        logger.LogInformation("Update auf {Version} wurde um {At} schon versucht, nächster Versuch frühestens {Next}", version, attempt.Utc.ToLocalTime().ToString("HH:mm"), next.ToLocalTime().ToString("dd.MM. HH:mm"));
        return true;
    }

    /// <param name="transfer">Der eben gezählte Versuch scheiterte schon beim Laden und zählt nicht als Versuch mit diesem Paket.</param>
    private void RememberAttempt(string version, bool transfer = false)
    {
        Directory.CreateDirectory(UpdateDirectory);
        File.WriteAllText(AttemptFile, JsonSerializer.Serialize(new Attempt(version, DateTimeOffset.UtcNow, Math.Max(0, (LastAttempt(version)?.Count ?? 0) + (transfer ? -1 : 1)), transfer)));
    }

    /// <summary>Beim Start: Reste früherer Updates entfernen. Ist diese Version noch auf Probe, muss der Wächter laufen (z. B. nach einem Neustart des Geräts).</summary>
    public void AfterStart()
    {
        if (Environment.ProcessPath is not { } installed) return;
        var probation = guard.Probation;
        if (probation is not null && probation.To != InventoryCollector.AgentVersion)
        {
            guard.Confirm(); // von Hand installiert oder schon zurückgetauscht
            probation = null;
        }
        var previous = UpdateGuard.PreviousOf(installed);
        if (probation is not null && File.Exists(previous) && !guard.IsRunning)
            _ = Task.Run(async () =>
            {
                try { await guard.StartAsync(previous, lifetime.ApplicationStopping); }
                catch (Exception ex) { logger.LogWarning("Wächter für das Update nicht gestartet: {Message}", ex.Message); }
            });
        Delete(installed + ".old", installed + ".new", installed + ".failed");
        if (probation is null) Delete(previous);
    }

    /// <summary>Verbindung steht und das Inventar ist abgeliefert: Die neue Version hat übernommen, die alte kann weg.</summary>
    public async Task ConnectedAsync(CancellationToken ct)
    {
        if (guard.Result is { } result)
        {
            await ReportAsync(result.Version, result.Stage, result.Message);
            guard.ResultReported();
        }
        if (guard.Probation is not { } probation || probation.To != InventoryCollector.AgentVersion) return;
        guard.Confirm();
        logger.LogInformation("Agent {Version} hat übernommen, {From} wird entfernt", probation.To, probation.From);
        await ReportAsync(probation.To, AgentUpdateStage.Done);
        // Der Wächter läuft noch einen Augenblick aus dieser Datei. Klappt es hier nicht, räumt der nächste Start auf.
        for (var i = 0; i < 10 && guard.IsRunning; i++) await Task.Delay(1000, ct);
        Delete(UpdateGuard.PreviousOf(probation.Installed));
    }

    private void Delete(params string[] files)
    {
        foreach (var file in files)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("Konnte {File} nicht löschen: {Message}", file, ex.Message); }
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
