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
[HandlerPermission(Permissions.SettingsNotificationsTest, "Test", "TestRule", "Probe")]
[HandlerPermission(Permissions.SettingsNotificationsRules, "Save", "Switch", "Move")]
[HandlerPermission(Permissions.SettingsNotificationsRulesDelete, "Delete")]
[HandlerPermission(Permissions.SettingsNotificationsLog, "Log", "Text")]
[HandlerPermission(Permissions.SettingsNotificationsRetry, "Retry", "Drop")]
public sealed partial class NotificationsModel(BastionDbContext db, Notifier notifier, AuditLog audit, UserAccess users, SensorCatalog sensors, Library.ScriptIndex scripts, IOptions<BastionOptions> options, TimeProvider time, Demo.DemoMode demo, GraphConnect connect) : PageModel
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
        bool mail, string? mailHost, int? mailPort, bool mailTls, string? mailUser, string? mailPassword, string? mailFrom, string? mailName, string? mailTo,
        bool graph, string? graphTenant, string? graphApp, string? graphSecret, DateOnly? graphUntil, string? graphFrom, string? graphName, string? graphTo, string? textSubject, string? textBody, string? endSubject, string? endBody, bool apprise, string? appriseUrl, string? appriseKey, string? appriseTags, string? appriseUser, string? apprisePassword, string? fallback, string? fallbackTo, CancellationToken ct)
    {
        var old = notifier.Settings;
        static string Text(string? value, int max) => Validation.Clean(value, max).Trim();
        // Anführungszeichen und spitze Klammern trennen im Absender Name und Adresse.
        static string Name(string? value) => new([.. Text(value, 100).ReplaceLineEndings(" ").Where(c => !char.IsControl(c) && c is not ('"' or '<' or '>'))]);
        // Wer den Standardtext stehen lässt, bekommt ihn auch in Zukunft so, wie Bastion ihn mitbringt.
        static string Own(string? value, string standard, int max) => (value ?? "").ReplaceLineEndings("\n").Trim() is { Length: > 0 } text && text != standard && text != NotifyText.Say(standard) ? Text(text, max) : "";
        var (url, host, user) = (Text(webhookUrl, 2000), Text(mailHost, 253), Text(mailUser, 254));
        var (sameHook, sameMail) = (NotifyChannels.HostOf(url) == NotifyChannels.HostOf(old.WebhookUrl), host.Equals(old.MailHost, StringComparison.OrdinalIgnoreCase));
        var (tenant, app, server, login) = (Text(graphTenant, 253), Text(graphApp, 60), Text(appriseUrl, 2000).TrimEnd('/'), Text(appriseUser, 254));
        var (sameApp, sameServer) = (tenant.Equals(old.GraphTenant, StringComparison.OrdinalIgnoreCase) && app.Equals(old.GraphApp, StringComparison.OrdinalIgnoreCase), NotifyChannels.HostOf(server) == NotifyChannels.HostOf(old.AppriseUrl));
        var next = new NotifySettings
        {
            Webhook = webhook, WebhookUrl = url, WebhookToken = webhookTokenDrop ? "" : Secret(webhookToken, old.WebhookToken, sameHook),
            Telegram = telegram, TelegramToken = Secret(telegramToken, old.TelegramToken, true), TelegramChat = Text(telegramChat, 100),
            Mail = mail, MailHost = host, MailPort = mailPort ?? 0, MailTls = mailTls, MailUser = user, MailPassword = user.Length == 0 ? "" : Secret(mailPassword, old.MailPassword, sameMail), MailFrom = Text(mailFrom, 254), MailName = Name(mailName), MailTo = Text(mailTo, 2000),
            Graph = graph, GraphTenant = tenant, GraphApp = app, GraphSecret = Secret(graphSecret, old.GraphSecret, sameApp), GraphUntil = graphUntil, GraphObject = sameApp ? old.GraphObject : "", GraphFrom = Text(graphFrom, 254), GraphName = Name(graphName), GraphTo = Text(graphTo, 2000),
            Apprise = apprise, AppriseUrl = server, AppriseKey = Text(appriseKey, 128), AppriseTags = Text(appriseTags, 500), AppriseUser = login, ApprisePassword = login.Length == 0 ? "" : Secret(apprisePassword, old.ApprisePassword, sameServer),
            TextSubject = Own(textSubject, NotifyText.MailSubject, 250), TextBody = Own(textBody, NotifyText.MailBody, 4000), EndSubject = Own(endSubject, NotifyText.MailSubject, 250), EndBody = Own(endBody, NotifyText.EndBody, 4000),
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

    /// <summary>Testmail, bei einem Fehler mit den Schritten, die gingen, und dem, an dem es lag.</summary>
    public async Task<IActionResult> OnPostProbeAsync(string? way, CancellationToken ct)
    {
        if (way is not (NotifyChannels.Mail or NotifyChannels.Graph)) return Answer(false, "Diesen Kanal gibt es nicht.");
        var (error, steps) = await notifier.ProbeAsync(way, ct);
        await audit.WriteAsync("settings.notifications.test", null, $"{NotifyChannels.NameOf(way)}: {error ?? "zugestellt"}", ct);
        var s = notifier.Settings;
        return new JsonResult(new { ok = error is null, message = Texts.Say(steps.Find(x => x.Ok == false) is { } bad ? $"Es hakt bei „{Texts.Say(bad.Name)}“." : error ?? "Die Testmail ist unterwegs. Sieh auch im Spam-Ordner nach."), to = Say(way == NotifyChannels.Mail ? s.MailTo : s.GraphTo), steps = steps.Select(x => new { name = Texts.Say(x.Name), x.Ok, text = Texts.Say(x.Text) }) });
    }

    // ---- Microsoft 365 per Anmeldung ----

    private async Task<IActionResult> LinkAsync(Func<Guid, Task<IActionResult>> run)
    {
        if (demo.Enabled) return Answer(false, Bastion.Server.Demo.DemoMode.Refused);
        if (users.UserId is not { } user) return Forbid();
        try { return await run(user); }
        catch (Bastion.Server.Microsoft365.MicrosoftSetupException e) { return Answer(false, e.Message); }
    }

    /// <param name="read">Auch E-Mails lesen, für den Auslöser in Workflows.</param>
    public Task<IActionResult> OnPostConnectAsync(bool read, CancellationToken ct) => LinkAsync(async user =>
    {
        var (code, address, until) = await connect.StartAsync(user, read, ct);
        return new JsonResult(new { ok = true, code = Say(code), address, until = until.ToUnixTimeMilliseconds() });
    });

    public Task<IActionResult> OnPostConnectedAsync(CancellationToken ct) => LinkAsync(async user =>
    {
        if (await connect.PollAsync(user, db, ct) is not { } account) return new JsonResult(new { ok = true, waiting = true });
        await audit.WriteAsync("settings.notifications", null, $"Microsoft 365 verbunden, angemeldet war {account}", CancellationToken.None);
        var s = notifier.Settings;
        return new JsonResult(new { ok = true, waiting = false, account = Say(account), from = Say(s.GraphFrom), name = Say(s.GraphName), to = Say(s.GraphTo) });
    });

    public Task<IActionResult> OnPostConnectStopAsync() => LinkAsync(user => { connect.Stop(user); return Task.FromResult<IActionResult>(Answer(true, "")); });

    /// <summary>Letzter Schritt nach dem Verbinden: Absender und Empfänger, dann ist der Kanal an.</summary>
    public async Task<IActionResult> OnPostConnectSaveAsync(string? from, string? name, string? to, CancellationToken ct)
    {
        var old = notifier.Settings;
        static string Text(string? value, int max) => Validation.Clean(value, max).Trim();
        var next = old with { Graph = true, GraphFrom = Text(from, 254), GraphName = new([.. Text(name, 100).Where(c => c is not ('"' or '<' or '>'))]), GraphTo = Text(to, 2000) };
        if (next.Error() is { } error) return Answer(false, error);
        await notifier.SaveAsync(db, next, ct);
        await audit.WriteAsync("settings.notifications", null, $"{old.Summary} → {next.Summary}", ct);
        return Answer(true, "Gespeichert.");
    }
}
