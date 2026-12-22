using Bastion.Server.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Trägt jede Seite und Aktion, die an fehlenden Rechten scheitert, in den Activity Feed ein (ab 0.46.0).</summary>
public sealed class DeniedAuditFilter(AuditLog audit, BastionDbContext db) : IAsyncAlwaysRunResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (context.Result is ForbidResult && context.HttpContext.User.Identity?.IsAuthenticated == true)
        {
            var request = context.HttpContext.Request;
            var path = request.Path.Value ?? "/";
            AuditTarget target = new("page", path);
            if (path.StartsWith("/devices/", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(context.RouteData.Values["id"]?.ToString(), out var id)
                && await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is { } agent)
                target = agent;
            var handler = context.RouteData.Values["handler"]?.ToString() ?? request.Query["handler"].ToString();
            await audit.WriteAsync("access.denied", target, $"{request.Method} {path}{(handler.Length > 0 ? $" ({handler})" : "")}", error: "Recht fehlt");
        }
        await next();
    }
}
