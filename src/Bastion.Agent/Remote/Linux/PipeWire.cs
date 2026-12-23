using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Linux;

/// <summary>Aufrufe von libpipewire. Die Bibliothek gehört zu jedem Desktop mit Wayland, ein eigenes Paket braucht es nicht.</summary>
internal static unsafe partial class PipeWire
{
    private const string Lib = "libpipewire-0.3.so.0";

    [LibraryImport(Lib)] public static partial void pw_init(nint argc, nint argv);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint pw_thread_loop_new(string name, nint props);
    [LibraryImport(Lib)] public static partial nint pw_thread_loop_get_loop(nint loop);
    [LibraryImport(Lib)] public static partial int pw_thread_loop_start(nint loop);
    [LibraryImport(Lib)] public static partial void pw_thread_loop_stop(nint loop);
    [LibraryImport(Lib)] public static partial void pw_thread_loop_lock(nint loop);
    [LibraryImport(Lib)] public static partial void pw_thread_loop_unlock(nint loop);
    [LibraryImport(Lib)] public static partial void pw_thread_loop_destroy(nint loop);
    [LibraryImport(Lib)] public static partial nint pw_context_new(nint loop, nint props, nuint size);
    [LibraryImport(Lib)] public static partial void pw_context_destroy(nint context);
    [LibraryImport(Lib)] public static partial nint pw_context_connect(nint context, nint props, nuint size);
    [LibraryImport(Lib)] public static partial nint pw_context_connect_fd(nint context, int fd, nint props, nuint size);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint pw_properties_new_string(string text);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint pw_stream_new(nint core, string name, nint props);
    [LibraryImport(Lib)] public static partial void pw_stream_add_listener(nint stream, void* hook, StreamEvents* events, nint data);
    [LibraryImport(Lib)] public static partial int pw_stream_connect(nint stream, int direction, uint target, uint flags, void** parameters, uint count);
    [LibraryImport(Lib)] public static partial int pw_stream_update_params(nint stream, void** parameters, uint count);
    [LibraryImport(Lib)] public static partial PwBuffer* pw_stream_dequeue_buffer(nint stream);
    [LibraryImport(Lib)] public static partial int pw_stream_queue_buffer(nint stream, PwBuffer* buffer);
    [LibraryImport(Lib)] public static partial void pw_stream_destroy(nint stream);

    [StructLayout(LayoutKind.Sequential)]
    public struct StreamEvents
    {
        public uint Version;
        public nint Destroy;
        public delegate* unmanaged<nint, int, int, byte*, void> StateChanged;
        public nint ControlInfo, IoChanged;
        public delegate* unmanaged<nint, uint, byte*, void> ParamChanged;
        public nint AddBuffer, RemoveBuffer;
        public delegate* unmanaged<nint, void> Process;
        public nint Drained, Command, TriggerDone;
    }

    [StructLayout(LayoutKind.Sequential)] public struct PwBuffer { public SpaBuffer* Buffer; }
    [StructLayout(LayoutKind.Sequential)] public struct SpaBuffer { public uint MetaCount, DataCount; public SpaMeta* Metas; public SpaData* Datas; }
    [StructLayout(LayoutKind.Sequential)] public struct SpaMeta { public uint Type, Size; public byte* Data; }
    [StructLayout(LayoutKind.Sequential)] public struct SpaData { public uint Type, Flags; public long Fd; public uint MapOffset, MaxSize; public byte* Data; public SpaChunk* Chunk; }
    [StructLayout(LayoutKind.Sequential)] public struct SpaChunk { public uint Offset, Size; public int Stride, Flags; }
    [StructLayout(LayoutKind.Sequential)] public struct SpaCursor { public uint Id, Flags; public int X, Y, HotX, HotY; public uint Bitmap; }
    [StructLayout(LayoutKind.Sequential)] public struct SpaBitmap { public uint Format, Width, Height; public int Stride; public uint Offset; }
}

/// <summary>Baut und liest „POD“, das Format, in dem PipeWire Einstellungen austauscht: Länge, Art, Inhalt, aufgefüllt auf 8 Byte.</summary>
internal static class Pod
{
    public const uint IdType = 3, IntType = 4, RectangleType = 10, FractionType = 11, ObjectType = 15, ChoiceType = 19;
    public const uint FormatObject = 0x40003, BuffersObject = 0x40004, MetaObject = 0x40005;
    public const uint EnumFormat = 3, Format = 4, Buffers = 5, Meta = 6;
    public const uint MediaType = 1, MediaSubtype = 2, VideoFormat = 0x20001, VideoSize = 0x20003, VideoRate = 0x20004;
    public const uint Rgbx = 7, Bgrx = 8, Rgba = 11, Bgra = 12;
    private const uint Range = 1, Enum = 3, Flags = 4;

