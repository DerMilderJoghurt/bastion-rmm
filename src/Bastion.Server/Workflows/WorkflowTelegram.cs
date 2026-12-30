using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>
/// Freigaben über Telegram (ab 0.113.0). Wer zustimmen darf, bekommt die Frage mit zwei Knöpfen. Jeder Knopf gilt einmal, nur für diese Person, nur für diesen Schritt und nur bis zum Ablauf.
/// Bastion fragt Telegram selbst ab, von außen muss dafür nichts erreichbar sein.
/// </summary>
public sealed class WorkflowTelegram(IServiceScopeFactory scopes, WorkflowInboxStore store, Notifier notifier, IHttpClientFactory clients, Demo.DemoMode demo, TimeProvider time, ILogger<WorkflowTelegram> logger) : BackgroundService
{
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    private sealed record Ask(Guid User, long Chat, Guid Run, string Step, string Text, DateTimeOffset Until);
    private readonly Channel<Ask> _asks = Channel.CreateBounded<Ask>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly ConcurrentDictionary<string, (Guid User, DateTimeOffset Until)> _codes = new(StringComparer.Ordinal);
    private long _offset;
    private string _bot = "", _name = "";

    /// <summary>Warum es gerade nicht geht, für die Einstellungen.</summary>
    public string? Problem { get; private set; }
    public bool On => store.Current.Telegram && notifier.TelegramToken is { Length: > 0 } && !demo.Enabled;

    // ---- Verknüpfen ----

