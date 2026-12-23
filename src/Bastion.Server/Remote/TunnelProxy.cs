using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Authorization;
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
    };

    /// <summary>Sandbox für alle Antworten aus dem Tunnel. Ohne allow-same-origin: eigener Ursprung, kein Zugriff auf Bastion.</summary>
    public const string SandboxPolicy =
        "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads allow-pointer-lock; frame-ancestors 'self'";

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
            http.Response.Headers.AccessControlExposeHeaders = "*";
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
        var path = "/" + rest + req.QueryString;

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

        var hasBody = req.ContentLength > 0 || req.Headers.TransferEncoding.Count > 0;
        var (id, reader) = tunnel.Begin();
        using var abort = ct.Register(() => _ = tunnel.SendAsync(RemoteTunnelProtocol.Cancel, id, ReadOnlyMemory<byte>.Empty, CancellationToken.None));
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
                await ErrorAsync(http, 502, "Ziel nicht erreichbar", Encoding.UTF8.GetString(first.Data));
                return;
            }
            if (first.Type != RemoteTunnelProtocol.ResponseHead) { await ErrorAsync(http, 502, "Fehler", "Unerwartete Antwort vom Agent."); return; }
            var response = JsonSerializer.Deserialize<TunnelResponseHead>(first.Data, JsonSerializerOptions.Web)!;

            var res = http.Response;
            res.StatusCode = response.Status;
            string? contentType = null;
            long? contentLength = null;
            var secure = req.IsHttps || IsLocalhost(req.Host.Host);
            foreach (var h in response.Headers)
            {
                if (h.Length != 2) continue;
                var (name, value) = (h[0], h[1]);
                if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = value;
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && long.TryParse(value, out var len)) contentLength = len;
                if (name.Equals("Location", StringComparison.OrdinalIgnoreCase)) res.Headers.Append("Location", RewriteUrl(value, view));
                else if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) res.Headers.Append("Set-Cookie", RewriteCookie(value, view, secure));
                else if (!SkipResponse.Contains(name)) res.Headers.Append(name, value);
            }
            res.Headers.ContentSecurityPolicy = SandboxPolicy;
            res.Headers["Referrer-Policy"] = "strict-origin";
            res.Headers.CacheControl = res.Headers.CacheControl.Count > 0 ? res.Headers.CacheControl : "no-cache";
            // Für Sprünge per JavaScript auf "/…" (siehe UseTunnelFallback).
            res.Cookies.Append(FallbackCookie, token, new CookieOptions
            {
                Path = "/", HttpOnly = true, Secure = secure, SameSite = secure ? Microsoft.AspNetCore.Http.SameSiteMode.None : Microsoft.AspNetCore.Http.SameSiteMode.Lax,
                MaxAge = TunnelStore.IdleTimeout,
            });

            var kind = RewriteKind(contentType);
            if (kind is null && contentLength is not null && req.Method != "HEAD") res.ContentLength = contentLength;
            if (kind is not null && req.Method != "HEAD")
            {
                var body = await CollectAsync(reader, MaxRewriteBytes, ct);
                if (body.Complete)
                {
                    var encoding = EncodingOf(contentType);
                    var text = encoding.GetString(body.Data);
                    text = kind == "html" ? RewriteHtml(text, view, deviceCookies) : RewriteCss(text, view);
                    var bytes = encoding.GetBytes(text);
                    res.ContentLength = bytes.Length;
                    await res.Body.WriteAsync(bytes, ct);
                    return;
                }
                // Zu groß zum Umschreiben: unverändert weiterreichen.
                await res.Body.WriteAsync(body.Data, ct);
            }
            while (await reader.WaitToReadAsync(ct))
            {
                while (reader.TryRead(out var part))
                {
                    if (part.Type == RemoteTunnelProtocol.ResponseBody) await res.Body.WriteAsync(part.Data, ct);
                    else if (part.Type is RemoteTunnelProtocol.ResponseEnd or RemoteTunnelProtocol.Error) return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (TimeoutException)
        {
            if (!http.Response.HasStarted) await ErrorAsync(http, 504, "Agent nicht verbunden", "Der Agent hat den Tunnel nicht rechtzeitig aufgebaut.");
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or IOException)
        {
            loggers.CreateLogger("Bastion.Tunnel").LogDebug(ex, "Tunnel-Anfrage abgebrochen");
            if (!http.Response.HasStarted) await ErrorAsync(http, 502, "Verbindung unterbrochen", "Die Verbindung zum Agent ist abgebrochen.");
        }
        finally
        {
            tunnel.End(id);
        }
    }

    private static async Task<(byte[] Data, bool Complete)> CollectAsync(System.Threading.Channels.ChannelReader<(byte Type, byte[] Data)> reader, int max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (await reader.WaitToReadAsync(ct))
        {
            while (reader.TryRead(out var part))
            {
                if (part.Type is RemoteTunnelProtocol.ResponseEnd or RemoteTunnelProtocol.Error) return (ms.ToArray(), true);
                ms.Write(part.Data);
                if (ms.Length > max) return (ms.ToArray(), false);
            }
        }
        return (ms.ToArray(), true);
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

    internal static string? RewriteKind(string? contentType)
    {
        if (contentType is null) return null;
        var media = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return media switch { "text/html" or "application/xhtml+xml" => "html", "text/css" => "css", _ => null };
    }

    private static Encoding EncodingOf(string? contentType)
    {
        if (contentType is not null && MediaTypeHeaderValue.TryParse(contentType, out var mt) && mt.Charset.HasValue)
        {
            try { return Encoding.GetEncoding(mt.Charset.Value!.Trim('"')); } catch (ArgumentException) { }
        }
        return new UTF8Encoding(false);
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
    [GeneratedRegex("""(<(?:link|script)\s[^>]*?)\sintegrity\s*=\s*(?:"[^"]*"|'[^']*')""", RegexOptions.IgnoreCase)]
    private static partial Regex Integrity();
    [GeneratedRegex("""<head(\s[^>]*)?>""", RegexOptions.IgnoreCase)]
    private static partial Regex HeadTag();

    internal static string RewriteHtml(string html, TunnelView view, string cookies = "")
    {
        var p = view.Prefix;
        // 'self' passt in der Sandbox auf nichts, die Seite würde sich damit selbst aussperren. Prüfsummen passen nach dem Umschreiben nicht mehr.
        html = Integrity().Replace(MetaPolicy().Replace(html, ""), "$1");
        html = ReplaceAbsolute(html, view);
        html = AbsoluteAttr().Replace(html, m => m.Groups[1].Value + RewriteUrl(m.Groups[2].Value, view));
        html = MetaRefreshAbsolute().Replace(html, m => m.Groups[1].Value + RewriteUrl(m.Groups[2].Value, view));
        html = RootAttr().Replace(html, m => html.AsSpan(m.Index + m.Length).StartsWith(view.Base[1..] + "/") ? m.Value : m.Groups[1].Value + p + "/");
        html = MetaRefresh().Replace(html, m => html.AsSpan(m.Index + m.Length).StartsWith(view.Base[1..] + "/") ? m.Value : m.Groups[1].Value + p + "/");
        html = RewriteCss(html, view);
        var script = "<script>" + Shim.Replace("__P__", JsonSerializer.Serialize(p)).Replace("__B__", JsonSerializer.Serialize(view.Base))
            .Replace("__M__", JsonSerializer.Serialize(Origin(view.Main))).Replace("__C__", JsonSerializer.Serialize(Origin(view.Target))).Replace("__K__", JsonSerializer.Serialize(cookies)) + "</script>" + ImportMap(view);
        var head = HeadTag().Match(html);
        return head.Success ? html.Insert(head.Index + head.Length, script) : script + html;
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
    /// </summary>
    private const string Shim = """
        (function(){var P=__P__,B=__B__,M=__M__,C=__C__,L=location.protocol+'//'+location.host.toLowerCase();function f(u){try{if(typeof u!=='string'&&u&&u.href)u=u.href;if(typeof u!=='string')return u;
        if(u.charAt(0)==='/'&&u.charAt(1)!=='/'){return u.indexOf(B+'/')===0?u:P+u}
        var m=/^(https?:)?\/\/([^\/?#]+)(.*)$/i.exec(u);if(!m)return u;var s=(m[1]||(C.split(':')[0]+':')).toLowerCase(),o=s+'//'+m[2].toLowerCase(),r=m[3]||'/';
        if(r.charAt(0)!=='/')r='/'+r;if(o===L)return r.indexOf(B+'/')===0?r:P+r;if(o===C)return P+r;if(o===M)return B+r;return B+'/~/'+s.slice(0,-1)+'/'+m[2]+r}catch(e){return u}}
        var F=window.fetch;if(F)window.fetch=function(i,o){if(typeof i==='string'||i instanceof URL)i=f(String(i));else if(i instanceof Request){var n=f(i.url);if(n!==i.url&&new URL(n,L).href!==i.url)i=new Request(n,i)}o=Object.assign({credentials:'include'},o||{});return F.call(this,i,o)};
        var X=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(m,u){arguments[1]=f(u);var r=X.apply(this,arguments);try{this.withCredentials=true}catch(e){}return r};
        var W=window.open;window.open=function(u){if(arguments.length)arguments[0]=f(u);return W.apply(this,arguments)};
        var E=window.EventSource;if(E){window.EventSource=function(u,o){return new E(f(u),Object.assign({withCredentials:true},o||{}))};window.EventSource.prototype=E.prototype}
        var N=navigator.sendBeacon;if(N)navigator.sendBeacon=function(u,d){return N.call(navigator,f(u),d)};
        ['pushState','replaceState'].forEach(function(n){var h=history[n];history[n]=function(s,t,u){try{return u==null?h.call(history,s,t):h.call(history,s,t,f(String(u)))}catch(e){try{return h.call(history,s,t)}catch(e2){}}}});
        try{navigator.serviceWorker}catch(e){try{Object.defineProperty(navigator,'serviceWorker',{configurable:true,value:{controller:null,ready:new Promise(function(){}),
        register:function(){return Promise.reject(new Error('Im Tunnel nicht verfügbar'))},getRegistrations:function(){return Promise.resolve([])},getRegistration:function(){return Promise.resolve()},addEventListener:function(){},removeEventListener:function(){}}})}catch(e2){}}
        var T={script:'src',img:'src',iframe:'src',frame:'src',source:'src',audio:'src',video:'src',embed:'src',input:'src',track:'src',link:'href',a:'href',area:'href',form:'action',object:'data'};
        function ab(u){return typeof u==='string'&&/^\s*(\/|https?:)/i.test(u)?f(u.trim()):u}
        [['HTMLScriptElement','src'],['HTMLImageElement','src'],['HTMLIFrameElement','src'],['HTMLSourceElement','src'],['HTMLMediaElement','src'],['HTMLEmbedElement','src'],['HTMLInputElement','src'],['HTMLLinkElement','href'],['HTMLAnchorElement','href'],['HTMLFormElement','action'],['HTMLObjectElement','data']].forEach(function(x){
        var c=window[x[0]],d=c&&Object.getOwnPropertyDescriptor(c.prototype,x[1]);if(d&&d.set)Object.defineProperty(c.prototype,x[1],{configurable:true,enumerable:d.enumerable,get:d.get,set:function(v){d.set.call(this,ab(String(v)))}})});
        var A=Element.prototype.setAttribute;Element.prototype.setAttribute=function(n,v){return A.call(this,n,T[this.localName]===String(n).toLowerCase()?ab(String(v)):v)};
        function fx(e){var n=T[e.localName],v=n&&e.getAttribute(n);if(v){var w=ab(v);if(w!==v)A.call(e,n,w)}}
        new MutationObserver(function(l){l.forEach(function(m){m.addedNodes.forEach(function(e){if(e.nodeType!==1)return;fx(e);if(e.firstElementChild)e.querySelectorAll('[src],[href],[action],[data]').forEach(fx)})})}).observe(document,{childList:true,subtree:true});
        var H=Object.prototype.hasOwnProperty,J={};__K__.split(/;\s*/).forEach(function(c){if(!c)return;var i=c.indexOf('=');J[i<0?c:c.slice(0,i)]=i<0?'':c.slice(i+1)});
        try{document.cookie}catch(e){try{Object.defineProperty(document,'cookie',{configurable:true,get:function(){return Object.keys(J).map(function(k){return k+'='+J[k]}).join('; ')},
        set:function(v){v=String(v);var kv=v.split(';')[0],i=kv.indexOf('='),n=(i<0?kv:kv.slice(0,i)).trim(),x=/;\s*expires\s*=\s*([^;]+)/i.exec(v);
        if(/;\s*max-age\s*=\s*(-|0\b)/i.test(v)||(x&&Date.parse(x[1])<Date.now()))delete J[n];else J[n]=i<0?'':kv.slice(i+1).trim();
        try{var q=new XMLHttpRequest();X.call(q,'POST',P+'/~cookie',false);q.withCredentials=true;q.send(v)}catch(e){}}})}catch(e){}}
        var NS='bastion-tunnel:',S={l:{},s:{}};try{if(window.name.indexOf(NS)===0)S=JSON.parse(window.name.slice(NS.length))}catch(e){}
        function sv(){try{window.name=NS+JSON.stringify(S)}catch(e){}}
        function st(d){var a={getItem:function(k){k=String(k);return H.call(S[d],k)?S[d][k]:null},setItem:function(k,v){S[d][String(k)]=String(v);sv()},
        removeItem:function(k){delete S[d][String(k)];sv()},clear:function(){S[d]={};sv()},key:function(i){var k=Object.keys(S[d]);return i<k.length?k[i]:null}};
        return new Proxy(a,{get:function(t,p){if(p==='length')return Object.keys(S[d]).length;if(p in t)return t[p];if(typeof p!=='string')return undefined;var v=t.getItem(p);return v===null?undefined:v},
        set:function(t,p,v){t.setItem(p,v);return true},deleteProperty:function(t,p){t.removeItem(p);return true},has:function(t,p){return p in t||H.call(S[d],p)},
        ownKeys:function(){return Object.keys(S[d])},getOwnPropertyDescriptor:function(t,p){if(H.call(S[d],p))return{value:S[d][p],enumerable:true,configurable:true,writable:true}}})}
        ['localStorage','sessionStorage'].forEach(function(n,i){try{window[n].length}catch(e){try{Object.defineProperty(window,n,{configurable:true,value:st(i?'s':'l')})}catch(e2){}}});})();
        """;

    private static async Task ErrorAsync(HttpContext http, int status, string title, string text)
    {
        if (http.Response.HasStarted) return;
        http.Response.StatusCode = status;
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'";
        var html = $$"""
            <!DOCTYPE html><html lang="de"><head><meta charset="utf-8"><title>{{WebUtility.HtmlEncode(title)}}</title>
            <style>body{font:15px system-ui,sans-serif;background:#0b0e10;color:#e6ecee;display:grid;place-items:center;min-height:90vh;margin:0}
            div{max-width:560px;padding:24px 28px;border:1px solid #232c32;border-radius:12px;background:#141a1e}h1{font-size:18px;margin:0 0 8px}p{color:#94a2a8;margin:0}</style>
            </head><body><div><h1>{{WebUtility.HtmlEncode(title)}}</h1><p>{{WebUtility.HtmlEncode(text)}}</p></div></body></html>
            """;
        await http.Response.WriteAsync(html);
    }
}
