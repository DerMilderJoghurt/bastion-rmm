using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Bastion.Server.Web;

/// <summary>
/// Passt der Sicherheitsschlüssel eines Formulars nicht mehr, sagt Bastion das in Worten (ab 0.106.0). Ohne das hier käme nur eine leere Antwort mit Code 400, und der Browser zeigt seine eigene Fehlerseite.
/// </summary>
public sealed class ExpiredForms(ILogger<ExpiredForms> logger) : IAlwaysRunResultFilter
{
    public const string Message = "Die Seite war nicht mehr aktuell, deshalb hat Bastion nichts geändert. Lade sie neu und versuch es noch einmal.";

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is not IAntiforgeryValidationFailedResult) return;
        var request = context.HttpContext.Request;
        logger.LogWarning("Formular abgelehnt, der Sicherheitsschlüssel fehlt oder passt nicht: {Method} {Path}, {Handler}", AuditLog.OneLine(request.Method), AuditLog.OneLine(request.Path.Value), AuditLog.OneLine(request.Query["handler"].ToString()));
        // Ein Formular im Browser will eine Seite, ein Skript eine Antwort, die es anzeigen kann.
        if (request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase)) context.Result = new RedirectResult("/expired?back=" + Uri.EscapeDataString(Back(request.Path.Value)));
        else context.Result = new JsonResult(new { ok = false, message = Texts.Say(Message) }) { StatusCode = StatusCodes.Status400BadRequest };
    }

    public void OnResultExecuted(ResultExecutedContext context) { }

    /// <summary>Nur Adressen in Bastion selbst, sonst die Startseite.</summary>
    public static string Back(string? path) => path is ['/', ..] && !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('\\') && !path.Any(char.IsControl) ? path : "/";
}
