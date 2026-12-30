using System.Text;

namespace Bastion.Server.Languages;

/// <summary>Tabellen zum Speichern, mit Strichpunkt wie Excel sie im Deutschen erwartet.</summary>
public static class Csv
{
    /// <summary>Beginnt ein Wert wie eine Formel, stellt Bastion ein Hochkomma davor. Sonst führte Excel ihn aus.</summary>
    public static string Cell(string? text)
    {
        text ??= "";
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r') text = "'" + text;
        return text.AsSpan().ContainsAny(";\"\r\n") ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    public static byte[] Bytes(StringBuilder text) => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];
}
