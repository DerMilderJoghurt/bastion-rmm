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
        var path = "/" + (rest ?? "") + req.QueryString;

        // ---- Anfrage an den Agent ----
        var headers = new List<string[]>();
        foreach (var h in req.Headers)
        {
            if (SkipRequest.Contains(h.Key)) continue;
            foreach (var v in h.Value) if (v is not null) headers.Add([h.Key, v]);
        }
        var deviceCookies = FilterCookies(req.Headers.Cookie.ToString());
        if (deviceCookies.Length > 0) headers.Add(["Cookie", deviceCookies]);
        var targetOrigin = tunnel.Target.GetLeftPart(UriPartial.Authority);
        if (req.Headers.Origin.Count > 0 && !HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method))
            headers.Add(["Origin", targetOrigin]);
        if (Uri.TryCreate(req.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
            && referer.AbsolutePath.StartsWith(tunnel.Prefix + "/", StringComparison.Ordinal))
            headers.Add(["Referer", targetOrigin + referer.PathAndQuery[tunnel.Prefix.Length..]]);

        var hasBody = req.ContentLength > 0 || req.Headers.TransferEncoding.Count > 0;
        var (id, reader) = tunnel.Begin();
        using var abort = ct.Register(() => _ = tunnel.SendAsync(RemoteTunnelProtocol.Cancel, id, ReadOnlyMemory<byte>.Empty, CancellationToken.None));
        try
        {
            var head = JsonSerializer.SerializeToUtf8Bytes(new TunnelRequestHead(req.Method, path, headers, hasBody), JsonSerializerOptions.Web);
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
                if (name.Equals("Location", StringComparison.OrdinalIgnoreCase)) res.Headers.Append("Location", RewriteUrl(value, tunnel));
                else if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) res.Headers.Append("Set-Cookie", RewriteCookie(value, tunnel, secure));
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
                    text = kind == "html" ? RewriteHtml(text, tunnel) : RewriteCss(text, tunnel);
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

    /// <summary>Absolute Adressen des Ziels und Pfade ab "/" in Tunnel-Adressen umwandeln.</summary>
    internal static string RewriteUrl(string value, TunnelSession tunnel)
    {
        if (value.StartsWith("//", StringComparison.Ordinal))
        {
            return Uri.TryCreate("http:" + value, UriKind.Absolute, out var pr) && SameHost(pr, tunnel.Target)
                ? tunnel.Prefix + pr.PathAndQuery + pr.Fragment : value;
        }
        if (value.StartsWith('/')) return value.StartsWith(tunnel.Prefix + "/", StringComparison.Ordinal) ? value : tunnel.Prefix + value;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && SameHost(uri, tunnel.Target))
            return tunnel.Prefix + uri.PathAndQuery + uri.Fragment;
        return value;
    }

    private static bool SameHost(Uri a, Uri b) => string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    /// <summary>Cookie des Geräts auf den Tunnel-Pfad beschränken, Domain entfernen, in der Sandbox nutzbar machen.</summary>
    internal static string RewriteCookie(string value, TunnelSession tunnel, bool secure)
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
                result.Add("Path=" + tunnel.Prefix + (p.StartsWith('/') ? p : "/" + p));
                hasPath = true;
                continue;
            }
            result.Add(attr);
        }
        if (!hasPath) result.Add("Path=" + tunnel.Prefix + "/");
        // Seiten in der Sandbox gelten als fremde Website: Cookies brauchen SameSite=None (geht nur mit Secure).
        result.Add(secure ? "SameSite=None; Secure" : "SameSite=Lax");
        return string.Join("; ", result);
    }

    [GeneratedRegex("""(\s(?:href|src|action|formaction|poster|data|background|manifest)\s*=\s*["']?)(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex RootAttr();
    [GeneratedRegex("""(url\(\s*["']?)(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex CssUrl();
    [GeneratedRegex("""(@import\s+["'])(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex CssImport();
    [GeneratedRegex("""(content\s*=\s*["']\s*\d+\s*;\s*url\s*=\s*["']?)(/(?!/))""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRefresh();
    [GeneratedRegex("""<head(\s[^>]*)?>""", RegexOptions.IgnoreCase)]
    private static partial Regex HeadTag();

    internal static string RewriteHtml(string html, TunnelSession tunnel)
    {
        var p = tunnel.Prefix;
        html = ReplaceAbsolute(html, tunnel);
        html = RootAttr().Replace(html, m => html.AsSpan(m.Index + m.Length).StartsWith(p[1..] + "/") ? m.Value : m.Groups[1].Value + p + "/");
        html = MetaRefresh().Replace(html, m => m.Groups[1].Value + p + "/");
        html = RewriteCss(html, tunnel);
        var script = "<script>" + Shim.Replace("__P__", JsonSerializer.Serialize(p)) + "</script>";
        var head = HeadTag().Match(html);
        return head.Success ? html.Insert(head.Index + head.Length, script) : script + html;
    }

    internal static string RewriteCss(string css, TunnelSession tunnel)
    {
        css = ReplaceAbsolute(css, tunnel);
        css = CssUrl().Replace(css, m => css.AsSpan(m.Index + m.Length).StartsWith(tunnel.Prefix[1..] + "/") ? m.Value : m.Groups[1].Value + tunnel.Prefix + "/");
        return CssImport().Replace(css, m => m.Groups[1].Value + tunnel.Prefix + "/");
    }

    private static string ReplaceAbsolute(string text, TunnelSession tunnel)
    {
        var authority = tunnel.Target.IsDefaultPort ? tunnel.Target.Host : tunnel.Target.Authority;
        foreach (var origin in new[] { $"http://{authority}", $"https://{authority}", $"//{authority}" })
        {
            text = Regex.Replace(text, Regex.Escape(origin) + "(?=[/\"'?#\\s)]|$)", tunnel.Prefix, RegexOptions.IgnoreCase);
        }
        return text;
    }

    /// <summary>Kleines Skript für die Seiten im Tunnel: Pfade ab "/" in fetch, XMLHttpRequest und window.open umleiten.</summary>
    private const string Shim = """
        (function(){var P=__P__;function f(u){try{if(typeof u!=='string'&&u&&u.href)u=u.href;if(typeof u!=='string')return u;
        if(u.charAt(0)==='/'&&u.charAt(1)!=='/'&&u.indexOf(P+'/')!==0)return P+u;return u}catch(e){return u}}
        var F=window.fetch;if(F)window.fetch=function(i,o){if(typeof i==='string'||i instanceof URL)i=f(String(i));o=Object.assign({credentials:'include'},o||{});return F.call(this,i,o)};
        var X=XMLHttpRequest.prototype.open;XMLHttpRequest.prototype.open=function(m,u){arguments[1]=f(u);var r=X.apply(this,arguments);try{this.withCredentials=true}catch(e){}return r};
        var W=window.open;window.open=function(u){if(arguments.length)arguments[0]=f(u);return W.apply(this,arguments)};})();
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
