using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Video;

/// <summary>
/// H.264 über den Software-Encoder von Windows (Media Foundation, CLSID_CMSH264EncoderMFT, synchron).
/// COM wird direkt über die Vtables angesprochen (keine Interop-Assemblies nötig, läuft auch als Einzeldatei).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class MediaFoundationH264Encoder : IVideoEncoder
{
    private const int MfVersion = 0x00020070;
    private const int NeedMoreInput = unchecked((int)0xC00D6D72);
    private const int StreamChange = unchecked((int)0xC00D6D61);
    private const int NotAccepting = unchecked((int)0xC00D36B5);
    private const uint ProvidesSamples = 0x100 | 0x200;

    private static readonly Guid ClsidH264Encoder = new("6ca50344-051a-4ded-9779-a43305165e35");
    private static readonly Guid IidTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    private static readonly Guid IidCodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid Mpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static readonly Guid SequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    private static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid FormatH264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid FormatNv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    private static readonly Guid LowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    private static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    private static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputStreamInfo { public uint Flags; public uint Size; public uint Alignment; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDataBuffer { public uint StreamId; public nint Sample; public uint Status; public nint Events; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Variant { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public long Value; }

    private readonly int _width, _height;
    private readonly Queue<EncodedVideo> _output = new();
    private readonly H264Stream _h264 = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private nint _mft, _codecApi;
    private OutputStreamInfo _info;
    private bool _mfStarted;
    private long _frames;

    public MediaFoundationH264Encoder(VideoEncoderOptions options)
    {
        Options = options;
        _width = (options.Width + 1) & ~1;
        _height = (options.Height + 1) & ~1;
        try
        {
            CoInitializeEx(0, 0); // MTA; schon initialisiert ist auch gut
            Check(MFStartup(MfVersion, 0), "MFStartup");
            _mfStarted = true;
            var clsid = ClsidH264Encoder;
            var iid = IidTransform;
            nint mft;
            Check(CoCreateInstance(&clsid, 0, 1, &iid, &mft), "H.264-Encoder anlegen");
            _mft = mft;

            var codecIid = IidCodecApi;
            nint api;
            if (Call(_mft, 0, &codecIid, &api) >= 0) _codecApi = api;
            var bps = (uint)Math.Clamp(options.BitrateKbps * 1000L, 100_000, int.MaxValue);
            SetCodecValue(LowLatencyMode, 11, -1);                 // VT_BOOL true
            SetCodecValue(RateControlMode, 19, 0);                 // CBR
            SetCodecValue(MeanBitRate, 19, bps);
            SetCodecValue(GopSize, 19, Math.Max(1, options.Fps) * 600L);

            var output = CreateType(FormatH264);
            try
            {
                SetUInt32(output, AvgBitrate, bps);
                SetUInt32(output, Mpeg2Profile, 100); // High
                Check(CallTransform(16, output), "Ausgabeformat setzen");
            }
            finally { Release(output); }

            var input = CreateType(FormatNv12);
            try { Check(CallTransform(15, input), "Eingabeformat setzen"); }
            finally { Release(input); }

            ReadStreamInfo();
            ReadSequenceHeader();
            Check(ProcessMessage(0x10000000), "Start");  // NOTIFY_BEGIN_STREAMING
            Check(ProcessMessage(0x10000003), "Start");  // NOTIFY_START_OF_STREAM
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public byte Codec => RemoteVideoCodec.H264;
    public VideoEncoderOptions Options { get; }
    public int Pending => 0;

    public bool TryTake(out EncodedVideo video) => _output.TryDequeue(out video);

    public void Submit(ScreenFrame frame, bool keyframe)
    {
        if (_mft == 0) throw new ObjectDisposedException(nameof(MediaFoundationH264Encoder));
        if (keyframe && _frames > 0) SetCodecValue(ForceKeyFrame, 19, 1);

        var size = Nv12.Size(_width, _height);
        nint buffer = 0, sample = 0;
        try
        {
            Check(MFCreateMemoryBuffer((uint)size, &buffer), "Puffer");
            byte* data;
            Check(Call(buffer, 3, &data, (uint*)null, (uint*)null), "Puffer sperren");
            try { Nv12.FromBgra(frame, data, _width, _height, _width); }
            finally { Call(buffer, 4); }
            Check(Call(buffer, 6, (uint)size), "Pufferlänge");

            Check(MFCreateSample(&sample), "Sample");
            Check(Call(sample, 42, buffer), "Sample füllen");
            var now = _clock.Elapsed.Ticks; // 100 ns wie Media Foundation
            Check(Call(sample, 36, now), "Zeitstempel");
            Check(Call(sample, 38, TimeSpan.TicksPerSecond / Math.Max(1, Options.Fps)), "Dauer");

            var hr = Call(_mft, 24, 0u, sample, 0u);
            if (hr == NotAccepting)
            {
                Drain();
                hr = Call(_mft, 24, 0u, sample, 0u);
            }
            Check(hr, "Bild kodieren");
            _frames++;
        }
        finally
        {
            Release(sample);
            Release(buffer);
        }
        Drain();
    }

    private void Drain()
    {
        for (var guard = 0; guard < 16; guard++)
        {
            nint own = 0, ownBuffer = 0;
            var db = new OutputDataBuffer();
            if ((_info.Flags & ProvidesSamples) == 0)
            {
                Check(MFCreateSample(&own), "Ausgabe-Sample");
                Check(MFCreateMemoryBuffer(Math.Max(_info.Size, (uint)(_width * _height)), &ownBuffer), "Ausgabepuffer");
                Check(Call(own, 42, ownBuffer), "Ausgabe-Sample füllen");
                db.Sample = own;
            }
            uint status;
            var hr = Call(_mft, 25, 0u, 1u, &db, &status);
            Release(db.Events);
            if (hr == NeedMoreInput)
            {
                Release(own);
                Release(ownBuffer);
                return;
            }
            if (hr == StreamChange)
            {
                Release(own);
                Release(ownBuffer);
                nint type;
                Check(Call(_mft, 14, 0u, 0u, &type), "Ausgabeformat lesen");
                try { Check(CallTransform(16, type), "Ausgabeformat setzen"); }
                finally { Release(type); }
                ReadStreamInfo();
                continue;
            }
            try
            {
                Check(hr, "Ausgabe holen");
                if (db.Sample != 0) _output.Enqueue(_h264.Process(SampleBytes(db.Sample)));
            }
            finally
            {
                if (db.Sample != 0 && db.Sample != own) Release(db.Sample);
                Release(own);
                Release(ownBuffer);
            }
        }
    }

    private static byte[] SampleBytes(nint sample)
    {
        nint buffer;
        Check(Call(sample, 41, &buffer), "Ausgabe zusammenfassen");
        try
        {
            byte* data;
            uint length;
            Check(Call(buffer, 3, &data, (uint*)null, &length), "Ausgabe sperren");
            try { return new ReadOnlySpan<byte>(data, (int)length).ToArray(); }
            finally { Call(buffer, 4); }
        }
        finally { Release(buffer); }
    }

    private void ReadStreamInfo()
    {
        OutputStreamInfo info;
        Check(Call(_mft, 7, 0u, &info), "Ausgabe-Infos");
        _info = info;
    }

    /// <summary>SPS/PPS aus dem Ausgabeformat merken, falls der Encoder sie nicht in jedes Schlüsselbild schreibt.</summary>
    private void ReadSequenceHeader()
    {
        nint type;
        if (Call(_mft, 18, 0u, &type) < 0) return;
        try
        {
            var key = SequenceHeader;
            uint size;
            if (Call(type, 14, &key, &size) < 0 || size == 0 || size > 4096) return;
            var blob = new byte[size];
            fixed (byte* p = blob)
                if (Call(type, 15, &key, p, size, &size) < 0) return;
            _h264.SetParameterSets(blob.AsSpan(0, (int)size).ToArray());
        }
        finally { Release(type); }
    }

    private nint CreateType(Guid subtype)
    {
        nint type;
        Check(MFCreateMediaType(&type), "Medientyp");
        try
        {
            SetGuid(type, MajorType, MediaTypeVideo);
            SetGuid(type, SubType, subtype);
            SetUInt64(type, FrameSize, ((ulong)_width << 32) | (uint)_height);
            SetUInt64(type, FrameRate, ((ulong)Math.Max(1, Options.Fps) << 32) | 1);
            SetUInt64(type, PixelAspect, (1UL << 32) | 1);
            SetUInt32(type, InterlaceMode, 2); // progressiv
            return type;
        }
        catch
        {
            Release(type);
            throw;
        }
    }

    private void SetCodecValue(Guid api, ushort vt, long value)
    {
        if (_codecApi == 0) return;
        var v = new Variant { Vt = vt, Value = value };
        Call(_codecApi, 9, &api, &v); // nicht jeder Encoder kann alles: Fehler ignorieren
    }

    private int CallTransform(int slot, nint type) => Call(_mft, slot, 0u, type, 0u);
    private int ProcessMessage(uint message) => ((delegate* unmanaged[Stdcall]<nint, uint, nuint, int>)Vt(_mft, 23))(_mft, message, 0);

    private static void SetGuid(nint attrs, Guid key, Guid value)
        => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Vt(attrs, 24))(attrs, &key, &value), "SetGUID");
    private static void SetUInt32(nint attrs, Guid key, uint value)
        => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Vt(attrs, 21))(attrs, &key, value), "SetUINT32");
    private static void SetUInt64(nint attrs, Guid key, ulong value)
        => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Vt(attrs, 22))(attrs, &key, value), "SetUINT64");

    private static nint Vt(nint obj, int slot) => (*(nint**)obj)[slot];
    private static int Call(nint o, int slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Vt(o, slot))(o);
    private static int Call(nint o, int slot, uint a) => ((delegate* unmanaged[Stdcall]<nint, uint, int>)Vt(o, slot))(o, a);
    private static int Call(nint o, int slot, long a) => ((delegate* unmanaged[Stdcall]<nint, long, int>)Vt(o, slot))(o, a);
    private static int Call(nint o, int slot, nint a) => ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vt(o, slot))(o, a);
    private static int Call(nint o, int slot, nint* a) => ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Vt(o, slot))(o, a);
    private static int Call(nint o, int slot, Guid* a, nint* b) => ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Vt(o, slot))(o, a, b);
    private static int Call(nint o, int slot, Guid* a, Variant* b) => ((delegate* unmanaged[Stdcall]<nint, Guid*, Variant*, int>)Vt(o, slot))(o, a, b);
    private static int Call(nint o, int slot, Guid* a, uint* b) => ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Vt(o, slot))(o, a, b);
    private static int Call(nint o, int slot, Guid* a, byte* b, uint c, uint* d) => ((delegate* unmanaged[Stdcall]<nint, Guid*, byte*, uint, uint*, int>)Vt(o, slot))(o, a, b, c, d);
    private static int Call(nint o, int slot, uint a, nint b, uint c) => ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Vt(o, slot))(o, a, b, c);
    private static int Call(nint o, int slot, uint a, nint* b) => ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Vt(o, slot))(o, a, b);
    private static int Call(nint o, int slot, uint a, uint b, nint* c) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Vt(o, slot))(o, a, b, c);
    private static int Call(nint o, int slot, uint a, OutputStreamInfo* b) => ((delegate* unmanaged[Stdcall]<nint, uint, OutputStreamInfo*, int>)Vt(o, slot))(o, a, b);
    private static int Call(nint o, int slot, uint a, uint b, OutputDataBuffer* c, uint* d) => ((delegate* unmanaged[Stdcall]<nint, uint, uint, OutputDataBuffer*, uint*, int>)Vt(o, slot))(o, a, b, c, d);
    private static int Call(nint o, int slot, byte** a, uint* b, uint* c) => ((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Vt(o, slot))(o, a, b, c);

    private static void Release(nint p)
    {
        if (p != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Vt(p, 2))(p);
    }

    private static void Check(int hr, string step)
    {
        if (hr < 0) throw new InvalidOperationException($"Media Foundation ({step}): 0x{hr:X8}");
    }

    public void Dispose()
    {
        Release(_codecApi);
        _codecApi = 0;
        Release(_mft);
        _mft = 0;
        if (_mfStarted)
        {
            _mfStarted = false;
            MFShutdown();
        }
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint coInit);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);
    [DllImport("mfplat.dll")] private static extern int MFStartup(int version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(nint* type);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(nint* sample);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint maxLength, nint* buffer);
}
