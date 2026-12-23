using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bastion.Shared.Contracts;

/// <summary>Große Listen gepackt übertragen: Mehrere Hundert Einträge wären sonst zu viel für eine Nachricht.</summary>
public static class Packed
{
    private const int MaxJsonBytes = 8 * 1024 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    public static string Write<T>(T value)
    {
        using var buffer = new MemoryStream();
        using (var packed = new BrotliStream(buffer, CompressionLevel.Optimal, leaveOpen: true)) JsonSerializer.Serialize(packed, value, Json);
        return Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>null, wenn der Text nicht lesbar oder ausgepackt zu groß ist.</summary>
    public static T? Read<T>(string? text) where T : class
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            using var packed = new BrotliStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
            using var json = new MemoryStream();
            var part = new byte[64 * 1024];
            for (int n; (n = packed.Read(part)) > 0;)
            {
                if (json.Length + n > MaxJsonBytes) return null;
                json.Write(part, 0, n);
            }
            return JsonSerializer.Deserialize<T>(json.GetBuffer().AsSpan(0, (int)json.Length), Json);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or InvalidOperationException or JsonException or IOException) { return null; }
    }
}
