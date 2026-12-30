using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>
/// Unter welchen Adressen Bastion erreichbar ist (ab 0.113.0): die Hauptadresse und auf Wunsch eine zweite. Die Agents kennen beide, nehmen die zweite, wenn
/// die erste nicht geht, und ziehen nach einem Tausch von selbst um. Vorher lassen sie sich mit <see cref="Proof"/> zeigen, dass dort derselbe Server antwortet.
/// </summary>
/// <remarks>
/// Die geltende Hauptadresse steht danach in <see cref="BastionOptions.PublicUrl"/>, damit jede Stelle, die eine Adresse nennt, dieselbe nimmt.
/// </remarks>
public sealed class ServerAddresses(IOptions<BastionOptions> options, IHttpClientFactory clients)
{
    public const string HttpClientName = "server-address", EchoPath = "/api/server/echo", KnowsPath = "/api/connect/knows";
    private const string Key = "server.addresses";

    /// <param name="Main">Leer = es gilt die Umgebungsvariable.</param>
    public sealed record Values(string Main = "", string Second = "");

    private Values? _saved;
    /// <summary>Gilt nur, solange Bastion läuft. Damit erkennt sich der Server hinter einer Adresse selbst.</summary>
    private readonly byte[] _self = RandomNumberGenerator.GetBytes(32);

