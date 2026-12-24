using System.Buffers.Binary;
using System.Text;

namespace Bastion.Agent.Actions;

/// <summary>Schreibt .reg-Dateien, wie sie regedit beim Exportieren anlegt (Fassung 5.00).</summary>
public static class RegistryFile
{
    public const string Head = "Windows Registry Editor Version 5.00\r\n";
    private const int Width = 80;

    public static string Key(string path) => $"\r\n[{path}]\r\n";

    /// <param name="type">Nummer des Typs, wie ihn Windows speichert (1 = REG_SZ, 4 = REG_DWORD …). Auch unbekannte Typen kommen so heil zurück.</param>
    public static string Value(string name, int type, ReadOnlySpan<byte> data)
    {
        var left = name.Length == 0 ? "@=" : $"\"{Escape(name)}\"=";
        if (type == 1 && Plain(data) is { } text) return $"{left}\"{Escape(text)}\"\r\n";
        if (type == 4 && data.Length == 4) return $"{left}dword:{BinaryPrimitives.ReadUInt32LittleEndian(data):x8}\r\n";
        left += type == 3 ? "hex:" : $"hex({type:x}):";
        var result = new StringBuilder(left, left.Length + data.Length * 3 + data.Length / 8);
        var column = left.Length;
        for (var i = 0; i < data.Length; i++)
        {
            result.Append(data[i].ToString("x2"));
            if (i == data.Length - 1) break;
            result.Append(',');
            if ((column += 3) <= Width - 4) continue;
            result.Append("\\\r\n  ");
            column = 2;
        }
        return result.Append("\r\n").ToString();
    }

    /// <summary>Text, der sich in Anführungszeichen schreiben lässt. Ohne Nullzeichen am Ende, mit Zeilenumbruch oder Nullzeichen mittendrin gehen nur die Bytes ohne Verlust.</summary>
    private static string? Plain(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2 || data.Length % 2 != 0) return null;
        var text = Encoding.Unicode.GetString(data);
        return text[^1] == '\0' && text.AsSpan(0, text.Length - 1).IndexOfAny('\0', '\r', '\n') < 0 ? text[..^1] : null;
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
