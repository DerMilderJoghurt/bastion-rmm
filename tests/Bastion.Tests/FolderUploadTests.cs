using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Channels;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bastion.Tests;

/// <summary>Ganze Ordner hochladen und Übertragungen abbrechen.</summary>
public sealed class FolderUploadTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bastion-ordner").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("Fotos", true)]
    [InlineData("Fotos/2026/Größe & so", true)]
    [InlineData(".versteckt/a", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("..", false)]
    [InlineData("a/../../b", false)]
    [InlineData("a/ .. /b", false)]
    [InlineData("./a", false)]
    [InlineData("/etc", false)]
    [InlineData("a//b", false)]
    [InlineData("a/", false)]
    [InlineData(@"a\..\b", false)]
    [InlineData(@"C:\Windows", false)]
    [InlineData("a\0b", false)]
    [InlineData("a\nb", false)]
    public void Nur_Pfade_innerhalb_des_Ziels(string? path, bool ok) => Assert.Equal(ok, RemoteFilesProtocol.IsInside(path));

    [Fact]
    public void Legt_Unterordner_an_und_laesst_vorhandene()
    {
        Directory.CreateDirectory(Path.Combine(_root, "a"));
        File.WriteAllText(Path.Combine(_root, "a", "alt.txt"), "alt");
        Assert.Equal(3, FolderUpload.Create(_root, ["a", "a/b/c", "leer"], default));
        Assert.True(Directory.Exists(Path.Combine(_root, "a", "b", "c")));
        Assert.True(Directory.Exists(Path.Combine(_root, "leer")));
        Assert.Equal("alt", File.ReadAllText(Path.Combine(_root, "a", "alt.txt")));
        Assert.Equal(0, FolderUpload.Create(_root, ["a/b/c", "leer"], default));
    }

    [Fact]
    public void Nennt_vorhandene_Dateien()
    {
        Directory.CreateDirectory(Path.Combine(_root, "a", "ordner"));
        File.WriteAllText(Path.Combine(_root, "a", "x.txt"), "12345");
        var found = FolderUpload.Existing(_root, ["a"], ["a/x.txt", "a/neu.txt", "a/ordner", "../x"], default);
        Assert.Equal(["a/x.txt", "a/ordner"], found.Select(f => f.Name));
        Assert.Equal([false, true], found.Select(f => f.Dir));
        Assert.Equal(5, found[0].Size);
        Assert.Throws<IOException>(() => FolderUpload.Existing(_root, ["a/x.txt"], [], default));
    }

    [Fact]
    public void Folgt_keiner_Verknuepfung_nach_aussen()
    {
        if (OperatingSystem.IsWindows()) return;
        var outside = Directory.CreateTempSubdirectory("bastion-fremd").FullName;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_root, "link"), outside);
            Assert.Throws<IOException>(() => FolderUpload.Create(_root, ["link/neu"], default));
            Assert.Throws<IOException>(() => FolderUpload.Inside(_root, "link"));
            Assert.Empty(Directory.GetFileSystemEntries(outside));
        }
        finally { Directory.Delete(outside, true); }
    }

    [Fact]
    public void Protokoll_fasst_Dateien_eines_Ordners_zusammen()
    {
        var log = new UploadLog();
        Assert.Null(log.Take());
        for (var i = 0; i < 25; i++) Assert.Null(log.Add("/ziel", $"Fotos/{i}.jpg"));
        var text = log.Take();
        Assert.StartsWith("/ziel → Fotos/0.jpg, ", text);
        Assert.EndsWith("Fotos/19.jpg … (25 Dateien)", text);
        Assert.Null(log.Take());
        Assert.Null(log.Add("/a", "x/1"));
        Assert.Equal("/a → x/1", log.Add("/b", "x/2"));
        for (var i = 1; i < UploadLog.Most; i++) Assert.Null(log.Add("/b", "x/n"));
        Assert.EndsWith("(500 Dateien)", log.Add("/b", "x/n"));
    }

    // ---- Übertragungen über eine echte Verbindung ----

    private sealed record Wire(WebSocket Browser, Task Agent, CancellationTokenSource Stop);

    private static Wire Connect()
    {
        var a = new System.IO.Pipelines.Pipe(new System.IO.Pipelines.PipeOptions(pauseWriterThreshold: 512 * 1024, resumeWriterThreshold: 256 * 1024));
        var b = new System.IO.Pipelines.Pipe(new System.IO.Pipelines.PipeOptions(pauseWriterThreshold: 512 * 1024, resumeWriterThreshold: 256 * 1024));
        var browser = WebSocket.CreateFromStream(new Duplex(a.Reader.AsStream(), b.Writer.AsStream()), new WebSocketCreationOptions { IsServer = false });
        var agent = WebSocket.CreateFromStream(new Duplex(b.Reader.AsStream(), a.Writer.AsStream()), new WebSocketCreationOptions { IsServer = true });
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return new(browser, new FilesChannel(new ChannelSocket(agent), NullLogger<FilesChannel>.Instance).RunAsync(stop.Token), stop);
    }

    private static Task SendAsync(Wire w, byte type, byte[] body) => w.Browser.SendAsync(new byte[] { type }.Concat(body).ToArray(), WebSocketMessageType.Binary, true, w.Stop.Token);
    private static Task AskAsync(Wire w, object request) => SendAsync(w, RemoteFilesProtocol.Request, JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web));
    private static byte[] Id(uint id, params byte[] data) => [.. BitConverter.GetBytes(id), .. data];

    private static async Task<FileResponse> AnswerAsync(Wire w, uint id)
    {
        while (true)
        {
            using var message = new MemoryStream();
            var buffer = new byte[64 * 1024];
            WebSocketReceiveResult r;
            do { r = await w.Browser.ReceiveAsync(buffer, w.Stop.Token); message.Write(buffer, 0, r.Count); } while (!r.EndOfMessage);
            Assert.NotEqual(WebSocketMessageType.Close, r.MessageType);
            var data = message.ToArray();
            if (data[0] != RemoteFilesProtocol.Response) continue;
            var answer = JsonSerializer.Deserialize<FileResponse>(data.AsSpan(1), JsonSerializerOptions.Web)!;
            if (answer.Id == id) return answer;
        }
    }

    [Fact]
    public async Task Abgebrochenes_Hochladen_laesst_die_vorhandene_Datei()
    {
        var w = Connect();
        var target = Path.Combine(_root, "plan.txt");
        File.WriteAllText(target, "vorher");
        await AskAsync(w, new { id = 1, op = "upload", path = _root, name = "plan.txt", size = 100, overwrite = true });
        Assert.False((await AnswerAsync(w, 1)).Done);
        await SendAsync(w, RemoteFilesProtocol.UploadChunk, Id(1, new byte[40]));
        await SendAsync(w, RemoteFilesProtocol.Cancel, Id(1));
        // Stücke, die noch unterwegs waren, zählen nicht mehr.
        await SendAsync(w, RemoteFilesProtocol.UploadChunk, Id(1, new byte[60]));
        await AskAsync(w, new { id = 2, op = "list", path = _root });
        Assert.Equal(["plan.txt"], (await AnswerAsync(w, 2)).Entries!.Select(e => e.Name));
        Assert.Equal("vorher", File.ReadAllText(target));
        await w.Stop.CancelAsync();
        await w.Agent;
    }

    [Fact]
    public async Task Abgebrochenes_Herunterladen_beendet_die_Verbindung_nicht()
    {
        var w = Connect();
        using (var big = File.Create(Path.Combine(_root, "gross.bin"))) big.SetLength(40 * 1024 * 1024);
        await AskAsync(w, new { id = 1, op = "download", path = Path.Combine(_root, "gross.bin") });
        // Der Browser holt nichts ab, der Agent steckt also mitten im Senden, wenn das Abbrechen kommt.
        await Task.Delay(300, w.Stop.Token);
        await SendAsync(w, RemoteFilesProtocol.Cancel, Id(1));
        await AskAsync(w, new { id = 2, op = "list", path = _root });
        Assert.Single((await AnswerAsync(w, 2)).Entries!);
        await w.Stop.CancelAsync();
        await w.Agent;
    }

    [Fact]
    public async Task Hochladen_in_Unterordner_bleibt_im_Ziel()
    {
        var w = Connect();
        await AskAsync(w, new { id = 1, op = "mkdirs", path = _root, folders = new[] { "a/b" } });
        Assert.Equal(2, (await AnswerAsync(w, 1)).Size);
        await AskAsync(w, new { id = 2, op = "upload", path = _root, sub = "a/b", name = "leer.txt", size = 0 });
        Assert.False((await AnswerAsync(w, 2)).Done);
        Assert.True((await AnswerAsync(w, 2)).Ok);
        Assert.True(File.Exists(Path.Combine(_root, "a", "b", "leer.txt")));
        await AskAsync(w, new { id = 3, op = "upload", path = Path.Combine(_root, "a"), sub = "../..", name = "x", size = 0 });
        Assert.False((await AnswerAsync(w, 3)).Ok);
        await AskAsync(w, new { id = 4, op = "upload", path = _root, name = "a", size = 3, overwrite = true });
        Assert.Contains("Ordner mit diesem Namen", (await AnswerAsync(w, 4)).Error);
        await w.Stop.CancelAsync();
        await w.Agent;
    }

    [Fact]
    public async Task Relay_prueft_lange_Anfragen_erst_vollstaendig()
    {
        var a = new System.IO.Pipelines.Pipe();
        var b = new System.IO.Pipelines.Pipe();
        var browser = WebSocket.CreateFromStream(new Duplex(Stream.Null, a.Writer.AsStream()), new WebSocketCreationOptions { IsServer = false });
        var relayIn = WebSocket.CreateFromStream(new Duplex(a.Reader.AsStream(), Stream.Null), new WebSocketCreationOptions { IsServer = true });
        var relayOut = WebSocket.CreateFromStream(new Duplex(Stream.Null, b.Writer.AsStream()), new WebSocketCreationOptions { IsServer = false });
        var agent = WebSocket.CreateFromStream(new Duplex(b.Reader.AsStream(), Stream.Null), new WebSocketCreationOptions { IsServer = true });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var seen = new List<int>();
        var pump = RelayEndpoints.PumpAsync(relayIn, relayOut, stop.Token, m => { seen.Add(m.Count); return true; }, whole: t => t == RemoteFilesProtocol.Request);
        async Task SendAsync(int size, bool split)
        {
            var data = new byte[size];
            data[0] = RemoteFilesProtocol.Request;
            if (split) { await browser.SendAsync(data.AsMemory(0, 10), WebSocketMessageType.Binary, false, stop.Token); await browser.SendAsync(data.AsMemory(10), WebSocketMessageType.Binary, true, stop.Token); }
            else await browser.SendAsync(data, WebSocketMessageType.Binary, true, stop.Token);
        }
        var sending = Task.Run(async () =>
        {
            await SendAsync(200_000, false);
            await SendAsync(300_000, true); // zu groß, fällt weg
            await SendAsync(500, true);
        });
        var got = new List<int>();
        var buffer = new byte[64 * 1024];
        for (var i = 0; i < 2; i++)
        {
            var n = 0;
            ValueWebSocketReceiveResult r;
            do { r = await agent.ReceiveAsync(buffer.AsMemory(), stop.Token); n += r.Count; } while (!r.EndOfMessage);
            got.Add(n);
        }
        Assert.Equal([200_000, 500], got);
        Assert.Equal([200_000, 500], seen);
        await sending;
        await stop.CancelAsync();
        try { await pump; } catch (OperationCanceledException) { } catch (WebSocketException) { }
    }

    private sealed class Duplex(Stream read, Stream write) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => write.Flush();
        public override Task FlushAsync(CancellationToken ct) => write.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => read.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => read.ReadAsync(buffer, ct);
        public override void Write(byte[] buffer, int offset, int count) => write.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => write.WriteAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
