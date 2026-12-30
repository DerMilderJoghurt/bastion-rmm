using System.Collections.Concurrent;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Threading.Channels;
using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.SignIn;

/// <summary>
/// „Kennwort vergessen“ (ab 0.113.0). Die Anfrage kommt nur in eine Warteschlange: Antwort und Dauer sind immer gleich, egal ob es das Konto gibt.
/// In der Datenbank steht nur die Prüfsumme des Links.
/// </summary>
public sealed class PasswordResets(IServiceScopeFactory scopes, SignInWays ways, Notifier notifier, LanguageStore languages, TimeProvider time, ILogger<PasswordResets> logger) : BackgroundService
{
    public static readonly TimeSpan Valid = TimeSpan.FromMinutes(30);
    /// <summary>So viele Links bekommt ein Konto höchstens in einer Stunde.</summary>
    private const int PerHour = 3;
    private readonly Channel<(string Who, string Ip)> _queue = Channel.CreateBounded<(string, string)>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentDictionary<Guid, List<DateTimeOffset>> _sent = new();

    public void Ask(string who, string ip) => _queue.Writer.TryWrite((who, ip));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (who, ip) in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try { await SendAsync(who, ip, stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Link für ein neues Kennwort nicht verschickt"); }
        }
    }

    private static byte[] HashOf(string token) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));

    internal async Task SendAsync(string who, string ip, CancellationToken ct)
    {
        if (!ways.ResetOpen) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var name = UserService.Normalize(who);
        // Gehört eine E-Mail-Adresse zu mehreren Konten, hilft nur der Benutzername.
        var found = await db.Users.Where(u => u.NormalizedUsername == name).ToListAsync(ct) is { Count: 1 } exact ? exact : await db.Users.Where(u => u.Email != "" && u.Email.ToLower() == name).Take(2).ToListAsync(ct);
        if (found is not [var user] || user.Disabled || !ways.Local(user) || !MailAddress.TryCreate(user.Email, out _)) return;
        var now = time.GetUtcNow();
        var sent = _sent.GetOrAdd(user.Id, _ => []);
        sent.RemoveAll(t => now - t > TimeSpan.FromHours(1));
        if (sent.Count >= PerHour) return;
        sent.Add(now);

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        // Es gilt immer nur der neueste Link.
        await db.PasswordResets.Where(r => r.UserId == user.Id || r.ExpiresUtc < now).ExecuteDeleteAsync(ct);
        db.PasswordResets.Add(new() { Id = Guid.NewGuid(), UserId = user.Id, TokenHash = HashOf(token), CreatedUtc = now, ExpiresUtc = now + Valid, Ip = ip });
        await db.SaveChangesAsync(ct);
        // Hinter dem # bleibt der Link im Browser: Er steht in keinem Log und geht an keine andere Seite.
        var error = await MailAsync(user, "Neues Kennwort setzen", $"Hallo {user.Label},\n\njemand möchte für dein Konto „{user.Username}“ ein neues Kennwort setzen. Der Link gilt 30 Minuten und nur einmal:\n\n{ways.Address}/login/reset#{token}\n\nWarst du das nicht, musst du nichts tun. Dein Kennwort bleibt, wie es ist.", ct);
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(user.Id, user.Username, "login.reset.ask", user, ip.Length > 0 ? $"von {ip}" : "", error: error);
    }

    private async Task<string?> MailAsync(UserEntity user, string title, string text, CancellationToken ct)
    {
        if (ways.MailChannel is not { } channel) return "Kein Kanal für E-Mail";
        var (_, error) = await notifier.DeliverAsync(channel, user.Email, new("login.reset", $"{notifier.BrandName}: {Say(user, title)}", Say(user, text)) { Level = 0 }, ct);
        return error;
    }

    /// <summary>In der Sprache des Benutzers, sonst in der Vorgabe.</summary>
    private string Say(UserEntity user, string text)
    {
        var language = languages.Find(user.Language) ?? languages.Find(languages.Default) ?? Language.German;
        var before = Texts.Current;
        try { Texts.Current = new(language, DateStyle.For(null, language)); return string.Join('\n', text.Split('\n').Select(Texts.Say)); }
        finally { Texts.Current = before; }
    }

    /// <returns>Der Benutzer zu einem gültigen Link.</returns>
    public async Task<UserEntity?> FindAsync(BastionDbContext db, string? token, CancellationToken ct)
    {
        if (!ways.ResetOpen || token is not { Length: 64 }) return null;
        var (hash, now) = (HashOf(token), time.GetUtcNow());
        var id = await db.PasswordResets.Where(r => r.TokenHash == hash && r.ExpiresUtc > now).Select(r => (Guid?)r.UserId).FirstOrDefaultAsync(ct);
        return id is null || await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) is not { Disabled: false } user || !ways.Local(user) ? null : user;
    }

    /// <summary>Verbraucht den Link und setzt das Kennwort.</summary>
    /// <returns>false: Den Link hat inzwischen jemand benutzt.</returns>
    public async Task<bool> UseAsync(BastionDbContext db, UserService users, UserEntity user, string token, string password, CancellationToken ct)
    {
        var hash = HashOf(token);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.PasswordResets.Where(r => r.TokenHash == hash).ExecuteDeleteAsync(ct) != 1) return false;
        await db.PasswordResets.Where(r => r.UserId == user.Id).ExecuteDeleteAsync(ct);
        users.SetPassword(user, password);
        user.MustChangePassword = false;
        // Eine Sperre „bis ein Administrator freigibt“ bleibt.
        if (!UserService.LockedForGood(user.LockedUntilUtc)) (user.LockedUntilUtc, user.FailedLogins) = (null, 0);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(CancellationToken.None);
        return true;
    }

    public Task<string?> TellAsync(UserEntity user, CancellationToken ct)
        => MailAsync(user, "Dein Kennwort wurde geändert", $"Hallo {user.Label},\n\ndas Kennwort für dein Konto „{user.Username}“ wurde gerade über „Kennwort vergessen“ geändert. Alle Anmeldungen sind beendet.\n\nWarst du das nicht, melde dich sofort bei deinem Administrator.", ct);
}
