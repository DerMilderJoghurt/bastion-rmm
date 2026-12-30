using Bastion.Server.SignIn;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages;

/// <summary>Hierher schickt ein Anbieter den Browser zurück (ab 0.113.0).</summary>
[AllowAnonymous]
public sealed class LoginCallbackModel(ProviderStore store, SignInStates states, OidcClient oidc, ExternalSignIn external, ILogger<LoginCallbackModel> logger) : PageModel
{
    public string? Error { get; private set; }
    public ExternalIdentity? Seen { get; private set; }
    public string? Verdict { get; private set; }
    public string Back { get; private set; } = "/login";

    public async Task<IActionResult> OnGetAsync(string? state, string? code, string? error, string? ticket, string? problem, CancellationToken ct)
    {
        Response.Headers["Referrer-Policy"] = "no-referrer";
        if (problem is not null) { Error = states.ProblemOf(problem) ?? Expired; return Page(); }
        PendingSignIn pending;
        ExternalIdentity? who = null;
        if (ticket is not null)
        {
            if (states.Redeem(HttpContext, ticket) is not { } found) { Error = Expired; return Page(); }
            (pending, who) = found;
        }
        else if (states.Take(HttpContext, state) is { } begun) pending = begun;
        else { Error = Expired; return Page(); }
        Back = pending.Mode switch { "link" => "/account?tab=signin", "test" => "/settings/sso", _ => "/login" };
        if (store.Find(pending.Provider) is not { } provider) { Error = "Diesen Anbieter gibt es nicht mehr."; return Page(); }
        try
        {
            if (who is null)
            {
                if (error is not null) throw new SignInException(error == "access_denied" ? "Die Anmeldung wurde beim Anbieter abgebrochen oder nicht erlaubt." : $"Der Anbieter hat die Anmeldung nicht abgeschlossen ({OidcClient.Clean(error)}).");
                if (string.IsNullOrEmpty(code)) throw new SignInException("Der Anbieter hat keinen Code geschickt.");
                who = await oidc.FinishAsync(provider, pending, code, ct);
            }
            var outcome = await external.FinishAsync(HttpContext, pending, who, ct);
            if (outcome.Go is { } go) return Content(SignInEndpoints.Onward(go), "text/html; charset=utf-8");
            (Error, Seen, Verdict) = (outcome.Error, outcome.Seen, outcome.Verdict);
        }
        catch (SignInException ex)
        {
            logger.LogWarning(ex.InnerException, "Anmeldung über {Provider} gescheitert: {Reason}", provider.Name, ex.Message);
            Error = ex.Message;
        }
        return Page();
    }

    private const string Expired = "Diese Anmeldung ist abgelaufen oder wurde in einem anderen Browser begonnen. Bitte fang noch einmal an.";
}
