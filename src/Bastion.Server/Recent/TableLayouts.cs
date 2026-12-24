using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Recent;

/// <summary>Spalten einer Tabelle, deren Zeilen die Seite selbst schreibt (ab 0.70.1, js/columns.js).</summary>
/// <param name="Columns">Reihenfolge der sichtbaren Spalten; null = wie ab Werk.</param>
/// <param name="Hidden">Ausgeblendete Spalten. Eine Spalte, die später dazukommt, steht in keiner der Listen und ist deshalb zu sehen.</param>
/// <param name="Widths">Selbst gezogene Breiten in Pixeln.</param>
/// <param name="Auto">Breiten richten sich nach dem Inhalt.</param>
public sealed record TableLayout(List<string>? Columns = null, List<string>? Hidden = null, Dictionary<string, int>? Widths = null, bool Auto = true)
{
    public bool IsDefault => Columns is null && Hidden is null && Widths is null && Auto;

    public TableLayout Clean()
    {
        static List<string>? Keys(List<string>? keys) => keys?.Where(TableLayouts.IsKey).Distinct().Take(DeviceViews.MaxColumns).ToList() is { Count: > 0 } list ? list : null;
        var widths = Widths?.Where(w => TableLayouts.IsKey(w.Key)).Take(DeviceViews.MaxColumns).ToDictionary(w => w.Key, w => Math.Clamp(w.Value, ColumnLayout.MinWidth, ColumnLayout.MaxWidth));
        return new(Keys(Columns), Keys(Hidden), widths is { Count: > 0 } ? widths : null, Auto || widths is not { Count: > 0 });
    }
}

/// <summary>Alle selbst eingestellten Tabellen eines Benutzers, je Name aus data-cols.</summary>
public static class TableLayouts
{
    public const int MaxTables = 200;
    public sealed record ChangeRequest(string? Table, TableLayout? Layout);

    internal static bool IsKey(string? k) => k is { Length: > 0 and <= 60 } && k.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or ':');

    public static Dictionary<string, TableLayout> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, TableLayout>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Text fürs Profil. Eine Tabelle wie ab Werk braucht keinen Eintrag, null = gar keine.</summary>
    public static string? Set(string? json, string table, TableLayout? layout)
    {
        var all = Parse(json);
        all.Remove(table);
        if (layout?.Clean() is { IsDefault: false } clean && all.Count < MaxTables) all[table] = clean;
        return all.Count == 0 ? null : JsonSerializer.Serialize(all, JsonSerializerOptions.Web);
    }

    public sealed record HiddenFilesRequest(bool Show);

    /// <summary>Das Auge in den Dateibrowsern (ab 0.71.0).</summary>
    public static void MapHiddenFiles(IEndpointRouteBuilder app) => app.MapPost("/api/me/hidden-files",
        async (HiddenFilesRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            await db.Users.Where(u => u.Id == uid).ExecuteUpdateAsync(s => s.SetProperty(u => u.ShowHiddenFiles, req.Show), ct);
            return Results.NoContent();
        }).RequireAuthorization();

    public static void Map(IEndpointRouteBuilder app) => app.MapPost("/api/me/table-columns",
        async (ChangeRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (!IsKey(req.Table)) return Results.BadRequest();
            if (users.UserId is not { } uid || await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct) is not { } user) return Results.Unauthorized();
            user.TableLayoutsJson = Set(user.TableLayoutsJson, req.Table!, req.Layout);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization();
}
