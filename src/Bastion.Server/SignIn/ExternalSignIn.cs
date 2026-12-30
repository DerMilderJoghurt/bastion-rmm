using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.SignIn;

/// <summary>Eine begonnene Anmeldung bei einem Anbieter. Sie liegt nur im Speicher und gilt einmal.</summary>
/// <param name="Mode">login, link (mit dem eigenen Konto verbinden) oder test (nur ansehen, was der Anbieter schickt)</param>
/// <param name="Browser">Prüfsumme des Cookies: Nur der Browser, der angefangen hat, darf weitermachen.</param>
public sealed record PendingSignIn(Guid Provider, string Mode, Guid? User, string ReturnUrl, byte[] Browser, string Nonce, string Verifier, string Callback, DateTimeOffset At)
{
    /// <summary>SAML: Kennung der Anfrage.</summary>
    public string Request { get; init; } = "";
}

/// <summary>Was am Ende herauskam.</summary>
/// <param name="Go">Dorthin geht es weiter, null = es ging nicht oder es war nur ein Test.</param>
public sealed record SignInOutcome(string? Go, string? Error = null, ExternalIdentity? Seen = null, string? Verdict = null);

/// <summary>Merkt sich begonnene Anmeldungen.</summary>
public sealed class SignInStates(TimeProvider time)
{
    public const string Cookie = "bastion.sso";
    private static readonly TimeSpan Valid = TimeSpan.FromMinutes(10);
    private const int Most = 5000;
    private readonly ConcurrentDictionary<string, PendingSignIn> _pending = new();
    private readonly ConcurrentDictionary<string, (PendingSignIn Pending, ExternalIdentity Identity)> _tickets = new();

    private readonly ConcurrentDictionary<string, (string Text, DateTimeOffset At)> _problems = new();
    /// <summary>Merkt sich eine Meldung für die nächste Seite. Als Text in der Adresse könnte sie jeder fälschen.</summary>
    public string Problem(string text) { var id = Random(); _problems[id] = (text, time.GetUtcNow()); return id; }
    public string? ProblemOf(string? id) => id is { Length: 64 } && _problems.TryRemove(id, out var p) ? p.Text : null;

    public static string Random() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private void Clean()
    {
        var old = time.GetUtcNow() - Valid;
        foreach (var (key, p) in _pending) if (p.At < old) _pending.TryRemove(key, out _);
        foreach (var (key, p) in _problems) if (p.At < old) _problems.TryRemove(key, out _);
        foreach (var (key, t) in _tickets) if (t.Pending.At < old) _tickets.TryRemove(key, out _);
        if (_pending.Count > Most) foreach (var key in _pending.OrderBy(p => p.Value.At).Take(_pending.Count - Most).Select(p => p.Key).ToList()) _pending.TryRemove(key, out _);
    }

    public (string State, PendingSignIn Pending) Begin(HttpContext http, Guid provider, string mode, Guid? user, string returnUrl, string callback, string request = "")
    {
        Clean();
        if (http.Request.Cookies[Cookie] is not { Length: 64 } browser) browser = Random();
        // „Lax“: Der Anbieter schickt den Browser von einer fremden Seite zurück.
        http.Response.Cookies.Append(Cookie, browser, new() { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, Path = "/login", MaxAge = Valid });
        var pending = new PendingSignIn(provider, mode, user, returnUrl, Hash(browser), Random(), Random(), callback, time.GetUtcNow()) { Request = request };
        var state = Random();
        _pending[state] = pending;
        return (state, pending);
    }

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.ASCII.GetBytes(text));
    private static bool Same(HttpContext http, PendingSignIn p) => http.Request.Cookies[Cookie] is { Length: > 0 } browser && CryptographicOperations.FixedTimeEquals(Hash(browser), p.Browser);

    /// <param name="cookie">SAML kommt als Formular von einer fremden Seite, da fehlt das Cookie noch. Geprüft wird es beim Einlösen von <see cref="Ticket"/>.</param>
    public PendingSignIn? Take(HttpContext http, string? state, bool cookie = true)
    {
        Clean();
        return state is { Length: 64 } && _pending.TryRemove(state, out var p) && (!cookie || Same(http, p)) ? p : null;
    }

    public string Ticket(PendingSignIn pending, ExternalIdentity identity) { var id = Random(); _tickets[id] = (pending, identity); return id; }
    public (PendingSignIn Pending, ExternalIdentity Identity)? Redeem(HttpContext http, string? ticket)
    {
        Clean();
        return ticket is { Length: 64 } && _tickets.TryRemove(ticket, out var t) && Same(http, t.Pending) ? t : null;
    }
}

