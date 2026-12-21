using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

[RequirePermission(Permissions.TokensView)]
public sealed class InstallModel(
    UserAccess userAccess,
    IOptions<BastionOptions> options,
    BastionDbContext db,
    SiteTokens siteTokens,
    AgentPackageCatalog catalog,
    AgentDownloadLinks links,
    CertificateProvider certificates) : PageModel
{
    public sealed record Row(AgentPlatform Platform, AgentPackage? Package, string Command);

    public string ServerUrl { get; private set; } = "";
    public bool ServerUrlFromRequest { get; private set; }
    public bool ServerUrlInsecure { get; private set; }
    public bool TokenMissing { get; private set; }
    public string Thumbprint { get; private set; } = "";
    public DateTimeOffset LinksExpireUtc { get; private set; }
    public string PackagesDirectory => catalog.Directory;
    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public IReadOnlyList<SiteOption> SiteOptions { get; private set; } = [];

    /// <summary>Gewählter Standort. Leer: globales Token, Gerät bleibt zunächst ohne Standort.</summary>
    public SiteOption? Site { get; private set; }
    public bool SiteTokenUnreadable { get; private set; }
    public bool CanUseGlobalToken { get; private set; }

    public async Task OnGetAsync(Guid? site, CancellationToken ct)
    {
        // Seite enthält das Enrollment-Token: nicht zwischenspeichern.
        Response.Headers.CacheControl = "no-store";

        var configured = options.Value.PublicUrl.Trim().TrimEnd('/');
        ServerUrlFromRequest = configured.Length == 0;
        ServerUrl = ServerUrlFromRequest
            ? $"{Request.Scheme}://{Request.Host}{Request.PathBase}".TrimEnd('/')
            : configured;
        ServerUrlInsecure = !ServerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        var access = await userAccess.GetAsync(ct);
        var allowed = access.CustomerIds(Permissions.TokensView);
        SiteOptions = (await SiteOption.LoadAsync(db, ct)).Where(s => allowed is null || allowed.Contains(s.CustomerId)).ToList();
        // Globales Token (Gerät ohne Standort) nur mit Recht für alle Kunden.
        CanUseGlobalToken = access.HasGlobal(Permissions.TokensView);
        var token = CanUseGlobalToken ? options.Value.EnrollmentToken : "";
        if (!CanUseGlobalToken && site is null && SiteOptions.Count > 0) site = SiteOptions[0].SiteId;
        if (site is { } siteId && SiteOptions.FirstOrDefault(s => s.SiteId == siteId) is { } option)
        {
            Site = option;
            var entity = await db.Sites.AsNoTracking().FirstAsync(s => s.Id == siteId, ct);
            token = siteTokens.Reveal(entity);
            SiteTokenUnreadable = token.Length == 0;
        }
        TokenMissing = string.IsNullOrEmpty(token);
        Thumbprint = certificates.IsSelfSigned ? certificates.Thumbprint : "";
        LinksExpireUtc = links.ExpiresUtc;

        Rows = AgentPackageCatalog.Platforms
            .Select(p =>
            {
                var package = catalog.Find(p);
                var downloadUrl = $"{ServerUrl}{AgentDownloadLinks.DownloadPath(p.Rid)}?t={links.CreateToken(p.Rid)}";
                var command = package is null ? "" : InstallCommands.Build(p.Os, downloadUrl, ServerUrl, token, Thumbprint);
                return new Row(p, package, command);
            })
            .ToList();
    }

    public static string FormatSize(long bytes) => $"{bytes / 1024d / 1024:0.0} MB";
}
