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
    AuditLog audit,
    TimeProvider time) : PageModel
{
    public sealed record ActiveToken(Guid Id, string Label, string Os, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc, string CreatedBy, int Enrollments);
    public IReadOnlyList<ActiveToken> ActiveTokens { get; private set; } = [];
    public bool CanRevoke { get; private set; }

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
        await LoadActiveTokensAsync(access, ct);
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
    public async Task<IActionResult> OnPostCreateAsync(string? os, Guid site, int days, CancellationToken ct)
    {
        if (os is null || !InstallTokens.OsKeys.Contains(os) || days is < 1 or > InstallTokens.MaxDays) return BadRequest();
        var entity = await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == site, ct);
        if (entity is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.TokensView, entity.CustomerId)) return Forbid();

        var user = User.Identity?.Name ?? "unbekannt";
        var (token, record) = await installTokens.CreateAsync(site, os, days, user, ct);
        var label = $"{entity.Customer?.Name} · {entity.Name}";
        await audit.WriteAsync("install.token", label, $"{OsName(os)}, gültig {days} {(days == 1 ? "Tag" : "Tage")}", ct);

        var serverUrl = PublicServerUrl.Resolve(options, Request).Url;
        var scriptUrl = InstallScriptEndpoint.ScriptUrl(serverUrl, token, os);
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new
        {
            token,
            server = serverUrl,
            expires = record.ExpiresUtc,
            scriptUrl,
            downloadUrl = scriptUrl + "?download=true",
            oneLiner = InstallScripts.OneLiner(os, scriptUrl),
            fileName = InstallScripts.FileName(os),
            startCommand = InstallScripts.StartCommand(os),
            script = InstallScriptEndpoint.Build(record, token, label, serverUrl, catalog, links, certificates),
            insecure = !serverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase),
        });
    }

    public async Task<IActionResult> OnPostRevokeAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.InstallTokens.Include(t => t.Site).ThenInclude(s => s!.Customer).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (entity is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.TokensRenew, entity.Site!.CustomerId)) return Forbid();
        entity.RevokedUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("install.token.revoke", $"{entity.Site.Customer?.Name} · {entity.Site.Name}", OsName(entity.Os), ct);
        return RedirectToPage(null, null, new { site = Request.Query["site"].ToString() is { Length: > 0 } s ? s : null }, "tokens");
    }

    private async Task LoadActiveTokensAsync(EffectiveAccess access, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var allowed = access.CustomerIds(Permissions.TokensView);
        var list = await db.InstallTokens.AsNoTracking()
            .Where(t => t.RevokedUtc == null && t.ExpiresUtc > now)
            .OrderByDescending(t => t.CreatedUtc)
            .Select(t => new { t.Id, t.Site!.CustomerId, Customer = t.Site.Customer!.Name, Site = t.Site.Name, t.Os, t.CreatedUtc, t.ExpiresUtc, t.CreatedBy, t.Enrollments })
            .ToListAsync(ct);
        ActiveTokens = list.Where(t => allowed is null || allowed.Contains(t.CustomerId))
            .Select(t => new ActiveToken(t.Id, $"{t.Customer} · {t.Site}", OsName(t.Os), t.CreatedUtc, t.ExpiresUtc, t.CreatedBy, t.Enrollments)).ToList();
        CanRevoke = access.HasAny(Permissions.TokensRenew);
    }

    private static string OsKey(AgentOs os) => os switch { AgentOs.Windows => "windows", AgentOs.MacOs => "macos", _ => "linux" };
    public static string OsName(string os) => os switch { "windows" => "Windows", "macos" => "macOS", _ => "Linux" };

    public static string FormatSize(long bytes) => $"{bytes / 1024d / 1024:0.0} MB";
}
