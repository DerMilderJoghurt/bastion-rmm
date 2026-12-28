using System.Diagnostics;
using System.Text.RegularExpressions;
using Bastion.Server.Api;
using Bastion.Server.Auth;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Errors;

/// <summary>
/// Begleitet eine Anfrage oder eine Meldung vom Agent (ab 0.98.0). Was unterwegs gemeldet wird, landet hier, damit der Eintrag im Fehler-Protokoll auch die Ausnahme
/// und den Grund kennt, die sonst nur im Server-Protokoll stehen.
/// </summary>
public sealed class ErrorScope
{
    private static readonly AsyncLocal<ErrorScope?> Ambient = new();

    /// <summary>null = Aufgabe im Hintergrund, auch wenn eine Anfrage sie angestoßen hat und längst beantwortet ist.</summary>
    internal static ErrorScope? Current => Ambient.Value is { _done: false } scope ? scope : null;
    internal static ErrorScope Begin(Action<Exception?, string, string>? report = null) => Ambient.Value = new() { Report = report };

    private volatile bool _done;
    internal void End() => _done = true;

    /// <summary>Bei Meldungen vom Agent: gleich eintragen, die Verbindung bleibt ja offen.</summary>
    internal Action<Exception?, string, string>? Report { get; private init; }
    internal Exception? Caught { get; set; }
    /// <summary>Der Fehler stand als solcher im Protokoll, auch wenn die Antwort in Ordnung war.</summary>
    internal bool Serious { get; set; }
    internal string Reason { get; private set; } = "";
    internal string Code { get; private set; } = "";

    /// <summary>Grund für die Ablehnung der laufenden Anfrage. Der erste gilt.</summary>
    public static void Because(string reason, string code = "")
    {
        if (Current is not { } scope) return;
        if (scope.Reason.Length == 0) scope.Reason = reason;
        if (scope.Code.Length == 0) scope.Code = code;
    }
}

/// <summary>Trägt jede Anfrage ein, die der Server mit einem Fehler beantwortet hat.</summary>
public static partial class ErrorRequests
{
    /// <summary>
    /// 401 heißt nur „nicht angemeldet“, 404 „gibt es nicht“: Beides kommt ständig vor und sagt nichts über Bastion. Was ein Gerät hinter einem Tunnel antwortet, gehört dem Gerät,
    /// und die Zustandsprüfung von Docker fragt alle paar Sekunden.
    /// </summary>
    internal static bool Counts(int status, string path)
        => status is >= 400 and <= 599 and not StatusCodes.Status401Unauthorized and not StatusCodes.Status404NotFound && !Foreign(path);

    private static bool Foreign(string path) => new PathString(path).StartsWithSegments("/tunnel") || new PathString(path).StartsWithSegments("/healthz");

    public static void UseErrorLog(this WebApplication app)
    {
        var errors = app.Services.GetRequiredService<ErrorLog>();
        var setup = app.Services.GetRequiredService<SetupState>();
        app.Use(async (http, next) =>
        {
            var scope = ErrorScope.Begin();
            Exception? thrown = null;
            try { await next(http); }
            catch (Exception ex) { thrown = ex; throw; }
            finally
            {
                scope.End();
                // Vor der Ersteinrichtung bekommen Agents mit Absicht eine Absage.
                if (setup.Code is null && Read(http, scope, thrown) is { } fact) errors.Add(fact);
            }
        });
    }

