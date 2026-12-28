using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Languages;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;

namespace Bastion.Server.Api;

/// <summary>
/// Führt eine Funktion der API aus (ab 0.93.0), nach dem Vorbild von MirrorSync: Bastion ruft dieselbe Seite auf wie der Browser, mit der Identität des Keys.
/// Rechte, Prüfungen, Meldungen und der Eintrag im Activity Feed sind damit dieselben wie beim Klick, und eine Prüfung kann nicht an einer der beiden Stellen fehlen.
/// Der MCP-Server (ab 0.94.0) ruft dieselbe Methode auf.
/// </summary>
public sealed class ApiRunner(ApiParameters parameters, IServiceScopeFactory scopes, IHttpContextAccessor accessor, DemoMode demo, ILogger<ApiRunner> logger)
{
    internal const string NotFound = "Das gibt es nicht, oder du darfst es nicht sehen.";
    internal const string Denied = "Dafür fehlt das Recht.";
    private const string Invalid = "Die Angaben sind unvollständig oder ungültig.";

    /// <param name="args">Alle Angaben, egal ob aus dem Weg, der Adresse oder dem Körper.</param>
    /// <param name="preview">Nur prüfen und vergleichen, nichts ausführen.</param>
    public async Task<ApiResult> RunAsync(HttpContext outer, Operation op, JsonObject args, IReadOnlyList<ApiFile> files, CancellationToken ct, ApiPreview? preview = null)
    {
        var target = await parameters.ResolveAsync(op);
        var speech = Texts.Current;
        // Ohne den Ablauf der äußeren Anfrage: Der innere Aufruf setzt einen eigenen HttpContext, und der äußere soll seinen behalten.
        Task<ApiResult> run;
        using (ExecutionContext.SuppressFlow())
            run = Task.Run(async () =>
            {
                Texts.Current = speech;
                return await RunInnerAsync(outer, target, Copy(args), files, preview, ct);
            }, CancellationToken.None);
        return await run;
    }

    /// <summary>Kopie, bei der Groß- und Kleinschreibung der Namen nicht zählt. Von zwei gleichen gilt der letzte.</summary>
    internal static JsonObject Copy(JsonObject args)
    {
        var copy = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
        foreach (var (name, value) in args) copy[name] = value?.DeepClone();
        return copy;
    }

    private async Task<ApiResult> RunInnerAsync(HttpContext outer, ResolvedOperation target, JsonObject args, IReadOnlyList<ApiFile> files, ApiPreview? preview, CancellationToken ct)
    {
        var op = target.Operation;
        var body = target.Body;
        if (Check(target, args, body, files) is { } wrong) return ApiResult.Fail(StatusCodes.Status400BadRequest, wrong);
        if (op.Target is FormsTarget) return await SettingsAsync(outer, target, args, ct);
        if (op.Merges && await MergeAsync(outer, target, args, preview, ct) is { } failed) return failed;
        if (op.State is not null && await StateAsync(outer, target, args, preview, ct) is { } missing) return missing;

        await using var scope = scopes.CreateAsyncScope();
        // Ist die Antwort eine Datei, liest sie erst der Aufrufer, dann bleibt der Puffer offen.
        var buffer = new SpoolStream();
        var keep = false;
        await using var _ = new Closer(() => keep ? null : buffer);
        var call = new InnerCall();
        var (http, error) = Build(outer, target, args, files, scope.ServiceProvider, buffer, ct);
        if (error is not null) return ApiResult.Fail(StatusCodes.Status400BadRequest, error);
        call.Attach(http);
        if (demo.Enabled && !op.Reads && DemoGuard.Check(target.InnerVerb, http.Request.Path, target.Handler) != DemoGuard.Answer.Allow) return ApiResult.Fail(StatusCodes.Status403Forbidden, DemoMode.Refused);
        if (preview is not null) return new(StatusCodes.Status200OK, null);
        accessor.HttpContext = http;
        var created = new List<object>();
        if (op.Method == "POST") scope.ServiceProvider.GetRequiredService<BastionDbContext>().SavingChanges += (db, _) => created.AddRange(((BastionDbContext)db!).ChangeTracker.Entries().Where(e => e.State == EntityState.Added && e.Entity is not AuditEntity).Select(e => e.Entity));
        await target.Endpoint.RequestDelegate!(http);
        var result = await AnswerAsync(target, http, call, buffer, ct);
        // Seiten leiten nach dem Anlegen nur weiter. Wer über die API anlegt, braucht die Id für den nächsten Aufruf.
        if (result is { Status: 200, Json: JsonObject answer } && !answer.ContainsKey("id") && created is [var only] && only.GetType().GetProperty("Id")?.GetValue(only) is Guid id) answer["id"] = id;
        keep = result.File is not null;
        return result;
    }

