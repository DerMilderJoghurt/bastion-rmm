using Bastion.Server.Community;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Page_ = Bastion.Server.Pages.Community.IndexModel;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen, Community (ab 0.111.0): das GitHub-Konto dieses Bastion, eigene Konten der Benutzer, Abstand des Abgleichs und eigene Sammlungen.</summary>
[RequirePermission(Permissions.SettingsCommunityView, global: true, Change = Permissions.SettingsCommunity)]
public sealed class CommunityModel(BastionDbContext db, CommunityService community, CommunitySettings settings, GitHubAccounts accounts, UserAccess userAccess, AuditLog audit) : PageModel
{
    [TempData] public string? Message { get; set; }
    public CommunitySettings Rules => settings;
    public bool Possible => accounts.Possible;
    public string Repository => community.Repository;
    public GitHubAccountEntity? Account { get; private set; }
    public int Own { get; private set; }
    public IReadOnlyList<(CommunitySourceEntity Source, int Count)> Sources { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        Account = await db.GitHubAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == null, ct);
        Own = await db.GitHubAccounts.CountAsync(a => a.UserId != null, ct);
        Sources = [.. (await db.CommunitySources.AsNoTracking().Where(s => !s.Main).OrderBy(s => s.Name).ToListAsync(ct)).Select(s => (s, CommunityLists.Items(s.EntriesJson).Count))];
    }

    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    private static async Task<IActionResult> TryAsync(Func<Task<IActionResult>> run)
    {
        try { return await run(); }
        catch (ShareException e) { return Answer(false, e.Message); }
    }

    /// <param name="minutes">Abstand in Minuten, mindestens 5, 0 = nur von Hand.</param>
    /// <param name="own">Benutzer dürfen ihr eigenes GitHub-Konto verbinden.</param>
    public async Task<IActionResult> OnPostAsync(int minutes, bool own, CancellationToken ct)
    {
        await settings.SaveAsync(db, minutes, own, ct);
        await audit.WriteAsync("settings.general", null, $"Community: Liste {(settings.Minutes == 0 ? "nur von Hand holen" : settings.Minutes % 60 == 0 ? $"alle {settings.Minutes / 60} Stunden holen" : $"alle {settings.Minutes} Minuten holen")}, eigene GitHub-Konten {(own ? "erlaubt" : "aus")}", ct);
        Message = "Gespeichert.";
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostConnectAsync(CancellationToken ct) => TryAsync(async () => Page_.Started(await accounts.StartAsync(userAccess.UserId!.Value, false, ct)));
    public Task<IActionResult> OnPostPollAsync(CancellationToken ct) => TryAsync(async () => Page_.Polled(await accounts.PollAsync(userAccess.UserId!.Value, false, ct)));
    public Task<IActionResult> OnPostDisconnectAsync(CancellationToken ct) => TryAsync(async () => await accounts.DisconnectAsync(null, ct) ? Answer(true, "GitHub-Konto getrennt. Die Zugangsdaten sind hier gelöscht.") : Answer(false, "Es ist kein Konto verbunden."));

    /// <param name="token">Lese-Token für ein privates Repository. Er wird verschlüsselt gespeichert und nie wieder angezeigt.</param>
    public Task<IActionResult> OnPostSourceAsync(Guid? id, string? name, string? address, string? branch, string? token, bool removeToken, CancellationToken ct) => TryAsync(async () =>
    {
        var row = await community.SaveSourceAsync(id, name, address, branch, token, removeToken, ct);
        try { await community.RefreshAsync(row.Id, ct); }
        catch (ShareException e) { return Answer(true, $"Gespeichert, aber noch nicht gelesen: {Texts.Say(e.Message)}", new { row.Id }); }
        return Answer(true, "Sammlung gespeichert und gelesen.", new { row.Id });
    });

    public Task<IActionResult> OnPostDeleteSourceAsync(Guid id, CancellationToken ct) => TryAsync(async () =>
    {
        await community.RemoveSourceAsync(id, ct);
        return Answer(true, "Sammlung entfernt. Was daraus übernommen ist, bleibt.");
    });
}
