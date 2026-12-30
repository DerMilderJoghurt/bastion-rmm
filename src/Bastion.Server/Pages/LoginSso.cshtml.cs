using Bastion.Server.Data;
using Bastion.Server.SignIn;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace Bastion.Server.Pages;

/// <summary>Beginnt die Anmeldung bei einem Anbieter (ab 0.113.0). LDAP hat keine eigene Seite, dort fragt Bastion selbst nach Name und Kennwort.</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class LoginSsoModel(ProviderStore store, SignInStates states, OidcClient oidc, SamlClient saml, LdapClient ldap, LoginLog log, UserAccess access, Demo.DemoMode demo, ILogger<LoginSsoModel> logger) : PageModel
{
    public LoginProviderEntity Provider { get; private set; } = new();
    public string ReturnUrl { get; private set; } = "/";
    public string Mode { get; private set; } = "login";
    [BindProperty] public string Username { get; set; } = "";
    public string? Error { get; private set; }

    /// <summary>Verbinden darf jeder sein eigenes Konto, testen nur, wer Anbieter einrichten darf.</summary>
    private async Task<bool> OpenAsync(Guid id, string mode, string? returnUrl, CancellationToken ct)
    {
        if (demo.Enabled || store.Find(id) is not { } found || mode is not ("login" or "link" or "test") || !found.Enabled && mode != "test") return false;
        if (mode != "login" && User.Identity?.IsAuthenticated != true) return false;
        if (mode == "test" && !(await access.GetAsync(ct)).IsFullAccess) return false;
        (Provider, Mode, ReturnUrl) = (found, mode, LoginModel.Target(Url, returnUrl));
        return true;
    }

    public async Task<IActionResult> OnGetAsync(Guid id, string? mode, string? returnUrl, CancellationToken ct)
    {
        if (!await OpenAsync(id, mode ?? "login", returnUrl, ct)) return RedirectToPage("/Login");
        if (Mode == "login" && User.Identity?.IsAuthenticated == true) return LocalRedirect(ReturnUrl);
        if (Provider.Kind == ProviderKinds.Ldap) return Page();
        // Verbinden und Testen beginnen nur mit einem Klick in Bastion. Sonst könnte eine fremde Seite jemandem ihr eigenes Konto unterschieben.
        return Mode == "login" ? await BeginAsync(ct) : RedirectToPage("/Login");
    }

    public async Task<IActionResult> OnPostStartAsync(Guid id, string? mode, CancellationToken ct)
    {
        if (!await OpenAsync(id, mode ?? "", null, ct)) return RedirectToPage("/Login");
        return Provider.Kind == ProviderKinds.Ldap ? RedirectToPage(new { id, mode }) : await BeginAsync(ct);
    }

    private async Task<IActionResult> BeginAsync(CancellationToken ct)
    {
        var root = SignInEndpoints.Root(HttpContext);
        var isSaml = Provider.Kind == ProviderKinds.Saml;
        var (state, pending) = states.Begin(HttpContext, Provider.Id, Mode, access.UserId, ReturnUrl, isSaml ? SamlClient.Consumer(root, Provider.Id) : root + SignInEndpoints.Callback, isSaml ? SamlClient.NewRequest() : "");
        try { return Redirect(isSaml ? await saml.StartAsync(Provider, root, state, pending, ct) : await oidc.StartAsync(Provider, state, pending, ct)); }
        catch (SignInException ex)
        {
            logger.LogWarning(ex.InnerException, "Anmeldung über {Provider} nicht möglich: {Reason}", Provider.Name, ex.Message);
            return Redirect($"{SignInEndpoints.Callback}?problem={states.Problem(ex.Message)}");
        }
    }

    public async Task<IActionResult> OnPostAsync(Guid id, string? mode, string? password, string? returnUrl, CancellationToken ct)
    {
        if (!await OpenAsync(id, mode ?? "login", returnUrl, ct) || Provider.Kind != ProviderKinds.Ldap) return RedirectToPage("/Login");
        Username ??= "";
        try
        {
            if (await ldap.SignInAsync(Provider, Username, password ?? "", ct) is not { } who)
            {
                await log.WriteAsync(null, Username, "login.failed", Username, $"Single Sign-on „{Provider.Name}“", error: "Benutzername oder Passwort falsch");
                Error = LdapClient.Wrong;
                return Page();
            }
            var (state, _) = states.Begin(HttpContext, Provider.Id, Mode, access.UserId, ReturnUrl, "");
            // Hier ist es derselbe Browser und dieselbe Anfrage, das Cookie kommt erst mit der Antwort.
            return Redirect($"{SignInEndpoints.Callback}?ticket={states.Ticket(states.Take(HttpContext, state, cookie: false)!, who)}");
        }
        catch (SignInException ex)
        {
            logger.LogWarning(ex.InnerException, "Anmeldung über {Provider} nicht möglich: {Reason}", Provider.Name, ex.Message);
            Error = ex.Message;
            return Page();
        }
    }
}
