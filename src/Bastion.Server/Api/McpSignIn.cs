using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Auth;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;

namespace Bastion.Server.Api;

/// <summary>
/// Anmeldung für KI-Programme nach OAuth 2.1 (ab 0.95.0): Das Programm findet über die Adresse des MCP-Servers hierher, der Benutzer stimmt auf der Seite /oauth/authorize zu,
/// und das Programm holt sich seine Tokens. Sie gelten nur für den MCP-Server, nicht für die REST-API. Verwaltet werden sie in <see cref="McpConnections"/>.
/// </summary>
public static class McpSignIn
{
    public const string Authorize = "/oauth/authorize", Scope = "mcp", Offline = "offline_access";
    private const string Token = "/oauth/token", Register = "/oauth/register", Revoke = "/oauth/revoke", Resource = "/.well-known/oauth-protected-resource", Server = "/.well-known/oauth-authorization-server";
    private const int MaxBody = 64 * 1024;

    public static void MapMcpSignIn(this IEndpointRouteBuilder app)
    {
        foreach (var path in (string[])[Resource, Resource + McpServer.Path]) app.MapGet(path, (RequestDelegate)(http => DescribeAsync(http, ResourceOf))).AllowAnonymous();
        app.MapGet(Server, (RequestDelegate)(http => DescribeAsync(http, ServerOf))).AllowAnonymous();
        // Ohne diese Antwort kämen Programme, die woanders suchen, auf die Anmeldeseite.
        foreach (var asked in (string[])["oauth-protected-resource", "oauth-authorization-server", "openid-configuration"]) app.MapGet($"/.well-known/{asked}/{{**rest}}", (RequestDelegate)NothingAsync).AllowAnonymous();
        app.MapPost(Token, (RequestDelegate)TokenAsync).AllowAnonymous().RequireRateLimiting(RateLimits.McpToken);
        app.MapPost(Revoke, (RequestDelegate)RevokeAsync).AllowAnonymous().RequireRateLimiting(RateLimits.McpToken);
        app.MapPost(Register, (RequestDelegate)RegisterAsync).AllowAnonymous().RequireRateLimiting(RateLimits.McpRegister);
    }

    private static Task NothingAsync(HttpContext http) => ApiEndpoints.WriteAsync(http, ApiResult.Fail(StatusCodes.Status404NotFound, "Hier gibt es keine Anmeldung für Programme. Nimm einen API-Key."));

    private static Task DescribeAsync(HttpContext http, Func<string, JsonObject> what)
    {
        http.Response.Headers.CacheControl = "no-store";
        return http.RequestServices.GetRequiredService<McpRules>().ServerFor(http.Request, connected: true) is { } server ? ApiEndpoints.WriteAsync(http, new(StatusCodes.Status200OK, what(server))) : NothingAsync(http);
    }

    private static JsonObject ResourceOf(string server) => new()
    {
        ["resource"] = server + McpServer.Path, ["resource_name"] = "Bastion RMM", ["authorization_servers"] = new JsonArray(server), ["scopes_supported"] = new JsonArray(Scope), ["bearer_methods_supported"] = new JsonArray("header"),
    };

    private static JsonObject ServerOf(string server) => new()
    {
        ["issuer"] = server, ["authorization_endpoint"] = server + Authorize, ["token_endpoint"] = server + Token, ["registration_endpoint"] = server + Register, ["revocation_endpoint"] = server + Revoke,
        ["response_types_supported"] = new JsonArray("code"), ["response_modes_supported"] = new JsonArray("query"), ["grant_types_supported"] = new JsonArray("authorization_code", "refresh_token"),
        ["code_challenge_methods_supported"] = new JsonArray("S256"), ["token_endpoint_auth_methods_supported"] = new JsonArray("none", "client_secret_basic", "client_secret_post"), ["revocation_endpoint_auth_methods_supported"] = new JsonArray("none"),
        ["scopes_supported"] = new JsonArray(Scope, Offline), ["client_id_metadata_document_supported"] = true, ["authorization_response_iss_parameter_supported"] = true,
    };

