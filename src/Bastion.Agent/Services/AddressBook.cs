using System.Security.Cryptography;
using System.Text;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Services;

/// <summary>
/// Der Server kann zwei Adressen haben und sie tauschen (ab 0.107.0). Der Agent kennt beide, nimmt die andere, wenn seine nicht geht, und zieht zur Hauptadresse um.
/// Vorher muss die Gegenstelle zeigen, dass sie der eigene Server ist (<see cref="ServerProof"/>). Gespeichert wird eine Adresse erst, wenn die Verbindung steht.
/// </summary>
/// <remarks>Dasselbe für Linux und macOS steht in address.go.</remarks>
public sealed class AddressBook(AgentStateStore store, IOptions<AgentOptions> options, ServerCertificateValidator certificates, ILogger<AddressBook> logger)
{
    /// <summary>So oft muss die eigene Adresse scheitern, bevor der Agent die andere probiert.</summary>
    internal const int MissesBefore = 2;
    private const int Max = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(30), Spread = TimeSpan.FromMinutes(2);
    /// <summary>Der Nachweis stimmt, die Verbindung kommt aber nicht zustande.</summary>
    private static readonly TimeSpan Retry = TimeSpan.FromHours(6);

    private readonly SemaphoreSlim _learned = new(0, 1);
    private volatile string? _next;
    private int _misses;
    private long _avoidUntil;

    internal static string Key(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}:{uri.Port}" : "";
    internal static bool Same(string? a, string? b) => Key(a) is { Length: > 0 } key && key == Key(b);
    /// <summary>Gehört die Adresse zu dem Server, bei dem dieser Agent angemeldet ist?</summary>
    public static bool Knows(AgentState? state, string? address) => state is not null && (Same(state.ServerUrl, address) || state.Addresses?.Any(a => Same(a, address)) == true);

    private bool Usable(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && options.Value.AllowInsecureHttp);

