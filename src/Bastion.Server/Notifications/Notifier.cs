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
    /// <summary>Name, der neben der Adresse steht (ab 0.113.0). Leer = nur die Adresse.</summary>
    public string MailName { get; init; } = "";
    /// <summary>Empfänger, mit Komma getrennt.</summary>
    public string MailTo { get; init; } = "";

    /// <summary>Microsoft 365 über Microsoft Graph (ab 0.112.0): Anmeldung als Anwendung, ohne Kennwort eines Postfachs.</summary>
    public bool Graph { get; init; }
    public string GraphTenant { get; init; } = "";
    public string GraphApp { get; init; } = "";
    public string GraphSecret { get; init; } = "";
    /// <summary>Bis dahin gilt der Clientschlüssel, leer = unbekannt. Microsoft sagt es der Anwendung nicht.</summary>
    public DateOnly? GraphUntil { get; init; }
    /// <summary>Objekt-ID der Unternehmensanwendung, wenn Bastion sie selbst angelegt hat (ab 0.113.0, siehe <see cref="GraphConnect"/>).</summary>
    public string GraphObject { get; init; } = "";
    public string GraphFrom { get; init; } = "";
    public string GraphName { get; init; } = "";
    public string GraphTo { get; init; } = "";

    /// <summary>Eigener Apprise-Server (ab 0.112.0).</summary>
    public bool Apprise { get; init; }
    public string AppriseUrl { get; init; } = "";
    public string AppriseKey { get; init; } = "";
    public string AppriseTags { get; init; } = "";
    public string AppriseUser { get; init; } = "";
    public string ApprisePassword { get; init; } = "";

    /// <summary>Eigener Wortlaut der E-Mails (ab 0.113.0), leer = Standardtext. Ein Text in der Regel geht vor.</summary>
    public string TextSubject { get; init; } = "";
    public string TextBody { get; init; } = "";
    public string EndSubject { get; init; } = "";
    public string EndBody { get; init; } = "";

    /// <summary>Kanal, der einspringt, wenn eine Nachricht zweimal nicht ankam. Leer = keiner.</summary>
    public string Fallback { get; init; } = "";
    public string FallbackTo { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore] public bool Any => Webhook || Telegram || Mail || Graph || Apprise;

    public bool On(string channel) => channel switch { NotifyChannels.Mail => Mail, NotifyChannels.Graph => Graph, NotifyChannels.Telegram => Telegram, NotifyChannels.Apprise => Apprise, NotifyChannels.Webhook => Webhook, _ => false };

    public string? Error()
    {
        if (Webhook && !(Uri.TryCreate(WebhookUrl, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")) return "Webhook: Bitte eine Adresse mit https:// oder http:// eintragen.";
        if (Telegram && (TelegramToken.Length == 0 || TelegramChat.Length == 0)) return "Telegram: Bitte Bot-Token und Chat-ID eintragen.";
        if (Graph && (!Guid.TryParse(GraphTenant, out _) && !(GraphTenant.Contains('.') && Uri.CheckHostName(GraphTenant) == UriHostNameType.Dns) || !Guid.TryParse(GraphApp, out _))) return "Microsoft 365: Bitte Verzeichnis-ID und Anwendungs-ID aus Entra ID eintragen.";
        if (Graph && GraphSecret.Length == 0) return "Microsoft 365: Bitte den geheimen Clientschlüssel eintragen.";
        if (Graph && !MailAddress.TryCreate(GraphFrom, out _)) return "Microsoft 365: Bitte ein gültiges Absender-Postfach eintragen.";
        if (Graph && NotifyChannels.Problem(NotifyChannels.Graph, GraphTo, true) is { } graph) return $"Microsoft 365: {graph}";
        if (Apprise && !(Uri.TryCreate(AppriseUrl, UriKind.Absolute, out var server) && server.Scheme is "http" or "https")) return "Apprise: Bitte eine Adresse mit https:// oder http:// eintragen.";
        if (Apprise && (AppriseKey.Length == 0 || !AppriseKey.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return "Apprise: Bitte den Schlüssel der Konfiguration eintragen, nur Buchstaben, Ziffern, Bindestrich und Unterstrich.";
        if (Fallback.Length > 0 && !On(Fallback)) return "Der Ersatzkanal ist selbst nicht eingeschaltet.";
        if (Fallback.Length > 0 && NotifyChannels.Problem(Fallback, FallbackTo, false) is { } spare) return $"Ersatzkanal: {spare}";
        if (!Mail) return null;
        if (MailHost.Length == 0 || Uri.CheckHostName(MailHost) == UriHostNameType.Unknown || MailPort is < 1 or > 65535) return "E-Mail: Bitte Server und Port prüfen.";
        if (!MailAddress.TryCreate(MailFrom, out _)) return "E-Mail: Bitte einen gültigen Absender eintragen.";
        return Receivers.Count == 0 || Receivers.Any(r => !MailAddress.TryCreate(r, out _)) ? "E-Mail: Bitte gültige Empfänger eintragen, mehrere mit Komma getrennt." : null;
    }

    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> Receivers => MailTo.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>Für den Activity Feed, ohne Adressen und Geheimnisse.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Summary => !Any ? "aus" : string.Join(", ", new[] { Webhook ? "Webhook" : null, Telegram ? "Telegram" : null, Mail ? "E-Mail" : null, Graph ? "Microsoft 365" : null, Apprise ? "Apprise" : null }.OfType<string>());
}

/// <param name="Event">Kennung für die Auswertung im Webhook, etwa „login.failed“.</param>
public sealed record Notification(string Event, string Title, string Message)
{
    /// <summary>0 = Hinweis, 1 = Warnung, 2 = kritisch.</summary>
    public short Level { get; init; } = 1;
    /// <summary>Entwarnung.</summary>
    public bool Solved { get; init; }
    /// <summary>Kennung der Nachricht, auf die diese antwortet.</summary>
    public string? ReplyTo { get; init; }
    /// <summary>Einzelheiten für die Auswertung im Webhook.</summary>
    public object? Items { get; init; }
}

/// <summary>Schickt Nachrichten im Hintergrund, damit keine Anmeldung auf einen Mailserver wartet.</summary>
public sealed class Notifier(IHttpClientFactory http, IDataProtectionProvider protection, Microsoft.Extensions.Options.IOptions<BastionOptions> options, LanguageStore languages, DemoMode demo, Branding.BrandSettings brand, TimeProvider time, ILogger<Notifier> logger) : BackgroundService
{
    public const string HttpClientName = "notify";
    private const string Key = "notifications";
    /// <summary>So beginnt das Geheimnis, wenn sich die App mit einem Zertifikat anmeldet statt mit einem Clientschlüssel.</summary>
    internal const string CertificateMark = "pfx:";
    private string MicrosoftLogin => options.Value.MicrosoftLogin.TrimEnd('/');
    private string MicrosoftGraph => options.Value.MicrosoftGraph.TrimEnd('/');
    private readonly Channel<Notification> _queue = Channel.CreateBounded<Notification>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
    private volatile NotifySettings _settings = new();
    private IDataProtector Protector => protection.CreateProtector("Bastion.Notifications.v1");

    public NotifySettings Settings => _settings;
    internal string BrandName => brand.Name;
    /// <summary>Letztes Ergebnis je Weg; Text = Fehler, null = zugestellt.</summary>
    public IReadOnlyDictionary<string, (DateTimeOffset At, string? Error)> Last => _last;
    private volatile Dictionary<string, (DateTimeOffset, string?)> _last = [];
    private readonly Lock _gate = new();
    /// <summary>Anmeldung bei Microsoft, gilt rund eine Stunde.</summary>
    private volatile GraphLogin? _graph;
    private sealed record GraphLogin(NotifySettings For, string Token, DateTimeOffset Until);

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
    /// <param name="only">Nur dieser Weg (siehe <see cref="NotifyChannels"/>), sonst alle eingeschalteten.</param>
    public async Task<IReadOnlyDictionary<string, string?>> SendNowAsync(Notification message, CancellationToken ct, string? only = null)
    {
        var settings = _settings;
        // Nachrichten gehen an alle Techniker, deshalb in der Vorgabe für die Oberfläche und nicht in der Sprache dessen, der sie auslöst.
        message = InDefault(() => message with { Title = $"{brand.Name}: {Texts.Say(message.Title)}", Message = string.Join('\n', message.Message.Split('\n').Select(Texts.Say)) });
        Dictionary<string, string?> results = [];
        foreach (var channel in NotifyChannels.All.Where(c => settings.On(c.Key) && (only is null || only == c.Key))) results[channel.Name] = (await DeliverAsync(channel.Key, "", message, ct)).Error;
        return results;
    }

    /// <summary>Führt etwas in der Sprache aus, die für Nachrichten gilt.</summary>
    public T InDefault<T>(Func<T> make)
    {
        var language = languages.Find(languages.Default) ?? Language.German;
        var before = Texts.Current;
        try { Texts.Current = new(language, DateStyle.For(languages.DefaultDates.Length > 0 ? languages.DefaultDates : null, language)); return make(); }
        finally { Texts.Current = before; }
    }

    /// <summary>Schickt eine fertige Nachricht über einen Kanal (ab 0.112.0).</summary>
    /// <param name="to">Empfänger, leer = wie im Kanal eingetragen.</param>
    /// <returns>Kennung der Nachricht für eine spätere Antwort, oder warum es nicht ging.</returns>
    public async Task<(string? Reference, string? Error)> DeliverAsync(string channel, string to, Notification message, CancellationToken ct)
    {
        var settings = _settings;
        if (demo.Enabled) return (null, DemoMode.Refused);
        if (!settings.On(channel)) return (null, "Dieser Kanal ist nicht eingeschaltet.");
        string? reference = null;
        var error = await TryAsync(async () => reference = await (channel switch
        {
            NotifyChannels.Mail => MailAsync(settings, to, message, ct), NotifyChannels.Graph => GraphAsync(settings, to, message, ct), NotifyChannels.Telegram => TelegramAsync(settings, to, message, ct),
            NotifyChannels.Apprise => AppriseAsync(settings, to, message, ct), _ => WebhookAsync(settings, to, message, ct),
        }), ct);
        if (settings == _settings) lock (_gate) _last = new(_last) { [NotifyChannels.NameOf(channel)] = (time.GetUtcNow(), error) };
        return (reference, error);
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

    private async Task<string?> WebhookAsync(NotifySettings s, string to, Notification m, CancellationToken ct)
    {
        var url = to.Length > 0 ? to : s.WebhookUrl;
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            // „text“ und „content“ verstehen Slack, Mattermost und Discord, alles andere ist für die eigene Auswertung. Discord nimmt höchstens 2000 Zeichen.
            Content = JsonContent.Create(new { @event = m.Event, title = m.Title, message = m.Message, level = m.Level switch { 0 => "info", 1 => "warning", _ => "critical" }, solved = m.Solved, items = m.Items, text = $"{m.Title}\n{m.Message}", content = Cut($"{m.Title}\n{m.Message}", 1900), time = time.GetUtcNow() }),
        };
        // Das Token gehört zur Adresse im Kanal und geht nie an einen anderen Server.
        if (s.WebhookToken.Length > 0 && NotifyChannels.HostOf(url) == NotifyChannels.HostOf(s.WebhookUrl)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Open(s.WebhookToken));
        using var response = await SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return null;
    }

    /// <summary>Mit Länge statt in Stücken: Manche Empfänger, etwa hinter einfachen Webservern, sehen sonst einen leeren Inhalt.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        await request.Content!.LoadIntoBufferAsync(ct);
        return await http.CreateClient(HttpClientName).SendAsync(request, ct);
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 2)] + " …";

    private async Task<string?> TelegramAsync(NotifySettings s, string to, Notification m, CancellationToken ct)
    {
        var chat = to.Length > 0 ? to : s.TelegramChat;
        // Gibt es die alte Nachricht nicht mehr, kommt die Antwort als gewöhnliche.
        object? reply = m.ReplyTo is { } r && r.Split('/') is [var where, var number] && where == chat && long.TryParse(number, out var old) ? new { message_id = old, allow_sending_without_reply = true } : null;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.telegram.org/bot{Uri.EscapeDataString(Open(s.TelegramToken)).Replace("%3A", ":")}/sendMessage") { Content = JsonContent.Create(new { chat_id = chat, text = Cut($"{m.Title}\n{m.Message}", 4000), reply_parameters = reply, link_preview_options = new { is_disabled = true } }) };
        using var response = await SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound) throw new InvalidOperationException("Telegram kennt dieses Bot-Token nicht.");
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden) throw new InvalidOperationException("Telegram kann an diese Chat-ID nicht senden. Schreib dem Bot zuerst selbst eine Nachricht oder nimm ihn in die Gruppe auf.");
        response.EnsureSuccessStatusCode();
        return await ReadAsync(response, ct) is { } answer && answer.TryGetProperty("result", out var result) && result.TryGetProperty("message_id", out var id) ? $"{chat}/{id}" : null;
    }

    private static async Task<JsonElement?> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try { using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null; }
        catch (JsonException) { return null; }
    }

    private async Task<string?> MailAsync(NotifySettings s, string to, Notification m, CancellationToken ct)
    {
        using var client = new SmtpClient(s.MailHost, s.MailPort) { EnableSsl = s.MailTls, Timeout = 20_000 };
        if (s.MailUser.Length > 0) client.Credentials = new NetworkCredential(s.MailUser, Open(s.MailPassword));
        using var mail = new MailMessage { From = s.MailName.Length > 0 ? new MailAddress(s.MailFrom, s.MailName, System.Text.Encoding.UTF8) : new MailAddress(s.MailFrom), Subject = Cut(m.Title.ReplaceLineEndings(" "), 250), Body = m.Message };
        foreach (var address in to.Length > 0 ? NotifyChannels.Split(to) : s.Receivers) mail.To.Add(address);
        var id = NewId(s.MailFrom);
        mail.Headers.Add("Message-ID", id);
        if (m.ReplyTo is { } old) { mail.Headers.Add("In-Reply-To", old); mail.Headers.Add("References", old); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        await client.SendMailAsync(mail, limit.Token);
        return id;
    }

    private static string NewId(string from) => $"<{Guid.NewGuid():N}@{new MailAddress(from).Host}>";

    /// <summary>Token des Bots, auch für Freigaben in Workflows. null = keins oder nicht mehr lesbar.</summary>
    internal string? TelegramToken { get { try { return Open(_settings.TelegramToken) is { Length: > 0 } token ? token : null; } catch (InvalidOperationException) { return null; } } }

    // ---- Microsoft 365 ----

    /// <summary>Anmeldung als dieselbe Anwendung, auch zum Lesen des Postfachs für Workflows.</summary>
    internal Task<string> GraphTokenAsync(CancellationToken ct)
        => _settings.GraphSecret.Length == 0 ? throw new InvalidOperationException("Trage zuerst unter Einstellungen › Benachrichtigungen die Anwendung für Microsoft 365 ein.") : GraphTokenAsync(_settings, ct);

    private async Task<string> GraphTokenAsync(NotifySettings s, CancellationToken ct)
    {
        if (_graph is { } known && ReferenceEquals(known.For, s) && known.Until > time.GetUtcNow()) return known.Token;
        var secret = Open(s.GraphSecret);
        var address = $"{MicrosoftLogin}/{Uri.EscapeDataString(s.GraphTenant)}/oauth2/v2.0/token";
        Dictionary<string, string> form = new() { ["client_id"] = s.GraphApp, ["scope"] = "https://graph.microsoft.com/.default", ["grant_type"] = "client_credentials" };
        if (secret.StartsWith(CertificateMark, StringComparison.Ordinal)) (form["client_assertion_type"], form["client_assertion"]) = ("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", Assertion(secret[CertificateMark.Length..], s.GraphApp, address, time.GetUtcNow()));
        else form["client_secret"] = secret;
        using var response = await http.CreateClient(HttpClientName).PostAsync(address, new FormUrlEncodedContent(form), ct);
        var answer = await ReadAsync(response, ct);
        if (response.IsSuccessStatusCode && answer?.TryGetProperty("access_token", out var token) == true)
        {
            var seconds = answer.Value.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var n) ? n : 3600;
            return (_graph = new(s, token.GetString()!, time.GetUtcNow().AddSeconds(Math.Max(0, seconds - 300)))).Token;
        }
        throw new InvalidOperationException(NotifyChannels.SignInProblem(answer?.TryGetProperty("error_description", out var text) == true ? text.GetString() ?? "" : ""));
    }

    /// <summary>Ausweis der App, unterschrieben mit ihrem Zertifikat.</summary>
    internal static string Assertion(string pfx, string app, string address, DateTimeOffset now)
    {
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(pfx), null);
        using var key = System.Security.Cryptography.X509Certificates.RSACertificateExtensions.GetRSAPrivateKey(certificate) ?? throw new CryptographicException();
        static string Part(object value) => System.Buffers.Text.Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
        var text = Part(new Dictionary<string, string> { ["alg"] = "PS256", ["typ"] = "JWT", ["x5t#S256"] = System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(certificate.RawData)) })
            + "." + Part(new { aud = address, iss = app, sub = app, jti = Guid.NewGuid().ToString(), nbf = now.AddMinutes(-1).ToUnixTimeSeconds(), exp = now.AddMinutes(8).ToUnixTimeSeconds() });
        return $"{text}.{System.Buffers.Text.Base64Url.EncodeToString(key.SignData(System.Text.Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))}";
    }

    /// <summary>Schickt eine Testmail und sagt bei einem Fehler, an welchem Schritt es lag (ab 0.113.0).</summary>
    public async Task<(string? Error, List<MailStep> Steps)> ProbeAsync(string channel, CancellationToken ct)
    {
        var results = await SendNowAsync(new("test", "Probe", "Diese Nachricht hat jemand in den Einstellungen von Hand ausgelöst."), ct, channel);
        var s = _settings;
        if (results.Count == 0) return ("Dieser Weg ist nicht eingeschaltet.", []);
        var error = results.Values.First();
        if (channel == NotifyChannels.Mail)
        {
            if (error is null) return (null, []);
            string password;
            try { password = Open(s.MailPassword); } catch (InvalidOperationException e) { return (e.Message, []); }
            return (error, demo.Enabled ? [] : await MailCheck.SmtpAsync(s.MailHost, s.MailPort, s.MailTls, s.MailUser, password, s.MailFrom, s.Receivers, ct));
        }
        if (error is null || demo.Enabled) return (error, []);
        string[] names = ["Anmeldung", "Recht", "Postfach", "Senden"];
        var at = _graph is { } login && ReferenceEquals(login.For, s) || _failed is not null ? Array.IndexOf(names, _failed ?? "Senden") : 0;
        return (error, [.. names.Select((n, i) => new MailStep(n, i < at ? true : i == at ? false : null, i == at ? error : ""))]);
    }

    /// <summary>Schritt, an dem Microsoft die letzte Mail ablehnte. null = schon die Anmeldung ging nicht.</summary>
    private volatile string? _failed;

    private static string? ErrorCode(JsonElement? answer) => answer?.TryGetProperty("error", out var e) == true && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var c) ? c.GetString() : null;

    private async Task<string?> GraphAsync(NotifySettings s, string to, Notification m, CancellationToken ct)
    {
        _failed = null;
        var token = await GraphTokenAsync(s, ct);
        var id = NewId(s.GraphFrom);
        var mime = NotifyChannels.Mime(s.GraphFrom, s.GraphName, to.Length > 0 ? NotifyChannels.Split(to) : NotifyChannels.Split(s.GraphTo), Cut(m.Title.ReplaceLineEndings(" "), 250), m.Message, id, m.ReplyTo, time.GetUtcNow());
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{MicrosoftGraph}/v1.0/users/{Uri.EscapeDataString(s.GraphFrom)}/sendMail") { Content = new StringContent(Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(mime)), System.Text.Encoding.ASCII, "text/plain") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return id;
        // Eine gerade erteilte Berechtigung steht erst in einer neuen Anmeldung.
        _graph = null;
        if ((int)response.StatusCode >= 500) throw new HttpRequestException(null, null, response.StatusCode);
        var (step, why) = MailCheck.Graph((int)response.StatusCode, ErrorCode(await ReadAsync(response, ct)) ?? "", s.GraphFrom);
        _failed = step;
        throw new InvalidOperationException(why);
    }

    // ---- Apprise ----

    private async Task<string?> AppriseAsync(NotifySettings s, string to, Notification m, CancellationToken ct)
    {
        var tags = to.Length > 0 ? to : s.AppriseTags;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{s.AppriseUrl.TrimEnd('/')}/notify/{s.AppriseKey}")
        {
            // Tags mit Komma heißen bei Apprise „einer davon“.
            Content = JsonContent.Create(new { title = m.Title, body = m.Message, type = m.Solved ? "success" : m.Level switch { 0 => "info", 1 => "warning", _ => "failure" }, format = "text", tag = tags.Length > 0 ? tags : null }, options: new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }),
        };
        if (s.AppriseUser.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{s.AppriseUser}:{Open(s.ApprisePassword)}")));
        using var response = await SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NoContent || response.StatusCode == HttpStatusCode.NotFound) throw new InvalidOperationException("Diesen Schlüssel gibt es auf dem Apprise-Server nicht, oder er hat keine Konfiguration.");
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new InvalidOperationException("Der Apprise-Server verlangt einen anderen Benutzernamen oder ein anderes Kennwort.");
        if (response.StatusCode == HttpStatusCode.FailedDependency) throw new InvalidOperationException("Apprise hat keinen Dienst zu diesem Tag, oder einer davon hat die Nachricht nicht angenommen.");
        response.EnsureSuccessStatusCode();
        return null;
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
