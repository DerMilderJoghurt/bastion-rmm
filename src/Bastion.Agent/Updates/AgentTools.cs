using System.IO.Compression;
using System.Security.Cryptography;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Updates;

/// <summary>
/// Wo die Zusatzprogramme liegen: <c>tools/&lt;name&gt;/&lt;version&gt;/</c> neben dem Agent, die aktive Version steht
/// in <c>tools/&lt;name&gt;/current</c>. Mehrere Versionen nebeneinander, damit ein laufendes Programm
/// (z. B. ffmpeg in einer Fernwartung) beim Aktualisieren nicht im Weg ist. Beim Entfernen des Agents gehen sie mit.
/// </summary>
public static class AgentToolPaths
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "tools");

    /// <summary>Pfad zu einer Datei des aktiven Zusatzprogramms, z. B. ("pwsh", "pwsh.exe"), oder null.</summary>
    public static string? Find(string name, string file)
    {
        try
        {
            var dir = CurrentDirectory(name);
            if (dir is null) return null;
            var path = Path.Combine(dir, file);
            return File.Exists(path) ? path : null;
        }
        catch (Exception) { return null; }
    }

    public static string? CurrentVersion(string name)
    {
        try
        {
            var marker = Path.Combine(Root, name, "current");
            return File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Woher die aktive Version kam, siehe <see cref="ToolStateDto"/>. Unbekannt bei Installationen vor 0.84.0.</summary>
    public static string? CurrentSource(string name)
    {
        try
        {
            var file = Path.Combine(Root, name, "source");
            return File.Exists(file) && File.ReadAllText(file).Trim() is ToolStateDto.Internet or ToolStateDto.Server ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception) { return null; }
    }

    internal static string? CurrentDirectory(string name)
        => CurrentVersion(name) is { Length: > 0 } v ? Path.Combine(Root, name, DirectoryName(v)) : null;

    internal static string DirectoryName(string version)
        => new(version.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
}

/// <summary>
/// Holt Zusatzprogramme (portable PowerShell 7, ffmpeg) im Hintergrund, wenn sie fehlen oder veraltet sind. Ab 0.84.0 zuerst direkt beim Herausgeber und nur, wenn das nicht geht,
/// vom Server. Version, Prüfsumme und Ed25519-Signatur kommen immer vom Server, wie beim Agent-Update.
/// Aktiv wird eine Version erst, wenn sie auf diesem Gerät startet. Updates warten, solange eine Fernwartung läuft.
/// </summary>
public sealed class AgentToolInstaller(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    ServerCertificateValidator certificateValidator,
    IHostApplicationLifetime lifetime,
    Interface.ActiveRemoteSessions remote,
    Remote.Background.BackgroundHost background,
    Bastion.Agent.Actions.LogBuffer log,
    ILogger<AgentToolInstaller> logger)
{
    private static readonly string[] WindowsTools = [ToolSources.PowerShell, ToolSources.Ffmpeg];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Version, string Message, DateTimeOffset At)> _failed = new();
    private volatile IReadOnlyList<ToolOfferDto> _later = [];
    private int _waiting;
    private volatile Func<IReadOnlyList<ToolStateDto>, Task>? _report;

    private bool RemoteRunning => remote.Any || background.Any;

    /// <summary>Meldet dem Server ab jetzt, was auf dem Gerät liegt, und zwar gleich einmal.</summary>
    public Task ConnectedAsync(Func<IReadOnlyList<ToolStateDto>, Task> report)
    {
        _report = report;
        return ReportAsync();
    }

    private async Task ReportAsync()
    {
        // Nur Windows bekommt diese Programme vom Server.
        if (!OperatingSystem.IsWindows() || _report is not { } report) return;
        try
        {
            await report([.. WindowsTools.Select(name => new ToolStateDto(name, AgentToolPaths.CurrentDirectory(name) is { } dir && Directory.Exists(dir) ? AgentToolPaths.CurrentVersion(name) : null, AgentToolPaths.CurrentSource(name),
                _failed.TryGetValue(name, out var f) ? f.Version : null, f.Message, name == ToolSources.PowerShell ? OwnPowerShell() : null))]);
        }
        catch (Exception ex) { logger.LogDebug("Stand der Zusatzprogramme nicht gemeldet: {Message}", ex.Message); }
    }

    /// <summary>Version eines selbst installierten PowerShell 7, etwa per Installer oder WinGet.</summary>
    private static string? OwnPowerShell()
    {
        if (Channels.ShellChannel.FindSystemPwsh() is not { } path) return null;
        try { return CleanVersion(System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "7"; }
    }

    /// <summary>„7.6.11 SHA: …“ steht so in der Datei, gebraucht wird nur die Nummer.</summary>
    internal static string CleanVersion(string? text)
        => new string([.. (text ?? "").TakeWhile(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')]) is { Length: > 0 and <= 32 } version ? version : "7";

    public void Offer(IReadOnlyList<ToolOfferDto> offers)
    {
        // PowerShell 7 und ffmpeg braucht nur Windows.
        if (!OperatingSystem.IsWindows()) offers = [.. offers.Where(o => o.Name == "connect")];
        if (RemoteRunning && offers.Where(o => IsUpdate(o, AgentToolPaths.CurrentVersion(o.Name))).ToList() is { Count: > 0 } updates)
        {
            offers = [.. offers.Except(updates)];
            Postpone(updates);
        }
        if (offers.Count == 0) return;
        _ = Task.Run(async () =>
        {
            // „connect“ wird auf Wunsch geladen und wartet, statt wegen eines laufenden Downloads auszufallen.
            if (!await _gate.WaitAsync(offers.Any(o => o.Name == "connect" || o.Now) ? TimeSpan.FromMinutes(30) : TimeSpan.Zero)) return;
            var before = _failed.ToDictionary();
            var changed = false;
            try
            {
                foreach (var offer in offers)
                {
                    try
                    {
                        var installed = AgentToolPaths.CurrentVersion(offer.Name);
                        if (!await InstallAsync(offer, lifetime.ApplicationStopping)) continue;
                        _failed.TryRemove(offer.Name, out _);
                        log.Resolve(nameof(AgentToolInstaller), offer.Name);
                        changed |= installed != AgentToolPaths.CurrentVersion(offer.Name);
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex)
                    {
                        _failed[offer.Name] = (offer.Version, ex.Message, DateTimeOffset.UtcNow);
                        logger.LogWarning("Zusatzprogramm {Name} {Version} ließ sich nicht einrichten: {Message}", offer.Name, offer.Version, ex.Message);
                    }
                }
            }
            finally { _gate.Release(); }
            if (changed || before.Count != _failed.Count || _failed.Any(f => !before.TryGetValue(f.Key, out var old) || old != f.Value)) await ReportAsync();
        });
    }

    /// <summary>Fehlt das Programm noch, stört das Einrichten keine Fernwartung. Ein Update wartet auf ihr Ende.</summary>
    internal static bool IsUpdate(ToolOfferDto offer, string? installed) => offer.Name != "connect" && installed is not null && installed != offer.Version;

    /// <summary>Hebt Updates auf, bis keine Fernwartung mehr läuft. Ein neueres Angebot ersetzt das ältere.</summary>
    private void Postpone(IReadOnlyList<ToolOfferDto> updates)
    {
        _later = updates;
        if (Interlocked.Exchange(ref _waiting, 1) == 1) return;
        logger.LogInformation("Updates der Zusatzprogramme warten, bis die Fernwartung beendet ist");
        _ = Task.Run(async () =>
        {
            try { while (RemoteRunning) await Task.Delay(TimeSpan.FromSeconds(30), lifetime.ApplicationStopping); }
            catch (OperationCanceledException) { return; }
            finally { Volatile.Write(ref _waiting, 0); }
            Offer(_later);
        });
    }

    internal static bool Wanted(ToolOfferDto offer, string? installedVersion)
    {
        if (offer.Name is not ("pwsh" or "ffmpeg" or "connect")) return false;
        if (installedVersion == offer.Version) return false;
        if (offer.Name == "connect" && !OperatingSystem.IsWindows() && !Channels.UnixLinks.HasDesktop()) return false;
        // PowerShell 7 nur, wenn es nicht schon (z. B. per Installer) auf dem Gerät ist.
        if (offer.Name == "pwsh" && Channels.ShellChannel.FindSystemPwsh() is not null) return false;
        return true;
    }

    internal static bool Verify(ToolOfferDto offer, string? publicKeyBase64) => Verify(offer, offer.Sha256, offer.Signature, publicKeyBase64);

    private static bool Verify(ToolOfferDto offer, string sha256, string signature, string? publicKeyBase64)
    {
        if (string.IsNullOrEmpty(publicKeyBase64)) return false;
        try
        {
            return Ed25519.Verify(Convert.FromBase64String(publicKeyBase64),
                UpdateSignature.ToolPayload(offer.Name, offer.RuntimeIdentifier, offer.Version, sha256),
                Convert.FromBase64String(signature));
        }
        catch (FormatException) { return false; }
    }

    /// <summary>Die Adresse im Internet, wenn es die offizielle ist und der Server ihre Prüfsumme unterschrieben hat.</summary>
    internal static ToolSourceDto? OfficialSource(ToolOfferDto offer, string? publicKeyBase64)
        => offer.Source is { } source && ToolSources.IsOfficial(offer.Name, source.Url) && Verify(offer, source.Sha256, source.Signature, publicKeyBase64) ? source : null;

    /// <returns>false, wenn nach einem Fehler noch gewartet wird.</returns>
    private async Task<bool> InstallAsync(ToolOfferDto offer, CancellationToken ct)
    {
        var toolRoot = Path.Combine(AgentToolPaths.Root, offer.Name);
        var target = Path.Combine(toolRoot, AgentToolPaths.DirectoryName(offer.Version));
        if (!Wanted(offer, AgentToolPaths.CurrentVersion(offer.Name)))
        {
            if (AgentToolPaths.CurrentVersion(offer.Name) == offer.Version) CleanUp(toolRoot, target);
            return true;
        }
        if (offer.Name != "connect" && !offer.Now && _failed.TryGetValue(offer.Name, out var failed) && failed.Version == offer.Version && DateTimeOffset.UtcNow - failed.At < TimeSpan.FromHours(6)) return false;
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        if (!Verify(offer, state.UpdatePublicKey))
            throw new InvalidDataException("Signatur ungültig oder Server-Schlüssel unbekannt.");

        Directory.CreateDirectory(toolRoot);
        var zip = Path.Combine(options.Value.DataDirectory, $"tool-{offer.Name}.zip");
        var staging = target + ".neu";
        string from;
        try
        {
            from = await LoadAsync(offer, OfficialSource(offer, state.UpdatePublicKey), source => FromInternetAsync(source, zip, ct), () => FromServerAsync(state, offer, zip, ct), logger, ct);
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Extract(offer.Name, zip, staging);
            if (ToolSources.Program(offer.Name) is { } program) await TryAsync(Path.Combine(staging, program), offer.Name == ToolSources.Ffmpeg ? "-version" : "-v", ct);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(staging, target);
            await File.WriteAllTextAsync(Path.Combine(toolRoot, "current"), offer.Version, ct);
            await File.WriteAllTextAsync(Path.Combine(toolRoot, "source"), from, ct);
        }
        finally
        {
            try { File.Delete(zip); } catch (Exception) { }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception) { }
        }
        logger.LogInformation("Zusatzprogramm {Name} {Version} eingerichtet, geladen {From}", offer.Name, offer.Version, from == ToolStateDto.Internet ? "aus dem Internet" : "vom Server");
        CleanUp(toolRoot, target);
        return true;
    }

    /// <summary>Alte Versionen löschen. Was noch läuft, bleibt bis zum nächsten Mal liegen.</summary>
    private void CleanUp(string toolRoot, string target)
    {
        // Eine laufende Fernwartung kann sich das alte ffmpeg schon ausgesucht haben und startet es erst später.
        if (RemoteRunning || !Directory.Exists(toolRoot)) return;
        foreach (var dir in Directory.GetDirectories(toolRoot))
            if (!string.Equals(dir, target, StringComparison.OrdinalIgnoreCase)) Remove(dir);
    }

    /// <summary>
    /// Erst umbenennen: Unter Windows geht das nicht, solange ein Programm daraus läuft. Direktes Löschen nähme einer offenen PowerShell sonst die Module weg, die sie noch nicht geladen hat.
    /// </summary>
    internal static void Remove(string dir)
    {
        try
        {
            var gone = dir.EndsWith(".alt", StringComparison.Ordinal) ? dir : dir + ".alt";
            if (gone != dir)
            {
                if (Directory.Exists(gone)) Directory.Delete(gone, true);
                Directory.Move(dir, gone);
            }
            Directory.Delete(gone, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Zuerst aus dem Internet, bei jedem Fehler dort vom Server.</summary>
    /// <returns>Woher das Paket am Ende kam.</returns>
    internal static async Task<string> LoadAsync(ToolOfferDto offer, ToolSourceDto? source, Func<ToolSourceDto, Task> internet, Func<Task> server, ILogger logger, CancellationToken ct)
    {
        if (source is not null)
        {
            try
            {
                logger.LogInformation("Lade Zusatzprogramm {Name} {Version} ({Size} MB) von {Url}", offer.Name, offer.Version, source.SizeBytes / 1_048_576, source.Url);
                await internet(source);
                return ToolStateDto.Internet;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogInformation("{Name} kam nicht aus dem Internet ({Message}), der Server liefert es", offer.Name, ex.Message); }
        }
        logger.LogInformation("Lade Zusatzprogramm {Name} {Version} ({Size} MB) vom Server", offer.Name, offer.Version, offer.SizeBytes / 1_048_576);
        await server();
        return ToolStateDto.Server;
    }

    /// <summary>Entpackt, was Bastion braucht. .NET lehnt Pfade außerhalb des Ziels ab.</summary>
    internal static void Extract(string name, string zip, string target)
    {
        if (name != ToolSources.Ffmpeg) { ZipFile.ExtractToDirectory(zip, target); return; }
        Directory.CreateDirectory(target);
        using var archive = ZipFile.OpenRead(zip);
        foreach (var entry in archive.Entries)
            if (ToolSources.Keep(name, entry.FullName) is { Length: > 0 } file && file == Path.GetFileName(file)) entry.ExtractToFile(Path.Combine(target, file), overwrite: true);
    }

    /// <summary>Startet das Programm einmal. Fehlt ihm etwas oder blockiert es ein Virenschutz, bleibt die alte Version aktiv.</summary>
    internal static async Task TryAsync(string program, string argument, CancellationToken ct)
    {
        if (!File.Exists(program)) throw new InvalidDataException($"Im Paket fehlt {Path.GetFileName(program)}.");
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, argument)
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(program) })!;
            _ = p.StandardOutput.ReadToEndAsync(ct);
            _ = p.StandardError.ReadToEndAsync(ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(2)); // der erste Start dauert, wenn ein Virenschutz alles prüft
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch (Exception) { }
                ct.ThrowIfCancellationRequested();
                throw new InvalidDataException($"{Path.GetFileName(program)} startet auf diesem Gerät nicht (keine Antwort nach 2 Minuten).");
            }
            if (p.ExitCode != 0) throw new InvalidDataException($"{Path.GetFileName(program)} startet auf diesem Gerät nicht (Code 0x{p.ExitCode:X}).");
        }
        catch (System.ComponentModel.Win32Exception ex) { throw new InvalidDataException($"{Path.GetFileName(program)} startet auf diesem Gerät nicht: {ex.Message}", ex); }
    }

    private static async Task FromInternetAsync(ToolSourceDto source, string target, CancellationToken ct)
    {
        // Sperrt eine Firewall das Internet stumm, soll der Weg über den Server nicht erst nach Minuten beginnen.
        using var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BastionRMM");
        using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
        await Platform.Download.SaveAsync(http, request, target, TimeSpan.FromMinutes(60), ct);
        await CheckAsync(target, source.Sha256, ct);
    }

    private async Task FromServerAsync(AgentState state, ToolOfferDto offer, string target, CancellationToken ct)
    {
        using var http = new HttpClient(certificateValidator.CreateHandler()) { Timeout = TimeSpan.FromMinutes(30) };
        var url = new Uri(new Uri(state.ServerUrl), string.Format(AgentProtocol.ToolDownloadPathFormat,
            Uri.EscapeDataString(offer.Name), Uri.EscapeDataString(offer.RuntimeIdentifier)) + "?version=" + Uri.EscapeDataString(offer.Version));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        request.Headers.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        await Platform.Download.SaveAsync(http, request, target, TimeSpan.FromMinutes(60), ct);
        await CheckAsync(target, offer.Sha256, ct);
    }

    internal static async Task CheckAsync(string file, string sha256, CancellationToken ct)
    {
        await using var check = File.OpenRead(file);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct));
        if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(hash), System.Text.Encoding.ASCII.GetBytes(sha256.ToLowerInvariant())))
            throw new InvalidDataException("Prüfsumme stimmt nicht.");
    }
}