    private static byte[] Value(uint type, params uint[] words)
    {
        var size = words.Length * 4;
        var pod = new byte[8 + (size + 7) / 8 * 8];
        BinaryPrimitives.WriteInt32LittleEndian(pod, size);
        BinaryPrimitives.WriteUInt32LittleEndian(pod.AsSpan(4), type);
        for (var i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(pod.AsSpan(8 + i * 4), words[i]);
        return pod;
    }

    public static byte[] Id(uint value) => Value(IdType, value);
    public static byte[] Int(uint value) => Value(IntType, value);
    /// <summary>Der erste Wert ist der bevorzugte und steht deshalb zweimal da.</summary>
    public static byte[] IdOf(params uint[] values) => Value(ChoiceType, [Enum, 0, 4, IdType, values[0], .. values]);
    public static byte[] FlagsOf(uint value) => Value(ChoiceType, Flags, 0, 4, IntType, value);
    public static byte[] IntRange(uint preferred, uint min, uint max) => Value(ChoiceType, Range, 0, 4, IntType, preferred, min, max);
    public static byte[] SizeRange((uint W, uint H) preferred, (uint W, uint H) min, (uint W, uint H) max)
        => Value(ChoiceType, Range, 0, 8, RectangleType, preferred.W, preferred.H, min.W, min.H, max.W, max.H);
    public static byte[] RateRange(uint preferred, uint max) => Value(ChoiceType, Range, 0, 8, FractionType, preferred, 1, 0, 1, max, 1);

    public static byte[] Object(uint type, uint id, params (uint Key, byte[] Value)[] properties)
    {
        var pod = new byte[16 + properties.Sum(p => 8 + p.Value.Length)];
        BinaryPrimitives.WriteInt32LittleEndian(pod, pod.Length - 8);
        BinaryPrimitives.WriteUInt32LittleEndian(pod.AsSpan(4), ObjectType);
        BinaryPrimitives.WriteUInt32LittleEndian(pod.AsSpan(8), type);
        BinaryPrimitives.WriteUInt32LittleEndian(pod.AsSpan(12), id);
        var at = 16;
        foreach (var (key, value) in properties)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(pod.AsSpan(at), key);
            value.CopyTo(pod.AsSpan(at + 8));
            at += 8 + value.Length;
        }
        return pod;
    }

    /// <summary>Liest eine Eigenschaft eines Objekts als Zahlen; steckt sie in einer Auswahl, den bevorzugten Wert.</summary>
    public static uint[]? Find(ReadOnlySpan<byte> pod, uint key)
    {
        if (pod.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(pod[4..]) != ObjectType) return null;
        var end = Math.Min(pod.Length, 8 + (int)BinaryPrimitives.ReadUInt32LittleEndian(pod));
        for (var at = 16; at + 16 <= end;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(pod[(at + 8)..]);
            if (size < 0 || at + 16 + size > end) return null;
            if (BinaryPrimitives.ReadUInt32LittleEndian(pod[at..]) == key)
            {
                var body = pod.Slice(at + 16, size);
                if (BinaryPrimitives.ReadUInt32LittleEndian(pod[(at + 12)..]) == ChoiceType && size >= 16) body = body.Slice(16, Math.Min(size - 16, (int)BinaryPrimitives.ReadUInt32LittleEndian(body[8..])));
                return MemoryMarshal.Cast<byte, uint>(body).ToArray();
            }
            at += 16 + (size + 7) / 8 * 8;
        }
        return null;
    }
}

/// <summary>Mauszeiger, wie ihn der Desktop neben dem Bild liefert. Pixels sind BGRA, schon mit Alpha multipliziert.</summary>
internal sealed record WaylandCursor(int X, int Y, byte[]? Pixels, int Width, int Height, int HotX, int HotY);

/// <summary>Empfängt die Bilder eines Monitors. PipeWire schickt nur dann ein neues, wenn sich etwas geändert hat.</summary>
internal sealed unsafe class VideoStream : IDisposable
{
    private const int CursorSize = 256;
    private readonly nint _loop, _context, _core, _stream;
    private readonly GCHandle _self;
    private readonly void* _hook;
    private readonly PipeWire.StreamEvents* _events;
    private readonly Lock _gate = new();
    private uint _format;
    private int _width, _height;
    private byte[] _pixels = [];
    private bool _disposed;
    private static bool _ready;

    public bool HasFrame { get; private set; }
    public string? Error { get; private set; }
    public WaylandCursor? Cursor { get; private set; }
    public (int Width, int Height) Size { get { lock (_gate) return HasFrame ? (_width, _height) : default; } }

