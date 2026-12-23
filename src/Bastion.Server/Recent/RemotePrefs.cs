using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Recent;

/// <summary>
/// Einstellungen der Fernwartung im Benutzerprofil (ab 0.64.0, vorher nur im Browser). Die Namen sind dieselben wie in remote.js.
/// </summary>
public sealed record RemotePrefs
{
    public static readonly IReadOnlyList<(string Value, string Label)> Sizes = [("0", "Original"), ("1080", "bis 1080p"), ("720", "bis 720p"), ("540", "bis 540p")];
    public static readonly IReadOnlyList<(string Value, string Label)> Qualities = [("35", "Niedrig (wenig Bandbreite)"), ("60", "Mittel"), ("80", "Hoch"), ("92", "Sehr hoch")];
    public static readonly IReadOnlyList<(string Value, string Label)> Rates = [.. new[] { 5, 10, 20, 30, 60, 90 }.Select(n => (n.ToString(), $"{n} Bilder/s"))];
    public static readonly IReadOnlyList<(string Value, string Label)> Codecs = [("auto", "Automatisch"), ("jpeg", "JPEG (Kacheln)"), ("h264", "H.264"), ("vp9", "VP9"), ("av1", "AV1")];
    public static readonly IReadOnlyList<(string Value, string Label)> Bitrates = [("0", "Automatisch"), .. new[] { 1, 2, 4, 8, 16, 30 }.Select(n => ($"{n}000", $"{n} Mbit/s"))];

    public string Size { get; init; } = "0";
    public string Quality { get; init; } = "60";
    public string Fps { get; init; } = "20";
    public string Codec { get; init; } = "auto";
    public string Bitrate { get; init; } = "0";
    public bool OneToOne { get; init; }
    public bool Clipboard { get; init; } = true;
    public bool HideCursor { get; init; }
    /// <summary>Desktop bei jeder Verbindung entschlacken. Beim Trennen stellt das Gerät ihn zurück.</summary>
    public bool Declutter { get; init; }

    /// <summary>Tasten wie die Windows-Taste oder Alt+Tab auch im Fenster an das Gerät schicken (ab 0.65.0), siehe remote-keys.js.</summary>
    public bool Shortcuts { get; init; }

    public static RemotePrefs? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<RemotePrefs>(json, JsonSerializerOptions.Web)?.Clean(); }
        catch (JsonException) { return null; }
    }

    /// <summary>Unbekannte Werte fallen auf den Standard zurück.</summary>
    public RemotePrefs Clean()
    {
        var standard = new RemotePrefs();
        static string Known(IReadOnlyList<(string Value, string Label)> list, string? value, string fallback) => list.Any(x => x.Value == value) ? value! : fallback;
        return this with
        {
            Size = Known(Sizes, Size, standard.Size), Quality = Known(Qualities, Quality, standard.Quality), Fps = Known(Rates, Fps, standard.Fps),
            Codec = Known(Codecs, Codec, standard.Codec), Bitrate = Known(Bitrates, Bitrate, standard.Bitrate),
        };
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/me/remote-settings", async (RemotePrefs prefs, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            var json = prefs.Clean().ToJson();
            await db.Users.Where(u => u.Id == uid).ExecuteUpdateAsync(s => s.SetProperty(u => u.RemotePrefsJson, json), ct);
            return Results.NoContent();
        }).RequireAuthorization();
        return app;
    }
}