/// <summary>
/// Entscheidet, wer hinter einem Konto beim Anbieter steckt (ab 0.113.0). Ein vorhandener Benutzer wird nie allein deshalb verbunden, weil Name oder E-Mail gleich sind:
/// Das macht er selbst unter „Mein Konto“, während er angemeldet ist.
/// </summary>
public sealed class ExternalSignIn(BastionDbContext db, ProviderStore store, UserService users, TwoFactorSettings twoFactor, LoginLog log, AuditLog audit, TimeProvider time, ILogger<ExternalSignIn> logger)
{
    /// <summary>Darf jemand mit diesen Angaben überhaupt herein?</summary>
    internal static string? Refusal(ProviderConfig c, ExternalIdentity who)
    {
        if (c.Tenants.Count > 0 && !c.Tenants.Contains(who.Tenant, StringComparer.OrdinalIgnoreCase)) return "Dieses Verzeichnis ist nicht zugelassen.";
        if (c.Domains.Count > 0 && !c.Domains.Contains(who.Domain, StringComparer.OrdinalIgnoreCase)) return who.Domain.Length == 0 ? "Der Anbieter bestätigt keine E-Mail-Adresse, deshalb lässt sich die Domäne nicht prüfen." : "Diese Domäne ist nicht zugelassen.";
        if (c.Groups.Count > 0 && !c.Groups.Any(who.In)) return "Dein Konto ist in keiner der zugelassenen Gruppen.";
        return null;
    }

    /// <summary>Rolle eines vom Anbieter verwalteten Kontos, null = keine passende Gruppe.</summary>
    internal static Guid? RoleFor(ProviderConfig c, ExternalIdentity who) => c.ByGroup ? c.Roles.FirstOrDefault(r => who.In(r.Group))?.Role : c.Role;

