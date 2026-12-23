using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Nullzeichen in Texten (ab 0.52.1, überall ab 0.70.0). In der Windows-Registrierung und in Angaben von Herstellern stehen sie manchmal
/// unsichtbar am Ende. PostgreSQL lehnt dann den ganzen Datensatz ab, und ein Vergleich mit dem sauberen Namen schlägt fehl. Der Agent entfernt
/// sie beim Auslesen und beim Senden, der Server beim Empfang und noch einmal vor dem Speichern.
/// </summary>
public static class CleanText
{
    public static string? Of(string? text) => text is not null && text.Contains('\0') ? text.Replace("\0", "") : text;

    /// <summary>
    /// Dasselbe für fertiges JSON: Dort steht das Zeichen als \u0000 im Text und würde erst beim Einlesen wieder zum
    /// Nullzeichen. Ein Text, der die sechs Zeichen selbst enthält (\\u0000), bleibt unverändert.
    /// </summary>
    public static string? Json(string? json)
    {
        const string Escape = "\\u0000";
        if (json is null || !json.Contains(Escape, StringComparison.Ordinal) || json.AsSpan().TrimStart() is not ['{' or '[' or '"', ..]) return json;
        var clean = new StringBuilder(json.Length);
        for (var i = 0; i < json.Length; i++)
        {
            if (json[i] != '\\' || i + 1 == json.Length) { clean.Append(json[i]); continue; }
            if (json.AsSpan(i).StartsWith(Escape, StringComparison.Ordinal)) { i += Escape.Length - 1; continue; }
            clean.Append(json[i]).Append(json[++i]);
        }
        return clean.ToString();
    }

    /// <summary>Beides: Text oder fertiges JSON in einem Text.</summary>
    public static string? Any(string? text) => Json(Of(text));
}

/// <summary>Entfernt Nullzeichen aus allem, was zwischen Agent und Server hin- und hergeht, auch aus JSON innerhalb einer Antwort.</summary>
public sealed class CleanTextConverter : JsonConverter<string>
{
    /// <summary>Wie <see cref="JsonSerializerOptions.Web"/>, für JSON innerhalb einer Antwort.</summary>
    public static readonly JsonSerializerOptions Web = new(JsonSerializerOptions.Web) { Converters = { new CleanTextConverter() } };

    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => CleanText.Any(reader.GetString());
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(CleanText.Any(value));
    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => CleanText.Of(reader.GetString())!;
    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(CleanText.Of(value)!);
}
