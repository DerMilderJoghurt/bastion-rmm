using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>
/// /install/{token}.ps1 bzw. .sh: liefert das Installations-Skript ohne Anmeldung, solange das Token gilt.
/// Das Token selbst ist der Schlüssel (256 Bit Zufall); ungültige Anfragen bekommen nur 404.
/// </summary>
public static class InstallScriptEndpoint
{
    public const string PathPrefix = "/install/";

    public static IEndpointRouteBuilder MapInstallScripts(this IEndpointRouteBuilder app)
    {
        app.MapGet(PathPrefix + "{file}", HandleAsync).AllowAnonymous().RequireRateLimiting(RateLimits.Download);
        return app;
    }

    public static string ScriptUrl(string serverUrl, string token, string os) => $"{serverUrl}{PathPrefix}{token}.{InstallScripts.FileExtension(os)}";

    private static async Task<IResult> HandleAsync(string file, bool? download, HttpContext http, InstallTokens tokens, BastionDbContext db,
        IOptions<BastionOptions> options, Bastion.Server.Updates.AgentReleases releases, AgentDownloadLinks links, CertificateProvider certificates,
        ILogger<InstallTokens> logger, CancellationToken ct)
    {
        var dot = file.LastIndexOf('.');
        if (dot < 0) return Results.NotFound();
        var token = file[..dot];
        var ext = file[(dot + 1)..];
        var entity = await tokens.FindValidAsync(token, ct);
        if (entity is null || InstallScripts.FileExtension(entity.Os) != ext)
        {
            logger.LogWarning("Installations-Skript mit ungültigem Token angefragt von {Ip}", http.Connection.RemoteIpAddress);
            return Results.NotFound();
        }
        var site = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstAsync(s => s.Id == entity.SiteId, ct);
        var serverUrl = PublicServerUrl.Resolve(options, http.Request).Url;
        var script = Build(entity, token, $"{site.Customer?.Name} · {site.Name}", serverUrl, releases, links, certificates);
        logger.LogInformation("Installations-Skript für Standort {SiteId} geladen von {Ip}", entity.SiteId, http.Connection.RemoteIpAddress);
        http.Response.Headers.CacheControl = "no-store";
        if (download == true)
        {
            // Mit BOM, damit Windows PowerShell 5.1 die Datei als UTF-8 liest.
            var bytes = entity.Os == "windows"
                ? [.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(script)]
                : System.Text.Encoding.UTF8.GetBytes(script);
            return Results.File(bytes, "application/octet-stream", InstallScripts.FileName(entity.Os));
        }
        return Results.Text(script, "text/plain; charset=utf-8");
    }

    public static string Build(InstallTokenEntity entity, string token, string label, string serverUrl, Bastion.Server.Updates.AgentReleases releases,
        AgentDownloadLinks links, CertificateProvider certificates)
    {
        var os = entity.Os switch { "windows" => AgentOs.Windows, "macos" => AgentOs.MacOs, _ => AgentOs.Linux };
        var packages = AgentPackageCatalog.Platforms.Where(p => p.Os == os)
            .Select(p => (Platform: p, Package: releases.InstallPackage(p)))
            .Where(x => x.Package is not null)
            .Select(x => new InstallScripts.Package(x.Platform.Rid.Split('-')[1],
                $"{serverUrl}{AgentDownloadLinks.DownloadPath(x.Platform.Rid)}?t={links.CreateToken(x.Platform.Rid)}", x.Package!.Sha256))
            .ToList();
        var thumbprint = certificates.IsSelfSigned ? certificates.Thumbprint : "";
        return InstallScripts.Build(entity.Os, label, entity.ExpiresUtc, ScriptUrl(serverUrl, token, entity.Os), serverUrl, token, thumbprint, packages);
    }
}
