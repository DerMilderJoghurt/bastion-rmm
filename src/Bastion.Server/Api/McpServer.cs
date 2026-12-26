using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Languages;
using Microsoft.AspNetCore.Http.Features;

namespace Bastion.Server.Api;

/// <summary>
/// MCP-Server unter /mcp (ab 0.94.0): So arbeiten KI-Assistenten wie Claude mit Bastion. Antworten kommen als JSON, ohne Sitzung.
/// Er spricht die Fassung vom Juli 2026, bei der jede Anfrage für sich steht, und die älteren, die mit „initialize“ beginnen.
/// Was ein Werkzeug tut, steht in <see cref="McpTools"/>, hier geht es nur um das Protokoll.
/// </summary>
public static class McpServer
{
    public const string Path = "/mcp";
    internal const string Modern = "2026-07-28";
    /// <summary>Ältere Fassungen, die neueste zuerst.</summary>
    internal static readonly string[] Legacy = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private const string Meta = "io.modelcontextprotocol/", VersionHeader = "MCP-Protocol-Version";
    private const int MaxBody = 16 * 1024 * 1024, MaxBatch = 20;
    private const int ParseError = -32700, InvalidRequest = -32600, UnknownMethod = -32601, InvalidParams = -32602, InternalError = -32603, HeaderMismatch = -32020, UnsupportedVersion = -32022;