    private sealed class Closer(Func<IAsyncDisposable?> what) : IAsyncDisposable { public ValueTask DisposeAsync() => what()?.DisposeAsync() ?? ValueTask.CompletedTask; }

    /// <summary>Unbekannte und fehlende Angaben. Ein Tippfehler im Namen soll nicht still untergehen.</summary>
    private static string? Check(ResolvedOperation target, JsonObject args, ApiParameter? body, IReadOnlyList<ApiFile> files)
    {
        var known = target.Parameters.Where(p => p.Kind == ParameterKind.Simple).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var open = body is not null && ApiSchema.Names(body.Type) is var names && names is null;
        if (body is not null && !open) known.UnionWith(ApiSchema.Names(body.Type)!.Except(target.Operation.Hidden, StringComparer.OrdinalIgnoreCase));
        if (body is not null && open) known.Add(ApiSchema.WholeBody);
        if (!open && args.FirstOrDefault(a => !known.Contains(a.Key)).Key is { } odd)
            return known.Count == 0 ? $"Die Angabe „{odd}“ gibt es hier nicht." : $"Die Angabe „{odd}“ gibt es hier nicht. Möglich sind: {string.Join(", ", known.Order(StringComparer.OrdinalIgnoreCase))}.";
        if (target.Parameters.FirstOrDefault(p => p.Kind == ParameterKind.Simple && p.Required && args[p.Name] is null) is { } missing) return $"Die Angabe „{missing.Name}“ fehlt.";
        if (body is not null && !open && target.Operation.Needed.FirstOrDefault(n => known.Contains(n) && args[n] is null) is { } needed) return $"Die Angabe „{needed}“ fehlt.";
        if ((target.File is { Required: true } || target.Operation.RawBody) && files.Count == 0) return "Die Datei fehlt.";
        return target.Operation.Choices.FirstOrDefault(c => args[c.Key] is JsonValue v && !c.Value.Contains(v.ToString())) is { Key: { } key, Value: { } values } ? $"„{key}“ muss eins davon sein: {string.Join(", ", values)}." : null;
    }

