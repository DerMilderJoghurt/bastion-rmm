using System.Net.WebSockets;
using System.Text;
using Bastion.Agent.Network;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace Bastion.Tests;

/// <summary>Speedtest: Messung gegen den eigenen Server und nach dem Protokoll von M-Lab.</summary>
[Collection(nameof(MeasuringAlone))]
public sealed class SpeedTestTests
{
    private static async Task<WebApplication> StartAsync(Action<WebApplication> map)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        map(app);
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task Misst_mit_dem_eigenen_Server()
    {
        await using var app = await StartAsync(a =>
        {
            a.MapGet(AgentProtocol.SpeedTestPath, () => Results.NoContent());
            a.MapGet(AgentProtocol.SpeedTestPath + "/down", (Delegate)SpeedTests.DownAsync);
            a.MapPost(AgentProtocol.SpeedTestPath + "/up", (Delegate)SpeedTests.UpAsync);
        });
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()), Timeout = Timeout.InfiniteTimeSpan };
        var progress = new SpeedProgress(_ => { });
        await SpeedTest.MeasureAsync(http, progress, 4, TimeSpan.FromSeconds(3), CancellationToken.None);
        Assert.True(progress.Down > 1_000_000 && progress.Up > 1_000_000 && progress.LatencyMs >= 0, $"{progress.Down} {progress.Up} {progress.LatencyMs}");
        Assert.True(progress.BytesDown > 0 && progress.BytesUp > 0);
    }

    [Fact]
    public async Task Belegter_Server_wird_genannt()
    {
        await using var app = await StartAsync(a => a.MapGet(AgentProtocol.SpeedTestPath, () => Results.Conflict()));
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        Assert.Contains("anderen Gerät", (await Assert.ThrowsAsync<InvalidOperationException>(() => SpeedTest.MeasureAsync(http, new(_ => { }), 1, TimeSpan.FromSeconds(1), CancellationToken.None))).Message);
    }

    [Fact]
    public async Task Misst_nach_ndt7()
    {
        await using var app = await StartAsync(a =>
        {
            a.UseWebSockets();
            a.MapGet("/nearest", (HttpContext c) =>
            {
                var host = $"ws://{c.Request.Host}";
                return Results.Text($$"""{"results":[{"location":{"city":"Musterstadt","country":"DE"},"urls":{"wss:///ndt/v7/download":"{{host}}/down","wss:///ndt/v7/upload":"{{host}}/up"} } ] }""", "application/json");
            });
            a.MapGet("/down", async (HttpContext c) =>
            {
                using var socket = await c.WebSockets.AcceptWebSocketAsync("net.measurementlab.ndt.v7");
                var until = DateTime.UtcNow.AddSeconds(1.3);
                await socket.SendAsync(Encoding.UTF8.GetBytes("""{"TCPInfo":{"MinRTT":12340}}"""), WebSocketMessageType.Text, true, default);
                while (DateTime.UtcNow < until) await socket.SendAsync(new byte[8192], WebSocketMessageType.Binary, true, default);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default);
            });
            a.MapGet("/up", async (HttpContext c) =>
            {
                using var socket = await c.WebSockets.AcceptWebSocketAsync("net.measurementlab.ndt.v7");
                var until = DateTime.UtcNow.AddSeconds(1.3);
                var buffer = new byte[65536];
                while (DateTime.UtcNow < until) await socket.ReceiveAsync(buffer, default);
                await socket.SendAsync(Encoding.UTF8.GetBytes("""{"TCPInfo":{"BytesReceived":25000000,"ElapsedTime":2000000}}"""), WebSocketMessageType.Text, true, default);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default);
                while (socket.State == WebSocketState.CloseSent && (await socket.ReceiveAsync(buffer, default)).MessageType != WebSocketMessageType.Close) { }
            });
        });
        var progress = new SpeedProgress(_ => { });
        await new MLabClient(new Uri(app.Urls.First() + "/nearest"), trustAnyHost: true).RunAsync(progress, 1, CancellationToken.None);
        Assert.Equal(("Musterstadt, DE", 12.3, 100_000_000), (progress.Place, progress.LatencyMs, progress.Up));
        Assert.True(progress.Down > 1_000_000);
    }

    [Fact]
    public async Task Misst_mit_mehreren_Verbindungen()
    {
        var streams = new System.Collections.Concurrent.ConcurrentBag<string>();
        await using var app = await StartAsync(a =>
        {
            a.UseWebSockets();
            a.MapGet("/nearest", (HttpContext c) =>
            {
                var host = $"ws://{c.Request.Host}";
                return Results.Text($$"""{"results":[{"urls":{"wss:///throughput/v1/download":"{{host}}/down?token=x","wss:///throughput/v1/upload":"{{host}}/up?token=x"} } ] }""", "application/json");
            });
            a.MapGet("/down", async (HttpContext c) =>
            {
                streams.Add($"{c.Request.Query["token"]} {c.Request.Query["streams"]} {c.Request.Query["duration"]}");
                using var socket = await c.WebSockets.AcceptWebSocketAsync("net.measurementlab.throughput.v1");
                var until = DateTime.UtcNow.AddSeconds(1.3);
                await socket.SendAsync(Encoding.UTF8.GetBytes("""{"TCPInfo":{"MinRTT":8000}}"""), WebSocketMessageType.Text, true, default);
                while (DateTime.UtcNow < until) await socket.SendAsync(new byte[8192], WebSocketMessageType.Binary, true, default);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default);
            });
            a.MapGet("/up", async (HttpContext c) =>
            {
                using var socket = await c.WebSockets.AcceptWebSocketAsync("net.measurementlab.throughput.v1");
                var until = DateTime.UtcNow.AddSeconds(1.3);
                var buffer = new byte[65536];
                while (DateTime.UtcNow < until) await socket.ReceiveAsync(buffer, default);
                await socket.SendAsync(Encoding.UTF8.GetBytes("""{"Application":{"BytesReceived":25000000},"ElapsedTime":2000000}"""), WebSocketMessageType.Text, true, default);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default);
                while (socket.State == WebSocketState.CloseSent && (await socket.ReceiveAsync(buffer, default)).MessageType != WebSocketMessageType.Close) { }
            });
        });
        var progress = new SpeedProgress(_ => { });
        await new MLabClient(new Uri(app.Urls.First() + "/nearest"), trustAnyHost: true).RunAsync(progress, 3, CancellationToken.None);
        Assert.Equal(["x 3 10000", "x 3 10000", "x 3 10000"], streams);
        // Drei Verbindungen mit je 100 Mbit/s.
        Assert.Equal((8.0, 300_000_000), (progress.LatencyMs, progress.Up));
        Assert.True(progress.Down > 1_000_000);
    }

    [Theory]
    [InlineData("wss://ndt-mlab1-fra01.measurement-lab.org/ndt/v7/download?access_token=x", true)]
    [InlineData("wss://measurement-lab.org.example.com/ndt/v7/download", false)]
    [InlineData("ws://ndt-mlab1-fra01.measurement-lab.org/ndt/v7/download", false)]
    [InlineData("https://ndt-mlab1-fra01.measurement-lab.org/ndt/v7/download", false)]
    public void Verbindet_nur_zu_M_Lab(string url, bool ok)
        => Assert.Equal(ok, MLabClient.Parse($$"""{"results":[{"urls":{"wss:///ndt/v7/download":"{{url}}","wss:///ndt/v7/upload":"{{url}}"} } ] }""", MLabClient.Single) is not null);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Nur_ein_Geraet_misst_zugleich()
    {
        var clock = new Clock();
        var tests = new SpeedTests(clock);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        Assert.False(tests.IsReserved(a));
        Assert.True(tests.TryReserve(a));
        Assert.False(tests.TryReserve(b));
        Assert.Equal((true, false), (tests.IsReserved(a), tests.IsReserved(b)));
        tests.Release(b);
        Assert.True(tests.IsReserved(a));
        tests.Release(a);
        Assert.True(tests.TryReserve(b));
        // Meldet sich das Gerät nicht mehr, wird der Platz von selbst frei.
        clock.Now += TimeSpan.FromMinutes(2);
        Assert.False(tests.IsReserved(b));
        Assert.True(tests.TryReserve(a));
    }
}

/// <summary>Misst Zeit und Durchsatz. Neben Tausenden anderen Tests kommt die Messung auf einem langsamen Rechner nicht zum Zug, deshalb läuft sie allein.</summary>
[CollectionDefinition(nameof(MeasuringAlone), DisableParallelization = true)]
public sealed class MeasuringAlone;
