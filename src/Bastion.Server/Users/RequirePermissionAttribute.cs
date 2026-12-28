using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Users;

/// <summary>
/// Seite nur mit diesem Recht (für mindestens einen Kunden). Feinere Prüfungen pro Kunde
/// macht die Seite selbst.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequirePermissionAttribute(string permission, bool global = false) : Attribute, IAsyncPageFilter
{
    public string Permission { get; } = permission;
    public bool Global { get; } = global;

    /// <summary>Recht für alles, was die Seite speichert (ab 0.107.0). Wer es nicht hat, sieht die Seite nur an. Ausnahmen stehen in <see cref="HandlerPermissionAttribute"/>.</summary>
    public string? Change { get; init; }

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var access = await context.HttpContext.RequestServices.GetRequiredService<UserAccess>().GetAsync(context.HttpContext.RequestAborted);
        var page = context.ActionDescriptor.HandlerTypeInfo;
        var needs = context.HandlerMethod is { } handler ? For(page, handler.HttpMethod, handler.Name) : null;
        if (new[] { Permission, needs }.OfType<string>().FirstOrDefault(p => !May(access, p)) is { } missing)
        {
            Errors.ErrorScope.Because($"Recht „{Permissions.LabelOf(missing)}“");
            context.Result = new ForbidResult();
            return;
        }
        // Formulare, die der Benutzer nicht abschicken darf, sperrt read-only.js. Geprüft wird trotzdem oben.
        if (context.HandlerInstance is PageModel model && Closed(page, access) is { Count: > 0 } closed) model.ViewData["ReadOnly"] = string.Join(' ', closed);
        await next();
    }

    private bool May(EffectiveAccess access, string permission) => Global ? access.HasGlobal(permission) : access.HasAny(permission);

    /// <summary>Recht, das ein Handler dieser Seite über <see cref="Permission"/> hinaus braucht, null = keins oder er prüft es selbst.</summary>
    public static string? For(Type page, string verb, string? handler)
        => page.GetCustomAttributes<HandlerPermissionAttribute>().FirstOrDefault(a => a.Handlers.Contains(handler ?? "", StringComparer.OrdinalIgnoreCase))?.Permission
           ?? (HttpMethods.IsPost(verb) ? page.GetCustomAttribute<RequirePermissionAttribute>()?.Change : null);

    /// <summary>Handler, die der Benutzer nicht abschicken darf. „-“ steht für den Handler ohne Namen, „*“ für alle übrigen.</summary>
    private List<string> Closed(Type page, EffectiveAccess access)
    {
        var closed = page.GetCustomAttributes<HandlerPermissionAttribute>().Where(a => !May(access, a.Permission)).SelectMany(a => a.Handlers).Select(h => h.Length == 0 ? "-" : h).ToList();
        if (Change is null || May(access, Change)) return closed;
        // Was trotzdem geht, steht mit einem Plus dabei.
        closed.AddRange(page.GetCustomAttributes<HandlerPermissionAttribute>().Where(a => May(access, a.Permission)).SelectMany(a => a.Handlers).Select(h => "+" + (h.Length == 0 ? "-" : h)));
        closed.Add("*");
        return closed;
    }
}

/// <summary>Eigenes Recht für einzelne Handler einer Seite mit <see cref="RequirePermissionAttribute"/> (ab 0.107.0).</summary>
/// <param name="handlers">Namen ohne „OnPost“, leer für den Handler ohne Namen.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class HandlerPermissionAttribute(string permission, params string[] handlers) : Attribute
{
    public string Permission { get; } = permission;
    public string[] Handlers { get; } = handlers;
}