    internal static ErrorFact? Read(HttpContext http, ErrorScope scope, Exception? thrown)
    {
        var handled = http.Features.Get<IExceptionHandlerFeature>();
        var ex = thrown ?? handled?.Error ?? scope.Caught;
        if (http.RequestAborted.IsCancellationRequested || ErrorFact.IsStop(ex)) return null;
        var path = http.Request.Path.Value ?? "/";
        var status = thrown is null ? http.Response.StatusCode : thrown is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError;
        // Fehlt ein Recht, schickt die Anmeldung den Browser mit einer Umleitung auf die Hinweisseite.
        if (status is StatusCodes.Status302Found && http.Response.Headers.Location.ToString() is var to && ForbiddenPage().IsMatch(to)) status = StatusCodes.Status403Forbidden;
        if (!Counts(status, path))
        {
            if (!scope.Serious || ex is null || Foreign(path)) return null;
            status = 0;
        }
        var endpoint = handled?.Endpoint ?? http.GetEndpoint();
        var values = handled?.RouteValues ?? http.Request.RouteValues;
        var handler = http.Request.Query["handler"].ToString() is { Length: > 0 and <= 40 } name && name.All(char.IsAsciiLetter) ? name : "";
        var known = (endpoint as RouteEndpoint)?.RoutePattern.RawText;
        var address = AddressOf(known, path) + (handler.Length > 0 ? "?handler=" + handler : "");
        // Ids sind keine Geheimnisse und helfen beim Suchen, alles andere aus dem Weg könnte ein Token sein.
        var ids = string.Join(", ", values.Where(v => v.Key.EndsWith("id", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(v.Value?.ToString(), out _)).Select(v => $"{v.Key} {v.Value}"));
        return ErrorFact.Of(ErrorSources.Request, status, Verb(http.Request.Method), address, ex, scope.Code, scope.Reason, WhoIs(http), DateTimeOffset.UtcNow, "",
            $"{Verb(http.Request.Method)} {address}{(ids.Length > 0 ? $" ({ids})" : "")}", scope.Reason.Length > 0 ? $"Grund: {scope.Reason}" : null);
    }

    private static string Verb(string method) => method.Length <= 10 && method.All(char.IsAsciiLetterUpper) ? method : "?";

    /// <summary>Weg, wie er im Programm steht: Statt Ids und Tokens stehen dort Punkte. Ohne bekannten Weg könnte jemand beliebig viele erfinden, deshalb zählt dann nur der Anfang.</summary>
    internal static string AddressOf(string? pattern, string path)
    {
        if (pattern is not null) return "/" + Slot().Replace(pattern, "…").Trim('/');
        var first = path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return first.Length is > 0 and <= 24 && first.All(c => char.IsAsciiLetterLower(c) || c is '-' or '.') ? $"/{first}/…" : "/…";
    }

    internal static ErrorWho WhoIs(HttpContext http)
    {
        var user = http.User;
        if (Guid.TryParse(user.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, out var agent)) return new(ErrorWho.Device, "", agent);
        var name = user.Identity?.IsAuthenticated == true ? user.Identity.Name ?? "" : "";
        if (name.Length > 0 && user.HasClaim(c => c.Type == UserAccess.ApiKeyClaim))
            return name.StartsWith(McpConnections.UserPrefix, StringComparison.Ordinal) ? new(ErrorWho.Program, name[McpConnections.UserPrefix.Length..])
                : new(ErrorWho.Key, name.StartsWith(ApiKeys.UserPrefix, StringComparison.Ordinal) ? name[ApiKeys.UserPrefix.Length..] : name);
        if (name.Length > 0) return new(ErrorWho.User, name);
        return http.Connection.RemoteIpAddress is { } ip ? new(ErrorWho.Ip, AccessEntry.Plain(ip).ToString()) : ErrorWho.Bastion;
    }

    [GeneratedRegex(@"\{(?:[^{}]|\{\{|\}\})*\}")] private static partial Regex Slot();
    [GeneratedRegex(@"^(?:https?://[^/]+)?/forbidden(?:\?|$)", RegexOptions.IgnoreCase)] private static partial Regex ForbiddenPage();
}

/// <summary>Trägt ein, was bei Meldungen der Agents schiefgeht. SignalR sagt davon sonst nur dem Agent Bescheid.</summary>
public sealed class ErrorHubFilter(ErrorLog errors, ILogger<ErrorHubFilter> logger) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext call, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        object? result = null;
        await WatchAsync(call.Context, call.HubMethodName, async () => result = await next(call));
        return result;
    }

    public Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next) => WatchAsync(context.Context, "OnConnected", () => next(context));

    public Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next) => WatchAsync(context.Context, "OnDisconnected", () => next(context, exception));

    [StackTraceHidden]
    internal async Task WatchAsync(HubCallerContext caller, string method, Func<Task> run)
    {
        var reported = false;
        var who = Guid.TryParse(caller.User?.FindFirst(AgentAuthenticationHandler.AgentIdClaim)?.Value, out var id) ? new ErrorWho(ErrorWho.Device, "", id)
            : caller.GetHttpContext()?.Connection.RemoteIpAddress is { } ip ? new(ErrorWho.Ip, AccessEntry.Plain(ip).ToString()) : ErrorWho.Bastion;
        void Report(Exception? ex, string message, string group)
        {
            if (ErrorFact.IsStop(ex)) return;
            reported = true;
            errors.Add(ErrorFact.Of(ErrorSources.Agent, StatusCodes.Status500InternalServerError, "", method, ex, "", message, who, DateTimeOffset.UtcNow, group, message));
        }
        var scope = ErrorScope.Begin(Report);
        try { await run(); }
        // Hat die Meldung ihren Fehler schon selbst ins Protokoll geschrieben, steht er bereits hier.
        catch (Exception ex) when (!reported && !caller.ConnectionAborted.IsCancellationRequested) { Report(ex, "", ""); throw; }
        // Das Gerät hat sich mittendrin getrennt, zum Beispiel beim Aktualisieren des Agents. SignalR meldete das sonst als Fehler. Die Antwort kommt nicht mehr an, deshalb schickt der Agent alles Wichtige noch einmal.
        catch (Exception ex) when (ErrorFact.IsStop(ex) && caller.ConnectionAborted.IsCancellationRequested) { logger.LogInformation("Meldung {Method} von {AgentId} abgebrochen, die Verbindung ist getrennt", method, who.Id); }
        finally { scope.End(); }
    }
}

