using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Recent;

/// <summary>Im Cockpit ausgeblendete Kacheln, je Benutzer im Profil (ab 0.54.0, vorher nur im Browser).</summary>
public static class CockpitTiles
{
    public static readonly IReadOnlyList<string> All =
        ["updates", "software-updates", "total", "online", "faults", "servers", "clients", "customers", "impaired", "maintenance", "new", "removed", "heartbeats", "status"];

    /// <summary>Null, solange der Benutzer nie etwas ausgewählt hat.</summary>
    public static List<string>? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return Clean(JsonSerializer.Deserialize<List<string>>(json)); }
        catch (JsonException) { return null; }
    }

    public static List<string> Clean(IEnumerable<string>? hidden) => hidden is null ? [] : All.Intersect(hidden).ToList();

    public sealed record HiddenRequest(List<string>? Hidden);

    public static IEndpointRouteBuilder MapCockpitTiles(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/me/cockpit-tiles", async (HiddenRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            var hidden = Clean(req.Hidden);
            user.CockpitHiddenJson = JsonSerializer.Serialize(hidden);
            await db.SaveChangesAsync(ct);
            return Results.Json(hidden);
        }).RequireAuthorization();
        return app;
    }
}
