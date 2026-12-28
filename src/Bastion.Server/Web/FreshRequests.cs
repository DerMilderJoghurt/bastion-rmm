using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Web;

/// <summary>
/// Seiten, die sich im Hintergrund aktualisieren (ab 0.98.0, wwwroot/js/fresh.js). Der Browser holt sie mit der Kopfzeile <see cref="Header"/>. Das ist kein Besuch:
/// Es zählt nicht als „Zuletzt verwendet“, und eine Meldung, die auf die nächste Seite wartet, bleibt für diese liegen.
/// </summary>
public static partial class FreshRequests
{
    public const string Header = "X-Bastion-Fresh";
    /// <summary>Dauert es länger, steht es als Warnung im Log.</summary>
    internal static readonly TimeSpan Slow = TimeSpan.FromSeconds(3);

    public static bool IsFresh(this HttpRequest request) => HttpMethods.IsGet(request.Method) && request.Headers.ContainsKey(Header);

    /// <summary>Lässt wartende Meldungen liegen. Gespeichert werden sie kurz vor dem Senden, der zuletzt angemeldete Aufruf kommt dabei zuerst dran.</summary>
    internal sealed class KeepMessages : IAlwaysRunResultFilter
    {
        public void OnResultExecuting(ResultExecutingContext context)
        {
            if (!context.HttpContext.Request.IsFresh() || context.Controller is not PageModel page) return;
            context.HttpContext.Response.OnStarting(() => { page.TempData.Keep(); return Task.CompletedTask; });
        }
        public void OnResultExecuted(ResultExecutedContext context) { }
    }

    /// <summary>Schreibt mit, wie lange das Aktualisieren dauert.</summary>
    public static void UseFreshRequestLog(this WebApplication app)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bastion.Server.Web.FreshRequests");
        app.Use(async (http, next) =>
        {
            if (!http.Request.IsFresh()) { await next(http); return; }
            var from = Stopwatch.GetTimestamp();
            await next(http);
            var took = Stopwatch.GetElapsedTime(from);
            // Nur der Pfad: In der Adresse können Suchbegriffe stehen.
            if (took >= Slow) SlowPage(log, http.Request.Path, (long)took.TotalMilliseconds, http.Response.StatusCode);
            else Refreshed(log, http.Request.Path, (long)took.TotalMilliseconds, http.Response.StatusCode);
        });
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Seite {Path} im Hintergrund aktualisiert: {Milliseconds} ms, Status {Status}")]
    private static partial void Refreshed(ILogger log, string path, long milliseconds, int status);
    [LoggerMessage(Level = LogLevel.Warning, Message = "Seite {Path} im Hintergrund zu aktualisieren dauerte {Milliseconds} ms (Status {Status}). Der Browser holt sie jetzt seltener.")]
    private static partial void SlowPage(ILogger log, string path, long milliseconds, int status);
}
