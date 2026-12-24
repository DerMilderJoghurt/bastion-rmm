using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Shared;

/// <summary>
/// Daten für <c>_Offline.cshtml</c>: Hinweis im eigenen Fenster, wenn das Gerät nicht verbunden ist.
/// „Erneut versuchen“ schickt denselben POST noch einmal.
/// </summary>
public sealed record OfflineView(string Tool, string Hostname, Guid DeviceId, string Action, IReadOnlyList<(string Name, string Value)> Fields, string? Problem = null, bool IsLocked = false)
{
    public static IActionResult Result(PageModel page, string tool, string hostname, Guid id, string action, params (string Name, string? Value)[] fields)
        => page.Partial("_Offline", new OfflineView(tool, hostname, id, action,
            Kept(fields)));

    /// <summary>Das Gerät ist verbunden, aber „<paramref name="tool"/>“ geht aus einem anderen Grund nicht.</summary>
    public static IActionResult Blocked(PageModel page, string tool, string hostname, Guid id, string action, string problem, params (string Name, string? Value)[] fields)
        => page.Partial("_Offline", new OfflineView(tool, hostname, id, action, Kept(fields), problem));

    /// <summary>Durch eine Regel gesperrt, noch einmal versuchen hilft nicht.</summary>
    public static IActionResult Locked(PageModel page, string tool, string hostname, Guid id, string problem)
        => page.Partial("_Offline", new OfflineView(tool, hostname, id, "", [], problem, true));

    private static List<(string, string)> Kept((string Name, string? Value)[] fields)
        => fields.Where(f => !string.IsNullOrEmpty(f.Value)).Select(f => (f.Name, f.Value!)).ToList();
}
