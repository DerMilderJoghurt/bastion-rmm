using System.Security.Cryptography.X509Certificates;
using Bastion.Server.Tls;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Bastion.Server.Upkeep;

/// <summary>
/// Antwortet auf den Ports von Bastion, solange eine Sicherung eingespielt wird. Mit 503 warten auch die Agents und behalten ihre Zugangsdaten.
/// </summary>
internal sealed class RestorePage : IAsyncDisposable
{
    private readonly WebApplication _app;
    public int? Percent { get; set; }

    private RestorePage(TlsOptions tls, CertificateProvider certificates)
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        X509Certificate2? certificate = null;
        if (tls.Enabled) try { certificate = certificates.GetCertificate(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { }
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(k =>
        {
            k.ListenAnyIP(tls.HttpPort);
            if (certificate is not null) k.ListenAnyIP(tls.HttpsPort, l => l.UseHttps(new HttpsConnectionAdapterOptions { ServerCertificate = certificate }));
        });
        _app = builder.Build();
        _app.Run(AnswerAsync);
    }

    /// <returns>null, wenn ein Port belegt ist. Die Seite ist nur Beigabe.</returns>
    public static async Task<RestorePage?> StartAsync(TlsOptions tls, ILogger logger)
    {
        RestorePage? page = null;
        try
        {
            page = new(tls, new(tls, logger));
            await page._app.StartAsync();
            return page;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Die Seite zum Fortschritt ließ sich nicht starten: {Message}", ex.Message);
            if (page is not null) await page._app.DisposeAsync();
            return null;
        }
    }

    private Task AnswerAsync(HttpContext http)
    {
        http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        http.Response.Headers.RetryAfter = "10";
        http.Response.Headers.CacheControl = "no-store";
        // Die Seiten von Bastion fragen über ihre Schnittstelle nach dem Fortschritt.
        if (http.Request.Path == "/healthz" || http.Request.Path.StartsWithSegments("/api")) return http.Response.WriteAsJsonAsync(new { restoring = true, percent = Percent });
        http.Response.ContentType = "text/html; charset=utf-8";
        var german = !http.Request.Headers.AcceptLanguage.ToString().TrimStart().StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var (title, text) = german ? ("Sicherung wird eingespielt", "Bastion startet danach von selbst. Schalte den Server nicht aus.") : ("Restoring backup", "Bastion starts on its own afterwards. Do not switch off the server.");
        return http.Response.WriteAsync($$"""
            <!DOCTYPE html><html lang="{{(german ? "de" : "en")}}"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><meta http-equiv="refresh" content="3"><title>{{title}}</title>
            <style>body{margin:0;min-height:100vh;display:grid;place-items:center;background:#0b1120;color:#e2e8f0;font:16px system-ui,sans-serif;text-align:center}p{color:#94a3b8}progress{width:18rem;height:.6rem;accent-color:#3b82f6}</style>
            <main><h1>{{title}}</h1><progress max="100" {{(Percent is { } p ? $"value=\"{p}\"" : "")}}></progress><p>{{text}}</p></main></html>
            """);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