    /// <summary>Sagt einem Programm ohne gültige Anmeldung, wo es sie bekommt.</summary>
    /// <param name="invalid">Es kam eine mit, sie gilt aber nicht.</param>
    internal static string Challenge(HttpRequest request, McpRules rules, bool invalid)
        => rules.ServerFor(request, connected: invalid) is { } server ? $"Bearer {(invalid ? "error=\"invalid_token\", " : "")}resource_metadata=\"{server}{Resource}{McpServer.Path}\", scope=\"{Scope}\"" : "Bearer realm=\"Bastion\"";

    /// <summary>Meint die Angabe diesen MCP-Server? Ein „?v=2“ dahinter stört nicht, damit legt man in Claude eine Verbindung neu an. Fehlt sie, kann nichts anderes gemeint sein, die Tokens gelten ohnehin nur hier.</summary>
    internal static bool Means(string? resource, string server)
        => string.IsNullOrEmpty(resource) || Uri.TryCreate(resource, UriKind.Absolute, out var asked) && Uri.TryCreate(server + McpServer.Path, UriKind.Absolute, out var own) && asked.GetLeftPart(UriPartial.Path).TrimEnd('/') == own.GetLeftPart(UriPartial.Path) && asked.Fragment.Length == 0;

    // ---- Antworten ----
    private static Task WriteAsync(HttpContext http, int status, JsonObject body)
    {
        (http.Response.Headers.CacheControl, http.Response.Headers.Pragma) = ("no-store", "no-cache");
        return ApiEndpoints.WriteAsync(http, new(status, body));
    }

    private static Task RefuseAsync(HttpContext http, string error, string text, int status = StatusCodes.Status400BadRequest) => WriteAsync(http, status, new() { ["error"] = error, ["error_description"] = text });

    /// <summary>Ist die Anmeldung aus oder die Anfrage zu groß, ist hier Schluss.</summary>
    /// <param name="connected">Siehe <see cref="McpRules.ServerFor"/>.</param>
    private static string? Open(HttpContext http, bool connected = false)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBody;
        return http.RequestServices.GetRequiredService<McpRules>().ServerFor(http.Request, connected);
    }

    private static async Task<IFormCollection?> FormAsync(HttpContext http)
    {
        if (!http.Request.HasFormContentType) return null;
        try { return await http.Request.ReadFormAsync(http.RequestAborted); }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException) { return null; }
    }

    // ---- Anmelden als Programm (RFC 7591) ----
    private static async Task RegisterAsync(HttpContext http)
    {
        if (Open(http) is null) { await NothingAsync(http); return; }
        const string invalid = "invalid_client_metadata";
        JsonDocument body;
        try { body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted); }
        catch (JsonException) { await RefuseAsync(http, invalid, "The body is not valid JSON."); return; }
        catch (BadHttpRequestException ex) { await RefuseAsync(http, invalid, "The body is too large.", ex.StatusCode); return; }
        using (body)
        {
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { await RefuseAsync(http, invalid, "The body must be a JSON object."); return; }
            if (McpRules.Redirects(root) is not { } redirects) { await RefuseAsync(http, "invalid_redirect_uri", $"redirect_uris needs 1 to {McpRules.MaxRedirects} addresses with https, or http on localhost."); return; }
            var method = McpRules.Word(root, "token_endpoint_auth_method") is "client_secret_basic" or "client_secret_post" ? McpRules.Word(root, "token_endpoint_auth_method")! : "none";
            var name = McpRules.NameOf(McpRules.Word(root, "client_name"), new Uri(redirects[0]).Host);
            if (await http.RequestServices.GetRequiredService<McpConnections>().RegisterAsync(name, redirects, method != "none", http.RequestAborted) is not var (client, secret))
            {
                http.Response.Headers.RetryAfter = "3600";
                await RefuseAsync(http, "temporarily_unavailable", "Too many registrations. Try again later.", StatusCodes.Status503ServiceUnavailable);
                return;
            }
            var answer = new JsonObject
            {
                ["client_id"] = client.ClientId, ["client_id_issued_at"] = client.CreatedUtc.ToUnixTimeSeconds(), ["client_name"] = client.Name, ["redirect_uris"] = new JsonArray([.. redirects.Select(r => JsonValue.Create(r))]),
                ["grant_types"] = new JsonArray("authorization_code", "refresh_token"), ["response_types"] = new JsonArray("code"), ["token_endpoint_auth_method"] = method, ["scope"] = $"{Scope} {Offline}",
            };
            if (secret is not null) (answer["client_secret"], answer["client_secret_expires_at"]) = (secret, 0);
            await WriteAsync(http, StatusCodes.Status201Created, answer);
        }
    }

    // ---- Tokens ----
    /// <summary>Kennung und Geheimnis stehen im Formular oder im Header „Authorization: Basic“.</summary>
    internal static (string? Id, string? Secret) ClientOf(string header, IFormCollection form)
    {
        const string scheme = "Basic ";
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return (form["client_id"], form["client_secret"]);
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(header[scheme.Length..].Trim())).Split(':', 2);
            return parts.Length == 2 ? (System.Net.WebUtility.UrlDecode(parts[0]), System.Net.WebUtility.UrlDecode(parts[1])) : (null, null);
        }
        catch (FormatException) { return (null, null); }
    }

    private static async Task TokenAsync(HttpContext http)
    {
        if (Open(http, connected: true) is not { } server) { await NothingAsync(http); return; }
        if (await FormAsync(http) is not { } form) { await RefuseAsync(http, "invalid_request", "Send the parameters as application/x-www-form-urlencoded."); return; }
        var connections = http.RequestServices.GetRequiredService<McpConnections>();
        var (client, secret) = ClientOf(http.Request.Headers.Authorization.ToString(), form);
        // Programme mit eigener Adresse haben kein Geheimnis. Dass es dasselbe ist wie bei der Zustimmung, prüfen Code und Prüfwert.
        var known = client is { Length: > 0 and <= 500 } && (McpRules.IsAddress(client) || await connections.ClientAsync(client, http.RequestAborted) is { } row && (row.SecretHash is null || secret is not null && SecretHasher.Verify(secret, row.SecretHash)));
        if (!known)
        {
            http.Response.Headers.WWWAuthenticate = "Basic realm=\"Bastion\"";
            await RefuseAsync(http, "invalid_client", "Unknown client or wrong secret.", StatusCodes.Status401Unauthorized);
            return;
        }
        if (form["resource"].Any(r => !Means(r, server))) { await RefuseAsync(http, "invalid_target", $"The resource is {server}{McpServer.Path}."); return; }
        McpTokens? tokens;
        switch (form["grant_type"].ToString())
        {
            case "authorization_code":
                var consents = http.RequestServices.GetRequiredService<McpConsents>();
                var (consent, valid) = consents.Take(form["code"].ToString());
                valid &= Open(http) is not null;
                if (consent is not null && !valid) await connections.SpoilAsync(consent, http.RequestAborted);
                tokens = valid && consent!.Client == client && consent.Redirect == form["redirect_uri"].ToString() && McpConnections.Proves(form["code_verifier"], consent.Challenge) ? await connections.ConnectAsync(consent, http.RequestAborted) : null;
                break;
            case "refresh_token":
                (tokens, var ours) = await connections.RenewAsync(form["refresh_token"].ToString(), client!, http.RequestAborted);
                if (!ours) await http.RequestServices.GetRequiredService<LoginLog>().WriteAsync(null, "MCP", "login.failed", "MCP", error: "Der Zugang ist ungültig.");
                break;
            default: await RefuseAsync(http, "unsupported_grant_type", "Only authorization_code and refresh_token."); return;
        }
        if (tokens is null) { await RefuseAsync(http, "invalid_grant", "The code or token is not valid any more. Connect again."); return; }
        await WriteAsync(http, StatusCodes.Status200OK, new() { ["access_token"] = tokens.Access, ["token_type"] = "Bearer", ["expires_in"] = tokens.Seconds, ["refresh_token"] = tokens.Refresh, ["scope"] = Scope });
    }

    private static async Task RevokeAsync(HttpContext http)
    {
        // Auch wenn die Anmeldung aus ist: Trennen darf sich ein Programm immer.
        Open(http);
        if (await FormAsync(http) is not { } form) { await RefuseAsync(http, "invalid_request", "Send the parameters as application/x-www-form-urlencoded."); return; }
        await http.RequestServices.GetRequiredService<McpConnections>().RevokeAsync(form["token"].ToString(), http.RequestAborted);
        await WriteAsync(http, StatusCodes.Status200OK, []);
    }
}
