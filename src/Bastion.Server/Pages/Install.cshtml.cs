using Bastion.Server.Agents;
using Bastion.Server.Tls;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

public sealed class InstallModel(
    IOptions<BastionOptions> options,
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

    public void OnGet()
    {
        // Seite enthält das Enrollment-Token: nicht zwischenspeichern.
        Response.Headers.CacheControl = "no-store";

        var configured = options.Value.PublicUrl.Trim().TrimEnd('/');
        ServerUrlFromRequest = configured.Length == 0;
        ServerUrl = ServerUrlFromRequest
            ? $"{Request.Scheme}://{Request.Host}{Request.PathBase}".TrimEnd('/')
            : configured;
        ServerUrlInsecure = !ServerUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        var token = options.Value.EnrollmentToken;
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
