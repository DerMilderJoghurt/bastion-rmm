using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Agent.Services;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages;
using Bastion.Server.OwnPackages.Storage;
using Bastion.Server.Packages;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Eigene Pakete (ab 0.101.0): Platzhalter, Erkennen am Gerät, Entscheiden und Speicherorte.</summary>
public class OwnPackageTests
{
    private static readonly Bastion.Server.Packages.PackageSource Own = new("own", "Eigene Pakete", "windows", ["own"]);
    private static readonly Guid Here = Guid.NewGuid(), Other = Guid.NewGuid();
    private static readonly Dictionary<Guid, OwnKnown> Nothing = [];

    // ---- Platzhalter ----

    private static DeviceFieldValue Field(string tech, string? value, string type = "text") => new(new CustomFieldEntity { TechName = tech, Name = "Feld " + tech, Type = type }, value, value is null ? null : "site", "Dortmund");
    private static Dictionary<string, DeviceFieldValue> Values(params DeviceFieldValue[] fields) => fields.ToDictionary(f => f.Field.TechName, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Platzhalter_werden_ausgefuellt_und_Geheimes_bleibt_verdeckt()
    {
        var filled = OwnPlaceholders.Fill("/S /LOADINF=\"{{Paketordner}}\\a.inf\" /SERVER={{ Server }} /KEY=\"{{lizenz}}\"", Values(Field("server", "wawi.example"), Field("lizenz", "demo wert", "password")));
        Assert.Equal("/S /LOADINF=\"{{Paketordner}}\\a.inf\" /SERVER=wawi.example /KEY=\"demo wert\"", filled.Text);
        Assert.Equal(["demo wert"], filled.Secrets);
        Assert.DoesNotContain(filled.Parts, p => p.Text.Contains("demo wert"));
        Assert.Contains(filled.Parts, p => p is { Kind: "value", Text: "wawi.example" });
        Assert.Equal(["Server", "lizenz"], OwnPlaceholders.Names("{{Paketordner}} {{Server}} {{server}}", "{{lizenz}}"));
        Assert.True(OwnPlaceholders.UsesFolder("\"{{ paketordner }}\\x\""));
    }

    [Fact]
    public void Fehlt_ein_Wert_startet_nichts()
    {
        var filled = OwnPlaceholders.Fill("/A={{leer}} /B={{gibtsnicht}} /C={{leer}}", Values(Field("leer", null)));
        Assert.Null(filled.Text);
        Assert.Equal(["Feld leer", "{{gibtsnicht}}"], filled.Missing);
    }

    /// <summary>Ein Wert aus einem Feld darf keine weiteren Schalter einschleusen.</summary>
    [Theory]
    [InlineData("/K=\"{{f}}\"", "a\" /EVIL", false)]
    [InlineData("/K=\"{{f}}\"", "a\nb", false)]
    [InlineData("/K={{f}}", "a /EVIL", false)]
    [InlineData("/K=\"{{f}}\"", "a /harmlos", true)]
    [InlineData("/K={{f}}", "a&b|c", true)]
    public void Ein_Wert_bricht_nicht_aus_seinem_Parameter_aus(string line, string value, bool ok) => Assert.Equal(ok, OwnPlaceholders.Fill(line, Values(Field("f", value))).Text is not null);

    [Fact]
    public void Ein_Ordner_mit_Backslash_am_Ende_hebt_das_Anfuehrungszeichen_nicht_auf()
        => Assert.Equal("/DIR=\"C:\\Daten\\\\\" /S", OwnPlaceholders.Fill("/DIR=\"{{f}}\" /S", Values(Field("f", "C:\\Daten\\"))).Text);

    [Fact]
    public void Unfertige_Zeilen_lehnt_Bastion_ab()
    {
        Assert.Null(OwnPlaceholders.Problem("/S & | < > %TEMP% {{a}}"));
        Assert.Contains("unvollständig", OwnPlaceholders.Problem("/K={{a}"));
        Assert.Contains("Anführungszeichen", OwnPlaceholders.Problem("/K=\"a"));
        Assert.Contains("einer Zeile", OwnPlaceholders.Problem("/S\n/T"));
        Assert.Contains("4000", OwnPlaceholders.Problem(new('x', 4001)));
    }

    // ---- Regeln ----

    [Theory]
    [InlineData("C:\\Ordner\\setup.exe", "setup.exe")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("nul.exe", null)]
    [InlineData("a:b.exe", null)]
    [InlineData("name.", null)]
    [InlineData("", null)]
    public void Dateinamen(string name, string? clean) => Assert.Equal(clean, OwnPackageRules.FileName(name));

    [Fact]
    public void Kennung_und_Codes()
    {
        Assert.Equal("groesse-uebung-3", OwnPackageRules.Slug("Größe & Übung (3)"));
        Assert.Equal("paket", OwnPackageRules.Slug("程序"));
        Assert.True(PackageRules.ValidId(OwnBook.KeyOf(OwnPackageRules.Slug("Beispiel Warenwirtschaft"))));
        Assert.Equal([0, 5, unchecked((int)0x80070BC2)], OwnPackageRules.Numbers("0, 5; 0x80070BC2 5"));
        Assert.Null(OwnPackageRules.Numbers("0, fünf"));
        Assert.Empty(OwnPackageRules.Numbers(null)!);
    }

    [Fact]
    public void Eine_Konfiguration_mit_allen_eigenen_Paketen_gibt_es_nicht()
    {
        var c = PackageRules.Fresh("own");
        (c.Name, c.PackagesJson) = ("Test", PackageRules.ToJson([new("own:beispiel", "Beispiel", Parameters: "/K={{a}} & mehr")]));
        Assert.Null(PackageRules.Problem(c, Own));
        c.RunAs = PackageRules.User;
        Assert.Null(PackageRules.Problem(c, Own));
        (c.What, c.PackagesJson) = (PackageRules.All, "[]");
        Assert.Equal("Eigene Pakete bitte einzeln auswählen.", PackageRules.Problem(c, Own));
    }

    // ---- Kiosk ----

    private static KioskItemDto InKiosk(OwnItem item, PackageStand stand, PackageJobEntity? job, DateTimeOffset? at) => PackageKiosk.Item(new(item.Key, item.Name), "Eigene Pakete", stand, job, at, item.Newest?.Version, false);

    [Fact]
    public void Der_Kiosk_zeigt_was_am_Geraet_steht_egal_wer_es_installiert_hat()
    {
        var (item, now) = (Item(), DateTimeOffset.UtcNow);
        var old = Stand(item, null, Program("HKLM64|b", "Beispiel", "12.2.6"));
        Assert.Equal((KioskStates.Update, "12.2.6", "12.3.0"), InKiosk(item, old, null, now) is var i ? (i.State, i.Installed, i.Version) : default);
        Assert.Equal(KioskStates.None, InKiosk(item, Stand(item), null, now).State);
        Assert.Equal(KioskStates.Current, InKiosk(item, Stand(item, null, Program("HKLM64|b", "Beispiel", "12.3.0")), null, now).State);
        // Bastion hat eben aktualisiert, die Software-Liste ist noch von vorher.
        PackageJobEntity job = new() { PackageId = item.Key, Name = item.Name, Action = PackageRules.Update, Version = "12.3.0", State = PackageJobEntity.Ok, AtUtc = now };
        Assert.Equal(KioskStates.Current, InKiosk(item, old, job, now.AddMinutes(-1)).State);
        // Die Liste ist neuer als der Auftrag: Danach hat jemand die alte Version von Hand installiert.
        Assert.Equal(KioskStates.Update, InKiosk(item, old, job, now.AddMinutes(1)).State);
    }

    [Fact]
    public void Ein_leeres_Feld_erklaert_der_Kiosk_dem_Benutzer_nicht()
    {
        var item = Item();
        PackageJobEntity job = new() { PackageId = item.Key, Name = item.Name, Action = PackageRules.Install, State = PackageJobEntity.Blocked, Cause = "field", AtUtc = DateTimeOffset.UtcNow };
        var shown = InKiosk(item, Stand(item), job, null);
        Assert.Equal((KioskStates.None, "Das hat nicht geklappt. Bitte wenden Sie sich an Ihre IT."), (shown.State, shown.Message));
    }

    // ---- Speicherorte ----

    [Theory]
    [InlineData(StoreKinds.WebDav, "http://dav.example/pakete", false)]
    [InlineData(StoreKinds.WebDav, "https://anna:geheim@dav.example/pakete", false)]
    [InlineData(StoreKinds.WebDav, "https://dav.example/pakete/", true)]
    [InlineData(StoreKinds.Smb, "\\\\nas.example", false)]
    [InlineData(StoreKinds.Smb, "\\\\nas.example\\pakete\\bastion", true)]
    public void Adressen_von_Speicherorten(string kind, string address, bool ok) => Assert.Equal(ok, OwnStoreService.Clean(kind, new(address, User: "anna"), "/data").Problem is null);

    [Theory]
    [InlineData("/data/pakete", false)]
    [InlineData("/data", false)]
    [InlineData("/pakete", false)]
    [InlineData("/speicher/../data", false)]
    [InlineData("speicher", false)]
    [InlineData("/speicher/nfs/", true)]
    [InlineData("/datastore", true)]
    public void Ein_eingebundener_Ordner_liegt_nie_bei_den_Daten_von_Bastion(string folder, bool ok) => Assert.Equal(ok, OwnStoreService.Clean(StoreKinds.Nfs, new(Folder: folder), "/data").Problem is null);

    [Fact]
    public void Eine_Freigabe_aus_dem_Explorer_wird_zerlegt()
    {
        var clean = OwnStoreService.Clean(StoreKinds.Smb, new(@"\\nas.example\pakete\bastion\neu", User: "anna", Port: 445), "/data").Settings;
        Assert.Equal(("nas.example", "pakete", "bastion/neu", (int?)null), (clean.Server, clean.Share, clean.Folder, clean.Port));
    }

    // ---- Erkennen am Gerät ----

    private static OwnItem Item(params OwnItemVersion[] versions) => new(Guid.NewGuid(), "beispiel", "Beispiel", null, null, [], false, versions.Length > 0 ? versions : [V("12.4.1", released: false), V("12.3.0"), V("12.2.6")]);
    private static OwnItemVersion V(string version, bool released = true, string? code = null, string? shown = null) => new(Guid.NewGuid(), version, "inno", released, code, shown);
    private static SoftwareDto Program(string id, string name, string? version, string scope = "machine") => new(id, name, version, null, null, "registry", scope, null, null, null, true);
    private static PackageStand Stand(OwnItem item, OwnKnown? known = null, params SoftwareDto[] software)
        => PackageStand.Of(null, software, own: new(new([item]), Here, known is null ? Nothing : new Dictionary<Guid, OwnKnown> { [item.Id] = known }));

    [Fact]
    public void Von_Hand_Installiertes_wird_erkannt()
    {
        var item = Item();
        var stand = Stand(item, null, Program("HKLM64|Beispiel_is1", "Beispiel 12.2.6 (x64)", "12.2.6"), Program("HKLM64|x", "Beispiel Zusatz", "1.0"));
        Assert.Equal(new(item.Key, "Beispiel 12.2.6 (x64)", "12.2.6", "12.3.0"), stand.Find(item.Key));
        // Der Agent nennt die Kennung aus der Registrierung, sie geht dem Namen vor.
        var coded = Item(V("8.2.0", code: "{11111111-2222-3333-4444-555555555555}"), V("8.1.0"));
        Assert.Equal("8.2.0", Stand(coded, null, Program("HKLM64|{11111111-2222-3333-4444-555555555555}", "Ganz anders", "8.2")).Find(coded.Key)!.Version);
        Assert.Null(Stand(item).Find(item.Key));
    }

    [Fact]
    public void Nennt_die_Programmliste_eine_andere_Version_zaehlt_was_Bastion_installiert_hat()
    {
        var item = Item();
        var seen = Program("HKLM64|b", "Beispiel", "2026.3");
        Assert.Equal("12.3.0", Stand(item, new("12.3.0", "2026.3"), seen).Find(item.Key)!.Version);
        // Steht dort inzwischen etwas anderes, hat es jemand auf anderem Weg geändert.
        Assert.Equal("2026.3", Stand(item, new("12.3.0", "2025.9"), seen).Find(item.Key)!.Version);
        Assert.Equal("12.3.0", Stand(Item(V("12.3.0", shown: "2026.3")), null, seen).Find("own:beispiel")!.Version);
    }

    [Fact]
    public void Ohne_Eintrag_in_der_Programmliste_zaehlt_nur_was_Bastion_weiss()
    {
        var item = Item() with { Unlisted = true };
        Assert.Null(Stand(item, null, Program("HKLM64|b", "Beispiel", "12.3.0")).Find(item.Key));
        Assert.Equal("12.2.6", Stand(item, new("12.2.6", null)).Find(item.Key)!.Version);
    }

    [Fact]
    public void Installiert_als_aus_der_Konfiguration_geht_vor()
    {
        var item = Item();
        var stand = Stand(item, null, Program("HKLM64|b", "Warenwirtschaft Client 12", "12.3.0"));
        Assert.Null(stand.Find(new ConfigPackage(item.Key, item.Name)));
        Assert.Equal("12.3.0", stand.Find(new ConfigPackage(item.Key, item.Name, InstalledAs: "Warenwirtschaft *"))!.Version);
    }

    // ---- Entscheiden ----

    [Fact]
    public void Verteilt_wird_nur_was_freigegeben_ist()
    {
        var item = Item();
        ConfigPackage newest = new(item.Key, item.Name);
        PackageVerdict Of(ConfigPackage p, PackageStand stand, string what = PackageRules.Keep) => PackageRules.Decide(p, what, stand, false, _ => false);
        // 12.4.1 ist noch im Test.
        Assert.Equal(new(PackageRules.Install, To: "12.3.0"), Of(newest, Stand(item)));
        Assert.Equal(new(PackageRules.Upgrade, null, "12.2.6", "12.3.0"), Of(newest, Stand(item, null, Program("a|b", "Beispiel", "12.2.6"))));
        Assert.Equal(PackageRules.Current, Of(newest, Stand(item, null, Program("a|b", "Beispiel", "12.3.0"))).Reason);
        Assert.Equal(PackageRules.Current, Of(newest, Stand(item, null, Program("a|b", "Beispiel", "12.4.1"))).Reason);
        Assert.Equal(PackageRules.Unreleased, Of(newest with { Version = "12.4.1" }, Stand(item)).Reason);
        Assert.Equal(PackageRules.Absent, Of(newest, Stand(item), PackageRules.Update).Reason);
        Assert.Equal(PackageRules.Unreleased, Of(newest, Stand(Item(V("1.0", released: false)))).Reason);
    }

    [Fact]
    public void Warum_ein_Geraet_kein_eigenes_Paket_bekommt()
    {
        var item = Item();
        ConfigPackage p = new(item.Key, item.Name);
        string? Reason(PackageStand stand) => PackageRules.Decide(p, PackageRules.Keep, stand, false, _ => false).Reason;
        Assert.Equal(PackageRules.OldAgent, Reason(PackageStand.Of(null, [])));
        Assert.Equal(PackageRules.OldAgent, Reason(PackageStand.Of(null, [], own: new(null, Here, Nothing))));
        Assert.Equal(PackageRules.Gone, Reason(PackageStand.Of(null, [], own: new(OwnBook.Empty, Here, Nothing))));
        Assert.Equal(PackageRules.OtherCustomer, Reason(Stand(item with { Customer = Other })));
        Assert.Null(Reason(Stand(item with { Customer = Here })));
        foreach (var key in new[] { PackageRules.OldAgent, PackageRules.Gone, PackageRules.OtherCustomer, PackageRules.Unreleased }) Assert.NotEqual(key, PackageRules.Label(PackageRules.Skips, key));
    }

    [Fact]
    public void Ein_Fehler_erledigt_sich_wenn_das_Geraet_hat_was_es_sollte()
    {
        var item = Item();
        OwnSide side = new(new([item]), Here, Nothing);
        SoftwareDto[] old = [Program("a|b", "Beispiel", "12.2.6")], current = [Program("a|b", "Beispiel", "12.3.0")];
        Assert.False(OwnOrders.Settled(item, side, old, "upgrade", "12.3.0"));
        Assert.True(OwnOrders.Settled(item, side, current, "upgrade", "12.3.0"));
        Assert.True(OwnOrders.Settled(item, side, current, "install", null));
        Assert.False(OwnOrders.Settled(item, side, [], "install", null));
        Assert.True(OwnOrders.Settled(item, side, [], "uninstall", null));
        Assert.False(OwnOrders.Settled(item, side, old, "uninstall", null));
        Assert.False(OwnOrders.Settled(item with { Unlisted = true }, side, [], "uninstall", null));
    }

    [Fact]
    public void Eine_Ausnahme_sperrt_auch_eigene_Pakete()
    {
        PackageGuard guard = new();
        Assert.Same(PackageManagementArgs, guard.Filter(Guid.NewGuid(), AgentActions.OwnPackage, PackageManagementArgs));
    }
    private static readonly Dictionary<string, string> PackageManagementArgs = new() { ["op"] = "install", ["id"] = "own:beispiel" };

    // ---- Speicherorte ----

    [Fact]
    public void Nur_eingebundene_Ordner_zaehlen_als_Host()
    {
        string[] mounts = ["22 1 0:20 / / rw - overlay overlay rw", "30 22 8:1 /srv/pakete /pakete rw - ext4 /dev/sda1 rw", "31 22 8:1 /x /mnt/mit\\040leer rw - ext4 /dev/sda1 rw"];
        Assert.True(FolderStorage.Covers(mounts, "/pakete"));
        Assert.True(FolderStorage.Covers(mounts, "/pakete/unter/"));
        Assert.True(FolderStorage.Covers(mounts, "/mnt/mit leer"));
        Assert.False(FolderStorage.Covers(mounts, "/pakete2"));
        Assert.False(FolderStorage.Covers(mounts, "/data"));
    }

    [Fact]
    public void Zugangsdaten_gelten_nur_fuer_denselben_Server()
    {
        StoreSettings s3 = new(Address: "https://s3.example.com", Share: "pakete"), sftp = new(Server: "nas.example", Port: 22);
        Assert.Equal(s3.Target("s3"), (s3 with { Share = "anders", Folder = "x", Address = "https://S3.example.com/pfad" }).Target("s3"));
        Assert.NotEqual(s3.Target("s3"), (s3 with { Address = "https://s3.example.org" }).Target("s3"));
        Assert.NotEqual(s3.Target("s3"), (s3 with { Address = "http://s3.example.com" }).Target("s3"));
        Assert.NotEqual(sftp.Target("sftp"), (sftp with { Server = "nas2.example" }).Target("sftp"));
        Assert.NotEqual(sftp.Target("sftp"), (sftp with { Port = 2222 }).Target("sftp"));
        Assert.Equal("StoreSecret", new StoreSecret("geheim").ToString());
    }

    /// <summary>Der Wert ist unabhängig nachgerechnet.</summary>
    [Fact]
    public void Befristeter_Link_zu_S3()
    {
        using S3Storage s3 = new(new(Address: "https://s3.example.com:9000", Share: "pakete", Folder: "/bastion/", User: "demo-key", Region: "eu-central-1"), new("demo-secret"));
        var url = s3.DirectUrl("datei", TimeSpan.FromHours(2), new(2026, 12, 28, 7, 0, 0, TimeSpan.Zero));
        Assert.StartsWith("https://s3.example.com:9000/pakete/bastion/datei?X-Amz-Algorithm=AWS4-HMAC-SHA256&", url);
        Assert.EndsWith("&X-Amz-Signature=408d146d4d249e6c31c601f933c549b5e39be2dbf07202375fcf65818441833f", url);
        Assert.DoesNotContain("demo-secret", url);
    }

    [Fact]
    public async Task Ein_Ordner_nimmt_Dateien_an_und_gibt_sie_zurueck()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bastion-pakete-" + Guid.NewGuid().ToString("N"));
        try
        {
            using FolderStorage store = new(new(Folder: "/gibt/es/nicht"), folder);
            Assert.False(store.Mounted);
            await store.TestAsync(default);
            await store.PutAsync("abc", new MemoryStream([1, 2, 3]), 3, default);
            Assert.Equal(3, await store.SizeAsync("abc", default));
            await store.DeleteAsync("abc", default);
            await store.DeleteAsync("abc", default);
            Assert.Null(await store.SizeAsync("abc", default));
            Assert.True((await Assert.ThrowsAsync<StoreException>(() => store.GetAsync("abc", new MemoryStream(), default))).Missing);
            using FolderStorage nfs = new(new(Folder: "/gibt/es/nicht"), null);
            Assert.Contains("nicht eingebunden", (await Assert.ThrowsAsync<StoreException>(() => nfs.PutAsync("abc", new MemoryStream([1]), 1, default))).Message);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(2, 10, true)]
    [InlineData(0, 10, false)]
    [InlineData(20, 10, false)]
    public void Grenzen(int file, int cache, bool ok) => Assert.Equal(ok, new OwnLimits(MaxFile: file, Cache: cache).Problem() is null);
}

/// <summary>Eigene Pakete am Gerät (ab Agent 0.98.0): Aufträge prüfen, Dateien laden, Befehle bauen.</summary>
public sealed class OwnPackageAgentTests : IDisposable
{
    private static readonly byte[] Private = RandomNumberGenerator.GetBytes(32);
    private static readonly AgentState State = new(Guid.NewGuid(), "x", "https://rmm.example", Convert.ToBase64String(Ed25519.PublicKeyOf(Private)));
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("bastion-own-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static OwnPackageFile File(string name, byte[] data, string? url = null) => new(name, Convert.ToHexStringLower(SHA256.HashData(data)), data.Length, url);
    private static OwnPackageOrder Order(string kind = "inno", string action = "install", string? args = "/S", params OwnPackageFile[] files)
        => new(Guid.NewGuid(), State.AgentId, "own:beispiel", "Beispiel", "12.4.1", action, kind, files.Length > 0 ? files : [File("setup." + (kind == "msi" ? "msi" : "exe"), [1, 2, 3])], args, [], 60, [], new([], null, ["Beispiel"]), null, null, false, Now.AddDays(1));
    private static Dictionary<string, string> Signed(OwnPackageOrder order, byte[]? key = null)
    {
        var json = JsonSerializer.Serialize(order, OwnPackaging.Json);
        return new() { ["op"] = order.Action, [OwnPackaging.OrderArg] = json, [OwnPackaging.SignatureArg] = Convert.ToBase64String(Ed25519.Sign(key ?? Private, UpdateSignature.OwnPackagePayload(json))) };
    }

    // ---- Prüfen ----

    [Fact]
    public void Angenommen_wird_nur_was_Bastion_fuer_dieses_Geraet_unterschrieben_hat()
    {
        var order = Order();
        Assert.Equal(order.Job, OwnPackageOrders.Read(Signed(order), State, Now).Order!.Job);
        void Refused(string why, Dictionary<string, string> args, AgentState? state = null, DateTimeOffset? now = null)
        {
            var (read, refusal) = OwnPackageOrders.Read(args, state ?? State, now ?? Now);
            Assert.Null(read);
            Assert.Contains(why, refusal);
        }
        Refused("Unterschrift", Signed(order, RandomNumberGenerator.GetBytes(32)));
        Refused("Unterschrift", Signed(order), State with { UpdatePublicKey = null });
        var changed = Signed(order);
        changed[OwnPackaging.OrderArg] = changed[OwnPackaging.OrderArg].Replace("\"/S\"", "\"/T\"");
        Refused("Unterschrift", changed);
        Refused("Unterschrift", []);
        Refused("anderes Gerät", Signed(order with { Agent = Guid.NewGuid() }));
        Refused("abgelaufen", Signed(order), now: Now.AddDays(2));
        Refused("kennt der Agent nicht", Signed(order with { Action = "format" }));
        Refused("keine Installationsdatei", Signed(order with { Files = [] }));
        foreach (var bad in new[] { "..\\setup.exe", "../setup.exe", "C:setup.exe", "nul.exe", "a ", "" }) Refused("geht als Dateiname nicht", Signed(order with { Files = [order.Files[0] with { Name = bad }] }));
        Refused("heißen gleich", Signed(order with { Files = [order.Files[0], order.Files[0] with { Name = "SETUP.exe" }] }));
        Assert.NotNull(OwnPackageOrders.Read(Signed(order with { Action = "uninstall", Files = [] }), State, Now).Order);
    }

    // ---- Laden ----

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add($"{request.RequestUri!.PathAndQuery} {request.Headers.Range}".Trim());
            return Task.FromResult(answer(request));
        }
    }
    private static HttpResponseMessage Text(HttpStatusCode code, string text) => new(code) { Content = new StringContent(text) };
    private static HttpResponseMessage Bytes(byte[] data, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new ByteArrayContent(data) };

