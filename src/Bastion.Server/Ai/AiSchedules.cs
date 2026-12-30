using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Ai;

/// <summary>
/// Fragen nach Zeitplan (ab 0.113.0). Sie laufen mit den Rechten dessen, der sie angelegt hat, und dürfen nur lesen, egal wie der Schalter „Änderungen ohne Rückfrage“ steht.
/// Jede Antwort ist ein eigener Chat, dazu geht sie auf Wunsch an die eigene E-Mail-Adresse oder das eigene Telegram.
/// </summary>
public sealed class AiSchedules(IServiceScopeFactory scopes, AiStore store, AiRuns runs, AiChats chats, AiMeter meter, Notifier notifier, IOptions<BastionOptions> options, Demo.DemoMode demo, TimeProvider time, ILogger<AiSchedules> logger) : BackgroundService
{
    public const int MaxPerUser = 20;
    /// <summary>War der Server zur Uhrzeit aus, holt er die Frage nur nach, wenn sie noch nicht lange her ist.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromHours(1);

    /// <summary>Der nächste Zeitpunkt nach „after“ in der Ortszeit des Servers. null = kein Tag gewählt.</summary>
    /// <param name="days">Bit 0 = Montag.</param>
    internal static DateTimeOffset? Next(int days, int minute, DateTimeOffset after, TimeZoneInfo zone)
    {
        var from = TimeZoneInfo.ConvertTime(after, zone).Date;
        for (var i = 0; i <= 7; i++)
        {
            var day = from.AddDays(i);
            if ((days >> (((int)day.DayOfWeek + 6) % 7) & 1) == 0) continue;
            var at = DateTime.SpecifyKind(day.AddMinutes(minute), DateTimeKind.Unspecified);
            // In der Nacht der Umstellung gibt es eine Stunde nicht.
            if (zone.IsInvalidTime(at)) at = at.AddHours(1);
            var slot = new DateTimeOffset(at, zone.GetUtcOffset(at));
            if (slot > after) return slot.ToUniversalTime();
        }
        return null;
    }

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
                try { await DueAsync(stopping); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Fragen nach Zeitplan ließen sich nicht starten"); }
        }
        catch (OperationCanceledException) { }
    }

    private async Task DueAsync(CancellationToken ct)
    {
        if (!store.Ready || demo.Enabled) return;
        var now = time.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        foreach (var due in await db.AiSchedules.AsNoTracking().Where(s => s.Enabled && s.NextUtc != null && s.NextUtc <= now).OrderBy(s => s.NextUtc).Take(20).ToListAsync(ct))
        {
            var next = Next(due.Days, due.Minute, now, TimeZoneInfo.Local);
            if (await db.AiSchedules.Where(s => s.Id == due.Id && s.NextUtc == due.NextUtc).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextUtc, next), ct) == 0 || due.NextUtc < now - Late) continue;
            _ = Task.Run(() => RunAsync(due.Id, ct), ct);
        }
    }

    /// <summary>Stellt die Frage jetzt.</summary>
    public async Task RunAsync(Guid id, CancellationToken ct)
    {
        string? problem;
        Guid? chat = null;
        try { (chat, problem) = await AskAsync(id, ct); }
        catch (OperationCanceledException) { return; }
        catch (AiException ex) { problem = ex.Message; }
        catch (Exception ex) { logger.LogError(ex, "Eine Frage nach Zeitplan ist gescheitert"); problem = "In Bastion ist ein Fehler aufgetreten. Einzelheiten stehen im Server-Protokoll."; }
        await using var scope = scopes.CreateAsyncScope();
        var now = time.GetUtcNow();
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().AiSchedules.Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUtc, now).SetProperty(x => x.LastProblem, problem).SetProperty(x => x.LastChatId, x => chat ?? x.LastChatId), CancellationToken.None);
    }

    private async Task<(Guid? Chat, string? Problem)> AskAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (await db.AiSchedules.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } plan || await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == plan.UserId && !u.Disabled, ct) is not { } user) return (null, null);
        if (plan.ProviderId is not { } key || store.Find(key) is not { Enabled: true } provider || !AiStore.Read(provider).Models.Contains(plan.Model)) return (null, "Dieses Modell gibt es nicht mehr. Wähl ein anderes.");
        if (await meter.ProblemAsync(user.Id, true, ct) is { } full) return (null, full);

        var languages = scope.ServiceProvider.GetRequiredService<LanguageStore>();
        var language = languages.Find(user.Language ?? languages.Default) ?? Language.German;
        Texts.Current = new(language, DateStyle.For(user.DateFormat, language));

        var (now, chat) = (time.GetUtcNow(), Guid.NewGuid());
        var http = new DefaultHttpContext { User = UserService.Principal(user, CookieAuthenticationDefaults.AuthenticationScheme), RequestServices = scope.ServiceProvider };
        (http.Request.Scheme, http.Request.Host) = ("https", new("bastion"));
        db.AiChats.Add(new() { Id = chat, UserId = user.Id, Title = $"{plan.Title}, {TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).ToString("dd.MM.", System.Globalization.CultureInfo.InvariantCulture)}", ProviderId = key, Model = plan.Model, CreatedUtc = now, ActiveUtc = now });
        await db.SaveChangesAsync(ct);
        var run = runs.Begin(chat, user.Id);
        try
        {
            run.Saved = await chats.AddAsync(db, chat, new() { Role = "user", Text = plan.Text }, ct);
            await meter.CountAsync(user.Id, provider, plan.Model, 1, 0, 0, 0);
            chats.Answer(http, run, readOnly: true);
        }
        catch { run.End(); throw; }
        await foreach (var _ in run.FollowAsync(0, ct)) { }

        var last = await db.AiMessages.AsNoTracking().Where(m => m.ChatId == chat && (m.Role == "assistant" || m.Role == "error")).OrderByDescending(m => m.Id).Select(m => new { m.Role, m.Text }).FirstOrDefaultAsync(ct);
        if (last is null) return (chat, "Die KI konnte nicht antworten.");
        if (last.Role == "error") return (chat, last.Text);
        return (chat, await SendAsync(db, plan, user, chat, last.Text, ct));
    }

    /// <summary>Nur an den Benutzer selbst: an seine hinterlegte Adresse und an das Telegram-Konto, das er verknüpft hat.</summary>
    private async Task<string?> SendAsync(BastionDbContext db, AiScheduleEntity plan, UserEntity user, Guid chat, string text, CancellationToken ct)
    {
        var link = options.Value.PublicUrl is { Length: > 0 } url ? $"\n\n{url.TrimEnd('/')}/assistant#{chat}" : "";
        var message = new Notification("ai.schedule", plan.Title, (text.Length > 3000 ? text[..3000].TrimEnd() + " …" : text).Replace("**", "") + link) { Level = 0 };
        List<string> problems = [];
        if (plan.Mail)
        {
            var way = notifier.Settings.On(NotifyChannels.Mail) ? NotifyChannels.Mail : NotifyChannels.Graph;
            if (user.Email.Length == 0) problems.Add("In deinem Konto steht keine E-Mail-Adresse.");
            else if ((await notifier.DeliverAsync(way, user.Email, message, ct)).Error is { } wrong) problems.Add(wrong);
        }
        if (plan.Telegram)
        {
            if (await db.TelegramLinks.AsNoTracking().FirstOrDefaultAsync(l => l.UserId == user.Id, ct) is not { } linked) problems.Add("Dein Telegram ist nicht verknüpft.");
            else if ((await notifier.DeliverAsync(NotifyChannels.Telegram, linked.ChatId.ToString(System.Globalization.CultureInfo.InvariantCulture), message, ct)).Error is { } wrong) problems.Add(wrong);
        }
        return problems.Count == 0 ? null : string.Join(' ', problems);
    }
}
