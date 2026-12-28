using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using Microsoft.Net.Http.Headers;

namespace Bastion.Server.Remote;

/// <summary>
/// HTTP-Proxy für „URL im Agentennetz öffnen“: /tunnel/{token}/… geht über den Agent an das Ziel im lokalen Netz.
/// <para>
/// Schutz: Die Seiten des Geräts laufen mit <c>Content-Security-Policy: sandbox</c> (ohne allow-same-origin) in einem
/// eigenen, undurchsichtigen Ursprung. Ihr JavaScript kommt weder an die Bastion-Cookies noch an Bastion-Seiten.
/// Bastion-Cookies werden nie an das Gerät weitergereicht. Zugriff nur mit dem Token aus der Adresse.
/// </para>
/// </summary>
public static partial class TunnelProxy
{
    public const string FallbackCookie = "bastion.tunnel";

    /// <summary>Pfad im Tunnel, über den der Shim Cookies aus <c>document.cookie</c> setzt.</summary>
    internal const string CookieEndpoint = "~cookie";

    /// <summary>Pfad im Tunnel, über den der Shim Skriptfehler der Seite meldet. Ohne sie stünde im Log nur, dass alles geladen wurde.</summary>
    internal const string ReportEndpoint = "~report";

    /// <summary>Antwortkopf mit neuen Cookies des Geräts für <c>document.cookie</c> im Shim. Set-Cookie selbst darf JavaScript nie lesen.</summary>
    internal const string CookieHeader = "X-Bastion-Cookies";
    private const int MaxRewriteBytes = 8 * 1024 * 1024;

