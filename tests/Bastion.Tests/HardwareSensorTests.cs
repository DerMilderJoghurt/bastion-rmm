using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Sensors.Hardware;
using Bastion.Server.Checks;
using Bastion.Server.Data;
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
            foreach (var text in $"{c!["result"]!["message"]}\n{c["result"]!["detail"]}".Split('\n', '\t', '#')) if (text is not ("[Liste]" or "[Ende]")) Check(text);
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

    // ---------- Einzelheiten als Liste (ab 0.92.0) ----------

    [Fact]
    public void Die_Liste_kommt_mit_Status_und_Wert_je_Bauteil_an()
    {
        var hex = new string('A', 64);
        var text = $"[Liste]\nZertifikat: {hex}\n#Server\ninfo\tModell\tHPE\n#Laufwerke\nok\tBay 1\t960 GB\t\tSeriennummer S1\nwarn\tBay 2\t960 GB\tAusfall angekündigt\nquatsch\tBay 3\n#Leer\n[Ende]";
        var parts = CheckParts.Read(text)!;
        Assert.Equal((4, false), (parts.Total, parts.Cut));
        Assert.Equal(["Server", "Laufwerke"], parts.Groups.Select(g => g.Title));
        Assert.Equal([new("info", "Zertifikat", hex, null, null), new("info", "Modell", "HPE", null, null)], parts.Groups[0].Rows.OrderByDescending(r => r.Label));
        Assert.Equal([new("ok", "Bay 1", "960 GB", null, "Seriennummer S1"), new("warn", "Bay 2", "960 GB", "Ausfall angekündigt", null)], parts.Groups[1].Rows);
        Assert.Equal(hex, CardCertificate.Shown(text));

        // Ein älterer Agent kürzt. Die letzte Zeile ist dann nur halb da und zählt nicht.
        var cut = CheckParts.Read(text[..text.IndexOf("angekündigt", StringComparison.Ordinal)])!;
        Assert.Equal((3, true), (cut.Total, cut.Cut));
        Assert.Null(CheckParts.Read("Netzteile: PSU 1: 80 W"));
        Assert.Null(CheckParts.Read(null));
        // Was so aussieht, aber von der Karte kommt, zählt nicht als ihr Zertifikat.
        Assert.Null(CardCertificate.Shown($"[Liste]\n#Server\ninfo\tModell\tHPE\nZertifikat: {hex}\n[Ende]"));
        Assert.Equal(hex, CardCertificate.Shown($"Netzteile: PSU 1\nZertifikat: {hex}"));
    }

    [Fact]
    public void Nur_wer_die_Grenzwerte_nennt_bekommt_sie_mit()
    {
        var check = new CheckEntity { Sensor = "hardware", Settings = new() { ["address"] = "ilo.example" }, Limits = new() { ["lifeError"] = 5, ["inletWarning"] = 32.5 } };
        Assert.Equal(["address"], CheckService.Describe(check, Manifest with { UsesLimits = false }).Settings.Keys);
        var sent = CheckService.Describe(check, Manifest);
        Assert.Equal(("5", "32.5", 2), (sent.Settings["limit.lifeError"], sent.Settings["limit.inletWarning"], sent.Limits.Count));
        Assert.Equal(["address"], check.Settings.Keys);
    }

    // ---------- Zertifikat der Karte (ab 0.92.0) ----------

    /// <summary>Karte, die nur mitzählt, ob nach dem Aufbau der Verbindung noch etwas kommt.</summary>
    private sealed class FakeCard : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate;
        private int _requests;
        public int Port { get; }
        public int Requests => Volatile.Read(ref _requests);
        public string Fingerprint { get; }

        public FakeCard()
        {
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=ilo.example", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            using var own = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            _certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(own.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null);
            Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_certificate.RawData));
            _listener.Start();
            Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () => { try { while (true) _ = AnswerAsync(await _listener.AcceptTcpClientAsync()); } catch (Exception ex) when (ex is ObjectDisposedException or System.Net.Sockets.SocketException) { } });
        }

        private async Task AnswerAsync(System.Net.Sockets.TcpClient client)
        {
            using (client)
                try
                {
                    await using var secure = new System.Net.Security.SslStream(client.GetStream());
                    await secure.AuthenticateAsServerAsync(_certificate);
                    if (await secure.ReadAsync(new byte[4096]) == 0) return;
                    Interlocked.Increment(ref _requests);
                    await secure.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                }
                catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { }
        }

        public void Dispose() { _listener.Stop(); _certificate.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Bei_einem_anderen_Zertifikat_geht_nichts_an_die_Karte(bool redfish)
    {
        using var card = new FakeCard();
        async Task<Exception?> AskAsync(string certificate)
        {
            using var http = new CardHttp(System.Net.IPAddress.Loopback, card.Port, certificate);
            return await Record.ExceptionAsync(async () => { if (redfish) await new RedfishClient(http, card.Port, "bastion", "geheim").ReadAsync(default); else await new RibclReader(http, "bastion", "geheim").ReadAsync(default); });
        }
        var error = Assert.IsType<CardException>(await AskAsync(new string('A', 64)));
        Assert.Equal((0, card.Fingerprint, false), (card.Requests, error.Certificate, error.Other));
        var reading = HardwareSensor.Failed(error);
        Assert.Equal((SensorStatus.Warning, "Die Karte zeigt ein anderes Zertifikat als bisher. Bastion meldet sich erst wieder an, wenn es im Check bestätigt ist."), (reading.Status, reading.Message));
        Assert.Equal(card.Fingerprint, CardCertificate.Shown(reading.Detail));
        // Beim ersten Mal und mit dem bekannten geht es weiter, auch wenn der Fingerabdruck mit Doppelpunkten eingetragen ist.
        foreach (var known in new[] { "", card.Fingerprint, string.Join(':', card.Fingerprint.ToLowerInvariant().Chunk(2).Select(c => new string(c))) })
            Assert.Null((await AskAsync(known) as CardException)?.Certificate);
        Assert.True(card.Requests >= 3);
    }

    private static readonly string One = new('1', 64), Two = new('2', 64);
    private static readonly DateTimeOffset T = new(2026, 12, 26, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Das_erste_Zertifikat_merkt_sich_Bastion_ein_anderes_wartet_auf_die_Bestaetigung()
    {
        var first = CardCertificate.After(null, "ilo.example:443", One, null, T);
        Assert.Equal(new CardCertificate("ilo.example:443", One, T), first);
        Assert.Equal(first, CardCertificate.After(first, first.At, One, null, T.AddHours(1)));
        var other = CardCertificate.After(first, first.At, Two, null, T.AddHours(2));
        Assert.Equal(first with { Offered = Two, OfferedUtc = T.AddHours(2) }, other);
        // Seit wann, bleibt stehen, und das alte zählt weiter.
        Assert.Equal(other, CardCertificate.After(other, first.At, Two, null, T.AddHours(3)));
        Assert.Equal(first, CardCertificate.After(other, first.At, One, null, T.AddHours(4)));
        // Eine andere Karte fängt von vorn an.
        Assert.Equal(new CardCertificate("ilo2.example:443", Two, T.AddHours(5)), CardCertificate.After(other, "ilo2.example:443", Two, null, T.AddHours(5)));
        Assert.Equal(other, CardCertificate.Read(other.Write()));
        Assert.Null(CardCertificate.Read("{}"));
        Assert.Null(CardCertificate.Read("[1"));
    }

    [Fact]
    public void Im_Check_eingetragen_geht_vor()
    {
        var first = CardCertificate.After(null, "ilo.example:443", One, null, T);
        Assert.Equal((Two, null), (CardCertificate.After(first, first.At, Two, Two, T) is var same ? same.Known : null, same.Offered));
        Assert.Equal((Two, One), (CardCertificate.After(null, first.At, One, Two, T) is var wrong ? wrong.Known : null, wrong.Offered));
        // Unlesbar eingetragen: Dann passt keins, und gemerkt wird auch nichts.
        Assert.Equal((null, One), (CardCertificate.After(null, first.At, One, "AB", T) is var broken ? broken.Known : null, broken.Offered));
    }

    [Fact]
    public void Der_Agent_bekommt_das_gemerkte_Zertifikat_nur_fuer_dieselbe_Karte()
    {
        static Dictionary<string, string> Card(string address, string port = "") => With(("address", address), ("port", port));
        Assert.Equal("ilo.example:443", CardCertificate.Place(Manifest, Card(" ILO.example"), "localhost"));
        Assert.Equal("192.0.2.9:443", CardCertificate.Place(Manifest, Card("", "0"), "192.0.2.9"));
        Assert.Equal("ilo.example:8443", CardCertificate.Place(Manifest, Card("ilo.example", "8443"), "localhost"));
        Assert.True(CardCertificate.Uses(Manifest));
        Assert.False(CardCertificate.Uses(Manifest with { Fields = [.. Manifest.Fields.Where(f => f.Key != CardCertificate.Field)] }));
        Assert.Null(CardCertificate.Shown(null));
        Assert.Null(CardCertificate.Shown($"Zertifikat: {One}\nund mehr"));
        Assert.Equal(One, CardCertificate.Shown($"HPE\nZertifikat: {One}"));
    }
}
