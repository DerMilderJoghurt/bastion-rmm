using System.Net;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>
/// Schreibt jede Anmeldung und jeden Versuch in den Activity Feed und in den Anmeldeverlauf (ab 0.89.0) und sperrt Adressen mit zu vielen Fehlversuchen.
/// </summary>
public sealed class LoginLog(BastionDbContext db, AuditLog audit, AccessGuard guard, LoginAlerts alerts, IHttpContextAccessor http, DemoMode demo, TimeProvider time, ILogger<LoginLog> logger)
{
    public const string Ok = "ok", Failed = "failed", Locked = "locked", Blocked = "blocked";
    /// <summary>So viele Einträge zeigt der Verlauf höchstens.</summary>
    public const int MaxRows = 2000;

    public static string Label(string result) => result switch { Ok => "Angemeldet", Failed => "Fehlgeschlagen", Locked => "Konto gesperrt", Blocked => "Zugriff gesperrt", _ => result };
    public static string Badge(string result) => result switch { Ok => "ok", Failed => "bad", Locked => "warn", _ => "outline" };

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    /// <param name="action">login, login.recovery, login.failed, login.2fa.failed oder login.locked.</param>
    /// <param name="counts">Zählt der Fehlversuch für die automatische Sperre der Adresse?</param>
    public async Task WriteAsync(Guid? userId, string userName, string action, AuditTarget? target = null, string details = "", string? error = null, bool counts = true)
    {
        await audit.WriteAsAsync(userId, userName, action, target, details, error: error);
        var result = action switch { "login" or "login.recovery" => Ok, "login.locked" => Locked, _ => Failed };
        await SaveAsync(userId, userName, result, error is null ? details : details.Length > 0 ? $"{error} ({details})" : error);
        var ip = http.HttpContext?.Connection.RemoteIpAddress is { } address ? AccessEntry.Plain(address).ToString() : "";
        if (result == Failed) alerts.Failed(userName, ip, guard.PlaceOf(ip).Text, error ?? details);
        else if (result == Locked) alerts.AccountLocked(userName, ip, guard.PlaceOf(ip).Text, details);
        if (result == Failed && counts && guard.Failed(http.HttpContext?.Connection.RemoteIpAddress) is { } line) await BlockAsync(line);
    }

    /// <summary>Jemand mit gesperrter Adresse wollte sich anmelden. Das Kennwort hat Bastion nicht geprüft.</summary>
    public Task BlockedAsync(string reason) => SaveAsync(null, "", Blocked, reason);

    private async Task BlockAsync(AccessEntry line)
    {
        var rules = guard.Rules;
        try
        {
            var (block, _) = await guard.BlockAsync(db, line.Text, $"{rules.Attempts} fehlgeschlagene Anmeldungen in {AccessRules.Span(rules.Window)}", rules.Minutes, "", auto: true, own: null, CancellationToken.None);
            if (block is null) return;
            alerts.AddressBlocked(line.Text, guard.PlaceOf(http.HttpContext?.Connection.RemoteIpAddress?.ToString()).Text, $"{block.Note}, {(rules.Minutes == 0 ? "dauerhaft" : "für " + AccessRules.Span(rules.Minutes))}");
            logger.LogWarning("Adresse {Ip} nach {Attempts} fehlgeschlagenen Anmeldungen gesperrt", line.Text, rules.Attempts);
            await audit.WriteAsAsync(null, AuditLog.SystemActor, "access.block.auto", line.Text, $"{block.Note}, {(rules.Minutes == 0 ? "dauerhaft" : "für " + AccessRules.Span(rules.Minutes))}");
        }
        catch (DbUpdateException ex) { logger.LogWarning(ex, "Adresse {Ip} konnte nicht gesperrt werden", line.Text); }
    }

    private async Task SaveAsync(Guid? userId, string userName, string result, string details)
    {
        var ip = http.HttpContext?.Connection.RemoteIpAddress is { } address ? AccessEntry.Plain(address) : null;
        var entry = new LoginAttemptEntity
        {
            AtUtc = time.GetUtcNow(), UserId = userId, UserName = Clip(Customers.Validation.Clean(userName, 64), 64), Ip = ip?.ToString() ?? "", Country = ip is null || AccessEntry.IsLocal(ip) ? null : guard.Country(ip),
            Browser = Clip(LoginSessions.BrowserName(http.HttpContext?.Request.Headers.UserAgent.ToString() ?? ""), 64), Result = result, Details = Clip(details, 500),
            // Eine gesperrte Adresse kam gar nicht erst bis zum Kennwort, darum muss sich niemand kümmern. In der Demo vertippt sich ständig jemand.
            Seen = result is Ok or Blocked || demo.Enabled,
        };
        try
        {
            db.LoginAttempts.Add(entry);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException ex) { logger.LogWarning(ex, "Anmeldeverlauf konnte nicht gespeichert werden"); }
        finally { db.Entry(entry).State = EntityState.Detached; }
    }

    /// <summary>Fehlversuche, die noch niemand bestätigt hat.</summary>
    public static Task<int> OpenAsync(BastionDbContext db, CancellationToken ct) => db.LoginAttempts.CountAsync(a => !a.Seen, ct);

    /// <param name="Country">Kürzel, auch nachträglich ermittelt, wenn die Datenbank damals noch fehlte.</param>
    /// <param name="Place">Land in Worten, „Lokales Netz“ oder leer.</param>
    public sealed record Row(long Id, DateTimeOffset AtUtc, Guid? UserId, string UserName, string Ip, string? Country, string Place, string Browser, string Result, string Details, bool Seen);

    public static async Task<IReadOnlyList<Row>> ReadAsync(IQueryable<LoginAttemptEntity> query, AccessGuard guard, int max, CancellationToken ct)
        => [.. (await query.AsNoTracking().OrderByDescending(a => a.AtUtc).ThenByDescending(a => a.Id).Take(max).ToListAsync(ct)).Select(a =>
        {
            var (code, place) = guard.PlaceOf(a.Ip, a.Country);
            return new Row(a.Id, a.AtUtc, a.UserId, a.UserName, a.Ip, code, place, a.Browser, a.Result, a.Details, a.Seen);
        })];
}
