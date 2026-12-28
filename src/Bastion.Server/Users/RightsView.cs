using System.Text;

namespace Bastion.Server.Users;

/// <summary>
/// Sagt der Oberfläche, welche Rechte fehlen (ab 0.107.0). Bei über 500 Rechten müsste sonst jede Seite jeden Knopf einzeln ein- und ausblenden.
/// Ein Element mit <c>data-need="Recht"</c> verschwindet, wenn das Recht fehlt, auch wenn ein Skript es erst später zeichnet. Skripte fragen <c>bastionMay('Recht')</c>.
/// Das ist nur Anzeige: Geprüft wird immer auf dem Server.
/// </summary>
public static class RightsView
{
    /// <summary>Schlüssel in ViewData: der Kunde, um den es auf der Seite geht, als <c>Guid?</c>. Ohne ihn zählt ein Recht, das für irgendeinen Kunden gilt.</summary>
    public const string Customer = "RightsCustomer";

    /// <summary>Alle Rechte, die hier fehlen. Bei Vollzugriff leer.</summary>
    public static IReadOnlyList<string> Missing(EffectiveAccess access, IDictionary<string, object?> view)
    {
        if (access.IsFullAccess) return [];
        var has = Holds(access, view);
        return [.. Permissions.All.Where(p => p.Key != Permissions.FullAccess && !has(p.Key)).Select(p => p.Key)];
    }

    private static Func<string, bool> Holds(EffectiveAccess access, IDictionary<string, object?> view)
        => view.TryGetValue(Customer, out var customer) ? p => access.Has(p, customer as Guid?) || Permissions.Find(p) is { CustomerScoped: false } && access.HasGlobal(p) : access.HasAny;

    /// <summary>Welche Rechte ein Handler einer Seite braucht, je nach Angaben eins von mehreren. Steht schon an den Funktionen der API.</summary>
    private static readonly Lazy<Dictionary<string, List<(string Handler, string[] Rights)>>> Handlers = new(() => Api.Operations.All
        .Where(o => o.Target is Api.PageTarget { Verb: "POST" } && o.Permission is { Length: > 0 }).Select(o => (Target: (Api.PageTarget)o.Target, Right: o.Permission!))
        .GroupBy(o => o.Target.Page, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(p => p.Key, p => p.GroupBy(o => o.Target.Handler, StringComparer.OrdinalIgnoreCase).Select(h => (h.Key, h.Select(o => o.Right).Distinct().ToArray())).ToList(), StringComparer.OrdinalIgnoreCase));

    /// <summary>Handler dieser Seite, für die jedes passende Recht fehlt: Ihre Formulare sperrt rights.js.</summary>
    public static string? Closed(EffectiveAccess access, IDictionary<string, object?> view, string? page)
    {
        var closed = view.TryGetValue("ReadOnly", out var known) && known is string s ? s : "";
        if (access.IsFullAccess || page is null || !Handlers.Value.TryGetValue(page, out var handlers)) return closed.Length == 0 ? null : closed;
        var has = Holds(access, view);
        return string.Join(' ', handlers.Where(h => !h.Rights.Any(has)).Select(h => h.Handler.Length == 0 ? "-" : h.Handler).Prepend(closed).Where(h => h.Length > 0)) is { Length: > 0 } all ? all : null;
    }

    /// <summary>Regel für alles, was ein fehlendes Recht braucht.</summary>
    public static string Css(IReadOnlyList<string> missing)
    {
        if (missing.Count == 0) return "";
        var css = new StringBuilder();
        foreach (var key in missing) css.Append(css.Length == 0 ? "" : ",").Append("[data-need~=\"").Append(key).Append("\"]");
        return css.Append("{display:none!important}").ToString();
    }

    /// <summary>
    /// Antwort, wenn ein Recht fehlt: Ein Skript bekommt den Grund im Klartext, der Browser die Seite „Keine Berechtigung“.
    /// Das Recht ist das letzte, nach dem die Anfrage vergeblich gefragt hat.
    /// </summary>
    public static async Task DenyAsync(HttpContext http, string page)
    {
        var missing = http.RequestServices.GetRequiredService<UserAccess>().Missing;
        if (missing is not null) Errors.ErrorScope.Because($"Recht „{Permissions.LabelOf(missing)}“");
        if (http.Request.Headers.TryGetValue("Sec-Fetch-Mode", out var mode) && mode != "navigate" || http.Request.Headers.Accept.ToString().Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            var text = Say(missing);
            http.Response.Headers[Header] = Uri.EscapeDataString(text);
            await http.Response.WriteAsJsonAsync(new { ok = false, message = text }, http.RequestAborted);
            return;
        }
        http.Response.Redirect(missing is null ? page : $"{page}?right={Uri.EscapeDataString(missing)}");
    }

    /// <param name="missing">Schlüssel des Rechts, null = unbekannt.</param>
    public static string Say(string? missing) => Languages.Texts.Say(missing is null ? "Dafür fehlt dir das Recht." : $"Dafür fehlt dir das Recht „{Permissions.LabelOf(missing)}“.");

    /// <summary>Hängt den Grund auch an Ablehnungen, die ein Endpunkt selbst schickt.</summary>
    public static void UseRightsHeader(this WebApplication app) => app.Use((http, next) =>
    {
        http.Response.OnStarting(() =>
        {
            if (http.Response.StatusCode == StatusCodes.Status403Forbidden && !http.Response.Headers.ContainsKey(Header) && http.RequestServices.GetRequiredService<UserAccess>().Missing is { } missing)
                http.Response.Headers[Header] = Uri.EscapeDataString(Say(missing));
            return Task.CompletedTask;
        });
        return next(http);
    });

    /// <summary>Kopfzeile mit der Meldung, für Skripte, die den Inhalt einer abgelehnten Antwort nicht lesen (rights.js).</summary>
    public const string Header = "X-Bastion-Denied";
}
