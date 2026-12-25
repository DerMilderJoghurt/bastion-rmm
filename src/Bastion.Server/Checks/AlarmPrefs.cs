using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Was sich die Seite „Alarme“ je Benutzer merkt (ab 0.76.0). Spalten der Liste stehen wie bei jeder Tabelle in TableLayouts.</summary>
public sealed record AlarmPrefs
{
    public static readonly IReadOnlyList<string> Views = ["list", "table", "devices"];
    /// <summary>Zuletzt gewählte Ansicht. Eine Ansicht in der Adresse geht vor.</summary>
    public string View { get; init; } = "list";
    /// <summary>Sensoren, die in der Tabelle keine Spalte haben.</summary>
    public IReadOnlyList<string> Hidden { get; init; } = [];

    public AlarmPrefs Clean() => new() { View = Views.Contains(View) ? View : Views[0], Hidden = [.. (Hidden ?? []).Where(h => h is { Length: > 0 and <= 64 }).Distinct().Take(200)] };

    public static AlarmPrefs Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? new() : (JsonSerializer.Deserialize<AlarmPrefs>(json, JsonSerializerOptions.Web) ?? new()).Clean(); }
        catch (JsonException) { return new(); }
    }

    public static void Map(IEndpointRouteBuilder app) => app.MapPost("/api/me/alarm-prefs", async (AlarmPrefs prefs, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
    {
        try { await antiforgery.ValidateRequestAsync(http); }
        catch (AntiforgeryValidationException) { return Results.BadRequest(); }
        if (users.UserId is not { } uid) return Results.Unauthorized();
        var json = JsonSerializer.Serialize(prefs.Clean(), JsonSerializerOptions.Web);
        await db.Users.Where(u => u.Id == uid).ExecuteUpdateAsync(s => s.SetProperty(u => u.AlarmPrefsJson, json), ct);
        return Results.NoContent();
    }).RequireAuthorization();
}
