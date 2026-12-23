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
    Bastion.Server.Updates.AgentReleases releases,
    AgentDownloadLinks links,
    CertificateProvider certificates,
    InstallTokens installTokens,
    AuditLog audit) : PageModel
{

    /// <summary>
    /// Die frühere Seite „Agent-Pakete“ gibt es seit 0.29.0 nicht mehr: Den Agent holt man nur noch über den Dialog
    /// „Agent installieren“ unten links. Alte Links landen auf der Geräteliste und öffnen dort den Dialog.
    /// </summary>
    public IActionResult OnGet(Guid? site) => Redirect(site is { } s ? $"/?install={s}" : "/?install=1");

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
        var packages = AgentPackageCatalog.Platforms.Where(p => releases.InstallPackage(p) is not null)
            .Select(p => new { rid = p.Rid, os = OsKey(p.Os), arch = p.Architecture });
        var serverUrl = PublicServerUrl.Resolve(options, Request).Url;
        var uninstall = UninstallScripts.Systems.ToDictionary(o => o, o =>
        {
            var url = UninstallScripts.Url(serverUrl, o);
            return new { url, command = UninstallScripts.OneLiner(o, url, quiet: false), quiet = UninstallScripts.OneLiner(o, url, quiet: true), fileName = UninstallScripts.FileName(o) };
        });
        return new JsonResult(new { customers, packages, maxDays = InstallTokens.MaxDays, uninstall });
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
            script = InstallScriptEndpoint.Build(record, token, label, serverUrl, releases, links, certificates),
            insecure = !serverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase),
        });
    }

    private static string OsKey(AgentOs os) => os switch { AgentOs.Windows => "windows", AgentOs.MacOs => "macos", _ => "linux" };
    public static string OsName(string os) => os switch { "windows" => "Windows", "macos" => "macOS", _ => "Linux" };

}
