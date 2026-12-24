using System.Net;
using Bastion.Agent;
using Bastion.Agent.Actions;
using Bastion.Agent.RustDesk;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Pages.Devices;
using Bastion.Server.Pages.Settings;
using Bastion.Server.RustDesk;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>RustDesk (ab 0.62.0): Ablauf im Agent an einem nachgebauten Programm, Regeln und Link im Server.</summary>
public class RustDeskTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bastion-rustdesk-test-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Key = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+=";

    private sealed class FakeProgram : IRustDeskProgram
    {
        public readonly Dictionary<string, string> Options = [];
        public string? Password;
        public bool AcceptsPassword = true;
        public int Uninstalls;
        public string? Unsupported { get; init; }
        public bool Installed { get; set; }
        public string PackageKind => "deb";
        public Task<string?> VersionAsync(CancellationToken ct) => Task.FromResult<string?>(Version);
        public Task<string?> IdAsync(CancellationToken ct) => Task.FromResult<string?>("123456789");
        public Task<string?> GetOptionAsync(string key, CancellationToken ct) => Task.FromResult<string?>(Options.GetValueOrDefault(key, ""));
        public Task SetOptionAsync(string key, string value, CancellationToken ct) { Options[key] = value; return Task.CompletedTask; }
        public Task<bool> SetPasswordAsync(string password, CancellationToken ct) { if (AcceptsPassword) Password = password; return Task.FromResult(AcceptsPassword); }
        public string Version = "1.5.5";
        public bool InUse;
        public Task<bool> InUseAsync(CancellationToken ct) => Task.FromResult(InUse);
        public Task InstallAsync(string file, CancellationToken ct) { Installed = true; return Task.CompletedTask; }
        public Task UninstallAsync(CancellationToken ct) { Installed = false; Uninstalls++; return Task.CompletedTask; }
    }

    private RustDeskManager Manager(FakeProgram program) => new(Options.Create(new AgentOptions { DataDirectory = _dir }), program, new LogBuffer(), NullLogger<RustDeskManager>.Instance);
    private static RustDeskConfigDto Config(bool unattended = true, bool takeOver = false) => new(RustDeskMode.Managed, unattended, "rustdesk.example.com", Key, unattended ? "geheim" : null, takeOver, "1.5.5", []);
    private static Task<RustDeskStatusDto> Apply(RustDeskManager m, RustDeskConfigDto c) => m.ApplyAsync(c, _ => Task.CompletedTask, CancellationToken.None);

    /// <summary>Stand wie nach einer Installation durch Bastion.</summary>
    private void InstalledByBastion() => File.WriteAllText(Path.Combine(_dir, "rustdesk.json"), """{"Installed":true}""");

    [Fact]
    public async Task Existing_rustdesk_is_only_reported()
    {
        var program = new FakeProgram { Installed = true, Password = "alt" };
        var manager = Manager(program);
        var status = await Apply(manager, Config());
        Assert.Equal((RustDeskState.Present, "123456789", false), (status.State, status.Id, status.Own));
        Assert.Equal(RustDeskState.Ready, (await Apply(manager, new(RustDeskMode.Existing))).State);
        Assert.Equal(RustDeskState.Off, (await Apply(manager, new(RustDeskMode.Off))).State);
        Assert.Empty(program.Options);
        Assert.Equal("alt", program.Password);
        Assert.True(program.Installed);
    }

    [Fact]
    public async Task Taken_over_rustdesk_gets_its_settings_back_but_stays_installed()
    {
        var program = new FakeProgram { Installed = true, Password = "alt", Options = { ["custom-rendezvous-server"] = "alt.example.com", ["approve-mode"] = "password" } };
        var manager = Manager(program);
        Assert.Equal(RustDeskState.Ready, (await Apply(manager, Config(takeOver: true))).State);
        Assert.Equal(("rustdesk.example.com", "geheim"), (program.Options["custom-rendezvous-server"], program.Password));

        Assert.Equal(RustDeskState.Off, (await Apply(manager, new(RustDeskMode.Off))).State);
        Assert.Equal(("alt.example.com", "password", ""), (program.Options["custom-rendezvous-server"], program.Options["approve-mode"], program.Options["key"]));
        Assert.True(program.Installed);
        Assert.NotEqual("geheim", program.Password);
        // Danach ist es wieder fremd.
        Assert.Equal(RustDeskState.Present, (await Apply(manager, Config())).State);
    }

    [Fact]
    public async Task Bastions_password_stops_working_even_if_it_cannot_be_replaced()
    {
        var program = new FakeProgram { Installed = true, Options = { ["approve-mode"] = "password" } };
        var manager = Manager(program);
        await Apply(manager, Config(takeOver: true));
        program.AcceptsPassword = false;
        await Apply(manager, new(RustDeskMode.Off));
        Assert.Equal("click", program.Options["approve-mode"]);
    }

    [Fact]
    public async Task Own_installation_is_configured_and_removed()
    {
        InstalledByBastion();
        var program = new FakeProgram { Installed = true, AcceptsPassword = false };
        var manager = Manager(program);
        Assert.Equal(RustDeskState.Waiting, (await Apply(manager, Config())).State);
        program.AcceptsPassword = true;
        var ready = await Apply(manager, Config());
        Assert.Equal((RustDeskState.Ready, true), (ready.State, ready.Own));
        Assert.Equal(("password", "use-permanent-password"), (program.Options["approve-mode"], program.Options["verification-method"]));

        // Dasselbe noch einmal setzt kein Passwort, eine Änderung am Gerät wird aber zurückgestellt.
        program.Password = null;
        program.Options["approve-mode"] = "";
        await Apply(manager, Config());
        Assert.Equal((null, "password"), (program.Password, program.Options["approve-mode"]));

        await Apply(manager, Config(unattended: false));
        Assert.Equal("click", program.Options["approve-mode"]);
        await manager.ReleaseAsync(CancellationToken.None);
        Assert.Equal(1, program.Uninstalls);
        Assert.False(File.Exists(Path.Combine(_dir, "rustdesk.json")));
    }

    [Fact]
    public async Task Foreign_rustdesk_is_only_removed_on_explicit_request()
    {
        var program = new FakeProgram { Installed = true };
        var manager = Manager(program);
        Assert.Equal(RustDeskState.Off, (await Apply(manager, new(RustDeskMode.Off))).State);
        Assert.True(program.Installed);
        Assert.Equal(RustDeskState.Off, (await Apply(manager, new(RustDeskMode.Remove))).State);
        Assert.Equal((false, 1), (program.Installed, program.Uninstalls));
        await Apply(manager, new(RustDeskMode.Remove)); // schon weg
        Assert.Equal(1, program.Uninstalls);

        var agent = new AgentEntity { OsPlatform = "windows", Architecture = "x64", AgentVersion = "0.59.0" };
        var rule = new RustDeskRule { Enabled = true, Official = true };
        var row = new RustDeskDeviceEntity { State = RustDeskState.Present };
        Assert.Null(RustDeskService.RemoveProblem(agent, row));
        Assert.Contains("0.59.0", RustDeskService.RemoveProblem(new() { AgentVersion = "0.58.0" }, row));
        RustDeskService.Remove(row);
        Assert.Equal(RustDeskMode.Remove, RustDeskService.ModeFor(rule, RustDeskRule.Ask, row));
        Assert.NotNull(RustDeskService.RemoveProblem(agent, row));
        Assert.NotNull(RustDeskService.RemoveProblem(agent, null));

        // Was Bastion installiert hat, können auch ältere Agents entfernen.
        row = new() { Wanted = true, State = RustDeskState.Ready };
        Assert.Null(RustDeskService.RemoveProblem(new() { AgentVersion = "0.58.0" }, row));
        RustDeskService.Remove(row);
        Assert.Equal(RustDeskMode.Off, RustDeskService.ModeFor(rule, RustDeskRule.Ask, row));
    }

    [Fact]
    public async Task Update_waits_for_the_end_of_a_connection()
    {
        InstalledByBastion();
        var program = new FakeProgram { Installed = true, InUse = true };
        var manager = Manager(program);
        var newer = Config() with { Version = "1.6.0", Packages = [new("deb", "https://boese.example.com/rustdesk.deb", "00", 1)] };
        var status = await Apply(manager, newer);
        Assert.Equal(RustDeskState.Ready, status.State);
        Assert.Contains("1.6.0 wartet", status.Message);
        program.InUse = false;
        status = await Apply(manager, newer); // jetzt versucht er es
        Assert.Contains("Installation gescheitert", status.Message);
        // Die bisherige Version läuft weiter, der Knopf darf nicht gesperrt sein.
        Assert.Equal((RustDeskState.Ready, "123456789"), (status.State, status.Id));
    }

    [Theory]
    [InlineData("/usr/share/rustdesk/rustdesk --cm", true)]
    [InlineData("rustdesk --cm-no-ui", true)]
    [InlineData("\"C:\\Program Files\\RustDesk\\RustDesk.exe\" --cm", true)]
    [InlineData("/Applications/RustDesk.app/Contents/MacOS/RustDesk --cm", true)]
    [InlineData("\"C:\\Program Files\\RustDesk\\RustDesk.exe\" --server", false)]
    [InlineData("/usr/share/rustdesk/rustdesk --tray", false)]
    [InlineData("grep rustdesk --cm", false)]
    public void Connection_window_shows_that_somebody_is_connected(string commandLine, bool connected) => Assert.Equal(connected, RustDeskProgram.IsConnectionWindow(commandLine));

    private static RustDeskVersions.GitHubRelease Release(string version, Func<RustDeskVersions.GitHubFile, RustDeskVersions.GitHubFile?>? change = null) => new(version, false, false, DateTimeOffset.UnixEpoch,
        RustDeskPackages.BuiltIn.Files.Select(f => new RustDeskVersions.GitHubFile($"rustdesk-{version}-{f.Suffix}", 5, "sha256:" + new string('a', 64))).Select(f => change is null ? f : change(f)).OfType<RustDeskVersions.GitHubFile>().ToList());

    [Fact]
    public void New_versions_need_all_files_with_checksums()
    {
        var release = RustDeskVersions.Read(Release("1.6.0"));
        var exe = Assert.Single(RustDeskPackages.For(release, "windows", "x64"));
        Assert.Equal((RustDeskManager.DownloadPrefix + "1.6.0/rustdesk-1.6.0-x86_64.exe", new string('a', 64), 5L), (exe.Url, exe.Sha256, exe.SizeBytes));
        Assert.Throws<InvalidDataException>(() => RustDeskVersions.Read(Release("1.6.0", f => f with { Digest = null })));
        Assert.Throws<InvalidDataException>(() => RustDeskVersions.Read(Release("1.6.0", f => f.Name.EndsWith(".dmg") ? null : f)));
        Assert.Throws<InvalidDataException>(() => RustDeskVersions.Read(Release("nightly")));
        Assert.Throws<InvalidDataException>(() => RustDeskVersions.Read(Release("1.6.0") with { Prerelease = true }));
        Assert.True(RustDeskVersions.IsNewer("1.10.0", "1.9.9"));
        Assert.False(RustDeskVersions.IsNewer("1.5.5", "1.5.5"));
    }

    [Fact]
    public void Automatic_updates_wait_some_days()
    {
        var now = DateTimeOffset.UtcNow;
        var state = new RustDeskUpdateState(Found: new("1.6.0", now.AddDays(-2), []));
        Assert.False(state.IsDue(now));
        Assert.True(state.IsDue(now.AddDays(1)));
        Assert.True((state with { Days = 0 }).IsDue(now));
        Assert.False((state with { Auto = false }).IsDue(now.AddDays(30)));
        Assert.False(new RustDeskUpdateState().IsDue(now));
    }

    [Fact]
    public async Task Failed_installation_is_not_ours()
    {
        var program = new FakeProgram();
        var status = await Apply(Manager(program), Config() with { Packages = [new("deb", "https://boese.example.com/rustdesk.deb", "00", 1)] });
        Assert.Equal(RustDeskState.Failed, status.State);
        Assert.Contains("Hersteller", status.Message);
        Assert.False(File.Exists(Path.Combine(_dir, "rustdesk.json")));
        Assert.Equal(RustDeskState.Unsupported, (await Apply(Manager(new() { Unsupported = "ohne Oberfläche" }), Config())).State);
    }

    private sealed class FileHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("setup") });
    }

    [Fact]
    public async Task Download_needs_the_right_checksum()
    {
        var file = Path.Combine(_dir, "setup.deb");
        var good = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("setup"u8));
        await RustDeskManager.DownloadAsync(new("deb", RustDeskManager.DownloadPrefix + "1.5.5/x.deb", good, 5), file, CancellationToken.None, new FileHandler());
        Assert.Equal("setup", File.ReadAllText(file));
        await Assert.ThrowsAsync<InvalidDataException>(() => RustDeskManager.DownloadAsync(new("deb", RustDeskManager.DownloadPrefix + "1.5.5/x.deb", new string('0', 64), 5), file, CancellationToken.None, new FileHandler()));
    }

    [Theory]
    [InlineData("1.5.4", "1.5.5", true)]
    [InlineData("1.5.5", "1.5.5", false)]
    [InlineData("1.10.0", "1.5.5", false)] // vom Benutzer selbst aktualisiert
    [InlineData(null, "1.5.5", false)]
    public void Only_older_versions_are_replaced(string? installed, string wanted, bool older) => Assert.Equal(older, RustDeskManager.IsOlder(installed, wanted));

    // ---- Server ----

    [Fact]
    public void Every_platform_has_verified_packages()
    {
        foreach (var arch in new[] { "x64", "arm64" })
        {
            Assert.Single(RustDeskPackages.For(RustDeskPackages.BuiltIn, "windows", arch));
            Assert.Single(RustDeskPackages.For(RustDeskPackages.BuiltIn, "macos", arch));
            Assert.Equal(["deb", "rpm", "suse"], RustDeskPackages.For(RustDeskPackages.BuiltIn, "linux", arch).Select(p => p.Kind));
            Assert.All(RustDeskPackages.For(RustDeskPackages.BuiltIn, "linux", arch), p => { Assert.StartsWith(RustDeskManager.DownloadPrefix, p.Url); Assert.Equal(64, p.Sha256.Length); });
        }
        Assert.Empty(RustDeskPackages.For(RustDeskPackages.BuiltIn, "windows", "x86"));
    }

    [Theory]
    [InlineData("rustdesk.example.com", true)]
    [InlineData("192.0.2.10:21116", true)]
    [InlineData("rustdesk.example.com:0", false)]
    [InlineData("rustdesk.example.com:99999", false)]
    [InlineData("https://rustdesk.example.com", false)]
    [InlineData("rustdesk.example.com/x?key=1", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    public void Server_address_is_a_plain_name(string host, bool ok) => Assert.Equal(ok, RustDeskRule.IsHost(host));

    [Fact]
    public void Rule_is_off_and_asks_by_default()
    {
        var workstation = new AgentEntity { DeviceType = "Desktop" };
        var server = new AgentEntity { DeviceType = "Server" };
        var rule = new RustDeskRule();
        Assert.Equal(RustDeskRule.Off, rule.AccessFor(workstation, null));
        rule = RustDeskRule.Parse((rule with { Enabled = true, ServerAccess = RustDeskRule.Unattended, Access = "quatsch" }).ToJson())!;
        Assert.Equal((RustDeskRule.Ask, RustDeskRule.Unattended), (rule.AccessFor(workstation, null), rule.AccessFor(server, null)));
        // Das Gerät geht vor, auch wenn RustDesk sonst aus ist.
        Assert.Equal(RustDeskRule.Off, rule.AccessFor(server, RustDeskRule.Off));
        Assert.Equal(RustDeskRule.Unattended, new RustDeskRule().AccessFor(workstation, RustDeskRule.Unattended));
        Assert.Null(RustDeskRule.Parse("{kaputt"));
        Assert.True(new RustDeskRule { Host = new string('a', 253) + ":65535", Key = Key }.ToJson().Length <= 1000);
    }

    [Fact]
    public void Incomplete_server_is_refused_only_when_switched_on()
    {
        Assert.Null(RustDeskModel.Problem(new()));
        Assert.NotNull(RustDeskModel.Problem(new() { Enabled = true }));
        Assert.NotNull(RustDeskModel.Problem(new() { Host = "https://rustdesk.example.com" }));
        Assert.NotNull(RustDeskModel.Problem(new() { Key = "kurz" }));
        Assert.Null(RustDeskModel.Problem(new() { Enabled = true, Host = "rustdesk.example.com", Key = Key }));
        Assert.Null(RustDeskModel.Problem(new() { Enabled = true, Official = true }));
    }

    [Theory]
    [InlineData(RustDeskRule.Off, RustDeskService.TakeOver, RustDeskMode.Off)]
    [InlineData(RustDeskRule.Ask, null, RustDeskMode.Managed)]
    [InlineData(RustDeskRule.Ask, RustDeskService.Leave, RustDeskMode.Off)]
    [InlineData(RustDeskRule.Unattended, RustDeskService.UseExisting, RustDeskMode.Existing)]
    public void Mode_follows_access_and_choice(string access, string? choice, string mode)
    {
        var row = new RustDeskDeviceEntity { Choice = choice, Wanted = choice is null };
        Assert.Equal(mode, RustDeskService.ModeFor(new() { Official = true }, access, row));
        if (mode == RustDeskMode.Managed) Assert.Equal(RustDeskMode.Off, RustDeskService.ModeFor(new(), access, row)); // Server fehlt
        row.Removing = true;
        Assert.Equal(RustDeskMode.Off, RustDeskService.ModeFor(new() { Official = true }, access, row));
    }

    [Fact]
    public void Switched_off_at_the_device_stays_installed()
    {
        var rule = new RustDeskRule { Enabled = true, Official = true };
        var row = new RustDeskDeviceEntity { Access = RustDeskRule.Off, Wanted = true };
        Assert.Equal(RustDeskMode.Managed, RustDeskService.ModeFor(rule, RustDeskRule.Off, row));
        row.Access = null; // global oder beim Kunden aus: wird entfernt
        Assert.Equal(RustDeskMode.Off, RustDeskService.ModeFor(rule, RustDeskRule.Off, row));
        row.Access = RustDeskRule.Off;
        RustDeskService.Remove(row);
        Assert.Equal(RustDeskMode.Off, RustDeskService.ModeFor(rule, RustDeskRule.Off, row));
        RustDeskService.Install(row);
        Assert.Equal(RustDeskMode.Managed, RustDeskService.ModeFor(rule, RustDeskRule.Off, row));
    }

    [Fact]
    public async Task Without_request_the_agent_only_looks()
    {
        // Eingeschaltet, aber auf dem Gerät nicht angefordert (ab 0.64.0).
        var rule = new RustDeskRule { Enabled = true, Official = true };
        Assert.Equal(RustDeskMode.Existing, RustDeskService.ModeFor(rule, RustDeskRule.Unattended, null));
        Assert.Equal(RustDeskMode.Existing, RustDeskService.ModeFor(rule, RustDeskRule.Ask, new()));
        Assert.Equal(RustDeskMode.Off, RustDeskService.ModeFor(rule, RustDeskRule.Off, new()));

        // Mit einem echten Agent ab 0.58.0: nichts da, nichts passiert.
        var none = new FakeProgram();
        var seen = RustDeskService.Seen(null, await Apply(Manager(none), new(RustDeskMode.Existing)));
        Assert.Equal((RustDeskState.Off, null, false), (seen.State, seen.Message, none.Installed));
        var foreign = new FakeProgram { Installed = true, Password = "alt" };
        seen = RustDeskService.Seen(new(), await Apply(Manager(foreign), new(RustDeskMode.Existing)));
        Assert.Equal((RustDeskState.Present, "123456789", "alt"), (seen.State, seen.Id, foreign.Password));
        Assert.False(File.Exists(Path.Combine(_dir, "rustdesk.json")));

        // Echte Meldungen bleiben, wie sie sind.
        var failed = new RustDeskStatusDto(RustDeskState.Failed, Message: "Installation gescheitert");
        Assert.Same(failed, RustDeskService.Seen(new() { Wanted = true }, failed));
        Assert.Same(failed, RustDeskService.Seen(new() { Removing = true }, failed));
        Assert.Same(failed, RustDeskService.Seen(new() { Choice = RustDeskService.UseExisting }, failed));
    }

    [Fact]
    public void Install_and_remove_are_requests()
    {
        var service = new RustDeskService(new EphemeralDataProtectionProvider(), new AgentConnectionTracker(), null!, new(), null!);
        var agent = new AgentEntity { OsPlatform = "windows", Architecture = "x64", AgentVersion = "0.58.0", Site = new() { Customer = new() { RustDeskJson = new RustDeskRule { Enabled = true, Official = true }.ToJson() } } };
        var row = new RustDeskDeviceEntity { Secret = "x" };
        Assert.Null(service.InstallProblem(agent, null));
        Assert.Null(service.InstallProblem(agent, row));
        RustDeskService.Install(row);
        Assert.NotNull(service.InstallProblem(agent, row));
        RustDeskService.Remove(row);
        Assert.Equal((false, true, null), (row.Wanted, row.Removing, row.Secret));
        Assert.Null(service.InstallProblem(agent, row)); // Meinung geändert, bevor das Gerät online war
        Assert.NotNull(service.InstallProblem(agent, new() { State = RustDeskState.Present }));
        // Der Zugriff am Gerät und die Installation hängen nicht zusammen (ab 0.68.3).
        Assert.Null(service.InstallProblem(agent, new() { Access = RustDeskRule.Off }));
        agent.Site = null;
        Assert.NotNull(service.InstallProblem(agent, null)); // global aus
    }

    [Fact]
    public void Link_carries_server_key_and_password()
    {
        var own = new RustDeskRule { Host = "rustdesk.example.com", Key = Key };
        Assert.Equal($"rustdesk://connect/123@rustdesk.example.com?key={Uri.EscapeDataString(Key)}&password=a%26b", RustDeskService.Link("123", own, "a&b", false));
        Assert.EndsWith("&request-approval=true", RustDeskService.Link("123", own, "geheim", true));
        Assert.DoesNotContain("geheim", RustDeskService.Link("123", own, "geheim", true));
        Assert.Equal("rustdesk://connect/123", RustDeskService.Link("123", own with { Official = true }, null, false));
    }

    [Fact]
    public void Passwords_are_encrypted_per_device()
    {
        var service = new RustDeskService(new EphemeralDataProtectionProvider(), new AgentConnectionTracker(), null!, new(), null!);
        var row = new RustDeskDeviceEntity { AgentId = Guid.NewGuid() };
        service.SetExistingPassword(row, "geheim");
        Assert.DoesNotContain("geheim", row.ExistingSecret);
        Assert.Equal("geheim", service.ExistingPasswordOf(row));
        Assert.Null(service.ExistingPasswordOf(new() { AgentId = Guid.NewGuid(), ExistingSecret = row.ExistingSecret }));
        Assert.Null(service.PasswordOf(new() { AgentId = row.AgentId, Secret = row.ExistingSecret }));
        Assert.Null(service.UsablePasswordOf(row, RustDeskRule.Unattended));
        row.Choice = RustDeskService.UseExisting;
        Assert.Equal("geheim", service.UsablePasswordOf(row, RustDeskRule.Ask));
        Assert.Matches("^[A-HJ-NP-Za-km-z2-9]{20}$", RustDeskService.NewPassword());
        Assert.DoesNotContain("geheim", Config().ToString());
    }

    [Fact]
    public void Button_says_why_it_does_not_work()
    {
        var agent = new AgentEntity { OsPlatform = "windows", Architecture = "x64", AgentVersion = "0.58.0" };
        var rule = new RustDeskRule { Enabled = true, Official = true };
        Assert.Null(DetailsModel.BlockedReason(agent, rule, new() { Wanted = true, State = RustDeskState.Ready, RustDeskId = "123" }));
        // Mit bekannter ID bleibt der Knopf an, auch nach einem gescheiterten Update oder während einer Installation.
        foreach (var state in new[] { RustDeskState.Failed, RustDeskState.Waiting, RustDeskState.Installing, null })
        {
            Assert.Null(DetailsModel.BlockedReason(agent, rule, new() { Wanted = true, State = state, RustDeskId = "123" }));
            Assert.NotNull(DetailsModel.BlockedReason(agent, rule, new() { Wanted = true, State = state }));
        }
        Assert.Null(DetailsModel.BlockedReason(agent, rule, new() { Choice = RustDeskService.UseExisting, State = RustDeskState.Failed, RustDeskId = "123" }));
        Assert.NotNull(DetailsModel.BlockedReason(agent, rule, new() { Choice = RustDeskService.Leave, State = RustDeskState.Ready, RustDeskId = "123" }));
        Assert.Contains("nicht installiert", DetailsModel.BlockedReason(agent, rule, null));
        Assert.Contains("entfernt", DetailsModel.BlockedReason(agent, rule, new() { Removing = true, State = RustDeskState.Ready, RustDeskId = "123" }));
        Assert.NotNull(DetailsModel.BlockedReason(agent, rule, new() { State = RustDeskState.Present, RustDeskId = "123" }));
        Assert.Contains("Schlüssel", DetailsModel.BlockedReason(agent, new() { Enabled = true }, new() { State = RustDeskState.Ready, RustDeskId = "123" }));
        agent.AgentVersion = "0.57.0";
        Assert.Contains("0.58.0", DetailsModel.BlockedReason(agent, rule, new() { State = RustDeskState.Ready, RustDeskId = "123" }));
    }
}
