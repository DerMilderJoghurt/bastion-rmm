using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bastion.Server.Agents;

/// <summary>
/// Entfernt Nullzeichen aus Texten der Agents (ab 0.52.1). In der Windows-Registrierung stehen Namen und Versionen von
/// Programmen manchmal mit Nullzeichen am Ende, und PostgreSQL lehnt den ganzen Datensatz dann ab.
/// </summary>
public sealed class CleanTextConverter : JsonConverter<string>
{
    /// <summary>Wie <see cref="JsonSerializerOptions.Web"/>, für JSON innerhalb einer Antwort.</summary>
    public static readonly JsonSerializerOptions Web = new(JsonSerializerOptions.Web) { Converters = { new CleanTextConverter() } };

    internal static string? Clean(string? text) => text is not null && text.Contains('\0') ? text.Replace("\0", "") : text;

    public override string? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Clean(reader.GetString());
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Clean(reader.GetString())!;
    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(value);
}
