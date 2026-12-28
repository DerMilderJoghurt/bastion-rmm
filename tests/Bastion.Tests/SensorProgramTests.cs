using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server;
using Bastion.Server.Sensors;
using Bastion.Server.Tls;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Programme, mit denen Agents ohne .NET einen Sensor einzeln nachladen (0.88.0).</summary>
public sealed class SensorProgramTests : IDisposable
{
    private static readonly string Repo = FindRepo();
    private static readonly byte[] Json = File.ReadAllBytes(Path.Combine(Repo, "src", "Bastion.Sensors.Ping", "sensor.json"));
    private static readonly byte[] Data = Encoding.UTF8.GetBytes("gepacktes Programm");
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Data));
    private static readonly SensorProgramDto Program = new(Hash, Data.Length, new string('a', 64), 8_000_000);

    private readonly string _folder = Directory.CreateTempSubdirectory("bastion-programs").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string FindRepo()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "Bastion.Sensors.Ping"))) root = Path.GetDirectoryName(root)!;
        return root;
    }

    private static SensorPackage Open(object programs) => SensorPackage.Open(SensorPackage.Pack(Json, [1], JsonSerializer.SerializeToUtf8Bytes(programs, JsonSerializerOptions.Web)));

    [Fact]
    public void Das_Paket_nennt_seine_Programme()
    {
        Assert.Empty(SensorPackage.Open(SensorPackage.Pack(Json, [1])).Programs);
        Assert.Equal(Program, Open(new Dictionary<string, SensorProgramDto> { ["linux-arm64"] = Program }).Programs["linux-arm64"]);
        foreach (var (platform, program) in new (string, SensorProgramDto?)[] { ("../linux", Program), ("linux", Program), ("linux-arm64", null), ("linux-arm64", Program with { File = "../../x" }), ("linux-arm64", Program with { Sha256 = "" }),
                     ("linux-arm64", Program with { Bytes = 0 }), ("linux-arm64", Program with { Size = SensorPackage.MaxProgram + 1 }) })
            Assert.Contains("nicht lesbar", Assert.Throws<SensorException>(() => Open(new Dictionary<string, SensorProgramDto?> { [platform] = program })).Message);
    }

    /// <summary>Genau diese Bytes bildet auch der Agent, siehe verifyPrograms in unix/checks/sensors.go.</summary>
    [Fact]
    public void Unterschrieben_wird_jedes_System_in_fester_Reihenfolge()
        => Assert.Equal("bastion-agent-sensor-programs:v1\nhardware\n1.1.0\nlinux-386 ab 1 cd 2\nlinux-amd64 ef 3 01 4", Encoding.UTF8.GetString(UpdateSignature.SensorProgramsPayload("hardware", "1.1.0",
            new Dictionary<string, SensorProgramDto> { ["linux-amd64"] = new("EF", 3, "01", 4), ["linux-386"] = new("ab", 1, "CD", 2) })));

    private sealed class GitHub : HttpMessageHandler, IHttpClientFactory
    {
        public readonly List<string> Asked = [];
        public byte[] File = Data;
        public bool Down, Empty;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Asked) Asked.Add(request.RequestUri!.AbsolutePath);
            if (Down) throw new HttpRequestException("keine Verbindung");
            var name = SensorPrograms.NameOf("linux-arm64", Program);
            HttpContent content = !request.RequestUri!.AbsolutePath.Contains("/releases/") ? new ByteArrayContent(File)
                : new StringContent(JsonSerializer.Serialize(new { tag_name = "sensors", assets = Empty ? [] : new[] { new { name, browser_download_url = "https://github.example/" + name } } }));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private SensorPrograms Store(GitHub github, TimeProvider? time = null)
        => new(github, new AgentSource(null!, null!, null!, null!, null!, null!), Options.Create(new BastionOptions()), Options.Create(new TlsOptions { DataDirectory = _folder }), time ?? TimeProvider.System, NullLogger<SensorPrograms>.Instance);

    [Fact]
    public async Task Bastion_holt_ein_Programm_nur_einmal()
    {
        var github = new GitHub();
        var store = Store(github);
        var paths = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => store.FileAsync("linux-arm64", Program, default)));
        Assert.Equal(Data, await File.ReadAllBytesAsync(Assert.Single(paths.Distinct())));
        Assert.Equal(2, github.Asked.Count);
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "sensor-programs")));
        // Auch nach einem Neustart und ohne Verbindung.
        Assert.Equal(paths[0], await Store(new GitHub { Down = true }).FileAsync("linux-arm64", Program, default));
    }

    [Fact]
    public async Task Ohne_gepruefte_Datei_gibt_es_nur_den_Grund()
    {
        async Task<string> Problem(GitHub github) => (await Assert.ThrowsAsync<SensorException>(() => Store(github).FileAsync("linux-arm64", Program, default))).Message;
        Assert.Contains("beschädigt", await Problem(new() { File = [.. Data.Reverse()] }));
        Assert.Contains("beschädigt", await Problem(new() { File = [.. Data, 1] }));
        Assert.Contains("erreicht GitHub", await Problem(new() { Down = true }));
        Assert.Contains("Paketquelle", await Problem(new() { Empty = true }));
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "sensor-programs")));
    }

    [Fact]
    public async Task Fehlt_es_noch_fragt_Bastion_bald_wieder_aber_nicht_staendig()
    {
        var (github, time) = (new GitHub { Empty = true }, new Clock());
        var store = Store(github, time);
        for (var i = 0; i < 3; i++) await Assert.ThrowsAsync<SensorException>(() => store.FileAsync("linux-arm64", Program, default));
        Assert.Single(github.Asked);
        (github.Empty, time.Now) = (false, time.Now.AddMinutes(2));
        Assert.True(File.Exists(await store.FileAsync("linux-arm64", Program, default)));
    }

    [Fact]
    public async Task Lange_Unbenutztes_verschwindet()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "sensor-programs")).FullName;
        foreach (var (name, days) in new[] { ("alt.gz", 61), ("jung.gz", 59), (".laden-1", 1) })
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name), "x");
            File.SetLastWriteTimeUtc(Path.Combine(folder, name), DateTime.UtcNow.AddDays(-days));
        }
        await Store(new GitHub()).FileAsync("linux-arm64", Program, default);
        Assert.Equal([Hash + ".gz", "jung.gz"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>Ein Sensor ohne Gegenstück im Agent ohne .NET ließe sich dort weder eingebaut noch nachgeladen messen.</summary>
    [Fact]
    public void Jeden_Sensor_gibt_es_auch_ohne_DotNet()
    {
        var go = File.ReadAllText(Path.Combine(Repo, "src", "Bastion.Agent.Go", "unix", "checks", "sensors.go"));
        foreach (var file in Directory.GetDirectories(Path.Combine(Repo, "src"), "Bastion.Sensors.*").SelectMany(d => Directory.GetFiles(d, "sensor.json").Concat(Directory.Exists(Path.Combine(d, "sensors")) ? Directory.GetFiles(Path.Combine(d, "sensors"), "*.json") : [])))
        {
            var m = JsonSerializer.Deserialize<SensorManifest>(File.ReadAllBytes(file), JsonSerializerOptions.Web)!;
            // Diese führt der Server aus, kein Gerät.
            if (m.Server) continue;
            Assert.Contains($"\"{m.Id}\": \"{m.Version}\"", go, StringComparison.Ordinal);
        }
    }
}
