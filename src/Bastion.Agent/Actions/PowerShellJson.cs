using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Liest JSON aus Windows PowerShell 5.1 (ab 0.108.0). Liefert ein Ausdruck dort gar nichts, etwa <c>$(if ($x) { … })</c> ohne „else“ oder eine Funktion ohne Ausgabe,
/// schreibt ConvertTo-Json <c>{}</c> statt <c>null</c>. PowerShell 7 macht das nicht mehr. Für einzelne Werte gilt <c>{}</c> hier deshalb als „nichts“.
/// </summary>
internal static class PowerShellJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web)
    {
        Converters = { new Lenient<string?>(), new Lenient<DateTimeOffset?>(), new Lenient<int?>(), new Lenient<long?>(), new Lenient<bool?>() },
    };

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Leere Antwort");

    /// <summary>Wo die Antwort nicht passt, fürs Log. Nennt nur den Namen des Feldes und die Stelle, nie den Inhalt.</summary>
    public static string Where(JsonException ex, string json)
        => $"unlesbar bei {(string.IsNullOrEmpty(ex.Path) ? "$" : ex.Path)}, Zeile {(ex.LineNumber ?? 0) + 1}, Stelle {ex.BytePositionInLine ?? 0}, {json.Length} Zeichen insgesamt";

    private sealed class Lenient<T> : JsonConverter<T>
    {
        public override bool HandleNull => true;

        public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                reader.Read();
                return reader.TokenType == JsonTokenType.EndObject ? default : throw new JsonException();
            }
            return JsonSerializer.Deserialize<T>(ref reader, CleanTextConverter.Web);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value, CleanTextConverter.Web);
        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => (T)(object)CleanText.Of(reader.GetString())!;
        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WritePropertyName((string)(object)value!);
    }
}