    public static void MapMcp(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, (RequestDelegate)HandleAsync).AllowAnonymous();
        // Einen eigenen Kanal vom Server zum Assistenten gibt es nicht, Sitzungen auch nicht.
        app.MapMethods(Path, ["GET", "DELETE"], (RequestDelegate)(http =>
        {
            http.Response.Headers.Allow = "POST";
            return ApiEndpoints.WriteAsync(http, ApiResult.Fail(StatusCodes.Status405MethodNotAllowed, "Der MCP-Server nimmt nur POST an."));
        })).AllowAnonymous();
        // Manche Assistenten fragen zuerst nach einer Anmeldung über OAuth. Ohne diese Antwort kämen sie auf die Anmeldeseite.
        foreach (var asked in (string[])["oauth-protected-resource", "oauth-authorization-server", "openid-configuration"])
            app.MapGet($"/.well-known/{asked}/{{**rest}}", (RequestDelegate)(http => ApiEndpoints.WriteAsync(http, ApiResult.Fail(StatusCodes.Status404NotFound, "Hier meldet man sich nur mit einem API-Key an.")))).AllowAnonymous();
    }

    /// <summary>Eine fremde Webseite darf den Browser nicht als Boten benutzen.</summary>
    internal static bool FromHere(string? origin, HostString host) => string.IsNullOrEmpty(origin) || Uri.TryCreate(origin, UriKind.Absolute, out var from) && from.Authority.Equals(host.Value, StringComparison.OrdinalIgnoreCase);

    private static async Task HandleAsync(HttpContext http)
    {
        if (!FromHere(http.Request.Headers.Origin, http.Request.Host)) { await ApiEndpoints.WriteAsync(http, ApiResult.Fail(StatusCodes.Status403Forbidden, "Von einer anderen Webseite aus geht das nicht.")); return; }
        if (await ApiEndpoints.SignInAsync(http, keyOnly: true) is not { } speech) return;
        Texts.Current = speech;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBody;
        JsonNode? message;
        try { message = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted); }
        catch (JsonException) { await SendAsync(http, Error(null, ParseError, "Das ist kein gültiges JSON.") with { Status = StatusCodes.Status400BadRequest }); return; }
        catch (BadHttpRequestException ex) { await SendAsync(http, Error(null, InvalidRequest, "Die Anfrage ist zu groß.") with { Status = ex.StatusCode }); return; }
        try
        {
            if (message is JsonArray batch)
            {
                // Mehrere auf einmal kennt nur die Fassung vom März 2025.
                if (batch.Count is 0 or > MaxBatch) { await SendAsync(http, Error(null, InvalidRequest, $"Höchstens {MaxBatch} Anfragen auf einmal.") with { Status = StatusCodes.Status400BadRequest }); return; }
                var answers = new JsonArray();
                foreach (var one in batch) if ((await AnswerAsync(http, one)).Body is { } answer) answers.Add(answer);
                await SendAsync(http, new(answers.Count == 0 ? null : answers));
            }
            else await SendAsync(http, await AnswerAsync(http, message));
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { }
    }

    private sealed record Reply(JsonNode? Body, int Status = StatusCodes.Status200OK);

    private static Task SendAsync(HttpContext http, Reply reply)
    {
        if (reply.Body is not null) return ApiEndpoints.WriteAsync(http, new(reply.Status, reply.Body));
        http.Response.StatusCode = StatusCodes.Status202Accepted;
        return Task.CompletedTask;
    }

    private static Reply Error(JsonNode? id, int code, string text, JsonNode? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = Texts.Say(text) };
        if (data is not null) error["data"] = data;
        return new(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = error });
    }

    private static async Task<Reply> AnswerAsync(HttpContext http, JsonNode? message)
    {
        if (message is not JsonObject request || Word(request["jsonrpc"]) != "2.0" || Word(request["method"]) is not { } method) return Error((message as JsonObject)?["id"], InvalidRequest, "Das ist keine Anfrage nach JSON-RPC 2.0.") with { Status = StatusCodes.Status400BadRequest };
        // Ohne Id ist es eine Mitteilung, darauf folgt nichts.
        if (request["id"] is not { } id) return new(null);
        var given = request["params"] as JsonObject ?? [];
        if (Bad(http, id, method, given) is { } bad) return bad;
        var modern = IsModern(http, given);
        var tools = http.RequestServices.GetRequiredService<McpTools>();
        JsonObject result;
        switch (method)
        {
            case "server/discover" when modern:
                result = new() { ["supportedVersions"] = Versions(), ["capabilities"] = Abilities(), ["instructions"] = McpTools.Instructions };
                Cached(result);
                break;
            case "initialize" when !modern:
                var wish = Word(given["protocolVersion"]);
                result = new() { ["protocolVersion"] = Legacy.Contains(wish) ? wish : Legacy[0], ["capabilities"] = Abilities(), ["serverInfo"] = About(), ["instructions"] = McpTools.Instructions };
                break;
            case "ping" when !modern: result = []; break;
            case "tools/list":
                result = new() { ["tools"] = await tools.ListAsync(http) };
                if (modern) Cached(result);
                break;
            case "tools/call":
                if (Word(given["name"]) is not { } name) return Error(id, InvalidParams, "Der Name des Werkzeugs fehlt.");
                try
                {
                    var call = new McpCall(given["arguments"] as JsonObject ?? [], modern && CanAsk(given), modern ? given["inputResponses"] as JsonObject : null);
                    if (await tools.CallAsync(http, name, call) is not { } done) return Error(id, InvalidParams, $"Das Werkzeug „{name}“ gibt es nicht, oder der API-Key darf es nicht benutzen.");
                    result = done;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !http.RequestAborted.IsCancellationRequested)
                {
                    http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Bastion.Mcp").LogError(ex, "MCP-Werkzeug {Tool} ist gescheitert", Users.AuditLog.OneLine(name));
                    return Error(id, InternalError, "In Bastion ist ein Fehler aufgetreten. Einzelheiten stehen im Server-Protokoll.");
                }
                break;
            default: return Error(id, UnknownMethod, $"„{method}“ kennt dieser Server nicht.") with { Status = modern ? StatusCodes.Status404NotFound : StatusCodes.Status200OK };
        }
        if (modern)
        {
            if (!result.ContainsKey("resultType")) result["resultType"] = "complete";
            result["_meta"] = new JsonObject { [Meta + "serverInfo"] = About() };
        }
        return new(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
    }

    // ---- Fassung und Kopfzeilen ----
    private static string? VersionIn(JsonObject given) => Word((given["_meta"] as JsonObject)?[Meta + "protocolVersion"]);
    private static bool IsModern(HttpContext http, JsonObject given) => VersionIn(given) is not null || http.Request.Headers[VersionHeader].ToString() is { Length: > 0 } named && !Legacy.Contains(named);

    /// <summary>Was an Fassung und Kopfzeilen nicht stimmt. Die neue Fassung verlangt sie, die älteren kennen sie zum Teil gar nicht.</summary>
    private static Reply? Bad(HttpContext http, JsonNode id, string method, JsonObject given)
    {
        if (!IsModern(http, given)) return null;
        var (named, inside) = (http.Request.Headers[VersionHeader].ToString(), VersionIn(given));
        Reply Refuse(int code, string text, JsonNode? data = null) => Error(id, code, text, data) with { Status = StatusCodes.Status400BadRequest };
        if (inside is null && named != Modern) return Refuse(UnsupportedVersion, "Diese Fassung von MCP kennt Bastion nicht.", new JsonObject { ["supported"] = Versions(), ["requested"] = named });
        if (inside is null || (given["_meta"] as JsonObject)?[Meta + "clientCapabilities"] is not JsonObject) return Refuse(InvalidParams, "In „_meta“ fehlen die Fassung von MCP oder die Fähigkeiten des Programms.");
        if (named != inside) return Refuse(HeaderMismatch, $"Die Kopfzeile „{VersionHeader}“ passt nicht zur Anfrage.");
        if (inside != Modern) return Refuse(UnsupportedVersion, "Diese Fassung von MCP kennt Bastion nicht.", new JsonObject { ["supported"] = Versions(), ["requested"] = inside });
        if (http.Request.Headers["Mcp-Method"].ToString() != method) return Refuse(HeaderMismatch, "Die Kopfzeile „Mcp-Method“ passt nicht zur Anfrage.");
        if (method == "tools/call" && Plain(http.Request.Headers["Mcp-Name"].ToString()) != Word(given["name"])) return Refuse(HeaderMismatch, "Die Kopfzeile „Mcp-Name“ passt nicht zur Anfrage.");
        return null;
    }

    /// <summary>Was nicht in eine Kopfzeile passt, steht dort als „=?base64?…?=“.</summary>
    internal static string Plain(string value)
    {
        if (!value.StartsWith("=?base64?", StringComparison.Ordinal) || !value.EndsWith("?=", StringComparison.Ordinal) || value.Length < 11) return value;
        var bytes = new byte[value.Length];
        return Convert.TryFromBase64String(value[9..^2], bytes, out var n) ? System.Text.Encoding.UTF8.GetString(bytes, 0, n) : value;
    }

    /// <summary>Kann das Programm dem Benutzer selbst eine Frage stellen? Leer heißt: mit einem Formular.</summary>
    private static bool CanAsk(JsonObject given) => ((given["_meta"] as JsonObject)?[Meta + "clientCapabilities"] as JsonObject)?["elicitation"] is JsonObject ask && (ask.Count == 0 || ask.ContainsKey("form"));

    private static JsonArray Versions() => [Modern, .. Legacy.Select(v => JsonValue.Create(v))];
    private static JsonObject Abilities() => new() { ["tools"] = new JsonObject() };
    private static JsonObject About() => new() { ["name"] = "bastion", ["title"] = "Bastion RMM", ["version"] = AppInfo.Version };
    /// <summary>Die Liste hängt an den Rechten des Keys, deshalb darf sie niemand für andere aufheben.</summary>
    private static void Cached(JsonObject result) => (result["ttlMs"], result["cacheScope"]) = (300_000, "private");
    private static string? Word(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? text) ? text : null;
}
