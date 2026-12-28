using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Bastion.Server.Api;

/// <summary>Die Wege der API unter /api/v1 (ab 0.93.0).</summary>
public static class ApiEndpoints
{
    public const string Base = "/api/v1", Document = Base + "/openapi.json", KeyHeader = "X-API-Key";
    /// <summary>Größer ist keine Anfrage ohne Datei. Eine Datei darf so groß sein, wie es die Seite dazu erlaubt.</summary>
    private const long MaxJson = 32 * 1024 * 1024, MaxFile = 1024L * 1024 * 1024;

    public static void AddApi(this IServiceCollection services)
    {
        services.AddScoped<ApiKeys>();
        services.AddSingleton<ApiParameters>();
        services.AddSingleton<ApiRunner>();
        services.AddSingleton<ApiDocument>();
        services.AddSingleton<McpPlans>();
        services.AddSingleton<McpTools>();
        services.AddSingleton<McpConsents>();
        services.AddSingleton<McpRules>();
        services.AddScoped<McpConnections>();
        services.AddHttpClient(McpRules.HttpClientName, McpRules.Configure).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        // Umhüllt die Prüfung der Formular-Tokens, siehe InnerAntiforgery.
        var known = services.Last(s => s.ServiceType == typeof(IAntiforgery));
        services.Remove(known);
        services.Add(new ServiceDescriptor(typeof(IAntiforgery), sp => new InnerAntiforgery((IAntiforgery)ActivatorUtilities.CreateInstance(sp, known.ImplementationType!)), known.Lifetime));
    }

    public static void MapApi(this IEndpointRouteBuilder app)
    {
        foreach (var op in Operations.Rest) app.MapMethods(Base + op.Path, [op.Method], (RequestDelegate)(http => HandleAsync(http, op))).AllowAnonymous();
        app.MapGet(Document, (RequestDelegate)(async http =>
        {
            if (await SignInAsync(http) is not { } speech) return;
            Texts.Current = speech;
            await WriteAsync(http, new(StatusCodes.Status200OK, await http.RequestServices.GetRequiredService<ApiDocument>().GetAsync()), Pretty);
        })).AllowAnonymous();
        app.Map(Base + "/{**rest}", (RequestDelegate)(async http => { if (await SignInAsync(http) is not { } speech) return; Texts.Current = speech; await WriteAsync(http, ApiResult.Fail(StatusCodes.Status404NotFound, "Diesen Weg gibt es in der API nicht. Alle Wege stehen in Swagger.")); })).AllowAnonymous();
    }

    private static async Task HandleAsync(HttpContext http, Operation op)
    {
        if (await SignInAsync(http) is not { } speech) return;
        Texts.Current = speech;
        var files = new List<ApiFile>();
        ApiResult result;
        try
        {
            var target = await http.RequestServices.GetRequiredService<ApiParameters>().ResolveAsync(op);
            var (args, error) = await ReadAsync(http, target, files);
            result = error ?? await http.RequestServices.GetRequiredService<ApiRunner>().RunAsync(http, op, args!, files, http.RequestAborted);
        }
        catch (BadHttpRequestException ex)
        {
            result = ApiResult.Fail(ex.StatusCode, ex.StatusCode == StatusCodes.Status413PayloadTooLarge ? "Die Datei ist zu groß." : "Die Angaben sind unvollständig oder ungültig.");
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Bastion.Api").LogError(ex, "API-Aufruf {Operation} ist gescheitert", op.Id);
            result = ApiResult.Fail(StatusCodes.Status500InternalServerError, "In Bastion ist ein Fehler aufgetreten. Einzelheiten stehen im Server-Protokoll.");
        }
        finally { foreach (var file in files) await file.Content.DisposeAsync(); }
        await WriteAsync(http, result);
    }

