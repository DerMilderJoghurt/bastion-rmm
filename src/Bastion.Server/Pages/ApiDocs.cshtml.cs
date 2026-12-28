using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages;

/// <summary>Swagger mit allen Funktionen der API (ab 0.93.0). Ausprobieren geht mit den eigenen Rechten oder mit einem API-Key.</summary>
public sealed class ApiDocsModel(UserAccess access) : PageModel
{
    public bool CanManage { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => CanManage = (await access.GetAsync(ct)).HasGlobal(Permissions.Any.ApiManage);
}
