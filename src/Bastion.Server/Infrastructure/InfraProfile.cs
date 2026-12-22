using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Infrastructure;

/// <summary>Vorlagen je Bereich und die Spalten der Hardware-Liste im Benutzerprofil (ab 0.56.0).</summary>
public static class InfraProfile
{
    /// <summary>Gleiche Namen in verschiedenen Bereichen sind verschiedene Vorlagen; der Bereich steht in <see cref="DeviceViews.View.Scope"/>.</summary>
    internal static List<DeviceViews.View>? Change(List<DeviceViews.View> all, string section, DeviceViews.ChangeRequest req)
    {
        var mine = Of(all, section);
        if (req.Op == "save" && DeviceViews.Clean(req.Name, req.State, section) is { } view) mine = DeviceViews.Save(mine, view);
        else if (req.Op == "delete") mine = DeviceViews.Delete(mine, req.Name);
        else return null;
        return [.. all.Where(v => v.Scope != section), .. mine];
    }

    public static List<DeviceViews.View> Of(List<DeviceViews.View> all, string section) => all.Where(v => v.Scope == section).ToList();

    public static void MapInfrastructure(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/me/infrastructure-views/{section}", async (string section, DeviceViews.ChangeRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            if (!await ValidAsync(http, antiforgery)) return Results.BadRequest();
            if (InfraSection.Find(section) is not { } s) return Results.NotFound();
            if (!s.Allowed(await users.GetAsync(ct))) return Results.Forbid();
            if (await db.Users.FirstOrDefaultAsync(u => u.Id == users.UserId, ct) is not { } user) return Results.Unauthorized();
            if (Change(DeviceViews.Parse(user.InfraViewsJson), s.Key, req) is not { } next) return Results.BadRequest();
            user.InfraViewsJson = DeviceViews.Serialize(next);
            await db.SaveChangesAsync(ct);
            return Results.Json(Of(next, s.Key), JsonSerializerOptions.Web);
        }).RequireAuthorization();

        // Leere Liste = zurück zum Standard.
        app.MapPost("/api/me/hardware-columns", async (DeviceViews.ColumnsRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            if (!await ValidAsync(http, antiforgery)) return Results.BadRequest();
            if (await db.Users.FirstOrDefaultAsync(u => u.Id == users.UserId, ct) is not { } user) return Results.Unauthorized();
            var columns = DeviceViews.CleanColumns(req.Columns);
            user.HardwareColumnsJson = columns is { Count: > 0 } ? JsonSerializer.Serialize(columns) : null;
            await db.SaveChangesAsync(ct);
            return Results.Json(columns ?? []);
        }).RequireAuthorization();
    }

    private static async Task<bool> ValidAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try { await antiforgery.ValidateRequestAsync(http); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }
}
