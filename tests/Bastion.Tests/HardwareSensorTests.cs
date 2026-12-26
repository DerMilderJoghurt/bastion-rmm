using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Sensors.Hardware;
using Bastion.Server.Checks;
using Bastion.Server.Languages;

namespace Bastion.Tests;

/// <summary>Sensor „Serverhardware“ an nachgestellten Karten. Das Gegenstück in Go liest dieselben Dateien, siehe tests/hardware/README.md.</summary>
public sealed partial class HardwareSensorTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 9, 40, 0, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Nice = new() { WriteIndented = true, IndentSize = 1, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "hardware");
    private static string Read(string file) => File.ReadAllText(Path.Combine(Root(), file)).ReplaceLineEndings("\n");

    private static SnmpReader Snmp(string file)
    {
        var rows = Read(file).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ', 3)).Select(p => (Id: p[0], Value: p[2])).ToList();
        return new((column, _) => Task.FromResult(rows.Where(r => r.Id.StartsWith(column + ".", StringComparison.Ordinal)).Select(r => (r.Id[(column.Length + 1)..], r.Value)).ToList()));
    }

    private sealed class Replay(string file) : IIpmi
    {
        private readonly Dictionary<string, string> _known = Read(file).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(" = ")).ToDictionary(p => p[0], p => p[1]);
        public Task<(byte Code, byte[] Data)> CommandAsync(byte function, byte command, byte[] data, CancellationToken ct, byte lun = 0)
        {
            var answer = _known.GetValueOrDefault($"{function:x2} {command:x2} {(data.Length == 0 ? "-" : Convert.ToHexStringLower(data))}", "c1 -").Split(' ');
            return Task.FromResult((Convert.ToByte(answer[0], 16), answer[1] == "-" ? [] : Convert.FromHexString(answer[1])));
        }
    }

    private static async Task<Machine> MachineAsync(string source)
    {
        if (source.StartsWith("snmp", StringComparison.Ordinal)) return await Snmp(source).ReadAsync(default);
        if (source.StartsWith("ipmi", StringComparison.Ordinal)) return await IpmiReader.ReadAsync(new Replay(source), default);
        if (source.StartsWith("ribcl", StringComparison.Ordinal))
        {
            var parts = Read(source).Split("=====\n");
            var m = RibclReader.About(RibclReader.Documents(parts[0]))!;
            RibclReader.Fill(m, RibclReader.Documents(parts[1]));
            return m;
        }
        var pages = JsonDocument.Parse(Read(source)).RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        Task<(int, JsonElement?)> Get(string path, CancellationToken ct) => Task.FromResult(pages.TryGetValue(path.Split('?')[0].TrimEnd('/'), out var page) ? (200, page) : (404, (JsonElement?)null));
        var machine = await new RedfishReader(Get).ReadAsync(pages["/redfish/v1"], default);
        machine.Way = "Redfish";
        return machine;
    }

    [Fact]
    public async Task Meldet_was_die_Karten_sagen()
    {
        var cases = JsonNode.Parse(Read("expected.json"))!.AsArray();
        var write = Environment.GetEnvironmentVariable("BASTION_WRITE_EXPECTED") == "1";
        foreach (var c in cases.OfType<JsonObject>())
        {
            var machine = await MachineAsync((string)c["source"]!);
            var r = Judge.Read(machine, new SensorInput(c["settings"].Deserialize<Dictionary<string, string>>()!), Now, TimeZoneInfo.Utc);
            var result = new JsonObject { ["status"] = r.Status.ToString(), ["message"] = r.Message, ["values"] = new JsonObject(r.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => KeyValuePair.Create(v.Key, (JsonNode?)v.Value))), ["detail"] = r.Detail };
            if (write) c["result"] = result;
            else Assert.Equal((string)c["name"]! + "\n" + c["result"]!.ToJsonString(Nice), (string)c["name"]! + "\n" + result.ToJsonString(Nice));
        }
        if (write) File.WriteAllText(Path.Combine(Root(), "expected.json"), cases.ToJsonString(Nice) + "\n");
    }

    private static readonly SensorManifest Manifest = SensorPackage.Open(SensorPackage.Pack(File.ReadAllBytes(Path.Combine(Root(), "..", "..", "src", "Bastion.Sensors.Hardware", "sensor.json")), [1])).Manifest;
    private static readonly Language English = new("en", "English", "en-GB", Manifest.Texts!["en"]);

    [GeneratedRegex(@"[äöüßÄÖÜ]|\b(Netzteil|Laufwerk|Speicher|Arbeitsspeicher|Prozessor|Spannung|Temperatur|Zuluft|Protokoll|Weitere|Seriennummer|ausgefallen|kein|nicht|steht|verloren|wird|dreht|zu|der|die|das|in Ordnung|Akkus?|Verbund|Karte)\b")]
    private static partial Regex German();

    [Fact]
    public void Auf_Englisch_bleibt_nichts_deutsch()
    {
        List<string> left = [];
        foreach (var c in JsonNode.Parse(Read("expected.json"))!.AsArray())
            foreach (var text in $"{c!["result"]!["message"]}\n{c["result"]!["detail"]}".Split('\n')) Check(text);
        foreach (var type in new byte[] { 1, 2, 4, 7, 8, 0x0C, 0x0D, 0x29 })
            for (var bit = 0; bit < 15; bit++)
            {
                foreach (var kind in new byte[] { 0x6F, 4, 7, 0x0B }) if (States.Of(type, kind, bit) is { } state) Check($"Lüfter FAN1: {state.Text}");
                if (States.Threshold(type, bit) is { } over) Check($"Protokoll: FAN1: {over.Text}");
            }
        void Check(string text) { if (English.Say(text) is var said && German().IsMatch(said)) left.Add($"{text} -> {said}"); }
        Assert.True(left.Count == 0, string.Join('\n', left.Distinct()));
    }

    // ---- Beschreibung und Kennwörter ----

    private static CheckSecrets Secrets { get; } = new(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
    private static Dictionary<string, string> With(params (string, string)[] settings) => settings.ToDictionary(s => s.Item1, s => s.Item2);

    [Fact]
    public void Kennwoerter_liest_nur_wer_misst()
    {
        var (hidden, problem) = Secrets.Seal(Manifest, With(("address", "ilo.example.com"), ("user", "monitor"), ("password", " geheim "), ("community", "")));
        Assert.Null(problem);
        Assert.Equal(["password"], hidden.Keys);
        Assert.DoesNotContain("geheim", hidden["password"]);
        var stored = With(("address", "ILO.example.com"), ("user", "monitor"), ("password", hidden["password"]));
        // Unverändert gespeichert bleibt es dasselbe, Groß- und Kleinschreibung der Adresse zählt nicht.
        Assert.Equal(hidden, Secrets.Seal(Manifest, stored).Secrets);
        Assert.Equal(" geheim ", Secrets.Reveal(Manifest, stored)["password"]);
        Assert.Equal("monitor", Secrets.Reveal(Manifest, stored)["user"]);
        Assert.Equal(["address", "user"], CheckSecrets.Strip(Manifest, stored)!.Keys);
        Assert.DoesNotContain(CheckSecrets.Open(Manifest).Fields, f => f.Secret);
    }

    [Fact]
    public void Ein_Kennwort_gilt_nur_fuer_seine_Adresse_und_sein_Feld()
    {
        var token = Secrets.Seal(Manifest, With(("address", "ilo.example.com"), ("password", "geheim"))).Secrets["password"];
        Assert.Equal("Die Adresse hat sich geändert. Bitte „Kennwort“ neu eingeben.", Secrets.Seal(Manifest, With(("address", "boese.example.com"), ("password", token))).Problem);
        Assert.Contains("nicht mehr lesbar", Secrets.Seal(Manifest, With(("address", "ilo.example.com"), ("community", token))).Problem);
        Assert.Contains("nicht mehr lesbar", Secrets.Seal(Manifest, With(("address", "ilo.example.com"), ("password", "enc:Unsinn"))).Problem);
        Assert.Equal("", Secrets.Reveal(Manifest, With(("address", "ilo.example.com"), ("password", "enc:Unsinn")))["password"]);
        Assert.Equal("„Kennwort“ ist ungültig.", Secrets.Seal(Manifest, With(("password", "a\0b"))).Problem);
        Assert.Equal("„Kennwort“ ist ungültig.", Secrets.Seal(Manifest, With(("password", new string('x', CheckSecrets.MaxLength + 1)))).Problem);
    }

    [Fact]
    public void Der_Verlauf_eines_Checks_nennt_kein_Kennwort()
    {
        var changes = CheckSecrets.Changes(Manifest.Fields.First(f => f.Key == "password"), "enc:alt", "enc:neu");
        Assert.Equal(("Kennwort", "••••", "neu gesetzt"), changes);
    }

    [Theory]
    [InlineData("\"secret\": true", "\"secret\": true, \"default\": \"x\"")] // ein Kennwort hat keine Vorgabe
    [InlineData("\"type\": \"text\", \"secret\"", "\"type\": \"number\", \"secret\"")]
    [InlineData("{ \"way\": [", "{ \"port\": [")] // Port ist kein Auswahlfeld
    public void Ungueltige_Beschreibungen_fallen_auf(string from, string to)
    {
        var json = File.ReadAllText(Path.Combine(Root(), "..", "..", "src", "Bastion.Sensors.Hardware", "sensor.json")).ReplaceLineEndings("\n");
        var at = json.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at > 0);
        Assert.Throws<SensorException>(() => SensorPackage.Open(SensorPackage.Pack(System.Text.Encoding.UTF8.GetBytes(json[..at] + to + json[(at + from.Length)..]), [1])));
    }

    // ---- Einzelne Regeln ----

    [Theory]
    [InlineData("Non-critical", 1)]
    [InlineData("Critical", 2)]
    [InlineData("Normal", 0)]
    [InlineData("Not present", null)]
    [InlineData("OK", 0)]
    [InlineData(null, null)]
    public void Zustand_in_Worten(string? word, int? level) => Assert.Equal((Level?)level, Text.Word(word));

    [Theory]
    [InlineData(0x00, 1, -128, 0, 0, 152, 24)] // Versatz
    [InlineData(0x80, 1, 0, 0, 0, 0xF6, -10)] // Zweierkomplement
    [InlineData(0x40, 1, 0, 0, 0, 0xF5, -10)] // Einerkomplement
    [InlineData(0x00, 63, 0, 0, -3, 191, 12.033)]
    public void Fuehler_rechnen_um(int units, int m, int b, int expB, int expR, int raw, double value)
        => Assert.Equal(value, new Probe(1, 0, 1, 1, "", (byte)units, M: m, B: b, ExpB: expB, ExpR: expR).Convert((byte)raw)!.Value, 6);

    [Fact]
    public void Die_Anmeldung_geht_nur_an_die_Karte_selbst()
    {
        Assert.Equal("/redfish/v1/Systems/1", RedfishClient.Local(new("https://boese.example.com/redfish/v1/Systems/1")));
        Assert.Null(RedfishClient.Local(new("https://boese.example.com/x")));
        Assert.Null(RedfishClient.Local(new("//boese.example.com/redfish/v1", UriKind.RelativeOrAbsolute)));
        Assert.Null(RedfishClient.Local(new("/redfish/../etc", UriKind.RelativeOrAbsolute)));
    }

    [Theory]
    [InlineData("127.0.0.1", "monitor", "", "Bitte die Adresse der Fernwartungskarte eintragen.")]
    [InlineData("localhost", "monitor", "", "Bitte die Adresse der Fernwartungskarte eintragen.")]
    [InlineData("192.0.2.10", "", "", "Bitte den Benutzer der Fernwartungskarte eintragen.")]
    [InlineData("192.0.2.10", "", "snmp", "Bitte die SNMP-Community der Fernwartungskarte eintragen.")]
    public async Task Fehlende_Angaben_sagt_der_Check(string address, string user, string way, string message)
    {
        var r = await new HardwareSensor().MeasureAsync(new(With(("address", address), ("user", user), ("way", way))), default);
        Assert.Equal((SensorStatus.Unknown, message), (r.Status, r.Message));
    }
}
