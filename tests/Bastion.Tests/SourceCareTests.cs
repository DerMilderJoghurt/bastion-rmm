using Bastion.Agent.Actions;
using Bastion.Extensions;
using Bastion.Server.Packages;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using PackageSource = Bastion.Agent.Actions.PackageSource;

namespace Bastion.Tests;

/// <summary>Weitere Paketverwaltungen vor jedem Auftrag einrichten und aktualisieren (ab Agent 0.96.1).</summary>
public sealed class SourceCareTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("bastion-care-").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly ExtensionManifest Manifest = new(1, 1, "package-source", "muster", "Muster", "1.0.0", "0.68.5", "0.69.0", "Muster.Source", "Beispiel", SelfPackage: "muster-cli");

    private sealed class Tool(string? version, string[] versions) : IPackageSource
    {
        public string? InstalledVersion { get; set; } = version;
        public string? SetupError, SetupVersion;
        public int Setups, Asked;
        public Task<string?> SetupAsync(IPackageHost host) { Setups++; InstalledVersion = SetupVersion; return Task.FromResult(SetupError); }
        public Task<IReadOnlyList<string>> VersionsAsync(IPackageHost host, string package) { Asked++; Assert.Equal("muster-cli", package); return Task.FromResult<IReadOnlyList<string>>(versions); }
        public Task<IReadOnlyList<SourcePackage>> ListAsync(IPackageHost host) => throw new NotSupportedException();
        public Task<IReadOnlyList<SourcePackage>> SearchAsync(IPackageHost host, string text) => throw new NotSupportedException();
        public SourceCommand? Command(string verb, string package, string? version, IReadOnlyList<string> more) => null;
        public Task<SourceComparison> CompareAsync(IPackageHost host, IReadOnlyList<SourcePackage> packages) => throw new NotSupportedException();
        public Task<string?> AdoptAsync(IPackageHost host, string package, IReadOnlyList<SourcePackage> packages) => throw new NotSupportedException();
    }

    private readonly List<string> _upgrades = [];
    private readonly List<string?> _results = [];
    private readonly OutputLog _output = new();

    private SourceCare Care(Tool tool, string? error = null, bool failed = false)
    {
        var source = new PackageSource(Manifest, "", tool, _folder, () => []);
        return new(NullLogger.Instance, id => id == "muster" ? source : null, _ => failed, (id, _) => { _upgrades.Add(id); if (error is null) tool.InstalledVersion = "2.10.0"; return Task.FromResult(error); }, (_, _, e) => _results.Add(e));
    }

    [Fact]
    public async Task Fehlt_sie_wird_sie_eingerichtet_aber_nicht_zum_Deinstallieren()
    {
        var tool = new Tool(null, ["2.0"]) { SetupVersion = "2.0" };
        var care = Care(tool);
        Assert.Null(await care.PrepareAsync("muster", install: false, _output));
        Assert.Equal(0, tool.Setups);
        Assert.Null(await care.PrepareAsync("muster", install: true, _output));
        Assert.Null(await care.PrepareAsync("muster", install: true, _output));
        Assert.Equal((1, 0), (tool.Setups, tool.Asked));
        Assert.Contains("Muster 2.0 ist eingerichtet", _output.ToString());
        // winget und die Paketverwaltungen von Linux gehen ihn nichts an.
        Assert.Null(await care.PrepareAsync("winget", install: true, _output));
    }

    [Fact]
    public async Task Laesst_sie_sich_nicht_einrichten_steht_die_Ursache_da()
    {
        var message = await Care(new Tool(null, []) { SetupError = "Beispielquelle: Nicht erreichbar" }).PrepareAsync("muster", true, _output);
        Assert.StartsWith(InstallCauses.NoSetup, message);
        Assert.EndsWith("Nicht erreichbar", message);
        Assert.Equal("setup", InstallCauses.Find("muster", null, null, message, null));
        Assert.Equal(InstallCauses.NoSetup, InstallCauses.All["setup"].Text);
        Assert.False(PackageRules.Passing("setup"));
        // Eingerichtet, nur eine von mehreren Quellen klemmt: Der Auftrag läuft trotzdem.
        Assert.Null(await Care(new Tool(null, []) { SetupVersion = "2.0", SetupError = "Quelle B ließ sich nicht eintragen" }).PrepareAsync("muster", true, _output));
    }

    [Fact]
    public async Task Veraltet_wird_sie_zuerst_aktualisiert_und_gleich_danach_nicht_noch_einmal_gefragt()
    {
        var tool = new Tool("2.9.1", ["2.9.1", "2.10.0"]);
        var care = Care(tool);
        for (var n = 0; n < 3; n++) Assert.Null(await care.PrepareAsync("muster", true, _output));
        Assert.Equal(["muster:muster-cli"], _upgrades);
        Assert.Equal([null], _results);
        Assert.Equal(1, tool.Asked);
        Assert.Contains("2.9.1 ist veraltet und wird zuerst auf 2.10.0 aktualisiert", _output.ToString());
        Assert.Equal("2.9.1", new PackageSource(Manifest, "", tool, _folder, () => []).Status.SelfUpdatedFrom);
    }

    [Fact]
    public async Task Klappt_das_Aktualisieren_nicht_laeuft_der_Auftrag_trotzdem()
    {
        Assert.Null(await Care(new Tool("2.0", ["2.10.0"]), "Code 1").PrepareAsync("muster", true, _output));
        Assert.Equal(["Code 1"], _results);
        Assert.Contains("es geht mit 2.0 weiter: Code 1", _output.ToString());
        // Vor Kurzem gescheitert, aktuell oder Version unbekannt: kein Versuch.
        _upgrades.Clear();
        Assert.Null(await Care(new Tool("2.0", ["2.10.0"]), failed: true).PrepareAsync("muster", true, _output));
        Assert.Null(await Care(new Tool("2.10.0", ["2.10.0", "2.9"])).PrepareAsync("muster", true, _output));
        Assert.Null(await Care(new Tool("2.0", [])).PrepareAsync("muster", true, _output));
        Assert.Empty(_upgrades);
        Assert.Contains("ließ sich nicht prüfen: Die Paketquelle nennt keine Version.", _output.ToString());
    }

    [Fact]
    public async Task Die_Warteschlange_bringt_zuerst_die_Paketverwaltung_in_Ordnung()
    {
        List<(string, bool, string?)> done = [];
        List<string> seen = [];
        var jobs = new InstallJobs(NullLogger.Instance)
        {
            Foreign = () => Task.FromResult<string?>(null), Pause = _ => TimeSpan.FromMilliseconds(5), Completed = (id, ok, message) => done.Add((id, ok, message)),
            Prepare = j => { seen.Add($"{j.Op} {j.Manager}"); return Task.FromResult<string?>("geht nicht"); }, Execute = _ => Task.FromResult<string?>(null),
        };
        var (first, _) = jobs.Enqueue("appinstall", "muster:git", "Git", null, false);
        var (second, _) = jobs.Enqueue("install", "Updates", new Dictionary<string, string> { ["ids"] = "a" });
        for (var i = 0; i < 1000 && jobs.Busy; i++) await Task.Delay(5);
        Assert.Equal([(first, false, "geht nicht"), (second, true, null)], done);
        Assert.Equal(["appinstall muster"], seen);
    }

    [Fact]
    public void Der_Server_schickt_nur_neuen_Agents_Auftraege_fuer_eine_fehlende_Paketverwaltung()
    {
        static PackageStand Stand(string agent) => PackageStand.Of(new UpdateStateDto(DateTimeOffset.UnixEpoch, null, [], [], null, 0, null, null, false, true, Apps: [], Managers: ["apt"], Installable: ["muster", "winget"]), [], agent);
        ConfigPackage git = new("muster:git", "git");
        PackageVerdict Of(string agent, string what = PackageRules.Keep) => PackageRules.Decide(git, what, Stand(agent), false, _ => false);
        Assert.Equal(new(PackageRules.Install), Of("0.96.1"));
        Assert.Equal(PackageRules.NoTool, Of("0.96.0").Reason);
        // Nur für Updates richtet Bastion nichts ein, und winget hat am Gerät einen eigenen Knopf.
        Assert.Equal(PackageRules.NoTool, Of("0.96.1", PackageRules.Update).Reason);
        Assert.Equal(["muster"], Stand("0.96.1").Setup);
    }
}
