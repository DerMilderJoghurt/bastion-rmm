using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Shared;

/// <summary>
/// Daten für <c>_Offline.cshtml</c>: Hinweis im eigenen Fenster, wenn das Gerät nicht verbunden ist.
/// „Erneut versuchen“ schickt denselben POST noch einmal.
/// </summary>
public sealed record OfflineView(string Tool, string Hostname, Guid DeviceId, string Action, IReadOnlyList<(string Name, string Value)> Fields)
{
    public static IActionResult Result(PageModel page, string tool, string hostname, Guid id, string action, params (string Name, string? Value)[] fields)
        => page.Partial("_Offline", new OfflineView(tool, hostname, id, action,
            fields.Where(f => !string.IsNullOrEmpty(f.Value)).Select(f => (f.Name, f.Value!)).ToList()));
}
