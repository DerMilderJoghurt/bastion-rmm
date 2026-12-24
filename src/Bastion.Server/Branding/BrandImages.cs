using System.Buffers.Binary;
using System.Xml;

namespace Bastion.Server.Branding;

/// <summary>Bilder des Brandings (ab 0.70.3): welche es gibt und was sich hochladen lässt.</summary>
public static class BrandImages
{
    public const string LogoDark = "logo-dark", LogoLight = "logo-light", TrayDark = "tray-dark", TrayLight = "tray-light", Login = "login";
    public const int MaxLogo = 2 * 1024 * 1024, MaxLogin = 5 * 1024 * 1024, MaxTraySide = 1024, MaxTray = 300 * 1024;
    public static readonly IReadOnlyList<string> All = [LogoDark, LogoLight, TrayDark, TrayLight, Login];

    public static string Label(string kind) => kind switch
    {
        LogoDark => "Logo für dunklen Hintergrund", LogoLight => "Logo für hellen Hintergrund",
        TrayDark => "Symbol für dunkle Taskleiste", TrayLight => "Symbol für helle Taskleiste", _ => "Bild der Anmeldeseite",
    };

    /// <summary>Prüft am Inhalt, nicht am Namen oder am gemeldeten Typ.</summary>
    /// <returns>Der Bildtyp oder warum es nicht geht.</returns>
    public static (string? Type, string? Error) Check(string kind, byte[] data)
    {
        var limit = kind == Login ? MaxLogin : MaxLogo;
        if (data.Length == 0) return (null, $"{Label(kind)}: Die Datei ist leer.");
        if (data.Length > limit) return (null, $"{Label(kind)}: Das Bild ist zu groß (höchstens {limit / 1024 / 1024} MB).");
        var type = Pages.Customers.DetailsModel.ImageType(data);
        if (kind is TrayDark or TrayLight)
        {
            if (type != "image/png" || SizeOf(data) is not { } size) return (null, $"{Label(kind)}: Erlaubt ist nur PNG.");
            if (size.Width != size.Height) return (null, $"{Label(kind)}: Das Bild ist nicht quadratisch ({size.Width} × {size.Height} Pixel).");
            if (size.Width is < 16 or > MaxTraySide) return (null, $"{Label(kind)}: Das Bild muss zwischen 16 und {MaxTraySide} Pixel breit sein, am besten 256.");
            if (data.Length > MaxTray) return (null, $"{Label(kind)}: Die Datei ist zu groß (höchstens 300 KB). 256 × 256 Pixel reichen.");
            return (type, null);
        }
        if (type is "image/png" or "image/jpeg" or "image/webp") return (type, null);
        if (kind == Login) return (null, $"{Label(kind)}: Erlaubt sind PNG, JPEG und WEBP.");
        return IsSvg(data) switch
        {
            null => ("image/svg+xml", null),
            "" => (null, $"{Label(kind)}: Erlaubt sind SVG, PNG, JPEG und WEBP."),
            var why => (null, $"{Label(kind)}: {why}"),
        };
    }

    /// <summary>Maße eines PNG, null bei etwas anderem.</summary>
    public static (int Width, int Height)? SizeOf(ReadOnlySpan<byte> png)
        => png.Length < 24 || !png.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) || !png[12..16].SequenceEqual("IHDR"u8) ? null
            : (BinaryPrimitives.ReadInt32BigEndian(png[16..]), BinaryPrimitives.ReadInt32BigEndian(png[20..]));

    /// <summary>Ein SVG kann Skripte und Verweise nach außen enthalten. Beides hat in einem Logo nichts verloren.</summary>
    /// <returns>null = in Ordnung, "" = gar kein SVG, sonst der Grund.</returns>
    private static string? IsSvg(byte[] data)
    {
        const string outside = "Das SVG lädt etwas von außen nach. Bitte ohne externe Verweise speichern.", scripts = "Das SVG enthält Skripte. Bitte ohne Skripte speichern.";
        try
        {
            // Ohne DTD, also auch ohne eigene Entitäten, hinter denen sich etwas verstecken könnte.
            using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxLogo });
            var root = true;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.ProcessingInstruction && reader.Name.Equals("xml-stylesheet", StringComparison.OrdinalIgnoreCase)) return outside;
                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && LoadsOutside(reader.Value)) return outside;
                if (reader.NodeType != XmlNodeType.Element) continue;
                if (root && !reader.LocalName.Equals("svg", StringComparison.OrdinalIgnoreCase)) return "";
                root = false;
                if (reader.LocalName.ToLowerInvariant() is "script" or "foreignobject" or "iframe" or "embed" or "object" or "handler") return scripts;
                while (reader.MoveToNextAttribute())
                {
                    if (reader.Prefix == "xmlns" || reader.Name == "xmlns") continue;
                    if (reader.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase)) return scripts;
                    var value = reader.Value.Trim();
                    if (reader.LocalName.ToLowerInvariant() is "href" or "src" && value.Length > 0 && value[0] != '#' && !value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                        return value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ? scripts : outside;
                    if (LoadsOutside(value)) return outside;
                }
                reader.MoveToElement();
            }
            return root ? "" : null;
        }
        catch (XmlException) { return ""; }
    }

    private static bool LoadsOutside(string css)
    {
        if (css.Contains("@import", StringComparison.OrdinalIgnoreCase)) return true;
        for (var at = 0; (at = css.IndexOf("url(", at, StringComparison.OrdinalIgnoreCase)) >= 0;)
        {
            var target = css.AsSpan(at += 4).TrimStart().TrimStart("'\"").TrimStart();
            if (!target.StartsWith("#") && !target.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
