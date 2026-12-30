using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Warum eine Anmeldung endet.</summary>
public static class SignOutReasons
{
    public const string Manual = "manual", Idle = "idle", Close = "close", Lock = "lock", Revoked = "revoked", Changed = "changed", Blocked = "blocked", Renew = "renew";

    /// <summary>Für den Activity Feed.</summary>
    public static string Feed(string reason, SignOutRule rule) => reason switch
    {
        Idle => $"{rule.TimeText} ohne Eingabe", Close => "Bastion war in keinem Tab mehr geöffnet", Lock => "PC wurde gesperrt",
        Blocked => "Adresse nicht mehr erlaubt", Changed => "Passwort, Zwei-Faktor-Anmeldung oder Konto geändert", Renew => "Zeit für Single Sign-on abgelaufen", _ => "",
    };

    /// <summary>Für die Anmeldeseite; null = nichts dazu sagen.</summary>
    public static string? Login(string? reason) => reason switch
    {
        Idle => "Du warst länger nicht aktiv, deshalb hat Bastion dich abgemeldet.",
        Close => "Bastion war in keinem Tab mehr geöffnet, deshalb bist du abgemeldet.",
        Lock => "Dein PC wurde gesperrt, deshalb hat Bastion dich abgemeldet.",
        Revoked => "Diese Anmeldung wurde beendet.",
        Renew => "Deine Zeit ist abgelaufen. Bitte melde dich beim Anbieter neu an.",
        "sso" => "Diese Anmeldung ist abgelaufen oder wurde in einem anderen Browser begonnen. Bitte fang noch einmal an.",
        "reset" => "Dein neues Kennwort gilt. Melde dich jetzt damit an.",
        "restored" => "Die Sicherung ist eingespielt. Melde dich mit einem Benutzer und dem Kennwort aus der Sicherung an.",
        "updated" => "Bastion ist wieder da. Ob das Update geklappt hat, steht nach dem Anmelden unter Wartung.",
        "restarted" => "Bastion ist neu gestartet. Bitte melde dich wieder an.",
        Changed => "Dein Passwort oder dein Konto hat sich geändert. Bitte melde dich neu an.",
        _ => null,
    };
}

/// <summary>Angemeldet über einen Anbieter (ab 0.113.0).</summary>
/// <param name="TrustTwoFactor">Er hat den zweiten Faktor schon geprüft.</param>
/// <param name="Hours">Danach muss man sich dort neu anmelden, 0 = nie.</param>
public sealed record ExternalLogin(Guid Provider, bool TrustTwoFactor, int Hours);

/// <summary>Ein angemeldeter Browser. Mehrere Tabs und Fenster gehören zur selben Anmeldung.</summary>
public sealed class LoginSession(Guid id, Guid userId, string userName, DateTimeOffset now)
{
    public Guid Id { get; } = id;
    public Guid UserId { get; } = userId;
    public string UserName { get; internal set; } = userName;
    public DateTimeOffset CreatedUtc { get; } = now;
    public string Ip { get; internal set; } = "";
    public string Browser { get; internal set; } = "";
    public DateTimeOffset LastInputUtc { get; internal set; } = now;
    public DateTimeOffset LastSeenUtc { get; internal set; } = now;
    public string? Ended { get; internal set; }
    public DateTimeOffset EndedUtc { get; internal set; }

    public ExternalLogin? External { get; internal set; }

    /// <summary>Laufende Anfragen, die eine Datei hochladen.</summary>
    internal int Uploads;
    internal string Stamp { get; set; } = "";
    internal SignOutRule? Own { get; set; }
    /// <summary>Offene Tabs mit ihrem letzten Lebenszeichen.</summary>
    internal Dictionary<string, DateTimeOffset> Tabs { get; } = [];
    /// <summary>Seit wann sich der letzte Tab verabschiedet hat.</summary>
    internal DateTimeOffset? LeftUtc { get; set; }
}

/// <summary>
/// Alle Anmeldungen dieses Starts von Bastion (ab 0.70.3). Im Speicher genügt: Nach einem Neustart meldet sich ohnehin jeder neu an
/// (<see cref="UserService.Run"/>). Von hier aus lässt sich eine Anmeldung sofort beenden, auch ihre Fernwartungen.
/// </summary>
public sealed class LoginSessions(SignOutSettings settings, RemoteSessionStore remotes, TimeProvider time)
{
    /// <summary>So lange darf nach dem Schließen des letzten Tabs keiner offen sein. Neuladen und Weiterklicken dauern nie so lange.</summary>
    public static readonly TimeSpan CloseAfter = TimeSpan.FromMinutes(2);
    /// <summary>Der Browser hat sich nicht verabschiedet: Absturz, Standby, Netz weg oder ein schlafen gelegter Tab.</summary>
    public static readonly TimeSpan SilentAfter = TimeSpan.FromMinutes(30);
    internal static readonly TimeSpan BusyGrace = TimeSpan.FromHours(2);
    private const int MaxTabs = 200;

    private readonly ConcurrentDictionary<Guid, LoginSession> _sessions = new();

    public SignOutRule RuleOf(LoginSession session) => settings.Current.With(session.Own);

