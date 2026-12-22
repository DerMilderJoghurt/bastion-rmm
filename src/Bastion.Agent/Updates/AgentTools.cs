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

    internal static string? CurrentDirectory(string name)
        => CurrentVersion(name) is { Length: > 0 } v ? Path.Combine(Root, name, DirectoryName(v)) : null;

    internal static string DirectoryName(string version)
        => new(version.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());
}

/// <summary>
/// Holt Zusatzprogramme (portable PowerShell 7, ffmpeg) im Hintergrund vom Server, wenn sie fehlen oder veraltet
/// sind. Prüft Ed25519-Signatur und SHA-256 wie beim Agent-Update.
/// </summary>
public sealed class AgentToolInstaller(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    ServerCertificateValidator certificateValidator,
    IHostApplicationLifetime lifetime,
    Bastion.Agent.Actions.LogBuffer log,
    ILogger<AgentToolInstaller> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, DateTimeOffset> _failed = [];

    public void Offer(IReadOnlyList<ToolOfferDto> offers)
    {
        // PowerShell 7 und ffmpeg braucht nur Windows.
        if (!OperatingSystem.IsWindows()) offers = [.. offers.Where(o => o.Name == "connect")];
        if (offers.Count == 0) return;
        _ = Task.Run(async () =>
        {
            // „connect“ wird auf Wunsch geladen und wartet, statt wegen eines laufenden Downloads auszufallen.
            if (!await _gate.WaitAsync(offers.Any(o => o.Name == "connect") ? TimeSpan.FromMinutes(30) : TimeSpan.Zero)) return;
            try
            {
                foreach (var offer in offers)
                {
                    try { if (await InstallAsync(offer, lifetime.ApplicationStopping)) log.Resolve(nameof(AgentToolInstaller), offer.Name); }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex)
                    {
                        _failed[offer.Name + offer.Version] = DateTimeOffset.UtcNow;
                        logger.LogWarning("Zusatzprogramm {Name} {Version} ließ sich nicht einrichten: {Message}", offer.Name, offer.Version, ex.Message);
                    }
                }
            }
            finally { _gate.Release(); }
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

    internal static bool Verify(ToolOfferDto offer, string? publicKeyBase64)
    {
        if (string.IsNullOrEmpty(publicKeyBase64)) return false;
        try
        {
            return Ed25519.Verify(Convert.FromBase64String(publicKeyBase64),
                UpdateSignature.ToolPayload(offer.Name, offer.RuntimeIdentifier, offer.Version, offer.Sha256),
                Convert.FromBase64String(offer.Signature));
        }
        catch (FormatException) { return false; }
    }

    /// <returns>false, wenn nach einem Fehler noch gewartet wird.</returns>
    private async Task<bool> InstallAsync(ToolOfferDto offer, CancellationToken ct)
    {
        if (!Wanted(offer, AgentToolPaths.CurrentVersion(offer.Name))) return true;
        if (offer.Name != "connect" && _failed.TryGetValue(offer.Name + offer.Version, out var when) && DateTimeOffset.UtcNow - when < TimeSpan.FromHours(6)) return false;
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        if (!Verify(offer, state.UpdatePublicKey))
            throw new InvalidDataException("Signatur ungültig oder Server-Schlüssel unbekannt.");

        var toolRoot = Path.Combine(AgentToolPaths.Root, offer.Name);
        Directory.CreateDirectory(toolRoot);
        var zip = Path.Combine(options.Value.DataDirectory, $"tool-{offer.Name}.zip");
        var target = Path.Combine(toolRoot, AgentToolPaths.DirectoryName(offer.Version));
        var staging = target + ".neu";
        logger.LogInformation("Lade Zusatzprogramm {Name} {Version} ({Size} MB)", offer.Name, offer.Version, offer.SizeBytes / 1_048_576);
        try
        {
            await DownloadAsync(state, offer, zip, ct);
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            ZipFile.ExtractToDirectory(zip, staging); // .NET lehnt Pfade außerhalb des Ziels ab
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(staging, target);
            await File.WriteAllTextAsync(Path.Combine(toolRoot, "current"), offer.Version, ct);
        }
        finally
        {
            try { File.Delete(zip); } catch (Exception) { }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception) { }
        }
        logger.LogInformation("Zusatzprogramm {Name} {Version} eingerichtet", offer.Name, offer.Version);

        // Alte Versionen aufräumen; was noch läuft, bleibt bis zum nächsten Mal liegen.
        foreach (var dir in Directory.GetDirectories(toolRoot))
        {
            if (string.Equals(dir, target, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(dir, true); } catch (Exception) { }
        }
        return true;
    }

    private async Task DownloadAsync(AgentState state, ToolOfferDto offer, string target, CancellationToken ct)
    {
        using var http = new HttpClient(certificateValidator.CreateHandler()) { Timeout = TimeSpan.FromMinutes(30) };
        var url = new Uri(new Uri(state.ServerUrl), string.Format(AgentProtocol.ToolDownloadPathFormat,
            Uri.EscapeDataString(offer.Name), Uri.EscapeDataString(offer.RuntimeIdentifier)));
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
            throw new InvalidDataException("Prüfsumme stimmt nicht.");
    }
}
