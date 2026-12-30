using System.Security.Cryptography;
using System.Text;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Farben der Tags für jede Seite (ab 0.71.0).</summary>
public static class TagEndpoints
{
    public sealed record ColorRequest(string? Name, string? Color);

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/tags/colors.css", async (HttpContext http, UserAccess users, TagStore store, BastionDbContext db, CancellationToken ct) =>
        {
            var css = await CssAsync(db, store, await users.GetAsync(ct), ct);
            var etag = $"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(css)))[..16]}\"";
            (http.Response.Headers.CacheControl, http.Response.Headers.ETag) = ("private, no-cache", etag);
            return http.Request.Headers.IfNoneMatch == etag ? Results.StatusCode(304) : Results.Text(css, "text/css; charset=utf-8");
        }).RequireAuthorization();

        app.MapGet("/tags/known", async (HttpContext http, UserAccess users, TagStore store, BastionDbContext db, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var access = await users.GetAsync(ct);
            var names = await OfferedAsync(db, access, ct);
            if (!SeesAll(access)) names.AddRange((await store.UsesAsync(ct)).Where(await VisibleAsync(db, access, ct)).Select(u => u.Tag));
            return Results.Json(names.DistinctBy(TagEntity.KeyOf).Order(StringComparer.CurrentCultureIgnoreCase));
        }).RequireAuthorization();

        app.MapPost("/api/tags/color", async (ColorRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, TagStore store, AuditLog audit, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (!TagStore.MayColor(await users.GetAsync(ct))) return Results.Forbid();
            var name = req.Name?.Trim() ?? "";
            if (TagStore.NameError(name) is not null || TagStore.CleanColor(req.Color) is not { } color) return Results.BadRequest();
            if (await store.ColorAsync(name, color, ct)) await audit.WriteAsync("tag.color", $"Tag „{name}“", color.Length == 0 ? "ohne Farbe" : ColorName(color), ct);
            return Results.NoContent();
        }).RequireAuthorization();
    }

    /// <summary>Tags zur Auswahl, auch wenn sie gerade niemand hat: für jeden, was in den Einstellungen angelegt wurde, sonst nur mit Sicht auf alles.</summary>
    public static async Task<List<string>> OfferedAsync(BastionDbContext db, EffectiveAccess access, CancellationToken ct)
    {
        var all = SeesAll(access);
        return await db.Tags.AsNoTracking().Where(t => all || t.Shared).OrderBy(t => t.Key).Select(t => t.Name).ToListAsync(ct);
    }
    /// <summary>Dasselbe zu einer Liste, die schon da ist.</summary>
    public static async Task<List<string>> WithOfferedAsync(BastionDbContext db, EffectiveAccess access, IEnumerable<string> names, CancellationToken ct)
        => [.. names.Concat(await OfferedAsync(db, access, ct)).DistinctBy(TagEntity.KeyOf).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Farben aller Tags, die dieser Benutzer sehen darf. Steht seit 0.76.2 gleich in der Seite, die Adresse oben braucht nur noch eine geänderte Farbe.</summary>
    public static async Task<string> CssAsync(BastionDbContext db, TagStore store, EffectiveAccess access, CancellationToken ct)
    {
        var tags = await db.Tags.AsNoTracking().Where(t => t.Color != null).OrderBy(t => t.Key).Select(t => new { t.Key, t.Name, t.Color, t.Shared }).ToListAsync(ct);
        if (tags.Count > 0 && !SeesAll(access))
        {
            // Namen von Tags fremder Kunden gehen niemanden etwas an.
            var seen = await VisibleAsync(db, access, ct);
            var names = (await store.UsesAsync(ct)).Where(seen).Select(u => TagEntity.KeyOf(u.Tag)).ToHashSet();
            tags = [.. tags.Where(t => t.Shared || names.Contains(t.Key))];
        }
        return TagStore.Css(tags.Select(t => (t.Name, t.Color!)));
    }

    public static string ColorName(string color) => TagStore.Palette.FirstOrDefault(p => p.Color == color).Label ?? color;

    public static bool SeesAll(EffectiveAccess access) => access.HasGlobal(Permissions.DevicesView) && access.HasGlobal(Permissions.CustomersView) && access.HasGlobal(Permissions.AssignmentsView);

    /// <summary>Welche Verwendungen dieser Benutzer sehen darf.</summary>
    public static async Task<Func<TagUse, bool>> VisibleAsync(BastionDbContext db, EffectiveAccess access, CancellationToken ct)
    {
        if (SeesAll(access)) return _ => true;
        var customers = (await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        HashSet<Guid> ids = [.. customers, .. await db.Sites.Where(s => customers.Contains(s.CustomerId)).Select(s => s.Id).ToListAsync(ct),
            .. await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Select(a => a.Id).ToListAsync(ct), .. await NetworkDeviceService.Filter(db.NetworkDevices, access).Select(d => d.Id).ToListAsync(ct)];
        var rules = access.HasGlobal(Permissions.AssignmentsView);
        return u => u.Kind == "rule" ? rules : ids.Contains(u.Id);
    }
}
