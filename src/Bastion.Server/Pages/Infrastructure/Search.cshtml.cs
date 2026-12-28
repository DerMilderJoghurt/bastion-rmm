using Bastion.Server.Infrastructure;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Infrastructure;

/// <summary>Suche über das ganze Inventar (ab 0.71.0).</summary>
public sealed class SearchModel(UserAccess userAccess, InfraSearch search) : PageModel
{
    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        return access.HasAny(Permissions.DevicesViewInventorysearch) && InfraSection.All.Any(s => s.Allowed(access)) ? Page() : Forbid();
    }

    /// <param name="all">Für den Export: mehr Treffer je Bereich.</param>
    public async Task<IActionResult> OnGetFindAsync(string? q, bool all, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesViewInventorysearch) || (all && !access.HasAny(Permissions.DevicesViewExport))) return Forbid();
        return new JsonResult(await search.FindAsync(access, q is { Length: > 200 } ? q[..200] : q ?? "", all ? InfraSearch.PerExport : InfraSearch.PerSection, ct));
    }
}
