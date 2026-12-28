using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Bastion.Server.Users;

/// <summary>
/// Seite nur mit diesem Recht (für mindestens einen Kunden). Feinere Prüfungen pro Kunde
/// macht die Seite selbst.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class RequirePermissionAttribute(string permission, bool global = false) : Attribute, IAsyncPageFilter
{
    public string Permission { get; } = permission;

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var access = await context.HttpContext.RequestServices.GetRequiredService<UserAccess>().GetAsync(context.HttpContext.RequestAborted);
        if (global ? !access.HasGlobal(Permission) : !access.HasAny(Permission))
        {
            Errors.ErrorScope.Because($"Recht „{Permissions.LabelOf(Permission)}“");
            context.Result = new ForbidResult();
            return;
        }
        await next();
    }
}
