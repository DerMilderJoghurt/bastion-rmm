using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Video;

/// <summary>
/// Video-Encoder über einen ffmpeg-Prozess: Rohbilder (BGRA) über stdin, Bitstrom über stdout
/// (VP9/AV1 als IVF, H.264 als FLV, beides einfach in einzelne Bilder zu zerlegen).
/// Ein Schlüsselbild auf Wunsch gibt es durch einen Neustart des Prozesses.
/// </summary>
public sealed class FfmpegVideoEncoder : IVideoEncoder
{
    private readonly string _ffmpeg;
    private readonly string _encoder;
    private readonly Action? _onOutput;
    private readonly ConcurrentQueue<EncodedVideo> _output = new();
    private readonly H264Stream _h264 = new();
    private Process? _process;
    private Stream? _stdin;
    private byte[] _row = [];
    private long _written;
    private long _received;
    private volatile string _error = "";
    private bool _disposed;

    public FfmpegVideoEncoder(string ffmpeg, string encoder, byte codec, VideoEncoderOptions options, Action? onOutput = null)
    {
        _ffmpeg = ffmpeg;
        _encoder = encoder;
        _onOutput = onOutput;
        Codec = codec;
        Options = options;
        Start();
    }

    public byte Codec { get; }
    public VideoEncoderOptions Options { get; }
    public int Pending => (int)Math.Max(0, Interlocked.Read(ref _written) - Interlocked.Read(ref _received));

    internal string Arguments()
    {
        var o = Options;
        var kbps = o.BitrateKbps.ToString(CultureInfo.InvariantCulture);
        var buf = Math.Max(100, o.BitrateKbps / 2).ToString(CultureInfo.InvariantCulture);
        var input = $"-hide_banner -loglevel error -f rawvideo -pix_fmt bgra -s {o.Width}x{o.Height} -framerate {o.Fps} -i pipe:0 " +
                    "-an -vf \"pad=ceil(iw/2)*2:ceil(ih/2)*2,format=yuv420p\" ";
        var rate = $"-b:v {kbps}k -maxrate {kbps}k -bufsize {buf}k -g 100000 ";
        var codec = _encoder switch
        {
            "libx264" => "-c:v libx264 -preset ultrafast -tune zerolatency -bf 0 " + rate + "-f flv -flvflags no_duration_filesize ",
            "libvpx-vp9" => "-c:v libvpx-vp9 -deadline realtime -cpu-used 8 -lag-in-frames 0 -auto-alt-ref 0 -row-mt 1 -tile-columns 2 " + rate + "-f ivf ",
            "libaom-av1" => "-c:v libaom-av1 -usage realtime -cpu-used 8 -lag-in-frames 0 -row-mt 1 -tiles 2x2 " + rate + "-f ivf ",
            "libsvtav1" => "-c:v libsvtav1 -preset 12 -svtav1-params pred-struct=1:lookahead=0 " + rate + "-f ivf ",
            _ => throw new NotSupportedException(_encoder),
        };
        return input + codec + "-flush_packets 1 pipe:1";
    }

    private void Start()
    {
        var psi = new ProcessStartInfo(_ffmpeg, Arguments())
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        var process = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg ließ sich nicht starten.");
        _process = process;
        _stdin = process.StandardInput.BaseStream;
        Interlocked.Exchange(ref _written, 0);
        Interlocked.Exchange(ref _received, 0);
        var stdout = process.StandardOutput.BaseStream;
        var stderr = process.StandardError;
        new Thread(() => ReadOutput(process, stdout)) { IsBackground = true, Name = "ffmpeg-out" }.Start();
        new Thread(() =>
        {
            try
            {
                while (stderr.ReadLine() is { } line)
                    if (line.Trim().Length > 0) _error = line.Trim();
            }
            catch (Exception) { }
        }) { IsBackground = true, Name = "ffmpeg-err" }.Start();
    }

    private void Stop()
    {
        var p = _process;
        _process = null;
        _stdin = null;
        if (p is null) return;
        try { p.StandardInput.Close(); } catch (Exception) { }
        try { if (!p.WaitForExit(300)) p.Kill(); } catch (Exception) { }
        p.Dispose();
    }

    public void Submit(ScreenFrame frame, bool keyframe)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (frame.Width != Options.Width || frame.Height != Options.Height)
            throw new ArgumentException("Bildgröße passt nicht zum Encoder.");
        if (keyframe && Interlocked.Read(ref _written) > 0)
        {
            // Rest des alten Prozesses verwerfen: der neue fängt mit einem Schlüsselbild an.
            Stop();
            _output.Clear();
            Start();
        }
        var process = _process;
        if (process is null || process.HasExited)
            throw new IOException("ffmpeg wurde beendet" + (_error != "" ? $": {_error}" : "."));

