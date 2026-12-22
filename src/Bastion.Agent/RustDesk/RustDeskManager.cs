using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.RustDesk;

/// <summary>
/// Richtet RustDesk nach der Vorgabe des Servers ein (ab 0.58.0). Ein RustDesk, das schon vor Bastion da war, fasst er nur nach „Übernehmen“ an,
/// und deinstalliert wird nur, was er selbst installiert hat.
/// </summary>
public sealed class RustDeskManager(IOptions<AgentOptions> options, IRustDeskProgram program, Actions.LogBuffer log, ILogger<RustDeskManager> logger)
{
    /// <summary>Was Bastion an diesem Gerät mit RustDesk gemacht hat.</summary>
    /// <param name="Installed">Von Bastion installiert, sonst übernommen.</param>
    /// <param name="Applied">Prüfsumme der zuletzt eingetragenen Vorgabe.</param>
    /// <param name="Before">Einstellungen vor der Übernahme, kommen beim Abschalten zurück.</param>
    internal sealed record Ownership(bool Installed, string? Applied = null, Dictionary<string, string>? Before = null);

    internal const string DownloadPrefix = "https://github.com/rustdesk/rustdesk/releases/download/";
    private static readonly string[] Managed = ["custom-rendezvous-server", "key", "relay-server", "api-server", "approve-mode", "verification-method"];
    private static readonly TimeSpan[] Retries = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    /// <summary>So oft schaut der Agent nach, ob die Verbindung zu Ende ist, auf die ein Update wartet.</summary>
    private static readonly TimeSpan UpdateRetry = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _latestLock = new();
    private CancellationTokenSource _retry = new();
    private int _revision;
    private volatile bool _updatePending;
    private (string Version, string Message, DateTimeOffset At)? _failedInstall;

    private string StateFile => Path.Combine(options.Value.DataDirectory, "rustdesk.json");

