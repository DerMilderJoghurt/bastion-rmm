using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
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
    CertificateProvider certificates,
    InstallTokens installTokens,
    AuditLog audit) : PageModel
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

        (ServerUrl, ServerUrlFromRequest) = PublicServerUrl.Resolve(options, Request);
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

    /// <summary>Kunden und Standorte für den Dialog „Agent installieren“ (nur die, für die der Benutzer das Recht hat).</summary>
    public async Task<IActionResult> OnGetOptionsAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var allowed = access.CustomerIds(Permissions.TokensView);
        var sites = (await SiteOption.LoadAsync(db, ct)).Where(s => allowed is null || allowed.Contains(s.CustomerId)).ToList();
        var customers = sites.GroupBy(s => (s.CustomerId, s.CustomerName)).Select(g => new
        {
            id = g.Key.CustomerId, name = g.Key.CustomerName,
            sites = g.Select(s => new { id = s.SiteId, name = s.SiteName }).ToList(),
        });
        var packages = AgentPackageCatalog.Platforms.Where(p => catalog.Find(p) is not null)
            .Select(p => new { rid = p.Rid, os = OsKey(p.Os), arch = p.Architecture });
        return new JsonResult(new { customers, packages, maxDays = InstallTokens.MaxDays });
    }

    /// <summary>Legt ein befristetes Token für einen Standort an und liefert Einzeiler, Skript-Adresse und Skript.</summary>
    public async Task<IActionResult> OnPostCreateAsync(string? os, Guid site, int days, int uses, CancellationToken ct)
    {
        if (os is null || !InstallTokens.OsKeys.Contains(os) || days is < 0 or > InstallTokens.MaxDays || uses is < 0 or > InstallTokens.MaxUses) return BadRequest();
        var entity = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == site, ct);
        if (entity is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.TokensView, entity.CustomerId)) return Forbid();

        var user = User.Identity?.Name ?? "unbekannt";
        var (token, record) = await installTokens.CreateAsync(site, os, days, user, ct, uses);
        var label = $"{entity.Customer?.Name} · {entity.Name}";
        await audit.WriteAsync("install.token", label, days == 0 ? $"{OsName(os)}, unbegrenzt gültig" : $"{OsName(os)}, gültig {days} {(days == 1 ? "Tag" : "Tage")}" + (uses > 0 ? $", höchstens {uses} Geräte" : ""), ct);

        var serverUrl = PublicServerUrl.Resolve(options, Request).Url;
        var scriptUrl = InstallScriptEndpoint.ScriptUrl(serverUrl, token, os);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new
        {
            token,
            server = serverUrl,
            expires = InstallTokens.IsUnlimited(record.ExpiresUtc) ? (DateTimeOffset?)null : record.ExpiresUtc,
            scriptUrl,
            downloadUrl = scriptUrl + "?download=true",
            oneLiner = InstallScripts.OneLiner(os, scriptUrl),
            fileName = InstallScripts.FileName(os),
            startCommand = InstallScripts.StartCommand(os),
            script = InstallScriptEndpoint.Build(record, token, label, serverUrl, catalog, links, certificates),
            insecure = !serverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase),
        });
    }

    private static string OsKey(AgentOs os) => os switch { AgentOs.Windows => "windows", AgentOs.MacOs => "macos", _ => "linux" };
    public static string OsName(string os) => os switch { "windows" => "Windows", "macos" => "macOS", _ => "Linux" };

    public static string FormatSize(long bytes) => $"{bytes / 1024d / 1024:0.0} MB";
}
