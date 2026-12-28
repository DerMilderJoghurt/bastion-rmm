using Bastion.Server.Api;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace Bastion.Server.Pages;

/// <summary>
/// Ein KI-Programm bittet um Zugriff (ab 0.95.0). Erst nach der Anmeldung prüft Bastion, wer da fragt. Zurück geht es nur an eine Adresse, die zum Programm gehört und erlaubt ist,
/// alles andere endet hier auf der Seite.
/// </summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class McpConsentModel(McpRules rules, McpConnections connections, McpConsents consents, ApiKeys keys, UserAccess access, TimeProvider time) : PageModel
{
    [FromQuery(Name = "client_id")] public string? Client { get; set; }
    [FromQuery(Name = "redirect_uri")] public string? ReturnTo { get; set; }
    [FromQuery(Name = "response_type")] public string? ResponseType { get; set; }
    [FromQuery(Name = "code_challenge")] public string? Proof { get; set; }
    [FromQuery(Name = "code_challenge_method")] public string? Method { get; set; }
    [FromQuery(Name = "state")] public string? Given { get; set; }
    [FromQuery(Name = "resource")] public string[] Resources { get; set; } = [];
    [FromQuery(Name = "prompt")] public string? Prompt { get; set; }

    private const string HopKey = "hop";

    /// <summary>Hierhin lädt sich die Seite selbst neu, siehe <see cref="OnGetAsync"/>.</summary>
    public string? Hop { get; private set; }
    public McpProgram? Program { get; private set; }
    /// <summary>So soll die Verbindung heißen, vorgeschlagen wird das Programm.</summary>
    public string Name { get; private set; } = "";
    /// <summary>Rechner, an den die Zustimmung geht.</summary>
    public string Target { get; private set; } = "";
    /// <summary>Hersteller, wenn die Adresse eine der mitgelieferten ist.</summary>
    public string? Maker { get; private set; }
    /// <summary>Das Programm läuft auf dem PC des Benutzers.</summary>
    public bool Here { get; private set; }
    public IReadOnlyList<RoleEntity> Roles { get; private set; } = [];
    /// <summary>Die Wahl von eben, wenn die Seite noch einmal kommt.</summary>
    public Guid? Chosen { get; private set; }
    public string? Error { get; private set; }
    public string? Hint { get; private set; }
    /// <summary>Die Adresse des Programms fehlt nur in der Liste.</summary>
    public bool CanAllow { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) => await CheckAsync(ct) ?? Page();

    /// <param name="role">Rolle für das Programm.</param>
    /// <param name="name">Name der Verbindung, leer = Vorschlag.</param>
    /// <param name="answer">yes oder no.</param>
    public async Task<IActionResult> OnPostAsync(Guid? role, string? name, string? answer, CancellationToken ct)
    {
        if (await CheckAsync(ct) is { } done) return done;
        if (Error is not null) return Page();
        if (answer != "yes") return Back("access_denied");
        if (McpConnections.CleanName(name) is { Length: > 0 } own) Name = own;
        Chosen = role;
        if (role is not { } chosen || Roles.All(r => r.Id != chosen)) { Hint = "Wähle eine Rolle aus."; return Page(); }
        if (await connections.TakenAsync(Name, null, ct)) { Hint = "Eine Verbindung mit diesem Namen gibt es schon."; return Page(); }
        var code = consents.Add(new(Program!.Id, Program.Name, Name, ReturnTo!, Proof!, access.UserId!.Value, chosen, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "", time.GetUtcNow() + McpConsents.Lifetime));
        return Back(null, code);
    }

    /// <returns>Eine Antwort, die nicht diese Seite ist; null = <see cref="Error"/> oder die Frage zeigen.</returns>
    private async Task<IActionResult?> CheckAsync(CancellationToken ct)
    {
        (Response.Headers.CacheControl, Response.Headers["Referrer-Policy"]) = ("no-store", "no-referrer");
        // Diese Seite nie in einem Rahmen, auch wenn das Einbetten sonst erlaubt ist: Sonst ließe sich der Klick auf „Erlauben“ erschleichen.
        (Response.Headers.ContentSecurityPolicy, Response.Headers.XFrameOptions) = ("frame-ancestors 'none'", "DENY");
        if (access.UserId is null)
        {
            // Wer von einer fremden Seite kommt, dessen Anmeldung schickt der Browser nicht mit (SameSite=Strict). Lädt sich die Seite selbst noch einmal, ist sie dabei.
            var here = Request.Path + Request.QueryString;
            if (Request.Query.ContainsKey(HopKey) || !HttpMethods.IsGet(Request.Method)) return LocalRedirect("/login?returnUrl=" + Uri.EscapeDataString(here));
            Hop = QueryHelpers.AddQueryString(here, HopKey, "1");
            return null;
        }
        if (rules.ServerFor(Request) is not { } server) return Stop("Die Anmeldung für KI-Programme ist ausgeschaltet oder Bastion läuft nicht über HTTPS.");
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.ApiManageMcp)) return Stop("Dafür fehlt dir das Recht „KI-Programme (MCP): Verbinden“.", "Frag jemanden, der es hat, oder lass dir das Recht geben.");
        if (Client is not { Length: > 0 }) return Stop("Die Anfrage ist unvollständig.", "Fang im Programm noch einmal von vorn an.");
        Program = McpRules.IsAddress(Client) ? await rules.AskAsync(Client, ct) : await connections.ClientAsync(Client, ct) is { } row ? new(row.ClientId, row.Name, row.RedirectUris.Split('\n')) : null;
        if (Program is null && McpRules.IsAddress(Client) && !rules.MayAsk(Client)) return Forbidden(Client);
        if (Program is null) return Stop("Bastion kennt dieses Programm nicht.", McpRules.IsAddress(Client) ? "Seine Beschreibung war nicht erreichbar. Versuch es gleich noch einmal." : "Trenn es dort und verbinde es neu.");
        if (ReturnTo is null || !McpRules.IsRedirect(ReturnTo) || !McpRules.Belongs(Program.Redirects, ReturnTo)) return Stop("Die Anfrage passt nicht zu diesem Programm.", "Sie nennt eine Adresse, die nicht dazugehört. Erlaube nichts und fang im Programm noch einmal von vorn an.");
        if (!rules.Allows(ReturnTo)) return Forbidden(ReturnTo);
        var uri = new Uri(ReturnTo);
        (Target, Maker, Here) = (uri.Host, McpRules.MakerOf(ReturnTo), McpRules.IsHere(uri));
        // Ab hier steht fest, wohin eine Absage gehen darf.
        if (ResponseType != "code") return Back("unsupported_response_type");
        if (Method != "S256" || Proof is not { Length: 43 } || Given?.Length > 4000) return Back("invalid_request");
        if (Resources.Any(r => !McpSignIn.Means(r, server))) return Back("invalid_target");
        if (Prompt?.Split(' ').Contains("none") == true) return Back("interaction_required");
        Roles = await keys.RolesAsync(ct);
        Name = await connections.FreeNameAsync(Program.Name, ct);
        return null;
    }

    private IActionResult? Stop(string error, string? hint = null) { (Error, Hint) = (error, hint); return null; }

    private IActionResult? Forbidden(string address)
    {
        Target = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Authority : "";
        CanAllow = true;
        return Stop($"„{Target}“ ist nicht als KI-Programm erlaubt.", "Hast du die Verbindung selbst gestartet und vertraust der Adresse, trag sie unter „API & MCP“ ein und fang im Programm noch einmal an.");
    }

    private RedirectResult Back(string? error, string? code = null)
    {
        var answer = new Dictionary<string, string?> { [error is null ? "code" : "error"] = error ?? code, ["iss"] = rules.ServerFor(Request) };
        if (Given is { Length: > 0 }) answer["state"] = Given;
        return Redirect(QueryHelpers.AddQueryString(ReturnTo!, answer));
    }
}
