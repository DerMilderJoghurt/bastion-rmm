using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.Languages;
using Bastion.Server.Upkeep;

namespace Bastion.Tests;

/// <summary>Notfallblatt als PDF (ab 0.95.0).</summary>
public partial class EmergencySheetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly EmergencyFacts Facts = new("https://rmm.example.com", true, "0.95.0", Now, true, false, "rmm.example.com", "", "Europe/Berlin", null, "https://github.com/example/bastion-rmm", null, 12, 3, 2,
        [new("a", 74_612_480, Now.AddDays(-1), "0.95.0", BackupReasons.Manual, null)]);
    private static readonly LanguageStore Languages = new();

    // Das Blatt fragt nur nach der englischen Fassung, alles andere steckt in den Angaben.
    private static EmergencySheet Service() => new(null!, null!, null!, null!, null!, null!, null!, Languages, null!, TimeProvider.System);

    private static byte[] Create(EmergencyFacts facts, Language? language = null)
    {
        var before = Texts.Current;
        try { Texts.Current = new(language ?? Language.German, DateStyle.For(null, language ?? Language.German)); return Service().Create(facts); }
        finally { Texts.Current = before; }
    }

    [GeneratedRegex(@"/Length (\d+) /Filter /FlateDecode >>\nstream\n")] private static partial Regex Stream();
    [GeneratedRegex(@"\((?<t>(?:\\.|[^\\)])*)\) Tj")] private static partial Regex Shown();
    [GeneratedRegex(@"\\(?:([0-7]{3})|(.))")] private static partial Regex Escaped();

    /// <summary>Alle Zeilen, wie sie auf den Seiten stehen. Umbrüche sind Leerzeichen.</summary>
    private static string Read(byte[] pdf)
    {
        var raw = Encoding.Latin1.GetString(pdf);
        var text = new StringBuilder();
        foreach (Match m in Stream().Matches(raw))
        {
            using var zip = new ZLibStream(new MemoryStream(pdf, m.Index + m.Length, int.Parse(m.Groups[1].Value)), CompressionMode.Decompress);
            using var reader = new StreamReader(zip, Encoding.ASCII);
            foreach (Match line in Shown().Matches(reader.ReadToEnd()))
                text.Append(Escaped().Replace(line.Groups["t"].Value, e => e.Groups[1].Success ? ((char)Convert.ToInt32(e.Groups[1].Value, 8)).ToString() : e.Groups[2].Value)).Append(' ');
        }
        return text.ToString();
    }

    [Fact]
    public void File_is_a_valid_pdf_with_correct_offsets()
    {
        var pdf = Create(Facts);
        var raw = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.7\n", raw);
        Assert.EndsWith("%%EOF\n", raw);
        var table = int.Parse(Regex.Match(raw, @"startxref\n(\d+)").Groups[1].Value);
        Assert.Equal("xref\n", raw[table..(table + 5)]);
        var offsets = Regex.Matches(raw[table..], @"(\d{10}) 00000 n \n").Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.True(offsets.Count >= 8);
        for (var i = 0; i < offsets.Count; i++) Assert.StartsWith($"{i + 1} 0 obj\n", raw[offsets[i]..]);
    }

    [Fact]
    public void Tells_what_this_server_needs()
    {
        var text = Read(Create(Facts));
        Assert.Contains("https://rmm.example.com/setup", text);
        Assert.Contains("BASTION_ADMIN_PASSWORD in der .env leeren", text);
        Assert.Contains("git clone https://github.com/example/bastion-rmm bastion-rmm", text);
        Assert.Contains("Ger\u00e4te: 12, Kunden: 3, Benutzer: 2", text);
        Assert.Contains("71,2 MB", text);
        Assert.DoesNotContain("Reverse Proxy", text);
        Assert.DoesNotContain("Ordner certs", text);
        Assert.DoesNotContain("RustDesk", text);

        var other = Read(Create(Facts with { Https = false, Proxies = "192.0.2.10", RustDeskHost = "rustdesk.example.com", Backups = [] }));
        Assert.Contains("Reverse Proxy", other);
        Assert.Contains("192.0.2.10", other);
        Assert.Contains("rustdesk.example.com", other);
        Assert.Contains("Es gibt noch keine Sicherung.", other);
        Assert.Contains("Ordner certs", Read(Create(Facts with { OwnCertificate = true })));
    }

    [GeneratedRegex("[äöüß]|(?<![A-Za-z])(der|die|das|und|nicht|kein|keine|wird|werden|für|mit|auf|ist|leer|Seite|hier|zuletzt|am)(?![A-Za-z])")] private static partial Regex LooksGerman();

    [Fact]
    public void Everything_is_translated()
    {
        foreach (var facts in (EmergencyFacts[])[Facts, Facts with { Https = false, Configured = false, Proxies = "192.0.2.10", RustDeskHost = "rustdesk.example.com", Backups = [], Image = "bastion:1" }, Facts with { OwnCertificate = true, SelfSignedNames = "" }])
        {
            var text = Read(Create(facts, Languages.Find("en")));
            Assert.Contains("Restoring Bastion", text);
            Assert.False(LooksGerman().IsMatch(text), string.Join(", ", LooksGerman().Matches(text).Select(m => text[Math.Max(0, m.Index - 30)..Math.Min(text.Length, m.Index + 30)])));
        }
    }

    [Fact]
    public void Languages_the_fonts_cannot_show_fall_back_to_english()
    {
        Language With(string value) => new("xx", "Test", "en-GB", new Dictionary<string, string> { ["Das brauchst du"] = value });
        Assert.Contains("What you need", Read(Create(Facts, With("Что нужно"))));
        Assert.Contains("Ce qu\u2019il", Read(Create(Facts, With("Ce qu’il vous faut"))).Replace('\u0092', '\u2019'));
    }

    [Fact]
    public void Long_values_stay_on_the_page()
    {
        var pdf = new PdfWriter();
        var url = "https://" + new string('a', 300) + ".example.com";
        var lines = pdf.Wrap($"Adresse {url} (alt)", PdfWriter.Font.Mono, 9, 300);
        Assert.All(lines, l => Assert.True(pdf.Measure(l, PdfWriter.Font.Mono, 9) <= 300));
        Assert.Contains(url, string.Concat(lines));
        Assert.Contains(new string('a', 40), Read(Create(Facts with { Url = url })));
    }

    [Fact]
    public void Special_characters_cannot_break_out_of_a_text()
        => Assert.Contains(@"a) Tj ET (b\", Read(Create(Facts with { SelfSignedNames = "a) Tj ET (b\\" })));
}
