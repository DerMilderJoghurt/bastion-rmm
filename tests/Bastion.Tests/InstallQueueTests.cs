using Bastion.Agent.Actions;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bastion.Tests;

/// <summary>Warteschlange der Installationen am Gerät (ab 0.80.0).</summary>
public sealed class InstallQueueTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "bastion-queue-" + Guid.NewGuid().ToString("N") + ".json");
    public void Dispose() => File.Delete(_file);

    private static readonly Dictionary<string, string> NoArgs = [];
    private static Dictionary<string, string> Ids(string ids) => new() { ["ids"] = ids };

    private InstallJobs Queue(Func<InstallJob, Task<string?>> run, Func<Task<string?>>? foreign = null, bool saved = false) => new(NullLogger.Instance, saved ? _file : null)
    {
        Execute = run, Foreign = foreign ?? (() => Task.FromResult<string?>(null)), Pause = _ => TimeSpan.FromMilliseconds(5),
    };

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++) await Task.Delay(5);
        Assert.True(done());
    }

    [Fact]
    public async Task Eins_nach_dem_anderen_in_der_Reihenfolge_der_Klicks()
    {
        List<string> order = [];
        var (now, most) = (0, 0);
        var jobs = Queue(async j =>
        {
            most = Math.Max(most, Interlocked.Increment(ref now));
            await Task.Delay(15);
            lock (order) order.Add(j.Name);
            Interlocked.Decrement(ref now);
            return j.Name == "B" ? "ging schief" : null;
        });
        foreach (var name in new[] { "A", "B", "C" }) jobs.Enqueue("install", name, Ids(name));
        await Until(() => !jobs.Busy);
        Assert.Equal(["A", "B", "C"], order);
        Assert.Equal(1, most);
        // Ein Fehler hält die anderen nicht auf.
        Assert.Equal([("C", "ok"), ("B", "failed"), ("A", "ok")], jobs.Snapshot().Select(j => (j.Name, j.Status)));
    }

    [Fact]
    public async Task Antwort_nennt_den_Platz_und_nichts_steht_doppelt()
    {
        var gate = new TaskCompletionSource();
        var jobs = Queue(async _ => { await gate.Task; return null; });
        Assert.Contains("Gestartet", jobs.Enqueue("install", "A", Ids("a")).Text);
        await Until(() => jobs.Snapshot().Any(j => j.Status == "running"));
        var (b, text) = jobs.Enqueue("install", "B", Ids("b"));
        Assert.Equal("In die Warteschlange eingereiht, Platz 1.", text);
        Assert.EndsWith("Platz 2.", jobs.Enqueue("uninstall", "B", Ids("b")).Text);
        Assert.Equal((b, "Das steht auf diesem Gerät schon in der Warteschlange."), jobs.Enqueue("install", "B", Ids("B")));
        Assert.Contains("läuft auf diesem Gerät schon", jobs.Enqueue("install", "A", Ids("a")).Text);
        Assert.Equal(["c"], jobs.Open("install", ["a", "b", "c"]));
        Assert.Equal([(2, "uninstall"), (1, "install"), (0, "install")], jobs.Snapshot().Select(j => (j.Place, j.Op)));
        gate.SetResult();
        await Until(() => !jobs.Busy);
    }

    [Fact]
    public async Task Alle_verfuegbaren_decken_einzelne_ab_aber_nicht_die_weiteren_Quellen()
    {
        var gate = new TaskCompletionSource();
        var jobs = Queue(async _ => { await gate.Task; return null; });
        jobs.Enqueue("install", "Alle", NoArgs);
        Assert.Empty(jobs.Open("install", ["a"]));
        Assert.Equal(["a"], jobs.Open("extra", ["a"]));
        Assert.Equal(["a"], jobs.Open("uninstall", ["a"]));
        gate.SetResult();
        await Until(() => !jobs.Busy);
    }

    [Fact]
    public async Task Wartende_lassen_sich_entfernen_laufende_nicht()
    {
        var gate = new TaskCompletionSource();
        List<string> ran = [];
        var jobs = Queue(async j => { ran.Add(j.Name); await gate.Task; return null; });
        List<(string, bool)> reported = [];
        jobs.Completed = (id, ok, _) => { lock (reported) reported.Add((id, ok)); };
        var a = jobs.Enqueue("install", "A", Ids("a")).Id;
        await Until(() => jobs.Snapshot().Any(j => j.Status == "running"));
        var b = jobs.Enqueue("install", "B", Ids("b")).Id;
        Assert.False(jobs.Remove(a));
        Assert.True(jobs.Remove(b));
        Assert.False(jobs.Remove(b));
        gate.SetResult();
        await Until(() => !jobs.Busy);
        Assert.Equal(["A"], ran);
        Assert.Contains((b, false), reported);
        Assert.True(jobs.Dismiss(a));
        Assert.Empty(jobs.Snapshot());
    }

    [Fact]
    public async Task Eine_fremde_Installation_haelt_die_Schlange_auf_und_sie_laeuft_von_selbst_weiter()
    {
        string? other = "LibreOffice 26.2";
        var started = false;
        var jobs = Queue(_ => { started = true; return Task.FromResult<string?>(null); }, () => Task.FromResult<string?>(other));
        var id = jobs.Enqueue("install", "A", Ids("a")).Id;
        await Until(() => jobs.Snapshot()[0].Wait is not null);
        var waiting = jobs.Snapshot()[0];
        Assert.Equal(("queued", "Auf dem Gerät läuft eine andere Installation: LibreOffice 26.2", 1), (waiting.Status, waiting.Wait, waiting.Place));
        Assert.False(started);
        other = null;
        await Until(() => !jobs.Busy);
        Assert.Equal((id, "ok", null), (jobs.Snapshot()[0].Id, jobs.Snapshot()[0].Status, jobs.Snapshot()[0].Wait));
    }

    [Fact]
    public async Task Wer_auf_eine_fremde_Installation_wartet_laesst_sich_entfernen()
    {
        var jobs = Queue(_ => Task.FromResult<string?>(null), () => Task.FromResult<string?>("apt-get"));
        var id = jobs.Enqueue("install", "A", Ids("a")).Id;
        await Until(() => jobs.Snapshot()[0].Wait is not null);
        Assert.True(jobs.Remove(id));
        await Until(() => !jobs.Busy);
        Assert.Empty(jobs.Snapshot());
    }

    [Fact]
    public async Task Code_1618_wird_wiederholt_aber_nicht_ewig()
    {
        var tries = 0;
        InstallJobs jobs = null!;
        jobs = Queue(async j => await jobs.RepeatAsync(j, () => Task.FromResult(++tries < 3 ? 1618 : 0), code => code == 1618) == 0 ? null : "Code 1618");
        jobs.Enqueue("install", "A", Ids("a"));
        await Until(() => !jobs.Busy);
        Assert.Equal((3, "ok"), (tries, jobs.Snapshot()[0].Status));

        tries = -1000;
        jobs.Enqueue("install", "B", Ids("b"));
        await Until(() => !jobs.Busy);
        Assert.Equal((-1000 + InstallJobs.MaxAttempts, "failed"), (tries, jobs.Snapshot()[0].Status));
    }

    [Fact]
    public async Task Was_wartete_uebersteht_einen_Neustart()
    {
        var gate = new TaskCompletionSource();
        var before = Queue(async _ => { await gate.Task; return null; }, saved: true);
        before.Enqueue("install", "Läuft", Ids("a"));
        await Until(() => before.Snapshot().Any(j => j.Status == "running"));
        before.Enqueue("install", "Wartet", Ids("b"));
        before.Enqueue("install", "Danach", Ids("c"));
        before.Enqueue("appinstall", "winget:Beispiel.App", "Mit Lizenz", null, false, "/key=GEHEIM");
        Assert.DoesNotContain("GEHEIM", File.ReadAllText(_file));

        List<string> ran = [];
        var after = Queue(j => { ran.Add(j.Name); return Task.FromResult<string?>(null); }, saved: true);
        after.Restore();
        await Until(() => !after.Busy);
        Assert.Equal(["Wartet", "Danach"], ran);
        var list = after.Snapshot();
        Assert.Contains("neu gestartet", list.Single(j => j.Name == "Läuft").Message);
        Assert.Contains("Weitere Parameter", list.Single(j => j.Name == "Mit Lizenz").Message);
        await Until(() => !File.Exists(_file));
        gate.SetResult();
        await Until(() => !before.Busy);
    }

    [Fact]
    public async Task Vor_dem_Update_des_Agents_beginnt_nichts_Neues()
    {
        List<string> ran = [];
        var jobs = Queue(j => { ran.Add(j.Name); return Task.FromResult<string?>(null); });
        Assert.True(await jobs.HoldAsync(TimeSpan.FromSeconds(1), default));
        jobs.Enqueue("install", "A", Ids("a"));
        await Task.Delay(50);
        Assert.Empty(ran);
        jobs.Release();
        await Until(() => !jobs.Busy);
        Assert.Equal(["A"], ran);
    }

    // ---- Fremde Installationen ----
    private static RunningProgram P(int id, int parent, string name, string command) => new(id, parent, name, command);

    [Theory]
    [InlineData("msiexec.exe", "\"C:\\Windows\\System32\\msiexec.exe\" /i \"C:\\Temp\\Beispiel Setup.msi\" /qn", "Beispiel Setup")]
    [InlineData("msiexec.exe", "msiexec /x{11111111-2222-3333-4444-555555555555} /qn", "Produkt")]
    [InlineData("msiexec.exe", "C:\\Windows\\system32\\msiexec.exe /V", null)]
    [InlineData("winget.exe", "winget upgrade --id Mozilla.Firefox --silent", "Winget (Mozilla.Firefox)")]
    [InlineData("winget.exe", "winget upgrade", null)]
    [InlineData("winget.exe", "winget list firefox", null)]
    [InlineData("apt-get", "apt-get -y install nginx", "apt-get")]
    [InlineData("apt-get", "apt-get update", null)]
    [InlineData("dpkg", "dpkg -l", null)]
    [InlineData("dpkg", "/usr/bin/dpkg --status-fd 4 --unpack nginx.deb", "dpkg")]
    [InlineData("python3", "/usr/bin/python3 /usr/bin/dnf upgrade -y", "dnf")]
    [InlineData("python3", "python3 /opt/dienst.py install", null)]
    [InlineData("pacman", "pacman -Ss firefox", null)]
    [InlineData("pacman", "pacman -Syu --noconfirm", "pacman")]
    [InlineData("installer", "/usr/sbin/installer -pkg /tmp/Beispiel.pkg -target /", "Beispiel")]
    [InlineData("softwareupdate", "/usr/sbin/softwareupdate -l", null)]
    [InlineData("notepad.exe", "notepad.exe install.txt", null)]
    public void Erkennt_was_gerade_installiert(string name, string command, string? expected)
        => Assert.Equal(expected, ForeignInstalls.Find([P(10, 1, name, command)], self: 5, code => code.Contains("11111111") ? "Produkt" : null));

    [Fact]
    public void Was_Bastion_selbst_gestartet_hat_zaehlt_nicht()
    {
        List<RunningProgram> own = [P(5, 1, "bastion-agent", "bastion-agent"), P(6, 5, "sh", "sh -c apt-get"), P(7, 6, "apt-get", "apt-get install nginx")];
        Assert.Null(ForeignInstalls.Find(own, 5));
        Assert.Equal("apt-get", ForeignInstalls.Find([.. own, P(8, 1, "apt-get", "apt-get upgrade")], 5));
        // Kreise in der Liste (wiederverwendete Nummern) halten nicht auf.
        Assert.False(ForeignInstalls.Own([P(8, 9, "a", ""), P(9, 8, "b", "")], 8, 5));
    }

    [Fact]
    public void Liest_Sperren_und_die_Liste_des_Mac()
    {
        Assert.Equal([1234], ForeignInstalls.Lockers(["1: POSIX  ADVISORY  WRITE 1234 fd:01:131 0 EOF", "2: FLOCK  ADVISORY  READ 77 fd:01:9 0 EOF", "1: -> POSIX  ADVISORY  WRITE 99 fd:01:131 0 EOF"]));
        var list = ForeignInstalls.ParsePs("    1     0 /sbin/launchd\n  812     1 /usr/sbin/installer -pkg /tmp/Mein Programm.pkg -target /\n");
        Assert.Equal((812, 1, "installer"), (list[1].Id, list[1].Parent, list[1].Name));
        Assert.Equal("Mein Programm", ForeignInstalls.Find(list, 5));
    }

    [Theory, InlineData(0x80240016), InlineData(1618)]
    public void Windows_meldet_eine_andere_Installation(long code) => Assert.Equal("busy", InstallCauses.Find("windows", unchecked((int)code), null, null, null));

    // ---- Stand am Server ----
    private static InstallJobDto Job(string id, string op, string status, string item, int place = 0, string? wait = null)
        => new(id, op, item, item, "", null, "system", status, "", DateTimeOffset.UtcNow, null, null, null, Place: place, Wait: wait, Items: [item]);

    [Fact]
    public void Server_kennt_wartende_Auftraege()
    {
        var (queues, device) = (new InstallQueues(), Guid.NewGuid());
        queues.Set(device, [Job("1", "appupgrade", "running", "winget:A"), Job("2", "uninstall", "queued", "b", 1), Job("3", "install", "ok", "c")]);
        Assert.True(queues.Pending(device, "2"));
        Assert.False(queues.Pending(device, "3"));
        Assert.False(queues.Pending(Guid.NewGuid(), "2"));
        Assert.Equal("1", queues.For(device, InstallActions.Upgrade, "WINGET:a")?.Id);
        Assert.Null(queues.For(device, InstallActions.Uninstall, "winget:A"));
        Assert.Equal("2", queues.For(device, InstallActions.Uninstall, "b")?.Id);
        Assert.Equal(["Läuft", "Wartet, Platz 1", "Wartet. Auf dem Gerät läuft etwas"], new[] { queues.Of(device)[0], queues.Of(device)[1], Job("4", "install", "queued", "d", 2, "Auf dem Gerät läuft etwas") }.Select(InstallQueues.Text));
        queues.Set(device, []);
        Assert.Empty(queues.Of(device));
    }
}
