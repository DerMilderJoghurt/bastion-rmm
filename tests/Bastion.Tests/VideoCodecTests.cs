using Bastion.Agent.Remote;
using Bastion.Agent.Remote.Video;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class VideoCodecTests
{
    private static ScreenFrame Solid(int w, int h, byte b, byte g, byte r)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
        return new ScreenFrame(px, w, h, w * 4);
    }

    [Fact]
    public void Nv12ConvertsWhiteAndPadsOddSizes()
    {
        var frame = Solid(3, 3, 255, 255, 255);
        var dst = new byte[Nv12.Size(4, 4)];
        Nv12.FromBgra(frame, dst, 4, 4);
        Assert.All(dst[..16], y => Assert.Equal(235, y));
        Assert.All(dst[16..], uv => Assert.InRange(uv, 127, 129));
    }

    [Fact]
    public void Nv12ConvertsRed()
    {
        var dst = new byte[Nv12.Size(2, 2)];
        Nv12.FromBgra(Solid(2, 2, 0, 0, 255), dst, 2, 2);
        Assert.Equal(82, dst[0]);
        Assert.Equal(90, dst[4]);   // U
        Assert.Equal(240, dst[5]);  // V
    }

    private static readonly byte[] Sps = [0x67, 0x64, 0x00, 0x1F, 0xAC];
    private static readonly byte[] Pps = [0x68, 0xEE, 0x3C];
    private static readonly byte[] Idr = [0x65, 0x88, 0x84];
    private static readonly byte[] Slice = [0x41, 0x9A, 0x02];

    private static byte[] AnnexB(params byte[][] nals) => [.. nals.SelectMany(n => new byte[] { 0, 0, 0, 1 }.Concat(n))];

    [Fact]
    public void H264NalsAreFound()
    {
        var nals = H264.Nals(AnnexB(Sps, Pps, Idr));
        Assert.Equal([7, 8, 5], nals.Select(n => n.Type));
        Assert.Equal(Sps.Length, nals[0].Length);
    }

    [Fact]
    public void AvccIsConvertedToAnnexB()
    {
        byte[] avcc = [0, 0, 0, 3, .. Idr, 0, 0, 0, 3, .. Slice];
        Assert.Equal(AnnexB(Idr, Slice), H264.FromAvcc(avcc, 4));

        byte[] record = [1, 0x64, 0, 0x1F, 0xFF, 0xE1, 0, (byte)Sps.Length, .. Sps, 1, 0, (byte)Pps.Length, .. Pps];
        var (ps, lengthSize) = H264.FromAvcC(record);
        Assert.Equal(4, lengthSize);
        Assert.Equal(AnnexB(Sps, Pps), ps);
    }

    [Fact]
    public void KeyframesGetParameterSets()
    {
        var stream = new H264Stream();
        var first = stream.Process(AnnexB(Sps, Pps, Idr));
        Assert.True(first.Keyframe);
        var delta = stream.Process(AnnexB(Slice));
        Assert.False(delta.Keyframe);
        Assert.Equal(AnnexB(Slice), delta.Data);
        var key = stream.Process(AnnexB(Idr));
        Assert.True(key.Keyframe);
        Assert.Equal(AnnexB(Sps, Pps, Idr), key.Data);
    }

    [Fact]
    public void Vp9AndAv1KeyframesAreDetected()
    {
        Assert.True(FfmpegVideoEncoder.IsVp9Keyframe([0x82, 0x49, 0x83]));   // Profil 0, frame_type 0
        Assert.False(FfmpegVideoEncoder.IsVp9Keyframe([0x86, 0x00]));        // frame_type 1
        Assert.True(FfmpegVideoEncoder.IsAv1Keyframe([0x12, 0x00, 0x0A, 0x02, 0x00, 0x00]));  // TD, Sequenzkopf
        Assert.False(FfmpegVideoEncoder.IsAv1Keyframe([0x12, 0x00, 0x32, 0x01, 0x00]));       // TD, Frame
    }

    [Fact]
    public void SettingsCodecNamesRoundTrip()
    {
        foreach (var codec in new[] { RemoteVideoCodec.Jpeg, RemoteVideoCodec.H264, RemoteVideoCodec.Vp9, RemoteVideoCodec.Av1 })
            Assert.Equal(codec, RemoteVideoCodec.FromName(RemoteVideoCodec.Name(codec)));
        Assert.InRange(VideoEncoders.AutoBitrateKbps(1920, 1080, 30), 3_000, 6_000);
        Assert.Equal(1_000, VideoEncoders.AutoBitrateKbps(320, 200, 5));
    }

    [Theory]
    [InlineData(RemoteVideoCodec.Vp9)]
    [InlineData(RemoteVideoCodec.H264)]
    public void FfmpegEncoderProducesKeyframeFirst(byte codec)
    {
        if (!VideoEncoders.Available.Contains(codec)) return; // ohne ffmpeg nichts zu prüfen
        using var encoder = VideoEncoders.Create(codec, new VideoEncoderOptions(161, 91, 10, 500));
        var results = new List<EncodedVideo>();
        for (var i = 0; i < 3; i++)
            encoder.Submit(Solid(161, 91, (byte)(i * 40), 80, 120), i == 0);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (results.Count < 3 && DateTime.UtcNow < deadline)
        {
            if (encoder.TryTake(out var v)) results.Add(v);
            else Thread.Sleep(20);
        }
        Assert.Equal(3, results.Count);
        Assert.True(results[0].Keyframe);
        Assert.False(results[1].Keyframe);
        Assert.Equal(0, encoder.Pending);

        // Schlüsselbild auf Wunsch (ffmpeg: Neustart des Prozesses)
        encoder.Submit(Solid(161, 91, 0, 0, 0), true);
        deadline = DateTime.UtcNow.AddSeconds(10);
        EncodedVideo next = default;
        while (DateTime.UtcNow < deadline && !encoder.TryTake(out next)) Thread.Sleep(20);
        Assert.True(next.Keyframe);
    }
}
