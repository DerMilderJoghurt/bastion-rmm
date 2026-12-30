using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Search;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using QRCoder;

namespace Bastion.Server.Pages.Account;

/// <summary>Eigenes Konto: Profil, Passwort, Authenticator-App, Passkeys und Wiederherstellungscodes.</summary>
public sealed class IndexModel(Bastion.Server.Workflows.WorkflowTelegram telegram, BastionDbContext db, UserService users, UserAccess access, WebAuthn webAuthn, AuditLog audit, SignOutSettings signOut, TwoFactorSettings twoFactor, LanguageStore languages, Bastion.Server.Demo.DemoMode demo, LoginSessions sessions, Bastion.Server.Branding.BrandSettings brand, AccessGuard guard, SignIn.ProviderStore providers, SignIn.SignInWays ways, TimeProvider time) : PageModel
{
    public UserEntity Me { get; private set; } = new();
    public string? RoleName { get; private set; }
    /// <summary>Verbundene Konten bei Anbietern und solche, die sich noch verbinden lassen (ab 0.113.0).</summary>
    public IReadOnlyList<(LoginLinkEntity Link, string Provider)> Links { get; private set; } = [];
    public IReadOnlyList<LoginProviderEntity> Linkable { get; private set; } = [];
    /// <summary>Freigaben über Telegram (ab 0.113.0): null = hier nicht zu haben.</summary>
    public (bool Linked, string Name, string? Code, string? Link)? Telegram { get; private set; }
    public string? Required { get; private set; }
    /// <summary>Die letzten Anmeldungen an diesem Konto, auch vergebliche (ab 0.89.0).</summary>
    public IReadOnlyList<LoginLog.Row> Logins { get; private set; } = [];

    [BindProperty] public string DisplayName { get; set; } = "";
    [BindProperty] public string Email { get; set; } = "";
    [BindProperty] public int PageSize { get; set; } = PageSizes.Default;
    [BindProperty] public bool RunNotices { get; set; }
    [BindProperty] public bool LongTables { get; set; }
    [BindProperty] public bool OneRowTabs { get; set; }

    /// <summary>Einrichtung der Authenticator-App läuft: QR-Code und Geheimnis.</summary>
    public string? TotpQrSvg { get; private set; }
    public string? TotpSecret { get; private set; }

    /// <summary>Gerade erzeugte Wiederherstellungscodes, werden nur einmal angezeigt.</summary>
    public IReadOnlyList<string>? NewRecoveryCodes { get; private set; }

