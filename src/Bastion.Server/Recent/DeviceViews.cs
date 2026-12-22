using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Recent;

/// <summary>
/// Filter-Vorlagen der Geräteliste im Benutzerprofil (ab 0.41.0, vorher nur im Browser).
/// Der Filterzustand ist für den Server undurchsichtig: Er wird nur auf Größe geprüft und so zurückgegeben, wie der Browser ihn geschickt hat.
/// </summary>
public static class DeviceViews
{
    public const int MaxViews = 50;
    public const int MaxNameLength = 80;
    public const int MaxStateBytes = 8 * 1024;

    public sealed record View(string Name, JsonElement State, string Scope);
    public sealed record ChangeRequest(string? Op, string? Name, JsonElement? State, string? Scope, List<View>? Import);

    public static List<View> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<View>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string Serialize(List<View> list) => JsonSerializer.Serialize(list, JsonSerializerOptions.Web);

    /// <summary>Gültige Vorlage oder null: Name 1–80 Zeichen ohne Steuerzeichen, Zustand ein JSON-Objekt bis 8 KB, Bereich kurz.</summary>
    public static View? Clean(string? name, JsonElement? state, string? scope)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0 || n.Any(char.IsControl)) return null;
        if (n.Length > MaxNameLength) n = n[..MaxNameLength];
        if (state is not { ValueKind: JsonValueKind.Object } s || s.GetRawText().Length > MaxStateBytes) return null;
        var sc = (scope ?? "").Trim();
        if (sc.Length > 64 || sc.Any(char.IsControl)) sc = "";
        return new View(n, s.Clone(), sc);
    }

    /// <summary>Speichert oder ersetzt eine Vorlage gleichen Namens (Groß-/Kleinschreibung egal); neue kommen ans Ende.</summary>
    public static List<View> Save(List<View> list, View view)
    {
        var next = list.Where(v => !string.Equals(v.Name, view.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        var at = list.FindIndex(v => string.Equals(v.Name, view.Name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at <= next.Count) next.Insert(at, view); else next.Add(view);
        return next.Take(MaxViews).ToList();
    }

    public static List<View> Delete(List<View> list, string? name)
        => list.Where(v => !string.Equals(v.Name, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    public static async Task<List<View>> LoadAsync(BastionDbContext db, Guid userId, CancellationToken ct)
        => Parse(await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DeviceViewsJson).FirstOrDefaultAsync(ct));

    /// <summary>Gewählte Spalten der Geräteliste (ab 0.43.0), in Anzeige-Reihenfolge; null = Standard.</summary>
    public static List<string>? ParseColumns(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return CleanColumns(JsonSerializer.Deserialize<List<string>>(json)); }
        catch (JsonException) { return null; }
    }

    public const int MaxColumns = 80;

    /// <summary>Nur bekannte Schlüsselformen: Buchstaben (eingebaute Spalten) oder „cf:&lt;Guid&gt;“ (eigene Felder), ohne Doppelte.</summary>
    public static List<string>? CleanColumns(IEnumerable<string>? keys)
        => keys?.Where(k => k is { Length: > 0 and <= 40 } && (k.All(char.IsAsciiLetter) || (k.StartsWith("cf:", StringComparison.Ordinal) && Guid.TryParse(k[3..], out _))))
            .Distinct().Take(MaxColumns).ToList();

    public sealed record ColumnsRequest(List<string>? Columns);

    public static IEndpointRouteBuilder MapDeviceViews(this IEndpointRouteBuilder app)
    {
        // Spaltenauswahl speichern; leere Liste oder null = zurück zum Standard.
        app.MapPost("/api/me/device-columns", async (ColumnsRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            var cols = CleanColumns(req.Columns);
            user.DeviceColumnsJson = cols is { Count: > 0 } ? JsonSerializer.Serialize(cols) : null;
            await db.SaveChangesAsync(ct);
            return Results.Json(cols ?? []);
        }).RequireAuthorization();

        // save, delete; „import“ übernimmt einmalig die alten Vorlagen aus dem Browser, wenn das Profil noch keine hat.
        app.MapPost("/api/me/device-views", async (ChangeRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            var access = await users.GetAsync(ct);
            if (!access.HasAny(Permissions.DevicesView)) return Results.Forbid();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            var list = Parse(user.DeviceViewsJson);
            switch (req.Op)
            {
                case "save" when Clean(req.Name, req.State, req.Scope) is { } view:
                    list = Save(list, view);
                    break;
                case "delete":
                    list = Delete(list, req.Name);
                    break;
                case "import":
                    if (list.Count == 0 && req.Import is { Count: > 0 } import)
                        foreach (var v in import.Take(MaxViews))
                            if (Clean(v.Name, v.State, v.Scope) is { } ok) list = Save(list, ok);
                    break;
                default:
                    return Results.BadRequest();
            }
            user.DeviceViewsJson = Serialize(list);
            await db.SaveChangesAsync(ct);
            return Results.Json(list, JsonSerializerOptions.Web);
        }).RequireAuthorization();

        // Vorlagen des Activity Feeds und der Benutzerliste (ab 0.46.0): save, delete.
        MapViews(app, "/api/me/audit-views", Permissions.AuditView, u => u.AuditViewsJson, (u, json) => u.AuditViewsJson = json);
        MapViews(app, "/api/me/user-views", Permissions.UsersView, u => u.UserViewsJson, (u, json) => u.UserViewsJson = json);
        return app;
    }

    private static void MapViews(IEndpointRouteBuilder app, string url, string permission, Func<UserEntity, string?> get, Action<UserEntity, string> set)
        => app.MapPost(url, async (ChangeRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            if (!(await users.GetAsync(ct)).HasGlobal(permission)) return Results.Forbid();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            var list = Parse(get(user));
            if (req.Op == "save" && Clean(req.Name, req.State, req.Scope) is { } view) list = Save(list, view);
            else if (req.Op == "delete") list = Delete(list, req.Name);
            else return Results.BadRequest();
            set(user, Serialize(list));
            await db.SaveChangesAsync(ct);
            return Results.Json(list, JsonSerializerOptions.Web);
        }).RequireAuthorization();
}
