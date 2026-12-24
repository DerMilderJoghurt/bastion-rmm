using Bastion.Server.Demo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages;

/// <summary>Erscheint in der Demo statt Fernwartung, Terminal, Dateibrowser, Tunnel und Downloads.</summary>
public sealed class DemoModel(DemoMode demo) : PageModel
{
    public string Feature { get; private set; } = "";
    public bool IsDownload { get; private set; }

    public IActionResult OnGet(string? feature)
    {
        if (!demo.Enabled || DemoGuard.Feature(feature) is not { } name) return NotFound();
        (Feature, IsDownload) = (name, feature == "download");
        return Page();
    }
}
