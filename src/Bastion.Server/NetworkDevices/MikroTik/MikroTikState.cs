using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

using Rows = List<Dictionary<string, string>>;

/// <summary>Der zuletzt gelesene Stand eines Routers.</summary>
public sealed class MikroTikState(IReadOnlyDictionary<string, Rows> areas)
{
    public IReadOnlyDictionary<string, Rows> Areas => areas;
    /// <summary>null = der Router hat diesen Bereich nicht.</summary>
    public Rows? Rows(string area) => areas.GetValueOrDefault(area);
    public Rows Many(string area) => areas.GetValueOrDefault(area) ?? [];
    public IReadOnlyDictionary<string, string> One(string key) => areas.GetValueOrDefault(key)?.FirstOrDefault() ?? [];

    public string? Version => One("resource").Get("version");
    public int Major => Ros.Version(Version)?.Major ?? 0;
    public string Board => One("routerboard").Get("model") ?? One("resource").Get("board-name") ?? "MikroTik";
    public string? Identity => One("identity").Get("name");
    public string? Latest => One("update").Get("latest-version");
    /// <summary>Gibt es im gewählten Kanal eine neuere Version? null = noch nicht nachgesehen.</summary>
    public bool? Outdated => Ros.Version(Latest) is { } latest && Ros.Version(Version) is { } now ? latest > now : null;
    /// <summary>Die Firmware des Geräts („RouterBOOT“) ist älter als das installierte RouterOS.</summary>
    public bool FirmwareBehind => One("routerboard") is var b && b.Get("current-firmware") is { } current && b.Get("upgrade-firmware") is { } next && current != next;

    public static MikroTikState? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<Dictionary<string, Rows>>(json) is { } areas ? new(areas) : null; }
        catch (JsonException) { return null; }
    }

    public static async Task<MikroTikState?> LoadAsync(BastionDbContext db, Guid device, CancellationToken ct)
        => Parse(await db.MikroTiks.AsNoTracking().Where(m => m.DeviceId == device).Select(m => m.DataJson).FirstOrDefaultAsync(ct));

    /// <summary>Übernimmt eine Abfrage. Speichern muss der Aufrufer.</summary>
    /// <param name="only">Es wurden nur diese Bereiche gelesen, die anderen bleiben.</param>
    public static async Task StoreAsync(BastionDbContext db, Guid device, IReadOnlyDictionary<string, Rows> areas, string via, DateTimeOffset now, bool only, CancellationToken ct)
    {
        var row = await db.MikroTiks.FirstOrDefaultAsync(m => m.DeviceId == device, ct);
        if (row is null) db.MikroTiks.Add(row = new() { DeviceId = device });
        var before = Parse(row.DataJson);
        var all = new Dictionary<string, Rows>(areas);
        // Protokoll und Dateien liest nur, wer hinsieht. Bis zum nächsten Mal bleibt der letzte Stand.
        foreach (var (key, rows) in before?.Areas ?? new Dictionary<string, Rows>()) if (only || key is "log" or "files") all.TryAdd(key, rows);
        // Nach neuen Versionen sucht Bastion einmal am Tag. Dazwischen vergisst der Router das Ergebnis bei jedem Neustart.
        if (all.GetValueOrDefault("update")?.FirstOrDefault() is { } update && !update.ContainsKey("latest-version") && before?.One("update") is { } known && known.Get("latest-version") is { } latest && known.Get("channel") == update.GetValueOrDefault("channel")) update["latest-version"] = latest;
        var state = new MikroTikState(all);
        (row.DataJson, row.Via, row.AtUtc) = (JsonSerializer.Serialize(all), via, only ? row.AtUtc ?? now : now);
        (row.Version, row.Latest, row.Channel) = (Clip(state.Version), Clip(state.Latest), Clip(state.One("update").Get("channel")));
    }

    private static string? Clip(string? text) => text is { Length: > 64 } ? text[..64] : text;
}
