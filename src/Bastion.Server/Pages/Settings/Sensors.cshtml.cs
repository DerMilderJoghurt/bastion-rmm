using Bastion.Server.Sensors;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Katalog der Sensoren mit ihren Versionen (ab 0.70.4), noch ohne Einträge.</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class SensorsModel : PageModel
{
    public IActionResult OnGetList() => new JsonResult(SensorCatalog.All);
}