    private async Task<(string? Problem, List<string> Asked, List<TimeSpan> Waits)> Load(OwnPackageOrder order, Func<HttpRequestMessage, HttpResponseMessage> server, Func<HttpRequestMessage, HttpResponseMessage>? direct = null)
    {
        List<TimeSpan> waits = [];
        Server main = new(server), storage = new(direct ?? (_ => throw new InvalidOperationException()));
        OwnPackageOrders orders = new(null!, null!, NullLogger<OwnPackageOrders>.Instance) { Wait = t => { waits.Add(t); return Task.CompletedTask; } };
        using HttpClient a = new(main) { BaseAddress = new("https://rmm.example") }, b = new(storage);
        return (await orders.LoadAsync(order, _folder, a, b, _ => { }, default), main.Asked, waits);
    }

    [Fact]
    public async Task Laedt_alle_Dateien_und_setzt_nach_einem_Abbruch_fort()
    {
        byte[] setup = [.. Enumerable.Range(0, 200).Select(i => (byte)i)], extra = [9, 9];
        var order = Order(files: [File("setup.exe", setup), File("antworten.inf", extra)]);
        var first = true;
        var (problem, asked, _) = await Load(order, r =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith(order.Files[1].Sha256)) return Bytes(extra);
            if (r.Headers.Range is { } range) return Bytes(setup[(int)range.Ranges.Single().From!.Value..], HttpStatusCode.PartialContent);
            Assert.True(first);
            first = false;
            return new(HttpStatusCode.OK) { Content = new StreamContent(new Broken(setup[..80])) };
        });
        Assert.Null(problem);
        Assert.Equal(setup, System.IO.File.ReadAllBytes(Path.Combine(_folder, "setup.exe")));
        Assert.Equal(extra, System.IO.File.ReadAllBytes(Path.Combine(_folder, "antworten.inf")));
        Assert.Equal($"/api/agent/packages/{order.Job:N}/{order.Files[0].Sha256} bytes=80-", asked[1]);
    }
    private sealed class Broken(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Position < Length ? base.ReadAsync(buffer, cancellationToken) : throw new IOException("abgebrochen");
    }

    [Fact]
    public async Task Wartet_solange_der_Server_es_sagt()
    {
        byte[] data = [1, 2, 3];
        var n = 0;
        var (problem, _, waits) = await Load(Order(files: File("setup.exe", data)), _ =>
        {
            if (++n > 6) return Bytes(data);
            var busy = Text(HttpStatusCode.ServiceUnavailable, "Es laden schon drei Geräte.");
            busy.Headers.RetryAfter = new(TimeSpan.FromSeconds(30));
            return busy;
        });
        Assert.Null(problem);
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(30), 6), waits);
    }

    [Fact]
    public async Task Was_nicht_kommt_oder_nicht_passt_wird_verstaendlich_gemeldet()
    {
        var order = Order(files: File("setup.exe", [1, 2, 3]));
        Assert.Equal("Die Paketdatei ließ sich nicht laden: Der Speicher verweigert den Zugriff.", (await Load(order, _ => Text(HttpStatusCode.BadGateway, "Der Speicher verweigert den Zugriff."))).Problem);
        Assert.Contains("kennt diesen Auftrag nicht mehr", (await Load(order, _ => new(HttpStatusCode.NotFound))).Problem);
        Assert.Contains("passt nicht zur Unterschrift", (await Load(order, _ => Bytes([3, 2, 1]))).Problem);
        Assert.False(System.IO.File.Exists(Path.Combine(_folder, "setup.exe")));
    }

    [Fact]
    public async Task Direkt_vom_Speicher_und_sonst_ueber_Bastion()
    {
        byte[] data = [1, 2, 3];
        var order = Order(files: File("setup.exe", data, "https://s3.example/datei?X"));
        var (problem, asked, _) = await Load(order, _ => Bytes(data), r => { Assert.False(r.Headers.Contains(AgentProtocol.AgentSecretHeader)); return Bytes(data); });
        Assert.Null(problem);
        Assert.Empty(asked);
        (problem, asked, _) = await Load(order, _ => Bytes(data), _ => Bytes([9, 9, 9]));
        Assert.Null(problem);
        Assert.Single(asked);
    }

    // ---- Befehle ----

    [Fact]
    public void Der_Befehl_zum_Installieren()
    {
        var (file, args) = OwnCommands.Install(Order(args: "/S /INF=\"{{Paketordner}}\\a.inf\""), "/x", false);
        Assert.Equal((Path.Combine("/x", "setup.exe"), "/S /INF=\"/x\\a.inf\""), (file, args));
        (file, args) = OwnCommands.Install(Order("msi", args: "/qn SERVER=a"), "/x", false);
        Assert.EndsWith("msiexec.exe", file);
        Assert.Equal($"/i \"{Path.Combine("/x", "setup.msi")}\" /qn SERVER=a", args);
        // Dasselbe MSI noch einmal: Windows Installer täte sonst nichts.
        Assert.EndsWith("/qn SERVER=a REINSTALL=ALL REINSTALLMODE=vomus", OwnCommands.Install(Order("msi", args: "/qn SERVER=a"), "/x", true).Arguments);
    }

    private static SoftwareDto Program(string id, string source = "registry", string version = "12.4.1") => new(id, "Beispiel", version, null, null, source, "machine", null, null, null, true);

    [Fact]
    public void Der_Befehl_zum_Deinstallieren()
    {
        const string Code = "{11111111-2222-3333-4444-555555555555}";
        var exe = Order(action: "uninstall", args: "/VERYSILENT") with { Files = [] };
        Assert.Equal(("unins000.exe", "/VERYSILENT"), OwnCommands.Uninstall(exe, Program("HKLM64|b"), "/x", ("unins000.exe", "")));
        // Ohne eigene Parameter gilt der Weg des Programms.
        Assert.Null(OwnCommands.Uninstall(exe with { Arguments = null }, Program("HKLM64|b"), "/x", ("unins000.exe", "")));
        Assert.Equal(("setup.exe", "/uninstall /quiet"), OwnCommands.Uninstall(exe with { Kind = "burn", Arguments = "/uninstall /quiet" }, Program("HKLM64|b"), "/x", ("setup.exe", "/uninstall")));
        Assert.Equal(("u.exe", "/S _?=C:\\Programme\\B"), OwnCommands.Uninstall(exe with { Kind = "nsis", Arguments = "/S" }, Program("HKLM64|b"), "/x", ("u.exe", "_?=C:\\Programme\\B")));
        Assert.Equal($"/x {Code} /qn X=1", OwnCommands.Uninstall(exe with { Kind = "msi", Arguments = "/qn X=1" }, Program("HKLM64|" + Code, "msi"), "/x", null)!.Value.Arguments);
        // Schalter eines Setups versteht Windows Installer nicht.
        Assert.Equal($"/x {Code} /qn /norestart", OwnCommands.Uninstall(exe, Program("HKLM64|" + Code, "msi"), "/x", null)!.Value.Arguments);
    }

    [Fact]
    public void Protokoll_nur_wenn_die_Art_es_kann()
    {
        Assert.Equal("/S /LOG=\"l\"", OwnCommands.WithLog("inno", "setup.exe", "/S", "l"));
        Assert.Equal("/i x /l*v \"l\"", OwnCommands.WithLog("msi", "C:\\Windows\\System32\\msiexec.exe", "/i x", "l"));
        Assert.Equal("/S", OwnCommands.WithLog("nsis", "setup.exe", "/S", "l"));
        Assert.Equal("/S /LOG=eigen", OwnCommands.WithLog("inno", "setup.exe", "/S /LOG=eigen", "l"));
    }

    [Fact]
    public void Was_der_Exit_Code_bedeutet()
    {
        var order = Order() with { Codes = [new(5, OwnExitCode.Fine), new(7, OwnExitCode.Reboot)] };
        Assert.Null(OwnCommands.Outcome(order, 0).Error);
        Assert.Null(OwnCommands.Outcome(order, 5).Error);
        Assert.True(OwnCommands.Outcome(order, 7) is { Error: null, Restart: true });
        Assert.True(OwnCommands.Outcome(order, 3010) is { Error: null, Restart: true });
        Assert.Contains("Code 1603", OwnCommands.Outcome(order, 1603).Error);
    }

    [Fact]
    public void Eine_unveraenderte_Version_faellt_auf()
    {
        var (old, now) = (Program("a", version: "12.3.0"), Program("a", version: "12.4.1"));
        Assert.False(OwnCommands.Unchanged(Order(), null, now));
        Assert.False(OwnCommands.Unchanged(Order(), old, now));
        Assert.True(OwnCommands.Unchanged(Order(), old, old));
        // Dieselbe Version noch einmal ist in Ordnung.
        Assert.False(OwnCommands.Unchanged(Order(), now, now));
    }

    [Fact]
    public void Geheimes_steht_in_keiner_Ausgabe()
    {
        OutputLog log = new() { Secrets = ["demo", "demo-lang"] };
        log.Line("Setup /KEY=DEMO-LANG /X=demo");
        Assert.Equal("Setup /KEY=•••••• /X=••••••", log.ToString().Trim());
    }

    [Fact]
    public async Task Ein_Auftrag_nennt_nur_was_unterschrieben_ist_und_speichert_keine_Parameter()
    {
        var file = Path.Combine(_folder, "queue.json");
        var gate = new TaskCompletionSource<string?>();
        InstallJobs jobs = new(NullLogger.Instance, file) { Execute = _ => gate.Task, Foreign = () => Task.FromResult<string?>(null), Pause = _ => TimeSpan.FromMilliseconds(5) };
        jobs.Enqueue("install", "Davor", new Dictionary<string, string> { ["ids"] = "a" });
        var order = Order(args: "/KEY=demo-wert") with { Secrets = ["demo-wert"] };
        jobs.Enqueue(order, new Dictionary<string, string>(Signed(order)) { ["name"] = "Etwas anderes", ["id"] = "winget:x", ["why"] = "von Hand" });
        Assert.Equal(["Beispiel", "Davor"], jobs.Snapshot().Select(j => j.Name).Order());
        for (var i = 0; i < 200 && !System.IO.File.Exists(file); i++) await Task.Delay(5);
        Assert.DoesNotContain("demo-wert", System.IO.File.ReadAllText(file));
        gate.SetResult(null);
        for (var i = 0; i < 1000 && jobs.Busy; i++) await Task.Delay(5);
        // Auf diesem System gibt es kein Windows, der Auftrag endet mit einer klaren Meldung.
        var done = jobs.Snapshot().Single(j => j.Name == "Beispiel");
        Assert.Equal("failed", done.Status);
        Assert.DoesNotContain("demo-wert", done.Output ?? "");
    }
}
