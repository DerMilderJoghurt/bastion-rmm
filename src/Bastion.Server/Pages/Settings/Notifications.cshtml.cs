using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Wohin Bastion Nachrichten schickt: Webhook, Telegram und E-Mail (ab 0.89.0).</summary>
[RequirePermission(Permissions.SettingsNotificationsView, global: true, Change = Permissions.SettingsNotifications)]
[HandlerPermission(Permissions.SettingsNotificationsTest, "Test")]
public sealed class NotificationsModel(BastionDbContext db, Notifier notifier, AuditLog audit, Demo.DemoMode demo) : PageModel
{
    public NotifySettings Settings { get; private set; } = new();
    public Notifier Notifier => notifier;
    public bool Demo => demo.Enabled;
    [TempData] public string? Message { get; set; }
    [TempData] public string? Failed { get; set; }
    public string? Error { get; private set; }

    public void OnGet() => Settings = notifier.Settings;

    /// <summary>Leer heißt behalten. Zu einer anderen Adresse geht ein gespeichertes Geheimnis nie von selbst mit.</summary>
    private string Secret(string? typed, string old, bool sameTarget) => typed?.Trim() is { Length: > 0 } fresh ? notifier.Seal(fresh) : sameTarget ? old : "";

    private static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Authority}" : "";

    public async Task<IActionResult> OnPostAsync(bool webhook, string? webhookUrl, string? webhookToken, bool webhookTokenDrop, bool telegram, string? telegramToken, string? telegramChat,
        bool mail, string? mailHost, int? mailPort, bool mailTls, string? mailUser, string? mailPassword, string? mailFrom, string? mailTo, CancellationToken ct)
    {
        var old = notifier.Settings;
        static string Text(string? value, int max) => Validation.Clean(value, max).Trim();
        var (url, host, user) = (Text(webhookUrl, 2000), Text(mailHost, 253), Text(mailUser, 254));
        var (sameHook, sameMail) = (Host(url) == Host(old.WebhookUrl), host.Equals(old.MailHost, StringComparison.OrdinalIgnoreCase));
        var next = new NotifySettings
        {
            Webhook = webhook, WebhookUrl = url, WebhookToken = webhookTokenDrop ? "" : Secret(webhookToken, old.WebhookToken, sameHook),
            Telegram = telegram, TelegramToken = Secret(telegramToken, old.TelegramToken, true), TelegramChat = Text(telegramChat, 100),
            Mail = mail, MailHost = host, MailPort = mailPort ?? 0, MailTls = mailTls, MailUser = user, MailPassword = user.Length == 0 ? "" : Secret(mailPassword, old.MailPassword, sameMail), MailFrom = Text(mailFrom, 254), MailTo = Text(mailTo, 2000),
        };
        Error = next.Error() ?? (mail && user.Length > 0 && next.MailPassword.Length == 0 ? sameMail ? "E-Mail: Bitte das Kennwort eintragen." : "E-Mail: Der Server ist neu, bitte das Kennwort noch einmal eintragen."
            : webhook && !sameHook && old.WebhookToken.Length > 0 && next.WebhookToken.Length == 0 && !webhookTokenDrop ? "Webhook: Die Adresse ist neu, bitte das Token noch einmal eintragen oder entfernen." : null);
        if (Error is not null)
        {
            // Die Geheimnisse bleiben die alten, damit die Seite richtig zeigt, was hinterlegt ist.
            Settings = next with { WebhookToken = old.WebhookToken, TelegramToken = old.TelegramToken, MailPassword = old.MailPassword };
            return Page();
        }
        await notifier.SaveAsync(db, next, ct);
        await audit.WriteAsync("settings.notifications", null, $"{old.Summary} → {next.Summary}", ct);
        Message = next.Any ? "Gespeichert. Schick dir am besten gleich eine Probe." : "Gespeichert. Bastion schickt keine Nachrichten.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTestAsync(string? way, CancellationToken ct)
    {
        var results = await notifier.SendNowAsync(new("test", "Probe", "Diese Nachricht hat jemand in den Einstellungen von Hand ausgelöst."), ct, string.IsNullOrEmpty(way) ? null : way);
        await audit.WriteAsync("settings.notifications.test", null, string.Join(", ", results.Select(r => $"{r.Key}: {r.Value ?? "zugestellt"}")), ct);
        if (results.Count == 0) Failed = string.IsNullOrEmpty(way) ? "Es ist kein Weg eingeschaltet." : "Dieser Weg ist nicht eingeschaltet.";
        else if (results.Where(r => r.Value is not null).Select(r => $"{r.Key}: {r.Value}").ToList() is { Count: > 0 } bad) Failed = string.Join(" ", bad);
        else Message = $"Probe verschickt über {string.Join(", ", results.Keys)}.";
        return RedirectToPage();
    }
}