    public string? Error { get; private set; }
    public string? ErrorSection { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(string? required, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        Required = required is "password" or "2fa" ? required : null;
        ShowProfile();
        if (Me.TotpSecretProtected is not null && !Me.TotpEnabled) ShowTotpSetup();
        return Page();
    }

    public async Task<IActionResult> OnPostProfileAsync(CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var changed = new List<string>();
        if (Me.DisplayName != Validation.Clean(DisplayName, 200)) changed.Add("Anzeigename");
        if (Me.Email != Validation.Clean(Email, 254)) changed.Add("E-Mail");
        Me.DisplayName = Validation.Clean(DisplayName, 200);
        Me.Email = Validation.Clean(Email, 254);
        await db.SaveChangesAsync(ct);
        if (changed.Count > 0) await audit.WriteAsync("account.profile", Me, string.Join(", ", changed), ct);
        Message = "Profil gespeichert. Der Anzeigename gilt ab der nächsten Anmeldung überall.";
        return RedirectToPage(new { tab = "profile" });
    }

    /// <summary>Tabellen, Reiter und Meldungen (bis 0.97.2 Teil des Profils).</summary>
    public async Task<IActionResult> OnPostDisplayAsync(CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var changed = new List<string>();
        if (Me.PageSize != PageSizes.Clean(PageSize)) changed.Add($"{PageSizes.Clean(PageSize)} Einträge pro Seite");
        if (Me.LongTables != LongTables) changed.Add(LongTables ? "Tabellen in voller Länge" : "Tabellen bis zum Bildschirmrand");
        if (Me.OneRowTabs != OneRowTabs) changed.Add(OneRowTabs ? "Alle Reiter anzeigen: an" : "Alle Reiter anzeigen: aus");
        if (Me.QuietRuns == RunNotices) changed.Add(RunNotices ? "Meldung nach Checks von Hand: an" : "Meldung nach Checks von Hand: aus");
        (Me.PageSize, Me.LongTables, Me.OneRowTabs, Me.QuietRuns) = (PageSizes.Clean(PageSize), LongTables, OneRowTabs, !RunNotices);
        await db.SaveChangesAsync(ct);
        if (changed.Count > 0) await audit.WriteAsync("account.profile", Me, string.Join(", ", changed), ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { tab = "display" });
    }

    // ---- Suche (ab 0.76.1) ----
    /// <summary>Bereiche der Suche, die der Benutzer sehen darf.</summary>
    public IReadOnlyList<SearchArea> SearchAreas { get; private set; } = [];

    public async Task<IActionResult> OnPostSearchAsync(string[] normal, string[] menu, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var rights = await access.GetAsync(ct);
        (Me.SearchHidden, Me.SlashHidden) = (Search.SearchAreas.Off(Search.SearchAreas.All.Where(a => a.Normal), normal, rights, Me.SearchHidden), Search.SearchAreas.Off(Search.SearchAreas.All, menu, rights, Me.SlashHidden));
        await db.SaveChangesAsync(ct);
        Message = "Gespeichert.";
        return RedirectToPage(null, null, null, "search");
    }

    // ---- Sprache (ab 0.73.0) ----
    public LanguageStore Languages => languages;
    /// <summary>In der Demo teilen sich alle Besucher ein Konto, dort gilt die Wahl nur für den eigenen Browser.</summary>
    public string? MyLanguage => demo.Enabled ? languages.Find(Request.Cookies[LanguageStore.Cookie])?.Code : Me.Language;

    public async Task<IActionResult> OnPostLanguageAsync(string? language, string? dates, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (string.IsNullOrEmpty(language)) language = null;
        if (string.IsNullOrEmpty(dates)) dates = null;
        if (language is not null && languages.Find(language) is null || dates is not null && DateStyle.All.All(d => d.Key != dates)) return BadRequest();
        if (!demo.Enabled && (Me.Language != language || Me.DateFormat != dates))
        {
            (Me.Language, Me.DateFormat) = (language, dates);
            await db.SaveChangesAsync(ct);
            languages.SetUser(Me.Id, language, dates);
            await audit.WriteAsync("account.profile", Me, $"Sprache: {(languages.Find(language)?.Name ?? "Vorgabe")}", ct);
        }
        if (languages.Find(language) is { } own) LanguageStore.Remember(HttpContext, own); else Response.Cookies.Delete(LanguageStore.Cookie);
        Message = "Gespeichert.";
        return RedirectToPage(null, null, "language");
    }

    public RemotePrefs Remote => RemotePrefs.Parse(Me.RemotePrefsJson) ?? new();

    public async Task<IActionResult> OnPostRemoteAsync(RemotePrefs remote, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var json = remote.Clean().KeepOthers(Remote).ToJson();
        if (Me.RemotePrefsJson != json)
        {
            Me.RemotePrefsJson = json;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("account.profile", Me, "Einstellungen der Fernwartung", ct);
        }
        Message = "Gespeichert. Gilt ab der nächsten Fernwartung.";
        return RedirectToPage(null, null, "remote");
    }

    // ---- Automatisch abmelden (ab 0.70.3) ----
    public SignOutRule Given => signOut.Current;
    /// <summary>Was für diesen Benutzer gilt, Vorgabe und eigene Regel zusammen.</summary>
    public SignOutRule MySignOut => Given.With(SignOutRule.Parse(Me.SignOutJson));
    public IReadOnlyList<LoginSession> Sessions => sessions.Of(Me.Id);
    public Guid? CurrentSession => UserService.SessionOf(HttpContext, sessions)?.Id;

    public async Task<IActionResult> OnPostSignOutAsync(bool close, bool lockPc, int minutes, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (!SignOutRule.Valid(minutes)) return BadRequest();
        // Nur das Eigene merken: Wird die Vorgabe später gelockert, bleibt nichts davon hängen.
        var own = new SignOutRule { Close = close && !Given.Close, Lock = lockPc && !Given.Lock, Minutes = minutes == Given.Minutes ? 0 : minutes };
        var json = own == new SignOutRule { Minutes = 0 } ? null : own.ToJson();
        if (json != Me.SignOutJson)
        {
            Me.SignOutJson = json;
            await db.SaveChangesAsync(ct);
            sessions.SetOwn(Me.Id, SignOutRule.Parse(json));
            await audit.WriteAsync("account.signout", Me, MySignOut.Summary, ct);
        }
        Message = "Gespeichert. Gilt sofort in allen Browsern, in denen du angemeldet bist.";
        return RedirectToPage(null, null, "signout");
    }

    /// <param name="session">null = alle anderen.</param>
    public async Task<IActionResult> OnPostEndSessionAsync(Guid? session, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var ended = session is null ? sessions.EndAll(Me.Id, CurrentSession, SignOutReasons.Revoked)
            : sessions.Find(session) is { } one && one.UserId == Me.Id && one.Id != CurrentSession && sessions.End(one, SignOutReasons.Revoked) ? 1 : 0;
        if (ended > 0) await audit.WriteAsync("logout.revoke", Me, session is null ? $"{ended} andere {(ended == 1 ? "Anmeldung" : "Anmeldungen")}" : sessions.Find(session)!.Browser, ct);
        Message = ended == 1 ? "Der andere Browser ist abgemeldet." : $"{ended} andere Browser sind abgemeldet.";
        return RedirectToPage(null, null, "sessions");
    }

    /// <summary>Wo Fernwartung, Shell, Dateien und die anderen Werkzeuge aufgehen (ab 0.67.0).</summary>
    public async Task<IActionResult> OnPostOpenAsync(RemotePrefs places, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var json = Remote.WithPlaces(places).Clean().ToJson();
        if (Me.RemotePrefsJson != json)
        {
            Me.RemotePrefsJson = json;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("account.profile", Me, "Tab, Fenster oder Overlay", ct);
        }
        Message = "Gespeichert. Schon offene Seiten übernehmen es beim nächsten Laden.";
        return RedirectToPage(null, null, "open");
    }

    /// <summary>Verknüpft oder trennt das eigene Telegram für Freigaben in Workflows.</summary>
    public async Task<IActionResult> OnPostTelegramAsync(bool on, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (Telegram is null) return RedirectToPage(new { tab = "signin" });
        if (on)
        {
            var (code, link) = await telegram.CodeAsync(Me.Id, ct);
            (TempData["TelegramCode"], TempData["TelegramLink"]) = (code, link ?? "");
        }
        else
        {
            await db.TelegramAsks.Where(a => a.UserId == Me.Id).ExecuteDeleteAsync(ct);
            await db.TelegramLinks.Where(l => l.UserId == Me.Id).ExecuteDeleteAsync(ct);
            await audit.WriteAsync("account.telegram", Me, "getrennt", ct);
            Message = "Verknüpfung getrennt.";
        }
        return RedirectToPage(null, null, new { tab = "signin" }, "telegram");
    }

    /// <summary>Trennt ein Konto beim Anbieter. Der letzte Weg hinein bleibt.</summary>
    public async Task<IActionResult> OnPostUnlinkAsync(Guid link, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (await db.LoginLinks.FirstOrDefaultAsync(l => l.Id == link && l.UserId == Me.Id, ct) is not { } row) return RedirectToPage(new { tab = "signin" });
        if (!ways.Local(Me) && await db.LoginLinks.CountAsync(l => l.UserId == Me.Id, ct) == 1) return Fail("sso", "Das ist dein einziger Weg in Bastion.");
        db.LoginLinks.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("account.sso.unlink", Me, $"{providers.Find(row.ProviderId)?.Name}: {row.Name}", ct);
        Message = "Verbindung getrennt.";
        return RedirectToPage(new { tab = "signin" });
    }

    public async Task<IActionResult> OnPostPasswordAsync(string? current, string? password, string? password2, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        // Ein Kennwort wäre hier ein Weg am Anbieter vorbei. Vergeben kann es nur, wer Benutzer verwaltet.
        if (Me.PasswordHash.Length == 0) return Fail("password", "Dein Konto meldet sich über Single Sign-on an und hat kein Passwort.");
        var error = !users.VerifyPassword(Me, current) ? "Das aktuelle Passwort stimmt nicht."
            : password != password2 ? "Die neuen Passwörter stimmen nicht überein."
            : current == password ? "Das neue Passwort muss sich vom alten unterscheiden."
            : PasswordPolicy.Check(password, Me.Username);
        if (error is not null)
        {
            await audit.WriteAsync("account.password", Me, ct: ct, error: error);
            return Fail("password", error);
        }

        users.SetPassword(Me, password!);
        Me.MustChangePassword = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("account.password", Me, ct: ct);
        // Neuer Sicherheitsstempel: alle anderen Sitzungen enden, diese hier bleibt angemeldet.
        await users.SignInAsync(HttpContext, Me, ct);
        Message = "Passwort geändert. Andere Sitzungen wurden abgemeldet.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTotpStartAsync(CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (Me.TotpEnabled) return RedirectToPage();
        Me.TotpSecretProtected = users.ProtectTotp(Totp.NewSecret());
        await db.SaveChangesAsync(ct);
        return RedirectToPage(null, null, "totp");
    }

    public async Task<IActionResult> OnPostTotpConfirmAsync(string? code, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (Me.TotpEnabled || Me.TotpSecretProtected is null) return RedirectToPage();
        if (!users.CheckTotp(Me, code))
        {
            ShowTotpSetup();
            return Fail("totp", "Der Code stimmt nicht. Uhrzeit von Handy und Server prüfen und den aktuellen Code eingeben.");
        }
        Me.TotpEnabled = true;
        var codes = EnsureRecoveryCodes();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("account.totp.enable", Me, ct: ct);
        Message = "Authenticator-App eingerichtet. Ab jetzt fragt Bastion bei der Anmeldung nach dem Code.";
        return await ShowCodesOrRedirectAsync(codes, ct);
    }

    public async Task<IActionResult> OnPostTotpCancelAsync(CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (!Me.TotpEnabled) Me.TotpSecretProtected = null;
        await db.SaveChangesAsync(ct);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTotpDisableAsync(string? current, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (users.Confirm(Me, current, HttpContext) is { } wrong) return Fail("totp", wrong);
        if (twoFactor.Applies(Me) && Me.Passkeys.Count == 0)
            return Fail("totp", "Für dein Konto ist 2FA Pflicht. Richte erst einen Passkey ein, dann kannst du die App entfernen.");
        Me.TotpEnabled = false;
        Me.TotpSecretProtected = null;
        if (Me.Passkeys.Count == 0) Me.RecoveryCodeHashes = [];
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("account.totp.disable", Me, ct: ct);
        Message = "Authenticator-App entfernt.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostPasskeyOptionsAsync(CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var (requestId, options) = webAuthn.BeginRegistration(Me.Id, Me.Username, Me.DisplayName,
            Me.Passkeys.Select(p => p.CredentialId), webAuthn.RpIdOf(Request));
        return new JsonResult(new { requestId, options });
    }

    public sealed record RegistrationInput(string RequestId, string? Name, string ClientDataJson, string AttestationObject);

    public async Task<IActionResult> OnPostPasskeyAddAsync([FromBody] RegistrationInput input, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var result = webAuthn.FinishRegistration(input.RequestId, Me.Id, input.ClientDataJson, input.AttestationObject, WebAuthn.OriginCheck(Request));
        if (result is null)
            return new JsonResult(new { ok = false, error = "Der Passkey konnte nicht geprüft werden. Unterstützt werden ES256, EdDSA und RS256." });
        if (await db.Passkeys.AnyAsync(p => p.CredentialId == result.CredentialId, ct))
            return new JsonResult(new { ok = false, error = "Dieser Passkey ist bereits hinterlegt." });

        var name = Validation.Clean(input.Name, 100);
        db.Passkeys.Add(new PasskeyEntity
        {
            Id = Guid.CreateVersion7(),
            UserId = Me.Id,
            CredentialId = result.CredentialId,
            PublicKey = result.PublicKey,
            SignCount = result.SignCount,
            Name = name.Length > 0 ? name : $"Passkey {Me.Passkeys.Count + 1}",
            CreatedUtc = time.GetUtcNow(),
        });
        var codes = EnsureRecoveryCodes();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("account.passkey.add", Me, name, ct);
        Message = "Passkey hinzugefügt. Ab jetzt kannst du die Anmeldung damit bestätigen.";
        if (codes is not null) TempData["RecoveryCodes"] = string.Join(' ', codes);
        return new JsonResult(new { ok = true });
    }

    public async Task<IActionResult> OnPostPasskeyRemoveAsync(Guid passkeyId, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        var passkey = Me.Passkeys.FirstOrDefault(p => p.Id == passkeyId);
        if (passkey is null) return RedirectToPage();
        if (twoFactor.Applies(Me) && !Me.TotpEnabled && Me.Passkeys.Count == 1)
            return Fail("passkeys", "Für dein Konto ist 2FA Pflicht. Das ist dein letzter zweiter Faktor.");
        db.Passkeys.Remove(passkey);
        if (!Me.TotpEnabled && Me.Passkeys.Count == 1) Me.RecoveryCodeHashes = [];
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("account.passkey.remove", Me, passkey.Name, ct);
        Message = $"Passkey „{passkey.Name}“ entfernt.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRecoveryAsync(string? current, CancellationToken ct)
    {
        if (!await LoadAsync(ct)) return Forbid();
        if (!UserService.HasTwoFactor(Me)) return RedirectToPage();
        if (users.Confirm(Me, current, HttpContext) is { } wrong) return Fail("recovery", wrong);
        var codes = RecoveryCodes.Generate();
        Me.RecoveryCodeHashes = codes.Select(RecoveryCodes.Hash).ToArray();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("account.recovery", Me, ct: ct);
        return await ShowCodesOrRedirectAsync(codes, ct);
    }

    // ------------------------------------------------------------------

    private List<string>? EnsureRecoveryCodes()
    {
        if (Me.RecoveryCodeHashes.Length > 0) return null;
        var codes = RecoveryCodes.Generate();
        Me.RecoveryCodeHashes = codes.Select(RecoveryCodes.Hash).ToArray();
        return codes;
    }

    private async Task<IActionResult> ShowCodesOrRedirectAsync(List<string>? codes, CancellationToken ct)
    {
        if (codes is null) return RedirectToPage();
        // Direkt in der Antwort zeigen, nicht speichern: nur jetzt sichtbar.
        await LoadAsync(ct);
        ShowProfile();
        NewRecoveryCodes = codes;
        Response.Headers.CacheControl = "no-store";
        return Page();
    }

    private IActionResult Fail(string section, string error)
    {
        Error = error;
        ErrorSection = section;
        ShowProfile();
        return Page();
    }

    private void ShowProfile() => (DisplayName, Email, PageSize, RunNotices, LongTables, OneRowTabs) = (Me.DisplayName, Me.Email, Me.PageSize, !Me.QuietRuns, Me.LongTables, Me.OneRowTabs);

    private void ShowTotpSetup()
    {
        var secret = users.UnprotectTotp(Me);
        if (secret is null) return;
        var uri = Totp.Uri($"{brand.Name} ({Request.Host.Host})", Me.Username, secret);
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        TotpQrSvg = new SvgQRCode(data).GetGraphic(5);
        TotpSecret = Totp.Grouped(secret);
        Response.Headers.CacheControl = "no-store";
    }

    private async Task<bool> LoadAsync(CancellationToken ct)
    {
        var id = access.UserId;
        var me = id is null ? null : await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.Id == id, ct);
        if (me is null) return false;
        Me = me;
        var rights = await access.GetAsync(ct);
        SearchAreas = Search.SearchAreas.All.Where(a => a.May(rights)).ToList();
        RoleName = await db.Roles.Where(r => r.Id == me.RoleId).Select(r => r.Name).FirstOrDefaultAsync(ct);
        var links = await db.LoginLinks.AsNoTracking().Where(l => l.UserId == me.Id).OrderBy(l => l.CreatedUtc).ToListAsync(ct);
        Links = links.Select(l => (l, providers.Find(l.ProviderId)?.Name ?? "")).ToList();
        Linkable = demo.Enabled ? [] : providers.Active.Where(p => links.All(l => l.ProviderId != p.Id)).ToList();
        Logins = await LoginLog.ReadAsync(db.LoginAttempts.Where(a => a.UserId == me.Id), guard, 10, ct);
        var chat = await db.TelegramLinks.AsNoTracking().Where(l => l.UserId == me.Id).Select(l => l.Name).FirstOrDefaultAsync(ct);
        if (chat is not null || telegram.On && rights.HasAny(Permissions.WorkflowsApprove))
            Telegram = (chat is not null, chat ?? "", HttpMethods.IsGet(Request.Method) ? TempData["TelegramCode"] as string : null, HttpMethods.IsGet(Request.Method) && TempData["TelegramLink"] is string { Length: > 0 } open ? open : null);
        if (TempData.Peek("RecoveryCodes") is string stored && NewRecoveryCodes is null)
        {
            NewRecoveryCodes = stored.Split(' ');
            TempData.Remove("RecoveryCodes");
        }
        return true;
    }
}
