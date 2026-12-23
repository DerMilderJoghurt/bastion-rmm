using System.Net;
using System.Net.Sockets;
using System.Text;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Services;
using Bastion.Agent.Updates;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Hängende Agent-Updates, Neustart des Agents und das Log auf der Platte (ab Agent 0.72.0).</summary>
public sealed class AgentUpkeepTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bastion-test").FullName;
    public void Dispose() => Directory.Delete(_directory, true);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    // ---------- Download ----------

    /// <summary>Server, der Kopfzeilen und einen Teil des Inhalts schickt und dann schweigt, wie nach einem Ruhezustand.</summary>
    private static (string Url, TcpListener Listener) StallingServer(int length, int sent)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {length}\r\n\r\n"));
            await stream.WriteAsync(new byte[sent]);
            await Task.Delay(TimeSpan.FromSeconds(30));
            client.Dispose();
        });
        return ($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/agent", listener);
    }

    [Fact]
    public async Task StalledDownloadEndsWithAnError()
    {
        var (url, listener) = StallingServer(1000, 100);
        using var http = new HttpClient();
        var error = await Assert.ThrowsAsync<TimeoutException>(() => Download.SaveAsync(http, new HttpRequestMessage(HttpMethod.Get, url), Path.Combine(_directory, "x"), TimeSpan.FromMinutes(5), CancellationToken.None, TimeSpan.FromMilliseconds(500)));
        Assert.Contains("nicht voran", error.Message);
        listener.Stop();
    }

    [Fact]
    public async Task CompleteDownloadIsSaved()
    {
        var (url, listener) = StallingServer(1000, 1000);
        using var http = new HttpClient();
        var file = Path.Combine(_directory, "x");
        Assert.Equal(1000, await Download.SaveAsync(http, new HttpRequestMessage(HttpMethod.Get, url), file, TimeSpan.FromMinutes(5), CancellationToken.None, TimeSpan.FromSeconds(10)));
        Assert.Equal(1000, new FileInfo(file).Length);
        listener.Stop();
    }

    [Theory]
    [InlineData(true, false, 1, false)]
    [InlineData(true, false, 3, true)]
    [InlineData(true, true, 60, false)] // mitten im Tausch der Programmdatei nie
    [InlineData(false, false, 20, false)]
    [InlineData(false, false, 40, true)]
    public void ANewOfferReplacesAStuckUpdate(bool now, bool installing, int minutes, bool expected) => Assert.Equal(expected, AgentUpdater.Replaces(now, installing, TimeSpan.FromMinutes(minutes)));

    // ---------- Hängende Updates am Server ----------

    [Theory]
    [InlineData("0.70.0", 19, false)]
    [InlineData("0.70.0", 21, true)]
    [InlineData("0.72.0", 21, false)] // löst sich selbst
    [InlineData("0.72.0", 46, true)]
    [InlineData("0.73.0", 46, false)] // ist schon da
    public void UpdatesCountAsStuckAfterAWhile(string agent, int minutes, bool stuck)
    {
        var now = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);
        var json = new AgentUpdateStatus("0.73.0", AgentUpdateStage.Downloading, null, now.AddMinutes(-minutes)).ToJson();
        Assert.Equal(stuck, AgentUpdateStatus.StuckFor(json, agent, now) is not null);
        Assert.Null(AgentUpdateStatus.BlockedFor(json, agent, now)); // noch kein Neustart versucht
    }

    [Fact]
    public void TheHintAppearsOnlyAfterTheRestartDidNotHelp()
    {
        var now = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);
        AgentUpdateStatus Restarted(int ago) => new("0.72.0", AgentUpdateStage.Downloading, null, now.AddHours(-2)) { RestartUtc = now.AddMinutes(-ago) };
        Assert.Null(AgentUpdateStatus.BlockedFor(Restarted(2).ToJson(), "0.70.0", now));
        Assert.NotNull(AgentUpdateStatus.BlockedFor(Restarted(6).ToJson(), "0.70.0", now));
        Assert.Null(AgentUpdateStatus.BlockedFor(Restarted(6).ToJson(), "0.72.0", now));
    }

    [Theory]
    [InlineData("windows", "BastionAgent")]
    [InlineData("macos", "de.bastion-rmm.agent")]
    [InlineData("linux", "bastion-agent")]
    public void RestartTouchesOnlyTheOwnService(string platform, string service)
    {
        var (_, command) = AgentRestarts.CommandFor(platform)!.Value;
        Assert.Contains(service, command);
        Assert.DoesNotContain("\n", command);
        Assert.DoesNotContain("Restart-Computer", command);
    }

    // ---------- Log ----------

    [Fact]
    public void LogSurvivesARestartAndForgetsAfterThirtyDays()
    {
        var clock = new Clock(new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero));
        new LogFile(_directory, time: clock).Add("2026-11-01 08:00:00 INFO  A: alt");
        clock.Now = clock.Now.AddDays(20);
        new LogFile(_directory, time: clock).Add("2026-11-21 08:00:00 WARN  A: mittel");
        Assert.Equal(2, new LogFile(_directory, time: clock).Tail(100).Count);
        clock.Now = clock.Now.AddDays(12);
        var log = new LogFile(_directory, time: clock);
        log.Add("2026-12-03 08:00:00 INFO  A: neu");
        Assert.Equal(["2026-11-21 08:00:00 WARN  A: mittel", "2026-12-03 08:00:00 INFO  A: neu"], log.Tail(100));
        Assert.Equal(["2026-12-03 08:00:00 INFO  A: neu"], log.Tail(1));
    }

    [Fact]
    public void LogStaysBelowItsLimit()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        var log = new LogFile(_directory, maxFile: 1000, maxTotal: 5000, time: clock);
        for (var i = 0; i < 300; i++) log.Add($"2026-12-01 08:00:00 INFO  A: Zeile {i:000} {new string('x', 40)}");
        Assert.InRange(Directory.GetFiles(_directory).Sum(f => new FileInfo(f).Length), 1000, 5200);
        Assert.Contains("Zeile 299", log.Tail(1)[0]);
    }

    [Fact]
    public void FilterKeepsTheLinesThatBelongToAMessage()
    {
        var log = new LogFile(_directory);
        foreach (var line in new[] { "2026-12-01 08:00:00 INFO  A: eins", "2026-12-01 08:00:01 ERROR A: zwei", "   bei Stelle X", "2026-12-01 08:00:02 DEBUG A: drei" }) log.Add(line);
        Assert.Equal(["2026-12-01 08:00:01 ERROR A: zwei", "   bei Stelle X"], log.Tail(100, l => AgentLogLevels.Includes(AgentLogLevels.Error, l)));
        Assert.Equal(3, log.Tail(100, l => AgentLogLevels.Includes(AgentLogLevels.Info, l)).Count);
        Assert.Equal(4, log.Tail(100, l => AgentLogLevels.Includes(AgentLogLevels.Debug, l)).Count);
    }

    [Fact]
    public void SleepIsNoticedOnlyWhenTheClockJumps()
    {
        var at = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);
        Assert.Null(SleepWatch.Gap(at, at.AddSeconds(16)));
        Assert.Equal(TimeSpan.FromMinutes(30), SleepWatch.Gap(at, at.AddSeconds(15).AddMinutes(30)));
    }
}
