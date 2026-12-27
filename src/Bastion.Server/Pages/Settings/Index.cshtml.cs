using Bastion.Server.Search;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Übersicht der Einstellungen (ab 0.97.0). Zeigt jedem nur die Seiten, die er öffnen darf. Die eigenen Felder, die bis 0.96.1 hier standen, liegen unter /settings/fields.</summary>
public sealed class IndexModel(UserAccess users, SettingsHints hints) : PageModel
{
    public EffectiveAccess Access { get; private set; } = EffectiveAccess.None;
    public IReadOnlyList<SettingsGroup> Groups { get; private set; } = [];
    public IReadOnlyList<SettingsHint> Hints { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        Access = await users.GetAsync(ct);
        Groups = SettingsMenu.For(Access);
        if (Groups.Count == 0) return Forbid();
        Hints = await hints.LoadAsync(Access, ct);
        return Page();
    }
}
