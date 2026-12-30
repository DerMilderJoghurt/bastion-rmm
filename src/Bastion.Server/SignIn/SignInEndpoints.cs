using System.Collections.Specialized;
using System.Net;
using Bastion.Server.Agents;
using Microsoft.Extensions.Options;

namespace Bastion.Server.SignIn;

/// <summary>Adressen, die ein Anbieter aufruft (ab 0.113.0), und der Weg zurück in die Oberfläche.</summary>
public static class SignInEndpoints
{
    public const string Callback = "/login/callback";
    /// <summary>Muss zu dem passen, was beim Anbieter eingetragen ist.</summary>
    public static string Root(HttpContext http) => PublicServerUrl.Here(http.RequestServices.GetRequiredService<IOptions<BastionOptions>>().Value, http.Request);

    /// <summary>
    /// Weiter mit einer eigenen Seite statt mit einer Umleitung: Der Browser kommt gerade von einer fremden Seite und würde die Cookies der Anmeldung (SameSite=Strict) sonst nicht mitschicken.
    /// </summary>
    public static string Onward(string target) => $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta name=\"referrer\" content=\"no-referrer\"><meta http-equiv=\"refresh\" content=\"0;url={WebUtility.HtmlEncode(target)}\"><title>…</title></head><body><a href=\"{WebUtility.HtmlEncode(target)}\">…</a></body></html>";

    public static void MapSignIn(this IEndpointRouteBuilder app)
    {
        app.MapGet("/login/saml/{id:guid}/metadata", (Guid id, HttpContext http, ProviderStore store) =>
            store.Find(id) is { Kind: ProviderKinds.Saml } ? Results.Text(SamlClient.Describe(Root(http), id), "application/samlmetadata+xml") : Results.NotFound()).AllowAnonymous();
        app.MapPost("/login/saml/{id:guid}", SamlAsync).AllowAnonymous().DisableAntiforgery().RequireRateLimiting(RateLimits.Login);
    }

    private static async Task<IResult> SamlAsync(Guid id, HttpContext http, ProviderStore store, SignInStates states, SamlClient saml, ILogger<SamlClient> logger, CancellationToken ct)
    {
        if (!http.Request.HasFormContentType || store.Find(id) is not { Kind: ProviderKinds.Saml } provider) return Results.NotFound();
        var form = await http.Request.ReadFormAsync(ct);
        // Das Cookie kommt bei einem fremden Formular nicht mit, geprüft wird es gleich beim Einlösen.
        if (states.Take(http, form["RelayState"], cookie: false) is not { } pending || pending.Provider != id) return Results.Content(Onward("/login?why=sso"), "text/html");
        var values = new NameValueCollection();
        foreach (var (key, value) in form) values[key] = value.ToString();
        try { return Results.Content(Onward($"{Callback}?ticket={states.Ticket(pending, await saml.FinishAsync(provider, Root(http), pending, values, ct))}"), "text/html"); }
        catch (SignInException ex)
        {
            logger.LogWarning(ex.InnerException, "Anmeldung über {Provider} gescheitert: {Reason}", provider.Name, ex.Message);
            return Results.Content(Onward($"{Callback}?problem={states.Problem(ex.Message)}"), "text/html");
        }
    }
}
