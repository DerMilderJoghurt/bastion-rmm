using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Sensors;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Settings;

/// <summary>Wohin Bastion Nachrichten schickt (ab 0.89.0), nach welchen Regeln und was daraus wurde (ab 0.112.0, siehe Notifications.Rules.cs).</summary>
[RequirePermission(Permissions.SettingsNotificationsView, global: true, Change = Permissions.SettingsNotifications)]
[HandlerPermission(Permissions.SettingsNotificationsTest, "Test", "TestRule")]
[HandlerPermission(Permissions.SettingsNotificationsRules, "Save", "Switch", "Move")]
[HandlerPermission(Permissions.SettingsNotificationsRulesDelete, "Delete")]
[HandlerPermission(Permissions.SettingsNotificationsLog, "Log", "Text")]
[HandlerPermission(Permissions.SettingsNotificationsRetry, "Retry", "Drop")]
public sealed partial class NotificationsModel(BastionDbContext db, Notifier notifier, AuditLog audit, UserAccess users, SensorCatalog sensors, Library.ScriptIndex scripts, IOptions<BastionOptions> options, TimeProvider time, Demo.DemoMode demo) : PageModel
{
    public NotifySettings Settings { get; private set; } = new();
    public NotifyTiming Timing { get; private set; } = new();
    public Notifier Notifier => notifier;
    public bool Demo => demo.Enabled;
    [TempData] public string? Message { get; set; }
    [TempData] public string? Failed { get; set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => (Settings, Timing) = (notifier.Settings, await NotifyTiming.LoadAsync(db, ct));

    /// <summary>Leer heißt behalten. Zu einer anderen Adresse geht ein gespeichertes Geheimnis nie von selbst mit.</summary>
    private string Secret(string? typed, string old, bool sameTarget) => typed?.Trim() is { Length: > 0 } fresh ? notifier.Seal(fresh) : sameTarget ? old : "";

    public async Task<IActionResult> OnPostAsync(bool webhook, string? webhookUrl, string? webhookToken, bool webhookTokenDrop, bool telegram, string? telegramToken, string? telegramChat,
        bool mail, string? mailHost, int? mailPort, bool mailTls, string? mailUser, string? mailPassword, string? mailFrom, string? mailTo,
        bool graph, string? graphTenant, string? graphApp, string? graphSecret, DateOnly? graphUntil, string? graphFrom, string? graphTo, bool apprise, string? appriseUrl, string? appriseKey, string? appriseTags, string? appriseUser, string? apprisePassword, string? fallback, string? fallbackTo, CancellationToken ct)
    {
        var old = notifier.Settings;
        static string Text(string? value, int max) => Validation.Clean(value, max).Trim();
        var (url, host, user) = (Text(webhookUrl, 2000), Text(mailHost, 253), Text(mailUser, 254));
        var (sameHook, sameMail) = (NotifyChannels.HostOf(url) == NotifyChannels.HostOf(old.WebhookUrl), host.Equals(old.MailHost, StringComparison.OrdinalIgnoreCase));
        var (tenant, app, server, login) = (Text(graphTenant, 253), Text(graphApp, 60), Text(appriseUrl, 2000).TrimEnd('/'), Text(appriseUser, 254));
        var (sameApp, sameServer) = (tenant.Equals(old.GraphTenant, StringComparison.OrdinalIgnoreCase) && app.Equals(old.GraphApp, StringComparison.OrdinalIgnoreCase), NotifyChannels.HostOf(server) == NotifyChannels.HostOf(old.AppriseUrl));
        var next = new NotifySettings
        {
            Webhook = webhook, WebhookUrl = url, WebhookToken = webhookTokenDrop ? "" : Secret(webhookToken, old.WebhookToken, sameHook),
            Telegram = telegram, TelegramToken = Secret(telegramToken, old.TelegramToken, true), TelegramChat = Text(telegramChat, 100),
            Mail = mail, MailHost = host, MailPort = mailPort ?? 0, MailTls = mailTls, MailUser = user, MailPassword = user.Length == 0 ? "" : Secret(mailPassword, old.MailPassword, sameMail), MailFrom = Text(mailFrom, 254), MailTo = Text(mailTo, 2000),
            Graph = graph, GraphTenant = tenant, GraphApp = app, GraphSecret = Secret(graphSecret, old.GraphSecret, sameApp), GraphUntil = graphUntil, GraphFrom = Text(graphFrom, 254), GraphTo = Text(graphTo, 2000),
            Apprise = apprise, AppriseUrl = server, AppriseKey = Text(appriseKey, 128), AppriseTags = Text(appriseTags, 500), AppriseUser = login, ApprisePassword = login.Length == 0 ? "" : Secret(apprisePassword, old.ApprisePassword, sameServer),
            Fallback = Text(fallback, 20), FallbackTo = Text(fallbackTo, 2000),
        };
        Error = (graph && !sameApp && old.GraphSecret.Length > 0 && next.GraphSecret.Length == 0 ? "Microsoft 365: Verzeichnis oder Anwendung sind neu, bitte den geheimen Clientschlüssel noch einmal eintragen." : null) ?? next.Error() ?? (mail && user.Length > 0 && next.MailPassword.Length == 0 ? sameMail ? "E-Mail: Bitte das Kennwort eintragen." : "E-Mail: Der Server ist neu, bitte das Kennwort noch einmal eintragen."
            : webhook && !sameHook && old.WebhookToken.Length > 0 && next.WebhookToken.Length == 0 && !webhookTokenDrop ? "Webhook: Die Adresse ist neu, bitte das Token noch einmal eintragen oder entfernen."
            : apprise && login.Length > 0 && next.ApprisePassword.Length == 0 ? sameServer ? "Apprise: Bitte das Kennwort eintragen." : "Apprise: Der Server ist neu, bitte das Kennwort noch einmal eintragen." : null);
        if (Error is not null)
        {
            // Die Geheimnisse bleiben die alten, damit die Seite richtig zeigt, was hinterlegt ist.
            Settings = next with { WebhookToken = old.WebhookToken, TelegramToken = old.TelegramToken, MailPassword = old.MailPassword, GraphSecret = old.GraphSecret, ApprisePassword = old.ApprisePassword };
            Timing = await NotifyTiming.LoadAsync(db, ct);
            return Page();
        }
        await notifier.SaveAsync(db, next, ct);
        await audit.WriteAsync("settings.notifications", null, $"{old.Summary} → {next.Summary}", ct);
        Message = next.Any ? "Gespeichert. Schick dir am besten gleich eine Probe." : "Gespeichert. Bastion schickt keine Nachrichten.";
        return Redirect("/settings/notifications?tab=kanaele");
    }

    public async Task<IActionResult> OnPostTestAsync(string? way, CancellationToken ct)
    {
        var results = await notifier.SendNowAsync(new("test", "Probe", "Diese Nachricht hat jemand in den Einstellungen von Hand ausgelöst."), ct, string.IsNullOrEmpty(way) ? null : way);
        await audit.WriteAsync("settings.notifications.test", null, string.Join(", ", results.Select(r => $"{r.Key}: {r.Value ?? "zugestellt"}")), ct);
        if (results.Count == 0) Failed = string.IsNullOrEmpty(way) ? "Es ist kein Weg eingeschaltet." : "Dieser Weg ist nicht eingeschaltet.";
        else if (results.Where(r => r.Value is not null).Select(r => $"{r.Key}: {r.Value}").ToList() is { Count: > 0 } bad) Failed = string.Join(" ", bad);
        else Message = $"Probe verschickt über {string.Join(", ", results.Keys)}.";
        return Redirect("/settings/notifications?tab=kanaele");
    }
}
