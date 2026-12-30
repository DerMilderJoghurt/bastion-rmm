using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen zu Workflows (ab 0.113.0): Postfach für den Auslöser „E-Mail kommt an“ und Freigaben über Telegram.</summary>
[RequirePermission(Permissions.SettingsWorkflowsView, global: true, Change = Permissions.SettingsWorkflows)]
public sealed class WorkflowsModel(BastionDbContext db, WorkflowInboxStore store, WorkflowMail mail, WorkflowTelegram telegram, Notifications.Notifier notifier, AuditLog audit, Demo.DemoMode demo) : PageModel
{
    public sealed record Linked(Guid User, string Name, string Telegram, DateTimeOffset At);

    public WorkflowInbox Current => store.Current;
    public (DateTimeOffset At, string? Error)? LastMail => mail.Last;
    public string? TelegramProblem => telegram.Problem;
    public bool HasBot => notifier.TelegramToken is not null;
    public bool HasGraph => notifier.Settings.GraphSecret.Length > 0;
    public bool Demo => demo.Enabled;
    public IReadOnlyList<Linked> Links { get; private set; } = [];
    [TempData] public string? Message { get; set; }
    [TempData] public string? Failed { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
        => Links = await db.TelegramLinks.AsNoTracking().Join(db.Users, l => l.UserId, u => u.Id, (l, u) => new { l, u }).OrderBy(x => x.u.Username).Select(x => new Linked(x.u.Id, x.u.Username, x.l.Name, x.l.LinkedUtc)).ToListAsync(ct);

    public sealed record Input(bool Mail, string? Way, string? Host, int Port, string? Security, string? MailUser, string? Password, string? Box, string? Folder, bool Proven, bool Telegram);

    private WorkflowInbox Read(Input i)
    {
        static string Tidy(string? text, int most) => (text ?? "").Replace("\0", "").Trim() is var t && t.Length > most ? t[..most] : t;
        var old = store.Current;
        var next = new WorkflowInbox
        {
            Mail = i.Mail, Way = i.Way == WorkflowInbox.Graph ? WorkflowInbox.Graph : WorkflowInbox.Imap, Host = Tidy(i.Host, 253), Port = i.Port, Security = i.Security == WorkflowInbox.StartTls ? WorkflowInbox.StartTls : WorkflowInbox.Tls,
            User = Tidy(i.MailUser, 254), Box = Tidy(i.Box, 254), Folder = Tidy(i.Folder, 200), Proven = i.Proven, Telegram = i.Telegram,
        };
        // Ein gespeichertes Kennwort geht nie an einen anderen Server.
        return next with { Password = i.Password is { Length: > 0 } fresh ? store.Seal(fresh) : next.Host.Equals(old.Host, StringComparison.OrdinalIgnoreCase) && next.User == old.User ? old.Password : "" };
    }

    public async Task<IActionResult> OnPostAsync(Input input, CancellationToken ct)
    {
        var (old, next) = (store.Current, Read(input));
        if (next.Problem() is { } wrong) { Failed = $"E-Mail: {wrong}"; return RedirectToPage(); }
        if (next.Telegram && !HasBot) { Failed = "Telegram: Trage zuerst unter Einstellungen › Benachrichtigungen das Token deines Bots ein."; return RedirectToPage(); }
        if (next != old)
        {
            await store.SaveAsync(db, next, ct);
            if (!next.Telegram) await db.TelegramAsks.ExecuteDeleteAsync(ct);
            audit.Compare("E-Mail", old.Mail ? "ein" : "aus", next.Mail ? "ein" : "aus").Compare("Telegram", old.Telegram ? "ein" : "aus", next.Telegram ? "ein" : "aus").Compare("Absender muss bestätigt sein", old.Proven ? "ja" : "nein", next.Proven ? "ja" : "nein");
            await audit.WriteAsync("settings.workflows", null, next.Summary, ct);
        }
        Message = "Gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Meldet sich am Postfach an, ohne etwas zu lesen.</summary>
    public async Task<IActionResult> OnPostTestAsync(CancellationToken ct)
    {
        if (!store.Current.Mail) { Failed = "Schalte das Postfach zuerst ein und speichere."; return RedirectToPage(); }
        var (count, error) = await mail.TestAsync(store.Current, ct);
        if (error is null) Message = $"Das Postfach antwortet, im Ordner liegen {count} E-Mails."; else Failed = error;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUnlinkAsync(Guid user, CancellationToken ct)
    {
        if (await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user, ct) is not { } who) return RedirectToPage();
        await db.TelegramAsks.Where(a => a.UserId == user).ExecuteDeleteAsync(ct);
        if (await db.TelegramLinks.Where(l => l.UserId == user).ExecuteDeleteAsync(ct) > 0) await audit.WriteAsync("account.telegram", who, "getrennt", ct);
        Message = "Verknüpfung getrennt.";
        return RedirectToPage();
    }
}