    /// <summary>Einmal gültiger Code, den der Benutzer dem Bot schickt.</summary>
    public async Task<(string Code, string? Link)> CodeAsync(Guid user, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var old in _codes.Where(c => c.Value.Until < now || c.Value.User == user)) _codes.TryRemove(old.Key, out _);
        var code = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 16);
        _codes[code] = (user, now + CodeLife);
        var name = await NameAsync(ct);
        return (code, name.Length > 0 ? $"https://t.me/{name}?start={code}" : null);
    }

    private async Task<string> NameAsync(CancellationToken ct)
    {
        if (_name.Length > 0 && _bot == notifier.TelegramToken) return _name;
        var answer = await CallAsync("getMe", new { }, ct);
        return _name = answer.Ok && answer.Result.TryGetProperty("username", out var n) && n.GetString() is { } name && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? name : "";
    }

    // ---- Fragen ----

    /// <summary>Merkt die Frage vor. Verschickt wird im Hintergrund, damit kein Lauf auf Telegram wartet.</summary>
    public async Task AskAsync(BastionDbContext db, WorkflowRunEntity run, string step, string text, IReadOnlyCollection<Guid> users, DateTimeOffset? until, CancellationToken ct)
    {
        if (!On || users.Count == 0) return;
        var end = until ?? time.GetUtcNow().AddDays(7);
        foreach (var link in await db.TelegramLinks.AsNoTracking().Where(l => users.Contains(l.UserId)).ToListAsync(ct))
            _asks.Writer.TryWrite(new(link.UserId, link.ChatId, run.Id, step, $"{run.Name}{(run.Device.Length > 0 ? $"\n{run.Device}{(run.Place.Length > 0 ? $" ({run.Place})" : "")}" : "")}\n\n{text}", end));
    }

    public static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task SendAsync(Ask ask, CancellationToken ct)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        TelegramAskEntity row = new() { Hash = HashOf(token), UserId = ask.User, RunId = ask.Run, Step = ask.Step, ChatId = ask.Chat, ExpiresUtc = ask.Until };
        db.TelegramAsks.Add(row);
        await db.SaveChangesAsync(ct);
        var (title, yes, no) = notifier.InDefault(() => (Texts.Say("Freigabe nötig"), Texts.Say("Zustimmen"), Texts.Say("Ablehnen")));
        var text = $"{title}\n\n{WorkflowText.Clip(ask.Text, 3000)}";
        var answer = await CallAsync("sendMessage", new { chat_id = ask.Chat, text, disable_web_page_preview = true, reply_markup = new { inline_keyboard = new[] { new[] { new { text = "✅ " + yes, callback_data = "y:" + token }, new { text = "✖ " + no, callback_data = "n:" + token } } } } }, ct);
        if (answer.Ok && answer.Result.TryGetProperty("message_id", out var id) && id.TryGetInt64(out var number)) row.MessageId = number; else db.TelegramAsks.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    // ---- Hintergrund ----

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(12), time, ct);
            await Task.WhenAll(ListenAsync(ct), WriteAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    private async Task WriteAsync(CancellationToken ct)
    {
        await foreach (var ask in _asks.Reader.ReadAllAsync(ct))
            try { if (On) await SendAsync(ask, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Telegram: Frage nicht verschickt ({Kind})", ex.GetType().Name); }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var pause = TimeSpan.FromSeconds(30);
            if (!On) Problem = null;
            else
                try { pause = await PassAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { Problem = "Telegram ist nicht erreichbar."; logger.LogWarning("Telegram: Abfrage fehlgeschlagen ({Kind})", ex.GetType().Name); }
            if (pause > TimeSpan.Zero) await Task.Delay(pause, time, ct);
        }
    }

    private async Task<TimeSpan> PassAsync(CancellationToken ct)
    {
        await TidyAsync(ct);
        if (_bot != notifier.TelegramToken) (_bot, _name, _offset) = (notifier.TelegramToken ?? "", "", 0);
        var answer = await CallAsync("getUpdates", new { offset = _offset, timeout = 10, allowed_updates = new[] { "message", "callback_query" } }, ct);
        Problem = answer.Ok ? null : answer.Status switch
        {
            HttpStatusCode.Conflict => "Ein anderes Programm benutzt diesen Bot schon, zum Beispiel n8n mit einem Telegram-Auslöser. Nimm für Bastion einen eigenen Bot.",
            HttpStatusCode.Unauthorized or HttpStatusCode.NotFound => "Telegram kennt dieses Bot-Token nicht.", _ => "Telegram ist nicht erreichbar.",
        };
        if (!answer.Ok || answer.Result.ValueKind != JsonValueKind.Array) return TimeSpan.FromSeconds(60);
        foreach (var update in answer.Result.EnumerateArray())
        {
            if (update.TryGetProperty("update_id", out var id) && id.TryGetInt64(out var number)) _offset = Math.Max(_offset, number + 1);
            try { await HandleAsync(update, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Telegram: Antwort nicht verarbeitet ({Kind})", ex.GetType().Name); }
        }
        return TimeSpan.Zero;
    }

    internal async Task HandleAsync(JsonElement update, CancellationToken ct)
    {
        if (update.TryGetProperty("message", out var message)) await MessageAsync(message, ct);
        else if (update.TryGetProperty("callback_query", out var press)) await PressAsync(press, ct);
    }

    /// <summary>Nur „/start CODE“ in einem Chat unter vier Augen zählt, alles andere bleibt ohne Antwort.</summary>
    private async Task MessageAsync(JsonElement m, CancellationToken ct)
    {
        if (!m.TryGetProperty("chat", out var chat) || chat.GetProperty("type").GetString() != "private" || !m.TryGetProperty("text", out var said) || !m.TryGetProperty("from", out var from)) return;
        var text = (said.GetString() ?? "").Trim();
        var code = (text.StartsWith("/start", StringComparison.Ordinal) ? text[6..] : text).Trim().ToUpperInvariant();
        if (code.Length != 16 || !_codes.TryRemove(code, out var wanted) || wanted.Until < time.GetUtcNow()) return;
        var id = chat.GetProperty("id").GetInt64();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == wanted.User && !u.Disabled, ct) is not { } user) return;
        // Ein Chat gehört höchstens einem Benutzer.
        await db.TelegramLinks.Where(l => l.ChatId == id || l.UserId == user.Id).ExecuteDeleteAsync(ct);
        await db.TelegramAsks.Where(a => a.ChatId == id || a.UserId == user.Id).ExecuteDeleteAsync(ct);
        string Part(string key) => from.TryGetProperty(key, out var v) ? (v.GetString() ?? "").Replace("\0", "") : "";
        var name = Part("username") is { Length: > 0 } nick ? "@" + nick : $"{Part("first_name")} {Part("last_name")}".Trim();
        db.TelegramLinks.Add(new() { UserId = user.Id, ChatId = id, Name = WorkflowText.Clip(name, 100), LinkedUtc = time.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(user.Id, user.Username, "account.telegram", user, "verknüpft", ct);
        await CallAsync("sendMessage", new { chat_id = id, text = notifier.InDefault(() => Texts.Say("Dieses Telegram-Konto ist jetzt mit Bastion verknüpft. Freigaben, die du erteilen darfst, kommen ab jetzt hierher.")) }, ct);
    }

    private async Task PressAsync(JsonElement press, CancellationToken ct)
    {
        var (id, data, from) = (press.GetProperty("id").GetString(), press.TryGetProperty("data", out var d) ? d.GetString() ?? "" : "", press.GetProperty("from").GetProperty("id").GetInt64());
        var before = press.TryGetProperty("message", out var m) && m.TryGetProperty("text", out var t) ? t.GetString() : null;
        var said = await DecideAsync(data, from, ct, before);
        await CallAsync("answerCallbackQuery", new { callback_query_id = id, text = notifier.InDefault(() => Texts.Say(said)) }, ct);
    }

    /// <summary>Prüft einen Druck auf den Knopf und führt ihn aus.</summary>
    /// <param name="from">Wer gedrückt hat, laut Telegram.</param>
    internal async Task<string> DecideAsync(string data, long from, CancellationToken ct, string? before = null)
    {
        const string Gone = "Diese Frage gilt nicht mehr.";
        if (data.Length != 34 || data[1] != ':' || data[0] is not ('y' or 'n')) return Gone;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        Texts.Current = Texts.Plain;
        var (hash, now, yes) = (HashOf(data[2..]), time.GetUtcNow(), data[0] == 'y');
        if (await db.TelegramAsks.AsNoTracking().FirstOrDefaultAsync(a => a.Hash == hash, ct) is not { } ask || ask.ChatId != from) return Gone;
        // Erst einlösen, dann handeln: Wer doppelt drückt, stimmt trotzdem nur einmal zu.
        if (await db.TelegramAsks.Where(a => a.Hash == hash).ExecuteDeleteAsync(ct) != 1) return Gone;
        string result;
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == ask.UserId && !u.Disabled, ct);
        var run = await db.WorkflowRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == ask.RunId, ct);
        var linked = await db.TelegramLinks.AnyAsync(l => l.UserId == ask.UserId && l.ChatId == from, ct);
        if (ask.ExpiresUtc <= now || user is null || run is null || !linked || !store.Current.Telegram || run.State != WorkflowRunEntity.Approval || StepOf(run) != ask.Step) result = Gone;
        else
        {
            var access = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, user.Id, ct));
            var engine = scope.ServiceProvider.GetRequiredService<WorkflowEngine>();
            if (await engine.ApproveAsync(db, run.Id, yes, $"{user.Label} (Telegram)", access, user.RoleId, ct) is { } problem) result = problem;
            else
            {
                result = yes ? "Zugestimmt, der Lauf geht weiter." : "Abgelehnt, der Lauf ist beendet.";
                await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(user.Id, user.Username, yes ? "workflow.approved" : "workflow.refused", Pages.Workflows.IndexModel.Target(run.WorkflowId, run.Name), $"{run.Device} über Telegram".Trim(), ct);
            }
        }
        await CloseAsync(ask, result, ct, before);
        return result;
    }

    private Task CloseAsync(TelegramAskEntity ask, string result, CancellationToken ct, string? before = null)
        => ask.MessageId == 0 ? Task.CompletedTask : CallAsync("editMessageText", new { chat_id = ask.ChatId, message_id = ask.MessageId, text = notifier.InDefault(() => $"{before ?? Texts.Say("Freigabe nötig")}\n\n{Texts.Say(result)}") }, ct);

    /// <summary>Nummer des Schritts, bei dem ein Lauf gerade steht.</summary>
    public static string StepOf(WorkflowRunEntity run)
    {
        try { return JsonSerializer.Deserialize<List<PlanItem>>(run.PlanJson, WorkflowDefinition.Options)?.ElementAtOrDefault(run.Position) is { } item ? item.Number : ""; }
        catch (JsonException) { return ""; }
    }

    /// <summary>Hat schon jemand geantwortet oder ist die Zeit um, verschwinden auch die Knöpfe bei den anderen.</summary>
    private async Task TidyAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = time.GetUtcNow();
        var asks = await db.TelegramAsks.Where(a => a.MessageId != 0 || a.ExpiresUtc < now).ToListAsync(ct);
        if (asks.Count == 0) return;
        var ids = asks.Select(a => a.RunId).Distinct().ToList();
        var runs = (await db.WorkflowRuns.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct)).ToDictionary(r => r.Id);
        foreach (var ask in asks)
        {
            if (ask.ExpiresUtc > now && runs.TryGetValue(ask.RunId, out var run) && run.State == WorkflowRunEntity.Approval && StepOf(run) == ask.Step) continue;
            db.TelegramAsks.Remove(ask);
            await db.SaveChangesAsync(ct);
            await CloseAsync(ask, "Diese Freigabe ist schon erledigt.", ct);
        }
    }

    // ---- Telegram ----

    private readonly record struct Reply(bool Ok, HttpStatusCode Status, JsonElement Result);

    /// <summary>Die Adresse enthält das Token, deshalb steht sie nie in einer Meldung.</summary>
    private async Task<Reply> CallAsync(string method, object args, CancellationToken ct)
    {
        if (notifier.TelegramToken is not { Length: > 0 } token) return new(false, HttpStatusCode.Unauthorized, default);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Address}/bot{Uri.EscapeDataString(token).Replace("%3A", ":")}/{method}") { Content = JsonContent.Create(args) };
        await request.Content.LoadIntoBufferAsync(ct);
        using var response = await clients.CreateClient(WorkflowMail.HttpClientName).SendAsync(request, ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        return new(response.IsSuccessStatusCode, response.StatusCode, json.RootElement.TryGetProperty("result", out var r) ? r.Clone() : default);
    }

    /// <summary>Nur für Tests eine andere.</summary>
    internal string Address { get; set; } = "https://api.telegram.org";
}
