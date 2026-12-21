using System.Diagnostics;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Video;

/// <summary>Ein kodiertes Videobild. H.264 als Annex B, VP9/AV1 als einzelnes Bild.</summary>
public readonly record struct EncodedVideo(byte[] Data, bool Keyframe);

/// <summary>Einstellungen für einen Video-Encoder. Breite/Höhe sind die Größe der Bilder, die hineingehen.</summary>
public sealed record VideoEncoderOptions(int Width, int Height, int Fps, int BitrateKbps);

/// <summary>
/// Video-Encoder für die Fernwartung. Bilder gehen mit <see cref="Submit"/> hinein, fertige Bilder kommen über
/// <see cref="TryTake"/> heraus (sofort oder etwas später, je nach Encoder).
/// </summary>
public interface IVideoEncoder : IDisposable
{
    byte Codec { get; }
    VideoEncoderOptions Options { get; }

    /// <summary>Bilder, die abgegeben, aber noch nicht fertig kodiert sind.</summary>
    int Pending { get; }

    void Submit(ScreenFrame frame, bool keyframe);
    bool TryTake(out EncodedVideo video);
}

/// <summary>Welche Video-Encoder es auf dem Gerät gibt und wie man sie anlegt.</summary>
public static class VideoEncoders
{
    private static readonly Lazy<IReadOnlyList<byte>> AvailableLazy = new(Probe);

    /// <summary>Verfügbare Video-Codecs (ohne JPEG), in der Reihenfolge H.264, VP9, AV1.</summary>
    public static IReadOnlyList<byte> Available => AvailableLazy.Value;

    /// <summary>Bitrate, wenn „automatisch“ gewählt ist: grob nach Pixeln und Bildrate, 1–20 Mbit/s.</summary>
    public static int AutoBitrateKbps(int width, int height, int fps)
        => (int)Math.Clamp((long)width * height * fps * 7 / 100_000, 1_000, 20_000);

    public static IVideoEncoder Create(byte codec, VideoEncoderOptions options, Action? onOutput = null)
    {
        if (codec == RemoteVideoCodec.H264 && OperatingSystem.IsWindows() && MediaFoundation.Value)
        {
            try { return new MediaFoundationH264Encoder(options); }
            catch (Exception) when (Ffmpeg.Value.Path is not null) { /* weiter mit ffmpeg */ }
        }
        var (path, codecs) = Ffmpeg.Value;
        if (path is null || !codecs.ContainsKey(codec))
            throw new NotSupportedException($"{RemoteVideoCodec.Name(codec).ToUpperInvariant()} gibt es auf diesem Gerät nicht.");
        return new FfmpegVideoEncoder(path, codecs[codec], codec, options, onOutput);
    }

    private static IReadOnlyList<byte> Probe()
    {
        var result = new List<byte>();
        if ((OperatingSystem.IsWindows() && MediaFoundation.Value) || Ffmpeg.Value.Codecs.ContainsKey(RemoteVideoCodec.H264))
            result.Add(RemoteVideoCodec.H264);
        foreach (var codec in new[] { RemoteVideoCodec.Vp9, RemoteVideoCodec.Av1 })
            if (Ffmpeg.Value.Codecs.ContainsKey(codec)) result.Add(codec);
        return result;
    }

    private static readonly Lazy<bool> MediaFoundation = new(() =>
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var probe = new MediaFoundationH264Encoder(new VideoEncoderOptions(640, 360, 30, 1_000));
            return true;
        }
        catch (Exception) { return false; }
    });

    /// <summary>ffmpeg auf dem Gerät (BASTION_FFMPEG oder im PATH) und welche passenden Encoder es kennt.</summary>
    private static readonly Lazy<(string? Path, Dictionary<byte, string> Codecs)> Ffmpeg = new(() =>
    {
        var path = FindFfmpeg();
        var codecs = new Dictionary<byte, string>();
        if (path is null) return (null, codecs);
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path, "-hide_banner -encoders")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            })!;
            var errors = p.StandardError.ReadToEndAsync();
            var text = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch (Exception) { } return (null, codecs); }
            var list = text.Result;
            bool Has(string name) => list.Contains($" {name} ", StringComparison.Ordinal);
            if (Has("libx264")) codecs[RemoteVideoCodec.H264] = "libx264";
            if (Has("libvpx-vp9")) codecs[RemoteVideoCodec.Vp9] = "libvpx-vp9";
            if (Has("libaom-av1")) codecs[RemoteVideoCodec.Av1] = "libaom-av1";
            else if (Has("libsvtav1")) codecs[RemoteVideoCodec.Av1] = "libsvtav1";
        }
        catch (Exception) { return (null, codecs); }
        return (path, codecs);
    });

    private static string? FindFfmpeg()
    {
        var configured = Environment.GetEnvironmentVariable("BASTION_FFMPEG");
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? configured : null;
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        // Vom Agent mitgebrachtes ffmpeg (LGPL-Build, kommt vom Server), sonst eines aus dem PATH.
        if (Updates.AgentToolPaths.Find("ffmpeg", name) is { } bundled) return bundled;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}
