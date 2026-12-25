using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Recent;

/// <summary>Spalten einer großen Tabelle im Benutzerprofil: Auswahl mit Reihenfolge und (ab 0.70.1) Breiten.</summary>
/// <param name="Columns">In Anzeige-Reihenfolge; null = Standard.</param>
/// <param name="Widths">Selbst gezogene Breiten in Pixeln je Spalte.</param>
/// <param name="Rev">Welche neuen Spalten die Auswahl schon kennt, siehe <see cref="Current"/>.</param>
/// <param name="Auto">Breiten richten sich nach dem Inhalt; <paramref name="Widths"/> bleiben gemerkt, gelten aber nicht.</param>
public sealed record ColumnLayout(List<string>? Columns, Dictionary<string, int>? Widths = null, bool Auto = true, int Rev = 0)
{
    public const int MinWidth = 40, MaxWidth = 2000;
    /// <summary>Eins höher, wenn eine Liste eine neue Spalte bekommt, die auch in einer selbst gewählten Auswahl erscheinen soll. 1 = „Sitzung“ in der Geräteliste (0.70.4), 2 = „Checks“ in der Geräteliste (0.79.0).</summary>
    public const int Current = 2;

    /// <summary>Bis 0.70.0 stand im Profil nur die Liste der Schlüssel. Sie läuft einmal durch <paramref name="upgrade"/>, für neue und umbenannte Spalten.</summary>
    /// <param name="newer">Bekommt die Auswahl und ihren Stand (<see cref="Rev"/>) und ergänzt, was seitdem dazukam.</param>
    public static ColumnLayout Parse(string? json, Func<List<string>, List<string>> upgrade, Func<List<string>, int, List<string>>? newer = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(Columns: null);
        try
        {
            if (json.TrimStart().StartsWith('['))
                return DeviceViews.CleanColumns(JsonSerializer.Deserialize<List<string>>(json)) is { Count: > 0 } old ? New(new(upgrade(old))) : new(Columns: null);
            return JsonSerializer.Deserialize<ColumnLayout>(json, JsonSerializerOptions.Web) is { } stored ? stored.Rev < Current ? New(stored.Clean(), stored.Rev) : stored.Clean() : new(Columns: null);
        }
        catch (JsonException) { return new(Columns: null); }
        ColumnLayout New(ColumnLayout old, int rev = 0) => newer is null || old.Columns is null ? old : old with { Columns = newer(old.Columns, rev) };
    }

    /// <summary>Text fürs Profil, null = alles wie ab Werk.</summary>
    public string? Serialize() => Columns is null && Widths is null && Auto ? null : JsonSerializer.Serialize(this with { Rev = Current }, JsonSerializerOptions.Web);

    /// <summary>Nur bekannte Schlüsselformen und brauchbare Breiten. Eine leere Auswahl heißt Standard.</summary>
    public ColumnLayout Clean()
    {
        var widths = Widths?.Where(w => DeviceViews.IsColumn(w.Key)).Take(DeviceViews.MaxColumns).ToDictionary(w => w.Key, w => Math.Clamp(w.Value, MinWidth, MaxWidth));
        return new(DeviceViews.CleanColumns(Columns) is { Count: > 0 } columns ? columns : null, widths is { Count: > 0 } ? widths : null, Auto || widths is not { Count: > 0 });
    }

    /// <summary>Fügt neue Spalten hinter einer vorhandenen ein, ohne diese am Ende.</summary>
    internal static List<string> InsertAfter(List<string> columns, string after, params string[] added)
    {
        var next = columns.ToList();
        var fresh = added.Where(k => !next.Contains(k)).ToList();
        var at = next.IndexOf(after);
        next.InsertRange(at < 0 ? next.Count : at + 1, fresh);
        return next;
    }
}

/// <summary>Welche Spalten eine alte Auswahl dazubekommt, und der Weg ins Profil.</summary>
public static class ColumnLayouts
{
    /// <summary>Geräteliste: Die Updates standen bis 0.70.0 mit in der Spalte „Agent“, „Sitzung“ gibt es seit 0.70.4, „Checks“ seit 0.79.0.</summary>
    public static ColumnLayout Devices(string? json) => ColumnLayout.Parse(json, old => ColumnLayout.InsertAfter(old, "agent", "updates"), (old, rev) =>
        ColumnLayout.InsertAfter(rev < 1 ? ColumnLayout.InsertAfter(old, "user", "session") : old, "status", "checks"));

    /// <summary>Hardware: „OS-Release“ und die zweite Zeile unter „Betriebssystem“ sind jetzt die Spalten „Funktionsupdate“ und „Build“.</summary>
    public static ColumnLayout Hardware(string? json) => ColumnLayout.Parse(json, old =>
    {
        var next = old.ToList();
        if (!next.Contains("os") && next.IndexOf("osRelease") is >= 0 and var at) next.InsertRange(at, ["osFeature", "osBuild"]);
        next.Remove("osRelease");
        return next.Contains("os") ? ColumnLayout.InsertAfter(next, "os", "osFeature", "osBuild") : next;
    });

    /// <summary>Speichert Auswahl und Breiten zusammen. Ohne Auswahl gilt wieder der Standard.</summary>
    public static void Map(IEndpointRouteBuilder app, string url, Action<UserEntity, string?> set)
        => app.MapPost(url, async (ColumnLayout req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid || await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct) is not { } user) return Results.Unauthorized();
            var layout = req.Clean();
            set(user, layout.Serialize());
            await db.SaveChangesAsync(ct);
            return Results.Json(layout, Texts.Web);
        }).RequireAuthorization();
}