    /// <summary>Nur die neueste Vorgabe zählt. Eine laufende Installation wird zu Ende geführt.</summary>
    public void Configure(RustDeskConfigDto config, Func<RustDeskStatusDto, Task> report, CancellationToken ct)
    {
        int revision;
        CancellationToken retry;
        lock (_latestLock)
        {
            revision = ++_revision;
            _retry.Cancel();
            _retry = CancellationTokenSource.CreateLinkedTokenSource(ct);
            retry = _retry.Token;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    await _gate.WaitAsync(ct);
                    RustDeskStatusDto status;
                    try
                    {
                        if (revision != Volatile.Read(ref _revision)) return;
                        status = await ApplyAsync(config, report, ct);
                    }
                    finally { _gate.Release(); }
                    await report(status);
                    if (status.State != RustDeskState.Waiting && !_updatePending) return;
                    await Task.Delay(_updatePending ? UpdateRetry : Retries[Math.Min(attempt, Retries.Length - 1)], retry);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { logger.LogWarning("Stand von RustDesk nicht gemeldet: {Message}", ex.Message); }
        }, CancellationToken.None);
    }

    /// <summary>Beim Entfernen des Agents: Zugriff zurücknehmen, denn danach verwaltet ihn niemand mehr.</summary>
    public async Task ReleaseAsync(CancellationToken ct)
    {
        if (Load() is null) return;
        lock (_latestLock) { _revision++; _retry.Cancel(); }
        await _gate.WaitAsync(ct);
        try { await OffAsync(ct); }
        finally { _gate.Release(); }
    }

    internal async Task<RustDeskStatusDto> ApplyAsync(RustDeskConfigDto config, Func<RustDeskStatusDto, Task> report, CancellationToken ct)
    {
        _updatePending = false;
        try
        {
            var status = config.Mode switch
            {
                RustDeskMode.Managed => await ManageAsync(config, report, ct),
                RustDeskMode.Existing => program.Installed
                    ? await StatusAsync(RustDeskState.Ready, false, null, ct)
                    : new(RustDeskState.Failed, Message: "RustDesk ist auf diesem Gerät nicht mehr installiert."),
                RustDeskMode.Remove => await OffAsync(ct, foreign: true),
                _ => await OffAsync(ct),
            };
            if (status.State != RustDeskState.Failed) log.Resolve(nameof(RustDeskManager));
            return status;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning("RustDesk: {Message}", ex.Message);
            return new(RustDeskState.Failed, Own: Load()?.Installed == true, Message: ex.Message);
        }
    }

    private async Task<RustDeskStatusDto> ManageAsync(RustDeskConfigDto config, Func<RustDeskStatusDto, Task> report, CancellationToken ct)
    {
        if (program.Unsupported is { } reason) return new(RustDeskState.Unsupported, Message: reason);
        var own = Load();
        string? note = null;
        if (program.Installed)
        {
            if (own is null)
            {
                if (!config.TakeOver) return await StatusAsync(RustDeskState.Present, false, null, ct);
                var before = new Dictionary<string, string>();
                foreach (var key in Managed) before[key] = await program.GetOptionAsync(key, ct) ?? "";
                Save(own = new(false, Before: before));
                logger.LogInformation("Vorhandenes RustDesk wird von Bastion übernommen");
            }
            else if (own.Installed && IsOlder(await program.VersionAsync(ct), config.Version))
            {
                // Das Update beendet RustDesk. Eine laufende Verbindung soll das nicht treffen.
                if (await program.InUseAsync(ct))
                {
                    _updatePending = true;
                    note = $"Das Update auf {config.Version} wartet, bis die laufende RustDesk-Verbindung endet.";
                }
                else
                {
                    try { await InstallAsync(config, report, ct); }
                    catch (InvalidOperationException ex) when (program.Installed)
                    {
                        // Die bisherige Version ist noch da und bleibt benutzbar.
                        logger.LogWarning("RustDesk-Update auf {Version}: {Message}", config.Version, ex.Message);
                        note = $"Das Update auf {config.Version} hat nicht geklappt, die bisherige Version läuft weiter. {ex.Message}";
                    }
                }
            }
        }
        else
        {
            // War es übernommen und wurde inzwischen entfernt, ist die neue Installation unsere.
            Save(own = new(true));
            await InstallAsync(config, report, ct);
        }

        var wanted = Fingerprint(config);
        var changed = own.Applied != wanted;
        foreach (var (key, value) in OptionsFor(config))
        {
            if (await program.GetOptionAsync(key, ct) == value) continue;
            await program.SetOptionAsync(key, value, ct);
            if (await program.GetOptionAsync(key, ct) != value) throw new InvalidOperationException($"RustDesk hat die Einstellung „{key}“ nicht übernommen.");
        }
        if (changed)
        {
            if (config.Unattended && !await program.SetPasswordAsync(config.Password ?? throw new InvalidDataException("Das Passwort fehlt."), ct))
                return await StatusAsync(RustDeskState.Waiting, own.Installed, "RustDesk nimmt das Passwort noch nicht an. Der Agent versucht es weiter, meist klappt es, sobald sich jemand am Gerät anmeldet.", ct);
            Save(own with { Applied = wanted });
            logger.LogInformation("RustDesk eingerichtet ({Access})", config.Unattended ? "unbeaufsichtigt" : "mit Abfrage");
        }
        return await StatusAsync(RustDeskState.Ready, own.Installed, note, ct);
    }

    /// <param name="foreign">Auch ein RustDesk deinstallieren, das nicht von Bastion ist.</param>
    private async Task<RustDeskStatusDto> OffAsync(CancellationToken ct, bool foreign = false)
    {
        var own = Load();
        if (own is null && !foreign) return new(RustDeskState.Off);
        if (program.Installed)
        {
            if (foreign || own!.Installed)
            {
                await program.UninstallAsync(ct);
                logger.LogInformation("RustDesk deinstalliert");
            }
            else
            {
                // Das Passwort von Bastion soll nicht weiter gelten. Nimmt RustDesk gerade keins an, bleibt nur die Abfrage.
                var replaced = await program.SetPasswordAsync(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), ct);
                foreach (var (key, value) in own.Before ?? []) await program.SetOptionAsync(key, key == "approve-mode" && !replaced ? "click" : value, ct);
                logger.LogInformation("RustDesk bleibt installiert, das Passwort von Bastion gilt nicht mehr");
            }
        }
        File.Delete(StateFile);
        return new(RustDeskState.Off);
    }

    internal static IEnumerable<(string Key, string Value)> OptionsFor(RustDeskConfigDto config) =>
    [
        ("custom-rendezvous-server", config.Host ?? ""), ("key", config.Key ?? ""), ("relay-server", ""), ("api-server", ""),
        ("approve-mode", config.Unattended ? "password" : "click"),
        // Sonst gälte zusätzlich das wechselnde Passwort aus dem RustDesk-Fenster.
        ("verification-method", "use-permanent-password"),
    ];

    private async Task<RustDeskStatusDto> StatusAsync(string state, bool own, string? message, CancellationToken ct)
        => new(state, await program.IdAsync(ct), await program.VersionAsync(ct), own, message);

    private async Task InstallAsync(RustDeskConfigDto config, Func<RustDeskStatusDto, Task> report, CancellationToken ct)
    {
        var version = config.Version ?? "";
        // Die Vorgabe kommt bei jedem Verbinden neu, eine gescheiterte Installation soll sich nicht jedes Mal wiederholen.
        if (_failedInstall is { } failed && failed.Version == version && DateTimeOffset.UtcNow - failed.At < TimeSpan.FromMinutes(10))
            throw new InvalidOperationException(failed.Message);
        var package = config.Packages?.FirstOrDefault(p => p.Kind == program.PackageKind)
            ?? throw new InvalidOperationException("Für dieses Gerät gibt es kein RustDesk-Paket.");
        await report(new(RustDeskState.Installing, Own: true));
        logger.LogInformation("Installiere RustDesk {Version}", version);
        var file = Path.Combine(options.Value.DataDirectory, "rustdesk-setup" + package.Kind switch { "exe" => ".exe", "dmg" => ".dmg", "deb" => ".deb", _ => ".rpm" });
        try
        {
            await DownloadAsync(package, file, ct);
            await program.InstallAsync(file, ct);
            _failedInstall = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = $"Installation gescheitert: {ex.Message}";
            _failedInstall = (version, message, DateTimeOffset.UtcNow);
            // Installiert es jemand danach von Hand, gehört es nicht Bastion.
            if (!program.Installed) File.Delete(StateFile);
            throw new InvalidOperationException(message, ex);
        }
        finally { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Nur vom Hersteller und nur mit der Prüfsumme, die der Server vorgibt.</summary>
    internal static async Task DownloadAsync(RustDeskPackage package, string file, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        if (!package.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) throw new InvalidDataException("Die Adresse gehört nicht zum Hersteller.");
        using var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromMinutes(30);
        using var response = await http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using (var target = File.Create(file))
        await using (var body = await response.Content.ReadAsStreamAsync(ct))
            await body.CopyToAsync(target, ct);
        await using var check = File.OpenRead(file);
        if (!string.Equals(Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct)), package.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Die Prüfsumme der Datei stimmt nicht.");
    }

    internal static bool IsOlder(string? installed, string? wanted)
        => System.Version.TryParse(installed, out var a) && System.Version.TryParse(wanted, out var b) && a < b;

    private static string Fingerprint(RustDeskConfigDto c)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{c.Unattended}\n{c.Host}\n{c.Key}\n{(c.Unattended ? c.Password : "")}")));

    private Ownership? Load()
    {
        try { return File.Exists(StateFile) ? JsonSerializer.Deserialize<Ownership>(File.ReadAllText(StateFile)) : null; }
        catch (JsonException) { return null; }
    }

    private void Save(Ownership own)
    {
        Directory.CreateDirectory(options.Value.DataDirectory);
        File.WriteAllText(StateFile, JsonSerializer.Serialize(own));
    }
}
