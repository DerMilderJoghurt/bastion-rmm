using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Notifications;

/// <summary>Wohin Bastion Nachrichten an die Techniker schickt (ab 0.89.0). Kennwörter und Tokens stehen nur verschlüsselt darin.</summary>
public sealed record NotifySettings
{
    public bool Webhook { get; init; }
    public string WebhookUrl { get; init; } = "";
    /// <summary>Geht als „Authorization: Bearer …“ mit.</summary>
    public string WebhookToken { get; init; } = "";

    public bool Telegram { get; init; }
    public string TelegramToken { get; init; } = "";
    public string TelegramChat { get; init; } = "";

    public bool Mail { get; init; }
    public string MailHost { get; init; } = "";
    public int MailPort { get; init; } = 587;
    /// <summary>Verbindung mit STARTTLS verschlüsseln.</summary>
    public bool MailTls { get; init; } = true;
    public string MailUser { get; init; } = "";
    public string MailPassword { get; init; } = "";
    public string MailFrom { get; init; } = "";
    /// <summary>Empfänger, mit Komma getrennt.</summary>
    public string MailTo { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore] public bool Any => Webhook || Telegram || Mail;

    public string? Error()
    {
        if (Webhook && !(Uri.TryCreate(WebhookUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")) return "Webhook: Bitte eine Adresse mit https:// oder http:// eintragen.";
        if (Telegram && (TelegramToken.Length == 0 || TelegramChat.Length == 0)) return "Telegram: Bitte Bot-Token und Chat-ID eintragen.";
        if (!Mail) return null;
        if (MailHost.Length == 0 || Uri.CheckHostName(MailHost) == UriHostNameType.Unknown || MailPort is < 1 or > 65535) return "E-Mail: Bitte Server und Port prüfen.";
        if (!MailAddress.TryCreate(MailFrom, out _)) return "E-Mail: Bitte einen gültigen Absender eintragen.";
        return Receivers.Count == 0 || Receivers.Any(r => !MailAddress.TryCreate(r, out _)) ? "E-Mail: Bitte gültige Empfänger eintragen, mehrere mit Komma getrennt." : null;
    }

    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> Receivers => MailTo.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>Für den Activity Feed, ohne Adressen und Geheimnisse.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Summary => !Any ? "aus" : string.Join(", ", new[] { Webhook ? "Webhook" : null, Telegram ? "Telegram" : null, Mail ? "E-Mail" : null }.OfType<string>());
}

/// <param name="Event">Kennung für die Auswertung im Webhook, etwa „login.failed“.</param>
public sealed record Notification(string Event, string Title, string Message);

/// <summary>Schickt Nachrichten im Hintergrund, damit keine Anmeldung auf einen Mailserver wartet.</summary>
public sealed class Notifier(IHttpClientFactory http, IDataProtectionProvider protection, LanguageStore languages, DemoMode demo, Branding.BrandSettings brand, TimeProvider time, ILogger<Notifier> logger) : BackgroundService
{
    public const string HttpClientName = "notify";
    private const string Key = "notifications";
    private readonly Channel<Notification> _queue = Channel.CreateBounded<Notification>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
    private volatile NotifySettings _settings = new();
    private IDataProtector Protector => protection.CreateProtector("Bastion.Notifications.v1");

    public NotifySettings Settings => _settings;
    /// <summary>Letztes Ergebnis je Weg; Text = Fehler, null = zugestellt.</summary>
    public IReadOnlyDictionary<string, (DateTimeOffset At, string? Error)> Last => _last;
    private volatile Dictionary<string, (DateTimeOffset, string?)> _last = [];

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(15);
        client.MaxResponseContentBufferSize = 64 * 1024;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Bastion-Server");
    }

    public string Seal(string secret) => secret.Length == 0 ? "" : Protector.Protect(secret);
    private string Open(string stored)
    {
        if (stored.Length == 0) return "";
        try { return Protector.Unprotect(stored); }
        catch (CryptographicException) { throw new InvalidOperationException("Das gespeicherte Kennwort ist nicht mehr lesbar, bitte neu eingeben."); }
    }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } json) _settings = JsonSerializer.Deserialize<NotifySettings>(json) ?? new(); }
        catch (JsonException) { }
    }

    public async Task SaveAsync(BastionDbContext db, NotifySettings settings, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = JsonSerializer.Serialize(settings);
        await db.SaveChangesAsync(ct);
        (_settings, _last) = (settings, []);
    }

    /// <summary>Reiht eine Nachricht ein. Ohne eingerichteten Weg geschieht nichts.</summary>
    public void Send(Notification message) { if (_settings.Any && !demo.Enabled) _queue.Writer.TryWrite(message); }

    /// <summary>Schickt sofort und sagt je Weg, was dabei herauskam.</summary>
    /// <param name="only">Nur dieser Weg (webhook, telegram oder mail, ab 0.97.2), sonst alle eingeschalteten.</param>
    public async Task<IReadOnlyDictionary<string, string?>> SendNowAsync(Notification message, CancellationToken ct, string? only = null)
    {
        var settings = _settings;
        // Nachrichten gehen an alle Techniker, deshalb in der Vorgabe für die Oberfläche und nicht in der Sprache dessen, der sie auslöst.
        var language = languages.Find(languages.Default) ?? Language.German;
        var before = Texts.Current;
        try { Texts.Current = new(language, DateStyle.For(languages.DefaultDates.Length > 0 ? languages.DefaultDates : null, language)); message = message with { Title = $"{brand.Name}: {Texts.Say(message.Title)}", Message = string.Join('\n', message.Message.Split('\n').Select(Texts.Say)) }; }
        finally { Texts.Current = before; }
        Dictionary<string, string?> results = [];
        if (settings.Webhook && only is null or "webhook") results["Webhook"] = await TryAsync(() => WebhookAsync(settings, message, ct), ct);
        if (settings.Telegram && only is null or "telegram") results["Telegram"] = await TryAsync(() => TelegramAsync(settings, message, ct), ct);
        if (settings.Mail && only is null or "mail") results["E-Mail"] = await TryAsync(() => MailAsync(settings, message, ct), ct);
        if (settings == _settings) _last = _last.Where(l => !results.ContainsKey(l.Key)).Concat(results.Select(r => KeyValuePair.Create(r.Key, (time.GetUtcNow(), r.Value)))).ToDictionary();
        return results;
    }

    private async Task<string?> TryAsync(Func<Task> send, CancellationToken ct)
    {
        try { await send(); return null; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        // Die Adresse eines Telegram-Aufrufs enthält das Token, deshalb nie die Meldung der Bibliothek zeigen.
        catch (Exception ex)
        {
            return ex switch
            {
                InvalidOperationException { InnerException: null } own => own.Message,
                HttpRequestException { StatusCode: { } code } => $"Die Gegenstelle antwortet mit Fehler {(int)code}.",
                SmtpException { StatusCode: not SmtpStatusCode.GeneralFailure } mail => $"Der Mailserver lehnt ab ({(int)mail.StatusCode}).",
                SmtpException { InnerException: System.Security.Authentication.AuthenticationException } or HttpRequestException { InnerException: System.Security.Authentication.AuthenticationException } => "Das Zertifikat der Gegenstelle ist nicht gültig.",
                _ => "Die Gegenstelle ist nicht erreichbar.",
            };
        }
    }

    private async Task WebhookAsync(NotifySettings s, Notification m, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, s.WebhookUrl)
        {
            // „text“ und „content“ verstehen Slack, Mattermost und Discord, alles andere ist für die eigene Auswertung.
            Content = JsonContent.Create(new { @event = m.Event, title = m.Title, message = m.Message, text = $"{m.Title}\n{m.Message}", content = $"{m.Title}\n{m.Message}", time = time.GetUtcNow() }),
        };
        if (s.WebhookToken.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Open(s.WebhookToken));
        using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }

    private async Task TelegramAsync(NotifySettings s, Notification m, CancellationToken ct)
    {
        using var response = await http.CreateClient(HttpClientName).PostAsJsonAsync($"https://api.telegram.org/bot{Uri.EscapeDataString(Open(s.TelegramToken)).Replace("%3A", ":")}/sendMessage", new { chat_id = s.TelegramChat, text = $"{m.Title}\n{m.Message}" }, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound) throw new InvalidOperationException("Telegram kennt dieses Bot-Token nicht.");
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden) throw new InvalidOperationException("Telegram kann an diese Chat-ID nicht senden. Schreib dem Bot zuerst selbst eine Nachricht oder nimm ihn in die Gruppe auf.");
        response.EnsureSuccessStatusCode();
    }

    private async Task MailAsync(NotifySettings s, Notification m, CancellationToken ct)
    {
        using var client = new SmtpClient(s.MailHost, s.MailPort) { EnableSsl = s.MailTls, Timeout = 20_000 };
        if (s.MailUser.Length > 0) client.Credentials = new NetworkCredential(s.MailUser, Open(s.MailPassword));
        using var mail = new MailMessage { From = new MailAddress(s.MailFrom), Subject = m.Title.ReplaceLineEndings(" "), Body = m.Message };
        foreach (var to in s.Receivers) mail.To.Add(to);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        await client.SendMailAsync(mail, limit.Token);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            foreach (var (way, error) in await SendNowAsync(message, stoppingToken))
                if (error is not null) logger.LogWarning("Nachricht über {Way} nicht zugestellt: {Error}", way, error);
        }
    }
}
