using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Roles;
using Bastion.Agent.Services;
using Bastion.Server.Jobs;
using Bastion.Server.OwnPackages;
using Bastion.Server.Queue;
using Bastion.Server.Web;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Funde vom echten Windows und vom Server im Nachtrag zur 0.106.0.</summary>
public class WindowsFindingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 30, 0, TimeSpan.Zero);
    private static AvThreatDto Found(string id, string threat, string state, double minutes) => new(id, threat, "Virus:DOS/EICAR_Test_File", 5, Now.AddMinutes(minutes), state, [$@"C:\Test\{id}.com"]);

    // ---- Zulassen ----

    [Theory]
    [InlineData(true, true, 0, "", true, "Bei Defender als zugelassen eingetragen.")]
    [InlineData(true, false, 0, "", false, "Defender hat das nicht übernommen: Vermutlich legt eine Richtlinie ihn fest.")]
    [InlineData(true, false, 1, "Zugriff verweigert", false, "Defender hat das nicht übernommen: Zugriff verweigert")]
    [InlineData(true, null, 0, "", true, "Bei Defender als zugelassen eingetragen.")]
    [InlineData(true, null, 1, "", false, "Defender hat das nicht übernommen: Code 1")]
    [InlineData(false, false, 0, "", true, "Nicht mehr zugelassen")]
    [InlineData(false, true, 0, "", false, "Der Eintrag ist noch da")]
    [InlineData(false, null, 0, "", true, "Nicht mehr zugelassen")]
    public void Allowing_only_counts_when_the_entry_is_there(bool allow, bool? there, int code, string error, bool ok, string text)
    {
        var (good, message) = AntivirusActions.Judge(allow, there, code, error);
        Assert.Equal(ok, good);
        Assert.StartsWith(text, message);
    }

    [Fact]
    public void A_detection_after_allowing_shows_that_defender_ignores_it()
    {
        var all = AllowedSince.Mark([Found("neu", "1", "quarantine", 5), Found("alt", "1", "removed", -60), Found("anders", "2", "quarantine", 5), Found("frei", "3", "quarantine", -5)], new HashSet<string> { "1", "3" }, new Dictionary<string, DateTimeOffset> { ["1"] = Now, ["3"] = Now });
        Assert.Equal([AvThreatDto.Ignored, AvThreatDto.Ignored, null, AvThreatDto.Listed], all.Select(t => t.Allow));
        // Wer am Gerät von Hand zugelassen hat, dessen Zeitpunkt kennt niemand.
        Assert.Equal(AvThreatDto.Listed, AllowedSince.Mark([Found("neu", "1", "quarantine", 5)], new HashSet<string> { "1" }, new Dictionary<string, DateTimeOffset>()).Single().Allow);
        // Hält Defender sich daran, meldet er den Fund als zugelassen.
        Assert.Equal(AvThreatDto.Listed, AllowedSince.Mark([Found("neu", "1", "allowed", 5)], new HashSet<string> { "1" }, new Dictionary<string, DateTimeOffset> { ["1"] = Now }).Single().Allow);
    }

    [Fact]
    public void The_time_of_allowing_survives_a_second_order()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            AllowedSince.Set("1", true, Now, file); AllowedSince.Set("1", true, Now.AddHours(1), file);
            Assert.Equal(Now, AllowedSince.Read(file)["1"]);
            AllowedSince.Set("1", false, null, file);
            Assert.Empty(AllowedSince.Read(file));
            File.WriteAllText(file, "kaputt");
            Assert.Empty(AllowedSince.Read(file));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(0, "Scan cancelled", true)]
    [InlineData(0, "", true)]
    [InlineData(0, "There is No on-going scan to cancel.", false)]
    [InlineData(2, "", false)]
    [InlineData(0, "CmdTool: Failed with hr = 0x80004005.", false)]
    public void Knows_whether_a_scan_was_cancelled(int code, string output, bool ok) => Assert.Equal(ok, AntivirusActions.Cancelled(code, output));

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = Now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    [Fact]
    public void New_detections_are_reported_together()
    {
        var time = new Clock();
        using var watch = new DefenderWatch(null!, NullLogger<DefenderWatch>.Instance, time);
        Assert.Equal(0, watch.Due(time.GetUtcNow()));
        watch.Noticed(); time.Advance(TimeSpan.FromSeconds(2)); watch.Noticed();
        Assert.Equal(0, watch.Due(time.GetUtcNow()));
        time.Advance(DefenderWatch.Quiet);
        Assert.Equal(2, watch.Due(time.GetUtcNow()));
        Assert.Equal(0, watch.Due(time.GetUtcNow()));
        // Hört es nicht auf, kommt trotzdem spätestens nach einer Minute eine Meldung.
        for (var i = 0; i < 30; i++) { watch.Noticed(); Assert.Equal(0, watch.Due(time.GetUtcNow())); time.Advance(TimeSpan.FromSeconds(2)); }
        watch.Noticed();
        Assert.Equal(31, watch.Due(time.GetUtcNow()));
    }

    // ---- Activity Feed ----

    [Theory]
    [InlineData("allow", """{"threat":"7","reason":"Test"}""", "Virus:DOS/EICAR_Test_File", @"C:\Test\b.com", "7")]
    [InlineData("restore", """{"id":"b","reason":"Test"}""", "Virus:DOS/EICAR_Test_File", @"C:\Test\b.com", "7")]
    [InlineData("unallow", """{"threat":"99"}""", "Fund 99", "", "99")]
    [InlineData("allow", """{"id":"weg","reason":"Test"}""", "Fund weg", "", "")]
    [InlineData("remove", "{}", "Virus:DOS/EICAR_Test_File", "", "")]
    [InlineData("unallow", """{"threat":"7","name":"Eigener Name"}""", "Eigener Name", @"C:\Test\b.com", "7")]
    public void The_activity_feed_names_the_detection(string op, string data, string name, string file, string threat)
    {
        var d = JsonNode.Parse(data)!.AsObject();
        SystemOps.Fill(SystemOps.Find(AvArea.Area, op)!, d, [Found("a", "1", "open", 0), Found("b", "7", "quarantine", 0)]);
        Assert.Equal((name, file, threat), (d["name"]?.ToString() ?? "", d["file"]?.ToString() ?? "", d["threat"]?.ToString() ?? ""));
        Assert.Contains(name, SystemOps.Find(AvArea.Area, op)!.Text!(d));
    }

    // ---- Kleineres ----

    [Theory]
    [InlineData(0.2, "weniger als 1 Sekunde")]
    [InlineData(1, "1 Sekunde")]
    [InlineData(4.24, "4,2 Sekunden")]
    [InlineData(60, "60 Sekunden")]
    [InlineData(150, "2,5 Minuten")]
    [InlineData(9000, "2,5 Stunden")]
    public void Times_read_like_spoken(double seconds, string text) => Assert.Equal(text, Spoken.Time(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(128, true)]
    [InlineData(255, false)]
    [InlineData(1, false)]
    [InlineData(8, false)]
    public void Windows_itself_knows_whether_there_is_a_battery(byte flag, bool none) => Assert.Equal(none, VendorUpdates.NoBattery(flag));

    private sealed class Slow : IRoleService
    {
        public int Reads;
        public TaskCompletionSource Go = new();
        public ServerService Service { get; } = ServerServices.Find("print")!;
        public bool Here() => true;
        public async Task<ServiceStateDto> ReadAsync() { Interlocked.Increment(ref Reads); await Go.Task; return new([], []); }
        public Task<RoleResult> RunAsync(RoleOrder order) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_service_is_never_read_twice_at_the_same_time()
    {
        var role = new Slow();
        var (a, b) = (RoleServices.SharedAsync(role, RoleServices.Recent), RoleServices.SharedAsync(role, TimeSpan.Zero));
        role.Go.SetResult();
        Assert.Same(await a, await b);
        Assert.Equal(1, role.Reads);
        Assert.Same(await a, await RoleServices.SharedAsync(role, RoleServices.Recent));
        Assert.NotSame(await a, await RoleServices.SharedAsync(role, TimeSpan.Zero));
        Assert.Equal(2, role.Reads);
        role.Go = new(); role.Go.SetException(new InvalidOperationException("Dienst antwortet nicht"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RoleServices.SharedAsync(role, TimeSpan.Zero));
        role.Go = new(); role.Go.SetResult();
        await RoleServices.SharedAsync(role, RoleServices.Recent);
        Assert.Equal(4, role.Reads);
    }

    [Theory]
    [InlineData(1, 0, 0, "Nachricht angezeigt")]
    [InlineData(1, 1, 0, "Nachricht angezeigt und bestätigt")]
    [InlineData(1, 1, 1, "Nachricht angezeigt und beantwortet")]
    [InlineData(3, 0, 0, "Nachricht 3 Benutzern angezeigt")]
    [InlineData(3, 2, 1, "Nachricht 3 Benutzern angezeigt, bestätigt: 2, beantwortet: 1")]
    public void A_job_says_what_became_of_its_notice(int seen, int confirmed, int replied, string text) => Assert.Equal(text, JobService.NoticeWords(seen, confirmed, replied));

    // ---- Formulare, die beim Aktualisieren dazukommen ----

    [Fact]
    public void Forms_that_appear_later_keep_their_token()
    {
        var script = File.ReadAllText(Path.Combine(Server(), "wwwroot", "js", "fresh.js"));
        Assert.Contains("parseFromString(sent, ", script);
        Assert.Contains("keys.get(next)", script);
    }

    [Theory]
    [InlineData("/settings/package-storage", "/settings/package-storage")]
    [InlineData("//example.org", "/")]
    [InlineData("/\\example.org", "/")]
    [InlineData("https://example.org", "/")]
    [InlineData(null, "/")]
    public void The_way_back_stays_in_bastion(string? path, string back) => Assert.Equal(back, ExpiredForms.Back(path));

    private static string Server([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "src", "Bastion.Server"));

    // ---- Alte Versionen eigener Pakete ----

    private static readonly Dictionary<Guid, DateTimeOffset> Uploaded = [];
    /// <summary>Neueste zuerst, mit Alter in Tagen.</summary>
    private static OwnItem Item(params (string Version, int Days, bool Released)[] versions)
        => new(Guid.NewGuid(), "beispiel", "Beispiel", null, null, [], false, [.. versions.Select(v => { var id = Guid.NewGuid(); lock (Uploaded) Uploaded[id] = Now.AddDays(-v.Days); return new OwnItemVersion(id, v.Version, "msi", v.Released, null, null); })]);
    private static string Old(OwnItem item, int days, int versions, params string[] used)
        => string.Join(' ', OwnPackageService.Outdated(item, id => { lock (Uploaded) return Uploaded.TryGetValue(id, out var at) ? at : null; }, used.Contains, days, versions, Now).Select(v => v.Version));

    [Theory]
    [InlineData(0, 1, "")]
    [InlineData(90, 10, "")]
    [InlineData(90, 1, "3 2 1")]
    [InlineData(90, 2, "3 2 1")]
    [InlineData(90, 3, "2 1")]
    [InlineData(90, 4, "1")]
    [InlineData(250, 1, "1")]
    [InlineData(1, 0, "4 3 2 1")]
    [InlineData(3650, 1, "")]
    public void Old_versions_go_only_when_both_apply(int days, int versions, string gone)
        // 6 ist noch im Test und zählt nicht zu den letzten freigegebenen.
        => Assert.Equal(gone, Old(Item(("6", 1, false), ("5", 5, true), ("4", 60, true), ("3", 100, true), ("2", 200, true), ("1", 300, true)), days, versions));

    [Fact]
    public void Versions_in_use_and_in_test_stay()
    {
        var item = Item(("4", 400, true), ("3", 400, true), ("2", 400, false), ("1", 400, true));
        Assert.Equal("3 1", Old(item, 30, 1));
        Assert.Equal("1", Old(item, 30, 1, "3"));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(0, 1, true)]
    [InlineData(3650, 100, true)]
    [InlineData(-1, null, false)]
    [InlineData(3651, null, false)]
    [InlineData(null, 0, false)]
    [InlineData(null, 101, false)]
    public void Limits_for_old_versions(int? days, int? versions, bool ok) => Assert.Equal(ok, OwnLimits.KeepProblem(days, versions) is null);

    [Fact]
    public void Saved_limits_without_a_number_keep_the_last_ten()
        => Assert.Equal((90, 10), System.Text.Json.JsonSerializer.Deserialize<OwnLimits>("""{"maxFile":2,"localMax":20,"keepFree":5,"keepDays":90,"downloads":3,"cache":10}""", System.Text.Json.JsonSerializerOptions.Web) is { } l ? (l.KeepDays, l.KeepVersions) : default);
}
