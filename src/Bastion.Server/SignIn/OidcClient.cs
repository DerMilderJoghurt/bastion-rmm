using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Bastion.Server.SignIn;

/// <summary>OpenID Connect und GitHub, immer mit „Authorization Code“ und PKCE. Signatur und Gültigkeit des Tokens prüft die Bibliothek von Microsoft.</summary>
public sealed class OidcClient(IHttpClientFactory http, ProviderStore store, TimeProvider time, ILogger<OidcClient> logger)
{
    public const string HttpClientName = "signin";
    private readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> _known = new();
    private static readonly JsonWebTokenHandler Handler = new() { MapInboundClaims = false };

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(15);
        client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
    }

    private ConfigurationManager<OpenIdConnectConfiguration> Known(string address) => _known.GetOrAdd(address, a =>
    {
        var url = a.TrimEnd('/') + "/.well-known/openid-configuration";
        return new(url, new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever(http.CreateClient(HttpClientName)) { RequireHttps = !new Uri(url).IsLoopback });
    });

    private readonly ConcurrentDictionary<string, DateTimeOffset> _forgotten = new();
    /// <summary>Beim nächsten Mal neu holen. Höchstens einmal in der Minute, damit niemand den Anbieter mit falschen Tokens beschäftigt.</summary>
    private bool Forget(string address)
    {
        var now = time.GetUtcNow();
        if (_forgotten.TryGetValue(address, out var last) && now - last < TimeSpan.FromMinutes(1)) return false;
        _forgotten[address] = now;
        return _known.TryRemove(address, out _);
    }

    /// <summary>Holt die Beschreibung des Anbieters und prüft, ob er der ist, für den er sich ausgibt.</summary>
    public async Task<OpenIdConnectConfiguration> DiscoverAsync(ProviderConfig c, CancellationToken ct)
    {
        OpenIdConnectConfiguration found;
        try { found = await Known(c.Address).GetConfigurationAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new SignInException("Der Anbieter ist nicht erreichbar, oder unter seiner Adresse gibt es kein OpenID Connect.", ex); }
        var wanted = c.Address.TrimEnd('/');
        if (!c.ManyTenants && found.Issuer?.TrimEnd('/') != wanted) throw new SignInException($"Der Anbieter nennt sich selbst „{found.Issuer}“. Trag genau diese Adresse ein.");
        if (string.IsNullOrEmpty(found.AuthorizationEndpoint) || string.IsNullOrEmpty(found.TokenEndpoint)) throw new SignInException("Der Anbieter nennt keine Adressen für die Anmeldung.");
        return found;
    }

    public async Task<string> StartAsync(LoginProviderEntity p, string state, PendingSignIn pending, CancellationToken ct)
    {
        var c = ProviderStore.Read(p);
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = c.ClientId, ["redirect_uri"] = pending.Callback, ["response_type"] = "code", ["scope"] = c.Scopes, ["state"] = state,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(pending.Verifier))), ["code_challenge_method"] = "S256",
        };
        if (p.Kind == ProviderKinds.GitHub) return QueryHelpers.AddQueryString(c.Address.TrimEnd('/') + "/login/oauth/authorize", query);
        query["nonce"] = pending.Nonce;
        // Beim Testen das Konto wählen lassen, sonst käme immer das eben benutzte.
        if (pending.Mode != "login") query["prompt"] = "select_account";
        if (ProviderConfig.IsGoogle(c.Address) && c.Domains.Count == 1) query["hd"] = c.Domains[0];
        return QueryHelpers.AddQueryString((await DiscoverAsync(c, ct)).AuthorizationEndpoint, query);
    }

    private async Task<JsonElement> TokenAsync(string endpoint, ProviderConfig c, PendingSignIn pending, string code, bool basic, CancellationToken ct)
    {
        var secret = store.Open(c);
        var form = new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = pending.Callback, ["code_verifier"] = pending.Verifier };
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        if (basic) request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{WebUtility.UrlEncode(c.ClientId)}:{WebUtility.UrlEncode(secret)}")));
        else (form["client_id"], form["client_secret"]) = (c.ClientId, secret);
        request.Content = new FormUrlEncodedContent(form);
        request.Headers.Accept.ParseAdd("application/json");
        var answer = await JsonAsync(request, ct);
        if (answer.TryGetProperty("error", out var error))
        {
            // Nur die Art des Fehlers: Der Rest der Antwort kann Geheimes enthalten.
            var name = Clean(error.GetString());
            logger.LogWarning("Der Anbieter lehnt den Austausch des Codes ab: {Error}", name);
            throw new SignInException(name is "invalid_client" or "unauthorized_client" or "incorrect_client_credentials" ? "Der Anbieter erkennt Client-ID oder Clientschlüssel nicht an." : $"Der Anbieter hat die Anmeldung nicht abgeschlossen ({name}).");
        }
        return answer;
    }

    internal static string Clean(string? text) => new([.. (text ?? "").Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.' or ' ').Take(60)]);

    private async Task<JsonElement> JsonAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            if (!response.IsSuccessStatusCode && !(doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out _))) throw new HttpRequestException(null, null, response.StatusCode);
            return doc.RootElement.Clone();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { throw new SignInException("Der Anbieter antwortet nicht wie erwartet. Versuch es später noch einmal.", ex); }
    }

    public Task<ExternalIdentity> FinishAsync(LoginProviderEntity p, PendingSignIn pending, string code, CancellationToken ct) => p.Kind == ProviderKinds.GitHub ? GitHubAsync(ProviderStore.Read(p), pending, code, ct) : OpenIdAsync(ProviderStore.Read(p), pending, code, ct);

    // ---- OpenID Connect ----

    private async Task<ExternalIdentity> OpenIdAsync(ProviderConfig c, PendingSignIn pending, string code, CancellationToken ct)
    {
        var found = await DiscoverAsync(c, ct);
        // Ohne Angabe gilt nach der Spezifikation „basic“.
        var ways = found.TokenEndpointAuthMethodsSupported;
        var token = await TokenAsync(found.TokenEndpoint, c, pending, code, ways.Count == 0 || ways.Contains("client_secret_basic"), ct);
        if (!token.TryGetProperty("id_token", out var id) || id.GetString() is not { Length: > 0 } raw) throw new SignInException("Der Anbieter hat kein ID-Token geschickt.");
        Dictionary<string, JsonElement> claims;
        try { claims = await ValidateAsync(raw, c, found, pending.Nonce, ct); }
        catch (SignInException ex) when (ex.InnerException is SecurityTokenSignatureKeyNotFoundException or SecurityTokenInvalidSignatureException && Forget(c.Address))
        {
            // Der Anbieter signiert mit einem neuen Schlüssel, der hier noch nicht bekannt ist.
            claims = await ValidateAsync(raw, c, await DiscoverAsync(c, ct), pending.Nonce, ct);
        }
        // Manche Anbieter nennen E-Mail und Gruppen nur auf Nachfrage.
        if ((!claims.ContainsKey("email") || !claims.ContainsKey(c.GroupClaim)) && !string.IsNullOrEmpty(found.UserInfoEndpoint) && token.TryGetProperty("access_token", out var access))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, found.UserInfoEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.GetString());
            try
            {
                var more = await JsonAsync(request, ct);
                if (more.ValueKind == JsonValueKind.Object && Text(more, "sub") == Text(claims, "sub")) foreach (var item in more.EnumerateObject()) claims.TryAdd(item.Name, item.Value);
            }
            catch (SignInException ex) { logger.LogWarning(ex.InnerException, "Der Anbieter gibt keine weiteren Angaben zum Benutzer heraus"); }
        }
        return Identity(c, claims);
    }

    internal static async Task<Dictionary<string, JsonElement>> ValidateAsync(string raw, ProviderConfig c, OpenIdConnectConfiguration found, string nonce, CancellationToken ct)
    {
        var rules = new TokenValidationParameters
        {
            ValidAudience = c.ClientId, IssuerSigningKeys = found.SigningKeys, ValidateIssuerSigningKey = true, RequireSignedTokens = true, RequireExpirationTime = true, ClockSkew = TimeSpan.FromMinutes(2),
            // Nie HMAC oder „none“: Den Clientschlüssel kennt auch, wer ihn einträgt.
            ValidAlgorithms = ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"],
            ValidIssuer = c.ManyTenants ? null : found.Issuer,
        };
        // Bei „common“ steht im Aussteller ein Platzhalter für das Verzeichnis.
        if (c.ManyTenants) rules.IssuerValidator = (issuer, jwt, rule) => jwt is JsonWebToken t && t.TryGetPayloadValue<string>("tid", out var tid) && Guid.TryParse(tid, out _) && issuer == found.Issuer.Replace("{tenantid}", tid, StringComparison.Ordinal) ? issuer : throw new SecurityTokenInvalidIssuerException("Fremder Aussteller");
        var result = await Handler.ValidateTokenAsync(raw, rules);
        if (!result.IsValid) throw new SignInException("Das ID-Token des Anbieters ist nicht gültig.", result.Exception);
        var token = (JsonWebToken)result.SecurityToken;
        using var doc = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(token.EncodedPayload));
        var claims = doc.RootElement.EnumerateObject().GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.Last().Value.Clone());
        if (Text(claims, "nonce") is not { Length: > 0 } seen || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(seen), Encoding.UTF8.GetBytes(nonce))) throw new SignInException("Das ID-Token gehört nicht zu dieser Anmeldung.");
        if (token.Audiences.Count() > 1 && Text(claims, "azp") != c.ClientId) throw new SignInException("Das ID-Token ist für eine andere Anwendung.");
        if (string.IsNullOrEmpty(Text(claims, "sub"))) throw new SignInException("Im ID-Token fehlt die Kennung des Benutzers.");
        return claims;
    }

    private static string Text(IReadOnlyDictionary<string, JsonElement> claims, string name) => claims.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
    private static string Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "" : "";
    private static bool True(IReadOnlyDictionary<string, JsonElement> claims, string name) => claims.TryGetValue(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.String && v.GetString() == "true");
    private static List<string> Lines(IReadOnlyDictionary<string, JsonElement> claims, string name)
        => name.Length == 0 || !claims.TryGetValue(name, out var v) ? [] : v.ValueKind switch
        {
            JsonValueKind.Array => [.. v.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!)],
            JsonValueKind.String => [v.GetString()!], _ => [],
        };
    internal static string DomainOf(string mail) => mail.LastIndexOf('@') is > 0 and var at ? mail[(at + 1)..].ToLowerInvariant() : "";

    internal static ExternalIdentity Identity(ProviderConfig c, IReadOnlyDictionary<string, JsonElement> claims)
    {
        var (entra, google) = (ProviderConfig.IsEntra(c.Address), ProviderConfig.IsGoogle(c.Address));
        var name = Text(claims, "preferred_username");
        var mail = Text(claims, "email");
        // Entra prüft „email“ nicht, dort zählt der Anmeldename. Alle anderen müssen für die Adresse bürgen.
        var sure = entra ? name.Contains('@') ? name : "" : True(claims, "email_verified") ? mail : "";
        var tenant = Text(claims, "tid");
        return new(entra && Text(claims, "oid") is { Length: > 0 } oid && tenant.Length > 0 ? $"{tenant}/{oid}" : Text(claims, "sub"), name.Length > 0 ? name : mail, sure, Text(claims, "name"), Lines(claims, c.GroupClaim))
        {
            Tenant = tenant,
            // Google-Konten gibt es auch mit fremden Adressen, nur „hd“ steht für eine Firma.
            Domain = google ? Text(claims, "hd").ToLowerInvariant() : DomainOf(sure),
            Note = claims.ContainsKey("_claim_names") && !claims.ContainsKey(c.GroupClaim) ? "Dieses Konto ist in zu vielen Gruppen, deshalb schickt Entra keine davon. Stell den Gruppenanspruch auf „Der Anwendung zugewiesene Gruppen“." : null,
        };
    }

    // ---- GitHub ----

    private async Task<ExternalIdentity> GitHubAsync(ProviderConfig c, PendingSignIn pending, string code, CancellationToken ct)
    {
        var root = c.Address.TrimEnd('/');
        var api = new Uri(root).Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? "https://api.github.com" : root + "/api/v3";
        var token = Text(await TokenAsync(root + "/login/oauth/access_token", c, pending, code, basic: false, ct), "access_token");
        if (token.Length == 0) throw new SignInException("GitHub hat kein Token geschickt.");
        async Task<JsonElement> Get(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, api + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            return await JsonAsync(request, ct);
        }
        async Task<List<JsonElement>> List(string path)
        {
            List<JsonElement> all = [];
            for (var page = 1; page <= 10; page++)
            {
                var part = await Get($"{path}{(path.Contains('?') ? '&' : '?')}per_page=100&page={page}");
                if (part.ValueKind != JsonValueKind.Array) break;
                all.AddRange(part.EnumerateArray());
                if (part.GetArrayLength() < 100) break;
            }
            return all;
        }
        var me = await Get("/user");
        var id = Text(me, "id");
        if (id.Length == 0) throw new SignInException("GitHub nennt keine Kennung des Benutzers.");
        var mail = (await List("/user/emails")).FirstOrDefault(m => m.TryGetProperty("primary", out var a) && a.ValueKind == JsonValueKind.True && m.TryGetProperty("verified", out var b) && b.ValueKind == JsonValueKind.True) is { ValueKind: JsonValueKind.Object } first ? Text(first, "email") : "";
        List<string> groups = [];
        // Nur bestätigte Mitgliedschaften, eine offene Einladung zählt nicht.
        foreach (var m in await List("/user/memberships/orgs?state=active")) if (m.TryGetProperty("organization", out var org)) groups.Add(Text(org, "login"));
        foreach (var team in await List("/user/teams")) if (team.TryGetProperty("organization", out var org) && Text(org, "login") is var o && groups.Contains(o, StringComparer.OrdinalIgnoreCase)) groups.Add($"{o}/{Text(team, "slug")}");
        return new(id, Text(me, "login"), mail, Text(me, "name"), groups) { Domain = DomainOf(mail) };
    }
}
