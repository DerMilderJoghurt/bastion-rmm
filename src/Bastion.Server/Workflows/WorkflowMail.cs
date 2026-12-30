using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace Bastion.Server.Workflows;

/// <summary>Eine gelesene E-Mail. Sie bleibt im Postfach, wie sie ist, auch ungelesen.</summary>
/// <param name="Proven">Der eigene Mailserver hat den Absender bestätigt.</param>
public sealed record IncomingMail(string From, string Subject, string Text, bool Proven);

/// <summary>Liest das Postfach und startet Workflows mit dem Auslöser „E-Mail kommt an“ (ab 0.113.0). Was in der E-Mail steht, ist immer nur Text für Platzhalter und nie ein Befehl.</summary>
public sealed partial class WorkflowMail(IServiceScopeFactory scopes, WorkflowInboxStore store, WorkflowSettings settings, WorkflowEngine engine, Notifier notifier, IHttpClientFactory clients, Demo.DemoMode demo, TimeProvider time, ILogger<WorkflowMail> logger) : BackgroundService
{
    public const string HttpClientName = "workflow-mail";
    private const string CursorKey = "workflows.mail.cursor";
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    private const int PerPass = 50, MaxSize = 200_000;
    /// <summary>So oft startet eine E-Mail denselben Workflow höchstens je Stunde.</summary>
    public const int PerHour = 60;

    /// <summary>Bis wohin gelesen ist. Wechselt das Postfach, geht es ab jetzt neu los.</summary>
    private sealed record Cursor(string Box, uint Validity, uint Last, DateTimeOffset At, List<string> Seen);

    /// <summary>Letztes Ergebnis für die Einstellungen, Text = Fehler.</summary>
    public (DateTimeOffset At, string? Error)? Last { get; private set; }

    // ---- Absender ----

