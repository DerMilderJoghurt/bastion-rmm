using System.Buffers.Binary;
using Bastion.Agent.Remote;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http;
using SkiaSharp;

namespace Bastion.Tests;

public class RemoteDesktopTests
{
    private static ScreenFrame Solid(int w, int h, byte value)
    {
        var px = new byte[w * h * 4];
        Array.Fill(px, value);
        return new ScreenFrame(px, w, h, w * 4);
    }

    [Fact]
    public void FirstFrameIsSentCompletely()
    {
        var enc = new FrameEncoder();
        var rects = enc.Diff(Solid(200, 100, 10));
        Assert.Equal([new TileRect(0, 0, 200, 100)], rects);
    }

    [Fact]
    public void UnchangedFrameSendsNothing()
    {
        var enc = new FrameEncoder();
        enc.Diff(Solid(200, 100, 10));
        Assert.Empty(enc.Diff(Solid(200, 100, 10)));
    }

    [Fact]
    public void OnlyChangedTilesAreSent()
    {
        var enc = new FrameEncoder();
        enc.Diff(Solid(640, 640, 10));
        var next = Solid(640, 640, 10);
        // Ein Pixel in Kachel (2,1) und einer in der benachbarten Kachel (3,1) ändern.
        next.Pixels[(70 * 640 + 130) * 4] = 99;
        next.Pixels[(70 * 640 + 200) * 4] = 99;
        var rects = enc.Diff(next);
        Assert.Equal([new TileRect(128, 64, 128, 64)], rects);
        Assert.Empty(enc.Diff(next));
    }

    [Fact]
    public void EdgeTilesAreClippedToScreen()
    {
        var enc = new FrameEncoder();
        enc.Diff(Solid(100, 70, 0));
        var next = Solid(100, 70, 0);
        next.Pixels[(69 * 100 + 99) * 4] = 1;
        Assert.Equal([new TileRect(64, 64, 36, 6)], enc.Diff(next));
    }

    [Fact]
    public void VerticalRunsAreMerged()
    {
        var dirty = new bool[3, 3];
        dirty[0, 1] = dirty[1, 1] = dirty[2, 1] = true;
        dirty[2, 2] = true;
        var rects = FrameEncoder.Merge(dirty, 3, 3, 192, 192);
        Assert.Contains(new TileRect(64, 0, 64, 128), rects);
        Assert.Contains(new TileRect(64, 128, 128, 64), rects);
        Assert.Equal(2, rects.Count);
    }

    [Fact]
    public void FrameMessageContainsDecodableJpegs()
    {
        var enc = new FrameEncoder { Quality = 80 };
        var frame = Solid(130, 70, 200);
        var rects = enc.Diff(frame);
        var msg = enc.EncodeMessage(frame, rects);

        Assert.Equal(RemoteDesktopProtocol.Frame, msg[0]);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(1)));
        Assert.Equal(130, BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(7)));
        Assert.Equal(70, BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(9)));
        var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(11));
        Assert.Equal(msg.Length, 15 + len);
        using var bitmap = SKBitmap.Decode(msg.AsSpan(15, len));
        Assert.Equal(130, bitmap.Width);
        Assert.Equal(70, bitmap.Height);
    }

    [Theory]
    [InlineData("KeyA", 0x1E, false)]
    [InlineData("Enter", 0x1C, false)]
    [InlineData("NumpadEnter", 0x1C, true)]
    [InlineData("AltRight", 0x38, true)]
    [InlineData("IntlBackslash", 0x56, false)]
    [InlineData("Delete", 0x53, true)]
    [InlineData("F12", 0x58, false)]
    public void KeyCodesMapToScancodes(string code, int scan, bool extended)
    {
        Assert.True(KeyCodes.TryGet(code, out var sc));
        Assert.Equal(scan, sc.Code);
        Assert.Equal(extended, sc.Extended);
    }

    [Fact]
    public void UnknownKeyIsIgnored() => Assert.False(KeyCodes.TryGet("Fn", out _));

    [Fact]
    public async Task FramedStreamKeepsMessageBoundaries()
    {
        var ms = new MemoryStream();
        var writer = new FramedStream(ms);
        await writer.WriteAsync(new byte[] { 1, 2, 3 }, default);
        await writer.WriteAsync(Array.Empty<byte>(), default);
        await writer.WriteAsync(new byte[70_000], default);
        ms.Position = 0;
        var reader = new FramedStream(ms);
        Assert.Equal([1, 2, 3], await reader.ReadAsync(default));
        Assert.Empty((await reader.ReadAsync(default))!);
        Assert.Equal(70_000, (await reader.ReadAsync(default))!.Length);
        Assert.Null(await reader.ReadAsync(default));
    }

    [Fact]
    public async Task FramedStreamRejectsOversizedMessages()
    {
        var ms = new MemoryStream([0xFF, 0xFF, 0xFF, 0x7F]);
        await Assert.ThrowsAsync<InvalidDataException>(() => new FramedStream(ms, 1024).ReadAsync(default));
    }

    [Theory]
    [InlineData("https://rmm.example.de", "rmm.example.de", true)]
    [InlineData("https://evil.example", "rmm.example.de", false)]
    [InlineData("", "rmm.example.de", false)]
    [InlineData("http://localhost:8080", "localhost:8080", true)]
    public void ViewerMustComeFromSameOrigin(string origin, string host, bool expected)
    {
        var http = new DefaultHttpContext();
        http.Request.Host = new HostString(host);
        if (origin.Length > 0) http.Request.Headers.Origin = origin;
        Assert.Equal(expected, RelayEndpoints.IsSameOrigin(http));
    }

    [Fact]
    public void SessionsArePerAgentAndExpire()
    {
        var time = new ManualTime();
        var store = new RemoteSessionStore(time);
        var s = store.Create(Guid.NewGuid(), "admin");
        Assert.Same(s, store.Find(s.Id));
        time.Now += RemoteSessionStore.PairingTimeout + TimeSpan.FromSeconds(10);
        Assert.Null(store.Find(s.Id));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