    /// <summary>Adresse aus der Umgebungsvariable BASTION_PUBLIC_URL. Meist reicht docker-compose.yml sie als Bastion__PublicUrl weiter, wer den Container von Hand anlegt, setzt sie auch direkt.</summary>
    public string Variable { get; } = Clean(options.Value.PublicUrl.Trim() is { Length: > 0 } set ? set : Environment.GetEnvironmentVariable("BASTION_PUBLIC_URL")).Url ?? options.Value.PublicUrl.Trim().TrimEnd('/');
    public bool Saved => _saved is not null;
    public string Main => _saved?.Main is { Length: > 0 } main ? main : Variable;
    public string Second => _saved?.Second ?? "";
    /// <summary>Hauptadresse zuerst.</summary>
    public IReadOnlyList<string> All => [.. new[] { Main, Second }.Where(a => a.Length > 0)];
    /// <summary>Was die Agents erfahren. null, solange hier niemand etwas festgelegt hat: Dann bleibt jeder bei der Adresse, mit der er installiert wurde.</summary>
    public IReadOnlyList<string>? Offer => Saved && Main.Length > 0 ? All : null;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        try
        {
            if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } json && JsonSerializer.Deserialize<Values>(json) is { } saved)
                _saved = new(Clean(saved.Main).Url ?? "", Clean(saved.Second).Url ?? "");
        }
        catch (JsonException) { }
        Apply();
    }

    public async Task SaveAsync(BastionDbContext db, string main, string second, CancellationToken ct)
    {
        // Auch wenn sie der Umgebungsvariablen gleicht: Was hier einmal gespeichert ist, gilt nach jedem Neustart und Update, egal was dort steht.
        var next = new Values(main, second);
        await Workflows.WorkflowInboxStore.WriteAsync(db, Key, JsonSerializer.Serialize(next), ct);
        _saved = next;
        Apply();
    }

    private void Apply() => (options.Value.PublicUrl, options.Value.SecondUrl) = (Main, Second);

    // ---- Adressen lesen und vergleichen ----

    /// <returns>Einheitliche Schreibweise wie https://rmm.example.de oder der Grund, warum es nicht geht. Beides null = leer.</returns>
    public static (string? Url, string? Error) Clean(string? text)
    {
        text = (text ?? "").Replace("\0", "").Trim();
        if (text.Length == 0) return (null, null);
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (text.Length > 300 || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return (null, "Das ist keine Adresse wie https://rmm.example.de.");
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return (null, "Die Adresse muss mit https:// beginnen.");
        if (uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0) return (null, "Gib nur die Adresse an, ohne Pfad und ohne Zugangsdaten.");
        return ($"{uri.Scheme}://{HostOf(uri)}", null);
    }

    private static string HostOf(Uri uri) => (uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.IdnHost.Trim('[', ']')}]" : uri.IdnHost).ToLowerInvariant() + (uri.IsDefaultPort ? "" : $":{uri.Port}");

    /// <summary>Host samt Port, wie ihn <see cref="AgentEntity.ServerHost"/> nennt. Der übliche Port steht nie dabei.</summary>
    public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? HostOf(uri) : "";
    public static string HostOf(HttpRequest request) => HostOf($"{request.Scheme}://{request.Host}");
    public static bool Same(string a, string b) => a.Length > 0 && b.Length > 0 && HostOf(a) == HostOf(b);

    // ---- Nachweise ----

    /// <summary>Gehört die Adresse zu diesem Server?</summary>
    public bool Knows(string? address) => Clean(address).Url is { } url && All.Any(a => a.Equals(url, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Zeigt einem Agent, dass hinter der Adresse der Server steht, bei dem er angemeldet ist: Nur der kennt den Schlüssel. Die Adresse steckt mit drin, und es
    /// gibt den Nachweis nur für eigene. So kann ihn kein anderer Server hier holen und weiterreichen.
    /// </summary>
    public static async Task<IResult> ProofEndpoint(string? agent, string? nonce, string? address, ServerAddresses addresses, BastionDbContext db, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!Guid.TryParse(agent, out var id) || !ServerProof.IsNonce(nonce) || !addresses.Knows(address)) return Results.NotFound();
        return await DeviceArchive.All(db).AsNoTracking().Where(a => a.Id == id).Select(a => a.SecretHash).FirstOrDefaultAsync(ct) is { } key ? Results.Text(ServerProof.Of(key, nonce!, address!)) : Results.NotFound();
    }

    public static IResult EchoEndpoint(string? nonce, ServerAddresses addresses, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        return ServerProof.IsNonce(nonce) ? Results.Text(ServerProof.Of(addresses._self, nonce!, "echo")) : Results.NotFound();
    }

    /// <summary>Bastion Connect fragt den Server, den es kennt, ob eine andere Adresse zu ihm gehört. Welche es gibt, verrät die Antwort nicht.</summary>
    public static IResult KnowsEndpoint(string? address, ServerAddresses addresses, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        return Results.Text(addresses.Knows(address) ? "yes" : "no");
    }

    public enum Reach { Same, Other, None }

    /// <summary>Ruft Bastion unter der Adresse auf und sieht nach, wer antwortet.</summary>
    public async Task<(Reach Reach, string Text)> CheckAsync(string url, CancellationToken ct)
    {
        var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        try
        {
            using var client = clients.CreateClient(HttpClientName);
            using var answer = await client.GetAsync($"{url}{EchoPath}?nonce={nonce}", ct);
            var text = answer.IsSuccessStatusCode ? await answer.Content.ReadAsStringAsync(ct) : "";
            if (CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(text.Trim()), System.Text.Encoding.UTF8.GetBytes(ServerProof.Of(_self, nonce, "echo")))) return (Reach.Same, "Hier antwortet dieses Bastion.");
            return (int)answer.StatusCode is >= 500 and < 600 or 429 ? (Reach.None, $"Der Proxy vor Bastion antwortet mit {(int)answer.StatusCode}.")
                : (Reach.Other, $"Hier antwortet etwas anderes als dieses Bastion (Status {(int)answer.StatusCode}).");
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.NameResolutionError) { return (Reach.None, "Den Namen gibt es im DNS nicht oder noch nicht."); }
        catch (HttpRequestException ex) when (ex.InnerException is System.Security.Authentication.AuthenticationException || ex.HttpRequestError == HttpRequestError.SecureConnectionError) { return (Reach.None, "Dem Zertifikat vertraut Bastion nicht. Es passt nicht zur Adresse, ist abgelaufen oder selbst ausgestellt."); }
        catch (HttpRequestException) { return (Reach.None, "Dort nimmt niemand die Verbindung an."); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException && !ct.IsCancellationRequested) { return (Reach.None, "Dort antwortet niemand."); }
    }
}
