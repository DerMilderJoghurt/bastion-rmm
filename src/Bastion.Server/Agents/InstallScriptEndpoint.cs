using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>
/// /install/{token}.ps1 bzw. .sh liefert das Installations-Skript ohne Anmeldung, /install/{token}.list die Pakete dazu.
/// Das Token selbst ist der Schlüssel (256 Bit Zufall), unbekannte bekommen nur 404. Ein abgelaufenes bekommt sein Skript weiter,
/// aber keine Pakete mehr: So bleibt ein Lauf bei jedem Start auf fertigen Geräten ohne Fehler, und auf neuen nennt das Skript den Grund.
/// </summary>
public static class InstallScriptEndpoint
{
    public const string PathPrefix = "/install/";

    public static IEndpointRouteBuilder MapInstallScripts(this IEndpointRouteBuilder app)
    {
        app.MapGet(PathPrefix + "{file}", HandleAsync).AllowAnonymous().RequireRateLimiting(RateLimits.Install);
        return app;
    }

    /// <param name="any">Das Token gilt für alle Systeme.</param>
    public static string ScriptUrl(string serverUrl, string token, string os, bool any = false)
        => $"{serverUrl}{PathPrefix}{token}{(any ? "." + os : "")}.{InstallScripts.FileExtension(os)}";

    private static async Task<IResult> HandleAsync(string file, bool? download, HttpContext http, InstallTokens tokens, BastionDbContext db,
        IOptions<BastionOptions> options, Bastion.Server.Updates.AgentReleases releases, AgentDownloadLinks links, CertificateProvider certificates,
        ILogger<InstallTokens> logger, TimeProvider time, CancellationToken ct)
    {
        var dot = file.LastIndexOf('.');
        if (dot < 0) return Results.NotFound();
        var ext = file[(dot + 1)..];
        // Bei einem Token für alle Systeme steht das System vor der Endung: {token}.linux.sh
        var parts = file[..dot].Split('.', 2);
        var token = parts[0];
        var entity = await tokens.FindAsync(token, ct);
        var os = entity is null ? null : InstallTokens.SystemFor(entity.Os, parts.Length > 1 ? parts[1] : null);
        if (entity is null || os is null || ext != "list" && (os == InstallTokens.HomeAssistant || InstallScripts.FileExtension(os) != ext))
        {
            logger.LogWarning("Installations-Skript mit ungültigem Token angefragt von {Ip}", http.Connection.RemoteIpAddress);
            return Results.NotFound();
        }
        http.Response.Headers.CacheControl = "no-store";
        if (ext == "list") return Results.Text(InstallScripts.List(await PlaceDeletion.BlockedAsync(db, null, entity.SiteId, ct) is null ? InstallTokens.Status(entity, time.GetUtcNow()) : "revoked", Packages(os, PublicServerUrl.Resolve(options, http.Request).Url, releases, links)), "text/plain; charset=utf-8");
        var site = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstAsync(s => s.Id == entity.SiteId, ct);
        var serverUrl = PublicServerUrl.Resolve(options, http.Request).Url;
        var script = Build(entity, os, token, $"{site.Customer?.Name} · {site.Name}", serverUrl, certificates);
        logger.LogInformation("Installations-Skript für Standort {SiteId} geladen von {Ip}", entity.SiteId, http.Connection.RemoteIpAddress);
        if (download == true)
        {
            // Mit BOM, damit Windows PowerShell 5.1 die Datei als UTF-8 liest.
            var bytes = os == "windows"
                ? [.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(script)]
                : System.Text.Encoding.UTF8.GetBytes(script);
            return Results.File(bytes, "application/octet-stream", InstallScripts.FileName(os));
        }
        return Results.Text(script, "text/plain; charset=utf-8");
    }

    public static string Build(InstallTokenEntity entity, string os, string token, string label, string serverUrl, CertificateProvider certificates)
        => InstallScripts.Build(os, label, entity.ExpiresUtc, $"{serverUrl}{PathPrefix}{token}{(entity.Os == InstallTokens.AnyOs ? "." + os : "")}", serverUrl, token, certificates.IsSelfSigned ? certificates.Thumbprint : "", entity.OwnerUserId is not null);

    private static IEnumerable<InstallScripts.Package> Packages(string system, string serverUrl, Bastion.Server.Updates.AgentReleases releases, AgentDownloadLinks links)
    {
        var os = system switch { "windows" => AgentOs.Windows, "macos" => AgentOs.MacOs, InstallTokens.Small or InstallTokens.HomeAssistant => AgentOs.Small, _ => AgentOs.Linux };
        foreach (var platform in AgentPackageCatalog.Platforms.Where(p => p.Os == os && (system != InstallTokens.HomeAssistant || HomeAssistantApp.Rids.Contains(p.Rid))))
            if (releases.InstallPackage(platform) is { } package)
                yield return new(platform.ListName, $"{serverUrl}{AgentDownloadLinks.DownloadPath(platform.Rid)}?t={links.CreateToken(platform.Rid)}", package.Sha256);
    }
}