/// <summary>Liest im Server-Protokoll mit: Dort meldet jeder Teil von Bastion, was ihm im Hintergrund misslungen ist.</summary>
public sealed class ErrorLogProvider(ErrorLog errors) : ILoggerProvider
{
    private static readonly string Own = typeof(ErrorLog).Namespace!;

    /// <summary>Nur Bastion selbst und das Ende eines Dienstes. ASP.NET und die Datenbank melden dieselben Fehler noch einmal.</summary>
    internal static bool Listens(string category) => (category.StartsWith("Bastion", StringComparison.Ordinal) || category.StartsWith("Microsoft.Extensions.Hosting", StringComparison.Ordinal)) && !category.StartsWith(Own, StringComparison.Ordinal);

    public ILogger CreateLogger(string categoryName) => Listens(categoryName) ? new Listener(errors, categoryName) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    public void Dispose() { }

    private sealed class Listener(ErrorLog errors, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level is >= LogLevel.Warning and not LogLevel.None;

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? ex, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level) || ex is null && level < LogLevel.Error || ErrorFact.IsStop(ex)) return;
            var message = formatter(state, ex);
            var values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
            var template = values.FirstOrDefault(v => v.Key == "{OriginalFormat}").Value as string ?? message;
            var scope = ErrorScope.Current;
            if (scope is { Report: null })
            {
                // Die Anfrage läuft noch. Ob daraus ein Fehler wird, entscheidet ihre Antwort.
                scope.Caught ??= ex;
                scope.Serious |= level >= LogLevel.Error && ex is not null;
                return;
            }
            if (scope?.Report is { } report) { report(ex, message, template); return; }
            var who = values.FirstOrDefault(v => v.Key == "AgentId").Value is Guid id ? new ErrorWho(ErrorWho.Device, "", id) : ErrorWho.Bastion;
            errors.Add(ErrorFact.Of(ErrorSources.Task, 0, "", category[(category.LastIndexOf('.') + 1)..], ex, "", message, who, DateTimeOffset.UtcNow, template, message));
        }
    }
}
