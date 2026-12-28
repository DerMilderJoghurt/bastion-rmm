using System.Buffers.Binary;
using System.Text;

namespace Bastion.Server.OwnPackages;

/// <summary>
/// Liest einzelne Ströme aus einer Verbunddatei von Windows (MSI). Bastion läuft unter Linux, dort gibt es Windows Installer nicht.
/// Die Datei kommt von außen: Jede Kette ist begrenzt, jeder Wert wird vor dem Lesen geprüft, Fehler enden in <see cref="InvalidDataException"/>.
/// </summary>
internal sealed class CompoundFile
{
    public static ReadOnlySpan<byte> Magic => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private const uint End = 0xFFFFFFFE, MaxRegular = 0xFFFFFFFA;
    /// <summary>Größer wird keiner der Ströme, die Bastion liest.</summary>
    private const int MaxStream = 64 * 1024 * 1024;

    private readonly Stream _file;
    private readonly long _start;
    private readonly int _sector, _mini;
    private readonly uint _cutoff;
    private readonly uint[] _fat, _miniFat;
    private readonly byte[] _miniStream;
    private readonly Dictionary<string, (uint Start, long Size)> _streams = new(StringComparer.Ordinal);

    public IEnumerable<string> Names => _streams.Keys;

    /// <param name="start">Die Verbunddatei kann auch mitten in einer anderen Datei liegen.</param>
    public CompoundFile(Stream file, long start = 0)
    {
        (_file, _start) = (file, start);
        var head = At(0, 512);
        if (!head.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("Keine Verbunddatei.");
        var shift = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(30));
        var miniShift = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(32));
        if (shift is not (9 or 12) || miniShift != 6) throw new InvalidDataException("Unbekannte Sektorgröße.");
        (_sector, _mini, _cutoff) = (1 << shift, 64, U32(head, 56));

        // Die ersten 109 Verweise auf die Belegungstabelle stehen im Kopf, weitere in einer eigenen Kette.
        var fatCount = U32(head, 44);
        if (fatCount > (_file.Length - _start) / _sector + 1) throw new InvalidDataException("Belegungstabelle zu groß.");
        List<uint> places = [];
        for (var i = 0; i < 109 && places.Count < fatCount; i++) places.Add(U32(head, 76 + i * 4));
        var next = U32(head, 68);
        for (var guard = 0; places.Count < fatCount && next < MaxRegular; guard++)
        {
            if (guard > fatCount) throw new InvalidDataException("Belegungstabelle im Kreis.");
            var block = Sector(next);
            for (var i = 0; i < _sector / 4 - 1 && places.Count < fatCount; i++) places.Add(U32(block, i * 4));
            next = U32(block, _sector - 4);
        }
        _fat = Numbers(places.Where(p => p < MaxRegular).Select(Sector));
        _miniFat = Numbers(Chain(U32(head, 60), int.MaxValue).Select(Sector));

        // Verzeichnis: Einträge zu 128 Bytes. Der erste ist die Wurzel, sie enthält alle kleinen Ströme.
        _miniStream = [];
        var first = true;
        foreach (var number in Chain(U32(head, 48), 65536))
        {
            var block = Sector(number);
            for (var at = 0; at + 128 <= block.Length; at += 128)
            {
                var length = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(at + 64));
                var type = block[at + 66];
                if (type is not (2 or 5) || length is < 2 or > 64) { first = false; continue; }
                var size = shift == 9 ? U32(block, at + 120) : BinaryPrimitives.ReadInt64LittleEndian(block.AsSpan(at + 120));
                var from = U32(block, at + 116);
                if (type == 5 && first) _miniStream = size is > 0 and <= MaxStream ? Regular(from, size) : [];
                else if (type == 2 && size >= 0) _streams.TryAdd(Encoding.Unicode.GetString(block, at, length - 2), (from, size));
                first = false;
            }
        }
    }

    public byte[]? Read(string name)
    {
        if (!_streams.TryGetValue(name, out var s) || s.Size > MaxStream) return null;
        if (s.Size == 0) return [];
        if (s.Size >= _cutoff) return Regular(s.Start, s.Size);
        var result = new byte[s.Size];
        var (at, number) = (0, s.Start);
        while (at < result.Length)
        {
            var from = (long)number * _mini;
            if (number >= _miniFat.Length) throw new InvalidDataException("Strom unvollständig.");
            var n = (int)Math.Min(Math.Min(_mini, result.Length - at), _miniStream.Length - from);
            if (n <= 0) throw new InvalidDataException("Strom unvollständig.");
            _miniStream.AsSpan((int)from, n).CopyTo(result.AsSpan(at));
            at += n;
            number = _miniFat[number];
        }
        return result;
    }

    private byte[] Regular(uint start, long size)
    {
        var result = new byte[size];
        var at = 0;
        foreach (var number in Chain(start, (int)(size / _sector) + 2))
        {
            if (at >= result.Length) break;
            var n = Math.Min(_sector, result.Length - at);
            Fill(Offset(number), result.AsSpan(at, n));
            at += n;
        }
        return at >= result.Length ? result : throw new InvalidDataException("Strom unvollständig.");
    }

    private IEnumerable<uint> Chain(uint start, int max)
    {
        var limit = Math.Min(max, _fat.Length);
        for (var i = 0; start < MaxRegular; i++)
        {
            if (i > limit || start >= _fat.Length) throw new InvalidDataException("Kette unterbrochen.");
            yield return start;
            start = _fat[start];
        }
    }

    private uint[] Numbers(IEnumerable<byte[]> blocks)
    {
        List<uint> result = [];
        foreach (var block in blocks) for (var i = 0; i < block.Length; i += 4) result.Add(U32(block, i));
        return [.. result];
    }

    private long Offset(uint number) => ((long)number + 1) * _sector;
    private byte[] Sector(uint number) => At(Offset(number), _sector);
    private byte[] At(long offset, int count) { var data = new byte[count]; Fill(offset, data); return data; }
    private void Fill(long offset, Span<byte> into)
    {
        if (offset < 0 || _start + offset >= _file.Length) throw new InvalidDataException("Datei unvollständig.");
        _file.Position = _start + offset;
        // Der letzte Sektor darf kürzer sein.
        into[_file.ReadAtLeast(into, into.Length, throwOnEndOfStream: false)..].Clear();
    }
    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
}

