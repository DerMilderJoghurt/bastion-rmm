using System.IO.Compression;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Web;

/// <summary>Seiten, Skripte und Design schnell zum Browser bringen (ab 0.76.2): gepackt übertragen und lange behalten.</summary>
public static class PageDelivery
{
    /// <summary>Ein Jahr. „immutable“ spart auch die Nachfrage beim Neuladen der Seite.</summary>
    internal const string Forever = "public, max-age=31536000, immutable";

    public static void AddPageDelivery(this IServiceCollection services)
    {
        services.AddResponseCompression(o =>
        {
            o.EnableForHttps = true;
            o.MimeTypes = ["text/html", "text/css", "text/javascript", "application/javascript", "application/json", "application/manifest+json", "image/svg+xml"];
        });
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.AddSingleton<IResponseCompressionProvider, OwnPagesOnly>();
        services.AddOptions<StaticFileOptions>().Configure<IFileVersionProvider>((o, versions) => o.OnPrepareResponse = c => Keep(c.Context, versions));
    }

    /// <summary>
    /// Trägt die Adresse die Prüfsumme der Datei, ändert sich mit dem Inhalt auch die Adresse. Dann muss der Browser nie mehr nachfragen.
    /// Eine alte Prüfsumme (Seite war vor dem Update offen) bleibt wie bisher.
    /// </summary>
    internal static void Keep(HttpContext http, IFileVersionProvider versions)
    {
        if (IsCurrent(http.Request, versions)) http.Response.Headers.CacheControl = Forever;
    }

    internal static bool IsCurrent(HttpRequest request, IFileVersionProvider versions)
    {
        if (request.Query["v"] is not [{ Length: > 0 } asked]) return false;
        var current = versions.AddFileVersionToPath(request.PathBase, request.Path.Value ?? "/");
        return current.IndexOf("?v=", StringComparison.Ordinal) is var at and >= 0 && string.Equals(current[(at + 3)..].Split('&')[0], asked, StringComparison.Ordinal);
    }

    /// <summary>
    /// Packt nur, was eine Seite von Bastion selbst anfordert. An der Größe gepackter Antworten ließe sich sonst Geheimes erraten, wenn eine fremde
    /// Seite im selben Browser immer neue Anfragen stellt (BREACH). Skripte und Design enthalten nichts Geheimes. Seiten entfernter Geräte
    /// und der Verkehr mit den Agents gehen unverändert durch.
    /// </summary>
    internal sealed class OwnPagesOnly(IServiceProvider services, IOptions<ResponseCompressionOptions> options) : IResponseCompressionProvider
    {
        private readonly ResponseCompressionProvider _inner = new(services, options);
        public ICompressionProvider? GetCompressionProvider(HttpContext context) => _inner.GetCompressionProvider(context);
        public bool ShouldCompressResponse(HttpContext context) => _inner.ShouldCompressResponse(context);
        public bool CheckRequestAcceptsCompression(HttpContext context) => Allowed(context.Request) && _inner.CheckRequestAcceptsCompression(context);
    }

    internal static bool Allowed(HttpRequest request)
        => !request.Path.StartsWithSegments("/tunnel") && !request.Path.StartsWithSegments("/hubs") && !request.Path.StartsWithSegments("/api/agent")
            && (request.Path.StartsWithSegments("/css") || request.Path.StartsWithSegments("/js") || request.Headers["Sec-Fetch-Site"].ToString() is "same-origin" or "none");
}
