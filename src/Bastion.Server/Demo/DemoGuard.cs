using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;

namespace Bastion.Server.Demo;

/// <summary>Was Besucher der Demo nicht dürfen (ab 0.72.0): alles, was andere aussperrt, Dateien hochlädt, Agents verbindet oder ein echtes Gerät bräuchte.</summary>
public static partial class DemoGuard
{
    public enum Answer { Allow, Page, Refuse }

    /// <summary>Größer ist kein Formular der Weboberfläche.</summary>
    private const long MaxBody = 2 * 1024 * 1024;

    /// <summary>Wege für Agents, Verbindungen und Downloads. In der Demo gibt es keine Gegenstelle.</summary>
    private static readonly string[] Closed = ["/api/agent", "/api/ai", "/hubs", "/relay", "/tunnel", "/connect", "/login/sso", "/login/saml", "/login/callback", "/api/connect", "/download", "/install/", "/uninstall/", "/setup", "/api/setup", "/api/maintenance/backups/"];

    /// <summary>Hier darf man alles ansehen, aber nichts speichern.</summary>
    private static readonly string[] ReadOnly =
        ["/settings/sso", "/settings/address", "/settings/certificate", "/settings/ai", "/settings/workflows", "/settings/users", "/settings/roles", "/settings/branding", "/settings/extensions", "/settings/package-sources", "/settings/package-storage", "/settings/maintenance", "/settings/agent-version", "/settings/agent-tools", "/settings/sensors", "/settings/mibs", "/settings/language", "/settings/signin", "/settings/access", "/settings/api", "/settings/notifications", "/api/chat/file", "/api/maintenance", "/account"];

    [GeneratedRegex(@"^/devices/[0-9a-f-]{36}/(remote|shell|ssh|console|files|background|tunnel)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex LivePage();

    /// <summary>Seiten, die eine Verbindung zum Gerät aufbauen, und Downloads, mit ihrem Namen im vierten Fall.</summary>
    public static string? Feature(string? key) => key?.ToLowerInvariant() switch
    {
        "remote" => "Die Fernwartung", "shell" => "Das Terminal", "ssh" => "SSH im Browser", "console" => "Die Konsole", "files" => "Den Dateibrowser", "background" => "Den Hintergrundmodus", "tunnel" => "Den Tunnel zum Gerät", "download" => "Downloads", _ => null,
    };

    public static Answer Check(string method, string path, string? handler)
    {
        // Die Liste der eigenen Verbindungen fragt jede Seite ab, hier ist sie immer leer.
        if (HttpMethods.IsGet(method) && path.TrimEnd('/').Equals("/api/connect", StringComparison.OrdinalIgnoreCase)) return Answer.Allow;
        if (Closed.Any(p => p.EndsWith('/') ? path.StartsWith(p, StringComparison.OrdinalIgnoreCase) : new PathString(path).StartsWithSegments(p))) return Answer.Refuse;
        var reading = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
        if (LivePage().IsMatch(path)) return reading ? Answer.Page : Answer.Refuse;
        if (reading) return Answer.Allow;
        // Eigene Vorlieben zur Anzeige sperren niemanden aus.
        if (path.TrimEnd('/').Equals("/account", StringComparison.OrdinalIgnoreCase) && handler?.ToLowerInvariant() is "open" or "remote" or "language" or "search" or "display") return Answer.Allow;
        if (path.TrimEnd('/').Equals("/settings/sensors", StringComparison.OrdinalIgnoreCase) && handler?.ToLowerInvariant() is "start" or "startreset" or "startdelay") return Answer.Allow;
        // Regeln und Zeiten lassen sich ausprobieren. Verschickt wird in der Demo nichts.
        if (path.TrimEnd('/').Equals("/settings/notifications", StringComparison.OrdinalIgnoreCase) && handler?.ToLowerInvariant() is "save" or "switch" or "move" or "delete" or "drop" or "timing") return Answer.Allow;
        if (ReadOnly.Any(p => new PathString(path).StartsWithSegments(p))) return Answer.Refuse;
        // Eigene Quellen für Skripte würden bei GitHub nachsehen.
        if (path.TrimEnd('/').Equals("/settings/community", StringComparison.OrdinalIgnoreCase) && handler?.ToLowerInvariant() is "source" or "connect") return Answer.Refuse;
        if (path.TrimEnd('/').Equals("/library", StringComparison.OrdinalIgnoreCase) && handler?.ToLowerInvariant() is "source") return Answer.Refuse;
        if (handler?.ToLowerInvariant() is "logo" or "passkey" or "passkeyoptions" or "connect" or "ownupload" or "ownpiece") return Answer.Refuse;
        return Answer.Allow;
    }

    /// <summary>Muss nach dem Rate-Limiter stehen, der die echte Adresse braucht, und vor der Anmeldung, die sie sonst speichert.</summary>
    public static void UseDemoGuard(this WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            ctx.Connection.RemoteIpAddress = DemoMode.VisitorAddress;
            ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            var path = ctx.Request.Path.Value ?? "/";
            var answer = Check(ctx.Request.Method, path, ctx.Request.Query["handler"]);
            if (answer == Answer.Page) { ctx.Response.Redirect("/demo?feature=" + Uri.EscapeDataString(path.TrimEnd('/').Split('/')[^1])); return; }
            // Das Fenster erklärt, wofür Bastion Connect da ist. Mit seinem Setup käme man hier nirgends hin, deshalb bietet es keins an.
            if (answer == Answer.Refuse && HttpMethods.IsGet(ctx.Request.Method) && path.TrimEnd('/').Equals("/api/connect/computers", StringComparison.OrdinalIgnoreCase))
            {
                await ctx.Response.WriteAsJsonAsync(new { demo = true, version = ctx.RequestServices.GetRequiredService<Remote.ConnectSetup>().Version, setups = new { }, computers = Array.Empty<object>() });
                return;
            }
            if (answer == Answer.Refuse && HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["Sec-Fetch-Mode"] == "navigate") { ctx.Response.Redirect("/demo?feature=download"); return; }
            if (answer == Answer.Refuse) { await RefuseAsync(ctx); return; }
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBody;
            await next();
        });
    }

    private static async Task RefuseAsync(HttpContext ctx)
    {
        // Ein abgeschicktes Formular führt zurück auf die Seite, der Hinweis erscheint dort (demo.js).
        if (ctx.Request.Headers["Sec-Fetch-Mode"] == "navigate" && !HttpMethods.IsGet(ctx.Request.Method) && Uri.TryCreate(ctx.Request.Headers.Referer, UriKind.Absolute, out var from) && from.Authority == ctx.Request.Host.Value)
        {
            ctx.Response.Cookies.Append("bastion.demo", "1", new CookieOptions { MaxAge = TimeSpan.FromSeconds(20), SameSite = SameSiteMode.Strict, Secure = ctx.Request.IsHttps, Path = "/" });
            ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
            ctx.Response.Headers.Location = from.PathAndQuery;
            return;
        }
        // Mit 200, weil die Fenster der Weboberfläche nur dann die Meldung aus der Antwort zeigen.
        ctx.Response.StatusCode = HttpMethods.IsGet(ctx.Request.Method) || ctx.Request.Path.StartsWithSegments("/api/agent") || ctx.Request.Path.StartsWithSegments("/hubs") ? StatusCodes.Status403Forbidden : StatusCodes.Status200OK;
        await ctx.Response.WriteAsJsonAsync(new { ok = false, message = DemoMode.Refused, error = DemoMode.Refused });
    }
}