/// <summary>Eigenschaften aus der Datenbank eines MSI-Pakets.</summary>
internal static class MsiFile
{
    /// <param name="Template">„x64;1031“ aus den Angaben zur Datei.</param>
    public sealed record Content(IReadOnlyDictionary<string, string> Properties, string? Template, byte[]? Signature);

    public static Content Read(Stream file, long start = 0)
    {
        var store = new CompoundFile(file, start);
        var names = store.Names.ToDictionary(Decode, n => n, StringComparer.Ordinal);
        byte[]? Table(string name) => names.TryGetValue("!" + name, out var raw) ? store.Read(raw) : null;
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Table("_StringPool") is { Length: >= 4 } pool && Table("_StringData") is { } data && Table("Property") is { } table)
        {
            var (strings, wide) = Strings(pool, data);
            // Zwei Spalten mit Verweisen in die Textliste. MSI legt Tabellen spaltenweise ab.
            var width = wide ? 3 : 2;
            var rows = table.Length / (2 * width);
            int Ref(int row, int column) { var at = (column * rows + row) * width; return table[at] | table[at + 1] << 8 | (wide ? table[at + 2] << 16 : 0); }
            for (var row = 0; row < rows; row++)
                if (Ref(row, 0) is var key && key > 0 && key < strings.Count && Ref(row, 1) is var value && value < strings.Count) properties[strings[key]] = strings[value];
        }
        return new(properties, Template(store.Read("\u0005SummaryInformation")), store.Read("\u0005DigitalSignature"));
    }

    private static (List<string> Strings, bool Wide) Strings(byte[] pool, byte[] data)
    {
        int U16(int at) => pool[at] | pool[at + 1] << 8;
        var page = U16(0) | (U16(2) & 0x7FFF) << 16;
        var wide = (U16(2) & 0x8000) != 0;
        Encoding text;
        try { text = page == 0 ? Encoding.Latin1 : CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.GetEncoding(page); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { text = Encoding.Latin1; }
        List<string> strings = [""];
        var from = 0;
        for (var i = 4; i + 4 <= pool.Length; i += 4)
        {
            long length = U16(i);
            // Texte ab 64 KB belegen zwei Einträge, die Länge steht im zweiten.
            if (length == 0 && U16(i + 2) != 0 && i + 8 <= pool.Length) { length = (long)U16(i + 6) << 16 | (uint)U16(i + 4); i += 4; }
            if (from + length > data.Length) break;
            strings.Add(length > 4096 ? "" : text.GetString(data, from, (int)length));
            from += (int)length;
        }
        return (strings, wide);
    }

    /// <summary>Die Namen der Ströme sind gepackt: zwei Zeichen in einem, das vorn stehende „!“ kennzeichnet Tabellen.</summary>
    internal static string Decode(string name)
    {
        const string Set = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";
        var result = new StringBuilder();
        foreach (var c in name)
            if (c == 0x4840) result.Append('!');
            else if (c is >= (char)0x3800 and < (char)0x4800) result.Append(Set[(c - 0x3800) & 0x3F]).Append(Set[(c - 0x3800) >> 6 & 0x3F]);
            else if (c is >= (char)0x4800 and < (char)0x4840) result.Append(Set[c - 0x4800]);
            else result.Append(c);
        return result.ToString();
    }

    /// <summary>Eigenschaft 7 der Angaben zur Datei: Architektur und Sprachen.</summary>
    private static string? Template(byte[]? info)
    {
        if (info is not { Length: >= 56 }) return null;
        int I32(int at) => at >= 0 && at + 4 <= info.Length ? BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(at)) : -1;
        var section = I32(44);
        var count = I32(section + 4);
        if (section < 0 || count is < 0 or > 200) return null;
        for (var i = 0; i < count; i++)
        {
            if (I32(section + 8 + i * 8) != 7) continue;
            var at = section + I32(section + 12 + i * 8);
            var length = I32(at + 4);
            return I32(at) == 30 && length is > 0 and < 1000 && at + 8 + length <= info.Length ? Encoding.Latin1.GetString(info, at + 8, length).TrimEnd('\0') : null;
        }
        return null;
    }
}