    // ---- Wer fragt ----
    /// <summary>Prüft Key oder Anmeldung und schreibt sonst gleich die Antwort.</summary>
    /// <returns>Die Sprache der Antwort, null = abgelehnt. Setzen muss sie der Aufrufer, was eine Methode mit await setzt, gilt nach ihr nicht mehr.</returns>
    /// <param name="keyOnly">Die Anmeldung im Browser zählt nicht, nur ein Key.</param>
    internal static async Task<Speech?> SignInAsync(HttpContext http, bool keyOnly = false)
    {
        http.Response.Headers.CacheControl = "no-store";
        var languages = http.RequestServices.GetRequiredService<LanguageStore>();
        var wish = languages.Find(http.Request.Query["lang"]);
        var secret = SecretIn(http.Request.Headers.Authorization.ToString()) ?? http.Request.Headers[KeyHeader].ToString();
        if (secret.Length > 0)
        {
            // Kommt ein Key mit, zählt nur er, auch wenn jemand nebenbei angemeldet ist.
            http.User = new();
            if (secret.StartsWith(McpConnections.Marker, StringComparison.Ordinal)) return await ProgramAsync(http, secret, keyOnly, Speak(languages, wish ?? Preferred(http, languages)));
            var keys = http.RequestServices.GetRequiredService<ApiKeys>();
            var found = await keys.CheckAsync(secret, http.Connection.RemoteIpAddress, http.RequestAborted);
            Texts.Current = Speak(languages, wish ?? languages.Find(found.Key?.Language) ?? Preferred(http, languages));
            if (found.Error is { } error)
            {
                // Ein echter Key, der gerade nicht gilt, ist kein Rateversuch und sperrt niemanden aus.
                await http.RequestServices.GetRequiredService<LoginLog>().WriteAsync(null, found.Key is { } own ? ApiKeys.UserPrefix + own.Name : "API", "login.failed", found.Key is { } known ? new AuditTarget("apikey", known.Name) { Id = known.Id } : "API", error: error, counts: found.Key is null);
                await RefuseAsync(http, found.Status, error, keyOnly, invalid: true);
                return null;
            }
            var key = found.Key!;
            if (!keys.Count(key.Id))
            {
                http.Response.Headers.RetryAfter = "60";
                await WriteAsync(http, ApiResult.Fail(StatusCodes.Status429TooManyRequests, $"Zu viele Anfragen. Ein API-Key darf {ApiKeys.PerMinute} Mal in der Minute anfragen."));
                return null;
            }
            http.User = ApiKeys.Principal(key);
            await keys.TouchAsync(key, http.Connection.RemoteIpAddress, http.RequestAborted);
            return Texts.Current;
        }
        if (!keyOnly && http.User.Identity is { IsAuthenticated: true, AuthenticationType: CookieAuthenticationDefaults.AuthenticationScheme })
        {
            // Swagger in Bastion selbst: Wer angemeldet ist, probiert mit seinen eigenen Rechten. Das Cookie schickt der Browser von sich aus mit, deshalb gehört das Formular-Token dazu.
            var own = languages.For(http);
            Texts.Current = wish is null ? own : Speak(languages, wish);
            if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http)) return Texts.Current;
            await WriteAsync(http, ApiResult.Fail(StatusCodes.Status400BadRequest, "Ohne API-Key geht das nur aus der Swagger-Seite von Bastion."));
            return null;
        }
        Texts.Current = Speak(languages, wish ?? Preferred(http, languages));
        await RefuseAsync(http, StatusCodes.Status401Unauthorized, "Es fehlt ein API-Key. Schick ihn im Header „Authorization: Bearer …“ oder „X-API-Key“ mit.", keyOnly);
        return null;
    }

    /// <summary>Ein KI-Programm, das über die Bastion-Anmeldung verbunden ist (ab 0.95.0). Sein Zugang gilt nur für den MCP-Server.</summary>
    private static async Task<Speech?> ProgramAsync(HttpContext http, string token, bool mcp, Speech speech)
    {
        Texts.Current = speech;
        var connections = http.RequestServices.GetRequiredService<McpConnections>();
        var (connection, known) = mcp ? await connections.CheckAsync(token, http.RequestAborted) : (null, true);
        // Ein abgelaufener oder getrennter Zugang ist Alltag, nur ein erfundener ist ein Rateversuch.
        if (!known) await http.RequestServices.GetRequiredService<LoginLog>().WriteAsync(null, "MCP", "login.failed", "MCP", error: "Der Zugang ist ungültig.");
        if (connection is null)
        {
            await RefuseAsync(http, StatusCodes.Status401Unauthorized, mcp ? "Der Zugang gilt nicht mehr. Verbinde das Programm neu." : "Dieser Zugang gilt nur für den MCP-Server. Nimm für die API einen API-Key.", mcp, invalid: true);
            return null;
        }
        if (!http.RequestServices.GetRequiredService<ApiKeys>().Count(connection.Id))
        {
            http.Response.Headers.RetryAfter = "60";
            await WriteAsync(http, ApiResult.Fail(StatusCodes.Status429TooManyRequests, $"Zu viele Anfragen. Ein Programm darf {ApiKeys.PerMinute} Mal in der Minute anfragen."));
            return null;
        }
        http.User = McpConnections.Principal(connection);
        await connections.TouchAsync(connection, http.Connection.RemoteIpAddress, http.RequestAborted);
        return speech;
    }

    /// <summary>
    /// Der Key aus „Authorization“. Manche Programme setzen „Bearer“ selbst davor, andere schicken genau das Eingetippte.
    /// Deshalb geht es auch ohne und doppelt.
    /// </summary>
    internal static string? SecretIn(string header)
    {
        const string scheme = "Bearer ";
        var (rest, bare) = (header.Trim(), header.TrimStart().StartsWith(ApiKeys.Marker, StringComparison.Ordinal));
        while (rest.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) (rest, bare) = (rest[scheme.Length..].Trim(), true);
        return bare ? rest : null;
    }

    private static Speech Speak(LanguageStore languages, Language? language)
    {
        language ??= languages.Find(languages.Default) ?? Language.German;
        return new(language, DateStyle.For(languages.DefaultDates.Length > 0 ? languages.DefaultDates : null, language));
    }

    private static Language? Preferred(HttpContext http, LanguageStore languages)
        => http.Request.GetTypedHeaders().AcceptLanguage.OrderByDescending(l => l.Quality ?? 1).Select(l => l.Value.ToString()).Select(w => languages.Find(w) ?? languages.Find(w.Split('-')[0])).FirstOrDefault(l => l is not null);

    /// <param name="mcp">Ein KI-Programm erfährt dazu, wo es sich anmelden kann.</param>
    private static Task RefuseAsync(HttpContext http, int status, string error, bool mcp = false, bool invalid = false)
    {
        if (status == StatusCodes.Status401Unauthorized) http.Response.Headers.WWWAuthenticate = mcp ? McpSignIn.Challenge(http.Request, http.RequestServices.GetRequiredService<McpRules>(), invalid) : "Bearer realm=\"Bastion\"";
        return WriteAsync(http, ApiResult.Fail(status, error));
    }

    // ---- Lesen und antworten ----
    private static async Task<(JsonObject? Args, ApiResult? Error)> ReadAsync(HttpContext http, ResolvedOperation target, List<ApiFile> files)
    {
        var args = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        var takesFile = target.File is not null || target.Operation.RawBody;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit && !http.RequestServices.GetRequiredService<DemoMode>().Enabled) limit.MaxRequestBodySize = takesFile ? MaxFile : MaxJson;
        foreach (var (name, values) in http.Request.Query)
        {
            if (name == "lang") continue;
            // „?days[audit]=90“ für eine Zuordnung.
            if (name.IndexOf('[') is > 0 and var open && name.EndsWith(']') && target.Parameters.Any(p => p.Name.Equals(name[..open], StringComparison.OrdinalIgnoreCase)))
            {
                if (args[name[..open]] is not JsonObject map) args[name[..open]] = map = [];
                map[name[(open + 1)..^1]] = values[0];
                continue;
            }
            args[name] = values.Count == 1 && !IsList(target, name) ? values[0] : new JsonArray([.. values.Select(v => JsonValue.Create(v))]);
        }
        var type = http.Request.ContentType ?? "";
        if (target.Operation.RawBody)
        {
            if (http.Request.ContentLength is null or > 0) files.Add(await KeepAsync(http.Request.Body, "file", type, http.RequestAborted));
        }
        else if (type.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            var boundary = HeaderUtilities.RemoveQuotes(MediaTypeHeaderValue.Parse(type).Boundary).Value;
            if (string.IsNullOrEmpty(boundary)) return (null, ApiResult.Fail(StatusCodes.Status400BadRequest, "Die Angaben sind unvollständig oder ungültig."));
            var reader = new MultipartReader(boundary, http.Request.Body);
            while (await reader.ReadNextSectionAsync(http.RequestAborted) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var header)) continue;
                var name = HeaderUtilities.RemoveQuotes(header.Name).ToString();
                if (header.FileName.HasValue || header.FileNameStar.HasValue)
                {
                    if (!takesFile || files.Count >= 100) return (null, ApiResult.Fail(StatusCodes.Status400BadRequest, "Hier gehört keine Datei hin."));
                    var file = HeaderUtilities.RemoveQuotes(header.FileNameStar.HasValue ? header.FileNameStar : header.FileName).ToString();
                    files.Add(await KeepAsync(section.Body, Path.GetFileName(file.Replace('\\', '/')), section.ContentType ?? "application/octet-stream", http.RequestAborted));
                }
                else Add(args, target, name, await new StreamReader(section.Body).ReadToEndAsync(http.RequestAborted));
            }
        }
        else if (type.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            foreach (var (name, values) in await http.Request.ReadFormAsync(http.RequestAborted)) foreach (var value in values) Add(args, target, name, value);
        else if (http.Request.ContentLength is > 0 || http.Request.ContentLength is null && http.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
        {
            JsonNode? body;
            try { body = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted); }
            catch (JsonException ex) { return (null, ApiResult.Fail(StatusCodes.Status400BadRequest, $"Der Körper ist kein gültiges JSON (Zeile {ex.LineNumber + 1}, Zeichen {ex.BytePositionInLine + 1}).")); }
            if (target.Body is { } whole && ApiSchema.Names(whole.Type) is null) args[ApiSchema.WholeBody] = body;
            else if (body is JsonObject fields) foreach (var (name, value) in fields.ToList()) { fields.Remove(name); args[name] = value; }
            else if (body is not null) return (null, ApiResult.Fail(StatusCodes.Status400BadRequest, "Erwartet wird ein JSON-Objekt."));
        }
        // Was im Weg steht, geht vor.
        foreach (var name in target.Operation.PathNames) args[name] = http.Request.RouteValues[name]?.ToString();
        return (args, null);
    }

    private static bool IsList(ResolvedOperation target, string name) => target.Parameters.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (p.Joined || ApiParameters.ItemOf(p.Type) is not null));

    private static void Add(JsonObject args, ResolvedOperation target, string name, string? value)
    {
        if (!IsList(target, name)) args[name] = value;
        else if (args[name] is JsonArray list) list.Add(value);
        else args[name] = new JsonArray(value);
    }

    private static async Task<ApiFile> KeepAsync(Stream from, string name, string type, CancellationToken ct)
    {
        var kept = new SpoolStream();
        await from.CopyToAsync(kept, ct);
        kept.Position = 0;
        return new(name, type, kept);
    }

    private static readonly JsonSerializerOptions Readable = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    /// <summary>Für die openapi.json (ab 0.95.1): Die öffnet man auch im Browser, um darin zu lesen.</summary>
    internal static readonly JsonSerializerOptions Pretty = new(Readable) { WriteIndented = true };

    internal static async Task WriteAsync(HttpContext http, ApiResult result, JsonSerializerOptions? format = null)
    {
        if (!result.Ok) Errors.ErrorScope.Because(result.Json?["error"] is JsonValue reason && reason.TryGetValue(out string? text) ? text : "");
        http.Response.StatusCode = result.Status;
        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (result.File is { } file)
        {
            await using (file.Content)
            {
                file.Content.Position = 0;
                http.Response.ContentType = file.ContentType;
                http.Response.ContentLength = file.Content.Length;
                var header = new ContentDispositionHeaderValue("attachment");
                header.SetHttpFileName(file.Name);
                http.Response.Headers.ContentDisposition = header.ToString();
                await file.Content.CopyToAsync(http.Response.Body, http.RequestAborted);
            }
            return;
        }
        http.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(http.Response.Body, result.Json, format ?? Readable, http.RequestAborted);
    }
}

/// <summary>Die Beschreibung der API, einmal je Sprache zusammengestellt.</summary>
public sealed class ApiDocument(ApiParameters parameters)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonObject> _done = new(StringComparer.Ordinal);

    public async Task<JsonObject> GetAsync()
    {
        var language = Texts.Current.Language;
        var key = $"{language.Code} {language.Stamp}";
        if (_done.TryGetValue(key, out var known)) return known;
        if (_done.Count > 20) _done.Clear();
        return _done[key] = await OpenApi.BuildAsync(parameters, AppInfo.Version);
    }
}
