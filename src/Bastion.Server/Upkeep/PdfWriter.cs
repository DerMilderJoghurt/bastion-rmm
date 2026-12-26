using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Bastion.Server.Upkeep;

/// <summary>
/// Schreibt einfache PDF-Dateien in A4 (ab 0.95.0): Text, Linien und Flächen. Die Schriften bringt jedes Anzeigeprogramm mit, deshalb braucht es weder eine Bibliothek noch
/// Schriftdateien. Dafür gibt es nur westeuropäische Zeichen, bei anderen wird <see cref="Lossy"/> wahr. Gerechnet wird in Punkt, von oben links.
/// </summary>
public sealed class PdfWriter
{
    public enum Font { Regular, Bold, Mono }

    public const double Width = 595, Height = 842;

    /// <summary>Breiten von Helvetica je Zeichen ab 32 in Tausendsteln der Schriftgröße, aus den Schriftdaten von Adobe.</summary>
    private static readonly int[] Regular =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584, 350,
        556, 350, 222, 556, 333, 1000, 556, 556, 333, 1000, 667, 333, 1000, 350, 611, 350, 350, 222, 222, 333, 333, 350, 556, 1000, 333, 1000, 500, 333, 944, 350, 500, 667,
        278, 333, 556, 556, 556, 556, 260, 556, 333, 737, 370, 556, 584, 333, 737, 333, 400, 584, 333, 333, 333, 556, 537, 278, 333, 333, 365, 556, 834, 834, 834, 611,
        667, 667, 667, 667, 667, 667, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611,
        556, 556, 556, 556, 556, 556, 889, 500, 556, 556, 556, 556, 278, 278, 278, 278, 556, 556, 556, 556, 556, 556, 556, 584, 611, 556, 556, 556, 556, 500, 556, 500,
    ];
    private static readonly int[] Bold =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611, 611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584, 350,
        556, 350, 278, 556, 500, 1000, 556, 556, 333, 1000, 667, 333, 1000, 350, 611, 350, 350, 278, 278, 500, 500, 350, 556, 1000, 333, 1000, 556, 333, 944, 350, 500, 667,
        278, 333, 556, 556, 556, 556, 280, 556, 333, 737, 370, 556, 584, 333, 737, 333, 400, 584, 333, 333, 333, 611, 556, 278, 333, 333, 365, 556, 834, 834, 834, 611,
        722, 722, 722, 722, 722, 722, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278, 722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611,
        556, 556, 556, 556, 556, 556, 889, 556, 556, 556, 556, 556, 278, 278, 278, 278, 611, 611, 611, 611, 611, 611, 611, 584, 611, 611, 611, 611, 611, 556, 611, 556,
    ];
    /// <summary>Zeichen 128 bis 159 der Kodierung WinAnsi, die übrigen entsprechen Latin-1.</summary>
    private const string Special = "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0\0‘’“”•–—˜™š›œ\0žŸ";

    private readonly List<StringBuilder> _pages = [];
    private StringBuilder _page = new();

    /// <summary>Ein Zeichen ließ sich nicht schreiben, an seiner Stelle steht ein Fragezeichen.</summary>
    public bool Lossy { get; private set; }
    public int Pages => _pages.Count;

    public void AddPage() => _pages.Add(_page = new());
    /// <summary>Für Fußzeilen, wenn die Zahl der Seiten feststeht.</summary>
    public void GoTo(int page) => _page = _pages[page];

    private byte[] Encode(string text)
    {
        var bytes = new List<byte>(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormC))
        {
            if (Code(c) is { } code) { bytes.Add(code); continue; }
            // „ł“ oder „č“ gibt es hier nicht. Ohne Häkchen bleibt ein Name wenigstens lesbar.
            var plain = c.ToString().Normalize(NormalizationForm.FormD)[0];
            bytes.Add(Code(plain) ?? (byte)'?');
            Lossy = true;
        }
        return [.. bytes];
    }

    private static byte? Code(char c) => c is >= ' ' and <= '~' or >= '\u00a0' and <= '\u00ff' ? (byte)c : c != '\0' && Special.IndexOf(c) is >= 0 and var i ? (byte)(128 + i) : char.IsControl(c) ? (byte)' ' : null;

    private double Measure(byte[] text, Font font, double size) => font == Font.Mono ? text.Length * .6 * size : text.Sum(b => (font == Font.Bold ? Bold : Regular)[b - 32]) * size / 1000;
    public double Measure(string text, Font font, double size) => Measure(Encode(text), font, size);

    /// <summary>Bricht an Leerzeichen um. Was allein zu breit ist, etwa eine lange Adresse, wird geteilt.</summary>
    public List<string> Wrap(string text, Font font, double size, double width)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var next in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var word = next;
            if (line.Length > 0 && Measure($"{line} {word}", font, size) <= width) { line = $"{line} {word}"; continue; }
            if (line.Length > 0) lines.Add(line);
            while (word.Length > 1 && Measure(word, font, size) > width)
            {
                var fits = word.Length - 1;
                while (fits > 1 && Measure(word[..fits], font, size) > width) fits--;
                lines.Add(word[..fits]);
                word = word[fits..];
            }
            line = word;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Color(int rgb) => $"{N((rgb >> 16 & 255) / 255d)} {N((rgb >> 8 & 255) / 255d)} {N((rgb & 255) / 255d)}";

    /// <param name="y">Grundlinie der Schrift.</param>
    public void Text(string text, double x, double y, Font font, double size, int rgb)
        => _page.Append($"BT /F{(int)font + 1} {N(size)} Tf {Color(rgb)} rg {N(x)} {N(Height - y)} Td {Literal(Encode(text))} Tj ET\n");

    public void Fill(double x, double y, double width, double height, int rgb) => _page.Append($"{Color(rgb)} rg {N(x)} {N(Height - y - height)} {N(width)} {N(height)} re f\n");
    public void Line(double x1, double x2, double y, int rgb, double thickness = .6) => _page.Append($"{Color(rgb)} RG {N(thickness)} w {N(x1)} {N(Height - y)} m {N(x2)} {N(Height - y)} l S\n");

    private static string Literal(byte[] text)
    {
        var sb = new StringBuilder("(");
        foreach (var b in text)
        {
            if (b is (byte)'(' or (byte)')' or (byte)'\\') sb.Append('\\').Append((char)b);
            else if (b < 128) sb.Append((char)b);
            else sb.Append('\\').Append(Convert.ToString(b, 8));
        }
        return sb.Append(')').ToString();
    }

    public byte[] Save(string title, string language, DateTimeOffset created)
    {
        using var file = new MemoryStream();
        var offsets = new List<long>();
        void Write(string text) => file.Write(Encoding.ASCII.GetBytes(text));
        void Begin() { offsets.Add(file.Position); Write($"{offsets.Count} 0 obj\n"); }
        void Object(string body) { Begin(); Write(body + "\nendobj\n"); }

        // 1 Katalog, 2 Seitenbaum, 3 bis 5 Schriften, 6 Angaben zur Datei, danach je Seite die Seite und ihr Inhalt.
        Write("%PDF-1.7\n");
        file.Write([(byte)'%', 0xe2, 0xe3, 0xcf, 0xd3, (byte)'\n']);
        Object($"<< /Type /Catalog /Pages 2 0 R /Lang {Literal(Encode(language))} /ViewerPreferences << /DisplayDocTitle true >> >>");
        Object($"<< /Type /Pages /Count {_pages.Count} /Kids [{string.Join(' ', _pages.Select((_, i) => $"{7 + 2 * i} 0 R"))}] >>");
        foreach (var name in (string[])["Helvetica", "Helvetica-Bold", "Courier"]) Object($"<< /Type /Font /Subtype /Type1 /BaseFont /{name} /Encoding /WinAnsiEncoding >>");
        Object($"<< /Title <FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(title))}> /Producer (Bastion RMM) /CreationDate (D:{created.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}Z) >>");
        for (var i = 0; i < _pages.Count; i++)
        {
            Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(Width)} {N(Height)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >> >> /Contents {8 + 2 * i} 0 R >>");
            using var packed = new MemoryStream();
            using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(Encoding.ASCII.GetBytes(_pages[i].ToString()));
            Begin();
            Write($"<< /Length {packed.Length} /Filter /FlateDecode >>\nstream\n");
            packed.WriteTo(file);
            Write("\nendstream\nendobj\n");
        }
        var table = file.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Write($"{offset:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info 6 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return file.ToArray();
    }
}
