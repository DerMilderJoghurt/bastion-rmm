using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Bastion.Agent.Platform;

/// <summary>
/// Alle Namen eines NTFS-Laufwerks aus seinem Hauptverzeichnis (MFT), ohne jeden Ordner zu öffnen (ab 0.66.0). Braucht die Rechte
/// des Dienstes. Dafür muss das Änderungsjournal an sein, unter Windows ist das üblich; sonst schlägt der Aufruf fehl.
/// </summary>
internal sealed class NtfsNames(string root, Func<string, bool, bool> matches)
{
    private const ulong RecordMask = 0xFFFF_FFFF_FFFF, RootRecord = 5;
    private const uint EnumUsnData = 0x900B3, GenericRead = 0x80000000, ShareAll = 7, OpenExisting = 3;
    private const int EndOfFile = 38, HeaderSize = 60;

    private readonly Dictionary<ulong, (ulong Parent, string Name)> _folders = [];
    private readonly List<(ulong Parent, string Name)> _found = [];
    private long _files;

    /// <param name="root">Etwa „C:\“.</param>
    /// <param name="matches">Name und ob es ein Ordner ist.</param>
    /// <param name="progress">Bisher gelesene Dateien und Ordner.</param>
    [SupportedOSPlatform("windows")]
    public static List<string> Find(string root, Func<string, bool, bool> matches, Action<long, long> progress)
    {
        using var volume = CreateFileW(@"\\.\" + root.TrimEnd('\\'), GenericRead, ShareAll, 0, OpenExisting, 0, 0);
        if (volume.IsInvalid) throw new Win32Exception();
        var names = new NtfsNames(root, matches);
        var buffer = new byte[1 << 20];
        var query = new byte[24]; // Startnummer, kleinste und größte Journalnummer
        BinaryPrimitives.WriteInt64LittleEndian(query.AsSpan(16), long.MaxValue);
        while (DeviceIoControl(volume, EnumUsnData, query, query.Length, buffer, buffer.Length, out var length, 0))
        {
            if (length <= 8) break;
            names.Add(buffer.AsSpan(8, length - 8));
            buffer.AsSpan(0, 8).CopyTo(query);
            progress(names._files, names._folders.Count);
        }
        if (Marshal.GetLastPInvokeError() is not (0 or EndOfFile) and var error) throw new Win32Exception(error);
        if (names._folders.Count == 0) throw new IOException("Das Verzeichnis des Laufwerks ist leer.");
        return names.Paths();
    }

    /// <summary>Liest einen Block aus Einträgen der Form USN_RECORD_V2.</summary>
    internal void Add(ReadOnlySpan<byte> data)
    {
        while (data.Length >= HeaderSize)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(data);
            if (length < HeaderSize || length > data.Length) return;
            var record = data[..length];
            data = data[length..];
            if (BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) != 2) throw new IOException("Unbekanntes Format des Verzeichnisses.");
            var id = BinaryPrimitives.ReadUInt64LittleEndian(record[8..]) & RecordMask;
            var parent = BinaryPrimitives.ReadUInt64LittleEndian(record[16..]) & RecordMask;
            var dir = (BinaryPrimitives.ReadUInt32LittleEndian(record[52..]) & (uint)FileAttributes.Directory) != 0;
            int size = BinaryPrimitives.ReadUInt16LittleEndian(record[56..]), at = BinaryPrimitives.ReadUInt16LittleEndian(record[58..]);
            if (at + size > length) continue;
            var name = new string(MemoryMarshal.Cast<byte, char>(record.Slice(at, size)));
            if (dir) _folders[id] = (parent, name); else _files++;
            if (id != RootRecord && matches(name, dir)) _found.Add((parent, name));
        }
    }

    internal List<string> Paths()
    {
        var known = new Dictionary<ulong, string?> { [RootRecord] = root.TrimEnd('\\') };
        return _found.Select(f => PathOf(f.Parent, known, 0) is { } folder ? folder + '\\' + f.Name : null).OfType<string>().ToList();
    }

    /// <returns>null, wenn ein Ordner auf dem Weg fehlt.</returns>
    private string? PathOf(ulong id, Dictionary<ulong, string?> known, int depth)
    {
        if (known.TryGetValue(id, out var path)) return path;
        path = depth < 1000 && _folders.TryGetValue(id, out var folder) && PathOf(folder.Parent, known, depth + 1) is { } parent ? parent + '\\' + folder.Name : null;
        return known[id] = path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputLength, byte[] output, int outputLength, out int returned, nint overlapped);
}