        var rowBytes = frame.Width * 4;
        try
        {
            if (frame.Stride == rowBytes)
            {
                _stdin!.Write(frame.Pixels, 0, rowBytes * frame.Height);
            }
            else
            {
                for (var y = 0; y < frame.Height; y++)
                    _stdin!.Write(frame.Pixels, y * frame.Stride, rowBytes);
            }
            _stdin!.Flush();
        }
        catch (IOException ex)
        {
            throw new IOException("ffmpeg nimmt keine Bilder an" + (_error != "" ? $": {_error}" : $": {ex.Message}"), ex);
        }
        Interlocked.Increment(ref _written);
    }

    public bool TryTake(out EncodedVideo video) => _output.TryDequeue(out video);

    private void ReadOutput(Process process, Stream stdout)
    {
        try
        {
            if (Codec == RemoteVideoCodec.H264) ReadFlv(process, stdout);
            else ReadIvf(process, stdout);
        }
        catch (Exception) { /* Prozess beendet oder Strom kaputt: Submit meldet den Fehler. */ }
    }

    private void Emit(Process process, EncodedVideo video)
    {
        if (!ReferenceEquals(process, _process)) return; // alter Prozess nach Neustart
        _output.Enqueue(video);
        Interlocked.Increment(ref _received);
        _onOutput?.Invoke();
    }

    private void ReadIvf(Process process, Stream s)
    {
        var header = new byte[32];
        if (!ReadExactly(s, header)) return;
        var frameHeader = new byte[12];
        while (ReadExactly(s, frameHeader))
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(frameHeader);
            if (size is < 0 or > 64 * 1024 * 1024) return;
            var data = new byte[size];
            if (!ReadExactly(s, data)) return;
            var key = Codec == RemoteVideoCodec.Vp9 ? IsVp9Keyframe(data) : IsAv1Keyframe(data);
            Emit(process, new EncodedVideo(data, key));
        }
    }

    private void ReadFlv(Process process, Stream s)
    {
        var header = new byte[13]; // 9 Byte Kopf + 4 Byte PreviousTagSize0
        if (!ReadExactly(s, header)) return;
        var tag = new byte[11];
        var lengthSize = 4;
        while (ReadExactly(s, tag))
        {
            var type = tag[0];
            var size = (tag[1] << 16) | (tag[2] << 8) | tag[3];
            var data = new byte[size];
            var trailer = new byte[4];
            if (!ReadExactly(s, data) || !ReadExactly(s, trailer)) return;
            if (type != 9 || size < 5 || (data[0] & 0x0F) != 7) continue; // nur H.264-Videotags
            var packetType = data[1];
            if (packetType == 0)
            {
                var (ps, len) = H264.FromAvcC(data.AsSpan(5));
                _h264.SetParameterSets(ps);
                lengthSize = len;
            }
            else if (packetType == 1)
            {
                var annexB = H264.FromAvcc(data.AsSpan(5), lengthSize);
                if (annexB.Length > 0) Emit(process, _h264.Process(annexB));
            }
        }
    }

    /// <summary>VP9: Kopf-Bits frame_marker, profile, show_existing_frame, frame_type (0 = Schlüsselbild).</summary>
    public static bool IsVp9Keyframe(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || (data[0] >> 6) != 2) return false;
        var profile = ((data[0] >> 5) & 1) | (((data[0] >> 4) & 1) << 1);
        var bit = profile == 3 ? 2 : 3; // Profil 3 hat ein reserviertes Bit mehr
        var showExisting = (data[0] >> bit) & 1;
        if (showExisting == 1) return false;
        return ((data[0] >> (bit - 1)) & 1) == 0;
    }

    /// <summary>AV1: Schlüsselbilder dieser Encoder bringen einen Sequenzkopf (OBU-Typ 1) mit.</summary>
    public static bool IsAv1Keyframe(ReadOnlySpan<byte> data)
    {
        var i = 0;
        while (i < data.Length)
        {
            var header = data[i];
            var type = (header >> 3) & 0x0F;
            var hasExtension = (header & 0x04) != 0;
            var hasSize = (header & 0x02) != 0;
            if (type == 1) return true;
            i += hasExtension ? 2 : 1;
            if (!hasSize) return false;
            ulong size = 0;
            for (var shift = 0; shift < 56 && i < data.Length; shift += 7)
            {
                var b = data[i++];
                size |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
            }
            if (size > (ulong)(data.Length - i)) return false;
            i += (int)size;
        }
        return false;
    }

    private static bool ReadExactly(Stream s, byte[] buffer)
    {
        try
        {
            s.ReadExactly(buffer);
            return true;
        }
        catch (EndOfStreamException) { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