    /// <param name="fd">Verbindung des Portals, -1 = der PipeWire-Dienst des Benutzers.</param>
    public VideoStream(uint node, int fd)
    {
        if (!_ready) { PipeWire.pw_init(0, 0); _ready = true; }
        _loop = PipeWire.pw_thread_loop_new("bastion", 0);
        _context = PipeWire.pw_context_new(PipeWire.pw_thread_loop_get_loop(_loop), 0, 0);
        _core = _context == 0 ? 0 : fd >= 0 ? PipeWire.pw_context_connect_fd(_context, fd, 0, 0) : PipeWire.pw_context_connect(_context, 0, 0);
        if (_core == 0) { PipeWire.pw_thread_loop_destroy(_loop); throw new InvalidOperationException("PipeWire läuft in der Sitzung des Benutzers nicht."); }
        _self = GCHandle.Alloc(this);
        _hook = NativeMemory.AllocZeroed(64);
        _events = (PipeWire.StreamEvents*)NativeMemory.AllocZeroed((nuint)sizeof(PipeWire.StreamEvents));
        _events->StateChanged = &OnState;
        _events->ParamChanged = &OnParam;
        _events->Process = &OnProcess;
        _stream = PipeWire.pw_stream_new(_core, "bastion", PipeWire.pw_properties_new_string("media.type=Video media.category=Capture media.role=Screen"));
        PipeWire.pw_stream_add_listener(_stream, _hook, _events, GCHandle.ToIntPtr(_self));
        // Ohne „Modifier“ liefert der Desktop die Bilder im normalen Arbeitsspeicher statt in dem der Grafikkarte.
        var format = Pod.Object(Pod.FormatObject, Pod.EnumFormat, (Pod.MediaType, Pod.Id(2)), (Pod.MediaSubtype, Pod.Id(1)),
            (Pod.VideoFormat, Pod.IdOf(Pod.Bgrx, Pod.Bgra, Pod.Rgbx, Pod.Rgba)), (Pod.VideoSize, Pod.SizeRange((1920, 1080), (1, 1), (16384, 16384))), (Pod.VideoRate, Pod.RateRange(30, 60)));
        fixed (byte* p = format)
        {
            void* list = p;
            var result = PipeWire.pw_stream_connect(_stream, 0, node, 1 /* AUTOCONNECT */ | 4 /* MAP_BUFFERS */, &list, 1);
            if (result < 0) Error = $"PipeWire lehnt die Aufnahme ab ({result}).";
        }
        PipeWire.pw_thread_loop_start(_loop);
    }

    private static VideoStream Of(nint data) => (VideoStream)GCHandle.FromIntPtr(data).Target!;

    [UnmanagedCallersOnly]
    private static void OnState(nint data, int old, int state, byte* error)
    {
        if (state == -1) Of(data).Error = Marshal.PtrToStringUTF8((nint)error) ?? "PipeWire hat die Aufnahme beendet.";
        else if (state == 0 && old > 0) Of(data).Error = "Der Desktop hat die Aufnahme beendet."; // getrennt
    }

    [UnmanagedCallersOnly]
    private static void OnParam(nint data, uint id, byte* pod)
    {
        if (id != Pod.Format || pod is null) return;
        var self = Of(data);
        var span = new ReadOnlySpan<byte>(pod, 8 + *(int*)pod);
        if (Pod.Find(span, Pod.VideoFormat) is not [var format, ..] || Pod.Find(span, Pod.VideoSize) is not [var w, var h, ..]) return;
        lock (self._gate) (self._format, self._width, self._height, self.HasFrame) = (format, (int)w, (int)h, false);
        fixed (byte* buffers = Pod.Object(Pod.BuffersObject, Pod.Buffers, (6, Pod.FlagsOf(1 << 1 | 1 << 2)))) // Speicher als Zeiger oder memfd
        fixed (byte* cursor = Pod.Object(Pod.MetaObject, Pod.Meta, (1, Pod.Id(5)), (2, Pod.IntRange(Bytes(64), Bytes(1), Bytes(CursorSize)))))
        {
            var list = stackalloc void*[2] { buffers, cursor };
            PipeWire.pw_stream_update_params(self._stream, list, 2);
        }
        static uint Bytes(uint side) => (uint)(sizeof(PipeWire.SpaCursor) + sizeof(PipeWire.SpaBitmap)) + side * side * 4;
    }

    [UnmanagedCallersOnly]
    private static void OnProcess(nint data)
    {
        var self = Of(data);
        PipeWire.PwBuffer* latest = null, next;
        while ((next = PipeWire.pw_stream_dequeue_buffer(self._stream)) is not null)
        {
            self.ReadCursor(next->Buffer);
            if (!HasPicture(next->Buffer)) { PipeWire.pw_stream_queue_buffer(self._stream, next); continue; } // nur der Zeiger hat sich bewegt
            if (latest is not null) PipeWire.pw_stream_queue_buffer(self._stream, latest);
            latest = next;
        }
        if (latest is null) return;
        self.ReadPicture(latest->Buffer->Datas);
        PipeWire.pw_stream_queue_buffer(self._stream, latest);
    }

