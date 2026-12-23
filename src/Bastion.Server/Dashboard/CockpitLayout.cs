using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Dashboard;

/// <summary>Welche Kacheln das Cockpit zeigt, in welcher Reihenfolge, und welche Bereiche (ab 0.55.0). Gespeichert je Benutzer.</summary>
public sealed record CockpitLayout(IReadOnlyList<string> Tiles, IReadOnlyList<string> Sections)
{
    /// <summary>Feste Bereiche mit Bezeichnung und Erklärung für den Dialog „Kachel hinzufügen“.</summary>
    public static readonly IReadOnlyList<(string Key, string Title, string Description)> AllSections =
    [
        ("updates", "Leiste „Updates ausstehend“", "Offene System- und Anwendungs-Updates, ganz oben"),
        ("software-updates", "Leiste „Software-Updates ausstehend“", "Offene Updates aus winget, Homebrew und weiteren Paketquellen, ganz oben"),
        ("heartbeats", "Verlauf der Online-Geräte", "Diagramm der letzten 24 Stunden"),
        ("status", "Status-Verteilung", "Ring mit online, offline und heruntergefahren"),
    ];

    public static readonly CockpitLayout Default = new(
        ["total", "online", "faults", "servers", "clients", "customers", "impaired", "maintenance", "new", "removed"], AllSections.Select(s => s.Key).ToList());

    public static CockpitLayout Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try
        {
            // 0.54.0 hat nur die ausgeblendeten Kacheln gespeichert.
            if (json.TrimStart().StartsWith('['))
                return JsonSerializer.Deserialize<List<string>>(json) is { } hidden ? Without(hidden) : Default;
            return JsonSerializer.Deserialize<CockpitLayout>(json, JsonSerializerOptions.Web)?.Clean() ?? Default;
        }
        catch (JsonException) { return Default; }
    }

    internal static CockpitLayout Without(IEnumerable<string> hidden) => new(Default.Tiles.Except(hidden).ToList(), Default.Sections.Except(hidden).ToList());

    /// <summary>Nur Kacheln, die es gibt, jede einmal; die Reihenfolge bleibt.</summary>
    public CockpitLayout Clean() => new((Tiles ?? []).Where(CockpitCatalog.Exists).Distinct().ToList(), Default.Sections.Intersect(Sections ?? []).ToList());

    public string ToJson() => JsonSerializer.Serialize(Clean(), JsonSerializerOptions.Web);

    public sealed record SaveRequest(List<string>? Tiles, List<string>? Sections);

    public static void Map(IEndpointRouteBuilder app)
        => app.MapPost("/api/me/cockpit", async (SaveRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid || await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct) is not { } user) return Results.Unauthorized();
            var layout = new CockpitLayout(req.Tiles ?? [], req.Sections ?? []).Clean();
            // Wer den Standard speichert, bekommt auch spätere Änderungen am Standard.
            user.CockpitJson = layout.Tiles.SequenceEqual(Default.Tiles) && layout.Sections.SequenceEqual(Default.Sections) ? null : layout.ToJson();
            await db.SaveChangesAsync(ct);
            return Results.Json(new { ok = true });
        }).RequireAuthorization();
}
