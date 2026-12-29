using System.Net;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Favorites;

/// <summary>Was sich als Favorit merken lässt. Kommt eine Art dazu, braucht sie hier eine Zeile und auf der Seite „Favoriten“ einen Bereich.</summary>
/// <param name="Visible">Sieht der Benutzer diesen Eintrag?</param>
public sealed record FavoriteKind(string Key, Func<BastionDbContext, EffectiveAccess, Guid, Task<bool>> Visible);

public static class FavoriteKinds
{
    public const string Customer = "customer", Device = "device", Network = "network", Assignment = "assignment", Package = "package", Job = "job", Workflow = "workflow";

    public static readonly IReadOnlyList<FavoriteKind> All =
    [
        new(Customer, (db, access, id) => UserAccess.FilterCustomers(db.Customers, access, Permissions.CustomersView).AnyAsync(c => c.Id == id)),
        new(Device, (db, access, id) => UserAccess.FilterDevices(db.Agents, access, Permissions.DevicesView).AnyAsync(a => a.Id == id)),
        new(Network, (db, access, id) => NetworkDeviceService.Filter(db.NetworkDevices, access).AnyAsync(d => d.Id == id)),
        new(Assignment, async (db, access, id) => access.HasAny(Permissions.AssignmentsView) && await db.AssignmentRules.AnyAsync(r => r.Id == id && r.PilotOf == null)),
        new(Package, async (db, access, id) => access.HasGlobal(Permissions.ChecksViewPackages) && await db.CheckPackages.AnyAsync(p => p.Id == id)),
        // Ob er ein Gerät des Jobs sieht, prüft die Seite „Favoriten“ beim Anzeigen.
        new(Job, async (db, access, id) => access.HasAny(Permissions.JobsView) && await db.Jobs.AnyAsync(j => j.Id == id)),
        new(Workflow, async (db, access, id) => access.HasGlobal(Permissions.WorkflowsView) && await db.Workflows.AnyAsync(w => w.Id == id && w.Kind == WorkflowEntity.Whole)),
    ];

    public static FavoriteKind? Find(string? key) => All.FirstOrDefault(k => k.Key == key);
}

/// <summary>Favoriten des angemeldeten Benutzers (ab 0.76.1): der Stern vor dem Namen und die Liste dahinter. Je Aufruf einer Seite nur einmal geladen.</summary>
public sealed class FavoriteStars(BastionDbContext db, UserAccess users)
{
    public const int Max = 500;
    /// <summary>Steht genauso in favorites.js.</summary>
    public const string Icon = "M12 3l2.6 5.6 6.1.7-4.5 4.2 1.2 6L12 16.6 6.6 19.5l1.2-6-4.5-4.2 6.1-.7z";
    private Dictionary<(string Kind, Guid Id), DateTimeOffset>? _all;

    public async Task<IReadOnlyDictionary<(string Kind, Guid Id), DateTimeOffset>> AllAsync(CancellationToken ct = default) => _all ??= users.UserId is { } id
        ? await db.Favorites.AsNoTracking().Where(f => f.UserId == id).ToDictionaryAsync(f => (f.Kind, f.TargetId), f => f.CreatedUtc, ct) : [];

    public async Task<List<Guid>> IdsAsync(string kind, CancellationToken ct = default) => [.. (await AllAsync(ct)).Keys.Where(k => k.Kind == kind).Select(k => k.Id)];

    /// <summary>Knopf mit dem Stern. Er muss innerhalb der Seite stehen, sein Klick kommt aus favorites.js.</summary>
    public async Task<IHtmlContent> ButtonAsync(string kind, Guid id)
    {
        var on = (await AllAsync()).ContainsKey((kind, id));
        var text = WebUtility.HtmlEncode(Texts.Say(on ? "Aus Favoriten entfernen" : "Zu Favoriten hinzufügen"));
        return new HtmlString($"<button type=\"button\" class=\"fav-star\" data-fav=\"{kind}:{id}\" aria-pressed=\"{(on ? "true" : "false")}\" aria-label=\"{text}\" data-tip=\"{text}\"><svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"{Icon}\" /></svg></button>");
    }

    /// <summary>Alle Favoriten als „art:id“ für die Listen, die ihre Zeilen im Browser bauen.</summary>
    public async Task<string> KeysAsync() => string.Join(' ', (await AllAsync()).Keys.Select(k => $"{k.Kind}:{k.Id}"));
}

public static class FavoriteEndpoints
{
    public sealed record ChangeRequest(string? Kind, Guid Id, bool On);

    public static IEndpointRouteBuilder MapFavorites(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/me/favorites", async (ChangeRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } user) return Results.Unauthorized();
            return await ChangeAsync(db, user, await users.GetAsync(ct), req, DateTimeOffset.UtcNow) is { } problem ? Results.Json(new { ok = false, message = Texts.Say(problem) }) : Results.Json(new { ok = true });
        }).RequireAuthorization();
        return app;
    }

    /// <summary>null = erledigt, sonst der Grund.</summary>
    internal static async Task<string?> ChangeAsync(BastionDbContext db, Guid user, EffectiveAccess access, ChangeRequest req, DateTimeOffset now)
    {
        if (FavoriteKinds.Find(req.Kind) is not { } kind) return "Das lässt sich nicht als Favorit merken.";
        if (!req.On)
        {
            await db.Favorites.Where(f => f.UserId == user && f.Kind == kind.Key && f.TargetId == req.Id).ExecuteDeleteAsync();
            return null;
        }
        if (!await kind.Visible(db, access, req.Id)) return "Den Eintrag gibt es nicht mehr.";
        if (await db.Favorites.CountAsync(f => f.UserId == user) >= FavoriteStars.Max) return $"Mehr als {FavoriteStars.Max} Favoriten gehen nicht. Entferne zuerst einen anderen.";
        await db.Database.ExecuteSqlAsync($"INSERT INTO favorites (user_id, kind, target_id, created_utc) VALUES ({user}, {kind.Key}, {req.Id}, {now}) ON CONFLICT DO NOTHING");
        return null;
    }
}