    private static bool HasPicture(PipeWire.SpaBuffer* b)
        => b->DataCount > 0 && b->Datas->Data is not null && b->Datas->Chunk->Size > 0 && (b->Datas->Chunk->Flags & 1) == 0;

    private void ReadPicture(PipeWire.SpaData* d)
    {
        lock (_gate)
        {
            int stride = d->Chunk->Stride > 0 ? d->Chunk->Stride : _width * 4, row = _width * 4;
            if (_width <= 0 || stride < row || d->Chunk->Offset + (long)stride * (_height - 1) + row > d->MaxSize) return;
            if (_pixels.Length != row * _height) _pixels = new byte[row * _height];
            for (var y = 0; y < _height; y++) new ReadOnlySpan<byte>(d->Data + d->Chunk->Offset + (long)y * stride, row).CopyTo(_pixels.AsSpan(y * row));
            if (_format is Pod.Rgbx or Pod.Rgba) SwapRedBlue(_pixels);
            HasFrame = true;
        }
    }

    internal static void SwapRedBlue(Span<byte> pixels)
    {
        foreach (ref var p in MemoryMarshal.Cast<byte, uint>(pixels)) p = p & 0xFF00FF00 | (p & 0xFF) << 16 | p >> 16 & 0xFF;
    }

    private void ReadCursor(PipeWire.SpaBuffer* b)
    {
        for (var i = 0; i < b->MetaCount; i++)
        {
            var meta = b->Metas[i];
            if (meta.Type != 5 || meta.Size < sizeof(PipeWire.SpaCursor)) continue;
            var c = (PipeWire.SpaCursor*)meta.Data;
            if (c->Id == 0) { Cursor = null; return; }
            var old = Cursor;
            byte[]? pixels = old?.Pixels;
            int w = old?.Width ?? 0, h = old?.Height ?? 0;
            // Die Form steht nur dabei, wenn sie sich geändert hat.
            if (c->Bitmap >= sizeof(PipeWire.SpaCursor) && c->Bitmap + sizeof(PipeWire.SpaBitmap) <= meta.Size)
            {
                var bitmap = (PipeWire.SpaBitmap*)(meta.Data + c->Bitmap);
                if (bitmap->Width is 0 or > CursorSize || bitmap->Height is 0 or > CursorSize || bitmap->Offset < sizeof(PipeWire.SpaBitmap) || bitmap->Stride < bitmap->Width * 4
                    || c->Bitmap + (long)bitmap->Offset + (long)bitmap->Stride * bitmap->Height > meta.Size) pixels = null;
                else
                {
                    (w, h) = ((int)bitmap->Width, (int)bitmap->Height);
                    pixels = new byte[w * h * 4];
                    for (var y = 0; y < h; y++) new ReadOnlySpan<byte>(meta.Data + c->Bitmap + bitmap->Offset + (long)y * bitmap->Stride, w * 4).CopyTo(pixels.AsSpan(y * w * 4));
                    if (bitmap->Format is Pod.Rgbx or Pod.Rgba) SwapRedBlue(pixels);
                }
            }
            Cursor = new(c->X, c->Y, pixels, w, h, c->HotX, c->HotY);
            return;
        }
    }

    /// <summary>Kopiert das letzte Bild an seinen Platz im Gesamtbild und bringt es dabei auf die gewünschte Größe.</summary>
    public void CopyTo(byte[] target, int stride, int left, int top, int width, int height)
    {
        lock (_gate)
        {
            if (!HasFrame) return;
            var row = _width * 4;
            if (width == _width && height == _height)
            {
                for (var y = 0; y < height; y++) _pixels.AsSpan(y * row, row).CopyTo(target.AsSpan((top + y) * stride + left * 4));
                return;
            }
            var from = MemoryMarshal.Cast<byte, uint>(_pixels);
            var to = MemoryMarshal.Cast<byte, uint>(target.AsSpan());
            for (var y = 0; y < height; y++)
            {
                var line = from.Slice((int)((long)y * _height / height) * _width, _width);
                var into = to.Slice((top + y) * (stride / 4) + left, width);
                for (var x = 0; x < width; x++) into[x] = line[(int)((long)x * _width / width)];
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        PipeWire.pw_thread_loop_stop(_loop);
        PipeWire.pw_stream_destroy(_stream);
        PipeWire.pw_context_destroy(_context); // schließt auch die Verbindung
        PipeWire.pw_thread_loop_destroy(_loop);
        NativeMemory.Free(_hook);
        NativeMemory.Free(_events);
        _self.Free();
    }
}