    public LoginSession Start(Guid? existing, UserEntity user, string ip, string browser, ExternalLogin? external = null)
    {
        var now = time.GetUtcNow();
        // Nach einem geänderten Passwort bleibt derselbe Browser dieselbe Anmeldung.
        if (external is not null || existing is not { } id || !_sessions.TryGetValue(id, out var session) || session.UserId != user.Id || session.Ended is not null)
            _sessions[(session = new(Guid.NewGuid(), user.Id, user.Username, now) { External = external }).Id] = session;
        lock (session)
        {
            (session.Stamp, session.Own) = (user.SecurityStamp, SignOutRule.Parse(user.SignOutJson));
            (session.Ip, session.Browser) = (ip, browser);
            (session.LastInputUtc, session.LastSeenUtc, session.LeftUtc) = (now, now, null);
        }
        return session;
    }

    public LoginSession? Find(Guid? id) => id is { } key ? _sessions.GetValueOrDefault(key) : null;
    public IReadOnlyList<LoginSession> Of(Guid user) => [.. _sessions.Values.Where(s => s.UserId == user && s.Ended is null).OrderByDescending(s => s.LastSeenUtc)];

    /// <summary>Irgendeine Anfrage des Browsers kam an.</summary>
    public void Seen(LoginSession session) { lock (session) session.LastSeenUtc = time.GetUtcNow(); }

    /// <summary>Lebenszeichen eines Tabs.</summary>
    /// <param name="idle">Seit so vielen Sekunden gab es dort keine Eingabe; null = nichts Neues dazu.</param>
    /// <param name="bye">Der Tab wird gerade geschlossen oder neu geladen.</param>
    /// <returns>Sekunden bis zum Abmelden ohne Eingabe; null = nie oder gerade nicht.</returns>
    public double? Alive(LoginSession session, string tab, double? idle, bool bye)
    {
        var now = time.GetUtcNow();
        lock (session)
        {
            session.LastSeenUtc = now;
            if (idle is { } seconds && double.IsFinite(seconds))
            {
                var at = now - TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 40_000_000));
                if (at > session.LastInputUtc) session.LastInputUtc = at;
            }
            if (bye) { if (session.Tabs.Remove(tab) && session.Tabs.Count == 0) session.LeftUtc = now; }
            else if (session.Tabs.ContainsKey(tab) || session.Tabs.Count < MaxTabs) { session.Tabs[tab] = now; session.LeftUtc = null; }
        }
        if (RuleOf(session) is { Unlimited: false } rule && !Busy(session, now)) return Math.Max(0, (session.LastInputUtc + TimeSpan.FromMinutes(rule.Minutes) - now).TotalSeconds);
        return null;
    }

    /// <summary>Fernwartung, Shell, Konsole oder Tunnel offen, oder es werden gerade Dateien übertragen.</summary>
    private bool Busy(LoginSession session, DateTimeOffset now) => remotes.WorksFor(session.Id, now) || Volatile.Read(ref session.Uploads) > 0;

    /// <summary>Weshalb die Anmeldung jetzt enden muss; null = sie läuft weiter.</summary>
    internal string? Due(LoginSession session)
    {
        var (now, rule) = (time.GetUtcNow(), RuleOf(session));
        lock (session)
        {
            // Eine laufende Fernwartung bekommt noch etwas Zeit, aber nicht beliebig viel.
            if (session.External is { Hours: > 0 } external && now - session.CreatedUtc - TimeSpan.FromHours(external.Hours) is var over && over >= (Busy(session, now) ? BusyGrace : TimeSpan.Zero)) return SignOutReasons.Renew;
            if (Busy(session, now)) { session.LastInputUtc = now; return null; }
            if (!rule.Unlimited && now - session.LastInputUtc >= TimeSpan.FromMinutes(rule.Minutes)) return SignOutReasons.Idle;
            if (!rule.Close) return null;
            foreach (var old in session.Tabs.Where(t => now - t.Value >= SilentAfter).Select(t => t.Key).ToList()) session.Tabs.Remove(old);
            if (session.Tabs.Count > 0) return null;
            var quiet = now - (session.LeftUtc > session.LastSeenUtc ? session.LeftUtc.Value : session.LastSeenUtc);
            return quiet >= (session.LeftUtc is null ? SilentAfter : CloseAfter) ? SignOutReasons.Close : null;
        }
    }

    /// <returns>false: Sie war schon beendet.</returns>
    public bool End(LoginSession session, string reason)
    {
        lock (session)
        {
            if (session.Ended is not null) return false;
            (session.Ended, session.EndedUtc) = (reason, time.GetUtcNow());
        }
        remotes.EndFor(session.Id);
        return true;
    }

    public int EndAll(Guid user, Guid? except, string reason) => Of(user).Count(s => s.Id != except && End(s, reason));

    /// <summary>Eine neue eigene Regel gilt sofort auch dort, wo der Benutzer schon angemeldet ist.</summary>
    public void SetOwn(Guid user, SignOutRule? rule) { foreach (var s in Of(user)) s.Own = rule; }

    /// <summary>Neuer Benutzername. Angemeldet bleibt er überall.</summary>
    public void Rename(Guid user, string name) { foreach (var s in Of(user)) s.UserName = name; }

    internal IReadOnlyCollection<LoginSession> Open()
    {
        // Beendete noch einen Tag behalten: Ein Tab, der so lange geschlafen hat, erfährt dann noch den Grund.
        foreach (var s in _sessions.Values.Where(s => s.Ended is not null && time.GetUtcNow() - s.EndedUtc > TimeSpan.FromDays(1))) _sessions.TryRemove(s.Id, out _);
        return [.. _sessions.Values.Where(s => s.Ended is null)];
    }

    /// <summary>„Chrome auf Windows“ aus der Kennung des Browsers.</summary>
    internal static string BrowserName(string agent)
    {
        bool Has(string t) => agent.Contains(t, StringComparison.OrdinalIgnoreCase);
        var name = Has("Edg/") || Has("EdgA/") || Has("EdgiOS/") ? "Edge" : Has("OPR/") ? "Opera" : Has("Firefox/") || Has("FxiOS/") ? "Firefox" : Has("Chrome/") || Has("CriOS/") ? "Chrome" : Has("Safari/") ? "Safari" : "Browser";
        var system = Has("Windows") ? "Windows" : Has("Android") ? "Android" : Has("iPhone") || Has("iPad") ? "iOS" : Has("Mac OS X") ? "Mac" : Has("Linux") ? "Linux" : null;
        return system is null ? name : $"{name} auf {system}";
    }
}