    /// <summary>Ein Benutzername, den Bastion annimmt, oder null.</summary>
    internal static string? NameFor(ExternalIdentity who)
    {
        foreach (var candidate in new[] { who.UserName, who.Mail, who.Name.Replace(' ', '.') })
        {
            var name = new string([.. candidate.Trim().Where(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' or '@')]);
            if (name.Length > 64 && name.IndexOf('@') is > 1 and <= 64 and var at) name = name[..at];
            if (UserService.IsValidUsername(name)) return name;
        }
        return null;
    }

    public async Task<SignInOutcome> FinishAsync(HttpContext http, PendingSignIn pending, ExternalIdentity who, CancellationToken ct)
    {
        var provider = await db.LoginProviders.FirstOrDefaultAsync(p => p.Id == pending.Provider, ct);
        if (provider is null || !provider.Enabled && pending.Mode != "test") return new(null, "Diesen Anbieter gibt es nicht mehr.");
        var config = ProviderStore.Read(provider);
        return pending.Mode switch
        {
            "test" => new(null, null, who, await VerdictAsync(provider, config, who, ct)),
            "link" => await LinkAsync(http, provider, config, pending, who, ct),
            _ => await LoginAsync(http, provider, config, pending, who, ct),
        };
    }

    private Task<LoginLinkEntity?> FindAsync(LoginProviderEntity provider, ExternalIdentity who, CancellationToken ct) => db.LoginLinks.FirstOrDefaultAsync(l => l.ProviderId == provider.Id && l.Subject == who.Subject, ct);

    /// <summary>Was bei einer echten Anmeldung geschähe.</summary>
    private async Task<string> VerdictAsync(LoginProviderEntity provider, ProviderConfig c, ExternalIdentity who, CancellationToken ct)
    {
        if (Refusal(c, who) is { } refusal) return $"Kein Zugang: {refusal}";
        var link = await FindAsync(provider, who, ct);
        async Task<string> Role() => RoleFor(c, who) is { } role && await db.Roles.Where(r => r.Id == role).Select(r => r.Name).FirstOrDefaultAsync(ct) is { } name ? $"Rolle „{name}“" : "keine passende Gruppe, also kein Zugang";
        if (link is not null) return $"Verbunden mit dem Benutzer „{await db.Users.Where(u => u.Id == link.UserId).Select(u => u.Username).FirstAsync(ct)}“" + (link.Managed ? $", {await Role()}." : ".");
        if (!c.Create) return "Dieses Konto ist noch mit keinem Benutzer verbunden, und Bastion legt hier keine neuen an.";
        return NameFor(who) is not { } fresh ? NoName : await TakenAsync(fresh, who, ct) is { } taken ? taken : $"Bastion würde den Benutzer „{fresh}“ anlegen, {await Role()}.";
    }

    private const string NoName = "Der Anbieter nennt keinen brauchbaren Benutzernamen.";

    private async Task<string?> TakenAsync(string name, ExternalIdentity who, CancellationToken ct)
    {
        var (normal, mail) = (UserService.Normalize(name), who.Mail.ToLowerInvariant());
        return await db.Users.AnyAsync(u => u.NormalizedUsername == normal || mail != "" && u.Email.ToLower() == mail, ct)
            ? "Es gibt schon einen Benutzer mit diesem Namen oder dieser E-Mail-Adresse. Melde dich dort normal an und verbinde beide unter „Mein Konto“." : null;
    }

    private async Task<SignInOutcome> LinkAsync(HttpContext http, LoginProviderEntity provider, ProviderConfig c, PendingSignIn pending, ExternalIdentity who, CancellationToken ct)
    {
        // Das Cookie der Anmeldung fehlt hier noch, der Browser kommt von einer fremden Seite. Wer angefangen hat, steht im Vorgang.
        if (pending.User is not { } id || await db.Users.FirstOrDefaultAsync(u => u.Id == id && !u.Disabled, ct) is not { } user) return new(null, "Die Anmeldung in Bastion ist inzwischen abgelaufen.");
        if (Refusal(c, who) is { } refusal) return new(null, refusal);
        var link = await FindAsync(provider, who, ct);
        if (link is not null && link.UserId != id) return new(null, "Dieses Konto ist schon mit einem anderen Benutzer verbunden.");
        if (link is null)
        {
            db.LoginLinks.Add(new() { Id = Guid.NewGuid(), ProviderId = provider.Id, UserId = id, Subject = who.Subject, Name = Label(who), CreatedUtc = time.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            await audit.WriteAsAsync(user.Id, user.Username, "account.sso.link", user, $"{provider.Name}: {Label(who)}");
        }
        return new("/account?tab=signin");
    }

    private static string Label(ExternalIdentity who) => Clip(who.Mail.Length > 0 ? who.Mail : who.UserName.Length > 0 ? who.UserName : who.Name.Length > 0 ? who.Name : who.Subject, 254);
    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    private async Task<SignInOutcome> LoginAsync(HttpContext http, LoginProviderEntity provider, ProviderConfig c, PendingSignIn pending, ExternalIdentity who, CancellationToken ct)
    {
        var by = $"Single Sign-on „{provider.Name}“";
        var link = await FindAsync(provider, who, ct);
        var user = link is null ? null : await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.Id == link.UserId, ct);

        async Task<SignInOutcome> No(string error, bool counts = false)
        {
            logger.LogWarning("Anmeldung über {Provider} abgelehnt: {Reason}", provider.Name, error);
            await log.WriteAsync(user?.Id, user?.Username ?? Label(who), "login.failed", user is null ? Label(who) : user, by, error: error, counts: counts);
            return new(null, error);
        }

        var refusal = Refusal(c, who);
        var role = refusal is null ? RoleFor(c, who) : null;
        if (refusal is null && role is null && (link is null ? c.Create : link.Managed)) refusal = "Zu deinen Gruppen gehört keine Rolle in Bastion.";
        if (refusal is not null)
        {
            // Wer beim Anbieter nicht mehr dazugehört, verliert auch seine offenen Anmeldungen.
            if (link is { Managed: true } && user is not null) { user.SecurityStamp = UserService.NewStamp(); await db.SaveChangesAsync(ct); }
            return await No(refusal);
        }
        if (link is null)
        {
            if (!c.Create) return await No("Dein Konto ist hier noch mit keinem Benutzer verbunden. Melde dich normal an und verbinde es unter „Mein Konto“, oder frag deinen Administrator.");
            if (NameFor(who) is not { } name) return await No(NoName);
            if (await TakenAsync(name, who, ct) is { } taken) return await No(taken);
            if (!await db.Roles.AnyAsync(r => r.Id == role, ct)) return await No("Die Rolle für neue Konten gibt es nicht mehr.");
            var now = time.GetUtcNow();
            user = new()
            {
                Id = Guid.NewGuid(), Username = name, NormalizedUsername = UserService.Normalize(name), DisplayName = Clip(Customers.Validation.Clean(who.Name, 200), 200), Email = Clip(who.Mail, 254),
                SecurityStamp = UserService.NewStamp(), CreatedUtc = now, PasswordChangedUtc = now, RoleId = role, RequireTwoFactor = twoFactor.ForNew && !c.TrustTwoFactor,
            };
            db.Users.Add(user);
            db.LoginLinks.Add(link = new() { Id = Guid.NewGuid(), ProviderId = provider.Id, UserId = user.Id, Subject = who.Subject, Name = Label(who), Managed = true, CreatedUtc = now });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { db.ChangeTracker.Clear(); user = null; return await No("Die Anmeldung kam zweimal gleichzeitig an. Bitte versuch es noch einmal."); }
            await audit.WriteAsAsync(user.Id, user.Username, "user.create", user, $"beim ersten Anmelden über {by}");
        }
        if (user is null) return await No("Diesen Benutzer gibt es nicht mehr.");
        if (user.Disabled) return await No("Dein Benutzer in Bastion ist deaktiviert.");
        if (user.LockedUntilUtc > time.GetUtcNow())
        {
            await log.WriteAsync(user.Id, user.Username, "login.locked", user, by, error: "Zu viele Fehlversuche");
            return new(null, UserService.LockedText(user));
        }
        if (link.Managed && user.RoleId != role)
        {
            var names = await db.Roles.AsNoTracking().Where(r => r.Id == role || r.Id == user.RoleId).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
            if (!names.ContainsKey(role!.Value)) return await No("Die Rolle für deine Gruppe gibt es nicht mehr.");
            var (before, userId) = (user.RoleId, user.Id);
            user.RoleId = role;
            if (await users.SaveKeepingAdminAsync(ct)) await audit.WriteAsAsync(user.Id, user.Username, "user.role", user, $"{(before is { } b ? names.GetValueOrDefault(b, "?") : "keine Rolle")} → {names[role.Value]}, laut {by}");
            else
            {
                // Der letzte Benutzer mit Vollzugriff behält ihn.
                logger.LogWarning("Rolle von {User} bleibt: Danach hätte niemand mehr Vollzugriff", user.Username);
                user = await db.Users.Include(u => u.Passkeys).FirstAsync(u => u.Id == userId, ct);
                link = (await FindAsync(provider, who, ct))!;
            }
        }
        if (link.Managed && who.Mail.Length > 0 && user.Email != who.Mail) user.Email = Clip(who.Mail, 254);
        (link.LastUsedUtc, link.Name) = (time.GetUtcNow(), Label(who));
        await db.SaveChangesAsync(ct);

        if (!c.TrustTwoFactor && UserService.HasTwoFactor(user))
        {
            var half = UserService.Principal(user, UserService.TwoFactorScheme);
            ((System.Security.Claims.ClaimsIdentity)half.Identity!).AddClaim(new(ProviderClaim, provider.Id.ToString()));
            await http.SignInAsync(UserService.TwoFactorScheme, half);
            return new("/login/2fa?returnUrl=" + Uri.EscapeDataString(pending.ReturnUrl));
        }
        await CompleteAsync(http, user, provider.Id, ct);
        await log.WriteAsync(user.Id, user.Username, "login", user, by);
        return new(pending.ReturnUrl);
    }

    /// <summary>Steht im Zwischenschritt, wenn nach dem Anbieter noch der zweite Faktor von Bastion kommt.</summary>
    internal const string ProviderClaim = "bastion:provider";

    /// <summary>Meldet an und merkt sich, dass der Anbieter funktioniert, wenn es jemand mit Vollzugriff war.</summary>
    public async Task CompleteAsync(HttpContext http, UserEntity user, Guid providerId, CancellationToken ct)
    {
        if (await db.LoginProviders.FirstOrDefaultAsync(p => p.Id == providerId && p.Enabled, ct) is not { } provider) throw new SignInException("Diesen Anbieter gibt es nicht mehr.");
        var config = ProviderStore.Read(provider);
        await users.SignInAsync(http, user, ct, new(provider.Id, config.TrustTwoFactor, config.Hours));
        if (!new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, user.Id, ct)).IsFullAccess) return;
        provider.ProvedUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(db, ct);
    }
}
