using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Bastion.Agent.Platform;

/// <summary>
/// Liest die Einstellungsdateien von macOS (.plist) in beiden Formaten, XML und binär (ab 0.56.0). Hunderte Dateien
/// über plutil zu lesen wäre viel zu langsam. Werte: string, long, double, bool, DateTimeOffset, byte[], List, Dictionary.
/// </summary>
public static class PropertyList
{
    private const int MaxBytes = 4 * 1024 * 1024, MaxDepth = 64, MaxNodes = 100_000;

    /// <summary>Die Einträge einer Datei; null, wenn sie fehlt, unlesbar ist oder keine Einträge mit Namen enthält.</summary>
    public static IReadOnlyDictionary<string, object?>? ReadFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length <= MaxBytes ? Parse(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static IReadOnlyDictionary<string, object?>? Parse(byte[] data)
    {
        try
        {
            return (data.AsSpan().StartsWith("bplist00"u8) ? new Binary(data).Root() : Xml(data)) as Dictionary<string, object?>;
        }
        catch (Exception ex) when (ex is XmlException or FormatException or InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException or InvalidOperationException)
        {
            return null;
        }
    }

    // ---- XML ----
    private static object? Xml(byte[] data)
    {
        // Die Dateien verweisen auf eine DTD bei apple.com: überspringen, nie laden.
        using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return XDocument.Load(reader).Root?.Elements().FirstOrDefault() is { } first ? Value(first, 0) : null;
    }

    private static object? Value(XElement e, int depth)
    {
        if (depth > MaxDepth) throw new InvalidDataException("Zu tief verschachtelt.");
        switch (e.Name.LocalName)
        {
            case "dict":
                var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                string? key = null;
                foreach (var child in e.Elements())
                {
                    if (child.Name.LocalName == "key") key = child.Value;
                    else if (key is not null) { dict[key] = Value(child, depth + 1); key = null; }
                }
                return dict;
            case "array": return e.Elements().Select(c => Value(c, depth + 1)).ToList();
            case "true": return true;
            case "false": return false;
            case "integer": return long.TryParse(e.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null;
            case "real": return double.TryParse(e.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
            case "date": return DateTimeOffset.TryParse(e.Value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
            case "data": return Convert.FromBase64String(e.Value);
            default: return e.Value;
        }
    }

    // ---- Binär („bplist00“) ----
    private sealed class Binary
    {
        private readonly byte[] _data;
        private readonly int _offsetSize, _refSize, _count, _root, _table;
        private int _nodes;

        public Binary(byte[] data)
        {
            if (data.Length < 40) throw new InvalidDataException("Zu kurz.");
            _data = data;
            var trailer = data.AsSpan(data.Length - 32);
            _offsetSize = trailer[6];
            _refSize = trailer[7];
            _count = checked((int)BinaryPrimitives.ReadUInt64BigEndian(trailer[8..]));
            _root = checked((int)BinaryPrimitives.ReadUInt64BigEndian(trailer[16..]));
            _table = checked((int)BinaryPrimitives.ReadUInt64BigEndian(trailer[24..]));
            if (_offsetSize is < 1 or > 8 || _refSize is < 1 or > 8) throw new InvalidDataException("Ungültiger Aufbau.");
        }

        public object? Root() => Read(_root, 0);

        private long Number(int at, int size)
        {
            long value = 0;
            foreach (var b in _data.AsSpan(at, size)) value = (value << 8) | b;
            return value;
        }

        private object? Read(int index, int depth)
        {
            // Verweise dürfen im Kreis zeigen, deshalb Tiefe und Anzahl begrenzen.
            if (index < 0 || index >= _count || depth > MaxDepth || ++_nodes > MaxNodes) throw new InvalidDataException("Ungültiger Verweis.");
            var at = checked((int)Number(checked(_table + index * _offsetSize), _offsetSize));
            int kind = _data[at] >> 4, low = _data[at] & 0x0F;
            at++;
            switch (kind)
            {
                case 0x0: return low switch { 8 => false, 9 => true, _ => null };
                case 0x1: return Number(at + Math.Max(0, (1 << low) - 8), Math.Min(8, 1 << low));
                case 0x2: return low == 2 ? BinaryPrimitives.ReadSingleBigEndian(_data.AsSpan(at, 4)) : BinaryPrimitives.ReadDoubleBigEndian(_data.AsSpan(at, 8));
                case 0x3: return new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(BinaryPrimitives.ReadDoubleBigEndian(_data.AsSpan(at, 8)));
                case 0x8: return Number(at, low + 1);
            }
            var length = low;
            if (low == 0x0F)
            {
                var size = 1 << (_data[at] & 0x0F);
                length = checked((int)Number(at + 1, size));
                at += 1 + size;
            }
            switch (kind)
            {
                case 0x4: return _data.AsSpan(at, length).ToArray();
                case 0x5: return Encoding.ASCII.GetString(_data, at, length);
                case 0x6: return Encoding.BigEndianUnicode.GetString(_data, at, checked(length * 2));
                case 0xA or 0xC:
                    var list = new List<object?>();
                    for (var i = 0; i < length; i++) list.Add(Read((int)Number(at + i * _refSize, _refSize), depth + 1));
                    return list;
                case 0xD:
                    var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                    for (var i = 0; i < length; i++)
                        if (Read((int)Number(at + i * _refSize, _refSize), depth + 1) is string key)
                            dict[key] = Read((int)Number(at + (length + i) * _refSize, _refSize), depth + 1);
                    return dict;
                default: throw new InvalidDataException("Unbekannter Typ.");
            }
        }
    }
}
