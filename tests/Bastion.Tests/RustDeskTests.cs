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
        public Task<string?> VersionAsync(CancellationToken ct) => Task.FromResult<string?>("1.5.5");
        public Task<string?> IdAsync(CancellationToken ct) => Task.FromResult<string?>("123456789");
        public Task<string?> GetOptionAsync(string key, CancellationToken ct) => Task.FromResult<string?>(Options.GetValueOrDefault(key, ""));
        public Task SetOptionAsync(string key, string value, CancellationToken ct) { Options[key] = value; return Task.CompletedTask; }
        public Task<bool> SetPasswordAsync(string password, CancellationToken ct) { if (AcceptsPassword) Password = password; return Task.FromResult(AcceptsPassword); }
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
            Assert.Single(RustDeskPackages.For("windows", arch));
            Assert.Single(RustDeskPackages.For("macos", arch));
            Assert.Equal(["deb", "rpm", "suse"], RustDeskPackages.For("linux", arch).Select(p => p.Kind));
            Assert.All(RustDeskPackages.For("linux", arch), p => { Assert.StartsWith(RustDeskManager.DownloadPrefix, p.Url); Assert.Equal(64, p.Sha256.Length); });
        }
        Assert.Empty(RustDeskPackages.For("windows", "x86"));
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
        var service = new RustDeskService(new EphemeralDataProtectionProvider(), new AgentConnectionTracker(), null!);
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
        Assert.NotNull(service.InstallProblem(agent, new() { Access = RustDeskRule.Off }));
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
        var service = new RustDeskService(new EphemeralDataProtectionProvider(), new AgentConnectionTracker(), null!);
        var row = new RustDeskDeviceEntity { AgentId = Guid.NewGuid() };
        service.SetExistingPassword(row, "geheim");
        Assert.DoesNotContain("geheim", row.ExistingSecret);
        Assert.Equal("geheim", service.ExistingPasswordOf(row));
        Assert.Null(service.ExistingPasswordOf(new() { AgentId = Guid.NewGuid(), ExistingSecret = row.ExistingSecret }));
        Assert.Null(service.PasswordOf(new() { AgentId = row.AgentId, Secret = row.ExistingSecret }));
        Assert.Matches("^[A-HJ-NP-Za-km-z2-9]{20}$", RustDeskService.NewPassword());
        Assert.DoesNotContain("geheim", Config().ToString());
    }

    [Fact]
    public void Button_says_why_it_does_not_work()
    {
        var agent = new AgentEntity { OsPlatform = "windows", Architecture = "x64", AgentVersion = "0.58.0" };
        var rule = new RustDeskRule { Enabled = true, Official = true };
        Assert.Null(DetailsModel.BlockedReason(agent, rule, new() { Wanted = true, State = RustDeskState.Ready, RustDeskId = "123" }));
        Assert.Contains("nicht installiert", DetailsModel.BlockedReason(agent, rule, null));
        Assert.Contains("entfernt", DetailsModel.BlockedReason(agent, rule, new() { Removing = true, State = RustDeskState.Ready, RustDeskId = "123" }));
        Assert.NotNull(DetailsModel.BlockedReason(agent, rule, new() { State = RustDeskState.Present, RustDeskId = "123" }));
        Assert.Contains("Schlüssel", DetailsModel.BlockedReason(agent, new() { Enabled = true }, new() { State = RustDeskState.Ready, RustDeskId = "123" }));
        agent.AgentVersion = "0.57.0";
        Assert.Contains("0.58.0", DetailsModel.BlockedReason(agent, rule, new() { State = RustDeskState.Ready, RustDeskId = "123" }));
    }
}
