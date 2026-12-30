using System.Text;
using Bastion.Server.Data;

namespace Bastion.Server.Ai;

/// <summary>Eine Datei, so wie sie zum Anbieter geht.</summary>
public sealed record AiAttachment(string Name, string Kind, string Type, byte[] Data);

/// <summary>Was ein Modell außer Text versteht.</summary>
public sealed record AiSkills(bool Images, bool Pdf)
{
    public static readonly AiSkills All = new(true, true);
    public bool Has(string kind) => kind switch { AiFileEntity.Image => Images, AiFileEntity.Pdf => Pdf, _ => true };
}

/// <summary>Bilder und Dateien im KI-Chat (ab 0.113.0). Was eine Datei ist, entscheidet ihr Inhalt. Namen und Angaben des Browsers zählen nicht.</summary>
public static class AiFiles
{
    public const int MaxImage = 5 * 1024 * 1024, MaxPdf = 20 * 1024 * 1024, MaxText = 2 * 1024 * 1024, MaxChars = 200_000, MaxFiles = 10;
    /// <summary>So viel geht je Anfrage höchstens mit. Als Text verpackt wird daraus ein Drittel mehr, und bei 32 MB ist bei den Anbietern Schluss.</summary>
    internal const int MaxSent = 20 * 1024 * 1024;

    /// <returns>Art, Typ und Inhalt zum Speichern, oder warum es nicht geht.</returns>
    public static (string Kind, string Type, byte[] Data, string? Problem) Look(byte[] data)
    {
        (string, string, byte[], string?) No(string why) => ("", "", [], why);
        if (data.Length == 0) return No("Die Datei ist leer.");
        var type = data switch
        {
            [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
            [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
            [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..] => "image/gif",
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "image/webp",
            [(byte)'%', (byte)'P', (byte)'D', (byte)'F', (byte)'-', ..] => "application/pdf",
            _ => "",
        };
        if (type == "application/pdf") return data.Length > MaxPdf ? No("Eine PDF-Datei darf höchstens 20 MB groß sein.") : (AiFileEntity.Pdf, type, data, null);
        if (type.Length > 0) return data.Length > MaxImage ? No("Ein Bild darf höchstens 5 MB groß sein.") : (AiFileEntity.Image, type, data, null);
        if (data.Length > MaxText) return No("Eine Textdatei darf höchstens 2 MB groß sein.");
        return Text(data) is { } text ? (AiFileEntity.Plain, "text/plain", Encoding.UTF8.GetBytes(text), null) : No("Diese Art von Datei geht hier nicht. Möglich sind Bilder, PDF und Textdateien.");
    }

    /// <summary>null = kein Text. Alte Windows-Protokolle kommen oft in UTF-16 oder Windows-1252.</summary>
    internal static string? Text(byte[] data)
    {
        string text;
        if (data is [0xFF, 0xFE, ..]) text = Encoding.Unicode.GetString(data, 2, data.Length - 2);
        else if (data is [0xFE, 0xFF, ..]) text = Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        else
            try { text = new UTF8Encoding(false, true).GetString(data); }
            catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(data); }
        text = text.TrimStart('\uFEFF');
        // Ein paar Steuerzeichen stehen auch in Protokollen, viele nur in Programmen und Archiven.
        var odd = text.Count(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t' or '\f' or '\u001b'));
        return odd > text.Length / 200 ? null : text.Replace("\0", "", StringComparison.Ordinal);
    }

    /// <summary>Eine Textdatei für das Gespräch. Die Klammer kann ihr Inhalt nicht selbst schließen.</summary>
    internal static string Block(string name, string text)
    {
        if (text.Length > MaxChars) text = text[..MaxChars] + "\n" + Texts.Say("[Gekürzt. Die Datei ist länger.]");
        return $"<datei name=\"{name.Replace('"', '\'').Replace('<', '(').Replace('>', ')')}\">\n" + text.Replace("</datei", "<\\/datei", StringComparison.OrdinalIgnoreCase) + "\n</datei>";
    }
}