    /// <summary>Merkt sich, welche Adressen der Server hat. Ein Server mit einem anderen Update-Schlüssel als dem gemerkten ändert hier nichts.</summary>
    public void Learn(ServerInfoDto info)
    {
        if (info.Addresses is not { Count: > 0 } given || store.Load() is not { } state || state.UpdatePublicKey is { } key && key != info.UpdatePublicKey) return;
        var list = given.Where(a => a is not null && Usable(a)).Select(a => a.TrimEnd('/')).Take(Max).ToList();
        if (list.Count == 0 || state.Addresses is { } old && old.SequenceEqual(list)) return;
        try { store.Save(state with { Addresses = list }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Adressen des Servers nicht gespeichert: {Message}", ex.Message); return; }
        logger.LogInformation("Adressen des Servers: {Addresses}", string.Join(", ", list));
        try { _learned.Release(); } catch (SemaphoreFullException) { }
    }

    /// <summary>Der Stand, mit dem sich der Agent jetzt verbindet. Ein anderes Ziel gilt nur für einen Versuch.</summary>
    public AgentState Target(AgentState state) => Interlocked.Exchange(ref _next, null) is { } next ? state with { ServerUrl = next } : state;

    /// <summary>Merkt sich die Adresse, über die die Verbindung gerade steht.</summary>
    public void Arrived(AgentState used)
    {
        _misses = 0;
        if (store.Load() is not { } state || state.AgentId != used.AgentId || state.ServerUrl == used.ServerUrl) return;
        try { store.Save(state with { ServerUrl = used.ServerUrl }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Adresse des Servers nicht gespeichert: {Message}", ex.Message); }
    }

    /// <summary>Zählt vergebliche Versuche und weicht nach ein paar davon auf die andere Adresse aus.</summary>
    public async Task MissedAsync(AgentState saved, AgentState tried, CancellationToken ct)
    {
        // Es lag am Zertifikat, und der Server zeigt, dass das neue seines ist: Dann geht der nächste Versuch.
        if (certificates.Refused && await certificates.ProveAsync(tried.ServerUrl, ct)) { _next = tried.ServerUrl; return; }
        if (!Same(saved.ServerUrl, tried.ServerUrl)) Interlocked.Exchange(ref _avoidUntil, (DateTime.UtcNow + Retry).Ticks);
        if (++_misses < MissesBefore || await OtherAsync(saved, tried.ServerUrl, ct) is not { } other) return;
        logger.LogInformation("{Old} ist nicht erreichbar, der Agent nimmt {New}", tried.ServerUrl, other);
        _next = other;
    }

    /// <summary>Der Server kennt den Agent unter dieser Adresse nicht. Antwortet unter der anderen der eigene Server, stimmt mit dieser etwas nicht, und die Zugangsdaten bleiben.</summary>
    public async Task<bool> RejectedAsync(AgentState saved, AgentState tried, CancellationToken ct)
    {
        if (await OtherAsync(saved, tried.ServerUrl, ct) is not { } other) return false;
        logger.LogWarning("Unter {Old} kennt der Server diesen Agent nicht, der Agent nimmt {New}", tried.ServerUrl, other);
        _next = other;
        return true;
    }

    private async Task<string?> OtherAsync(AgentState state, string not, CancellationToken ct)
    {
        foreach (var address in (state.Addresses ?? []).Append(state.ServerUrl).Where(a => !Same(a, not)))
            if (await ProvesAsync(state, address, ct)) return address;
        return null;
    }

    /// <summary>Läuft neben der Verbindung und endet, sobald der Agent zur Hauptadresse wechseln soll.</summary>
    /// <returns>false, wenn die Verbindung vorher endet.</returns>
    public async Task<bool> HomewardAsync(CancellationToken ct)
    {
        try
        {
            for (var wait = TimeSpan.FromSeconds(5) + Random.Shared.NextDouble() * Spread; ;)
            {
                if (await _learned.WaitAsync(wait, ct)) { wait = TimeSpan.FromSeconds(1) + Random.Shared.NextDouble() * Spread; continue; }
                wait = Pause + Random.Shared.NextDouble() * Spread;
                if (store.Load() is not { Addresses: [var main, ..] } state || Same(main, state.ServerUrl) || DateTime.UtcNow.Ticks < Interlocked.Read(ref _avoidUntil) || !await ProvesAsync(state, main, ct)) continue;
                logger.LogInformation("Der Agent wechselt von {Old} zu {New}", state.ServerUrl, main);
                _next = main;
                return true;
            }
        }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>Steht hinter der Adresse der Server, der das Geheimnis dieses Agents kennt? Das Geheimnis selbst schickt der Agent dabei nicht.</summary>
    internal async Task<bool> ProvesAsync(AgentState state, string address, CancellationToken ct)
        => Usable(address) && (await AsksAsync(state, address, ct) || certificates.Refused && await certificates.ProveAsync(address, ct) && await AsksAsync(state, address, ct));

    private async Task<bool> AsksAsync(AgentState state, string address, CancellationToken ct)
    {
        address = address.TrimEnd('/');
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        try
        {
            using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, SslOptions = new() { RemoteCertificateValidationCallback = certificates.Callback } };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 64 * 1024 };
            using var answer = await http.GetAsync($"{address}{AgentProtocol.ProofPath}?agent={state.AgentId}&nonce={nonce}&address={Uri.EscapeDataString(address)}", ct);
            var proof = answer.StatusCode == System.Net.HttpStatusCode.OK ? (await answer.Content.ReadAsStringAsync(ct)).Trim() : "";
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(proof), Encoding.UTF8.GetBytes(ServerProof.Of(ServerProof.KeyOf(state.AgentSecret), nonce, address)));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            logger.LogDebug("Adresse {Address} antwortet nicht: {Message}", address, ex.Message);
            return false;
        }
    }
}
