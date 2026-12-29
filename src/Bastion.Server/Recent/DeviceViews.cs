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

    /// <param name="Color">„#rrggbb“ oder null (ab 0.75.0).</param>
    /// <param name="Default">Mit dieser Vorlage öffnet sich die Liste (ab 0.111.0), höchstens eine je Liste.</param>
    public sealed record View(string Name, JsonElement State, string Scope, string? Color = null, bool Default = false);
    /// <param name="Op">save, edit, default, delete, in der Geräteliste auch import.</param>
    /// <param name="NewName">Neuer Name bei „edit“.</param>
    public sealed record ChangeRequest(string? Op, string? Name, JsonElement? State, string? Scope, List<View>? Import, string? Color = null, string? NewName = null, bool On = false);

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

    private static bool Same(string a, string? b) => string.Equals(a, (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Speichern (neu oder überschreiben), umbenennen und färben, löschen: für alle Listen gleich (ab 0.75.0).</summary>
    /// <param name="scope">Fester Bereich der Seite, null = der aus der Anfrage.</param>
    /// <returns>null, wenn die Anfrage nichts taugt.</returns>
    public static List<View>? Change(List<View> list, ChangeRequest req, string? scope = null)
    {
        if (req.Op == "delete") return Delete(list, req.Name);
        if (req.Op == "default")
            // Checks und Jobs teilen sich die Vorlagen der Alarme, dort hat jeder Reiter seine eigene.
            return list.Find(v => Same(v.Name, req.Name)) is { } wanted ? [.. list.Select(v => v == wanted ? v with { Default = req.On } : v.Scope == "jobs" == (wanted.Scope == "jobs") ? v with { Default = false } : v)] : null;
        if (Customers.TagStore.CleanColor(req.Color) is not { } color) return null;
        if (req.Op == "save" && Clean(req.Name, req.State, scope ?? req.Scope) is { } view)
            // Beim Überschreiben des Filters bleibt die Farbe, wie sie ist.
            return list.Find(v => Same(v.Name, view.Name)) is var old ? Save(list, view with { Color = req.Color is null ? old?.Color : color.Length > 0 ? color : null, Default = old?.Default == true }) : null;
        if (req.Op == "edit" && list.FindIndex(v => Same(v.Name, req.Name)) is >= 0 and var at && Clean(req.NewName, list[at].State, list[at].Scope) is { } renamed)
        {
            // Ein Name, den schon eine andere Vorlage hat, würde sie verschlucken.
            if (list.Where((_, i) => i != at).Any(v => Same(v.Name, renamed.Name))) return null;
            return [.. list.Select((v, i) => i == at ? renamed with { Color = color.Length > 0 ? color : null, Default = v.Default } : v)];
        }
        return null;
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

    public const int MaxColumns = 80;

    /// <summary>Nur bekannte Schlüsselformen: Buchstaben (eingebaute Spalten) oder „cf:&lt;Guid&gt;“ (eigene Felder), ohne Doppelte.</summary>
    public static List<string>? CleanColumns(IEnumerable<string>? keys)
        => keys?.Where(IsColumn).Distinct().Take(MaxColumns).ToList();

    internal static bool IsColumn(string? k)
        => k is { Length: > 0 and <= 40 } && (k.All(char.IsAsciiLetter) || (k.StartsWith("cf:", StringComparison.Ordinal) && Guid.TryParse(k[3..], out _)));

    public static IEndpointRouteBuilder MapDeviceViews(this IEndpointRouteBuilder app)
    {
        ColumnLayouts.Map(app, "/api/me/device-columns", (u, json) => u.DeviceColumnsJson = json);
        TableLayouts.Map(app);
        TableLayouts.MapHiddenFiles(app);
        Customers.TagEndpoints.Map(app);

        // „import“ übernimmt einmalig die alten Vorlagen aus dem Browser, wenn das Profil noch keine hat.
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
            if (req.Op == "import")
            {
                if (list.Count == 0 && req.Import is { Count: > 0 } import)
                    foreach (var v in import.Take(MaxViews))
                        if (Clean(v.Name, v.State, v.Scope) is { } ok) list = Save(list, ok);
            }
            else if (Change(list, req) is { } next) list = next;
            else return Results.BadRequest();
            user.DeviceViewsJson = Serialize(list);
            await db.SaveChangesAsync(ct);
            return Results.Json(list, Texts.Web);
        }).RequireAuthorization();

        // Vorlagen des Activity Feeds und der Benutzerliste (ab 0.46.0).
        MapViews(app, "/api/me/audit-views", Permissions.AuditView, u => u.AuditViewsJson, (u, json) => u.AuditViewsJson = json);
        MapViews(app, "/api/me/work-views", Permissions.AuditViewTimes, u => u.WorkViewsJson, (u, json) => u.WorkViewsJson = json);
        MapViews(app, "/api/me/user-views", Permissions.UsersView, u => u.UserViewsJson, (u, json) => u.UserViewsJson = json);
        MapViews(app, "/api/me/alarm-views", Permissions.ChecksViewAlarms, u => u.AlarmViewsJson, (u, json) => u.AlarmViewsJson = json, any: true);
        MapViews(app, "/api/me/package-views", Permissions.ChecksViewPackages, u => u.PackageViewsJson, (u, json) => u.PackageViewsJson = json);
        Checks.AlarmPrefs.Map(app);
        return app;
    }

    private static void MapViews(IEndpointRouteBuilder app, string url, string permission, Func<UserEntity, string?> get, Action<UserEntity, string> set, bool any = false)
        => app.MapPost(url, async (ChangeRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            if (await users.GetAsync(ct) is var access && !(any ? access.HasAny(permission) : access.HasGlobal(permission))) return Results.Forbid();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct);
            if (user is null) return Results.Unauthorized();
            if (Change(Parse(get(user)), req) is not { } list) return Results.BadRequest();
            set(user, Serialize(list));
            await db.SaveChangesAsync(ct);
            return Results.Json(list, Texts.Web);
        }).RequireAuthorization();
}