    // ---- Die innere Anfrage ----
    private static (HttpContext Http, string? Error) Build(HttpContext outer, ResolvedOperation target, JsonObject args, IReadOnlyList<ApiFile> files, IServiceProvider services, Stream answer, CancellationToken ct)
    {
        var op = target.Operation;
        var http = New(outer, services, answer, ct);
        var form = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in op.Fixed) form[name] = value is null ? "" : value.ToJsonString().Trim('"');
        foreach (var p in target.Parameters.Where(p => p.Kind == ParameterKind.Simple))
        {
            if (!args.TryGetPropertyValue(p.Name, out var value)) continue;
            if (ApiParameters.Write(form, p, value) is { } error) return (http, error);
            if (target.Body is not null) args.Remove(p.Name);
        }
        foreach (var (name, field) in op.Inside) if (form.TryGetValue(name, out var value)) args[field] = value.ToString();
        Route(http, target, form);
        http.Request.Method = target.InnerVerb;
        var query = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);
        if (target.Handler is { Length: > 0 } handler) query["handler"] = handler;
        var body = target.Body;
        // Seiten nehmen Einfaches beim Ändern aus dem Formular, alles andere aus der Adresse.
        var inForm = target.InnerVerb != "GET" && body is null && !op.RawBody && op.Target is PageTarget;
        if (!inForm) foreach (var (name, value) in form) query[name] = value;
        http.Request.QueryString = QueryString.Create(query);
        if (inForm)
        {
            var list = new FormFileCollection();
            foreach (var file in files) list.Add(new FormFile(file.Content, 0, file.Content.Length, target.File?.Handler ?? "file", file.Name) { Headers = new HeaderDictionary(), ContentType = file.ContentType });
            http.Request.ContentType = "multipart/form-data";
            http.Features.Set<IFormFeature>(new FormFeature(new FormCollection(form, list)));
        }
        else if (op.RawBody && files is [var raw, ..])
        {
            http.Request.ContentType = raw.ContentType;
            (http.Request.Body, http.Request.ContentLength) = (raw.Content, raw.Content.Length);
        }
        else if (body is not null)
        {
            var whole = args[ApiSchema.WholeBody];
            var bytes = JsonSerializer.SerializeToUtf8Bytes(ApiSchema.Names(body.Type) is null && whole is not null ? whole : args);
            http.Request.ContentType = "application/json";
            (http.Request.Body, http.Request.ContentLength) = (new MemoryStream(bytes), bytes.Length);
            http.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        }
        return (http, null);
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature { public bool CanHaveBody => true; }

    private static DefaultHttpContext New(HttpContext outer, IServiceProvider services, Stream answer, CancellationToken ct)
    {
        var http = new DefaultHttpContext { RequestServices = services, User = outer.User, RequestAborted = ct, TraceIdentifier = outer.TraceIdentifier };
        (http.Connection.RemoteIpAddress, http.Connection.RemotePort, http.Connection.LocalIpAddress, http.Connection.LocalPort) = (outer.Connection.RemoteIpAddress, outer.Connection.RemotePort, outer.Connection.LocalIpAddress, outer.Connection.LocalPort);
        (http.Request.Scheme, http.Request.Host, http.Request.PathBase, http.Request.Protocol) = (outer.Request.Scheme, outer.Request.Host, outer.Request.PathBase, outer.Request.Protocol);
        http.Request.Headers.UserAgent = outer.Request.Headers.UserAgent;
        http.Request.Headers.Accept = "application/json";
        http.Response.Body = answer;
        Commands.CommandGuard.Set(http, Commands.CommandGuard.Of(outer));
        return http;
    }

    /// <summary>Weg und Werte so, wie sie bei einem Aufruf aus dem Browser aussähen. Der Activity Feed und die Regeln der Demo lesen sie.</summary>
    private static void Route(HttpContext http, ResolvedOperation target, Dictionary<string, StringValues> values)
    {
        var route = new RouteValueDictionary();
        var path = target.Template;
        foreach (var name in ApiParameters.Slots(target.Template))
        {
            var value = values.GetValueOrDefault(name).ToString();
            route[name] = value;
            path = System.Text.RegularExpressions.Regex.Replace(path, @"\{\*{0,2}" + name + @"(?::[^{}]*)?\??\}", Uri.EscapeDataString(value).Replace("$", "$$", StringComparison.Ordinal));
        }
        if (target.Operation.Target is PageTarget page) route["page"] = page.Page;
        if (target.Operation.Target is FormsTarget forms) route["page"] = forms.Page;
        http.Request.Path = "/" + path.Trim('/');
        http.Request.RouteValues = route;
        http.SetEndpoint(target.Endpoint);
    }

    // ---- Formulare lesen und ergänzen ----
    private async Task<(InnerCall Call, IReadOnlyList<PageForm>? Forms, ApiResult? Problem)> FormsAsync(HttpContext outer, ResolvedOperation target, JsonObject args, string? tab, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var buffer = new SpoolStream();
        var http = New(outer, scope.ServiceProvider, buffer, ct);
        var call = new InnerCall { Render = true };
        call.Attach(http);
        var values = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in target.Parameters.Where(p => p.Kind == ParameterKind.Simple && args[p.Name] is not null)) ApiParameters.Write(values, p, args[p.Name]);
        if (tab is not null) values["tab"] = tab;
        Route(http, target, values);
        http.Request.Method = "GET";
        http.Request.QueryString = QueryString.Create(values);
        accessor.HttpContext = http;
        // Ohne Übersetzung, denn die Werte in den Formularen sind Daten.
        var speech = Texts.Current;
        Texts.Current = Texts.Plain;
        try { await target.Endpoint.RequestDelegate!(http); }
        finally { Texts.Current = speech; }
        if (Status(call.Result, http) is var status and not 200) return (call, null, Problem(status));
        buffer.Position = 0;
        using var reader = new StreamReader(buffer);
        return (call, FormReader.Read(await reader.ReadToEndAsync(ct)), null);
    }

    private async Task<ApiResult?> MergeAsync(HttpContext outer, ResolvedOperation target, JsonObject args, ApiPreview? preview, CancellationToken ct)
    {
        var page = await parameters.PageAsync(((PageTarget)target.Operation.Target).Page);
        var (_, forms, problem) = await FormsAsync(outer, target with { Endpoint = parameters.EndpointOf(page) }, args, target.Operation.Tab, ct);
        if (problem is not null) return problem;
        if (Matching(forms!, target, args) is not { } form) return ApiResult.Fail(StatusCodes.Status404NotFound, NotFound);
        foreach (var p in target.Parameters)
        {
            if (p.Kind != ParameterKind.Simple || !form.Has(p)) continue;
            if (!args.ContainsKey(p.Name)) { args[p.Name] = form.Value(p); continue; }
            // Eine Zuordnung, etwa die Tage je Bereich: Auch darin bleibt, was der Aufruf nicht nennt.
            if (args[p.Name] is JsonObject some && form.Value(p) is JsonObject whole)
            {
                if (some.FirstOrDefault(e => !whole.ContainsKey(e.Key)).Key is { } odd) return ApiResult.Fail(StatusCodes.Status400BadRequest, $"„{odd}“ gibt es in „{p.Name}“ nicht. Möglich sind: {string.Join(", ", whole.Select(e => e.Key))}.");
                foreach (var (name, value) in whole) if (!some.ContainsKey(name)) some[name] = value?.DeepClone();
            }
            if (!target.Operation.PathNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) preview?.Add(p.Name, form.Value(p), args[p.Name]);
        }
        return Left(target, args);
    }

    /// <summary>Was weder der Aufruf noch die Seite nennt und trotzdem nötig ist.</summary>
    private static ApiResult? Left(ResolvedOperation target, JsonObject args)
        => target.Parameters.FirstOrDefault(p => p.Kind == ParameterKind.Simple && p.Sure && !target.Operation.NotRequired.Contains(p.Name) && args[p.Name] is null) is { } p ? ApiResult.Fail(StatusCodes.Status400BadRequest, $"Die Angabe „{p.Name}“ fehlt.") : null;

    /// <summary>Gibt es das Formular mehrmals, etwa je Ansprechpartner, zählt das mit derselben Id in den festen Feldern. Ohne Namen kann es auch das zum Abmelden sein, darum das mit den meisten passenden Feldern.</summary>
    internal static PageForm? Matching(IEnumerable<PageForm> forms, ResolvedOperation target, JsonObject args)
        => forms.OrderByDescending(f => target.Parameters.Count(f.Has)).FirstOrDefault(f => f.Handler.Equals(target.Handler, StringComparison.OrdinalIgnoreCase)
            && target.Parameters.All(p => !f.Marks.Contains(p.Handler) || args[p.Name] is not JsonValue given || !Guid.TryParse(given.ToString(), out var id) || !Guid.TryParse(f.Values.GetValueOrDefault(p.Handler)?.FirstOrDefault(), out var own) || id == own));

    private async Task<ApiResult?> StateAsync(HttpContext outer, ResolvedOperation target, JsonObject args, ApiPreview? preview, CancellationToken ct)
    {
        var op = target.Operation;
        var from = (PageTarget)op.Target;
        var page = await parameters.PageAsync(from.Page);
        await using var scope = scopes.CreateAsyncScope();
        await using var buffer = new SpoolStream();
        var http = New(outer, scope.ServiceProvider, buffer, ct);
        var call = new InnerCall();
        call.Attach(http);
        var values = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in target.Parameters.Where(p => p.Kind == ParameterKind.Simple && args[p.Name] is not null)) ApiParameters.Write(values, p, args[p.Name]);
        // Was der Weg der API festlegt, etwa die Art der Vorlage, braucht auch das Lesen.
        foreach (var (name, value) in op.Fixed) values.TryAdd(name, value is null ? "" : value.ToJsonString().Trim('"'));
        Route(http, target, values);
        http.Request.Method = "GET";
        if (op.StateHandler.Length > 0) values["handler"] = op.StateHandler;
        http.Request.QueryString = QueryString.Create(values);
        accessor.HttpContext = http;
        await parameters.EndpointOf(page).RequestDelegate!(http);
        object? source = call.Result is JsonResult { Value: { } answer } ? JsonSerializer.SerializeToNode(answer, JsonSerializerOptions.Web) : call.Page;
        if (Status(call.Result, http) is var status and not 200 || source is null) return Problem(Status(call.Result, http) is 200 ? 404 : Status(call.Result, http));
        if (JsonSerializer.SerializeToNode(op.State!(source, args), JsonSerializerOptions.Web) is not JsonObject state) return ApiResult.Fail(StatusCodes.Status404NotFound, NotFound);
        var names = target.Body is { } body ? ApiSchema.Names(body.Type) : target.Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in state)
        {
            if (op.Hidden.Contains(name) || names is not null && !names.Contains(name)) continue;
            if (!args.ContainsKey(name)) args[name] = value?.DeepClone();
            else if (!op.PathNames.Contains(name, StringComparer.OrdinalIgnoreCase)) preview?.Add(name, value, args[name]);
        }
        return Left(target, args);
    }

    /// <summary>Alle Einstellungen einer Seite. Jeder Block heißt wie das Ende des Wegs, über den man ihn ändert.</summary>
    private async Task<ApiResult> SettingsAsync(HttpContext outer, ResolvedOperation page, JsonObject args, CancellationToken ct)
    {
        var read = page.Operation;
        var all = new JsonObject();
        ApiResult? denied = null;
        var seen = false;
        // Was unter einem Weg der API zusammengehört, darf in der Oberfläche auf mehreren Seiten stehen (ab 0.97.0).
        foreach (var tab in Operations.All.Where(o => o.Merges && o.Target is PageTarget && (o.Path == read.Path || o.Path.StartsWith(read.Path + "/", StringComparison.Ordinal))).GroupBy(o => (((PageTarget)o.Target).Page, o.Tab)))
        {
            var source = await parameters.ResolveAsync(tab.First());
            var (_, forms, problem) = await FormsAsync(outer, source with { Endpoint = parameters.EndpointOf(await parameters.PageAsync(tab.Key.Page)) }, args, tab.Key.Tab, ct);
            // Jede Seite hat ihr eigenes Recht (ab 0.107.0). Was dieser Zugang nicht sehen darf, fehlt in der Antwort.
            if (problem is { Status: StatusCodes.Status403Forbidden }) { denied = problem; continue; }
            if (problem is not null) return problem;
            seen = true;
            foreach (var op in tab)
            {
                var target = await parameters.ResolveAsync(op);
                if (Matching(forms!, target, []) is not { } form) continue;
                var values = new JsonObject();
                foreach (var p in target.Parameters.Where(p => p.Kind == ParameterKind.Simple && form.Has(p))) values[p.Name] = form.Value(p);
                if (values.Count > 0) all[op.Path.Length > read.Path.Length ? op.Path[(read.Path.Length + 1)..] : "general"] = values;
            }
        }
        return !seen && denied is not null ? denied : new(StatusCodes.Status200OK, all);
    }

    // ---- Die Antwort ----
    private static int Status(IActionResult? result, HttpContext http) => result switch
    {
        ForbidResult or ChallengeResult => StatusCodes.Status403Forbidden,
        UnauthorizedResult => StatusCodes.Status403Forbidden,
        IStatusCodeActionResult { StatusCode: { } code } => code,
        null or JsonResult or PageResult or FileResult or ContentResult => http.Response.StatusCode,
        _ => StatusCodes.Status200OK,
    };

    private static ApiResult Problem(int status) => ApiResult.Fail(status switch { 401 => 403, >= 300 and < 400 => 404, _ => status }, status switch { 401 or 403 => Denied, 404 => NotFound, 400 or 415 => Invalid, 413 => "Die Datei ist zu groß.", _ => "Das hat nicht geklappt." });

    private async Task<ApiResult> AnswerAsync(ResolvedOperation target, HttpContext http, InnerCall call, SpoolStream buffer, CancellationToken ct)
    {
        var op = target.Operation;
        var status = Status(call.Result, http);
        // Minimale Wege schreiben direkt, eine Seite reicht ihr Ergebnis über den Filter weiter.
        var written = call.Result is null or JsonResult or ObjectResult or FileResult or ContentResult;
        if (written)
        {
            buffer.Position = 0;
            var json = http.Response.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true;
            if (!json && buffer.Length > 0 && status < 400) return new(status, null, new(FileName(http) ?? op.Id, http.Response.ContentType ?? "application/octet-stream", buffer));
            if (status >= 400 && buffer.Length == 0) return Problem(status);
            return Shape(op, status, buffer.Length > 0 && json ? await JsonNode.ParseAsync(buffer, cancellationToken: ct) : null);
        }
        if (status >= 400) return Problem(status);
        if (op.Reads && call.Page is { } read)
        {
            if (call.Result is not PageResult) return Problem(StatusCodes.Status404NotFound);
            return new(StatusCodes.Status200OK, JsonSerializer.SerializeToNode(op.Shape is { } shape ? shape(read) : null, Texts.Web));
        }
        return Told(call, http);
    }

    private static ApiResult Shape(Operation op, int status, JsonNode? node)
    {
        if (status >= 400) return ApiResult.Fail(status is 401 ? 403 : status, node is JsonObject o ? Said(o) ?? Invalid : Invalid);
        if (node is JsonObject answer && (answer["ok"] is JsonValue ok && ok.TryGetValue(out bool fine) && !fine || !op.Reads && answer["ok"] is null && answer["error"] is JsonValue e && e.TryGetValue(out string? text) && text.Length > 0))
        {
            var error = Said(answer) ?? Invalid;
            answer.Remove("message");
            answer["ok"] = false;
            answer["error"] = error;
            return new(StatusCodes.Status400BadRequest, answer);
        }
        if (op.Trim is { } trim && node is not null) node = trim(node);
        return new(status is 204 ? 200 : status, node ?? new JsonObject { ["ok"] = true });
    }

    private static string? Said(JsonObject answer) => new[] { "error", "message", "problem" }.Select(n => answer[n] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null).FirstOrDefault(s => s is not null);

    private static string? FileName(HttpContext http)
        => http.Response.Headers.ContentDisposition is [{ } text] && Microsoft.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(text, out var header) ? (header.FileNameStar.HasValue ? header.FileNameStar : header.FileName).ToString().Trim('"') : null;

    /// <summary>Was die Seite nach dem Speichern oben anzeigen würde.</summary>
    private ApiResult Told(InnerCall call, HttpContext http)
    {
        string? message = null, error = null;
        var bad = false;
        if (call.Page is { } page)
        {
            foreach (var p in page.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
            {
                if (p.Name == "Message" && p.PropertyType == typeof(string)) message ??= p.GetValue(page) as string;
                else if (p.Name is "Error" or "Failed" or "ActionError" or "Problem" && p.PropertyType == typeof(string)) error ??= p.GetValue(page) as string;
                else if (p.Name is "MessageBad" or "Problem" && p.PropertyType == typeof(bool)) bad |= (bool)p.GetValue(page)!;
            }
            foreach (var (name, value) in page.TempData.ToList())
            {
                if (value is not string text) continue;
                if (name == "Message") message ??= text;
                else if (name is "ActionError" or "Problem" or "Error" or "Failed") error ??= text;
            }
        }
        if (string.IsNullOrEmpty(error) && bad) error = message;
        // Leitet die Seite weiter, hat sie gespeichert. Ein leeres Feld, das ASP.NET nebenbei bemängelt, stört sie dann nicht.
        if (string.IsNullOrEmpty(error) && string.IsNullOrEmpty(message) && call.Result is not Microsoft.AspNetCore.Mvc.ViewFeatures.IKeepTempDataResult && call.State is { IsValid: false } state)
        {
            error = state.SelectMany(s => s.Value!.Errors.Select(e => e.ErrorMessage)).FirstOrDefault(e => e.Length > 0) ?? Invalid;
            logger.LogDebug("API: ungültige Angaben zu {Fields}", string.Join(", ", state.Where(s => s.Value!.Errors.Count > 0).Select(s => s.Key)));
        }
        if (!string.IsNullOrEmpty(error)) return ApiResult.Fail(StatusCodes.Status400BadRequest, error);
        var answer = new JsonObject { ["ok"] = true };
        if (!string.IsNullOrEmpty(message)) answer["message"] = Texts.Say(message);
        // Wer etwas anlegt, landet in der Oberfläche auf der neuen Seite. Die API nennt dafür ihre Id.
        if (call.Result is RedirectToPageResult { RouteValues: { } values } && values.TryGetValue("id", out var id) && id is Guid made && made.ToString() != http.Request.RouteValues.GetValueOrDefault("id")?.ToString()) answer["id"] = made;
        else if (call.Result is RedirectResult { Url: { } url } && System.Text.RegularExpressions.Regex.Match(url, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m && !http.Request.Path.Value!.Contains(m.Value, StringComparison.OrdinalIgnoreCase)) answer["id"] = m.Value;
        return new(StatusCodes.Status200OK, answer);
    }
}