    private static readonly HashSet<string> SkipRequest = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Transfer-Encoding", "TE", "Trailer", "Upgrade",
        "Accept-Encoding", "Cookie", "Origin", "Referer", "X-Forwarded-For", "X-Forwarded-Proto",
        "X-Forwarded-Host", "X-Real-IP", "Forwarded", "Sec-Fetch-Site", "Sec-Fetch-Mode", "Sec-Fetch-Dest", "Sec-Fetch-User",
        "Upgrade-Insecure-Requests", "Priority",
    };

    private static readonly HashSet<string> SkipResponse = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Transfer-Encoding", "Trailer", "Upgrade", "Content-Length", "Content-Encoding",
        "Content-Security-Policy", "Content-Security-Policy-Report-Only", "X-Frame-Options", "Strict-Transport-Security",
        "Alt-Svc", "Set-Cookie", "Location", "Public-Key-Pins", "Report-To", "NEL", "Cross-Origin-Opener-Policy",
        "Cross-Origin-Embedder-Policy", "Cross-Origin-Resource-Policy", "Referrer-Policy", "Clear-Site-Data",
        // Die Freigaben für die Sandbox gibt Bastion selbst. Kommt die des Geräts dazu (WatchGuard Firebox), lehnt der Browser Stylesheets, Skripte und Daten ab.
        "Access-Control-Allow-Origin", "Access-Control-Allow-Credentials", "Access-Control-Allow-Headers", "Access-Control-Allow-Methods",
        "Access-Control-Expose-Headers", "Access-Control-Max-Age",
    };

    /// <summary>Kopfzeilen des Geräts, die unverändert zum Browser gehen.</summary>
    internal static bool IsPassedOn(string name) => !SkipResponse.Contains(name);

    /// <summary>Sandbox für alle Antworten aus dem Tunnel. Ohne allow-same-origin: eigener Ursprung, kein Zugriff auf Bastion.</summary>
    public const string SandboxPolicy = Sandbox + "; frame-ancestors 'self'";
    private const string Sandbox = "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads allow-pointer-lock";

    /// <summary>
    /// Rahmen, die eine Seite des Geräts selbst enthält, liegen in ihrem undurchsichtigen Ursprung. Darauf passt keine Angabe in
    /// <c>frame-ancestors</c>, auch „*“ nicht, der Rahmen bliebe leer. Die Sandbox gilt trotzdem, und ohne Token kommt niemand an die Seite.
    /// </summary>
    internal static string PolicyFor(string fetchSite, string fetchDest)
        => fetchSite == "cross-site" && fetchDest is "iframe" or "frame" ? Sandbox : SandboxPolicy;

    public static IEndpointRouteBuilder MapTunnelEndpoints(this IEndpointRouteBuilder app)
    {
        app.Map("/tunnel/{token}/{**rest}", ProxyAsync).AllowAnonymous().DisableAntiforgery();
        return app;
    }

    /// <summary>
    /// Seiten im Tunnel, die per JavaScript auf "/pfad" springen, landen ohne Präfix bei Bastion. Solche Anfragen aus der
    /// Sandbox (cross-site, ohne fremden Referer) mit Tunnel-Cookie zurück in den Tunnel leiten.
    /// </summary>
    public static IApplicationBuilder UseTunnelFallback(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var req = ctx.Request;
        if (!req.Path.StartsWithSegments("/tunnel") && req.Cookies.TryGetValue(FallbackCookie, out var token)
            && req.Headers["Sec-Fetch-Site"] == "cross-site"
            // Die Sandbox schickt keinen Referer; Links von fremden Websites haben einen.
            && (req.Headers.Referer.Count == 0 || Uri.TryCreate(req.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
                && string.Equals(referer.Authority, req.Host.Value, StringComparison.OrdinalIgnoreCase))
            && ctx.RequestServices.GetRequiredService<TunnelStore>().Find(token) is not null)
        {
            var target = $"/tunnel/{token}{req.Path}{req.QueryString}";
            ctx.Response.StatusCode = req.Method is "GET" or "HEAD" ? 302 : 307;
            ctx.Response.Headers.Location = target;
            return;
        }
        await next();
    });

    private static async Task ProxyAsync(string token, string? rest, HttpContext http, TunnelStore store, ILoggerFactory loggers)
    {
        // "/tunnel/{token}" ohne Schrägstrich: umleiten, sonst stimmen relative Adressen der Seite nicht.
        if (string.IsNullOrEmpty(rest) && !http.Request.Path.Value!.EndsWith('/'))
        {
            http.Response.Redirect($"/tunnel/{token}/" + http.Request.QueryString, false, true);
            return;
        }
        var tunnel = store.Find(token);
        if (tunnel is null)
        {
            await ErrorAsync(http, 410, "Tunnel geschlossen", "Dieser Tunnel ist abgelaufen oder wurde beendet. Bitte über die Geräteseite neu öffnen.");
            return;
        }
        store.Touch(tunnel);
        var ct = http.RequestAborted;
        var req = http.Request;
        // Seiten in der Sandbox haben den Ursprung "null": fetch/XMLHttpRequest brauchen dafür CORS-Freigaben.
        var fromSandbox = req.Headers.Origin == "null";
        if (fromSandbox)
        {
            http.Response.Headers.AccessControlAllowOrigin = "null";
            http.Response.Headers.AccessControlAllowCredentials = "true";
            if (HttpMethods.IsOptions(req.Method) && req.Headers.AccessControlRequestMethod.Count > 0)
            {
                http.Response.Headers.AccessControlAllowMethods = req.Headers.AccessControlRequestMethod.ToString();
                if (req.Headers.AccessControlRequestHeaders.Count > 0)
                    http.Response.Headers.AccessControlAllowHeaders = req.Headers.AccessControlRequestHeaders.ToString();
                http.Response.Headers.AccessControlMaxAge = "600";
                http.Response.StatusCode = 204;
                return;
            }
        }
        var view = View(tunnel);
        rest ??= "";
        if (rest.StartsWith("~/", StringComparison.Ordinal))
        {
            // Anderer Ursprung im selben Tunnel: /tunnel/{token}/~/{schema}/{host[:port]}/pfad
            var parts = rest.Split('/', 4);
            if (parts.Length < 3 || parts[1] is not ("http" or "https")
                || !Uri.TryCreate($"{parts[1]}://{parts[2]}/", UriKind.Absolute, out var other) || other.UserInfo.Length > 0)
            {
                await ErrorAsync(http, 400, "Ungültige Adresse", "Diese Tunnel-Adresse ist ungültig.");
                return;
            }
            if (tunnel.LockedHosts.Contains(other.Host.Trim('[', ']')))
            {
                await ErrorAsync(http, 403, "Gesperrt", "Die Weboberfläche dieses Geräts ist durch eine Regel für die Fernwartung gesperrt.");
                return;
            }
            view = ForOrigin(view, other);
            rest = parts.Length > 3 ? parts[3] : "";
        }
        if (rest == CookieEndpoint && HttpMethods.IsPost(req.Method))
        {
            // document.cookie aus der Sandbox (siehe Shim): als echtes Cookie für den Tunnel-Pfad setzen.
            using var bodyReader = new StreamReader(req.Body, Encoding.UTF8);
            var cookie = await bodyReader.ReadToEndAsync(ct);
            if (cookie.Length is > 0 and <= 4096 && !cookie.Contains('\n') && cookie.Split(';', 2)[0].Contains('=')
                && FilterCookies(cookie.Split(';', 2)[0]).Length > 0)
                http.Response.Headers.Append("Set-Cookie", RewriteCookie(cookie, view, req.IsHttps || IsLocalhost(req.Host.Host)));
            http.Response.StatusCode = 204;
            return;
        }
        if (rest == ReportEndpoint && HttpMethods.IsPost(req.Method))
        {
            using var reportReader = new StreamReader(req.Body, Encoding.UTF8);
            var chars = new char[1000];
            var length = await reportReader.ReadBlockAsync(chars, ct);
            var text = CleanReport(new string(chars, 0, length), tunnel.Token);
            if (text.Length > 0 && tunnel.IsNewProblem("Skript " + text))
                loggers.CreateLogger("Bastion.Tunnel").LogInformation("Tunnel über {Device}: Skriptfehler auf {Host}{Text}",
                    tunnel.DeviceName, view.Target.GetLeftPart(UriPartial.Authority), text);
            http.Response.StatusCode = 204;
            return;
        }
        // „rest“ ist schon entschlüsselt. Umlaute, Leerzeichen und einzelne „%“ in Dateinamen kämen beim Gerät sonst falsch an.
        var path = new PathString("/" + rest).ToUriComponent() + req.QueryString;

        // ---- Anfrage an den Agent ----
        var headers = new List<string[]>();
        foreach (var h in req.Headers)
        {
            if (SkipRequest.Contains(h.Key)) continue;
            foreach (var v in h.Value) if (v is not null) headers.Add([h.Key, v]);
        }
        var deviceCookies = FilterCookies(req.Headers.Cookie.ToString());
        if (deviceCookies.Length > 0) headers.Add(["Cookie", deviceCookies]);
        var targetOrigin = view.Target.GetLeftPart(UriPartial.Authority);
        if (req.Headers.Origin.Count > 0 && !HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method))
            headers.Add(["Origin", targetOrigin]);
        if (Uri.TryCreate(req.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
            && UnmapPath(view, referer.PathAndQuery) is { } original)
            headers.Add(["Referer", original]);
        else if (fromSandbox || IsFollowUp(req.Headers["Sec-Fetch-Site"].ToString(), req.Headers.Accept.ToString()))
            headers.Add(["Referer", SandboxReferer(view, tunnel.LastPage)]);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var hasBody = req.ContentLength > 0 || req.Headers.TransferEncoding.Count > 0;
        uint id;
        System.Threading.Channels.ChannelReader<(byte Type, byte[] Data)> reader;
        try { (id, reader) = await tunnel.BeginAsync(ct); }
        catch (OperationCanceledException) { return; }
        var finished = false;
        try
        {
            var head = JsonSerializer.SerializeToUtf8Bytes(new TunnelRequestHead(req.Method, path, headers, hasBody,
                ReferenceEquals(view.Target, tunnel.Target) ? null : targetOrigin), JsonSerializerOptions.Web);
            await tunnel.SendAsync(RemoteTunnelProtocol.RequestHead, id, head, ct);
            if (hasBody)
            {
                var buffer = new byte[RemoteTunnelProtocol.ChunkSize];
                int n;
                while ((n = await req.Body.ReadAsync(buffer, ct)) > 0)
                    await tunnel.SendAsync(RemoteTunnelProtocol.RequestBody, id, buffer.AsMemory(0, n), ct);
                await tunnel.SendAsync(RemoteTunnelProtocol.RequestEnd, id, ReadOnlyMemory<byte>.Empty, ct);
            }

            // ---- Antwort ----
            if (!await reader.WaitToReadAsync(ct) || !reader.TryRead(out var first))
            {
                await ErrorAsync(http, 502, "Keine Antwort", "Der Agent hat die Verbindung beendet.");
                return;
            }
            if (first.Type == RemoteTunnelProtocol.Error)
            {
                finished = true;
                var reason = Encoding.UTF8.GetString(first.Data);
                LogProblem(loggers, tunnel, view, req, reason);
                await ErrorAsync(http, 502, "Ziel nicht erreichbar", reason);
                return;
            }
            if (first.Type != RemoteTunnelProtocol.ResponseHead) { await ErrorAsync(http, 502, "Fehler", "Unerwartete Antwort vom Agent."); return; }
            var response = JsonSerializer.Deserialize<TunnelResponseHead>(first.Data, JsonSerializerOptions.Web)!;

            var res = http.Response;
            res.StatusCode = response.Status;
            string? contentType = null;
            long? contentLength = null;
            var secure = req.IsHttps || IsLocalhost(req.Host.Host);
            var newCookies = ScriptCookies(response.Headers, tunnel.HttpOnlyCookies);
            foreach (var h in response.Headers)
            {
                if (h.Length != 2) continue;
                var (name, value) = (h[0], h[1]);
                if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = value;
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && long.TryParse(value, out var len)) contentLength = len;
                if (name.Equals("Location", StringComparison.OrdinalIgnoreCase)) res.Headers.Append("Location", RewriteUrl(value, view));
                else if (name.Equals("Refresh", StringComparison.OrdinalIgnoreCase)) res.Headers.Append("Refresh", RewriteRefresh(value, view));
                else if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) res.Headers.Append("Set-Cookie", RewriteCookie(value, view, secure));
                else if (IsPassedOn(name)) res.Headers.Append(name, value);
            }
            // Die CORS-Freigabe gibt es nur für Anfragen mit Origin. Ohne diesen Hinweis nimmt der Browser für fetch eine Antwort ohne Freigabe aus dem Cache.
            res.Headers.Append("Vary", "Origin");
            if (fromSandbox)
            {
                // „*“ gilt bei Anfragen mit Cookies nicht, deshalb jeden Namen nennen. Oberflächen lesen daraus z. B. ihr Anmelde-Token.
                if (newCookies.Count > 0) res.Headers[CookieHeader] = Uri.EscapeDataString(JsonSerializer.Serialize(newCookies));
                res.Headers.AccessControlExposeHeaders = string.Join(", ", res.Headers.Select(h => h.Key)
                    .Where(n => !n.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase) && !n.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)));
            }
            res.Headers.ContentSecurityPolicy = PolicyFor(req.Headers["Sec-Fetch-Site"].ToString(), req.Headers["Sec-Fetch-Dest"].ToString());
            res.Headers["Referrer-Policy"] = "strict-origin";
            res.Headers.CacheControl = res.Headers.CacheControl.Count > 0 ? res.Headers.CacheControl : "no-cache";
            // Für Sprünge per JavaScript auf "/…" (siehe UseTunnelFallback).
            res.Cookies.Append(FallbackCookie, token, new CookieOptions
            {
                Path = "/", HttpOnly = true, Secure = secure, SameSite = secure ? Microsoft.AspNetCore.Http.SameSiteMode.None : Microsoft.AspNetCore.Http.SameSiteMode.Lax,
                MaxAge = TunnelStore.IdleTimeout,
            });

            // Antworten ohne Inhalt (204, 304) dürfen keinen bekommen, sonst bricht der Server sie mit einem Fehler ab.
            var dest = req.Headers["Sec-Fetch-Dest"].ToString();
            var kind = response.Status is 204 or 304 || !IsRewritten(dest, req.Headers.Accept.ToString()) ? null : RewriteKind(contentType);
            if (response.Status >= 400) LogProblem(loggers, tunnel, view, req, response.Status.ToString(System.Globalization.CultureInfo.InvariantCulture));
            // Für den Referer der folgenden Anfragen, siehe SandboxReferer.
            void Opened() { if (response.Status is >= 200 and < 300) tunnel.LastPage = new Uri(view.Target, path); }
            if (kind == "html") Opened();
            // Ohne Content-Type erkennt der Browser eine Seite am Inhalt, dann muss sie auch hier als Seite gelten.
            var guess = string.IsNullOrWhiteSpace(contentType) && response.Status is not (204 or 304) && dest is "document" or "iframe" or "frame";
            // Skripte, dazu Seitenteile, die ein Skript nachlädt: Darin wird nur ersetzt, woran eine Seite den Rahmen erkennt.
            var script = kind is null && !guess && req.Method != "HEAD" && response.Status is not (204 or 206 or 304)
                && (TunnelFrame.IsScript(dest, contentType) || RewriteKind(contentType) == "html");
            if (kind is null && !guess && !script && contentLength is not null && req.Method != "HEAD") res.ContentLength = contentLength;
            if ((kind is not null || guess) && req.Method != "HEAD")
            {
                var body = await CollectAsync(reader, MaxRewriteBytes, ct);
                if (body.Complete)
                {
                    finished = true;
                    if (guess && kind is null)
                    {
                        if (!LooksLikeHtml(body.Data))
                        {
                            res.ContentLength = body.Data.Length;
                            await res.Body.WriteAsync(body.Data, ct);
                            return;
                        }
                        kind = "html";
                        res.ContentType = "text/html";
                        Opened();
                    }
                    var encoding = EncodingOf(contentType, body.Data);
                    var text = encoding.GetString(body.Data);
                    text = kind == "html" ? RewriteHtml(text, view, WithoutHttpOnly(deviceCookies, tunnel.HttpOnlyCookies), newCookies, IsXhtml(contentType)) : RewriteCss(text, view);
                    var bytes = encoding.GetBytes(text);
                    res.ContentLength = bytes.Length;
                    await res.Body.WriteAsync(bytes, ct);
                    return;
                }
                // Zu groß zum Umschreiben: unverändert weiterreichen.
                await res.Body.WriteAsync(body.Data, ct);
            }
            if (script)
            {
                // Manche Geräte halten eine Antwort offen und schicken nach und nach Daten. Die gehen nach kurzer Zeit unverändert weiter.
                var body = await CollectAsync(reader, MaxRewriteBytes, ct, TimeSpan.FromSeconds(RewriteKind(contentType) == "html" ? 2 : 30));
                var data = body.Data;
                if (body.Complete)
                {
                    finished = true;
                    // Latin-1 gibt jedes Byte unverändert zurück, gesucht werden nur einfache Buchstaben.
                    data = Encoding.Latin1.GetBytes(TunnelFrame.Rewrite(Encoding.Latin1.GetString(data)));
                    res.ContentLength = data.Length;
                }
                await res.Body.WriteAsync(data, ct);
                if (body.Complete) return;
                await res.Body.FlushAsync(ct);
            }
            while (await reader.WaitToReadAsync(ct))
            {
                while (reader.TryRead(out var part))
                {
                    if (part.Type == RemoteTunnelProtocol.ResponseBody) await res.Body.WriteAsync(part.Data, ct);
                    else if (part.Type is RemoteTunnelProtocol.ResponseEnd or RemoteTunnelProtocol.Error) { finished = true; return; }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Der Browser wartet nicht mehr. Nach wenigen Sekunden hat meist nur jemand die Seite gewechselt.
            if (!http.Response.HasStarted && System.Diagnostics.Stopwatch.GetElapsedTime(started) is { TotalSeconds: >= 20 } waited)
                LogProblem(loggers, tunnel, view, req, "abgebrochen, das Gerät hat nicht geantwortet", waited);
        }
        catch (TimeoutException)
        {
            LogProblem(loggers, tunnel, view, req, "Der Agent hat den Tunnel nicht rechtzeitig aufgebaut");
            if (!http.Response.HasStarted) await ErrorAsync(http, 504, "Agent nicht verbunden", "Der Agent hat den Tunnel nicht rechtzeitig aufgebaut.");
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException)
        {
            LogProblem(loggers, tunnel, view, req, "Verbindung zum Agent abgebrochen, " + ex.GetType().Name);
            if (!http.Response.HasStarted) await ErrorAsync(http, 502, "Verbindung unterbrochen", "Die Verbindung zum Agent ist abgebrochen.");
        }
        finally
        {
            // Erst abbrechen, dann den Platz freigeben: Sonst zählt der Agent beim Neuladen alte und neue Anfragen zusammen.
            if (!finished) await tunnel.CancelAsync(id);
            tunnel.End(id);
        }
    }

    private static async Task<(byte[] Data, bool Complete)> CollectAsync(System.Threading.Channels.ChannelReader<(byte Type, byte[] Data)> reader, int max, CancellationToken ct, TimeSpan? patience = null)
    {
        using var ms = new MemoryStream();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (patience is { } time) limit.CancelAfter(time);
        while (true)
        {
            try { if (!await reader.WaitToReadAsync(limit.Token)) break; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (ms.ToArray(), false); }
            while (reader.TryRead(out var part))
            {
                if (part.Type is RemoteTunnelProtocol.ResponseEnd or RemoteTunnelProtocol.Error) return (ms.ToArray(), true);
                ms.Write(part.Data);
                if (ms.Length > max) return (ms.ToArray(), false);
            }
        }
        return (ms.ToArray(), true);
    }

    /// <summary>
    /// Seiten in der Sandbox schicken nie einen Referer. Manche Geräte weisen dann alles ab, auch Skripte, Stylesheets und die Anmeldung.
    /// Sie bekommen deshalb die Seite genannt, die zuletzt im Tunnel aufging, an einen anderen Ursprung wie im Browser nur dessen Adresse ohne Pfad.
    /// </summary>
    internal static string SandboxReferer(TunnelView view, Uri? lastPage)
        => lastPage is null ? view.Target.GetLeftPart(UriPartial.Authority) + "/"
            : lastPage.Scheme == view.Target.Scheme && SameHost(lastPage, view.Target) ? lastPage.GetLeftPart(UriPartial.Query)
            : lastPage.GetLeftPart(UriPartial.Authority) + "/";

    /// <summary>Was im Tunnel nicht geladen wurde, je Pfad und Grund einmal. Ohne die Angaben hinter „?“, darin können Tokens stehen.</summary>
    private static void LogProblem(ILoggerFactory loggers, TunnelSession tunnel, TunnelView view, HttpRequest req, string reason, TimeSpan? waited = null)
    {
        var path = view.Target.GetLeftPart(UriPartial.Authority) + (UnmapPath(view, req.Path.Value!) is { } full ? new Uri(full).AbsolutePath : "/");
        var dest = req.Headers["Sec-Fetch-Dest"].ToString();
        if (!tunnel.IsNewProblem($"{req.Method} {path} {reason}")) return;
        if (waited is { } time) reason += $" ({time.TotalSeconds:0} s)";
        loggers.CreateLogger("Bastion.Tunnel").LogInformation("Tunnel über {Device}: {Method} {Path} ({Dest}) nicht geladen: {Reason}",
            tunnel.DeviceName, Users.AuditLog.OneLine(req.Method), path, dest.Length > 0 ? Users.AuditLog.OneLine(dest) : "unbekannt", reason);
    }

    /// <summary>Meldung aus der Seite, also fremder Text: eine Zeile, höchstens 500 Zeichen, ohne Tunnel-Token und ohne Angaben hinter „?“ in Adressen.</summary>
    internal static string CleanReport(string text, string token)
    {
        text = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Replace(token, "…", StringComparison.Ordinal);
        text = UrlQuery().Replace(text, "$1").Trim();
        return text.Length > 500 ? text[..500] : text;
    }

    private static bool IsLocalhost(string host) => host is "localhost" or "127.0.0.1" or "[::1]";

    /// <summary>Bastion-eigene Cookies (Anmeldung, Antiforgery, Tunnel) nie an das Gerät weitergeben.</summary>
    internal static string FilterCookies(string header)
    {
        if (string.IsNullOrEmpty(header)) return "";
        var parts = header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(c =>
            {
                var name = c.Split('=', 2)[0];
                return !name.StartsWith("bastion", StringComparison.OrdinalIgnoreCase) && !name.StartsWith(".AspNetCore", StringComparison.OrdinalIgnoreCase);
            });
        return string.Join("; ", parts);
    }

    /// <summary>Neue Cookies, die Skripte sehen dürfen (Set-Cookie ohne HttpOnly). Merkt sich die Namen der anderen.</summary>
    internal static List<string> ScriptCookies(IEnumerable<string[]> headers, System.Collections.Concurrent.ConcurrentDictionary<string, byte> httpOnly)
    {
        var result = new List<string>();
        foreach (var h in headers)
        {
            if (h.Length != 2 || !h[0].Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = h[1].Split(';', StringSplitOptions.TrimEntries);
            var name = parts[0].Split('=', 2)[0].Trim();
            if (parts.Skip(1).Any(p => p.Equals("HttpOnly", StringComparison.OrdinalIgnoreCase))) httpOnly[name] = 0;
            else
            {
                httpOnly.TryRemove(name, out _);
                if (h[1].Length <= 4096) result.Add(h[1]);
            }
        }
        return result;
    }

    private static string WithoutHttpOnly(string cookies, System.Collections.Concurrent.ConcurrentDictionary<string, byte> httpOnly)
        => string.Join("; ", cookies.Split("; ").Where(c => !httpOnly.ContainsKey(c.Split('=', 2)[0])));

    /// <summary>
    /// Umgeschrieben wird nur, was der Browser selbst anzeigt oder als Stylesheet lädt. Was ein Skript per fetch oder XMLHttpRequest holt, sind Daten:
    /// Manche Geräte schicken sie als text/html (DrayTek), ein eingefügtes Skript macht sie unlesbar.
    /// </summary>
    internal static bool IsRewritten(string fetchDest, string accept)
        => fetchDest.Length > 0 ? fetchDest is "document" or "iframe" or "frame" or "embed" or "object" or "style"
            // Ohne HTTPS schicken Browser kein Sec-Fetch-Dest. Seitenaufrufe und Stylesheets nennen ihren Typ, Skripte fragen meist nach */*.
            : accept.Contains("text/html", StringComparison.OrdinalIgnoreCase) || accept.Contains("text/css", StringComparison.OrdinalIgnoreCase);

    internal static string? RewriteKind(string? contentType)
    {
        if (contentType is null) return null;
        var media = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return media switch { "text/html" or "application/xhtml+xml" => "html", "text/css" => "css", _ => null };
    }

    private static bool IsXhtml(string? contentType) => contentType?.StartsWith("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Beginnt wie eine Webseite. Bilder, Archive und JSON tun das nicht.</summary>
    internal static bool LooksLikeHtml(ReadOnlySpan<byte> data)
        => PageStart().IsMatch(Encoding.Latin1.GetString(data[..Math.Min(data.Length, 1024)]));

    /// <summary>Anfrage aus einer offenen Seite statt des ersten Aufrufs. Ohne HTTPS schicken Browser kein Sec-Fetch-Site, dann zählt, was sie erwarten.</summary>
    internal static bool IsFollowUp(string fetchSite, string accept)
        => fetchSite.Length > 0 ? fetchSite == "cross-site" : !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);

    private static Encoding EncodingOf(string? contentType, byte[] data)
    {
        if (contentType is not null && MediaTypeHeaderValue.TryParse(contentType, out var mt) && mt.Charset.HasValue)
        {
            try { return Encoding.GetEncoding(mt.Charset.Value!.Trim('"')); } catch (ArgumentException) { }
        }
        // Alte Geräte nennen ihren Zeichensatz oft nur in der Seite. Latin-1 gibt jedes Byte unverändert zurück.
        return System.Text.Unicode.Utf8.IsValid(data) ? new UTF8Encoding(false) : Encoding.Latin1;
    }

    /// <summary>
    /// Sicht auf einen Tunnel für eine Anfrage: <paramref name="Prefix"/> und <paramref name="Target"/> gehören zum
    /// gerade abgerufenen Ursprung, <paramref name="Base"/> und <paramref name="Main"/> zum eigentlichen Tunnelziel.
    /// </summary>
    internal sealed record TunnelView(string Base, Uri Main, string Prefix, Uri Target);

    internal static TunnelView View(TunnelSession tunnel) => new(tunnel.Prefix, tunnel.Target, tunnel.Prefix, tunnel.Target);

    internal static TunnelView ForOrigin(TunnelView view, Uri origin)
        => SameHost(origin, view.Main) && origin.Scheme == view.Main.Scheme ? view with { Prefix = view.Base, Target = view.Main }
            : view with { Prefix = OriginPrefix(view, origin), Target = origin };

    private static string OriginPrefix(TunnelView view, Uri origin)
        => SameHost(origin, view.Main) ? view.Base : $"{view.Base}/~/{origin.Scheme}/{origin.Authority}";

    /// <summary>Tunnel-Pfad zurück in die Originaladresse (für den Referer), null wenn er nicht zum Tunnel gehört.</summary>
    internal static string? UnmapPath(TunnelView view, string pathAndQuery)
    {
        if (!pathAndQuery.StartsWith(view.Base + "/", StringComparison.Ordinal)) return null;
        var rest = pathAndQuery[view.Base.Length..];
        if (rest.StartsWith("/~/", StringComparison.Ordinal))
        {
            var parts = rest.Split('/', 5); // "", "~", schema, host, pfad
            if (parts.Length < 4 || parts[2] is not ("http" or "https")) return null;
            return $"{parts[2]}://{parts[3]}/" + (parts.Length > 4 ? parts[4] : "");
        }
        return view.Main.GetLeftPart(UriPartial.Authority) + rest;
    }

    internal static string RewriteUrl(string value, TunnelSession tunnel) => RewriteUrl(value, View(tunnel));
    internal static string RewriteCookie(string value, TunnelSession tunnel, bool secure) => RewriteCookie(value, View(tunnel), secure);
    internal static string RewriteHtml(string html, TunnelSession tunnel) => RewriteHtml(html, View(tunnel));
    internal static string RewriteCss(string css, TunnelSession tunnel) => RewriteCss(css, View(tunnel));

    /// <summary>
    /// Adressen in Tunnel-Adressen umwandeln: Pfade ab "/" auf den aktuellen Ursprung, absolute Adressen (auch auf
    /// andere Hosts, z. B. nach Umleitungen) auf den passenden Ursprung im selben Tunnel.
    /// </summary>
    internal static string RewriteUrl(string value, TunnelView view)
    {
        if (value.StartsWith("//", StringComparison.Ordinal))
        {
            return Uri.TryCreate(view.Target.Scheme + ":" + value, UriKind.Absolute, out var pr) && pr.Host.Length > 0
                ? Map(pr, view) : value;
        }
        if (value.StartsWith('/')) return value.StartsWith(view.Base + "/", StringComparison.Ordinal) ? value : view.Prefix + value;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0)
            return Map(uri, view);
        return value;
    }

    /// <summary>Kopfzeile <c>Refresh: 0; url=/anmeldung</c>.</summary>
    internal static string RewriteRefresh(string value, TunnelView view)
        => RefreshTarget().Replace(value, m => m.Groups[1].Value + RewriteUrl(m.Groups[2].Value, view));

    private static string Map(Uri uri, TunnelView view)
    {
        var prefix = SameHost(uri, view.Target) ? view.Prefix : OriginPrefix(view, uri);
        return prefix + uri.PathAndQuery + uri.Fragment;
    }

    private static bool SameHost(Uri a, Uri b) => string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    /// <summary>Cookie des Geräts auf den Tunnel-Pfad beschränken, Domain entfernen, in der Sandbox nutzbar machen.</summary>
    internal static string RewriteCookie(string value, TunnelView view, bool secure)
    {
        var parts = value.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (parts.Count == 0) return value;
        var result = new List<string> { parts[0] };
        var hasPath = false;
        foreach (var attr in parts.Skip(1))
        {
            var name = attr.Split('=', 2)[0].Trim();
            if (name.Equals("Domain", StringComparison.OrdinalIgnoreCase) || name.Equals("SameSite", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Secure", StringComparison.OrdinalIgnoreCase) || name.Equals("Partitioned", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals("Path", StringComparison.OrdinalIgnoreCase))
            {
                var p = attr.Contains('=') ? attr.Split('=', 2)[1].Trim() : "/";
                result.Add("Path=" + view.Prefix + (p.StartsWith('/') ? p : "/" + p));
                hasPath = true;
                continue;
            }
            result.Add(attr);
        }
        if (!hasPath) result.Add("Path=" + view.Prefix + "/");
        // Seiten in der Sandbox gelten als fremde Website: Cookies brauchen SameSite=None (geht nur mit Secure).
        result.Add(secure ? "SameSite=None; Secure" : "SameSite=Lax");
        return string.Join("; ", result);
    }

    [GeneratedRegex("""(\s(?:href|src|action|formaction|poster|data|background|manifest)\s*=\s*["']?)(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex RootAttr();
    [GeneratedRegex("""(\s(?:href|src|action|formaction|poster|data|background|manifest)\s*=\s*["']?)((?:https?:)?//[^\s"'<>]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex AbsoluteAttr();
    [GeneratedRegex("""(url\(\s*["']?)(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrl();
    [GeneratedRegex("""((?:url\(\s*|@import\s+)["']?)((?:https?:)?//[^\s"')]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex CssAbsolute();
    [GeneratedRegex("""(@import\s+["'])(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex CssImport();
    [GeneratedRegex("""(content\s*=\s*["']\s*\d+\s*;\s*url\s*=\s*["']?)(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRefresh();
    [GeneratedRegex("""(content\s*=\s*["']\s*\d+\s*;\s*url\s*=\s*["']?)((?:https?:)?//[^\s"'<>]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRefreshAbsolute();
    [GeneratedRegex("""<meta\s[^>]*http-equiv\s*=\s*["']?content-security-policy(?:"[^"]*"|'[^']*'|[^'">])*>""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaPolicy();
    [GeneratedRegex("""(<(?:link|script)\s[^>]*?)\sintegrity\s*=\s*(?:"[^"]*"|'[^']*'|[^\s"'>]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Integrity();
    [GeneratedRegex("""^(\s*\d+\s*[;,]\s*(?:url\s*=\s*)?["']?)([^"']+)""", RegexOptions.IgnoreCase)]
    private static partial Regex RefreshTarget();
    [GeneratedRegex("""^(?:\xEF\xBB\xBF)?\s*<(?:!--|!doctype\s+html|html|head|body|title|script|meta|div|h1|table)""", RegexOptions.IgnoreCase)]
    private static partial Regex PageStart();
    [GeneratedRegex("""((?:https?:/)?/[^\s?"']*)\?[^\s"')]*""", RegexOptions.IgnoreCase)]
    private static partial Regex UrlQuery();
    /// <summary>Kommentare zählen nicht: Ein Skript, das in einem landet, läuft nie.</summary>
    [GeneratedRegex("""<!--.*?-->|(?<tag><head(?:\s[^>]*)?>)""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeadTag();
    [GeneratedRegex("""^(?:[\s\uFEFF]|<!--.*?-->|<\?xml[^>]*>|<!doctype[^>]*>|<html(?:\s[^>]*)?>)+""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BeforeContent();

    [GeneratedRegex("""<link\b(?![^>]*\scrossorigin)(?=[^>]*\srel\s*=\s*["']?[^"'>]*\bstylesheet\b)""", RegexOptions.IgnoreCase)]
    private static partial Regex StylesheetTag();
    [GeneratedRegex("""<script\b(?![^>]*\scrossorigin)(?=[^>]*\ssrc\s*=\s*["']?/tunnel/)""", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptTag();

    internal static string RewriteHtml(string html, TunnelView view, string cookies = "", IReadOnlyList<string>? newCookies = null, bool xhtml = false)
    {
        var p = view.Prefix;
        // 'self' passt in der Sandbox auf nichts, die Seite würde sich damit selbst aussperren. Prüfsummen passen nach dem Umschreiben nicht mehr.
        html = Integrity().Replace(MetaPolicy().Replace(html, ""), "$1");
        html = ReplaceAbsolute(html, view);
        html = AbsoluteAttr().Replace(html, m => m.Groups[1].Value + RewriteUrl(m.Groups[2].Value, view));
        html = MetaRefreshAbsolute().Replace(html, m => m.Groups[1].Value + RewriteUrl(m.Groups[2].Value, view));
        html = RootAttr().Replace(html, m => html.AsSpan(m.Index + m.Length).StartsWith(view.Base[1..] + "/") ? m.Value : m.Groups[1].Value + p + "/");
        html = MetaRefresh().Replace(html, m => html.AsSpan(m.Index + m.Length).StartsWith(view.Base[1..] + "/") ? m.Value : m.Groups[1].Value + p + "/");
        html = TunnelFrame.Rewrite(RewriteCss(html, view));
        // In der Sandbox gilt jedes Stylesheet als fremd. Nur mit CORS dürfen die Skripte der Seite Regeln lesen und ergänzen.
        html = StylesheetTag().Replace(html, "<link crossorigin=\"use-credentials\"");
        // Fehler in fremden Skripten nennt der Browser sonst nur „Script error.“, ohne Text und Zeile.
        html = ScriptTag().Replace(html, "<script crossorigin=\"use-credentials\"");
        // In XHTML ist der Inhalt eines Skripts normales XML, „&&“ und „<“ darin wären Fehler, und die Seite bliebe leer.
        var script = (xhtml ? "<script>//<![CDATA[\n" : "<script>") + Shim.Replace("__P__", JsonSerializer.Serialize(p)).Replace("__B__", JsonSerializer.Serialize(view.Base))
            .Replace("__M__", JsonSerializer.Serialize(Origin(view.Main))).Replace("__C__", JsonSerializer.Serialize(Origin(view.Target)))
            .Replace("__N__", JsonSerializer.Serialize(newCookies ?? [])).Replace("__K__", JsonSerializer.Serialize(cookies)) + (xhtml ? "\n//]]></script>" : "</script>") + ImportMap(view);
        var head = HeadTag().Matches(html).FirstOrDefault(m => m.Groups["tag"].Success);
        // Ohne <head> hinter den Doctype: Davor schaltet der Browser in den Modus für uralte Seiten und zeigt sie anders an.
        return html.Insert(head is not null ? head.Index + head.Length : BeforeContent().Match(html).Length, script);
    }

    /// <summary>
    /// Module holen sich weitere Skripte mit <c>import … from "/js/x.js"</c> (FRITZ!Box). Das löst der Browser ohne den Umweg über den Shim auf und
    /// landet bei Bastion selbst. Eine Import Map lenkt solche Pfade in den Tunnel, auch aus nachgeladenen Dateien. Pfade, die schon
    /// im Tunnel liegen, bleiben: Es gilt immer der längste passende Eintrag.
    /// </summary>
    private static string ImportMap(TunnelView view) => "<script type=\"importmap\">" + JsonSerializer.Serialize(new
    {
        imports = new Dictionary<string, string> { ["/"] = view.Prefix + "/", [view.Base + "/"] = view.Base + "/", [Origin(view.Target) + "/"] = view.Prefix + "/" },
    }) + "</script>";

    private static string Origin(Uri u) => u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    internal static string RewriteCss(string css, TunnelView view)
    {
        css = ReplaceAbsolute(css, view);
        css = CssAbsolute().Replace(css, m => m.Groups[1].Value + RewriteUrl(m.Groups[2].Value, view));
        css = CssUrl().Replace(css, m => css.AsSpan(m.Index + m.Length).StartsWith(view.Base[1..] + "/") ? m.Value : m.Groups[1].Value + view.Prefix + "/");
        return CssImport().Replace(css, m => css.AsSpan(m.Index + m.Length).StartsWith(view.Base[1..] + "/") ? m.Value : m.Groups[1].Value + view.Prefix + "/");
    }

    /// <summary>Adressen des aktuellen Ursprungs überall im Text ersetzen (auch in Skripten).</summary>
    private static string ReplaceAbsolute(string text, TunnelView view)
    {
        var authority = view.Target.IsDefaultPort ? view.Target.Host : view.Target.Authority;
        foreach (var origin in new[] { $"http://{authority}", $"https://{authority}", $"//{authority}" })
        {
            text = Regex.Replace(text, Regex.Escape(origin) + "(?=[/\"'?#\\s)]|$)", view.Prefix, RegexOptions.IgnoreCase);
        }
        return text;
    }

    /// <summary>
    /// Kleines Skript für die Seiten im Tunnel: Adressen in fetch, XMLHttpRequest und window.open umleiten
    /// (Pfade ab "/" auf den aktuellen Ursprung, absolute Adressen auf ihren Ursprung im Tunnel).
    /// In der Sandbox werfen document.cookie, localStorage und sessionStorage einen Fehler, an dem viele
    /// Oberflächen (z. B. Synology DSM) mit weißer Seite scheitern: Ersatz im Speicher, Speicher über window.name
    /// erhalten, Cookies über <see cref="CookieEndpoint"/> als echte Cookies gesetzt.
    /// Beim Zurücklesen (getAttribute, link.href, Selektoren wie [href="/a.css"]) sieht die Seite ihre eigenen Adressen ohne Tunnel-Präfix.
    /// Oberflächen wie die der FRITZ!Box vergleichen damit, welche Stylesheets schon geladen sind.
    /// Adressen aus location.host ('//' + location.host + '/x.css', ebenfalls FRITZ!Box) nennen den Host von Bastion und meinen das Gerät,
    /// egal mit welchem Protokoll.
    /// </summary>
    private const string Shim = """
        (function(){var P=__P__,B=__B__,M=__M__,C=__C__,L=location.protocol+'//'+location.host.toLowerCase();function f(u){try{if(typeof u!=='string'&&u&&u.href)u=u.href;if(typeof u!=='string')return u;
        if(u.charAt(0)==='/'&&u.charAt(1)!=='/'){return u.indexOf(B+'/')===0?u:P+u}
        var m=/^(https?:)?\/\/([^\/?#]+)(.*)$/i.exec(u);if(!m)return u;var s=(m[1]||(C.split(':')[0]+':')).toLowerCase(),o=s+'//'+m[2].toLowerCase(),r=m[3]||'/';
        if(r.charAt(0)!=='/')r='/'+r;if(o===L||(m[2].toLowerCase()===location.host.toLowerCase()&&o!==C&&o!==M))return r.indexOf(B+'/')===0?r:P+r;if(o===C)return P+r;if(o===M)return B+r;return B+'/~/'+s.slice(0,-1)+'/'+m[2]+r}catch(e){return u}}
        // Seiten sollen nicht merken, dass sie in Bastion in einem Rahmen laufen. AN zählt, wie viele Rahmen des Geräts selbst darüber liegen.
        var RP=window.parent,AO=location.ancestorOrigins,AN=0,FR=window.top!==window;
        if(AO)while(AN<AO.length&&AO[AN]==='null')AN++;else AN=!FR||window.name.indexOf('bastion-tunnel:')===0?0:1;
        var MT=window;for(var ai=0;ai<AN;ai++)MT=MT.parent;
        Object.defineProperty(window,'__bastionTop',{value:MT});
        if(FR&&!AN){try{Object.defineProperty(window,'parent',{configurable:true,enumerable:true,writable:true,value:window})}catch(e){}
        var TG=function(e){if(e&&e.target&&/^_(top|parent)$/i.test(GA.call(e,'target')||''))e.target='_self'};
        ['click','submit'].forEach(function(n){addEventListener(n,function(e){var x=e.target;TG(x&&x.closest&&x.closest('a,area,form'));if(e.submitter&&/^_(top|parent)$/i.test(e.submitter.formTarget))e.submitter.formTarget='_self';
        var b=document.querySelector('base[target]');TG(b)},true)});
        var FS=HTMLFormElement.prototype.submit;HTMLFormElement.prototype.submit=function(){TG(this);return FS.call(this)}}
        // Meldet der Seite von Bastion, dass die Oberfläche am Rahmen scheitert. Sie bietet dann den eigenen Tab an.
        function fh(m){if(FR&&!AN&&/cross-origin (frame|object)|Permission denied to access property/i.test(m))try{RP.postMessage({bastionTunnel:'frame'},'*')}catch(e){}}
        var RN=0;function rp(t){fh(String(t));if(RN++>=20)return;try{N0.call(navigator,P+'/~report',location.pathname.slice(P.length)+': '+String(t).slice(0,800))}catch(e){}}
        var N0=navigator.sendBeacon;
        addEventListener('error',function(e){var t=e.target;if(t&&t!==window&&t.localName){var u=t.src||t.href;if(u&&String(u).indexOf(L+B+'/')!==0&&!/^(data|blob):/.test(u))rp('nicht geladen: '+t.localName+' '+u);return}
        rp((e.message||'')+' (Zeile '+(e.lineno||0)+', '+(e.filename||'')+')')},true);
        addEventListener('unhandledrejection',function(e){var r=e.reason;if(r instanceof Error)rp(r.name+': '+r.message+' '+String(r.stack||'').split('\n').slice(1,3).join(' '))});
        var CH='x-bastion-cookies',XS=new WeakSet();
        function nc(u,h){if(h&&u&&u.indexOf(L+P+'/')===0&&u.indexOf(L+P+'/~/')!==0)try{JSON.parse(decodeURIComponent(h)).forEach(jc)}catch(e){}}
        var F=window.fetch;if(F)window.fetch=function(i,o){if(typeof i==='string'||i instanceof URL)i=f(String(i));else if(i instanceof Request){var n=f(i.url);if(n!==i.url&&new URL(n,L).href!==i.url)i=new Request(n,i)}o=Object.assign({credentials:'include'},o||{});return F.call(this,i,o).then(function(r){nc(r.url,r.headers.get(CH));return r})};
        var X=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(m,u){arguments[1]=f(u);var r=X.apply(this,arguments);try{this.withCredentials=true}catch(e){}
        if(!XS.has(this)){XS.add(this);this.addEventListener('readystatechange',function(){if(this.readyState===2)try{nc(this.responseURL,this.getAllResponseHeaders().indexOf(CH)<0?null:this.getResponseHeader(CH))}catch(e){}})}return r};
        var W=window.open;window.open=function(u,n){if(arguments.length)arguments[0]=f(u);if(FR&&!AN&&/^_(top|parent)$/i.test(n))arguments[1]='_self';return W.apply(this,arguments)};
        var E=window.EventSource;if(E){window.EventSource=function(u,o){return new E(f(u),Object.assign({withCredentials:true},o||{}))};window.EventSource.prototype=E.prototype}
        var WS=window.WebSocket;if(WS)window.WebSocket=new Proxy(WS,{construct:function(t,a){var w=Reflect.construct(t,a);w.addEventListener('error',function(){rp('WebSocket geht im Tunnel nicht: '+a[0])});return w}});
        var N=navigator.sendBeacon;if(N)navigator.sendBeacon=function(u,d){return N.call(navigator,f(u),d)};
        ['pushState','replaceState'].forEach(function(n){var h=history[n];history[n]=function(s,t,u){try{return u==null?h.call(history,s,t):h.call(history,s,t,f(String(u)))}catch(e){try{return h.call(history,s,t)}catch(e2){}}}});
        try{navigator.serviceWorker}catch(e){try{Object.defineProperty(navigator,'serviceWorker',{configurable:true,value:{controller:null,ready:new Promise(function(){}),
        register:function(){return Promise.reject(new Error('Im Tunnel nicht verfügbar'))},getRegistrations:function(){return Promise.resolve([])},getRegistration:function(){return Promise.resolve()},addEventListener:function(){},removeEventListener:function(){}}})}catch(e2){}}
        var T={script:'src',img:'src',iframe:'src',frame:'src',source:'src',audio:'src',video:'src',embed:'src',input:'src',track:'src',link:'href',a:'href',area:'href',form:'action',object:'data'};
        function ab(u){return typeof u==='string'&&/^\s*(\/|https?:)/i.test(u)?f(u.trim()):u}
        var GA=Element.prototype.getAttribute;
        function co(e,v){if(e.localName==='link'&&v.indexOf(P+'/')===0&&!e.hasAttribute('crossorigin'))A.call(e,'crossorigin','use-credentials')}
        function um(v){var b=typeof v!=='string'?null:v.indexOf(P+'/')===0?P:v.indexOf(L+P+'/')===0?L+P:null;return b&&v.indexOf(b+'/~/')!==0?(b===P?'':L)+v.slice(b.length):v}
        Element.prototype.getAttribute=function(n){var v=GA.call(this,n);return v&&T[this.localName]===String(n).toLowerCase()?um(v):v};
        [['HTMLLinkElement'],['StyleSheet'],['CSSImportRule']].forEach(function(x){var c=window[x[0]],d=c&&Object.getOwnPropertyDescriptor(c.prototype,'href');
        if(d&&d.get)Object.defineProperty(c.prototype,'href',{configurable:true,enumerable:d.enumerable,get:function(){return um(d.get.call(this))},set:d.set})});
        var CR=window.CSSStyleSheet&&Object.getOwnPropertyDescriptor(CSSStyleSheet.prototype,'cssRules'),SC=new WeakMap(),SK=[],SD;
        function rs(u,o){var q=new XMLHttpRequest();q.open('GET',u,false);q.send();if(q.status!==200)return null;SD=SD||document.implementation.createHTMLDocument('');
        var y=SD.createElement('style');y.textContent=q.responseText;SD.head.appendChild(y);var s=y.sheet,l=CR.get.call(s);SK.push(l);
        Object.defineProperties(s,{href:{value:u},ownerRule:{value:o||null}});[].forEach.call(l,function(r){if(r.type!==3)return;SK.push(r);var c;
        Object.defineProperty(r,'styleSheet',{get:function(){if(c===undefined){var w=new URL(r.href,u).href;for(var x=s;x;x=x.ownerRule&&x.ownerRule.parentStyleSheet)if(x.href===w)return null;c=rs(w,r)}return c}})});return s}
        if(CR)Object.defineProperty(CSSStyleSheet.prototype,'cssRules',{configurable:true,enumerable:CR.enumerable,get:function(){try{return CR.get.call(this)}catch(e){
        if(e.name!=='SecurityError'||!this.href)throw e;var c=SC.get(this);if(!c){c=rs(this.href,this.ownerRule);if(!c)throw e;SC.set(this,c)}return CR.get.call(c)}}});
        function sl(s){return typeof s!=='string'||s.indexOf('/')<0?s:s.replace(/\[\s*(href|src|action|data)\s*(\^?=)\s*(["'])(\/(?!\/).*?)\3\s*(i?)\s*\]/gi,function(m,n,o,q,v,i){
        return v.indexOf(B+'/')===0?m:':is('+m+',['+n+o+q+P+v+q+(i?' i':'')+'])'})}
        [[Document,['querySelector','querySelectorAll']],[DocumentFragment,['querySelector','querySelectorAll']],[Element,['querySelector','querySelectorAll','matches','closest']]].forEach(function(x){
        x[1].forEach(function(n){var o=x[0].prototype[n];x[0].prototype[n]=function(s){if(arguments.length)arguments[0]=sl(s);return o.apply(this,arguments)}})});
        [['HTMLScriptElement','src'],['HTMLImageElement','src'],['HTMLIFrameElement','src'],['HTMLSourceElement','src'],['HTMLMediaElement','src'],['HTMLEmbedElement','src'],['HTMLInputElement','src'],['HTMLLinkElement','href'],['HTMLAnchorElement','href'],['HTMLFormElement','action'],['HTMLObjectElement','data']].forEach(function(x){
        var c=window[x[0]],d=c&&Object.getOwnPropertyDescriptor(c.prototype,x[1]);if(d&&d.set)Object.defineProperty(c.prototype,x[1],{configurable:true,enumerable:d.enumerable,get:d.get,set:function(v){v=ab(String(v));if(x[1]==='href')co(this,v);d.set.call(this,v)}})});
        ['HTMLScriptElement','HTMLLinkElement'].forEach(function(n){var c=window[n];if(c&&'integrity' in c.prototype)Object.defineProperty(c.prototype,'integrity',{configurable:true,enumerable:true,get:function(){return''},set:function(){}})});
        var A=Element.prototype.setAttribute;Element.prototype.setAttribute=function(n,v){if(String(n).toLowerCase()==='integrity')return;if(T[this.localName]===String(n).toLowerCase()){v=ab(String(v));co(this,v)}return A.call(this,n,v)};
        function fx(e){var n=T[e.localName],v=n&&GA.call(e,n);if(v){var w=ab(v);if(w!==v){co(e,w);A.call(e,n,w)}}}
        new MutationObserver(function(l){l.forEach(function(m){m.addedNodes.forEach(function(e){if(e.nodeType!==1)return;fx(e);if(e.firstElementChild)e.querySelectorAll('[src],[href],[action],[data]').forEach(fx)})})}).observe(document,{childList:true,subtree:true});
        var H=Object.prototype.hasOwnProperty,J={};__K__.split(/;\s*/).forEach(function(c){if(!c)return;var i=c.indexOf('=');J[i<0?c:c.slice(0,i)]=i<0?'':c.slice(i+1)});
        function jc(v){v=String(v);var kv=v.split(';')[0],i=kv.indexOf('='),n=(i<0?kv:kv.slice(0,i)).trim(),x=/;\s*expires\s*=\s*([^;]+)/i.exec(v),p=/;\s*path\s*=\s*(\/[^;]*)/i.exec(v);
        if(p&&location.pathname.slice(P.length).indexOf(p[1].trim())!==0)return;
        if(/;\s*max-age\s*=\s*(-|0\b)/i.test(v)||(x&&Date.parse(x[1])<Date.now()))delete J[n];else J[n]=i<0?'':kv.slice(i+1).trim()}
        __N__.forEach(jc);
        try{document.cookie}catch(e){try{Object.defineProperty(document,'cookie',{configurable:true,get:function(){return Object.keys(J).map(function(k){return k+'='+J[k]}).join('; ')},
        set:function(v){v=String(v);jc(v);
        try{var q=new XMLHttpRequest();X.call(q,'POST',P+'/~cookie',false);q.withCredentials=true;q.send(v)}catch(e){}}})}catch(e){}}
        var NS='bastion-tunnel:',S={l:{},s:{}};try{if(window.name.indexOf(NS)===0)S=JSON.parse(window.name.slice(NS.length))}catch(e){}
        function sv(){try{window.name=NS+JSON.stringify(S)}catch(e){}}
        var SP=window.Storage&&Storage.prototype,SV=new WeakMap();
        function st(d){var a=Object.assign(Object.create(SP||null),{getItem:function(k){k=String(k);return H.call(S[d],k)?S[d][k]:null},setItem:function(k,v){S[d][String(k)]=String(v);sv()},
        removeItem:function(k){delete S[d][String(k)];sv()},clear:function(){S[d]={};sv()},key:function(i){var k=Object.keys(S[d]);return i<k.length?k[i]:null}});
        var px=new Proxy(a,{get:function(t,p){if(p==='length')return Object.keys(S[d]).length;if(p in t)return t[p];if(typeof p!=='string')return undefined;var v=t.getItem(p);return v===null?undefined:v},
        set:function(t,p,v){t.setItem(p,v);return true},deleteProperty:function(t,p){t.removeItem(p);return true},has:function(t,p){return p in t||H.call(S[d],p)},
        ownKeys:function(){return Object.keys(S[d])},getOwnPropertyDescriptor:function(t,p){if(H.call(S[d],p))return{value:S[d][p],enumerable:true,configurable:true,writable:true}}});SV.set(px,a);return px}
        if(SP)['getItem','setItem','removeItem','clear','key'].forEach(function(n){var o=SP[n];SP[n]=function(){var a=SV.get(this);return(a?a[n]:o).apply(a||this,arguments)}});
        ['localStorage','sessionStorage'].forEach(function(n,i){try{window[n].length}catch(e){try{Object.defineProperty(window,n,{configurable:true,value:st(i?'s':'l')})}catch(e2){}}});
        if(!document.domain)try{Object.defineProperty(document,'domain',{configurable:true,get:function(){return new URL(C).hostname},set:function(){}})}catch(e){}
        var I=window.IDBFactory&&IDBFactory.prototype;if(I)['open','deleteDatabase'].forEach(function(n){var o=I[n];I[n]=function(){try{return o.apply(this,arguments)}catch(e){if(e.name!=='SecurityError')throw e;
        var q=new EventTarget();q.error=e;q.readyState='done';q.onerror=null;setTimeout(function(){var v=new Event('error',{cancelable:true});if(q.onerror)q.onerror(v);q.dispatchEvent(v)});return q}}});
        var K=window.Worker;if(K){window.Worker=function(u,o){var a=new URL(f(String(u)),document.baseURI).href;if(a.indexOf('http')!==0)return new K(u,o);
        var s='('+wk+')('+JSON.stringify([a,P,B])+');'+(o&&o.type==='module'?'import('+JSON.stringify(a)+')':'importScripts('+JSON.stringify(a)+')');
        return new K(URL.createObjectURL(new Blob([s],{type:'text/javascript'})),Object.assign({},o,{type:'classic'}))};window.Worker.prototype=K.prototype}
        function wk(c){function g(u){u=String(u&&u.url||u);var h=new URL(c[0]);u=new URL(u.replace(/^(https?:)?\/\/(?=\/)/i,''),h);if(u.host===h.host&&/^http/.test(u.protocol)&&u.pathname.indexOf(c[2]+'/')!==0)u=new URL(c[1]+u.pathname+u.search,h);return u.href}
        var i=self.importScripts;self.importScripts=function(){return i.apply(self,[].map.call(arguments,g))};
        var F=self.fetch;self.fetch=function(u,o){return F.call(self,typeof u==='string'||u instanceof URL?g(u):u,Object.assign({credentials:'include'},o||{}))};
        var X=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(m,u){arguments[1]=g(u);var r=X.apply(this,arguments);try{this.withCredentials=true}catch(e){}return r}}})();
        """;

    private static async Task ErrorAsync(HttpContext http, int status, string title, string text)
    {
        if (http.Response.HasStarted) return;
        http.Response.StatusCode = status;
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'";
        var html = $$"""
            <!DOCTYPE html><html lang="{{Texts.Current.Language.Code}}"><head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(Texts.Say(title))}}</title>
            <style>body{font:15px system-ui,sans-serif;background:#0b0e10;color:#e6ecee;display:grid;place-items:center;min-height:90vh;margin:0}
            div{max-width:560px;padding:24px 28px;border:1px solid #232c32;border-radius:12px;background:#141a1e}h1{font-size:18px;margin:0 0 8px}p{color:#94a2a8;margin:0}</style>
            </head><body><div><h1>{{WebUtility.HtmlEncode(Texts.Say(title))}}</h1><p>{{WebUtility.HtmlEncode(Texts.Say(text))}}</p></div></body></html>
            """;
        await http.Response.WriteAsync(html);
    }
}
