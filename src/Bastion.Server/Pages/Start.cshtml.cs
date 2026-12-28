using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages;

/// <summary>Startseite (ab 0.90.0): das Cockpit. Bis dahin lag hier die Geräteliste, Lesezeichen mit Filtern führen deshalb dorthin.</summary>
public sealed class StartModel(UserAccess userAccess) : PageModel
{
    public async Task<IActionResult> OnGetAsync(CancellationToken ct) => LocalRedirect(Target(await userAccess.GetAsync(ct), Request.QueryString.Value));

    /// <summary>Wer keine Geräte sehen darf, landet auf der ersten Seite, die für ihn da ist.</summary>
    internal static string Target(EffectiveAccess access, string? query = null)
        => access.HasAny(Permissions.DevicesView) ? query is { Length: > 1 } ? "/devices" + query : "/cockpit"
            : access.HasAny(Permissions.CustomersView) ? "/customers"
            : access.HasGlobal(Permissions.UsersView) ? "/settings/users"
            : access.HasGlobal(Permissions.AuditView) ? "/audit" : "/account";
}
