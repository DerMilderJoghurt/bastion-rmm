using Bastion.Server.Agents;
using Bastion.Server.Api;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Settings;

/// <summary>Adressen der API und die API-Keys (ab 0.93.0).</summary>
[RequirePermission(Permissions.ApiManage, global: true)]
public sealed class ApiModel(BastionDbContext db, ApiKeys keys, UserAccess access, UserService users, WebAuthn webAuthn, LanguageStore languages, AuditLog audit, TimeProvider time, IOptions<BastionOptions> options) : PageModel
{
    /// <param name="Mine">Der Benutzer hat alle Rechte der Rolle. Nur dann darf er den Key ändern oder ansehen.</param>
    public sealed record Row(ApiKeyView Key, bool Mine);

    /// <summary>Was das Fenster zum Bearbeiten braucht.</summary>
    public sealed record EditRow(Guid Id, string Name, Guid Role, string? Expires, string Ips, string Language, bool Disabled, string? PauseFrom, string? PauseUntil, IReadOnlyList<ApiKeyWindow> Windows);

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public IReadOnlyList<RoleEntity> Roles { get; private set; } = [];
    public IReadOnlyList<Language> Languages => languages.All;
    public string Address { get; private set; } = "";
    public string McpAddress { get; private set; } = "";
    public bool HasTotp { get; private set; }
    public bool HasPasskey { get; private set; }
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var server = PublicServerUrl.Resolve(options, Request).Url;
        (Address, McpAddress) = (server + ApiEndpoints.Base, server + McpServer.Path);
        Roles = await keys.RolesAsync(ct);
        var mine = Roles.Select(r => r.Id).ToHashSet();
        Rows = [.. (await keys.ListAsync(ct)).Select(k => new Row(k, mine.Contains(k.RoleId)))];
        if (await MeAsync(ct) is { } me) (HasTotp, HasPasskey) = (me.TotpEnabled, me.Passkeys.Count > 0);
    }

    public static EditRow Edit(ApiKeyView k)
    {
        static string? Local(DateTimeOffset? t) => t?.ToLocalTime().ToString("yyyy-MM-ddTHH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return new(k.Id, k.Name, k.RoleId, ApiKeys.LastDay(k.ExpiresUtc)?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), string.Join(", ", k.AllowedIps), k.Language ?? "", k.Disabled, Local(k.PauseFromUtc), Local(k.PauseUntilUtc), k.Windows);
    }

    private JsonResult Answer(string? error, string? done = null, object? data = null)
    {
        Response.Headers.CacheControl = "no-store";
        if (error is null && done is not null) Message = done;
        return new JsonResult(error is null ? data ?? new { ok = true } : new { ok = false, error = Texts.Say(error) });
    }

    /// <summary>Der Key steht im Klartext nur in dieser Antwort.</summary>
    public async Task<IActionResult> OnPostCreateAsync([FromBody] ApiKeyInput input, CancellationToken ct)
    {
        var (key, secret, error) = await keys.CreateAsync(input, ct);
        return Answer(error, data: new { ok = true, name = key?.Name, secret });
    }

    public async Task<IActionResult> OnPostUpdateAsync(Guid id, [FromBody] ApiKeyInput input, CancellationToken ct)
        => await keys.FindAsync(id, ct) is not { } key ? NotFound() : Answer(await keys.UpdateAsync(key, input, ct), "API-Key gespeichert.");

    public async Task<IActionResult> OnPostRevokeAsync(Guid id, CancellationToken ct)
    {
        if (await keys.FindAsync(id, ct) is not { } key) return NotFound();
        Error = await keys.RevokeAsync(key, ct);
        if (Error is null) Message = "API-Key widerrufen. Programme mit diesem Key haben keinen Zugriff mehr.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await keys.FindAsync(id, ct) is not { } key) return NotFound();
        Error = await keys.DeleteAsync(key, ct);
        if (Error is null) Message = "API-Key entfernt.";
        return RedirectToPage();
    }

    // ---- Anzeigen: nur nach Bestätigung mit Passwort und zweitem Faktor oder Passkey ----
    private Task<UserEntity?> MeAsync(CancellationToken ct)
        => access.UserId is { } id ? db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.Id == id, ct) : Task.FromResult<UserEntity?>(null);

    /// <param name="wrong">Warum die Bestätigung nicht galt. Sie zählt dann wie eine falsche Anmeldung und sperrt das Konto nach zu vielen Versuchen.</param>
    private async Task<IActionResult> RevealAsync(Guid id, UserEntity me, string? wrong, CancellationToken ct)
    {
        if (await keys.FindAsync(id, ct) is not { } key) return NotFound();
        if (wrong is not null)
        {
            await users.RegisterFailureAsync(me, ct);
            await audit.WriteAsync("apikey.failed", new("apikey", key.Name) { Id = key.Id }, ct: ct, error: wrong);
            return Answer(wrong);
        }
        me.FailedLogins = 0;
        await db.SaveChangesAsync(ct);
        if (!await keys.CoversAsync(key.RoleId, ct)) return Answer("Der Key darf mehr als du. Ansehen kann ihn nur, wer alle Rechte seiner Rolle hat.");
        return await keys.RevealAsync(key, ct) is { } secret ? Answer(null, data: new { ok = true, name = key.Name, secret }) : Answer("Der Key lässt sich nicht mehr anzeigen.");
    }

    public sealed record Confirmation(string? Password, string? Code);

    public async Task<IActionResult> OnPostRevealAsync(Guid id, [FromBody] Confirmation input, CancellationToken ct)
    {
        if (await MeAsync(ct) is not { } me) return Forbid();
        if (me.LockedUntilUtc > time.GetUtcNow()) return Answer(UserService.LockedText(me));
        if (!users.VerifyPassword(me, input.Password)) return await RevealAsync(id, me, "Das Passwort stimmt nicht.", ct);
        if (me.TotpEnabled)
        {
            var code = input.Code?.Trim();
            if (!users.CheckTotp(me, code))
            {
                if (string.IsNullOrEmpty(code) || RecoveryCodes.Redeem(me.RecoveryCodeHashes, code) is not { } left) return await RevealAsync(id, me, "Der Code stimmt nicht.", ct);
                me.RecoveryCodeHashes = left;
            }
        }
        else if (me.Passkeys.Count > 0) return Answer("Dein Konto ist mit einem Passkey geschützt. Bestätige damit.");
        return await RevealAsync(id, me, null, ct);
    }

    public async Task<IActionResult> OnPostPasskeyOptionsAsync(CancellationToken ct)
    {
        if (await MeAsync(ct) is not { Passkeys.Count: > 0 } me) return Forbid();
        var (requestId, assertion) = webAuthn.BeginAssertion(me.Id, me.Passkeys.Select(p => p.CredentialId), webAuthn.RpIdOf(Request));
        return new JsonResult(new { requestId, options = assertion });
    }

    public async Task<IActionResult> OnPostPasskeyAsync(Guid id, [FromBody] LoginTwoFactorModel.AssertionInput input, CancellationToken ct)
    {
        if (await MeAsync(ct) is not { } me) return Forbid();
        if (me.LockedUntilUtc > time.GetUtcNow()) return Answer(UserService.LockedText(me));
        byte[] credential;
        try { credential = WebAuthn.FromB64(input.Id); } catch (FormatException) { return BadRequest(); }
        var passkey = me.Passkeys.FirstOrDefault(p => p.CredentialId.AsSpan().SequenceEqual(credential));
        var count = passkey is null ? null : webAuthn.FinishAssertion(input.RequestId, me.Id, passkey.PublicKey, passkey.SignCount, input.ClientDataJson, input.AuthenticatorData, input.Signature, WebAuthn.OriginCheck(Request));
        if (passkey is null || count is null) return await RevealAsync(id, me, "Der Passkey wurde nicht akzeptiert.", ct);
        (passkey.SignCount, passkey.LastUsedUtc) = (count.Value, time.GetUtcNow());
        return await RevealAsync(id, me, null, ct);
    }
}
