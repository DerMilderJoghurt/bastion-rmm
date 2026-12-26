using System.Globalization;
using System.Text.Json;

namespace Bastion.Sensors.Hardware;

/// <summary>Nachsichtiger Zugriff: Jede Karte lässt andere Felder weg, schreibt Zahlen als Text oder „N/A“ statt einer Zahl.</summary>
internal static class Json
{
    public static JsonElement At(this JsonElement e, params ReadOnlySpan<string> path)
    {
        foreach (var key in path) if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(key, out e)) return default;
        return e;
    }

    public static string? Str(this JsonElement e, params ReadOnlySpan<string> path) => At(e, path) is var v && v.ValueKind == JsonValueKind.String ? Text.Clean(v.GetString()) : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null;

    public static double? Num(this JsonElement e, params ReadOnlySpan<string> path)
    {
        var v = At(e, path);
        double n;
        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out n) || v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? double.IsFinite(n) ? n : null : null;
    }

    public static bool True(this JsonElement e, params ReadOnlySpan<string> path) => At(e, path).ValueKind == JsonValueKind.True;
    public static bool False(this JsonElement e, params ReadOnlySpan<string> path) => At(e, path).ValueKind == JsonValueKind.False;

    public static IEnumerable<JsonElement> List(this JsonElement e, params ReadOnlySpan<string> path) => At(e, path) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : [];

    /// <summary>Verweis auf eine andere Seite, bei alten iLO heißt er href.</summary>
    public static string? Link(this JsonElement e, params ReadOnlySpan<string> path) => At(e, path) is var v && (v.Str("@odata.id") ?? v.Str("href")) is { } link && RedfishClient.Local(new Uri(link, UriKind.RelativeOrAbsolute)) is { } local ? local : null;

    public static DateTime? Time(this JsonElement e, params ReadOnlySpan<string> path)
        => DateTimeOffset.TryParse(e.Str(path), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : null;
}
