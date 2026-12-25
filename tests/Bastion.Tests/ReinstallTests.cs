using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bastion.Tests;

/// <summary>„Neu installieren“ (ab 0.80.0): Reihenfolge der Schritte, Abbruch ohne Schaden und die Befehle je Paketverwaltung.</summary>
public sealed class ReinstallTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bastion-reinstall-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string Log => Path.Combine(_dir, "log.txt");
    private string[] Steps => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    /// <summary>Schreibt auf, dass es lief, und endet mit dem Code. Mehrere Codes gelten der Reihe nach je Lauf.</summary>
    private PackageCommand Shell(string name, string then = "exit 0", string tool = "test")
        => new("/bin/sh", ["-c", $"echo {name} >> '{Log}'; {then}"], tool, c => c == 0);

    private InstallJobs Jobs(ReinstallPlan plan, string? file = null) => new(NullLogger.Instance, file)
    {
        Foreign = () => Task.FromResult<string?>(null), Pause = _ => TimeSpan.FromMilliseconds(5), Settle = TimeSpan.FromMilliseconds(60), PlanReinstall = (_, _, _, _) => Task.FromResult<(ReinstallPlan?, string?)>((plan, null)),
    };

    private static async Task<InstallJobDto> RunAsync(InstallJobs jobs, string mode = Reinstall.Clean)
    {
        Assert.StartsWith("Neuinstallation gestartet", jobs.Enqueue(Reinstall.Op, "apt:beispiel", "Beispiel", null, false, null, mode).Text);
        for (var i = 0; i < 2000 && jobs.Busy; i++) await Task.Delay(5);
        return Assert.Single(jobs.Snapshot());
    }

    [Fact]
    public async Task Laden_dann_entfernen_dann_installieren()
    {
        if (OperatingSystem.IsWindows()) return;
        List<string?> upgraded = [];
        var jobs = Jobs(new(Shell("laden"), Shell("weg"), Shell("neu")));
        jobs.Upgraded = (id, _, error) => upgraded.Add(id + error);
        var job = await RunAsync(jobs);
        Assert.Equal(["laden", "weg", "neu"], Steps);
        Assert.Equal(("ok", false), (job.Status, job.Missing));
        Assert.Contains("1 von 3", job.Output);
        // Eine gelungene Neuinstallation erledigt auch das Update, das vorher nicht klappte.
        Assert.Equal(["apt:beispiel"], upgraded);
    }

    [Fact]
    public async Task Ohne_neues_Paket_bleibt_das_alte_Programm()
    {
        if (OperatingSystem.IsWindows()) return;
        var job = await RunAsync(Jobs(new(Shell("laden", "exit 3"), Shell("weg"), Shell("neu"))));
        Assert.Equal(["laden"], Steps);
        Assert.Equal(("failed", false), (job.Status, job.Missing));
        Assert.EndsWith("Das Programm ist unverändert installiert.", job.Message);
    }

    [Fact]
    public async Task Scheitert_die_Deinstallation_wird_nichts_installiert()
    {
        if (OperatingSystem.IsWindows()) return;
        var job = await RunAsync(Jobs(new(Shell("laden"), Shell("weg", "echo klemmt; exit 5"), Shell("neu"))));
        Assert.Equal(["laden", "weg"], Steps);
        Assert.Equal(("failed", false), (job.Status, job.Missing));
        Assert.Contains("Deinstallation hat nicht geklappt", job.Message);
        Assert.Contains("klemmt", job.Message);
    }

    [Fact]
    public async Task Fehlt_das_Programm_danach_steht_das_deutlich_da()
    {
        if (OperatingSystem.IsWindows()) return;
        var job = await RunAsync(Jobs(new(null, Shell("weg"), Shell("neu", "exit 7"))));
        // Ein zweiter Anlauf, denn oft war nur die Leitung kurz weg.
        Assert.Equal(["weg", "neu", "neu"], Steps);
        Assert.Equal(("failed", true), (job.Status, job.Missing));
        Assert.StartsWith("„Beispiel“ ist jetzt nicht mehr installiert.", job.Message);
    }

    [Fact]
    public async Task Zweiter_Anlauf_rettet_die_Installation()
    {
        if (OperatingSystem.IsWindows()) return;
        var job = await RunAsync(Jobs(new(null, Shell("weg"), Shell("neu", $"[ $(grep -c neu '{Log}') -ge 2 ]"))));
        Assert.Equal(("ok", false), (job.Status, job.Missing));
    }

    [Fact]
    public async Task Belegte_Paketverwaltung_wiederholt_nur_den_einen_Schritt()
    {
        if (OperatingSystem.IsWindows()) return;
        var job = await RunAsync(Jobs(new(Shell("laden"), Shell("weg"), Shell("neu", $"[ $(grep -c neu '{Log}') -ge 3 ] || {{ echo 'E: Could not get lock /var/lib/dpkg/lock-frontend'; exit 100; }}", "apt-get"))));
        Assert.Equal(["laden", "weg", "neu", "neu", "neu"], Steps);
        Assert.Equal("ok", job.Status);
    }

    [Fact]
    public async Task Wartet_bis_die_Deinstallation_wirklich_fertig_ist()
    {
        if (OperatingSystem.IsWindows()) return;
        var asked = 0;
        var job = await RunAsync(Jobs(new(null, Shell("weg"), Shell("neu"), Present: () => { asked++; return Task.FromResult(asked < 4); })));
        Assert.Equal(4, asked);
        Assert.Equal("ok", job.Status);
        // Bleibt es ewig in der Liste stehen, wird trotzdem installiert: Ohne Programm wäre es schlimmer.
        File.Delete(Log);
        job = await RunAsync(Jobs(new(null, Shell("weg"), Shell("neu"), Present: () => Task.FromResult(true))));
        Assert.Equal(["weg", "neu"], Steps);
        Assert.Equal("ok", job.Status);
    }

    [Fact]
    public async Task Neustart_dazwischen_installiert_danach_weiter()
    {
        if (OperatingSystem.IsWindows()) return;
        var file = Path.Combine(_dir, "queue.json");
        File.WriteAllText(file, """[{"Id":"abc","Op":"appreinstall","Name":"Beispiel","Started":true,"Extra":false,"Args":{"op":"appreinstall","id":"apt:beispiel","mode":"clean"},"Gone":true}]""");
        var gate = new TaskCompletionSource<string?>();
        var jobs = Jobs(new(null, null, Shell("neu")), file);
        jobs.Foreign = () => gate.Task;
        jobs.Restore();
        // Der erste Teil ist durch, übrig ist eine gewöhnliche Installation.
        Assert.Equal(("appinstall", "queued"), jobs.Snapshot().Select(j => (j.Op, j.Status)).Single());
        gate.SetException(new InvalidOperationException("Ende"));
        for (var i = 0; i < 1000 && jobs.Busy; i++) await Task.Delay(5);
    }

    [Fact]
    public async Task Darueber_ist_nur_ein_Schritt()
    {
        if (OperatingSystem.IsWindows()) return;
        var job = await RunAsync(Jobs(new(null, null, Shell("neu"))), Reinstall.Over);
        Assert.Equal(["neu"], Steps);
        Assert.Equal("ok", job.Status);
    }

    // ---------- Befehle ----------

    [Theory]
    [InlineData("apt", "-y -o a install -- curl", "-y -o a install --reinstall --download-only -- curl", "-y -o a install --reinstall -- curl")]
    [InlineData("dnf", "install -y -- curl", "reinstall --downloadonly -y -- curl", "reinstall -y -- curl")]
    [InlineData("zypper", "-n install -- curl", "-n install --force --download-only -- curl", "-n install --force -- curl")]
    [InlineData("pacman", "-S --noconfirm --needed -- curl", "-Sw --noconfirm -- curl", "-S --noconfirm -- curl")]
    [InlineData("cask", "-u anna brew install --cask curl", "-u anna brew fetch --cask curl", "-u anna brew reinstall --force --cask curl")]
    [InlineData("brew", "-u anna brew install curl", "-u anna brew fetch curl", "-u anna brew reinstall curl")]
    public void Linux_und_Mac(string manager, string install, string fetch, string over)
    {
        var args = AppReinstall.Args(manager, "curl", install.Split(' '));
        Assert.Equal((fetch, over), (string.Join(' ', args.Fetch), string.Join(' ', args.Over)));
    }

    [Fact]
    public void Dnf_nimmt_die_neuere_Version() => Assert.Equal(["upgrade", "-y", "--", "curl"], AppReinstall.Args("dnf", "curl", ["install", "-y", "--", "curl"], newer: true).Over);

    [Fact]
    public void Apt_meldet_Erfolg_auch_ohne_etwas_zu_tun()
    {
        var apt = new PackageCommand("/usr/bin/apt-get", [], "apt-get", c => c == 0);
        Assert.NotNull(AppReinstall.Skipped(apt, "Reading package lists...\nReinstallation of eigenes is not possible, it cannot be downloaded.\n0 upgraded"));
        Assert.Null(AppReinstall.Skipped(apt, "Setting up curl"));
    }

    private static readonly PackageCommand Install = new(@"C:\winget.exe", AppManagers.WingetInstall("install", "Beispiel.App", [], false, []), "winget", c => c == 0);
    private static readonly PackageCommand Remove = new(@"C:\winget.exe", ["uninstall", "--id", "Beispiel.App", "--exact", "--silent"], "winget", c => c == 0);

    [Fact]
    public async Task Winget_laedt_vorher_und_erzwingt_die_Installation()
    {
        var (plan, _) = await AppReinstall.WingetAsync("Beispiel.App", Install, Remove, false, "ordner", (c, _) => Task.FromResult((0, "")));
        Assert.Equal(["download", "--id", "Beispiel.App", "--exact", "--download-directory", "ordner", "--scope", "machine"], plan!.Fetch!.Args[..8]);
        Assert.DoesNotContain("--ignore-security-hash", plan.Fetch.Args);
        Assert.Equal("--force", plan.Install.Args[^1]);
        Assert.False(plan.AsUser);
        Assert.Null((await AppReinstall.WingetAsync("Beispiel.App", Install, null, false, "ordner", (c, _) => Task.FromResult((0, "")))).Plan!.Fetch);
    }

    [Fact]
    public async Task Winget_bleibt_beim_Benutzer_wenn_das_Programm_nur_dort_ist()
    {
        var (plan, _) = await AppReinstall.WingetAsync("Beispiel.App", Install, Remove, false, "ordner", (_, user) => Task.FromResult((user ? 0 : WingetUpgrade.NotFound, "")));
        Assert.True(plan!.AsUser);
        Assert.Equal(("winget", "winget"), (plan.Install.File, plan.Remove!.File));
        Assert.Equal("user", plan.Install.Args[Array.IndexOf(plan.Install.Args, "--scope") + 1]);
        // Geladen wird trotzdem als System.
        Assert.Equal(@"C:\winget.exe", plan.Fetch!.File);
        Assert.Contains("wenn dieser Benutzer angemeldet ist", (await AppReinstall.WingetAsync("Beispiel.App", Install, Remove, false, "ordner", (_, user) => user ? throw new InvalidOperationException() : Task.FromResult((WingetUpgrade.NotFound, "")))).Error);
        Assert.Contains("findet dieses Programm auf dem Gerät nicht", (await AppReinstall.WingetAsync("Beispiel.App", Install, Remove, false, "ordner", (_, _) => Task.FromResult((WingetUpgrade.NotFound, "")))).Error);
    }

    [Theory]
    [InlineData("Installers:\n- Architecture: x64\n  Scope: user\n", true)]
    [InlineData("Installers:\n- Architecture: x64\n  Scope: machine\n", false)]
    [InlineData("Installers:\n- Architecture: x64\n", false)]
    public void Pakete_nur_fuer_einen_Benutzer(string yaml, bool user)
    {
        File.WriteAllText(Path.Combine(_dir, "Beispiel.yaml"), yaml);
        Assert.Equal(user, AppReinstall.ForUserOnly(_dir));
    }

    [Fact]
    public void Snap_behaelt_Kanal_und_Freigabe()
    {
        var snap = JsonDocument.Parse("""{"name":"beispiel","tracking-channel":"latest/stable","confinement":"classic"}""").RootElement;
        var command = new PackageCommand("/usr/bin/snap", [], "snap", c => c == 0);
        var plan = SnapStore.Reinstalled(snap, "beispiel", command, command, "/tmp/x");
        Assert.Equal(["install", "--classic", "--channel=latest/stable", "beispiel"], plan.Install.Args);
        Assert.Equal(["download", "--channel=latest/stable", "--target-directory=/tmp/x", "beispiel"], plan.Fetch!.Args);
    }

    [Theory]
    [InlineData("winget:Mozilla.Firefox", "over", true)]
    [InlineData("winget:Mozilla.Firefox", "clean", true)]
    [InlineData("snap:firefox", "over", false)]
    [InlineData("snap:firefox", "clean", true)]
    [InlineData("beispielquelle:paket", "over", false)]
    [InlineData("beispielquelle:paket", "clean", true)]
    [InlineData("office:c2r", "over", false)]
    [InlineData("mau:MSWD", "clean", false)]
    [InlineData("winget:", "over", false)]
    [InlineData("winget:Mozilla.Firefox", "weg", false)]
    [InlineData(null, "over", false)]
    public void Was_welche_Quelle_kann(string? package, string mode, bool allowed) => Assert.Equal(allowed, Reinstall.Allows(package, mode));

    [Fact]
    public void Liste_im_Browser_ist_dieselbe()
    {
        var js = File.ReadAllText(Path.Combine(Root(), "src/Bastion.Server/wwwroot/js/reinstall.js"));
        string[] List(string name) => [.. js[(js.IndexOf($"{name} = [", StringComparison.Ordinal) + name.Length + 4)..].Split(']')[0].Split(',').Select(x => x.Trim(' ', '\''))];
        Assert.All(List("Both"), m => Assert.Equal([Reinstall.Over, Reinstall.Clean], Reinstall.Modes(m)));
        Assert.All(List("None").Where(m => m != "agent"), m => Assert.Empty(Reinstall.Modes(m)));
        Assert.Equal([Reinstall.Clean], Reinstall.Modes("snap"));

        static string Root() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!File.Exists(Path.Combine(d!.FullName, "Directory.Build.props"))) d = d.Parent; return d.FullName; }
    }
}
