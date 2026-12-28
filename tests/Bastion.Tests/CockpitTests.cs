using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Server.Agents;
using Bastion.Server.Dashboard;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Tests;

public class CockpitTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Catalog_IsConsistent()
    {
        Assert.Equal(CockpitCatalog.All.Count, CockpitCatalog.All.Select(t => t.Key).Distinct().Count());
        Assert.All(CockpitCatalog.All, t => Assert.Contains(Permissions.All, p => p.Key == t.Permission));
        Assert.All(CockpitLayout.Default.Tiles, k => Assert.True(CockpitCatalog.Exists(k)));
        Assert.False(CockpitCatalog.Exists("<script>"));
        // Gruppen stehen am Stück, sonst erschienen sie im Dialog durcheinander.
        var groups = CockpitCatalog.All.Select(t => t.Group).ToList();
        Assert.Equal(groups.Distinct().Count(), groups.Where((g, i) => i == 0 || groups[i - 1] != g).Count());
    }

    [Fact]
    public void Layout_ReadsOldAndNewFormat()
    {
        Assert.Same(CockpitLayout.Default, CockpitLayout.Parse(null));
        Assert.Same(CockpitLayout.Default, CockpitLayout.Parse("{kaputt"));
        var old = CockpitLayout.Parse("""["removed","status"]""");
        Assert.DoesNotContain("removed", old.Tiles);
        Assert.Contains("total", old.Tiles);
        Assert.Equal(["software-updates", "heartbeats", "current-alarms"], old.Sections);

        var layout = CockpitLayout.Parse("""{"tiles":["ram","<script>","total","ram"],"sections":["updates","status","nichts"]}""");
        Assert.Equal(["ram", "total"], layout.Tiles);
        // Die Kachel „Störungen“ gibt es seit 0.76.1 nicht mehr. Wer sie gespeichert hat, behält den Rest.
        Assert.Equal(["online", "servers"], CockpitLayout.Parse("""{"tiles":["online","faults","servers"],"sections":[]}""").Tiles);
        // Die Karte „Aktuelle Alarme“ gab es beim Speichern noch nicht, sie kommt von selbst dazu.
        Assert.Equal(["status", "current-alarms"], layout.Sections);
        Assert.Equal(layout.Tiles, CockpitLayout.Parse(layout.ToJson()).Tiles);
        Assert.Empty(CockpitLayout.Parse("""{"tiles":[],"sections":[]}""").Tiles);
    }

    [Fact]
    public void Availability_CountsOverlapsOnceAndFindsGaps()
    {
        Period P(double a, double b) => new(T0.AddHours(a), T0.AddHours(b));
        var to = T0.AddHours(100);
        Assert.Equal(.5, Availability.Share([P(-10, 30), P(20, 40), P(90, 200)], T0, to)!.Value, 6);
        Assert.Null(Availability.Share([], T0, T0));
        // Von Stunde 30 bis 60 in Wartung, davon war das Gerät 25 Stunden nicht da.
        Assert.Equal(40 / 75.0, Availability.Share([P(0, 35), P(75, 80)], T0, to, [new(T0.AddHours(30), T0.AddHours(60))])!.Value, 6);
        Assert.Null(Availability.Share([], T0, to, [new(T0.AddMinutes(-5), to)]));
        Assert.Equal(TimeSpan.FromHours(50), Availability.LongestGap([P(-10, 30), P(20, 40), P(90, 200)], T0, to));
        Assert.Equal(TimeSpan.FromHours(60), Availability.LongestGap([P(0, 40)], T0, to));
        Assert.Equal(TimeSpan.Zero, Availability.LongestGap([P(0, 100)], T0, to));

        var day = new DateTimeOffset(DateTime.SpecifyKind(new DateTime(2026, 1, 10, 12, 0, 0), DateTimeKind.Local));
        Assert.Equal((3, 5), Availability.Days([new(day, day.AddHours(1)), new(day.AddDays(2), day.AddDays(3))], day, day.AddDays(4)));
    }

    [Fact]
    public void Values_AreFormatted()
    {
        Assert.Equal("100 %", CockpitMetrics.Percent(1));
        Assert.Equal("99,9 %", CockpitMetrics.Percent(.9999));
        Assert.Equal("1.234", CockpitMetrics.N(1234));
        Assert.Equal("1,5 TB", CockpitMetrics.Bytes(3L << 39));
        Assert.Equal("3 Tage", CockpitMetrics.Span(TimeSpan.FromHours(80)));
        Assert.Equal("30 Std.", CockpitMetrics.Span(TimeSpan.FromHours(30)));
        Assert.Equal("winget", CockpitMetrics.ManagerOf("Beispiel (winget:Muster.Beispiel)"));
        Assert.Equal("", CockpitMetrics.ManagerOf("Beispiel"));
    }

    [Theory]
    [InlineData("Dauer 45 s", 45)]
    [InlineData("Dauer 12 min 3 s", 723)]
    [InlineData("Dauer 2 h 5 min", 7500)]
    [InlineData("abgelehnt", null)]
    public void Duration_IsReadBack(string text, int? seconds)
        => Assert.Equal(seconds, RelayEndpoints.ParseDuration(text)?.TotalSeconds is { } s ? (int)s : null);

    [Fact]
    public void Storage_CountsSharedContainersOnce()
    {
        DriveDto D(string name, long total, long free, bool system = false, string? kind = null) => new(name, null, null, total, free, system, Kind: kind);
        Assert.Equal(100, CockpitMetrics.StorageOf([D("/", 100, 40, true), D("/home", 100, 40)]));
        Assert.Equal(200, CockpitMetrics.StorageOf([D("C:", 100, 40, true), D("D:", 100, 40)]));
        Assert.Equal(100, CockpitMetrics.StorageOf([D("C:", 100, 40, true), D("", 1, 1, true, "recovery")]));
        Assert.Equal("C:", CockpitMetrics.SystemDrive([D("D:", 1, 1), D("C:", 1, 1, true)])!.Name);
    }

    [Fact]
    public void UpdateEvents_TakeSeverityFromPendingListAndMarkSignatures()
    {
        UpdateDto U(string id, string status, string? kb = null, string? severity = null, DateTimeOffset? date = null) => new(id, id, kb, "Update", severity, null, status, date ?? T0, false);
        var state = new UpdateStateDto(null, "windows", [], [U("a", "installed"), U("b", "failed"), U("sig", "installed", "KB2267602"), U("old", "installed", date: T0.AddDays(-200))], null, 0, null, null, false, true);
        var events = UpdateEvents.From(Guid.NewGuid(), "windows", state, [U("A", "available", severity: "Critical", date: T0.AddDays(-3))], T0.AddHours(1), T0.AddDays(-90));
        Assert.Equal(["a", "b", "sig"], events.Select(e => e.UpdateId));
        // Signaturen stehen nur im Verlauf des Patchmanagements, in keiner Zahl.
        Assert.Equal([false, false, true], events.Select(e => e.Minor));
        Assert.Equal(("Critical", T0.AddDays(-3), true), (events[0].Severity, events[0].ReleasedUtc!.Value, events[0].Ok));
        Assert.False(events[1].Ok);
        Assert.Null(events[1].Severity);
    }

    [Fact]
    public void Verschobene_Zeiten_im_Verlauf_werden_ersetzt_statt_verdoppelt()
    {
        static UpdateEventEntity E(string id, DateTimeOffset at, bool ok = true, string? severity = null, string source = "windows") => new() { UpdateId = id, AtUtc = at, Ok = ok, Severity = severity, Source = source };
        // Eine Stunde (Winter), zwei (Sommer) und minus fünf (New York) daneben, dazu ein Update, das schon stimmt.
        var (winter, summer, west, right) = (E("a", T0.AddHours(-1), severity: "Critical"), E("b", T0.AddHours(-2)), E("c", T0.AddHours(5)), E("d", T0));
        UpdateEventEntity[] fresh = [E("a", T0), E("b", T0), E("c", T0)];
        Assert.Equal([winter, summer, west], UpdateEvents.Moved([.. fresh, E("d", T0)], fresh, [winter, summer, west, right]));
        Assert.Equal("Critical", fresh[0].Severity);

        // Zwei echte Versuche im Abstand einer Stunde bleiben beide, ebenso alles mit anderem Abstand, anderem Ergebnis oder von Linux.
        var first = E("a", T0.AddHours(-1), ok: false);
        Assert.Empty(UpdateEvents.Moved([E("a", T0.AddHours(-1), ok: false), E("a", T0, ok: false)], [E("a", T0, ok: false)], [first]));
        Assert.Empty(UpdateEvents.Moved([E("a", T0)], [E("a", T0)], [first, E("a", T0.AddMinutes(-61)), E("a", T0.AddHours(-15))]));
        Assert.Empty(UpdateEvents.Moved([E("a", T0, source: "apt")], [E("a", T0, source: "apt")], [E("a", T0.AddHours(-1), source: "apt")]));
    }

    // ---- BitLocker ----
    private const string Key1 = "111111-222222-333333-444444-555555-666666-777777-888888", Key2 = "888888-777777-666666-555555-444444-333333-222222-111111";
    private const string Id1 = "{11111111-1111-1111-1111-111111111111}", Id2 = "{22222222-2222-2222-2222-222222222222}";

    [Fact]
    public void BitLocker_StoresEncryptedAndKeepsOldKeys()
    {
        var keys = new BitLockerKeys(new EphemeralDataProtectionProvider());
        var agent = Guid.NewGuid();
        var (rows, _) = keys.Merge([], agent, [new("C:", "System", true, "XTS-AES 128", [new(Id1, Key1)]), new("D:", null, false, "", [])], T0);
        Assert.Equal(2, rows.Count);
        var first = rows.Single(r => r.KeyId == Id1);
        Assert.DoesNotContain(Key1, first.Secret);
        Assert.Equal(Key1, keys.Reveal(first));

        // Unverändert: gleiche Zeile, gleiche Verschlüsselung.
        var secret = first.Secret;
        Assert.Empty(keys.Merge(rows, agent, [new("C:", "System", true, "XTS-AES 128", [new(Id1, Key1)]), new("D:", null, false, "", [])], T0.AddDays(1)).Added);
        Assert.Equal(secret, first.Secret);

        // Neuer Schlüssel: Der alte bleibt mit seinem Datum, die leere Zeile von D: verschwindet mit dem Laufwerk.
        var (added, removed) = keys.Merge(rows, agent, [new("C:", "System", true, "XTS-AES 128", [new(Id2, Key2)])], T0.AddDays(2));
        Assert.Equal(Id2, Assert.Single(added).KeyId);
        Assert.Equal("D:", Assert.Single(removed).Drive);
        Assert.Equal((false, T0.AddDays(1), Key1), (first.Current, first.LastSeenUtc, keys.Reveal(first)));

        // In eine andere Zeile kopiert, lässt sich der Schlüssel nicht lesen.
        added[0].Secret = secret;
        Assert.Null(keys.Reveal(added[0]));
    }

    [Fact]
    public void RecoveryKey_IsCheckedAndNeverPrinted()
    {
        Assert.True(RecoveryKeyDto.IsValid(Id1, Key1));
        Assert.False(RecoveryKeyDto.IsValid(Id1, Key1 + "\n"));
        Assert.False(RecoveryKeyDto.IsValid("x", Key1));
        Assert.False(RecoveryKeyDto.IsValid(Id1, "geheim"));
        Assert.DoesNotContain("111111-222222", new RecoveryKeyDto(Id1, Key1).ToString());
        Assert.DoesNotContain("111111-222222", new BitLockerVolumeDto("C:", null, true, null, [new(Id1, Key1)]).ToString());
    }

    [Fact]
    public void BitLockerPermission_IsNotImpliedByOthers()
        => Assert.DoesNotContain(Permissions.All, p => p.Old is not ("bitlocker.view" or "bitlocker.manage") && p.Implies.Any(i => Permissions.Find(i)!.Old is "bitlocker.view" or "bitlocker.manage"));

    // ---- Agent ----
    [Fact]
    public void Security_ReadsProductState()
    {
        Assert.Equal((true, false), SecurityCollector.ProductState(397568));   // 0x061100
        Assert.Equal((true, true), SecurityCollector.ProductState(0x061110));
        Assert.Equal((false, false), SecurityCollector.ProductState(0x060100));
        Assert.True(SecurityCollector.IsOutdated(T0, T0.AddDays(3)));
        Assert.Null(SecurityCollector.IsOutdated(null, T0));
        Assert.Equal(["a.service", "b.service"], SecurityCollector.ParseFailedUnits("a.service loaded failed failed A\nb.service loaded failed failed B\n\n"));
    }

    [Fact]
    public void History_ReadsMacAndRpm()
    {
        var mac = UpdateHistory.ParseMac("""
            <?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><array>
            <dict><key>date</key><date>2026-01-02T03:04:05Z</date><key>displayName</key><string>macOS 26.1</string><key>displayVersion</key><string>26.1</string><key>processName</key><string>softwareupdated</string></dict>
            <dict><key>date</key><date>2026-01-03T03:04:05Z</date><key>displayName</key><string>Spiel</string><key>displayVersion</key><string>1</string><key>processName</key><string>appstoreagent</string></dict>
            </array></plist>
            """.Trim());
        Assert.Equal("macOS 26.1", Assert.Single(mac).Title);

        var rpm = UpdateHistory.ParseRpm("1000000 basis 1-1\n1000500 glibc 2-1\n2000000 curl 8.1-1\n2000000 gpg-pubkey 1-1\nmüll\n");
        Assert.Equal("curl 8.1-1", Assert.Single(rpm).Title);
    }

    [Fact]
    public void AptHistory_MarksFailedRuns()
    {
        var list = UpdateManager.ParseAptHistory("Start-Date: 2026-01-02  03:04:05\nUpgrade: curl:amd64 (8.0, 8.1)\nError: Sub-process /usr/bin/dpkg returned an error code (1)\nEnd-Date: 2026-01-02  03:05:05\n\nStart-Date: 2026-01-03  03:04:05\nUpgrade: git:amd64 (2.0, 2.1)\nEnd-Date: 2026-01-03  03:05:05\n");
        Assert.Equal(["failed", "installed"], list.OrderBy(u => u.Date).Select(u => u.Status));
    }
}