/// <summary>Beendet Anmeldungen, sobald eine Regel es verlangt.</summary>
public sealed class SignOutWatcher(LoginSessions sessions, IServiceScopeFactory scopes, ILogger<SignOutWatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await RunAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Automatisches Abmelden: Prüfung fehlgeschlagen"); }
        }
    }

    internal async Task RunAsync(CancellationToken ct)
    {
        var open = sessions.Open();
        if (open.Count == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var ids = open.Select(s => s.UserId).Distinct().ToList();
        var stamps = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && !u.Disabled).ToDictionaryAsync(u => u.Id, u => u.SecurityStamp, ct);
        foreach (var session in open)
        {
            var reason = stamps.GetValueOrDefault(session.UserId) != session.Stamp ? SignOutReasons.Changed : sessions.Due(session);
            if (reason is not null) await EndAsync(sessions, session, reason, scope.ServiceProvider.GetRequiredService<AuditLog>());
        }
    }

    internal static async Task EndAsync(LoginSessions sessions, LoginSession session, string reason, AuditLog audit)
    {
        if (!sessions.End(session, reason)) return;
        await audit.WriteAsAsync(session.UserId, session.UserName, "logout.auto", new AuditTarget("user", session.UserName) { Id = session.UserId }, $"{SignOutReasons.Feed(reason, sessions.RuleOf(session))} · {session.Browser}", ip: session.Ip);
    }
}

public static class SessionEndpoints
{
    private sealed record Sign(string? Tab, double? Idle, bool Bye, string? Reason);

    public static void MapSessions(this IEndpointRouteBuilder app)
    {
        // Offene Seiten fragen hier, ob ihre Anmeldung noch gilt (session.js).
        app.MapGet("/api/session", (HttpContext http) => http.User.Identity?.IsAuthenticated == true ? Results.NoContent() : Gone(http)).AllowAnonymous();
        app.MapPost("/api/session/alive", async (HttpContext http, LoginSessions sessions) =>
        {
            if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (UserService.SessionOf(http, sessions) is not { } session) return Gone(http);
            if (await ReadAsync(http) is not { Tab: { Length: > 0 and <= 40 } tab } sign) return Results.BadRequest();
            var left = sessions.Alive(session, tab, sign.Idle, sign.Bye);
            return Results.Json(new { left, watchLock = sessions.RuleOf(session).Lock });
        }).AllowAnonymous();
        app.MapPost("/api/session/lock", async (HttpContext http, LoginSessions sessions, AuditLog audit) =>
        {
            if (!RelayEndpoints.IsSameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (UserService.SessionOf(http, sessions) is not { } session) return Gone(http);
            if (!sessions.RuleOf(session).Lock) return Results.NoContent();
            await SignOutWatcher.EndAsync(sessions, session, SignOutReasons.Lock, audit);
            return Results.Json(new { reason = SignOutReasons.Lock }, statusCode: StatusCodes.Status401Unauthorized);
        }).AllowAnonymous();
    }

    private static IResult Gone(HttpContext http) => Results.Json(new { reason = http.Items[UserService.EndedReason] as string }, statusCode: StatusCodes.Status401Unauthorized);

    /// <summary>sendBeacon schickt reinen Text, deshalb von Hand.</summary>
    private static async Task<Sign?> ReadAsync(HttpContext http)
    {
        if (http.Request.ContentLength is not (> 0 and <= 1000)) return null;
        try { return await JsonSerializer.DeserializeAsync<Sign>(http.Request.Body, JsonSerializerOptions.Web, http.RequestAborted); }
        catch (JsonException) { return null; }
    }
}
