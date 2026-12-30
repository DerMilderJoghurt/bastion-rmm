using Bastion.Server.Ai;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages;

/// <summary>KI-Chat (ab 0.113.0). Den Inhalt holt ai-chat.js über /api/ai.</summary>
[RequirePermission(Permissions.AiChat)]
public sealed class AssistantModel(AiStore store, UserAccess users) : PageModel
{
    public AiStore Store => store;
    /// <summary>Darf Antworten als Notiz an ein Gerät hängen.</summary>
    public bool Notes { get; private set; }
    /// <summary>Darf Skripte aus Antworten in die Bibliothek übernehmen.</summary>
    public bool Library { get; private set; }
    /// <summary>Darf Skripte der KI als KI-Befehl speichern.</summary>
    public bool Commands { get; private set; }

    /// <summary>Schmal am Rand neben einer anderen Seite (ai-dock.js), ohne Menü und Kopf.</summary>
    public bool Side { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? side, CancellationToken ct)
    {
        Side = side == "1";
        var access = await users.GetAsync(ct);
        (Notes, Library, Commands) = (access.HasAny(Permissions.DevicesEditNotes), access.HasGlobal(Permissions.LibraryEdit), access.HasAny(Permissions.CommandsManageEdit));
        return Page();
    }
}
