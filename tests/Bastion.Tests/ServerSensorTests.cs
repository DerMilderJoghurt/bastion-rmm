using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using Bastion.Sensors;
using Bastion.Server.Data;
using Bastion.Server.Sensors;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Sensoren, die der Server aus einem Paket lädt (ab 0.110.0).</summary>
public class ServerSensorTests
{
    private static readonly byte[] Dll = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Bastion.Sensors.WatchGuard.dll"));
    private static readonly string Json = File.ReadAllText(Path.Combine(Root(), "src", "Bastion.Sensors.WatchGuard", "sensor.json"));
    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BastionRmm.slnx"))) folder = folder.Parent;
        return folder.FullName;
    }
    private static readonly string Shipped = SensorPackage.Open(SensorPackage.Pack(Encoding.UTF8.GetBytes(Json), Dll)).Manifest.Version;

    private static SensorVersion Version(string version, byte[]? dll = null, bool stored = true, bool released = true, string needs = "0.110.0") => new(
        SensorPackage.Open(SensorPackage.Pack(Encoding.UTF8.GetBytes(Json.Replace($"\"version\": \"{Shipped}\"", $"\"version\": \"{version}\"").Replace("\"minServer\": \"0.110.0\"", $"\"minServer\": \"{needs}\"")), dll ?? Dll)),
        stored ? new SensorPackageEntity { Id = Guid.NewGuid(), Sensor = "watchguard", Version = version, Data = [], ReleasedUtc = released ? DateTimeOffset.UtcNow : null } : null);

    [Fact]
    public void Runs_the_highest_released_version_and_changes_without_a_restart()
    {
        IReadOnlyList<SensorVersion> all = [Version("1.1.0", stored: false)];
        var sensors = new ServerSensors(() => all, NullLogger.Instance);
        Assert.True(sensors.Has("watchguard"));
        Assert.Equal(["watchguard"], sensors.Ids);
        var (first, manifest) = sensors.For("watchguard");
        Assert.Equal(("1.1.0", "watchguard"), (manifest.Version, manifest.Id));
        Assert.Same(first, sensors.For("watchguard").Sensor);
        // Eine geladene Fassung hat ihre eigene Kopie, deshalb läuft die alte nicht heimlich weiter.
        Assert.NotEqual(typeof(Bastion.Sensors.WatchGuard.WatchGuardSensor), first.GetType());

        all = [Version("1.3.0", needs: "99.0.0"), Version("1.2.0", released: false), .. all];
        Assert.Equal("1.1.0", sensors.For("watchguard").Manifest.Version);
        all = [Version("1.2.0"), all[^1]];
        var (second, next) = sensors.For("watchguard");
        Assert.Equal("1.2.0", next.Version);
        Assert.NotEqual(first.GetType(), second.GetType());
        // Zurückgezogen gilt wieder die davor.
        all = [all[^1]];
        Assert.Equal("1.1.0", sensors.For("watchguard").Manifest.Version);
    }

    [Fact]
    public void Runs_no_matter_which_number_the_shared_part_had()
    {
        // Im Release trägt Bastion.Shared die Nummer des Servers, im Paket eine andere.
        var dll = (byte[])Dll.Clone();
        using (var pe = new PEReader(new MemoryStream(Dll)))
        {
            var reader = pe.GetMetadataReader();
            var (at, row) = (pe.PEHeaders.MetadataStartOffset + reader.GetTableMetadataOffset(TableIndex.AssemblyRef), reader.GetTableRowSize(TableIndex.AssemblyRef));
            var shared = reader.AssemblyReferences.Single(r => reader.GetString(reader.GetAssemblyReference(r).Name) == "Bastion.Shared");
            BitConverter.GetBytes((ushort)99).CopyTo(dll, at + (MetadataTokens.GetRowNumber(shared) - 1) * row);
        }
        IReadOnlyList<SensorVersion> all = [Version("1.1.0", dll, stored: false)];
        Assert.Equal("1.1.0", new ServerSensors(() => all, NullLogger.Instance).For("watchguard").Manifest.Version);
    }

    [Fact]
    public void A_broken_version_does_not_stop_the_check()
    {
        IReadOnlyList<SensorVersion> all = [Version("1.2.0", [1, 2, 3]), Version("1.1.0", stored: false)];
        var sensors = new ServerSensors(() => all, NullLogger.Instance);
        Assert.Equal("1.1.0", sensors.For("watchguard").Manifest.Version);
        all = [Version("1.2.0", [1, 2, 3])];
        Assert.Contains("lässt sich nicht laden", Assert.Throws<SensorException>(() => sensors.For("watchguard")).Message);
    }

    [Fact]
    public void Without_its_own_code_the_server_uses_what_it_has()
    {
        IReadOnlyList<SensorVersion> all = [Version("1.1.0", [], stored: false)];
        var sensors = new ServerSensors(() => all, NullLogger.Instance);
        Assert.False(sensors.Has("watchguard"));
        Assert.Empty(sensors.Ids);
        Assert.Throws<SensorException>(() => sensors.For("ping"));
    }

    [Fact]
    public async Task A_loaded_version_evaluates_and_remembers()
    {
        IReadOnlyList<SensorVersion> all = [Version("1.1.0", stored: false)];
        var (sensor, manifest) = new ServerSensors(() => all, NullLogger.Instance).For("watchguard");
        var values = new Bastion.Server.Snmp.SnmpReading([new("1.3.6.1.4.1.3097.6.3.80.0", "gauge", "12")], new([]));
        var result = await sensor.EvaluateAsync(new() { Values = values, Settings = new(new Dictionary<string, string>()), Manifest = manifest, Limits = new Dictionary<string, double>(), ReadUtc = DateTimeOffset.UtcNow, NowUtc = DateTimeOffset.UtcNow, Zone = TimeZoneInfo.Utc, Maintained = _ => Task.FromResult(false) }, default);
        Assert.Equal("12 Verbindungen", result.Reading.Message);
        Assert.Contains("Peers", result.Memory);
    }

    [Theory]
    [InlineData("bastion-server-sensor-watchguard-1.2.0.bastion-sensor", 1)]
    [InlineData("bastion-sensor-ping-9.0.0.bastion-sensor", 1)]
    [InlineData("bastion-sensor-program-linux-x64-0123456789abcdef.gz", 0)]
    public void Finds_both_kinds_on_github(string file, int found)
        => Assert.Equal(found, SensorSource.Newest([new(file, new("https://example.test/" + file))], []).Count);
}
