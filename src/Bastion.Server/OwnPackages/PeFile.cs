using System.Buffers.Binary;
using System.Text;

namespace Bastion.Server.OwnPackages;

/// <summary>Liest aus einer EXE-Datei, was zum Erkennen nötig ist: Abschnitte, Angaben zur Version, Manifest und Signatur. Ungültige Werte enden in <see cref="InvalidDataException"/>.</summary>
internal sealed class PeFile
{
    private const int MaxResource = 1024 * 1024, MaxSignature = 4 * 1024 * 1024;
    private readonly Stream _file;
    private readonly List<(string Name, uint Address, uint Size, uint Raw, uint RawSize)> _sections = [];

    /// <summary>32, 64 oder arm64. Bei Installationsprogrammen gilt das für das Programm selbst, nicht für das, was es installiert.</summary>
    public string? Arch { get; }
    public IReadOnlyList<string> Sections => [.. _sections.Select(s => s.Name)];
    /// <summary>Ende der eigentlichen EXE. Dahinter hängen Installationsprogramme ihre Daten an.</summary>
    public long Overlay { get; }
    /// <summary>Angaben aus „Eigenschaften, Details“.</summary>
    public IReadOnlyDictionary<string, string> Texts { get; } = new Dictionary<string, string>();
    public string? FileVersion { get; }
    public string Manifest { get; } = "";
    public byte[]? Signature { get; }

    public PeFile(Stream file)
    {
        _file = file;
        var head = At(0, 64);
        if (head[0] != 'M' || head[1] != 'Z') throw new InvalidDataException("Keine EXE-Datei.");
        var pe = U32(head, 60);
        var coff = At(pe, 24);
        if (!coff.AsSpan(0, 4).SequenceEqual("PE\0\0"u8)) throw new InvalidDataException("Keine Windows-Datei.");
        Arch = U16(coff, 4) switch { 0x14C => "32", 0x8664 => "64", 0xAA64 => "arm64", _ => null };
        var optional = At(pe + 24, U16(coff, 20));
        if (optional.Length < 96) throw new InvalidDataException("Kopf unvollständig.");
        var directories = U16(optional, 0) == 0x20B ? 112 : 96;
        (uint At, uint Size) Directory(int i) => directories + i * 8 + 8 <= optional.Length ? (U32(optional, directories + i * 8), U32(optional, directories + i * 8 + 4)) : default;

        var table = At(pe + 24 + optional.Length, Math.Min((int)U16(coff, 6), 96) * 40);
        for (var i = 0; i + 40 <= table.Length; i += 40)
            _sections.Add((Encoding.ASCII.GetString(table, i, 8).TrimEnd('\0'), U32(table, i + 12), U32(table, i + 8), U32(table, i + 20), U32(table, i + 16)));
        Overlay = Math.Min(_file.Length, _sections.Count == 0 ? _file.Length : _sections.Max(s => (long)s.Raw + s.RawSize));

        if (Directory(2) is { At: > 0 } resources && _sections.FirstOrDefault(s => resources.At >= s.Address && resources.At < s.Address + Math.Max(s.Size, s.RawSize)) is { RawSize: > 0 } section)
        {
            var start = section.Raw + (resources.At - section.Address);
            if (Resource(start, 16) is { } version) (Texts, FileVersion) = Version(version);
            if (Resource(start, 24) is { } manifest) Manifest = Encoding.UTF8.GetString(manifest);
        }
        // Die Signatur steht mit ihrer Stelle in der Datei, nicht mit einer Adresse.
        if (Directory(4) is { At: > 0, Size: > 8 and < MaxSignature } signed && signed.At + (long)signed.Size <= _file.Length)
        {
            var data = At(signed.At, (int)signed.Size);
            if (U16(data, 6) == 2 && U32(data, 0) is > 8 and var length && length <= data.Length) Signature = data[8..(int)length];
        }
    }

    /// <summary>Erster Inhalt dieser Art. Der Baum hat drei Ebenen: Art, Name, Sprache.</summary>
    private byte[]? Resource(long root, uint type)
    {
        uint? Child(uint node, uint? id)
        {
            var head = At(root + node, 16);
            var count = Math.Min(U16(head, 12) + U16(head, 14), 4096);
            var entries = At(root + node + 16, count * 8);
            for (var i = 0; i < entries.Length; i += 8) if (id is null || U32(entries, i) == id) return U32(entries, i + 4);
            return null;
        }
        const uint Folder = 0x80000000;
        if (Child(0, type) is not { } names || (names & Folder) == 0 || Child(names & ~Folder, null) is not { } languages || (languages & Folder) == 0
            || Child(languages & ~Folder, null) is not { } leaf || (leaf & Folder) != 0) return null;
        var entry = At(root + leaf, 16);
        var (address, size) = (U32(entry, 0), U32(entry, 4));
        if (size is 0 or > MaxResource || _sections.FirstOrDefault(s => address >= s.Address && address < s.Address + Math.Max(s.Size, s.RawSize)) is not { RawSize: > 0 } section) return null;
        return At(section.Raw + (long)(address - section.Address), (int)size);
    }

    private static (Dictionary<string, string>, string?) Version(byte[] data)
    {
        Dictionary<string, string> texts = new(StringComparer.OrdinalIgnoreCase);
        string? number = null;
        void Node(int at, int end, int depth)
        {
            while (depth < 5 && at + 6 <= end)
            {
                int length = U16(data, at), valueLength = U16(data, at + 2), type = U16(data, at + 4);
                if (length < 6 || at + length > end) return;
                var stop = at + length;
                var name = Text(data, at + 6, stop, out var next);
                next = next + 3 & ~3;
                if (depth == 0 && valueLength >= 52 && next + 16 <= stop && U32(data, next) == 0xFEEF04BD)
                    number = $"{U16(data, next + 10)}.{U16(data, next + 8)}.{U16(data, next + 14)}.{U16(data, next + 12)}";
                if (depth == 3) { if (next < stop && Text(data, next, stop, out _).Trim() is { Length: > 0 } value) texts.TryAdd(name, value); }
                else Node(next + (type == 0 ? valueLength : valueLength * 2) + 3 & ~3, stop, depth + 1);
                at = stop + 3 & ~3;
            }
        }
        Node(0, data.Length, 0);
        return (texts, number);
    }

    private static string Text(byte[] data, int at, int end, out int next)
    {
        var from = at;
        while (at + 2 <= end && (data[at] | data[at + 1]) != 0) at += 2;
        next = at + 2;
        return Encoding.Unicode.GetString(data, from, at - from);
    }

    private byte[] At(long offset, int count)
    {
        if (offset < 0 || offset + count > _file.Length) throw new InvalidDataException("Datei unvollständig.");
        var data = new byte[count];
        _file.Position = offset;
        _file.ReadExactly(data);
        return data;
    }
    private static ushort U16(byte[] data, int at) => at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : throw new InvalidDataException("Datei unvollständig.");
    private static uint U32(byte[] data, int at) => at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) : throw new InvalidDataException("Datei unvollständig.");
}