    public static IReadOnlyList<string> Senders(string? text) => [.. (text ?? "").Split(['\n', ',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    public static string? Problem(string? text)
        => Senders(text).FirstOrDefault(s => !(s.StartsWith("*@", StringComparison.Ordinal) ? Uri.CheckHostName(s[2..]) == UriHostNameType.Dns && s.Contains('.') : !s.Contains('*') && System.Net.Mail.MailAddress.TryCreate(s, out var a) && a.Address == s)) is { } wrong
            ? $"„{wrong}“ geht nicht als Absender. Trage eine Adresse ein oder *@firma.de." : null;

    public static bool Allows(string? senders, string from)
        => from.Length > 0 && Senders(senders).Any(s => s.StartsWith("*@", StringComparison.Ordinal) ? from.EndsWith(s[1..], StringComparison.OrdinalIgnoreCase) && from.IndexOf('@') == from.Length - s.Length + 1 : s.Equals(from, StringComparison.OrdinalIgnoreCase));

    /// <summary>Den obersten Eintrag schreibt der eigene Mailserver, alles darunter kann der Absender mitgeschickt haben.</summary>
    public static bool IsProven(IEnumerable<(string Name, string Value)> headers)
        => headers.FirstOrDefault(h => h.Name.Equals("Authentication-Results", StringComparison.OrdinalIgnoreCase)).Value is { } said && Quoted().Replace(said, " ").Split(';').Any(part => Dmarc().IsMatch(part));
    [GeneratedRegex(@"^\s*dmarc\s*=\s*pass\b", RegexOptions.IgnoreCase)] private static partial Regex Dmarc();
    /// <summary>In Anführungszeichen und Klammern steht Text, den auch der Absender bestimmt.</summary>
    [GeneratedRegex(@"""(\\.|[^""\\])*""|\([^()]*\)")] private static partial Regex Quoted();

    /// <summary>Sucht den Namen eines Geräts als ganzes Wort, zuerst im Betreff.</summary>
    /// <returns>null = keins oder mehrere.</returns>
    public static Guid? DeviceIn(IncomingMail mail, IReadOnlyCollection<(Guid Id, string Name)> devices)
    {
        foreach (var text in new[] { mail.Subject, mail.Text })
        {
            var words = Words().Matches(text).SelectMany(m => new[] { m.Value, m.Value.Trim('.', '-', '_') }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hits = devices.Where(d => d.Name.Length >= 3 && words.Contains(d.Name)).Take(2).ToList();
            if (hits.Count > 0) return hits.Count == 1 ? hits[0].Id : null;
        }
        return null;
    }
    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}._-]*")] private static partial Regex Words();

    // ---- Hintergrund ----

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), time, ct);
            using var timer = new PeriodicTimer(Every, time);
            do
            {
                if (!store.Current.Mail || demo.Enabled || settings.Stopped is not null) continue;
                try { await PassAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { Last = (time.GetUtcNow(), Say(ex)); logger.LogWarning("Workflows: Postfach nicht gelesen ({Kind})", ex.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    private async Task PassAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        Languages.Texts.Current = Languages.Texts.Plain;
        var all = (await db.Workflows.Where(w => w.Enabled && w.Kind == WorkflowEntity.Whole).ToListAsync(ct)).Select(w => (Entity: w, Definition: WorkflowDefinition.Parse(w.DefinitionJson))).Where(w => w.Definition.Triggers.Exists(t => t.Kind == WorkflowCatalog.Mail)).ToList();
        if (all.Count == 0)
        {
            // Hört niemand zu, soll eine ruhende Marke später keine alten E-Mails nachholen.
            await db.Settings.Where(s => s.Key == CursorKey).ExecuteDeleteAsync(ct);
            return;
        }
        Cursor? before = null;
        try { if (await db.Settings.AsNoTracking().Where(s => s.Key == CursorKey).Select(s => s.Value).FirstOrDefaultAsync(ct) is { Length: > 0 } json) before = JsonSerializer.Deserialize<Cursor>(json); } catch (JsonException) { }
        var (mails, next) = await ReadAsync(store.Current, before, ct);
        // Zuerst merken: Lieber fällt eine E-Mail bei einem Absturz aus, als dass sie zweimal zählt.
        await WorkflowInboxStore.WriteAsync(db, CursorKey, JsonSerializer.Serialize(next), ct);
        Last = (time.GetUtcNow(), null);
        if (mails.Count == 0) return;
        List<(Guid, string)> devices = [.. (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.Hostname }).ToListAsync(ct)).Select(a => (a.Id, a.Hostname))];
        foreach (var mail in mails) await StartAsync(db, mail, all, devices, ct);
        engine.Signal();
    }

    /// <summary>Startet, was zu einer E-Mail passt.</summary>
    internal async Task<int> StartAsync(BastionDbContext db, IncomingMail mail, IReadOnlyList<(WorkflowEntity Entity, WorkflowDefinition Definition)> all, IReadOnlyCollection<(Guid Id, string Name)> devices, CancellationToken ct)
    {
        if (store.Current.Proven && !mail.Proven) { logger.LogInformation("Workflows: E-Mail nicht beachtet, der Mailserver hat den Absender nicht bestätigt"); return 0; }
        var started = 0;
        foreach (var (w, d) in all)
            foreach (var t in d.Triggers.Where(t => t.Kind == WorkflowCatalog.Mail))
            {
                if (!Allows(t.With.GetValueOrDefault("from"), mail.From) || t.With.GetValueOrDefault("subject") is { Length: > 0 } wanted && !mail.Subject.Contains(wanted, StringComparison.OrdinalIgnoreCase)) continue;
                Guid? device = null;
                if (t.With.GetValueOrDefault("device") == "true")
                {
                    device = DeviceIn(mail, devices);
                    if (device is null || w.OwnerId is not { } owner) { logger.LogInformation("Workflow {Workflow}: In der E-Mail steht kein eindeutiges Gerät", w.Id); continue; }
                    var access = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, owner, ct));
                    var customer = await db.Agents.Where(a => a.Id == device).Select(a => (Guid?)a.Site!.CustomerId).FirstOrDefaultAsync(ct);
                    if (!access.Has(Permissions.DevicesView, customer)) continue;
                }
                var hour = time.GetUtcNow().AddHours(-1);
                if (await db.WorkflowRuns.CountAsync(r => r.WorkflowId == w.Id && r.Trigger == WorkflowCatalog.Mail && r.StartedUtc > hour, ct) >= PerHour) { logger.LogWarning("Workflow {Workflow}: mehr als {Count} E-Mails in einer Stunde, der Rest fällt aus", w.Id, PerHour); continue; }
                var subject = WorkflowText.Clip(mail.Subject, 300);
                await engine.AddAsync(db, w, [new(device, WorkflowCatalog.Mail, WorkflowText.Clip($"E-Mail von {mail.From}: {subject}", 500), new Dictionary<string, string> { ["Mail.Von"] = mail.From, ["Mail.Betreff"] = subject, ["Mail.Text"] = WorkflowText.Clip(mail.Text, 4000), ["Meldung"] = subject })], "", true, ct);
                await db.SaveChangesAsync(ct);
                started++;
                break;
            }
        return started;
    }

    // ---- Postfach ----

    /// <summary>Nur für den Knopf „Postfach prüfen“.</summary>
    public async Task<(int Count, string? Error)> TestAsync(WorkflowInbox box, CancellationToken ct)
    {
        if (demo.Enabled) return (0, Demo.DemoMode.Refused);
        try
        {
            if (box.Way == WorkflowInbox.Graph) { using var found = await GraphAsync(box, "?$select=totalItemCount", ct); return (found.RootElement.TryGetProperty("totalItemCount", out var n) && n.TryGetInt32(out var count) ? count : 0, null); }
            using var client = await ConnectAsync(box, ct);
            var folder = await FolderAsync(client, box, ct);
            var many = folder.Count;
            await client.DisconnectAsync(true, ct);
            return (many, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { return (0, Say(ex)); }
    }

    /// <summary>Nie die Meldung der Bibliothek zeigen, sie kann Zugangsdaten enthalten.</summary>
    private static string Say(Exception ex) => ex switch
    {
        InvalidOperationException { InnerException: null } own and not ServiceNotConnectedException and not ServiceNotAuthenticatedException => own.Message,
        AuthenticationException => "Benutzer oder Kennwort stimmen nicht. Viele Anbieter verlangen ein eigenes App-Kennwort, Microsoft 365 geht nur über „Microsoft 365“.",
        SslHandshakeException => "Das Zertifikat des Mailservers ist ungültig, oder er verschlüsselt an diesem Port anders.",
        FolderNotFoundException => "Diesen Ordner gibt es im Postfach nicht.",
        HttpRequestException { StatusCode: { } code } => $"Die Gegenstelle antwortet mit Fehler {(int)code}.",
        _ => "Das Postfach ist nicht erreichbar.",
    };

    private async Task<ImapClient> ConnectAsync(WorkflowInbox box, CancellationToken ct)
    {
        // Ohne Protokoll: Darin stünde das Kennwort.
        var client = new ImapClient { Timeout = 20_000, CheckCertificateRevocation = false };
        try
        {
            await client.ConnectAsync(box.Host, box.Port, box.Security == WorkflowInbox.StartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect, ct);
            await client.AuthenticateAsync(box.User, store.Open(box.Password), ct);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<IMailFolder> FolderAsync(ImapClient client, WorkflowInbox box, CancellationToken ct)
    {
        var folder = box.Folder.Length == 0 || box.Folder.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox! : await client.GetFolderAsync(box.Folder, ct);
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        return folder;
    }

    private async Task<(List<IncomingMail> Mails, Cursor Next)> ReadAsync(WorkflowInbox box, Cursor? before, CancellationToken ct)
    {
        var name = box.Way == WorkflowInbox.Graph ? $"graph:{box.Box}/{box.Folder}" : $"{box.Host}:{box.Port}/{box.User}/{box.Folder}";
        if (before?.Box != name) before = null;
        return box.Way == WorkflowInbox.Graph ? await ReadGraphAsync(box, name, before, ct) : await ReadImapAsync(box, name, before, ct);
    }

    private async Task<(List<IncomingMail>, Cursor)> ReadImapAsync(WorkflowInbox box, string name, Cursor? before, CancellationToken ct)
    {
        using var client = await ConnectAsync(box, ct);
        var folder = await FolderAsync(client, box, ct);
        var (now, validity) = (time.GetUtcNow(), folder.UidValidity);
        // Beim ersten Mal zählt nur, was ab jetzt kommt.
        if (before is null || before.Validity != validity)
        {
            var newest = folder.UidNext is { } following ? following.Id - 1 : folder.Count == 0 ? 0 : (await folder.SearchAsync(SearchQuery.All, ct)).Select(u => u.Id).DefaultIfEmpty(0u).Max();
            await client.DisconnectAsync(true, ct);
            return ([], new(name, validity, newest, now, []));
        }
        var fresh = (await folder.SearchAsync(SearchQuery.Uids(new UniqueIdRange(new UniqueId(validity, before.Last + 1), UniqueId.MaxValue)), ct)).Where(u => u.Id > before.Last).OrderBy(u => u.Id).Take(PerPass).ToList();
        List<IncomingMail> mails = [];
        if (fresh.Count > 0)
            foreach (var row in await folder.FetchAsync(fresh, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure | MessageSummaryItems.Headers, ct))
            {
                var part = row.TextBody ?? row.HtmlBody;
                var text = part is not null && part.Octets <= MaxSize && await folder.GetBodyPartAsync(row.UniqueId, part, ct) is TextPart body ? row.TextBody is null ? Plain(body.Text) : body.Text : "";
                // Mehrere Absender sind ein Trick, um einen davon zu verstecken.
                var from = row.Envelope?.From.Mailboxes.ToList() is [var only] ? only.Address : "";
                if (from.Length == 0 || row.Headers?.Contains(HeaderId.AutoSubmitted) == true && row.Headers[HeaderId.AutoSubmitted]!.StartsWith("auto-replied", StringComparison.OrdinalIgnoreCase)) continue;
                mails.Add(Of(from, row.Envelope?.Subject, text, IsProven(row.Headers?.Select(h => (h.Field, h.Value)) ?? [])));
            }
        await client.DisconnectAsync(true, ct);
        return (mails, new(name, validity, fresh.Count > 0 ? fresh[^1].Id : before.Last, now, []));
    }

    private static IncomingMail Of(string from, string? subject, string text, bool proven) => new(Tidy(from), Tidy(subject).ReplaceLineEndings(" ").Trim(), Tidy(text).ReplaceLineEndings("\n").Trim(), proven);
    private static string Tidy(string? text) => (text ?? "").Replace("\0", "");

    internal static string Plain(string html)
    {
        var limit = TimeSpan.FromSeconds(1);
        try
        {
            var text = Regex.Replace(html, @"<(script|style|head)\b.*?</\1\s*>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline, limit);
            text = Regex.Replace(text, @"<(br|/p|/div|/tr|/li)\b[^>]*>", "\n", RegexOptions.IgnoreCase, limit);
            return Regex.Replace(System.Net.WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", "", RegexOptions.None, limit)), @"[ \t]*\n(\s*\n)+", "\n\n", RegexOptions.None, limit).Trim();
        }
        catch (RegexMatchTimeoutException) { return ""; }
    }

    // ---- Microsoft 365 ----

    private async Task<JsonDocument> GraphAsync(WorkflowInbox box, string rest, CancellationToken ct)
    {
        var folder = box.Folder.Length == 0 || box.Folder.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "inbox" : box.Folder;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(box.Box)}/mailFolders/{Uri.EscapeDataString(folder)}{rest}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await notifier.GraphTokenAsync(ct));
        request.Headers.TryAddWithoutValidation("Prefer", "outlook.body-content-type=\"text\"");
        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw (int)response.StatusCode switch
            {
                401 or 403 => new InvalidOperationException("Microsoft lässt das Lesen nicht zu. Der App fehlt die Anwendungsberechtigung „Mail.Read“ mit Zustimmung eines Administrators."),
                404 => new InvalidOperationException("Dieses Postfach oder diesen Ordner gibt es in Microsoft 365 nicht."),
                _ => new HttpRequestException(null, null, response.StatusCode),
            };
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
    }

    private async Task<(List<IncomingMail>, Cursor)> ReadGraphAsync(WorkflowInbox box, string name, Cursor? before, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (before is null) return ([], new(name, 0, 0, now, []));
        var from = before.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        using var answer = await GraphAsync(box, $"/messages?$filter=receivedDateTime%20ge%20{from}&$orderby=receivedDateTime&$top={PerPass}&$select=id,subject,from,receivedDateTime,body,internetMessageHeaders", ct);
        List<IncomingMail> mails = [];
        var (last, seen) = (before.At, before.Seen.ToList());
        foreach (var m in answer.RootElement.TryGetProperty("value", out var list) ? list.EnumerateArray().ToList() : [])
        {
            var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(m.GetProperty("id").GetString()!)))[..32];
            if (m.TryGetProperty("receivedDateTime", out var at) && at.TryGetDateTimeOffset(out var when) && when > last) last = when;
            if (seen.Contains(id)) continue;
            seen.Add(id);
            var headers = m.TryGetProperty("internetMessageHeaders", out var h) && h.ValueKind == JsonValueKind.Array ? h.EnumerateArray().Select(x => (x.GetProperty("name").GetString() ?? "", x.GetProperty("value").GetString() ?? "")).ToList() : [];
            if (headers.Exists(x => x.Item1.Equals("Auto-Submitted", StringComparison.OrdinalIgnoreCase) && x.Item2.StartsWith("auto-replied", StringComparison.OrdinalIgnoreCase))) continue;
            var sender = m.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.Object && f.TryGetProperty("emailAddress", out var e) && e.TryGetProperty("address", out var a) ? a.GetString() ?? "" : "";
            var body = m.TryGetProperty("body", out var b) && b.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
            mails.Add(Of(sender, m.TryGetProperty("subject", out var s) ? s.GetString() : "", body.Length > MaxSize ? body[..MaxSize] : body, IsProven(headers)));
        }
        return (mails, new(name, 0, 0, last, [.. seen.TakeLast(500)]));
    }
}
