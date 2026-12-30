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

    /// <summary>Qualität einer Aufnahme (ab 0.113.0), siehe remote-record.js.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Records = [("small", "Klein"), ("normal", "Normal"), ("high", "Hoch")];

    public string Size { get; init; } = "0";
    public string Quality { get; init; } = "60";
    public string Fps { get; init; } = "20";
    public string Codec { get; init; } = "auto";
    public string Bitrate { get; init; } = "0";
    public string Record { get; init; } = "normal";
    public bool OneToOne { get; init; }
    public bool Clipboard { get; init; } = true;
    public bool HideCursor { get; init; }
    /// <summary>Desktop bei jeder Verbindung entschlacken. Beim Trennen stellt das Gerät ihn zurück.</summary>
    public bool Declutter { get; init; }

    /// <summary>Tasten wie die Windows-Taste oder Alt+Tab auch im Fenster an das Gerät schicken (ab 0.65.0), siehe remote-keys.js.</summary>
    public bool Shortcuts { get; init; }

    /// <summary>Im VPN Namen beim Kunden nachschlagen: die letzte Wahl des Benutzers (ab 0.65.0).</summary>
    public bool VpnNames { get; init; } = true;

    /// <summary>Wo Fernwartung, Shell, Dateien und die anderen Werkzeuge aufgehen (ab 0.67.0), siehe popup.js und overlay.js.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Places = [("window", "Eigenes Fenster"), ("tab", "Neuer Tab"), ("overlay", "Overlay auf der Seite")];

    public string OpenRemote { get; init; } = "window";
    public string OpenShell { get; init; } = "window";
    public string OpenFiles { get; init; } = "window";
    public string OpenEvents { get; init; } = "window";
    public string OpenRegistry { get; init; } = "window";
    /// <summary>Autostart und geplante Aufgaben (ab 0.68.8).</summary>
    public string OpenAutostart { get; init; } = "window";
    public string OpenScan { get; init; } = "window";
    public string OpenTunnel { get; init; } = "window";

    /// <summary>Einzelheiten im Inventar als Fenster in der Mitte oder als Leiste rechts (ab 0.71.0).</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> DetailPlaces = [("center", "Fenster in der Mitte"), ("right", "Leiste rechts")];
    public string Details { get; init; } = "center";
    /// <summary>Gezogene Breite der Leiste in Pixeln, 0 = wie ab Werk.</summary>
    public int DetailsWidth { get; init; }

    /// <summary>Werte, die nicht im Formular der Fernwartung stehen, aus dem bisherigen Stand übernehmen.</summary>
    public RemotePrefs KeepOthers(RemotePrefs? saved) => saved is null ? this
        : WithPlaces(saved) with { VpnNames = saved.VpnNames, DetailsWidth = saved.DetailsWidth };

    /// <summary>Nur übernehmen, wo die Werkzeuge aufgehen.</summary>
    public RemotePrefs WithPlaces(RemotePrefs from) => this with
    {
        OpenRemote = from.OpenRemote, OpenShell = from.OpenShell, OpenFiles = from.OpenFiles,
        OpenEvents = from.OpenEvents, OpenRegistry = from.OpenRegistry, OpenAutostart = from.OpenAutostart, OpenScan = from.OpenScan, OpenTunnel = from.OpenTunnel, Details = from.Details,
    };

    public static async Task<bool> VpnNamesAsync(BastionDbContext db, Guid user, CancellationToken ct)
        => Parse(await db.Users.Where(u => u.Id == user).Select(u => u.RemotePrefsJson).FirstOrDefaultAsync(ct))?.VpnNames ?? true;

    public static async Task SaveVpnNamesAsync(BastionDbContext db, Guid? user, bool on, CancellationToken ct)
    {
        if (await db.Users.FirstOrDefaultAsync(u => u.Id == user, ct) is not { } me) return;
        me.RemotePrefsJson = ((Parse(me.RemotePrefsJson) ?? new()) with { VpnNames = on }).ToJson();
        await db.SaveChangesAsync(ct);
    }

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
            Codec = Known(Codecs, Codec, standard.Codec), Bitrate = Known(Bitrates, Bitrate, standard.Bitrate), Record = Known(Records, Record, standard.Record),
            OpenRemote = Known(Places, OpenRemote, standard.OpenRemote), OpenShell = Known(Places, OpenShell, standard.OpenShell), OpenFiles = Known(Places, OpenFiles, standard.OpenFiles),
            OpenEvents = Known(Places, OpenEvents, standard.OpenEvents), OpenRegistry = Known(Places, OpenRegistry, standard.OpenRegistry), OpenAutostart = Known(Places, OpenAutostart, standard.OpenAutostart),
            OpenScan = Known(Places, OpenScan, standard.OpenScan), OpenTunnel = Known(Places, OpenTunnel, standard.OpenTunnel),
            Details = Known(DetailPlaces, Details, standard.Details), DetailsWidth = DetailsWidth is >= 420 and <= 8000 ? DetailsWidth : 0,
        };
    }

    public sealed record WidthRequest(int Width);

    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/me/remote-settings", async (RemotePrefs prefs, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (users.UserId is not { } uid) return Results.Unauthorized();
            var saved = Parse(await db.Users.Where(u => u.Id == uid).Select(u => u.RemotePrefsJson).FirstOrDefaultAsync(ct));
            var json = prefs.Clean().KeepOthers(saved ?? new()).ToJson();
            await db.Users.Where(u => u.Id == uid).ExecuteUpdateAsync(s => s.SetProperty(u => u.RemotePrefsJson, json), ct);
            return Results.NoContent();
        }).RequireAuthorization();
        app.MapPost("/api/me/details-width", async (WidthRequest req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (await db.Users.FirstOrDefaultAsync(u => u.Id == users.UserId, ct) is not { } me) return Results.Unauthorized();
            me.RemotePrefsJson = ((Parse(me.RemotePrefsJson) ?? new()) with { DetailsWidth = req.Width }).Clean().ToJson();
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization();
        return app;
    }
}
