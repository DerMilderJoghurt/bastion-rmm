using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Agent.Remote.Background;
using Bastion.Server.Background;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Werkzeuge im Hintergrundmodus erneuern (0.70.4): alte Fassung bleibt, bis die neue geprüft ist.</summary>
public sealed class ToolRefreshTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bastion-tools").FullName;
    private readonly Vendor _vendor = new();
    private readonly Clock _clock = new();
    private bool _running;
    private string? _signature;

    public void Dispose() => Directory.Delete(_root, true);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Vendor : HttpMessageHandler
    {
        public byte[] Body = [];
        public string? Tag;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public bool Down;
        public int Requests;
        public CancellationTokenSource? CancelDuring;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            CancelDuring?.Cancel();
            ct.ThrowIfCancellationRequested();
            if (Down) throw new HttpRequestException("nicht erreichbar");
            if (Tag is not null && request.Headers.IfNoneMatch.Any(t => t.ToString() == Tag)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            var response = new HttpResponseMessage(Status) { Content = new ByteArrayContent(Body) };
            if (Tag is not null) response.Headers.TryAddWithoutValidation("ETag", Tag);
            return Task.FromResult(response);
        }
    }

    private BackgroundTools Tools() => new(NullLogger<BackgroundTools>.Instance)
    {
        Root = _root, Handler = () => _vendor, Time = _clock, Running = _ => _running, Signature = _ => _signature,
    };

    private static byte[] Zip(string content, string name = "Tool.exe")
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open())) writer.Write(content);
        return stream.ToArray();
    }
    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static BackgroundLaunch NirSoft(string[] hashes, string[]? current = null, int? days = null)
        => new("tool", "Tool", "Tool.exe", Id: "tool", Url: "https://www.nirsoft.net/utils/tool.zip", Hashes: hashes, Current: current, RenewDays: days);
    private static BackgroundLaunch Microsoft(int? days = null)
        => new("tool", "Tool", "Tool.exe", Id: "tool", Url: "https://download.sysinternals.com/files/Tool.zip", Hashes: [], MicrosoftSigned: true, RenewDays: days);

    private async Task<string> StartAsync(BackgroundLaunch launch) => File.ReadAllText(await Tools().PrepareAsync(launch, () => { }, default));

    private readonly byte[] _old = Zip("alt"), _new = Zip("neu");

    private async Task LoadOldAsync(BackgroundLaunch launch)
    {
        _vendor.Body = _old;
        Assert.Equal("alt", await StartAsync(launch));
        _vendor.Body = _new;
    }

    [Theory]
    [InlineData(null, 29, "alt")]
    [InlineData(null, 30, "neu")]
    [InlineData(0, 0, "neu")]
    [InlineData(1, 1, "neu")]
    [InlineData(90, 60, "alt")]
    [InlineData(-1, 900, "alt")]
    public async Task Both_vendors_renew_after_the_chosen_time(int? days, int passed, string expected)
    {
        string[] both = [Sha(_old), Sha(_new)];
        foreach (var launch in new[] { NirSoft(both, days: days), Microsoft(days) })
        {
            await LoadOldAsync(launch);
            _clock.Now += TimeSpan.FromDays(passed);
            Assert.Equal(expected, await StartAsync(launch));
        }
    }

    [Fact]
    public async Task Newest_version_needs_no_download_and_counts_as_checked()
    {
        var launch = NirSoft([Sha(_old)], [Sha(_old)]);
        await LoadOldAsync(launch);
        _clock.Now += TimeSpan.FromDays(40);
        Assert.Equal("alt", await StartAsync(launch));
        Assert.Equal("current", (await Tools().RefreshAsync(launch, default))!.State);
        Assert.Equal(1, _vendor.Requests);
        Assert.Equal(_clock.Now.UtcDateTime, File.GetLastWriteTimeUtc(Path.Combine(_root, "nirsoft", "tool", "package.zip")));
    }

    [Fact]
    public async Task Vendor_without_news_answers_shortly()
    {
        _vendor.Tag = "\"abc\"";
        var launch = Microsoft();
        _vendor.Body = _old;
        Assert.Equal("alt", await StartAsync(launch));
        Assert.Equal("current", (await Tools().RefreshAsync(launch, default))!.State);
        (_vendor.Tag, _vendor.Body) = ("\"def\"", _new);
        Assert.Equal("updated", (await Tools().RefreshAsync(launch, default))!.State);
        Assert.Equal("neu", await StartAsync(launch));
    }

    [Fact]
    public async Task Same_package_is_not_an_update()
    {
        var launch = Microsoft();
        await LoadOldAsync(launch);
        _vendor.Body = _old;
        Assert.Equal("current", (await Tools().RefreshAsync(launch, default))!.State);
    }

    [Fact]
    public async Task Failure_keeps_the_old_version_and_waits_a_day()
    {
        var launch = NirSoft([Sha(_old), Sha(_new)]);
        await LoadOldAsync(launch);
        _clock.Now += TimeSpan.FromDays(31);
        _vendor.Down = true;
        Assert.Equal("alt", await StartAsync(launch));
        _vendor.Down = false;
        var requests = _vendor.Requests;
        Assert.Equal("alt", await StartAsync(launch));
        Assert.Equal(requests, _vendor.Requests);
        _clock.Now += TimeSpan.FromHours(25);
        Assert.Equal("neu", await StartAsync(launch));
    }

    [Fact]
    public async Task Button_does_not_wait_after_a_failure()
    {
        var launch = NirSoft([Sha(_old), Sha(_new)]);
        await LoadOldAsync(launch);
        _vendor.Down = true;
        var failed = await Tools().RefreshAsync(launch, default);
        Assert.Equal("failed", failed!.State);
        Assert.Contains("www.nirsoft.net", failed.Message);
        _vendor.Down = false;
        Assert.Equal("updated", (await Tools().RefreshAsync(launch, default))!.State);
    }

    [Fact]
    public async Task Unknown_checksum_never_replaces_or_starts()
    {
        var launch = NirSoft([Sha(_old)]);
        await LoadOldAsync(launch);
        Assert.Contains("Prüfsumme", (await Tools().RefreshAsync(launch, default))!.Message);
        Assert.Equal("alt", await StartAsync(launch));
        // Ohne eine bekannte Fassung gibt es nichts, worauf Bastion zurückfallen dürfte.
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(NirSoft([Sha([1])])));
    }

    [Fact]
    public async Task Older_checked_version_still_starts_when_the_server_remembers_it()
    {
        await LoadOldAsync(NirSoft([Sha(_old)], [Sha(_old)]));
        // Das Verzeichnis nennt nur noch die neue, der Server schickt die alte als „je gelesen“ mit.
        _clock.Now += TimeSpan.FromDays(31);
        _vendor.Down = true;
        Assert.Equal("alt", await StartAsync(NirSoft([Sha(_new), Sha(_old)], [Sha(_new)])));
    }

    [Fact]
    public async Task Broken_or_unsigned_package_keeps_the_old_version()
    {
        var launch = Microsoft();
        await LoadOldAsync(launch);
        _vendor.Body = [1, 2, 3, 4];
        Assert.Equal("failed", (await Tools().RefreshAsync(launch, default))!.State);
        _vendor.Body = Zip("neu", "Anderes.exe");
        Assert.Equal("failed", (await Tools().RefreshAsync(launch, default))!.State);
        (_vendor.Body, _signature) = (_new, "nicht von Microsoft");
        Assert.Contains("nicht von Microsoft", (await Tools().RefreshAsync(launch, default))!.Message);
        _signature = null;
        Assert.Equal("alt", await StartAsync(launch));
        Assert.False(File.Exists(Path.Combine(_root, "sysinternals", "tool", "package.zip.part")));
        Assert.False(Directory.Exists(Path.Combine(_root, "sysinternals", "tool", "new")));
    }

    [Fact]
    public async Task Running_tool_is_skipped()
    {
        var launch = NirSoft([Sha(_old), Sha(_new)], [Sha(_new)]);
        await LoadOldAsync(launch);
        _running = true;
        Assert.Equal("running", (await Tools().RefreshAsync(launch, default))!.State);
        _clock.Now += TimeSpan.FromDays(31);
        Assert.Equal("alt", await StartAsync(launch));
        _running = false;
        Assert.Equal("updated", (await Tools().RefreshAsync(launch, default))!.State);
    }

    [Fact]
    public async Task Cancelling_changes_nothing()
    {
        var launch = NirSoft([Sha(_old), Sha(_new)]);
        await LoadOldAsync(launch);
        using var cancel = new CancellationTokenSource();
        _vendor.CancelDuring = cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Tools().RefreshAsync(launch, cancel.Token));
        _vendor.CancelDuring = null;
        Assert.Equal("alt", await StartAsync(launch with { RenewDays = BackgroundLaunch.OnlyByHand }));
    }

    [Fact]
    public async Task Tools_that_are_not_loaded_stay_away()
    {
        Assert.Null(await Tools().RefreshAsync(NirSoft([Sha(_new)]), default));
        Assert.Equal(0, _vendor.Requests);
    }

    [Fact]
    public void Old_agents_still_read_the_launch()
    {
        // Der alte Vertrag kennt Current und RenewDays nicht und muss mit Hashes allein auskommen.
        var json = JsonSerializer.Serialize(NirSoft(["a", "b"], ["b"], 7), JsonSerializerOptions.Web);
        Assert.Equal(["a", "b"], JsonSerializer.Deserialize<OldLaunch>(json, JsonSerializerOptions.Web)!.Hashes!);
        // Und ein alter Server schickt sie nicht mit.
        var launch = JsonSerializer.Deserialize<BackgroundLaunch>("""{"kind":"tool","name":"Tool","target":"Tool.exe","hashes":["a"]}""", JsonSerializerOptions.Web)!;
        Assert.Null(launch.Current);
        Assert.Null(launch.RenewDays);
    }
    private sealed record OldLaunch(string Kind, string Name, string Target, string? Arguments = null, bool Console = false, string? Id = null, string? Url = null, IReadOnlyList<string>? Hashes = null);

    [Fact]
    public void Summary_counts_every_result()
    {
        BackgroundRefreshed[] results = [new("a", "A", "updated"), new("b", "B", "current"), new("c", "C", "running"), new("d", "D", "failed", "keine Verbindung")];
        Assert.Equal("1 aktualisiert, 1 schon aktuell, 1 läuft gerade (übersprungen), 1 fehlgeschlagen (D: keine Verbindung)", BackgroundHost.Summary(results));
        Assert.Equal("Keines der Tools ist geladen.", BackgroundHost.Summary([]));
    }

    [Theory]
    [InlineData(-1, "Nur über den Knopf")]
    [InlineData(0, "Bei jedem Start")]
    [InlineData(1, "Täglich")]
    [InlineData(45, "Alle 45 Tage")]
    public void Interval_reads_well(int days, string text)
    {
        Assert.True(ToolSettings.IsValid(days));
        Assert.Equal(text, ToolSettings.Text(days));
        Assert.False(ToolSettings.IsValid(-2));
        Assert.False(ToolSettings.IsValid(366));
    }
}
