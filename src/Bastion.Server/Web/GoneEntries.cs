using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Bastion.Server.Web;

/// <summary>
/// Gibt es das Gerät, den Kunden oder einen anderen Eintrag aus der Adresse nicht mehr, geht es zur Liste davor (ab 0.107.1), zum Beispiel von /customers/{id} nach /customers. Gilt von selbst für jede Seite mit „{id}“ in der
/// Adresse. Der Hinweis unterscheidet nicht, ob der Eintrag fehlt oder nur gesperrt ist, sonst verriete er es.
/// </summary>
public sealed class GoneEntries(ITempDataDictionaryFactory temp, ILogger<GoneEntries> logger) : IAlwaysRunResultFilter
{
    public const string Key = "Gone", Message = "Diesen Eintrag gibt es nicht mehr, oder du darfst ihn nicht sehen.";

    /// <summary>Adressen ohne eigene Liste und die Seite, auf der ihre Einträge stehen.</summary>
    private static readonly Dictionary<string, string> Elsewhere = new(StringComparer.OrdinalIgnoreCase) { ["/sites"] = "/customers", ["/network-devices"] = "/devices" };

    public void OnResultExecuting(ResultExecutingContext context)
    {
        var request = context.HttpContext.Request;
        if (context.Result is not (NotFoundResult or NotFoundObjectResult) || !HttpMethods.IsGet(request.Method) || request.Query.ContainsKey("handler") || request.IsFresh()
            || !request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase) || request.Headers["Sec-Fetch-Dest"] == "iframe") return;
        if (ListOf(request.Path.Value, context.RouteData.Values["id"]?.ToString()) is not { } list) return;
        logger.LogInformation("{Path} gibt es nicht mehr oder {User} darf es nicht sehen, weiter nach {List}", AuditLog.OneLine(request.Path.Value), AuditLog.OneLine(context.HttpContext.User.Identity?.Name), AuditLog.OneLine(list));
        temp.GetTempData(context.HttpContext)[Key] = Message;
        context.Result = new RedirectResult(list);
    }

    public void OnResultExecuted(ResultExecutedContext context) { }

    /// <returns>null = in der Adresse steht kein Eintrag.</returns>
    internal static string? ListOf(string? path, string? id)
    {
        var at = string.IsNullOrEmpty(id) || path is null ? -1 : path.IndexOf("/" + id, StringComparison.OrdinalIgnoreCase);
        if (at <= 0) return null;
        var list = ExpiredForms.Back(path![..at]);
        return Elsewhere.GetValueOrDefault(list, list);
    }
}
